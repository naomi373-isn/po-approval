using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using PoApproval.Data;
using PoApproval.Models;
using PoApproval.Services;

namespace PoApproval.Pages.Requests;

// A clean, printable copy of one order: details, totals, and who approved what, when (with signatures).
// "Save as PDF" in the browser's print box makes the PDF. Same visibility rule as everywhere else.
public class PrintModel : PageModel
{
    private readonly DataStore _store;
    private readonly CurrentUser _current;
    public PurchaseOrder Order { get; private set; } = null!;
    public bool HideApprovals { get; private set; }

    public PrintModel(DataStore store, CurrentUser current)
    {
        _store = store;
        _current = current;
    }

    public IActionResult OnGet(int id)
    {
        var me = _current.User;
        if (me == null) return RedirectToPage("/Login");
        var po = _store.Read(d => d.Orders.FirstOrDefault(o => o.Id == id));
        if (po == null) return NotFound();
        if (!po.CanBeSeenBy(me) && !Permissions.CanAdminister(me)) return Forbid();
        Order = po;
        HideApprovals = po.HidesApprovalsFrom(me);
        return Page();
    }
}
