using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using PoApproval.Data;
using PoApproval.Models;
using PoApproval.Services;

namespace PoApproval.Pages.Admin;

public class UsersModel : PageModel
{
    private readonly DataStore _store;
    private readonly AccountService _accounts;
    private readonly CurrentUser _current;

    public List<User> Users { get; private set; } = new();
    public string? Error { get; private set; }

    public UsersModel(DataStore store, AccountService accounts, CurrentUser current)
    {
        _store = store;
        _accounts = accounts;
        _current = current;
    }

    public bool ShowRemoved { get; private set; }
    public int RemovedCount { get; private set; }

    public void OnGet(bool removed = false)
    {
        ShowRemoved = removed;
        Load();
    }

    public async Task<IActionResult> OnPostCreateAsync(string? name, string? email, Role role, string? department, bool makeAdmin)
    {
        try
        {
            var (user, temp) = await _accounts.CreateAsync(_current.User!, name, email, role, department, makeAdmin);
            TempData["TempPassword"] = $"{user.Name} <{user.Email}>|{temp}";
            TempData["Message"] = $"Account created for {user.Name}.";
            return RedirectToPage();
        }
        catch (WorkflowException ex)
        {
            Error = ex.Message;
            Load();
            return Page();
        }
    }

    private void Load()
    {
        (Users, RemovedCount) = _store.Read(d => (
            d.Users.Where(u => ShowRemoved || u.Status != AccountStatus.Removed)
                   .OrderBy(u => u.Status).ThenBy(u => u.Role).ThenBy(u => u.Name).ToList(),
            d.Users.Count(u => u.Status == AccountStatus.Removed)));
    }
}
