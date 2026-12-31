using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using PoApproval.Data;
using PoApproval.Models;
using PoApproval.Services;

namespace PoApproval.Pages.Admin;

// Admin › Emails: every email the app has made, whether it was sent, and why not. Failed ones can be sent again.
public class EmailsModel : PageModel
{
    private readonly DataStore _store;
    private readonly CurrentUser _current;
    public EmailOptions Email { get; }

    public EmailsModel(DataStore store, CurrentUser current, EmailOptions email)
    {
        _store = store;
        _current = current;
        Email = email;
    }

    public string Show { get; private set; } = "all";
    public Dictionary<string, int> Counts { get; private set; } = new();
    public List<Notification> Mails { get; private set; } = new();

    public void OnGet(string? show)
    {
        Show = show is "pending" or "sent" or "failed" or "stored" ? show : "all";
        var all = _store.Read(d => d.Notifications.OrderByDescending(n => n.Id).ToList());
        Counts = new()
        {
            ["all"] = all.Count,
            ["pending"] = all.Count(n => n.Status == MailStatus.Pending),
            ["sent"] = all.Count(n => n.Status == MailStatus.Sent),
            ["failed"] = all.Count(n => n.Status == MailStatus.Failed),
            ["stored"] = all.Count(n => n.Status == MailStatus.Stored),
        };
        Mails = all.Where(n => Show == "all" || n.Status.ToString().Equals(Show, StringComparison.OrdinalIgnoreCase)).Take(200).ToList();
    }

    public IActionResult OnPostRetry(int id)
    {
        EmailDispatcher.Retry(_store, id, _current.User!);
        TempData["Message"] = "The email will be sent again within a minute.";
        return RedirectToPage(new { show = "failed" });
    }
}
