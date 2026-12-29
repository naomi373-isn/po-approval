using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace PoApproval.Pages.Requests;

// Old links (emails, bookmarks) to one order open it on the main screen.
public class ViewModel : PageModel
{
    public IActionResult OnGet(int id) => RedirectToPage("/Orders", new { id });
}
