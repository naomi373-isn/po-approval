using System.Globalization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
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
var email = builder.Configuration.GetSection("Email").Get<EmailOptions>() ?? new EmailOptions();
builder.Services.AddSingleton(email);
var backup = builder.Configuration.GetSection("Backup").Get<BackupOptions>() ?? new BackupOptions();
builder.Services.AddSingleton(backup);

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

// Email: queued by the workflow, sent in the background (see Services/Email.cs). Off unless Email:Enabled = true.
builder.Services.AddSingleton<IEmailSender, SmtpEmailSender>();
builder.Services.AddHostedService<EmailDispatcher>();

// Nightly database copies (Admin › Backups).
builder.Services.AddSingleton<BackupService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<BackupService>());

// Daily reminders for overdue approvals, and handing tasks back when someone's leave ends.
builder.Services.AddHostedService<ReminderService>();

// Health check for monitors and load balancers: GET /healthz
builder.Services.AddHealthChecks().AddCheck<DatabaseHealthCheck>("database");

// Sign-in cookies are encrypted with keys kept in App_Data/keys, so people stay signed in after a restart or update.
builder.Services.AddDataProtection()
    .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(dataFolder, "keys")))
    .SetApplicationName("PoApproval");

// Slow down password guessing: at most 10 sign-in attempts a minute from one address (on top of the account lockout).
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.AddPolicy("login", ctx => HttpMethods.IsPost(ctx.Request.Method)
        ? RateLimitPartition.GetFixedWindowLimiter(ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 })
        : RateLimitPartition.GetNoLimiter("get"));
    o.OnRejected = (ctx, _) => { ctx.HttpContext.Response.Redirect("/Error?code=429"); return ValueTask.CompletedTask; };
});

// Behind a reverse proxy (IIS, nginx, Azure App Service, a load balancer): set ReverseProxy=true so the app sees
// the visitor's real address and https.
var behindProxy = builder.Configuration.GetValue<bool>("ReverseProxy");
if (behindProxy)
{
    builder.Services.Configure<ForwardedHeadersOptions>(o =>
    {
        o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
        o.KnownNetworks.Clear();
        o.KnownProxies.Clear();
    });
}

// Sign-in and "who may open which page".
builder.Services.AddPoAuth();
builder.Services.AddRazorPages(o =>
{
    o.Conventions.AllowAnonymousToPage("/Login");
    o.Conventions.AllowAnonymousToPage("/AccessDenied");
    o.Conventions.AllowAnonymousToPage("/Error");
    o.Conventions.AuthorizeFolder("/Admin", Policies.Admin);       // admins only
    o.Conventions.AddPageApplicationModelConvention("/Login", m => m.EndpointMetadata.Add(new EnableRateLimitingAttribute("login")));
});

// Outside Development, cookies only travel over https.
if (!builder.Environment.IsDevelopment())
{
    builder.Services.PostConfigure<CookieAuthenticationOptions>(IdentityConstants.ApplicationScheme, o => o.Cookie.SecurePolicy = CookieSecurePolicy.Always);
    builder.Services.AddAntiforgery(o => o.Cookie.SecurePolicy = CookieSecurePolicy.Always);
}

var app = builder.Build();

// First run: create the database and tables, then the accounts.
// Development: the demo accounts (see LOGINS.md). Anywhere else: only one admin with a one-time password.
using (var scope = app.Services.CreateScope())
{
    var firstAdminPassword = await Seeder.RunAsync(scope.ServiceProvider, demo: app.Environment.IsDevelopment());
    if (firstAdminPassword != null)
        Console.WriteLine($"\n*** First admin created. Sign in as admin@po.local with temporary password: {firstAdminPassword}\n*** You must change it at first sign-in. It is not shown again.\n");
}

if (behindProxy) app.UseForwardedHeaders();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error");
    app.UseHsts();
    app.UseHttpsRedirection();
}
app.UseStatusCodePagesWithReExecute("/Error", "?code={0}");   // friendly 404 / 403 / 429 pages

app.Use(async (ctx, next) =>
{
    // Browser protections on every response. Scripts and styles only from this site (signatures are data: images).
    var h = ctx.Response.Headers;
    h["X-Content-Type-Options"] = "nosniff";
    h["X-Frame-Options"] = "DENY";
    h["Referrer-Policy"] = "same-origin";
    h["Permissions-Policy"] = "camera=(), microphone=(), geolocation=(), payment=()";
    h["Content-Security-Policy"] = "default-src 'self'; img-src 'self' data:; style-src 'self' 'unsafe-inline'; " +
                                   "script-src 'self' 'unsafe-inline'; font-src 'self'; connect-src 'self'; " +
                                   "frame-ancestors 'none'; base-uri 'self'; form-action 'self'; object-src 'none'";
    await next();
});

app.UseStaticFiles();
app.UseRouting();
app.UseRateLimiter();
app.UseAuthentication();
app.UseForcedPasswordChange();
app.UseAuthorization();
app.MapRazorPages();
app.MapHealthChecks("/healthz").AllowAnonymous();

app.Run();
