using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using PoApproval.Data;
using PoApproval.Models;
using PoApproval.Services;

namespace PoApproval.Pages;

// One row in a list of purchase orders.
public record OrderRow(int Id, string Number, string Supplier, string Department, string TotalText, string Stage, string StepName,
    string Assignee, int Revision, string Status, string StatusTone, int OpenErrors)
{
    public string Requester { get; init; } = "";
    public DateTime Date { get; init; }
    public bool NeedsMe { get; init; }
    public string Waiting { get; init; } = "";     // "today", "2 d" (working days with the current person)
    public bool Overdue { get; init; }
    public DateTime WaitingSince { get; init; }
}

// The main screen: the list on the left (with filters), the selected order on the right.
// Everyone sees only the orders that have reached them (admins see all, read only).
public class OrdersModel : PageModel
{
    private readonly DataStore _store;
    private readonly WorkflowService _workflow;
    private readonly CurrentUser _current;

    // Grouped: what I must do, then each status, then everything.
    public static readonly (string Group, string Key, string Label)[] Filters =
    {
        ("Mine", "action", "To do"),
        ("By status", "pending", "Waiting for approval"),
        ("By status", "returned", "Rejected (returned)"),
        ("By status", "approved", "Approved"),
        ("By status", "withdrawn", "Withdrawn"),
        ("", "all", "All orders"),
    };

    public string Filter { get; private set; } = "all";
    public bool Incoming { get; private set; }                 // approver: the list holds only orders waiting for them
    public bool CanRequest => Permissions.CanCreateRequest(Me);
    public string? Query { get; private set; }
    public string? Dept { get; private set; }
    public List<OrderRow> Rows { get; private set; } = new();
    public int TotalRows { get; private set; }                       // the list shows the newest PageSize; "Show more" adds more
    public int Shown { get; private set; }
    public const int PageSize = 100;
    [BindProperty(SupportsGet = true, Name = "n")] public int? Take { get; set; }
    public Dictionary<string, int> Counts { get; private set; } = new();

    // ----- The selected order -----
    public PurchaseOrder? Order { get; private set; }
    public FormSchema Form { get; private set; } = DefaultForm.Create();
    public string StepName { get; private set; } = "";
    public string NextStepName { get; private set; } = "";
    public string RouteReason { get; private set; } = "";
    public List<ReviewFlag> Flags { get; private set; } = new();   // control checks for approvers and admins
    public bool CanWithdrawPending => Order != null && IsRequester && Order.IsWithReviewer;
    public string? AssigneeName { get; private set; }
    public bool NotAllowed { get; private set; }
    public bool AdminView { get; private set; }
    public bool IsAdmin { get; private set; }                          // admins can edit any stored form
    public List<OrderRow> Related { get; private set; } = new();     // other orders with the same supplier
    public List<(Stage Stage, string Label)> Route { get; private set; } = new();
    public Dictionary<Stage, string> RouteNames { get; private set; } = new();

    public User Me => _current.User!;
    private bool IsMine => Order != null && Order.AssigneeId == Me.Id;
    public bool CanReview => IsMine && Order!.IsWithReviewer;
    public bool CanFix => IsMine && Order!.Stage == Stage.ReturnedToRequester;
    public bool IsRequester => Order != null && Order.RequesterId == Me.Id;
    public bool HideApprovals => Order != null && Order.HidesApprovalsFrom(Me);   // earlier approvals only in History
    public decimal ManagerLimit => _workflow.ManagerLimit;
    public decimal FinanceLimit => _workflow.FinanceLimit;
    public bool LimitsIncludeVat => _workflow.LimitsIncludeVat;

    // A correction the current reviewer should see first.
    public bool ShowCorrection => Order != null && Order.LastChanges.Count + (LastCorrection?.Comment == null ? 0 : 1) > 0
                                   && Order.IsWithReviewer && Order.History.LastOrDefault()?.Outcome == Outcome.Resubmitted;
    public HistoryEntry? LastCorrection => Order?.History.LastOrDefault(h => h.Outcome == Outcome.Resubmitted);

    public OrdersModel(DataStore store, WorkflowService workflow, CurrentUser current)
    {
        _store = store;
        _workflow = workflow;
        _current = current;
    }

    public string ListUrl(string? filter = null, int? id = null) =>
        Url.Page("/Orders", new { id = id ?? Order?.Id, f = filter ?? Filter, q = Query, dept = Dept })!;

