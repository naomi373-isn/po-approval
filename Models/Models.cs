using System.Text.Json.Serialization;

namespace PoApproval.Models;

// Who a person is in the approval process.
public enum Role
{
    Requester,
    DepartmentManager,
    FinanceManager,
    Director
}

// Where a purchase order is right now. The amount (incl. VAT) picks the approvers:
//   up to 5,000          -> the department's manager
//   5,001 to 50,000      -> the finance manager
//   over 50,000          -> the finance manager, then the director
// A rejection at any step returns it to the requester, who fixes and resubmits it (or withdraws it).
public enum Stage
{
    ManagerReview,         // up to 5,000: the department's manager
    FinanceReview,         // over 5,000: the finance manager
    DirectorReview,        // over 50,000: the director, after finance
    ReturnedToRequester,   // rejected: only the requester can fix it (or withdraw it)
    Approved,              // finished: filed
    Withdrawn              // finished: the requester stopped it
}

// What an approver decided.
public enum ReviewAction
{
    Approve,    // on to the next approver, or finished
    Reject      // back to the requester, with a reason
}

// What happened at a step. Kept in the history.
public enum Outcome
{
    Submitted,
    Resubmitted,
    Approved,
    Rejected,
    Withdrawn,
    AdminEdited      // an admin changed a stored form (with a reason); logged before → after
}

public static class Departments
{
    public static readonly string[] All = { "Operations", "Finance", "IT" };
}

// ---------- Permissions (who may do what) ----------
// One place for every "who can do what" rule. Pages and policies use these.
public static class Permissions
{
    // Only requesters raise purchase orders. Managers, the finance manager and the director approve; they never request.
    public static bool CanCreateRequest(User u) => u.IsActive && u.Role == Role.Requester;

    // Approvers' order list shows only what is waiting for them; everything else is in the Repository and History.
    public static bool IsApprover(User u) => u.Role != Role.Requester;

    // May propose a change to the form settings (e.g. add a currency).

    // May approve someone else's proposed change: the second pair of eyes.

    // The Admin section: users, all orders, audit log.
    public static bool CanAdminister(User u) => u.HasAdminRights;

    // Add people, suspend them (e.g. on leave), remove them from the system or restore them.
    public static bool CanManagePeople(User u) => u.HasAdminRights;

    // Change the structure of the purchase order form.
    public static bool CanEditForm(User u) => u.HasAdminRights;

    // The plain-English list shown on "My account" and in Admin > Roles & permissions.
    public static List<string> Describe(User u)
    {
        var list = new List<string>();
        switch (u.Role)
        {
            case Role.Requester:
                list.Add("Raise purchase orders and follow your own requests");
                list.Add("Make the requested changes and resubmit, or withdraw your own orders");
                break;
            case Role.DepartmentManager:
                list.Add($"Approve or reject {u.Department} orders up to 5,000");
                break;
            case Role.FinanceManager:
                list.Add("Approve or reject orders over 5,000");
                list.Add("Approve or reject Finance department orders up to 5,000 (you are its manager)");
                break;
            case Role.Director:
                list.Add("Approve or reject orders over 50,000, after finance");
                break;
        }
        if (u.Role != Role.Requester)
        {
            list.Add("See the orders waiting for you; past orders are in the Repository");
        }
        if (u.HasAdminRights)
        {
            list.Add("Admin: see every purchase order (read only)");
            list.Add("Admin: add people, change roles, reset passwords");
            list.Add("Admin: suspend people (e.g. on leave), remove them from the system, or restore them");
            list.Add("Admin: change the purchase order form (add, rename, move or remove fields)");
            list.Add("Admin: make other people admins, or remove admin rights");
            list.Add("Admin: read the audit log");
        }
        return list;
    }
}

// ---------- Currencies: the options of the form's Currency field (changed in the form builder) ----------
public static class CurrencyNames
{
    private static readonly Dictionary<string, string> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ZAR"] = "South African rand", ["USD"] = "US dollar", ["EUR"] = "Euro", ["GBP"] = "British pound",
        ["BWP"] = "Botswana pula", ["NAD"] = "Namibian dollar", ["AUD"] = "Australian dollar", ["CNY"] = "Chinese yuan",
        ["JPY"] = "Japanese yen", ["KES"] = "Kenyan shilling", ["CHF"] = "Swiss franc", ["CAD"] = "Canadian dollar",
    };

    public static readonly List<string> Default = new() { "ZAR", "USD", "EUR", "GBP", "BWP", "NAD" };

    public static string Name(string code) => Names.TryGetValue(code, out var n) ? n : code;
}

