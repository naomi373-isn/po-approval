using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using PoApproval.Services;

namespace PoApproval.Pages.Account;

public class ChangePasswordModel : PageModel
{
    private readonly AccountService _accounts;
    private readonly CurrentUser _current;

    public bool Forced => _current.User?.MustChangePassword == true;
    public string? Error { get; private set; }

    public ChangePasswordModel(AccountService accounts, CurrentUser current)
    {
        _accounts = accounts;
        _current = current;
    }

    public void OnGet() { }

    public async Task<IActionResult> OnPostAsync(string? current, string? next, string? confirm)
    {
        if (_current.User == null) return RedirectToPage("/Login");
        try
        {
            // Identity changes the password, ends other sessions and keeps this one signed in.
            await _accounts.ChangePasswordAsync(_current.User, current, next, confirm);
            TempData["Message"] = "Your password has been changed.";
            return RedirectToPage("/Orders");
        }
        catch (WorkflowException ex)
        {
            Error = ex.Message;
            return Page();
        }
    }
}