    public IActionResult OnGet(int? id, string? f, string? q, string? dept)
    {
        if (_current.User == null) return RedirectToPage("/Login");
        Load(id, f, q, dept);
        return Page();
    }

    // action:  Approve | SendBack | Reject
    // checks:  checks[issueId] = fixed | stillwrong     (every corrected part)
    // notes:   notes[fieldKey] = what is wrong          (parts marked now)
    public IActionResult OnPostReview(int id, string? action, string? comment, string? signature, string? f, string? q, string? dept)
    {
        if (_current.User == null) return RedirectToPage("/Login");
        try
        {
            if (!Enum.TryParse<ReviewAction>(action, out var act) || !Enum.IsDefined(act))
                throw new WorkflowException("Choose Approve or Reject.");
            var (checks, notes) = ReadReviewFields();
            _workflow.Review(id, Me, act, checks, notes.Select(n => new Annotation { Section = n.Key, Note = n.Value }).ToList(), comment, signature);
            var po = _store.Read(d => d.Orders.First(o => o.Id == id));
            TempData["Message"] = act switch
            {
                ReviewAction.Approve when po.Stage == Stage.Approved => $"{po.Number} approved.",
                ReviewAction.Approve => $"{po.Number} approved → {_workflow.StepName(po)}.",
                _ => $"{po.Number} returned to {po.RequesterName}."
            };
            return Redirect(Url.Page("/Orders", new { id, f, q, dept })!);
        }
        catch (WorkflowException ex)
        {
            ModelState.AddModelError("", ex.Message);
            Load(id, f, q, dept);
            return Page();
        }
    }

    public IActionResult OnPostWithdraw(int id, string? reason, string? f, string? q, string? dept)
    {
        if (_current.User == null) return RedirectToPage("/Login");
        try
        {
            _workflow.Withdraw(id, Me, reason);
            TempData["Message"] = "Withdrawn.";
            return Redirect(Url.Page("/Orders", new { id, f, q, dept })!);
        }
        catch (WorkflowException ex)
        {
            ModelState.AddModelError("", ex.Message);
            Load(id, f, q, dept);
            return Page();
        }
    }

    private (Dictionary<int, string> Checks, Dictionary<string, string> Notes) ReadReviewFields()
    {
        var checks = new Dictionary<int, string>();
        var notes = new Dictionary<string, string>();
        foreach (var (key, value) in Request.Form)
        {
            var m = System.Text.RegularExpressions.Regex.Match(key, @"^(checks|notes)\[([A-Za-z][A-Za-z0-9_]{0,39}|[0-9]+)\]$");
            if (!m.Success) continue;
            if (m.Groups[1].Value == "checks" && int.TryParse(m.Groups[2].Value, out var issueId)) checks[issueId] = value.ToString();
            else if (m.Groups[1].Value == "notes") notes[m.Groups[2].Value] = value.ToString();
        }
        return (checks, notes);
    }

    private void Load(int? id, string? f, string? q, string? dept)
    {
        var me = Me;
        Query = string.IsNullOrWhiteSpace(q) ? null : q.Trim();
        Dept = Departments.All.Contains(dept) ? dept : null;

        // Approvers: only the orders waiting for them. Requesters: their own orders, by status.
        // Everything else (approved, returned, withdrawn, other people's orders) is in the Repository and each order's History.
        Incoming = Permissions.IsApprover(me);
        var all = _store.Read(d => d.Orders
            .Where(o => Incoming ? o.AssigneeId == me.Id && o.IsWithReviewer : o.CanBeSeenBy(me))
            .OrderByDescending(o => o.Id)
            .Select(o => (o, row: ToRow(d, o, me)))
            .ToList());

        bool Matches(PurchaseOrder o, string key) => key switch
        {
            "action" => o.AssigneeId == me.Id,
            "pending" => o.IsWithReviewer,
            "withdrawn" => o.Stage == Stage.Withdrawn,
            "returned" => o.Stage == Stage.ReturnedToRequester,
            "approved" => o.Stage == Stage.Approved,
            _ => true
        };
        var searched = all.Where(x =>
            (Dept == null || x.o.Department == Dept) &&
            (Query == null || $"{x.o.Number} {x.o.SupplierName} {x.o.RequesterName}".Contains(Query, StringComparison.OrdinalIgnoreCase))).ToList();

        Counts = Filters.ToDictionary(x => x.Key, x => searched.Count(r => Matches(r.o, x.Key)));
        Filter = Incoming ? "action" : Filters.Any(x => x.Key == f) ? f! : Counts["action"] > 0 ? "action" : "all";
        var matching = searched.Where(r => Matches(r.o, Filter)).Select(r => r.row).ToList();
        if (Incoming) matching = matching.OrderBy(r => r.WaitingSince).ToList();   // approvers: oldest first, so nothing waits forever
        TotalRows = matching.Count;
        Shown = Math.Clamp(Take ?? PageSize, PageSize, Math.Max(PageSize, TotalRows));
        Rows = matching.Take(Shown).ToList();

        if (id is int poId) LoadOrder(poId);
    }