// ---------- The form ----------

// A person who can sign in. Built on ASP.NET Core Identity's user, which already holds:
//   Id, UserName (= email), Email, PasswordHash, SecurityStamp, AccessFailedCount, LockoutEnd.
// Identity hashes passwords, counts wrong passwords and locks the account; this class adds the app's own details.
public class User : Microsoft.AspNetCore.Identity.IdentityUser<int>
{
    public string Name { get; set; } = "";
    public Role Role { get; set; }
    public string? Department { get; set; }             // only for department managers
    public bool IsAdmin { get; set; }                   // extra admin right (the Director always has it, see HasAdminRights)

    // ----- Account status -----
    public AccountStatus Status { get; set; } = AccountStatus.Active;
    public string? StatusReason { get; set; }           // why it was suspended or removed
    public DateTime? SuspendedUntil { get; set; }       // expected return date (for leave); reactivating is still a manual step
    public DateTime? StatusChangedAt { get; set; }
    public string? StatusChangedBy { get; set; }
    // Away (leave, travel): while away, tasks for this person go to the delegate. Ends on its own after AwayUntil.
    public DateTime? AwayUntil { get; set; }
    public int? DelegateId { get; set; }
    public bool IsAway => AwayUntil is DateTime until && until.Date >= DateTime.Today;

    public string? DefaultSignature { get; set; }          // "Use as my default signature" (PNG data URL); filled in on every signature field
    public bool MustChangePassword { get; set; } = true; // new accounts and reset passwords must be changed at first sign-in
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public DateTime? LastSignInAt { get; set; }

    // Locked after 5 wrong passwords (Identity's lockout), shown as local time.
    public DateTime? LockedUntil => LockoutEnd is { } end && end > DateTimeOffset.Now ? end.LocalDateTime : null;

    // Only Active accounts can sign in or hold tasks.
    [JsonIgnore] public bool IsActive => Status == AccountStatus.Active;

    // The Director always has admin rights. Anyone else has them only if an admin gave them.
    [JsonIgnore] public bool HasAdminRights => IsActive && (IsAdmin || Role == Role.Director);

    [JsonIgnore] public string StatusText => Status switch
    {
        AccountStatus.Suspended => SuspendedUntil is { } u ? $"Suspended until {u:d MMM yyyy}" : "Suspended",
        AccountStatus.Removed => "Removed from the system",
        _ => "Active"
    };

    [JsonIgnore] public string RoleText => Role switch
    {
        Role.DepartmentManager => $"{Department} department manager",
        Role.FinanceManager => "Finance manager",
        Role.Director => "Director",
        _ => "Requester"
    };
}

public enum AccountStatus
{
    Active,      // can sign in and work
    Suspended,   // temporarily blocked, e.g. on leave. Can be reactivated.
    Removed      // no longer part of the system: can't sign in, hidden from lists. History is kept; can be restored.
}

// Everything important that happens, for the admin's audit log.
public class AuditEntry
{
    public int Id { get; set; }
    public DateTime At { get; set; } = DateTime.Now;
    public int? UserId { get; set; }
    public string UserName { get; set; } = "";
    public string Action { get; set; } = "";
    public string Details { get; set; } = "";
}

public class LineItem
{
    public string Description { get; set; } = "";
    public int Quantity { get; set; }
    public decimal UnitAmount { get; set; }

    [JsonIgnore]
    public decimal LineTotal => Math.Round(Quantity * UnitAmount, 2, MidpointRounding.AwayFromZero);
}

// The status of an error someone found on the form.
public enum IssueStatus
{
    Open,        // still an error: the order cannot be approved
    Fixed,       // the reviewer confirmed the correction
    NotAnError   // (older data) marked by mistake
}

