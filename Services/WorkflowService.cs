using System.Globalization;
using PoApproval.Data;
using PoApproval.Models;

namespace PoApproval.Services;

public class WorkflowOptions
{
    // Up to and including this amount, the department's manager is the only approver.
    public decimal ManagerLimit { get; set; } = 5000m;
    // Up to and including this amount, the finance manager is the last approver. Above it, the director too.
    public decimal FinanceLimit { get; set; } = 50000m;
    // VAT added to every order's subtotal.
    public decimal VatRate { get; set; } = 0.15m;
    // true: the limits above are compared with the total INCLUDING VAT (what the company pays).
    public bool LimitsIncludeVat { get; set; } = true;
    // Email subjects: "Customer - Process - what it is - timestamp".
    public string CustomerName { get; set; } = "ISN";
    public string ProcessName { get; set; } = "PO Approval";
    public string ArchiveFolder { get; set; } = "App_Data/archive";
    // An order waiting this many working days (Mon–Fri) is overdue: shown in red, and its approver is reminded once a day.
    public int OverdueDays { get; set; } = 2;
    // Control checks shown to approvers: same supplier and amount within DuplicateDays; one requester's orders to the
    // same supplier within SplitDays that together pass an approval limit.
    public int DuplicateDays { get; set; } = 30;
    public int SplitDays { get; set; } = 14;
}

// A warning for the approver (duplicate, split order) or plain context (supplier spend).
public record ReviewFlag(string Kind, string Text, List<(int Id, string Number)> Orders);

public class WorkflowException : Exception
{
    public WorkflowException(string message) : base(message) { }
}

public class PoInput
{
    public string RequesterName { get; set; } = "";
    public string RequesterEmail { get; set; } = "";
    public string SupplierName { get; set; } = "";
    public string Department { get; set; } = "";
    public DateTime NeededBy { get; set; } = DateTime.Today;
    public string Currency { get; set; } = "ZAR";
    public List<LineItem> Lines { get; set; } = new();
    public Dictionary<string, List<string>> Answers { get; set; } = new();   // fields added by admins: key -> value(s)
    public string? Signature { get; set; }                                     // PNG data URL from the signature pad
    public string? Comment { get; set; }                                       // requester's note when sending a correction
}

// All the rules of the process live here, in one place.
//
//  Requester fills in the form and signs. The total incl. VAT picks the approvers:
//    up to 5,000         -> the department's manager           -> Approved
//    5,001 to 50,000     -> the finance manager                -> Approved
//    over 50,000         -> the finance manager -> the director -> Approved
//
//  Approve : signed; locked while a flagged part is open.
//  Reject  : needs a reason; returns it to the requester. The requester fixes it, signs again and
//            resubmits: it goes back to the approver who rejected it. If the amounts or the department
//            changed, earlier approvals no longer count and the route starts again (it may change).
//            The requester can also withdraw it.
//  One person never signs twice: a step whose person already approved this version is skipped.
public class WorkflowService
{
    private readonly DataStore _store;
    private readonly WorkflowOptions _options;

    private readonly EmailOptions _email;

    public WorkflowService(DataStore store, WorkflowOptions options, EmailOptions email)
    {
        _store = store;
        _options = options;
        _email = email;
    }

    public decimal ManagerLimit => _options.ManagerLimit;
    public decimal FinanceLimit => _options.FinanceLimit;
    public decimal VatRate => _options.VatRate;
    public bool LimitsIncludeVat => _options.LimitsIncludeVat;

    // The amount that decides who approves.
    public decimal RoutingAmount(PurchaseOrder po) => _options.LimitsIncludeVat ? po.Total : po.Subtotal;

    // ---------- 1. Submit ----------
    public PurchaseOrder Submit(User requester, PoInput input)
    {
        if (!Permissions.CanCreateRequest(requester)) throw new WorkflowException("Only requesters can raise purchase orders.");
        return _store.Write(d =>
        {
            var form = d.LiveForm;                       // new orders always use the live form
            Validate(form, input, d);
            // A double click or a refresh must not raise the same order twice.
            var draftTotal = new PurchaseOrder { VatRate = _options.VatRate };
            CopyInput(draftTotal, input, form, requester);
            var twin = d.Orders.FirstOrDefault(o => o.RequesterId == requester.Id && o.CreatedAt > DateTime.Now.AddSeconds(-30)
                && string.Equals(o.SupplierName.Trim(), draftTotal.SupplierName.Trim(), StringComparison.OrdinalIgnoreCase) && o.Total == draftTotal.Total);
            if (twin != null) throw new WorkflowException($"This order was already submitted a moment ago as {twin.Number}.");
            var po = new PurchaseOrder { Id = d.NextOrderId++, RequesterId = requester.Id, FormVersion = form.Version, VatRate = _options.VatRate };
            CopyInput(po, input, form, requester);
            RememberSupplier(d, po.SupplierName);
            AddHistory(po, requester, Outcome.Submitted, "Request submitted", signature: po.RequesterSignature, role: "Requester");
            DataStore.Log(d, requester, $"{po.Number}: submitted", $"{po.Department}, {po.TotalText}");
            d.Orders.Add(po);

            var first = FirstStage(po);
            Notify(d, po.RequesterId, po.RequesterEmail, po, "received",
                $"Dear {po.RequesterName},\n\nYour purchase order {po.Number} for {Supplier(po)} ({po.TotalText} incl. VAT) has been received.\nIt is now with: {StepName(first, po.Department)}.");
            Advance(d, po, first);
            return po;
        });
    }

