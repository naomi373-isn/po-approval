using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using PoApproval.Data;

namespace PoApproval.Services;

// appsettings.json "Backup" section.
public class BackupOptions
{
    public bool Enabled { get; set; } = true;
    public string Folder { get; set; } = "App_Data/backups";
    public int Keep { get; set; } = 14;               // daily copies kept
    public int Hour { get; set; } = 1;                // local time of the nightly copy (01:00)
}

// Copies of the database. A copy is made with SQLite's "VACUUM INTO", which is safe while the app is in use.
public class BackupService : BackgroundService
{
    private readonly IDbContextFactory<AppDbContext> _factory;
    private readonly BackupOptions _o;
    private readonly ILogger<BackupService> _log;
    private static readonly SemaphoreSlim Gate = new(1, 1);

    public BackupService(IDbContextFactory<AppDbContext> factory, BackupOptions o, ILogger<BackupService> log)
    {
        _factory = factory;
        _o = o;
        _log = log;
    }

    public record BackupFile(string Name, long Bytes, DateTime At);

    public IReadOnlyList<BackupFile> List()
    {
        if (!Directory.Exists(_o.Folder)) return Array.Empty<BackupFile>();
        return new DirectoryInfo(_o.Folder).GetFiles("po-*.db")
            .OrderByDescending(f => f.LastWriteTime)
            .Select(f => new BackupFile(f.Name, f.Length, f.LastWriteTime)).ToList();
    }

    // Only names this service made, inside the backup folder (no paths from the browser).
    public string? PathOf(string name) =>
        List().Any(f => f.Name == name) ? Path.Combine(_o.Folder, name) : null;

    public async Task<BackupFile> BackUpNowAsync(string reason, CancellationToken ct = default)
    {
        await Gate.WaitAsync(ct);
        try
        {
            Directory.CreateDirectory(_o.Folder);
            var name = $"po-{DateTime.Now:yyyyMMdd-HHmmss}.db";
            var path = Path.GetFullPath(Path.Combine(_o.Folder, name)).Replace("'", "''");
            await using (var db = await _factory.CreateDbContextAsync(ct))
            {
                var conn = db.Database.GetDbConnection();
                await conn.OpenAsync(ct);
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = $"VACUUM INTO '{path}'";
                await cmd.ExecuteNonQueryAsync(ct);
            }
            foreach (var old in List().Skip(Math.Max(1, _o.Keep))) File.Delete(Path.Combine(_o.Folder, old.Name));
            _log.LogInformation("Database backup made ({Reason}): {Name}", reason, name);
            return List().First(f => f.Name == name);
        }
        finally
        {
            Gate.Release();
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        if (!_o.Enabled) return;
        while (!stop.IsCancellationRequested)
        {
            try
            {
                // One copy a day: at the set hour, or straight away if today's is missing and that hour has passed.
                var last = List().FirstOrDefault();
                if (DateTime.Now.Hour >= _o.Hour && (last == null || last.At.Date < DateTime.Today))
                    await BackUpNowAsync("nightly", stop);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { break; }
            catch (Exception ex) { _log.LogError(ex, "Nightly backup failed."); }
            try { await Task.Delay(TimeSpan.FromMinutes(15), stop); } catch (OperationCanceledException) { break; }
        }
    }
}

// GET /healthz: 200 "Healthy" when the database answers. For load balancers and uptime monitors.
public class DatabaseHealthCheck : IHealthCheck
{
    private readonly IDbContextFactory<AppDbContext> _factory;
    public DatabaseHealthCheck(IDbContextFactory<AppDbContext> factory) => _factory = factory;

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken ct = default)
    {
        try
        {
            await using var db = await _factory.CreateDbContextAsync(ct);
            return await db.Database.CanConnectAsync(ct) ? HealthCheckResult.Healthy() : HealthCheckResult.Unhealthy("database unreachable");
        }
        catch (Exception ex)
        {
            return HealthCheckResult.Unhealthy("database error", ex);
        }
    }
}

// Every 30 minutes: remind approvers of overdue orders (once a day each, working days from 08:00) and hand tasks back
// to people whose "away" period has ended. All the rules are in WorkflowService.SendReminders.
public class ReminderService : BackgroundService
{
    private readonly WorkflowService _workflow;
    private readonly ILogger<ReminderService> _log;

    public ReminderService(WorkflowService workflow, ILogger<ReminderService> log)
    {
        _workflow = workflow;
        _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(30), stop); } catch (OperationCanceledException) { return; }
        while (!stop.IsCancellationRequested)
        {
            try
            {
                var sent = _workflow.SendReminders();
                if (sent > 0) _log.LogInformation("Sent {Count} overdue reminder(s).", sent);
            }
            catch (Exception ex) { _log.LogError(ex, "Reminder run failed; trying again later."); }
            try { await Task.Delay(TimeSpan.FromMinutes(30), stop); } catch (OperationCanceledException) { break; }
        }
    }
}
