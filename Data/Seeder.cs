using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using PoApproval.Models;
using PoApproval.Security;

namespace PoApproval.Data;

// Creates the database the first time the app runs, and fills in what it needs to start.
public static class Seeder
{
    // Demo accounts (Development only). Their passwords are listed in LOGINS.md. Change them before real use.
    public static readonly (string Name, string Email, Role Role, string? Department, bool Admin, string Password)[] DemoAccounts =
    {
        ("Test Requester",       "requester@po.demo",   Role.Requester,         null,         false, "Requester#2026"),
        ("Second Requester",     "requester2@po.demo",  Role.Requester,         null,         false, "Requester2#2026"),
        ("Operations Manager",   "ops.manager@po.demo", Role.DepartmentManager, "Operations", false, "OpsManager#2026"),
        ("IT Manager",           "it.manager@po.demo",  Role.DepartmentManager, "IT",         false, "ItManager#2026"),
        ("Finance Manager",      "finance@po.demo",     Role.FinanceManager,    null,         false, "Finance#2026"),
        ("Director",             "director@po.demo",    Role.Director,          null,         true,  "Director#2026"),
    };

    public static readonly string[] StarterSuppliers = { "Build It", "Office National", "Makro Business", "Incredible Connection", "Takealot Business", "Waltons" };

    // Returns the first admin's temporary password when a new live (non-demo) system was just set up; otherwise null.
    public static async Task<string?> RunAsync(IServiceProvider services, bool demo)
    {
        var factory = services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using (var db = await factory.CreateDbContextAsync())
        {
            await db.Database.EnsureCreatedAsync();   // creates po.db and all tables the first time
            SchemaUpgrader.Run(db, services.GetRequiredService<ILoggerFactory>().CreateLogger("Database"));   // upgrades an older po.db
            if (!await db.Meta.AnyAsync())
            {
                db.Meta.Add(new AppMeta());
                await db.SaveChangesAsync();
            }
        }

        var users = services.GetRequiredService<UserManager<User>>();
        var store = services.GetRequiredService<DataStore>();
        string? firstAdminPassword = null;

        if (!await users.Users.AnyAsync())
        {
            if (demo)
            {
                foreach (var a in DemoAccounts)
                    await Create(users, new User { Name = a.Name, Email = a.Email, UserName = a.Email, Role = a.Role, Department = a.Department, IsAdmin = a.Admin, MustChangePassword = false }, a.Password);
            }
            else
            {
                // A live system starts with ONE admin and a random temporary password (shown once in the server log).
                firstAdminPassword = PasswordRules.Temporary();
                await Create(users, new User { Name = "Administrator", Email = "admin@po.local", UserName = "admin@po.local", Role = Role.Requester, IsAdmin = true, MustChangePassword = true }, firstAdminPassword);
            }
            store.Refresh();
            store.Write(d =>
            {
                DataStore.Log(d, null, "Set up", demo ? $"Created {d.Users.Count} demo accounts. The Director is the first admin." : "Created the first admin account (admin@po.local).");
                return 0;
            });
        }

        store.Write(d =>
        {
            if (d.FormVersions.Count == 0) d.FormVersions.Add(DefaultForm.Create());   // version 1 = the original form
            if (d.Suppliers.Count == 0) d.Suppliers.AddRange(StarterSuppliers);
            return 0;
        });
        return firstAdminPassword;
    }

    private static async Task Create(UserManager<User> users, User user, string password)
    {
        var result = await users.CreateAsync(user, password);
        if (!result.Succeeded)
            throw new InvalidOperationException($"Could not create {user.Email}: {string.Join(" ", result.Errors.Select(e => e.Description))}");
    }
}
