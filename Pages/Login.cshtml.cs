using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using PoApproval.Services;

namespace PoApproval.Pages;

public class LoginModel : PageModel
{
    private readonly AccountService _accounts;
    private readonly IWebHostEnvironment _env;

    [BindProperty] public string? Email { get; set; }
    [BindProperty] public string? Password { get; set; }
    public string? Error { get; private set; }
    public string? ReturnUrl { get; private set; }

    // The demo accounts are only listed on the sign-in page while developing, never in production.
    public bool ShowDemoAccounts => _env.IsDevelopment();

    public LoginModel(AccountService accounts, IWebHostEnvironment env)
    {
        _accounts = accounts;
        _env = env;
    }

    public IActionResult OnGet(string? returnUrl)
    {
        if (User.Identity?.IsAuthenticated == true) return LocalRedirect(SafeUrl(returnUrl));
        ReturnUrl = returnUrl;
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(string? returnUrl)
    {
        ReturnUrl = returnUrl;
        try
        {
            var user = await _accounts.SignInAsync(Email, Password);   // Identity checks the password and sets the cookie
            return user.MustChangePassword ? RedirectToPage("/Account/ChangePassword") : LocalRedirect(SafeUrl(returnUrl));
        }
        catch (WorkflowException ex)
        {
            Error = ex.Message;
            Password = null;
            return Page();
        }
    }

    // Only allow going back to a page on this site (never to another website).
    private string SafeUrl(string? url) => !string.IsNullOrEmpty(url) && Url.IsLocalUrl(url) ? url : "/Orders";
}