    // ---------- One decision method for every approver ----------
    //  checks    : for every OPEN earlier flag: "fixed" or "stillwrong"
    //  newIssues : parts flagged now, each with a note (optional when rejecting)
    public void Review(int poId, User reviewer, ReviewAction action, Dictionary<int, string> checks, List<Annotation> newIssues, string? comment, string? signature)
    {
        comment = string.IsNullOrWhiteSpace(comment) ? null : comment.Trim();

        _store.Write(d =>
        {
            var po = d.Orders.FirstOrDefault(o => o.Id == poId) ?? throw new WorkflowException("Purchase order not found.");
            if (po.AssigneeId != reviewer.Id) throw new WorkflowException("This task is not assigned to you.");
            if (!po.IsWithReviewer) throw new WorkflowException("This purchase order is not waiting for a decision.");
            newIssues = CleanNotes(newIssues, d.FormFor(po));

            var earlier = po.OpenIssues;
            bool Checked(Issue i) => checks.TryGetValue(i.Id, out var v) && v is "fixed" or "stillwrong";
            var stillWrong = earlier.Count(i => Checked(i) && checks[i.Id] == "stillwrong");

            if (action == ReviewAction.Approve)
            {
                var notChecked = earlier.Where(i => !Checked(i)).ToList();
                if (notChecked.Count > 0)
                    throw new WorkflowException($"Check every correction first: {string.Join(", ", notChecked.Select(i => i.Label))}.");
                if (stillWrong + newIssues.Count > 0)
                    throw new WorkflowException("Can’t approve with flagged parts. Reject it instead.");
                if (!Signatures.IsValid(signature))
                    throw new WorkflowException("Sign to approve.");
            }
            else if (newIssues.Count + stillWrong == 0)
                throw new WorkflowException("Mark at least one field that needs changing, and explain what must change.");

            // Record the checks and the new flags.
            var step = StepName(po);
            var log = new List<IssueCheck>();
            foreach (var issue in earlier.Where(Checked))
            {
                var result = checks[issue.Id];
                issue.CheckedByName = reviewer.Name;
                issue.CheckedStep = step;
                issue.CheckedAt = DateTime.Now;
                issue.Status = result == "fixed" ? IssueStatus.Fixed : IssueStatus.Open;
                if (result == "stillwrong") issue.TimesConfirmed++;
                log.Add(new IssueCheck { IssueId = issue.Id, Section = issue.Section, Label = issue.Label, Comment = issue.Comment, Result = result == "fixed" ? "Fixed" : "Still wrong" });
            }
            foreach (var n in newIssues)
                po.Issues.Add(new Issue
                {
                    Id = po.NextIssueId++, Section = n.Section, Label = n.Label, Comment = n.Note,
                    RaisedById = reviewer.Id, RaisedByName = reviewer.Name, RaisedStep = step, RaisedRevision = po.Revision
                });

            var outcome = action == ReviewAction.Approve ? Outcome.Approved : Outcome.Rejected;
            AddHistory(po, reviewer, outcome, step, newIssues, comment, log,
                signature: action == ReviewAction.Approve ? signature : null, role: RoleFor(d, po, reviewer));
            DataStore.Log(d, reviewer, $"{po.Number}: {(outcome == Outcome.Rejected ? "returned for changes" : "approved")}",
                $"{step}{(newIssues.Count == 0 ? "" : ". " + string.Join("; ", newIssues.Select(n => $"{n.Label}: {n.Note}")))}{(comment == null ? "" : ". " + comment)}");

            if (action == ReviewAction.Reject)
            {
                po.SentBackFrom = po.Stage;
                MoveTo(d, po, Stage.ReturnedToRequester);
                var parts = string.Join("\n", po.OpenIssues.Select((n, i) => $"{i + 1}. {n.Label}: {n.Comment}"));
                Notify(d, po.RequesterId, po.RequesterEmail, po, "returned for changes",
                    $"Dear {po.RequesterName},\n\n{reviewer.Name} ({reviewer.RoleText}) has returned {po.Number} to you. The following needs to be changed:\n\n{parts}" +
                    (comment == null ? "" : $"\n\nNote: {comment}") +
                    "\n\nPlease make the changes and resubmit the order, or withdraw it if it is no longer needed.");
            }
            else
                Advance(d, po, NextAfter(po, po.Stage));
            return 0;
        });
    }

    // ---------- Withdraw (requester, only after a rejection) ----------
    public void Withdraw(int poId, User requester, string? reason)
    {
        _store.Write(d =>
        {
            var po = d.Orders.FirstOrDefault(o => o.Id == poId) ?? throw new WorkflowException("Purchase order not found.");
            if (po.RequesterId != requester.Id) throw new WorkflowException("Only the requester can withdraw it.");
            if (po.IsFinished) throw new WorkflowException("This order is already finished.");
            var waitingFor = po.IsWithReviewer ? d.Users.FirstOrDefault(u => u.Id == po.AssigneeId) : null;
            if (waitingFor != null && string.IsNullOrWhiteSpace(reason))
                throw new WorkflowException("Say why you are withdrawing it; the approver is told.");
            AddHistory(po, requester, Outcome.Withdrawn, "Withdrawn", comment: reason, role: "Requester");
            DataStore.Log(d, requester, $"{po.Number}: withdrawn", reason ?? "");
            if (waitingFor != null)
                Notify(d, waitingFor.Id, waitingFor.Email, po, "withdrawn, no action needed",
                    $"Dear {waitingFor.Name},\n\n{po.RequesterName} withdrew {po.Number} ({Supplier(po)}, {po.TotalText}) before it was decided.\nReason: {reason}\n\nYou don't need to do anything.");
            MoveTo(d, po, Stage.Withdrawn);
            po.FinishedAt = DateTime.Now;
            return 0;
        });
    }

