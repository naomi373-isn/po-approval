using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using PoApproval.Data;
using PoApproval.Models;
using PoApproval.Services;

namespace PoApproval.Pages.Repository;

// The repository: every stored form, filed in a folder by where it is.
//   Awaiting response · Rejected · Approved · Withdrawn
// Everyone sees the forms they may open; admins see all of them and are the only ones who can edit.
public class IndexModel : PageModel
{
    private readonly DataStore _store;
    private readonly CurrentUser _current;

    public record Doc(int Id, string Number, string Supplier, string Department, string Requester, string Amount, DateTime Date, DateTime Changed, string ChangedBy, bool EditedByAdmin);

    public string Folder { get; private set; } = WorkflowService.Folders[0];
    public string? Dept { get; private set; }
    public string? Query { get; private set; }
    public Dictionary<string, int> Counts { get; private set; } = new();
    public List<Doc> Docs { get; private set; } = new();
    public bool IsAdmin { get; private set; }

    public IndexModel(DataStore store, CurrentUser current)
    {
        _store = store;
        _current = current;
    }

    public IActionResult OnGet(string? folder, string? dept, string? q)
    {
        var me = _current.User;
        if (me == null) return RedirectToPage("/Login");
        IsAdmin = me.HasAdminRights;
        Folder = WorkflowService.Folders.FirstOrDefault(f => f.Equals(folder, StringComparison.OrdinalIgnoreCase)) ?? WorkflowService.Folders[0];
        Dept = Departments.All.Contains(dept ?? "") ? dept : null;
        Query = string.IsNullOrWhiteSpace(q) ? null : q.Trim();

        var visible = _store.Read(d => d.Orders.Where(o => IsAdmin || o.CanBeSeenBy(me)).ToList())
            .Where(o => Dept == null || o.Department == Dept)
            .Where(o => Query == null || o.Number.Contains(Query, StringComparison.OrdinalIgnoreCase)
                        || o.SupplierName.Contains(Query, StringComparison.OrdinalIgnoreCase)
                        || o.RequesterName.Contains(Query, StringComparison.OrdinalIgnoreCase))
            .ToList();

        Counts = WorkflowService.Folders.ToDictionary(f => f, f => visible.Count(o => WorkflowService.FolderOf(o) == f));
        Docs = visible.Where(o => WorkflowService.FolderOf(o) == Folder)
            .Select(o =>
            {
                // While in approval, non-requesters don't see who decided last (approval privacy): show the requester's last step.
                var last = o.HidesApprovalsFrom(me) ? o.History.LastOrDefault(h => h.UserId == o.RequesterId) : o.History.LastOrDefault();
                return new Doc(o.Id, o.Number, string.IsNullOrWhiteSpace(o.SupplierName) ? "—" : o.SupplierName, o.Department, o.RequesterName,
                    o.TotalText, o.CreatedAt, last?.At ?? o.CreatedAt, last?.UserName ?? o.RequesterName,
                    o.History.Any(h => h.Outcome == Outcome.AdminEdited));
            })
            .OrderByDescending(x => x.Changed)
            .ToList();
        return Page();
    }
}