// An error found on one part of the form. It stays Open until a later reviewer checks it.
public class Issue
{
    public int Id { get; set; }
    public string Section { get; set; } = "";          // the field's key (see FormSchema)
    public string Label { get; set; } = "";            // the field's name when the error was found
    public string Comment { get; set; } = "";
    public int RaisedById { get; set; }
    public string RaisedByName { get; set; } = "";
    public string RaisedStep { get; set; } = "";
    public int RaisedRevision { get; set; }
    public DateTime RaisedAt { get; set; } = DateTime.Now;

    public IssueStatus Status { get; set; } = IssueStatus.Open;
    public string? CheckedByName { get; set; }
    public string? CheckedStep { get; set; }
    public DateTime? CheckedAt { get; set; }
    public int TimesConfirmed { get; set; }            // how often a later reviewer said "still wrong"
}

// For the history log: what a reviewer decided about an earlier issue.
public class IssueCheck
{
    public int IssueId { get; set; }
    public string Section { get; set; } = "";
    public string Label { get; set; } = "";
    public string Comment { get; set; } = "";
    public string Result { get; set; } = "";           // "Fixed", "Not an error", "Still wrong"
}

// A comment on one part of the form (kept in the history as "new issue raised").
public class Annotation
{
    public string Section { get; set; } = "";   // field key
    public string Label { get; set; } = "";     // field name at the time
    public string Note { get; set; } = "";
}

// One value the requester changed in a correction: shown to the next reviewer and kept in the history.
public class FieldChange
{
    public string Key { get; set; } = "";       // field key
    public string Label { get; set; } = "";
    public string Before { get; set; } = "";
    public string After { get; set; } = "";
}

// One action, kept forever: who did what, when.
public class HistoryEntry
{
    public int Revision { get; set; }
    public Stage Stage { get; set; }
    public string StepName { get; set; } = "";
    public int UserId { get; set; }
    public string UserName { get; set; } = "";
    public Outcome Outcome { get; set; }
    public List<Annotation> Annotations { get; set; } = new();   // new issues raised at this step
    public List<IssueCheck> Checks { get; set; } = new();        // earlier issues checked at this step
    public List<FieldChange> Changes { get; set; } = new();      // what the requester changed (corrections)
    public string? Comment { get; set; }
    public string? RoleText { get; set; }                        // e.g. "Finance manager", at the time
    public string? Signature { get; set; }                       // PNG data URL: approvals and rejections are signed
    public bool RestartedApprovals { get; set; }                 // a correction changed the money, so approvals start again
    public DateTime At { get; set; } = DateTime.Now;
}

public class PurchaseOrder
{
    public int Id { get; set; }
    public int RequesterId { get; set; }
    public string RequesterName { get; set; } = "";
    public string RequesterEmail { get; set; } = "";
    public string SupplierName { get; set; } = "";
    public string Department { get; set; } = "";
    public DateTime NeededBy { get; set; }                                      // the order date (defaults to today)
    public string Currency { get; set; } = "ZAR";
    public List<LineItem> Lines { get; set; } = new();
    public decimal VatRate { get; set; } = 0.15m;                               // fixed when the order is submitted

    public string? RequesterSignature { get; set; }                             // PNG data URL
    public DateTime? RequesterSignedAt { get; set; }

    public int FormVersion { get; set; } = 1;                                   // the form structure it was filled in on
    public Dictionary<string, List<string>> Answers { get; set; } = new();     // answers to the fields admins added

    public int Revision { get; set; } = 1;
    public Stage Stage { get; set; }
    public int? AssigneeId { get; set; }
    public Stage? SentBackFrom { get; set; }               // the step that sent it back: a correction returns there
    public int ApprovalsFromRevision { get; set; } = 1;    // approvals given on this version or later still count
    public List<FieldChange> LastChanges { get; set; } = new();   // the latest correction, for the next reviewer
    public List<HistoryEntry> History { get; set; } = new();
    public List<Issue> Issues { get; set; } = new();
    public int NextIssueId { get; set; } = 1;
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public DateTime? FinishedAt { get; set; }

    // When the current person got it (for "waiting 3 days" and overdue reminders), and the last reminder sent.
    public DateTime? AssignedAt { get; set; }
    public DateTime? RemindedAt { get; set; }
    public DateTime WaitingSince => AssignedAt ?? History.LastOrDefault()?.At ?? CreatedAt;

