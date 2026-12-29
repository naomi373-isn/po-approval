using System.Globalization;
using Microsoft.EntityFrameworkCore;
using PoApproval.Data;
using PoApproval.Security;
using PoApproval.Services;

// Use "." for decimals everywhere, so amounts like 1250.50 work on any computer's regional settings.
CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.InvariantCulture;

var builder = WebApplication.CreateBuilder(args);

// Settings from appsettings.json ("Workflow" section).
var options = builder.Configuration.GetSection("Workflow").Get<WorkflowOptions>() ?? new WorkflowOptions();
var dataFolder = builder.Configuration["DataFolder"] ?? "App_Data";

builder.Services.AddSingleton(options);

// The SQLite database: App_Data/po.db (created on first run).
Directory.CreateDirectory(dataFolder);
var connection = builder.Configuration.GetConnectionString("Default") ?? $"Data Source={Path.Combine(dataFolder, "po.db")}";
builder.Services.AddDbContextFactory<AppDbContext>(o => o.UseSqlite(connection));
// Identity's stores need the context per request.
builder.Services.AddScoped(sp => sp.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContext());

builder.Services.AddSingleton<DataStore>();
builder.Services.AddSingleton<WorkflowService>();
builder.Services.AddSingleton<FormService>();
builder.Services.AddScoped<AccountService>();   // uses Identity's UserManager / SignInManager (per request)
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<CurrentUser>();

// Sign-in and "who may open which page".
builder.Services.AddPoAuth();
builder.Services.AddRazorPages(o =>
{
    o.Conventions.AllowAnonymousToPage("/Login");
    o.Conventions.AllowAnonymousToPage("/AccessDenied");
    o.Conventions.AllowAnonymousToPage("/Error");
    o.Conventions.AuthorizeFolder("/Admin", Policies.Admin);       // admins only
});

var app = builder.Build();

// First run: create the database and tables, then the accounts.
// Development: the demo accounts (see LOGINS.md). Anywhere else: only one admin with a one-time password.
using (var scope = app.Services.CreateScope())
{
    var firstAdminPassword = await Seeder.RunAsync(scope.ServiceProvider, demo: app.Environment.IsDevelopment());
    if (firstAdminPassword != null)
        Console.WriteLine($"\n*** First admin created. Sign in as admin@po.local with temporary password: {firstAdminPassword}\n*** You must change it at first sign-in. It is not shown again.\n");
}

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error");
    app.UseHsts();
}

app.Use(async (ctx, next) =>
{
    // Basic browser protections on every page.
    ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
    ctx.Response.Headers["X-Frame-Options"] = "DENY";
    ctx.Response.Headers["Referrer-Policy"] = "same-origin";
    await next();
});

app.UseStaticFiles();
app.UseRouting();
app.UseAuthentication();
app.UseForcedPasswordChange();
app.UseAuthorization();
app.MapRazorPages();

app.Run();
