using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using PoApproval.Services;

namespace PoApproval.Pages;

// Signing out is a POST (with the anti-forgery check), so another website can't sign you out.
public class LogoutModel : PageModel
{
    private readonly AccountService _accounts;
    private readonly CurrentUser _current;

    public LogoutModel(AccountService accounts, CurrentUser current)
    {
        _accounts = accounts;
        _current = current;
    }

    public IActionResult OnGet() => RedirectToPage("/Orders");

    public async Task<IActionResult> OnPostAsync()
    {
        await _accounts.SignOutAsync(_current.User);
        return RedirectToPage("/Login");
    }
}
