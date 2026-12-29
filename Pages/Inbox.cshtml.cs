using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace PoApproval.Pages;

// The inbox is now the "Purchase orders" screen (list + detail).
public class InboxModel : PageModel
{
    public IActionResult OnGet() => RedirectToPage("/Orders");
}
