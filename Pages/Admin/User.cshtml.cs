using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using PoApproval.Data;
using PoApproval.Models;
using PoApproval.Services;

namespace PoApproval.Pages.Admin;

// Manage one account. Every action asks "Are you sure?" and is written to the audit log.
public class UserModel : PageModel
{
    private readonly DataStore _store;
    private readonly AccountService _accounts;
    private readonly CurrentUser _current;

    public User? Target { get; private set; }
    public List<AuditEntry> Activity { get; private set; } = new();
    public string? Error { get; private set; }
    public bool IsMe => Target?.Id == _current.User?.Id;

    public UserModel(DataStore store, AccountService accounts, CurrentUser current)
    {
        _store = store;
        _accounts = accounts;
        _current = current;
    }

    public IActionResult OnGet(int id) => Load(id) ? Page() : NotFound();

    public IActionResult OnPostRole(int id, Role role, string? department) =>
        Run(id, () => { _accounts.ChangeRole(_current.User!, id, role, department); return "Role changed. They have been signed out and their open tasks moved if needed."; });

    public IActionResult OnPostAdmin(int id, bool makeAdmin) =>
        Run(id, () => { _accounts.SetAdmin(_current.User!, id, makeAdmin); return makeAdmin ? "Admin rights given. All admins were told." : "Admin rights removed. All admins were told."; });

    public IActionResult OnPostStatus(int id, AccountStatus status, string? reason, DateTime? until) =>
        Run(id, () =>
        {
            _accounts.SetStatus(_current.User!, id, status, reason, until);
            return status switch
            {
                AccountStatus.Suspended => "Account suspended. They were signed out and can’t sign in until reactivated.",
                AccountStatus.Removed => "Removed from the system. Their history is kept and the account can be restored.",
                _ => "Account reactivated. They can sign in again."
            };
        });

    public Task<IActionResult> OnPostResetAsync(int id) =>
        RunAsync(id, async () =>
        {
            var temp = await _accounts.ResetPasswordAsync(_current.User!, id);
            TempData["TempPassword"] = $"{Target?.Name ?? "this person"}|{temp}";
            return "Password reset. They were signed out.";
        });

    public Task<IActionResult> OnPostUnlockAsync(int id) =>
        RunAsync(id, async () => { await _accounts.UnlockAsync(_current.User!, id); return "Account unlocked."; });

    private async Task<IActionResult> RunAsync(int id, Func<Task<string>> action)
    {
        if (!Load(id)) return NotFound();
        try
        {
            TempData["Message"] = await action();
            return RedirectToPage(new { id });
        }
        catch (WorkflowException ex)
        {
            Error = ex.Message;
            Load(id);
            return Page();
        }
    }

    private IActionResult Run(int id, Func<string> action)
    {
        if (!Load(id)) return NotFound();
        try
        {
            TempData["Message"] = action();
            return RedirectToPage(new { id });
        }
        catch (WorkflowException ex)
        {
            Error = ex.Message;
            Load(id);
            return Page();
        }
    }

    private bool Load(int id)
    {
        (Target, Activity) = _store.Read(d => (
            d.Users.FirstOrDefault(u => u.Id == id),
            d.Audit.Where(a => a.UserId == id || a.Details.Contains(d.Users.First(u => u.Id == id).Name)).OrderByDescending(a => a.Id).Take(15).ToList()));
        return Target != null;
    }
}