    // Money: every amount to two decimals. VAT is worked out on the subtotal.
    [JsonIgnore] public decimal Subtotal => Lines.Sum(l => l.LineTotal);
    [JsonIgnore] public decimal Vat => Math.Round(Subtotal * VatRate, 2, MidpointRounding.AwayFromZero);
    [JsonIgnore] public decimal Total => Subtotal + Vat;
    [JsonIgnore] public string Number => $"PO-{Id:0000}";
    [JsonIgnore] public string TotalText => $"{Currency} {Total:N2}";
    [JsonIgnore] public string VatPercent => $"{VatRate * 100:0.##}%";
    [JsonIgnore] public List<Issue> OpenIssues => Issues.Where(i => i.Status == IssueStatus.Open).ToList();
    [JsonIgnore] public bool IsFinished => Stage is Stage.Approved or Stage.Withdrawn;
    [JsonIgnore] public bool IsWithReviewer => Stage is Stage.ManagerReview or Stage.FinanceReview or Stage.DirectorReview;

    public List<Issue> IssuesFor(string section, bool openOnly = false) =>
        Issues.Where(i => i.Section == section && (!openOnly || i.Status == IssueStatus.Open)).ToList();

    // The approvals that still count (given on the current amounts).
    public List<HistoryEntry> SignOffs() =>
        History.Where(h => h.Outcome == Outcome.Approved && h.Revision >= ApprovalsFromRevision).ToList();

    // Approval privacy: while an order is still in progress, earlier approvals (who approved, when, signatures)
    // are hidden from everyone except the requester. The next approver decides on the order itself, not on who
    // already said yes. They are always in the History tab, and shown in full once the order is finished.
    public bool HidesApprovalsFrom(User? viewer) => !IsFinished && (viewer == null || viewer.Id != RequesterId);

    // Who may open this purchase order: the requester, the person it is with now,
    // and anyone who has already worked on it. Nobody else.
    public bool CanBeSeenBy(User user) =>
        RequesterId == user.Id || AssigneeId == user.Id || History.Any(h => h.UserId == user.Id);
}

// A simulated email. Each person sees only their own.
public enum MailStatus
{
    Stored = 0,    // kept in the app only ("My emails"): email sending is off, or it was made before sending was on
    Pending = 1,   // waiting to be sent (or to be tried again)
    Sent = 2,
    Failed = 3     // gave up after several tries; see LastError
}

public class Notification
{
    public int Id { get; set; }
    public int ToUserId { get; set; }
    public string To { get; set; } = "";
    public string Subject { get; set; } = "";
    public string Body { get; set; } = "";
    public DateTime At { get; set; } = DateTime.Now;

    // Delivery (email sending, see Services/EmailDispatcher.cs)
    public MailStatus Status { get; set; } = MailStatus.Stored;
    public int Attempts { get; set; }
    public DateTime? NextAttemptAt { get; set; }
    public DateTime? SentAt { get; set; }
    public string? LastError { get; set; }
}

public class AppData
{
    public const int CurrentDataVersion = 4;                     // 3 = amount picks the approver; reject returns to the requester
    public int DataVersion { get; set; } = CurrentDataVersion;
    public List<User> Users { get; set; } = new();
    public List<PurchaseOrder> Orders { get; set; } = new();
    public List<Notification> Notifications { get; set; } = new();
    public List<string> Suppliers { get; set; } = new();          // known suppliers, for the suggestions on the form
    public List<AuditEntry> Audit { get; set; } = new();
    public List<FormSchema> FormVersions { get; set; } = new();   // every published version; the last one is live
    public FormSchema? FormDraft { get; set; }                     // an admin's unpublished changes

    [JsonIgnore] public FormSchema LiveForm => FormVersions[^1];
    public FormSchema FormFor(PurchaseOrder po) => FormVersions.FirstOrDefault(f => f.Version == po.FormVersion) ?? LiveForm;
    public int NextOrderId { get; set; } = 1;
    public int NextAuditId { get; set; } = 1;
    public int NextNotificationId { get; set; } = 1;
}
