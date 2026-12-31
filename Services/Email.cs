using System.Net;
using System.Net.Mail;
using PoApproval.Data;
using PoApproval.Models;

namespace PoApproval.Services;

// appsettings.json "Email" section. Off by default: emails are then only kept in the app ("My emails").
// Turn on in production with your SMTP server (Office 365, Gmail Workspace, SendGrid, your mail relay…).
// Keep the password out of appsettings.json: set it as an environment variable Email__Password, or in user secrets.
public class EmailOptions
{
    public bool Enabled { get; set; }
    public string Host { get; set; } = "";
    public int Port { get; set; } = 587;
    public bool UseSsl { get; set; } = true;          // STARTTLS on 587, SSL on 465
    public string? User { get; set; }
    public string? Password { get; set; }
    public string From { get; set; } = "";
    public string FromName { get; set; } = "PO Approvals";
    public string? PublicUrl { get; set; }             // e.g. https://po.isn.co.za — used for links in emails
    public int MaxAttempts { get; set; } = 5;

    public string? Link(string path) =>
        string.IsNullOrWhiteSpace(PublicUrl) ? null : PublicUrl.TrimEnd('/') + path;

    public string? Problem() =>
        !Enabled ? null
        : string.IsNullOrWhiteSpace(Host) ? "Email:Host is empty"
        : string.IsNullOrWhiteSpace(From) ? "Email:From is empty"
        : null;
}

public interface IEmailSender
{
    Task SendAsync(string to, string subject, string body, CancellationToken ct);
}

public class SmtpEmailSender : IEmailSender
{
    private readonly EmailOptions _o;
    public SmtpEmailSender(EmailOptions o) => _o = o;

    public async Task SendAsync(string to, string subject, string body, CancellationToken ct)
    {
        using var client = new SmtpClient(_o.Host, _o.Port) { EnableSsl = _o.UseSsl, DeliveryMethod = SmtpDeliveryMethod.Network, Timeout = 30_000 };
        if (!string.IsNullOrEmpty(_o.User)) client.Credentials = new NetworkCredential(_o.User, _o.Password);
        using var msg = new MailMessage(new MailAddress(_o.From, _o.FromName), new MailAddress(to))
        {
            Subject = subject,
            Body = body,
            IsBodyHtml = false
        };
        await client.SendMailAsync(msg, ct);
    }
}

// Sends queued emails in the background, every 20 seconds. A failed email is tried again later
// (after 1, 5, 15 and 60 minutes); after MaxAttempts it is marked Failed and shown to admins.
// Sending happens outside the database lock; only the status update is a (short) write.
public class EmailDispatcher : BackgroundService
{
    private static readonly TimeSpan[] Backoff = { TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(15), TimeSpan.FromMinutes(60) };
    private readonly DataStore _store;
    private readonly IEmailSender _sender;
    private readonly EmailOptions _o;
    private readonly ILogger<EmailDispatcher> _log;

    public EmailDispatcher(DataStore store, IEmailSender sender, EmailOptions o, ILogger<EmailDispatcher> log)
    {
        _store = store;
        _sender = sender;
        _o = o;
        _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        if (!_o.Enabled) { _log.LogInformation("Email sending is off (Email:Enabled = false). Emails are kept in the app only."); return; }
        if (_o.Problem() is { } p) { _log.LogError("Email sending is on but not set up: {Problem}. No emails will be sent.", p); return; }

        while (!stop.IsCancellationRequested)
        {
            try { await SendDueAsync(stop); }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { break; }
            catch (Exception ex) { _log.LogError(ex, "Email dispatcher failed; trying again shortly."); }
            try { await Task.Delay(TimeSpan.FromSeconds(20), stop); } catch (OperationCanceledException) { break; }
        }
    }

    private async Task SendDueAsync(CancellationToken stop)
    {
        var now = DateTime.Now;
        var due = _store.Read(d => d.Notifications
            .Where(n => n.Status == MailStatus.Pending && (n.NextAttemptAt == null || n.NextAttemptAt <= now))
            .OrderBy(n => n.Id).Take(25)
            .Select(n => (n.Id, n.To, n.Subject, n.Body)).ToList());

        foreach (var (id, to, subject, body) in due)
        {
            string? error = null;
            try { await _sender.SendAsync(to, subject, body, stop); }
            catch (Exception ex) when (ex is not OperationCanceledException) { error = ex.GetBaseException().Message; }

            _store.Write(d =>
            {
                var n = d.Notifications.FirstOrDefault(x => x.Id == id);
                if (n == null) return 0;
                n.Attempts++;
                if (error == null)
                {
                    n.Status = MailStatus.Sent; n.SentAt = DateTime.Now; n.LastError = null; n.NextAttemptAt = null;
                }
                else
                {
                    n.LastError = error.Length > 500 ? error[..500] : error;
                    if (n.Attempts >= _o.MaxAttempts) n.Status = MailStatus.Failed;
                    else n.NextAttemptAt = DateTime.Now + Backoff[Math.Min(n.Attempts - 1, Backoff.Length - 1)];
                }
                return 0;
            });
            if (error != null) _log.LogWarning("Email {Id} to {To} failed: {Error}", id, to, error);
        }
    }

    // Admin: send a failed email again.
    public static void Retry(DataStore store, int id, User admin) => store.Write(d =>
    {
        var n = d.Notifications.FirstOrDefault(x => x.Id == id && x.Status == MailStatus.Failed);
        if (n == null) return 0;
        n.Status = MailStatus.Pending; n.Attempts = 0; n.NextAttemptAt = null;
        DataStore.Log(d, admin, "Email retried", $"#{id} to {n.To}");
        return 0;
    });
}