    // ---------- Correcting a sent-back order ----------
    public void Resubmit(int poId, User requester, PoInput input)
    {
        _store.Write(d =>
        {
            var po = d.Orders.FirstOrDefault(o => o.Id == poId) ?? throw new WorkflowException("Purchase order not found.");
            if (po.RequesterId != requester.Id) throw new WorkflowException("Only the requester can edit this form.");
            if (po.Stage != Stage.ReturnedToRequester) throw new WorkflowException("This form can only be edited after it has been rejected.");

            // A sent-back order keeps the form version it was filled in on, so the comments still match its fields.
            var form = d.FormFor(po);
            Validate(form, input, d);

            var oldTotal = po.Total;
            var oldDepartment = po.Department;
            var oldMoney = MoneyKey(po);
            var before = Snapshot(po, form);

            var draft = new PurchaseOrder { VatRate = po.VatRate };
            CopyInput(draft, input, form, requester);
            var changes = Diff(before, Snapshot(draft, form), form);
            if (draft.Total != oldTotal)
                changes.Add(new FieldChange { Key = "LineItems", Label = "Amount", Before = $"{po.Currency} {oldTotal:N2}", After = $"{draft.Currency} {draft.Total:N2}" });

            var note = string.IsNullOrWhiteSpace(input.Comment) ? null : input.Comment.Trim();
            if (changes.Count == 0 && note == null)
                throw new WorkflowException("Nothing changed. Fix the flagged parts, or add a note.");

            CopyInput(po, input, form, requester);
            RememberSupplier(d, po.SupplierName);
            po.Revision++;
            po.LastChanges = changes;

            // Money or department changed: earlier approvals no longer count and the route starts again
            // (the new amount may pick other approvers). Otherwise back to the approver who rejected it.
            var restart = MoneyKey(po) != oldMoney || po.Department != oldDepartment;
            if (restart) po.ApprovalsFromRevision = po.Revision;
            var next = restart ? FirstStage(po) : po.SentBackFrom ?? FirstStage(po);

            var entry = AddHistory(po, requester, Outcome.Resubmitted, "Fixed and resubmitted", comment: note, signature: po.RequesterSignature, role: "Requester");
            entry.Changes = changes;
            entry.RestartedApprovals = restart && po.History.Any(h => h.Outcome == Outcome.Approved);
            DataStore.Log(d, requester, $"{po.Number}: corrected", $"Version {po.Revision}, {changes.Count} change(s){(restart ? ", approvals restart" : "")}");
            po.SentBackFrom = null;
            Advance(d, po, next);
            return 0;
        });
    }

    // ---------- Admin edit of a stored form ----------
    // Only admins. Any folder (awaiting, rejected, approved, withdrawn). A reason is required and every
    // change is logged before → after. Signatures stay as they are. If an order that is still waiting for
    // approval has its amounts or department changed, its approvals restart (the route may change).
    public void AdminEdit(int poId, User admin, PoInput input, string? reason)
    {
        if (!admin.HasAdminRights) throw new WorkflowException("Only an admin can change a stored form.");
        reason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
        if (reason == null) throw new WorkflowException("Give a reason for the change.");

        _store.Write(d =>
        {
            var po = d.Orders.FirstOrDefault(o => o.Id == poId) ?? throw new WorkflowException("Purchase order not found.");
            var form = d.FormFor(po);
            Validate(form, input, d, adminEdit: true);
            var requester = d.Users.FirstOrDefault(u => u.Id == po.RequesterId) ?? admin;

            var oldMoney = MoneyKey(po);
            var oldDepartment = po.Department;
            var oldTotal = po.Total;
            var before = Snapshot(po, form);
            var draft = new PurchaseOrder { VatRate = po.VatRate };
            CopyInput(draft, input, form, requester);
            var changes = Diff(before, Snapshot(draft, form), form);
            if (draft.Total != oldTotal)
                changes.Add(new FieldChange { Key = "LineItems", Label = "Amount", Before = $"{po.Currency} {oldTotal:N2}", After = $"{draft.Currency} {draft.Total:N2}" });
            if (changes.Count == 0) throw new WorkflowException("Nothing changed.");

            var signature = po.RequesterSignature;
            var signedAt = po.RequesterSignedAt;
            input.Signature = null;
            CopyInput(po, input, form, requester);
            po.RequesterSignature = signature;
            po.RequesterSignedAt = signedAt;
            RememberSupplier(d, po.SupplierName);

            var entry = AddHistory(po, admin, Outcome.AdminEdited, "Edited by admin", comment: reason, role: admin.RoleText + " · Admin");
            entry.Changes = changes;
            DataStore.Log(d, admin, $"{po.Number}: edited by admin", $"{changes.Count} change(s). {reason}");

            var restart = po.IsWithReviewer && (MoneyKey(po) != oldMoney || po.Department != oldDepartment);
            if (restart)
            {
                po.Revision++;
                po.ApprovalsFromRevision = po.Revision;
                entry.RestartedApprovals = po.History.Any(h => h.Outcome == Outcome.Approved);
                Advance(d, po, FirstStage(po));
            }
            if (po.Stage == Stage.Approved) Archive(d, po);    // keep the filed copy in step

            if (po.RequesterId != admin.Id)
                Notify(d, po.RequesterId, po.RequesterEmail, po, "changed by an admin",
                    $"Dear {po.RequesterName},\n\n{admin.Name} (admin) changed {po.Number}.\nReason: {reason}\n\n" +
                    string.Join("\n", changes.Select(c => $"- {c.Label}: {c.Before} → {c.After}")));
            return 0;
        });
    }

