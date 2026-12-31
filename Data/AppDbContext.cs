using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using PoApproval.Models;

namespace PoApproval.Data;

// The SQLite database. Identity's tables (AspNetUsers, ...) plus the app's own tables:
//
//   PurchaseOrders   one row per order
//   LineItems        the items of each order
//   HistoryEntries   every action on an order (never changed or deleted)
//   Issues           the fields flagged by approvers, with their status
//   Notifications    the simulated emails
//   AuditLog         who did what, when
//   FormVersions     every published version of the form (and the admin's draft)
//   Suppliers        known suppliers, for the suggestions on the form
//   AppMeta          one row: the next PO, email and audit numbers
public class AppDbContext : IdentityDbContext<User, IdentityRole<int>, int>
{
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

    public DbSet<PurchaseOrder> Orders => Set<PurchaseOrder>();
    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<AuditEntry> Audit => Set<AuditEntry>();
    public DbSet<FormRecord> Forms => Set<FormRecord>();
    public DbSet<SupplierRecord> Suppliers => Set<SupplierRecord>();
    public DbSet<AppMeta> Meta => Set<AppMeta>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        base.OnModelCreating(b);   // Identity's tables first

        b.Entity<User>(e =>
        {
            e.Property(u => u.Name).HasMaxLength(120);
            e.Property(u => u.Department).HasMaxLength(40);
            // Worked out from other columns, not stored:
            e.Ignore(u => u.LockedUntil);
            e.Ignore(u => u.IsActive);
            e.Ignore(u => u.HasAdminRights);
            e.Ignore(u => u.StatusText);
            e.Ignore(u => u.RoleText);
            e.Ignore(u => u.IsAway);
        });

        b.Entity<PurchaseOrder>(e =>
        {
            e.ToTable("PurchaseOrders");
            e.HasKey(p => p.Id);
            e.Property(p => p.Id).ValueGeneratedNever();                 // PO numbers come from AppMeta
            // Worked out in the background, not stored:
            e.Ignore(p => p.Subtotal);
            e.Ignore(p => p.Vat);
            e.Ignore(p => p.Total);
            e.Ignore(p => p.Number);
            e.Ignore(p => p.TotalText);
            e.Ignore(p => p.VatPercent);
            e.Ignore(p => p.OpenIssues);
            e.Ignore(p => p.WaitingSince);
            e.Ignore(p => p.IsFinished);
            e.Ignore(p => p.IsWithReviewer);
            e.Property(p => p.Answers).HasConversion(JsonColumn.Converter<Dictionary<string, List<string>>>(), JsonColumn.Comparer<Dictionary<string, List<string>>>());
            e.Property(p => p.LastChanges).HasConversion(JsonColumn.Converter<List<FieldChange>>(), JsonColumn.Comparer<List<FieldChange>>());

            e.OwnsMany(p => p.Lines, l =>
            {
                l.ToTable("LineItems");
                l.WithOwner().HasForeignKey("PurchaseOrderId");
                l.Property<int>("Id");
                l.HasKey("Id");
                l.Ignore(x => x.LineTotal);
            });

            e.OwnsMany(p => p.History, h =>
            {
                h.ToTable("HistoryEntries");
                h.WithOwner().HasForeignKey("PurchaseOrderId");
                h.Property<int>("Id");
                h.HasKey("Id");
                h.Property(x => x.Annotations).HasConversion(JsonColumn.Converter<List<Annotation>>(), JsonColumn.Comparer<List<Annotation>>());
                h.Property(x => x.Checks).HasConversion(JsonColumn.Converter<List<IssueCheck>>(), JsonColumn.Comparer<List<IssueCheck>>());
                h.Property(x => x.Changes).HasConversion(JsonColumn.Converter<List<FieldChange>>(), JsonColumn.Comparer<List<FieldChange>>());
            });

            e.OwnsMany(p => p.Issues, i =>
            {
                i.ToTable("Issues");
                i.WithOwner().HasForeignKey("PurchaseOrderId");
                i.HasKey("PurchaseOrderId", nameof(Issue.Id));               // numbered per order
                i.Property(x => x.Id).ValueGeneratedNever();
            });
        });

        b.Entity<Notification>(e =>
        {
            e.ToTable("Notifications");
            e.Property(n => n.Id).ValueGeneratedNever();
            e.HasIndex(n => n.ToUserId);
        });

        b.Entity<AuditEntry>(e =>
        {
            e.ToTable("AuditLog");
            e.Property(a => a.Id).ValueGeneratedNever();
        });

        b.Entity<FormRecord>(e => e.ToTable("FormVersions"));
        b.Entity<SupplierRecord>(e => { e.ToTable("Suppliers"); e.HasKey(s => s.Name); });
        b.Entity<AppMeta>(e => { e.ToTable("AppMeta"); e.Property(m => m.Id).ValueGeneratedNever(); });
    }
}

// One version of the form (or the admin's draft). The form's structure is a small document, stored as JSON.
public class FormRecord
{
    public int Id { get; set; }
    public int Version { get; set; }
    public bool IsDraft { get; set; }
    public string Json { get; set; } = "";
}

public class SupplierRecord
{
    public string Name { get; set; } = "";
}

// The running numbers (one row, Id = 1).
public class AppMeta
{
    public int Id { get; set; } = 1;
    public int NextOrderId { get; set; } = 1;
    public int NextAuditId { get; set; } = 1;
    public int NextNotificationId { get; set; } = 1;
}

// Small lists inside a row (the answers to admin-added fields, the notes of one history step, ...) are stored as JSON text.
public static class JsonColumn
{
    public static readonly JsonSerializerOptions Options = new() { Converters = { new JsonStringEnumConverter() } };

    public static ValueConverter<T, string> Converter<T>() where T : class, new() =>
        new(v => Write(v), s => Read<T>(s));

    // Lets EF notice when a list or dictionary inside a row was changed.
    public static ValueComparer<T> Comparer<T>() where T : class, new() =>
        new((a, b) => Write(a) == Write(b), v => Write(v).GetHashCode(), v => Read<T>(Write(v)));

    public static string Write<T>(T? value) => JsonSerializer.Serialize(value, Options);

    public static T Read<T>(string? text) where T : class, new() =>
        string.IsNullOrEmpty(text) ? new T() : JsonSerializer.Deserialize<T>(text, Options) ?? new T();
}