    private void LoadOrder(int id)
    {
        var me = Me;
        var po = _store.Read(d => d.Orders.FirstOrDefault(o => o.Id == id));
        if (po == null) { NotAllowed = true; return; }

        // Admins may look at every order (read only). Everyone else only once it has reached them.
        AdminView = !po.CanBeSeenBy(me) && Permissions.CanAdminister(me);
        if (!po.CanBeSeenBy(me) && !AdminView)
        {
            NotAllowed = true;
            Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        Order = po;
        IsAdmin = me.HasAdminRights;
        (Form, AssigneeName, Related, RouteNames) = _store.Read(d => (
            d.FormFor(po).Copy(),
            d.Users.FirstOrDefault(u => u.Id == po.AssigneeId)?.Name,
            string.IsNullOrWhiteSpace(po.SupplierName) ? new List<OrderRow>() :
                d.Orders.Where(o => o.Id != po.Id && o.SupplierName.Equals(po.SupplierName, StringComparison.OrdinalIgnoreCase) && (o.CanBeSeenBy(me) || me.HasAdminRights))
                    .OrderByDescending(o => o.Id).Take(5).Select(o => ToRow(d, o, me)).ToList(),
            RoleHolders(d, po)));
        StepName = _workflow.StepName(po);
        NextStepName = po.IsWithReviewer ? _workflow.NextStepName(po) : "";
        RouteReason = po.HidesApprovalsFrom(me) ? _workflow.StepReason(po) : _workflow.RouteReason(po);
        if (po.RequesterId != me.Id && (po.AssigneeId == me.Id || me.HasAdminRights)) Flags = _workflow.FlagsFor(po);
        Route = _workflow.Route(po);
    }

    // Who holds each step for this order, for the "approval route" box.
    private Dictionary<Stage, string> RoleHolders(AppData d, PurchaseOrder po)
    {
        var result = new Dictionary<Stage, string>();
        foreach (var s in new[] { Stage.ManagerReview, Stage.FinanceReview, Stage.DirectorReview })
        {
            var copy = new PurchaseOrder { Department = po.Department, Stage = s };
            result[s] = _workflow.FindAssignee(d, copy)?.Name ?? "Nobody (role empty)";
        }
        return result;
    }

    private OrderRow ToRow(AppData d, PurchaseOrder o, User me)
    {
        var (status, tone) = StatusFor(o, me);
        return new OrderRow(o.Id, o.Number, string.IsNullOrWhiteSpace(o.SupplierName) ? "—" : o.SupplierName, o.Department, o.TotalText,
            o.Stage.ToString(), _workflow.StepName(o),
            d.Users.FirstOrDefault(u => u.Id == o.AssigneeId)?.Name ?? (o.IsFinished ? "Finished" : "Nobody (role empty)"),
            o.Revision, status, tone, o.OpenIssues.Count)
        {
            Requester = o.RequesterName, Date = o.CreatedAt, NeedsMe = o.AssigneeId == me.Id,
            WaitingSince = o.WaitingSince, Overdue = _workflow.IsOverdue(o),
            Waiting = !o.IsWithReviewer ? "" : _workflow.WaitingDays(o) is var w && w == 0 ? "today" : $"{w} d"
        };
    }

    public static (string Status, string Tone) StatusFor(PurchaseOrder o, User me)
    {
        if (o.Stage == Stage.Approved) return ("Approved", "ok");
        if (o.Stage == Stage.Withdrawn) return ("Withdrawn", "grey");
        if (o.Stage == Stage.ReturnedToRequester) return o.AssigneeId == me.Id ? ("Rejected · fix it", "bad") : ("Rejected", "bad");
        // Same wording for everyone ("Waiting: finance"); orders waiting for this person keep the small dot and the To do filter.
        return ($"Waiting: {WorkflowService.ShortStatus(o.Stage).ToLowerInvariant()}", o.AssigneeId == me.Id ? "warn" : "grey");
    }
}