    // ---------- Overdue ----------
    public static int WorkingDaysBetween(DateTime from, DateTime to)
    {
        var days = 0;
        for (var day = from.Date.AddDays(1); day <= to.Date; day = day.AddDays(1))
            if (day.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday)) days++;
        return days;
    }
    public int WaitingDays(PurchaseOrder po) => WorkingDaysBetween(po.WaitingSince, DateTime.Now);
    public bool IsOverdue(PurchaseOrder po) => po.IsWithReviewer && WaitingDays(po) >= _options.OverdueDays;
    public int OverdueDays => _options.OverdueDays;

    // Once a day (working days, from 08:00): remind the approver of each overdue order, and hand back tasks
    // whose owner's "away" period has ended. Called by ReminderService.
    public int SendReminders()
    {
        var now = DateTime.Now;
        if (now.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday || now.Hour < 8) return 0;
        return _store.Write(d =>
        {
            ReassignOpenOrders(d);
            var sent = 0;
            foreach (var po in d.Orders.Where(o => o.IsWithReviewer && o.AssigneeId != null))
            {
                if (WorkingDaysBetween(po.WaitingSince, now) < _options.OverdueDays) continue;
                if (po.RemindedAt?.Date == now.Date) continue;
                var who = d.Users.FirstOrDefault(u => u.Id == po.AssigneeId);
                if (who == null) continue;
                var days = WorkingDaysBetween(po.WaitingSince, now);
                Notify(d, who.Id, who.Email, po, "reminder: waiting for you",
                    $"Dear {who.Name},\n\n{po.Number} ({Supplier(po)}, {po.TotalText}) has been waiting for your decision as {StepName(po)} for {days} working days.\nPlease approve it or send it back.");
                po.RemindedAt = now;
                sent++;
            }
            if (sent > 0) DataStore.Log(d, null, "Reminders sent", $"{sent} overdue order(s)");
            return sent;
        });
    }

    // ---------- Away / delegate ----------
    public void SetAway(User me, DateTime? until, int? delegateId)
    {
        if (!Permissions.IsApprover(me)) throw new WorkflowException("Only approvers can hand over their approvals.");
        _store.Write(d =>
        {
            var u = d.Users.First(x => x.Id == me.Id);
            if (until == null)
            {
                u.AwayUntil = null; u.DelegateId = null;
                DataStore.Log(d, u, "Back from away", "");
            }
            else
            {
                if (until.Value.Date < DateTime.Today) throw new WorkflowException("The return date can't be in the past.");
                if (until.Value.Date > DateTime.Today.AddDays(90)) throw new WorkflowException("Choose a return date within 90 days.");
                var stand = d.Users.FirstOrDefault(x => x.Id == delegateId && x.IsActive && x.Role != Role.Requester && x.Id != u.Id)
                    ?? throw new WorkflowException("Choose who approves for you: an active approver other than yourself.");
                if (stand.IsAway) throw new WorkflowException($"{stand.Name} is away too. Choose someone else.");
                u.AwayUntil = until.Value.Date; u.DelegateId = stand.Id;
                DataStore.Log(d, u, "Away", $"Until {until:d MMM yyyy}; approvals go to {stand.Name}");
            }
            ReassignOpenOrders(d);
            return 0;
        });
    }

    // ---------- Control checks for the approver ----------
    public List<ReviewFlag> FlagsFor(PurchaseOrder po)
    {
        var flags = new List<ReviewFlag>();
        if (string.IsNullOrWhiteSpace(po.SupplierName)) return flags;
        var supplier = po.SupplierName.Trim();
        bool Same(PurchaseOrder o) => o.Id != po.Id && o.Stage != Stage.Withdrawn && string.Equals(o.SupplierName.Trim(), supplier, StringComparison.OrdinalIgnoreCase);
        var others = _store.Read(d => d.Orders.Where(Same).ToList());

        var dupes = others.Where(o => o.Total == po.Total && Math.Abs((o.CreatedAt - po.CreatedAt).TotalDays) <= _options.DuplicateDays).ToList();
        if (dupes.Count > 0)
            flags.Add(new ReviewFlag("warn", $"Possible duplicate: the same supplier and amount ({po.TotalText}) within {_options.DuplicateDays} days.",
                dupes.Select(o => (o.Id, o.Number)).ToList()));

        var near = others.Where(o => o.RequesterId == po.RequesterId && Math.Abs((o.CreatedAt - po.CreatedAt).TotalDays) <= _options.SplitDays && !dupes.Contains(o)).ToList();
        if (near.Count > 0)
        {
            var combined = RoutingAmount(po) + near.Sum(RoutingAmount);
            var limit = new[] { _options.ManagerLimit, _options.FinanceLimit }.FirstOrDefault(l => RoutingAmount(po) <= l && combined > l);
            if (limit > 0)
                flags.Add(new ReviewFlag("warn", $"Possible split order: with {near.Count} other order(s) from {po.RequesterName} to this supplier in {_options.SplitDays} days, the total is {po.Currency} {combined:N2}, over the {limit:N0} approval limit.",
                    near.Select(o => (o.Id, o.Number)).ToList()));
        }

        var year = others.Where(o => o.Stage == Stage.Approved && (o.FinishedAt ?? o.CreatedAt).Year == DateTime.Today.Year && o.Currency == po.Currency).ToList();
        flags.Add(new ReviewFlag("info", year.Count == 0
            ? $"First approved order with {supplier} this year."
            : $"Approved with {supplier} this year: {po.Currency} {year.Sum(o => o.Total):N2} over {year.Count} order(s).", new()));
        return flags;
    }

    // Repository folders: where a stored form sits.
    public static string FolderOf(PurchaseOrder po) => po.Stage switch
    {
        Stage.Approved => "Approved",
        Stage.Withdrawn => "Withdrawn",
        Stage.ReturnedToRequester => "Rejected",
        _ => "Awaiting response"
    };
    public static readonly string[] Folders = { "Awaiting response", "Rejected", "Approved", "Withdrawn" };

    // ---------- Who must act ----------
    // Who gets the task: the role holder, or their delegate while they are away. A delegate never gets a step
    // for a version they already approved (that would let one person approve twice), nor their own order.
    public User? FindAssignee(AppData d, PurchaseOrder po)
    {
        var holder = Holder(d, po);
        if (holder == null || !po.IsWithReviewer || !holder.IsAway || holder.DelegateId is not int delegateId) return holder;
        var stand = d.Users.FirstOrDefault(u => u.Id == delegateId && u.IsActive && !u.IsAway && u.Role != Role.Requester);
        if (stand == null || stand.Id == po.RequesterId) return holder;
        if (po.History.Any(h => h.Outcome == Outcome.Approved && h.UserId == stand.Id && h.Revision >= po.ApprovalsFromRevision)) return holder;
        return stand;
    }

    // "Finance manager", or "Director · on behalf of Thandi" when a delegate decides.
    private string RoleFor(AppData d, PurchaseOrder po, User reviewer)
    {
        var holder = Holder(d, po);
        return holder != null && holder.Id != reviewer.Id ? $"{reviewer.RoleText} · on behalf of {holder.Name}" : reviewer.RoleText;
    }

    public User? Holder(AppData d, PurchaseOrder po) => po.Stage switch
    {
        Stage.ManagerReview => DepartmentManager(d, po.Department),
        Stage.FinanceReview => d.Users.FirstOrDefault(u => u.IsActive && u.Role == Role.FinanceManager),
        Stage.DirectorReview => d.Users.FirstOrDefault(u => u.IsActive && u.Role == Role.Director),
        Stage.ReturnedToRequester => d.Users.FirstOrDefault(u => u.Id == po.RequesterId && u.IsActive),
        _ => null
    };

    public string StepName(PurchaseOrder po) => StepName(po.Stage, po.Department);

    public static string StepName(Stage stage, string department) => stage switch
    {
        Stage.ManagerReview => department == "Finance" ? "Finance manager" : $"{department} manager",
        Stage.FinanceReview => "Finance manager",
        Stage.DirectorReview => "Director",
        Stage.ReturnedToRequester => "Returned",
        Stage.Approved => "Approved",
        Stage.Withdrawn => "Withdrawn",
        _ => stage.ToString()
    };

    public static string ShortStatus(Stage stage) => stage switch
    {
        Stage.ManagerReview => "Manager",
        Stage.FinanceReview => "Finance",
        Stage.DirectorReview => "Director",
        Stage.ReturnedToRequester => "Returned",
        Stage.Approved => "Approved",
        Stage.Withdrawn => "Withdrawn",
        _ => stage.ToString()
    };

    // The decisions this order needs, in order (for the progress tracker).
    public List<(Stage Stage, string Label)> Route(PurchaseOrder po)
    {
        var amount = RoutingAmount(po);
        if (amount <= _options.ManagerLimit) return new() { (Stage.ManagerReview, StepName(Stage.ManagerReview, po.Department)) };
        var route = new List<(Stage, string)> { (Stage.FinanceReview, "Finance manager") };
        if (amount > _options.FinanceLimit) route.Add((Stage.DirectorReview, "Director"));
        return route;
    }

    // Plain words for "what happens if I approve now".
    public string NextStepName(PurchaseOrder po)
    {
        var next = NextAfter(po, po.Stage);
        return next == Stage.Approved ? "Approved" : StepName(next, po.Department);
    }

    // Why the order is with its approver(s), in one plain sentence.
    public string RouteReason(PurchaseOrder po)
    {
        var amount = RoutingAmount(po);
        var vat = _options.LimitsIncludeVat ? " incl. VAT" : "";
        if (amount <= _options.ManagerLimit) return $"Up to {po.Currency} {_options.ManagerLimit:N0}{vat}, so the {StepName(Stage.ManagerReview, po.Department)} approves.";
        if (amount <= _options.FinanceLimit) return $"Over {po.Currency} {_options.ManagerLimit:N0}{vat}, so the finance manager approves.";
        return $"Over {po.Currency} {_options.FinanceLimit:N0}{vat}, so the finance manager approves, then the director.";
    }

    // The same reason, about the current step only (never mentions earlier approvers). Used when approvals are hidden.
    public string StepReason(PurchaseOrder po)
    {
        var amount = RoutingAmount(po);
        var vat = _options.LimitsIncludeVat ? " incl. VAT" : "";
        var stage = po.Stage == Stage.ReturnedToRequester ? po.SentBackFrom ?? FirstStage(po) : po.Stage;
        return stage switch
        {
            Stage.ManagerReview => $"Up to {po.Currency} {_options.ManagerLimit:N0}{vat}, so the {StepName(Stage.ManagerReview, po.Department)} approves.",
            Stage.FinanceReview when amount > _options.FinanceLimit => $"Over {po.Currency} {_options.FinanceLimit:N0}{vat}: the finance manager approves, then the director.",
            Stage.FinanceReview => $"Over {po.Currency} {_options.ManagerLimit:N0}{vat}, so the finance manager approves.",
            Stage.DirectorReview => $"Over {po.Currency} {_options.FinanceLimit:N0}{vat}, so the director gives the final approval.",
            _ => ""
        };
    }

    // The first approver, picked by the amount.
    public Stage FirstStage(PurchaseOrder po) => RoutingAmount(po) <= _options.ManagerLimit ? Stage.ManagerReview : Stage.FinanceReview;

    public Stage NextAfter(PurchaseOrder po, Stage stage)
    {
        var amount = RoutingAmount(po);
        return stage switch
        {
            Stage.FinanceReview => amount > _options.FinanceLimit ? Stage.DirectorReview : Stage.Approved,
            _ => Stage.Approved
        };
    }

    // ---------- Helpers ----------

    // The department's manager. Finance has no separate department manager: the finance manager is its manager.
    private static User? DepartmentManager(AppData d, string department) =>
        d.Users.FirstOrDefault(u => u.IsActive && u.Role == Role.DepartmentManager && u.Department == department)
        ?? (department == "Finance" ? d.Users.FirstOrDefault(u => u.IsActive && u.Role == Role.FinanceManager) : null);

    // Go to the next decision. Skips a step whose person already approved this version (one person signs once).
    private void Advance(AppData d, PurchaseOrder po, Stage stage)
    {
        while (stage != Stage.Approved)
        {
            po.Stage = stage;
            var who = FindAssignee(d, po);
            if (who != null && po.History.Any(h => h.Outcome == Outcome.Approved && h.UserId == who.Id && h.Revision >= po.ApprovalsFromRevision))
            {
                DataStore.Log(d, who, $"{po.Number}: step skipped", $"{StepName(po)}: {who.Name} already approved this version");
                stage = NextAfter(po, stage);
                continue;
            }
            MoveTo(d, po, stage);
            return;
        }

        MoveTo(d, po, Stage.Approved);
        po.FinishedAt = DateTime.Now;
        Archive(d, po);
        var who2 = string.Join(", ", po.SignOffs().Where(h => h.Outcome == Outcome.Approved).Select(h => $"{h.UserName} ({h.RoleText})"));
        var notes = po.SignOffs().Where(h => h.Outcome == Outcome.Approved && h.Comment != null).Select(h => $"- {h.UserName}: {h.Comment}").ToList();
        Notify(d, po.RequesterId, po.RequesterEmail, po, "approved",
            $"Dear {po.RequesterName},\n\nYour purchase order {po.Number} for {Supplier(po)} has been approved.\nTotal incl. VAT: {po.TotalText}\nApproved by: {who2}" +
            (notes.Count == 0 ? "" : "\n\nNotes from the approvers:\n" + string.Join("\n", notes)));
    }

    // When a role changes hands (or someone is suspended), give every open task to the current role holder.
    public int ReassignOpenOrders(AppData d)
    {
        var moved = 0;
        foreach (var po in d.Orders.Where(o => o.IsWithReviewer))
        {
            var holder = FindAssignee(d, po);
            if (holder?.Id == po.AssigneeId) continue;
            po.AssigneeId = holder?.Id;
            po.AssignedAt = DateTime.Now;
            po.RemindedAt = null;
            moved++;
            if (holder != null)
            {
                var owner = Holder(d, po);
                var why = owner != null && owner.Id != holder.Id ? $"{owner.Name} is away until {owner.AwayUntil:d MMM}, so" : "The person for this step changed, so";
                Notify(d, holder.Id, holder.Email, po, "moved to you",
                    $"Dear {holder.Name},\n\n{why} {po.Number} ({Supplier(po)}, {po.TotalText}) is now waiting for your decision as {StepName(po)}.");
            }
        }
        return moved;
    }

    private void MoveTo(AppData d, PurchaseOrder po, Stage stage)
    {
        po.Stage = stage;
        var assignee = FindAssignee(d, po);
        po.AssigneeId = assignee?.Id;
        po.AssignedAt = DateTime.Now;
        po.RemindedAt = null;

        if (assignee != null && po.IsWithReviewer)
        {
            var corrected = po.Revision > 1 && po.History.LastOrDefault()?.Outcome == Outcome.Resubmitted;
            Notify(d, assignee.Id, assignee.Email, po, corrected ? "resubmitted, needs your approval" : "needs your approval",
                $"Dear {assignee.Name},\n\n{po.RequesterName} has a purchase order for {Supplier(po)}, waiting for you as {StepName(po)}.\nTotal incl. VAT: {po.TotalText}\n{(corrected ? "It was fixed after a rejection: the changes are shown at the top.\n" : "")}Open Purchase Orders to approve or reject it.");
        }
    }

    private static string Supplier(PurchaseOrder po) => string.IsNullOrWhiteSpace(po.SupplierName) ? "(no supplier)" : po.SupplierName;

    // Every highlighted part must have a comment, and only real fields of this order's form count.
    private static List<Annotation> CleanNotes(List<Annotation> notes, FormSchema form)
    {
        var valid = notes.Where(n => form.Field(n.Section) != null).ToList();
        var missing = valid.Where(n => string.IsNullOrWhiteSpace(n.Note)).Select(n => form.LabelFor(n.Section)).ToList();
        if (missing.Count > 0)
            throw new WorkflowException($"Add a note to each flagged part: {string.Join(", ", missing)}.");
        return valid
            .GroupBy(n => n.Section)
            .Select(g => new Annotation { Section = g.Key, Label = form.LabelFor(g.Key), Note = g.Last().Note.Trim() })
            .ToList();
    }

    private static HistoryEntry AddHistory(PurchaseOrder po, User user, Outcome outcome, string step,
        List<Annotation>? notes = null, string? comment = null, List<IssueCheck>? checks = null, string? signature = null, string? role = null)
    {
        var entry = new HistoryEntry
        {
            Revision = po.Revision,
            Stage = po.Stage,
            StepName = step,
            UserId = user.Id,
            UserName = user.Name,
            RoleText = role,
            Outcome = outcome,
            Annotations = notes ?? new(),
            Checks = checks ?? new(),
            Signature = signature,
            Comment = string.IsNullOrWhiteSpace(comment) ? null : comment.Trim()
        };
        po.History.Add(entry);
        return entry;
    }

    // Subject: "Customer - Process - what it is - timestamp". Every email has its own.
    // With email sending on, the message is queued (Pending) and the EmailDispatcher sends it; otherwise it is only stored.
    // Every email ends with a direct link to the order when Email:PublicUrl is set.
    private void Notify(AppData d, int toUserId, string? to, PurchaseOrder po, string what, string body)
    {
        var link = _email.Link($"/Orders/{po.Id}");
        d.Notifications.Add(new Notification
        {
            Id = d.NextNotificationId++, ToUserId = toUserId, To = to ?? "",
            Subject = $"{_options.CustomerName} - {_options.ProcessName} - {po.Number} {what} - {DateTime.Now:yyyy-MM-dd HH:mm}",
            Body = body + (link == null ? "" : $"\n\nOpen {po.Number}: {link}") + "\n\nThis is an automatic message from " + _options.ProcessName + ".",
            Status = _email.Enabled && !string.IsNullOrWhiteSpace(to) ? MailStatus.Pending : MailStatus.Stored
        });
    }

    private static void RememberSupplier(AppData d, string supplier)
    {
        if (string.IsNullOrWhiteSpace(supplier)) return;
        if (!d.Suppliers.Any(s => s.Equals(supplier, StringComparison.OrdinalIgnoreCase))) d.Suppliers.Add(supplier);
    }

    // Stand-in for "Save to Repository": a text copy of the approved order, with its sign-offs, filed by department.
    private void Archive(AppData d, PurchaseOrder po)
    {
        var folder = Path.Combine(_options.ArchiveFolder, po.Department, po.CreatedAt.ToString("yyyy"));
        Directory.CreateDirectory(folder);
        var form = d.FormFor(po);
        var lines = po.Lines.Select(l => $"  - {l.Description}: {l.Quantity} x {l.UnitAmount:N2} = {l.LineTotal:N2}");
        var extra = form.AllFields.Where(f => !f.IsBuiltIn)
            .Select(f => $"{f.Label}: {string.Join(", ", po.Answers.GetValueOrDefault(f.Key) ?? new())}");
        var signOffs = po.SignOffs().Select(h => $"  - {h.Outcome} by {h.UserName} ({h.RoleText}) on {h.At:yyyy-MM-dd HH:mm}");
        var history = po.History.Select(h => $"  [{h.At:yyyy-MM-dd HH:mm}] v{h.Revision} · {h.StepName} · {h.UserName} · {h.Outcome}{(h.Comment is null ? "" : " · " + h.Comment)}");
        File.WriteAllText(Path.Combine(folder, $"{po.Number}.txt"),
            $"{po.Number} - APPROVED\nStatus: Approved\nOrder date: {(po.NeededBy == default ? "-" : po.NeededBy.ToString("yyyy-MM-dd"))}\nDepartment: {po.Department}\nSupplier: {po.SupplierName}\n" +
            $"Requester: {po.RequesterName} <{po.RequesterEmail}>, signed {po.RequesterSignedAt:yyyy-MM-dd HH:mm}\nCurrency: {po.Currency}\n{string.Join("\n", extra)}\n" +
            $"Lines:\n{string.Join("\n", lines)}\nSubtotal: {po.Subtotal:N2}\nVAT ({po.VatPercent}): {po.Vat:N2}\nTotal incl. VAT: {po.Total:N2}\n\n" +
            $"Sign-offs:\n{string.Join("\n", signOffs)}\n\nHistory:\n{string.Join("\n", history)}\n");
    }

    // Copy the answers into the order. Built-in fields an admin removed from the form are left empty
    // (the requester's name then comes from their account).
    private static void CopyInput(PurchaseOrder po, PoInput input, FormSchema form, User requester)
    {
        po.RequesterName = form.Has(FieldType.RequesterName) && !string.IsNullOrWhiteSpace(input.RequesterName) ? input.RequesterName.Trim() : requester.Name;
        po.RequesterEmail = input.RequesterEmail.Trim();
        po.SupplierName = form.Has(FieldType.Supplier) ? (input.SupplierName ?? "").Trim() : "";
        po.Department = input.Department;
        po.NeededBy = form.Has(FieldType.DateNeeded) ? input.NeededBy.Date : default;
        po.Currency = input.Currency;
        po.Lines = input.Lines.Where(l => !string.IsNullOrWhiteSpace(l.Description))
            .Select(l => new LineItem { Description = l.Description.Trim(), Quantity = l.Quantity, UnitAmount = l.UnitAmount })
            .ToList();
        po.Answers = form.AllFields.Where(f => !f.IsBuiltIn)
            .ToDictionary(f => f.Key, f => Clean(input.Answers.GetValueOrDefault(f.Key)));
        if (Signatures.IsValid(input.Signature))
        {
            po.RequesterSignature = input.Signature;
            po.RequesterSignedAt = DateTime.Now;
        }
    }

    private static string MoneyKey(PurchaseOrder po) =>
        po.Currency + "|" + string.Join(";", po.Lines.Select(l => $"{l.Quantity}x{l.UnitAmount.ToString(CultureInfo.InvariantCulture)}"));

    // Every value as text, keyed by field, so a correction can be shown as "before → after".
    private static Dictionary<string, string> Snapshot(PurchaseOrder po, FormSchema form)
    {
        var s = new Dictionary<string, string>();
        foreach (var f in form.AllFields)
        {
            s[f.Key] = f.Type switch
            {
                FieldType.RequesterName => po.RequesterName,
                FieldType.RequesterEmail => po.RequesterEmail,
                FieldType.Supplier => po.SupplierName,
                FieldType.Department => po.Department,
                FieldType.DateNeeded => po.NeededBy == default ? "" : po.NeededBy.ToString("d MMM yyyy"),
                FieldType.Currency => po.Currency,
                FieldType.LineItems => string.Join("\n", po.Lines.Select(l => $"{l.Description}: {l.Quantity} × {l.UnitAmount:N2}")),
                FieldType.RequesterSignature => "",   // signing again is expected, not a change
                _ => string.Join(", ", po.Answers.GetValueOrDefault(f.Key) ?? new())
            };
        }
        return s;
    }

    private static List<FieldChange> Diff(Dictionary<string, string> before, Dictionary<string, string> after, FormSchema form)
    {
        var changes = new List<FieldChange>();
        foreach (var f in form.AllFields)
        {
            var b = before.GetValueOrDefault(f.Key) ?? "";
            var a = after.GetValueOrDefault(f.Key) ?? "";
            if (b == a) continue;
            if (f.Type == FieldType.LineItems)
            {
                // One change per line, so the reviewer sees exactly which item moved.
                var bl = b.Split('\n', StringSplitOptions.RemoveEmptyEntries);
                var al = a.Split('\n', StringSplitOptions.RemoveEmptyEntries);
                for (var i = 0; i < Math.Max(bl.Length, al.Length); i++)
                {
                    var x = i < bl.Length ? bl[i] : "(new line)";
                    var y = i < al.Length ? al[i] : "(line removed)";
                    if (x != y) changes.Add(new FieldChange { Key = f.Key, Label = $"{f.Label}, line {i + 1}", Before = x, After = y });
                }
                continue;
            }
            changes.Add(new FieldChange { Key = f.Key, Label = f.Label, Before = b == "" ? "(empty)" : b, After = a == "" ? "(empty)" : a });
        }
        return changes;
    }

    private static List<string> Clean(List<string>? values) =>
        (values ?? new()).Select(v => (v ?? "").Trim()).Where(v => v.Length > 0).ToList();

    // Strict checks, driven by the form the order is filled in on.
    private static void Validate(FormSchema form, PoInput input, AppData d, bool adminEdit = false)
    {
        var problems = new List<string>();
        FieldDef? F(FieldType t) => form.FieldOfType(t);

        if (!adminEdit && F(FieldType.DateNeeded) is { } fdn && input.NeededBy.Date < DateTime.Today) problems.Add($"“{fdn.Label}” can’t be in the past.");
        if (!Departments.All.Contains(input.Department)) problems.Add($"Choose a “{F(FieldType.Department)?.Label ?? "department"}”.");
        if (F(FieldType.Supplier) is { Required: true } fs && string.IsNullOrWhiteSpace(input.SupplierName))
            problems.Add($"Fill in “{fs.Label}”.");
        if ((input.SupplierName ?? "").Length > 120) problems.Add("The supplier name is too long (120 characters at most).");
        if (!(F(FieldType.Currency)?.Options ?? CurrencyNames.Default).Contains(input.Currency)) problems.Add("Choose a currency from the list.");

        var lines = input.Lines.Where(l => !string.IsNullOrWhiteSpace(l.Description)).ToList();
        if (lines.Count == 0) problems.Add("Add at least one line item.");
        if (lines.Any(l => l.Quantity <= 0 || l.UnitAmount <= 0)) problems.Add("Each line item needs a quantity and a unit price above zero.");
        if (lines.Any(l => l.Quantity > 100000)) problems.Add("A quantity can be 100,000 at most.");
        if (lines.Any(l => l.UnitAmount > 100_000_000m)) problems.Add("A unit price can be 100,000,000 at most.");
        if (lines.Any(l => decimal.Round(l.UnitAmount, 2) != l.UnitAmount)) problems.Add("Unit prices can have at most two decimals (cents).");
        if (input.Lines.Any(l => string.IsNullOrWhiteSpace(l.Description) && (l.Quantity > 0 || l.UnitAmount > 0)))
            problems.Add("Each line item with a quantity or price needs a description.");

        if (F(FieldType.RequesterName) is { Required: true } fn && string.IsNullOrWhiteSpace(input.RequesterName))
            problems.Add($"Fill in “{fn.Label}”.");
        if (string.IsNullOrWhiteSpace(input.RequesterEmail) || !input.RequesterEmail.Contains('@') || !input.RequesterEmail.Contains('.'))
            problems.Add($"Enter a valid “{F(FieldType.RequesterEmail)?.Label ?? "email address"}”.");
        if (!adminEdit && F(FieldType.RequesterSignature) is { } fsig && !Signatures.IsValid(input.Signature))
            problems.Add($"Sign the form (“{fsig.Label}”).");

        foreach (var f in form.AllFields.Where(f => !f.IsBuiltIn))
        {
            var v = Clean(input.Answers.GetValueOrDefault(f.Key));
            if (v.Count == 0) { if (f.Required) problems.Add($"Fill in “{f.Label}”."); continue; }
            switch (f.Type)
            {
                case FieldType.Text when v.Count > 1 || v[0].Length > 200:
                case FieldType.MultiLine when v.Count > 1 || v[0].Length > 2000:
                    problems.Add($"“{f.Label}” is too long."); break;
                case FieldType.Number when v.Count > 1 || !decimal.TryParse(v[0], NumberStyles.Number, CultureInfo.InvariantCulture, out _):
                    problems.Add($"“{f.Label}” must be a number."); break;
                case FieldType.Date when v.Count > 1 || !DateTime.TryParseExact(v[0], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _):
                    problems.Add($"“{f.Label}” must be a date."); break;
                case FieldType.Radio or FieldType.Dropdown when v.Count > 1 || !f.Options.Contains(v[0]):
                    problems.Add($"Choose one option for “{f.Label}”."); break;
                case FieldType.Checkboxes when v.Any(x => !f.Options.Contains(x)):
                    problems.Add($"“{f.Label}” has an option that doesn’t exist."); break;
            }
        }
        if (problems.Count > 0) throw new WorkflowException(string.Join(" ", problems));
    }
}

// A signature is a small PNG drawn on the signature pad, sent as a data URL.
public static class Signatures
{
    private const string Prefix = "data:image/png;base64,";

    public static bool IsValid(string? value)
    {
        if (string.IsNullOrEmpty(value) || !value.StartsWith(Prefix, StringComparison.Ordinal) || value.Length > 300_000) return false;
        try
        {
            var bytes = Convert.FromBase64String(value[Prefix.Length..]);
            return bytes.Length > 8 && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47;   // PNG
        }
        catch (FormatException) { return false; }
    }
}
