using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PoApproval.Models;

namespace PoApproval.Data;

// The app's access to the SQLite database.
//
//  Read  : works on an in-memory copy of the data, refreshed after every change (fast; pages read often).
//  Write : loads the data from the database, applies the change, and saves it in ONE transaction.
//          If a rule fails half-way (an exception), nothing is saved and nothing changes.
//
// Sign-in data (passwords, lockout) is changed by ASP.NET Core Identity directly; call Refresh() afterwards.
public class DataStore
{
    private readonly IDbContextFactory<AppDbContext> _factory;
    private readonly object _lock = new();
    private AppData? _cache;

    public DataStore(IDbContextFactory<AppDbContext> factory) => _factory = factory;

    public T Read<T>(Func<AppData, T> read)
    {
        lock (_lock)
        {
            _cache ??= LoadSnapshot();
            return read(_cache);
        }
    }

    public T Write<T>(Func<AppData, T> change)
    {
        lock (_lock)
        {
            using var db = _factory.CreateDbContext();
            using var tx = db.Database.BeginTransaction();
            var meta = db.Meta.Single(m => m.Id == 1);
            var forms = db.Forms.ToList();
            var d = Load(db, meta, forms, tracked: true);

            var result = change(d);   // may throw: then nothing below runs and the transaction rolls back

            Persist(db, d, meta, forms);
            db.SaveChanges();
            tx.Commit();
            _cache = null;            // re-read on the next Read
            return result;
        }
    }

    // After Identity changed a user (password, lockout, sign-in), so Read sees it.
    public void Refresh()
    {
        lock (_lock) _cache = null;
    }

    // Add a line to the audit log (call inside Write).
    public static void Log(AppData d, User? by, string action, string details) =>
        d.Audit.Add(new AuditEntry { Id = d.NextAuditId++, UserId = by?.Id, UserName = by?.Name ?? "Unknown", Action = action, Details = details });

    // ---------- Loading ----------

    private AppData LoadSnapshot()
    {
        using var db = _factory.CreateDbContext();
        var meta = db.Meta.AsNoTracking().Single(m => m.Id == 1);
        var forms = db.Forms.AsNoTracking().ToList();
        return Load(db, meta, forms, tracked: false);
    }

    private static AppData Load(AppDbContext db, AppMeta meta, List<FormRecord> forms, bool tracked)
    {
        IQueryable<TEntity> Q<TEntity>(DbSet<TEntity> set) where TEntity : class => tracked ? (IQueryable<TEntity>)set : set.AsNoTracking();

        return new AppData
        {
            Users = Q(db.Users).OrderBy(u => u.Id).ToList(),
            Orders = Q(db.Orders).OrderBy(o => o.Id).ToList(),   // line items, history and flags come with each order
            Notifications = Q(db.Notifications).OrderBy(n => n.Id).ToList(),
            Audit = Q(db.Audit).OrderBy(a => a.Id).ToList(),
            Suppliers = db.Suppliers.AsNoTracking().OrderBy(s => s.Name).Select(s => s.Name).ToList(),
            FormVersions = forms.Where(f => !f.IsDraft).OrderBy(f => f.Version).Select(f => ReadForm(f.Json)).ToList(),
            FormDraft = forms.Where(f => f.IsDraft).Select(f => ReadForm(f.Json)).FirstOrDefault(),
            NextOrderId = meta.NextOrderId,
            NextAuditId = meta.NextAuditId,
            NextNotificationId = meta.NextNotificationId,
        };
    }

    // ---------- Saving ----------
    // Changes to rows that were loaded are noticed by EF automatically.
    // New rows (added to the lists during the change) are added here.

    private static void Persist(AppDbContext db, AppData d, AppMeta meta, List<FormRecord> forms)
    {
        foreach (var u in d.Users.Where(u => db.Entry(u).State == EntityState.Detached)) db.Users.Add(u);
        foreach (var o in d.Orders.Where(o => db.Entry(o).State == EntityState.Detached)) db.Orders.Add(o);
        foreach (var n in d.Notifications.Where(n => db.Entry(n).State == EntityState.Detached)) db.Notifications.Add(n);
        foreach (var a in d.Audit.Where(a => db.Entry(a).State == EntityState.Detached)) db.Audit.Add(a);

        var knownSuppliers = db.Suppliers.Select(s => s.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var s in d.Suppliers.Distinct(StringComparer.OrdinalIgnoreCase).Where(s => !knownSuppliers.Contains(s)))
            db.Suppliers.Add(new SupplierRecord { Name = s });

        // Form versions are never changed once published: only new ones are added.
        var published = forms.Where(f => !f.IsDraft).Select(f => f.Version).ToHashSet();
        foreach (var v in d.FormVersions.Where(v => !published.Contains(v.Version)))
            db.Forms.Add(new FormRecord { Version = v.Version, IsDraft = false, Json = WriteForm(v) });

        // The draft: added, changed or removed.
        var draftRow = forms.FirstOrDefault(f => f.IsDraft);
        if (d.FormDraft == null && draftRow != null) db.Forms.Remove(draftRow);
        else if (d.FormDraft != null && draftRow == null) db.Forms.Add(new FormRecord { Version = d.FormDraft.Version, IsDraft = true, Json = WriteForm(d.FormDraft) });
        else if (d.FormDraft != null && draftRow != null)
        {
            draftRow.Version = d.FormDraft.Version;
            draftRow.Json = WriteForm(d.FormDraft);
        }

        meta.NextOrderId = d.NextOrderId;
        meta.NextAuditId = d.NextAuditId;
        meta.NextNotificationId = d.NextNotificationId;
    }

    private static string WriteForm(FormSchema f) => JsonSerializer.Serialize(f, JsonColumn.Options);
    private static FormSchema ReadForm(string json) => JsonSerializer.Deserialize<FormSchema>(json, JsonColumn.Options) ?? DefaultForm.Create();
}
