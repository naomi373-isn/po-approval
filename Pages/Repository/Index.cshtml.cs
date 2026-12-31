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

    // Download the folder as it is shown (same filters, same visibility) as a CSV file for Excel.
    public IActionResult OnGetExport(string? folder, string? dept, string? q)
    {
        var me = _current.User;
        if (me == null) return RedirectToPage("/Login");
        var orders = Select(me, folder, dept, q).Where(o => WorkflowService.FolderOf(o) == Folder).OrderByDescending(o => o.Id).ToList();
        var csv = new System.Text.StringBuilder();
        csv.AppendLine("PO,Supplier,Department,Requester,Currency,Excl. VAT,Incl. VAT,Status,Submitted,Finished");
        foreach (var o in orders)
            csv.AppendLine(string.Join(",", Cell(o.Number), Cell(o.SupplierName), Cell(o.Department), Cell(o.RequesterName), Cell(o.Currency),
                o.Subtotal.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture), o.Total.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture),
                Cell(WorkflowService.FolderOf(o)), o.CreatedAt.ToString("yyyy-MM-dd HH:mm"), o.FinishedAt?.ToString("yyyy-MM-dd HH:mm") ?? ""));
        _store.Write(d => { DataStore.Log(d, me, "Repository exported", $"{Folder}: {orders.Count} order(s)"); return 0; });
        var bytes = System.Text.Encoding.UTF8.GetPreamble().Concat(System.Text.Encoding.UTF8.GetBytes(csv.ToString())).ToArray();
        return File(bytes, "text/csv", $"purchase-orders-{Folder.ToLowerInvariant().Replace(' ', '-')}-{DateTime.Now:yyyyMMdd}.csv");
    }

    // Quotes every value; a value starting with = + - @ is prefixed with ' so Excel never runs it as a formula.
    private static string Cell(string? v)
    {
        v ??= "";
        if (v.Length > 0 && "=+-@\t\r".Contains(v[0])) v = "'" + v;
        return "\"" + v.Replace("\"", "\"\"") + "\"";
    }

    private List<PurchaseOrder> Select(User me, string? folder, string? dept, string? q)
    {
        IsAdmin = me.HasAdminRights;
        Folder = WorkflowService.Folders.FirstOrDefault(f => f.Equals(folder, StringComparison.OrdinalIgnoreCase)) ?? WorkflowService.Folders[0];
        Dept = Departments.All.Contains(dept ?? "") ? dept : null;
        Query = string.IsNullOrWhiteSpace(q) ? null : q.Trim();
        return _store.Read(d => d.Orders.Where(o => IsAdmin || o.CanBeSeenBy(me)).ToList())
            .Where(o => Dept == null || o.Department == Dept)
            .Where(o => Query == null || o.Number.Contains(Query, StringComparison.OrdinalIgnoreCase)
                        || o.SupplierName.Contains(Query, StringComparison.OrdinalIgnoreCase)
                        || o.RequesterName.Contains(Query, StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    public IActionResult OnGet(string? folder, string? dept, string? q)
    {
        var me = _current.User;
        if (me == null) return RedirectToPage("/Login");
        var visible = Select(me, folder, dept, q);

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
