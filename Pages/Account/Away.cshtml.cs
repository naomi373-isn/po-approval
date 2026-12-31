using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using PoApproval.Services;

namespace PoApproval.Pages.Account;

// "I'm away": an approver hands their approvals to a colleague until a date (from My account).
public class AwayModel : PageModel
{
    private readonly WorkflowService _workflow;
    private readonly CurrentUser _current;

    public AwayModel(WorkflowService workflow, CurrentUser current)
    {
        _workflow = workflow;
        _current = current;
    }

    public IActionResult OnGet() => RedirectToPage("/Account/Index");

    public IActionResult OnPost(DateTime? until, int? delegateId, bool back)
    {
        var me = _current.User;
        if (me == null) return RedirectToPage("/Login");
        try
        {
            _workflow.SetAway(me, back ? null : until, delegateId);
            TempData["Message"] = back ? "Welcome back. Your approvals come to you again." : "Saved. While you are away, your approvals go to your stand-in.";
        }
        catch (WorkflowException ex)
        {
            TempData["Error"] = ex.Message;
        }
        return RedirectToPage("/Account/Index");
    }
}
