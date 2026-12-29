using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using PoApproval.Data;
using PoApproval.Models;

namespace PoApproval.Security;

public static class Policies
{
    public const string Admin = "Admin";
}

public static class AuthSetup
{
    // ASP.NET Core Identity: accounts in SQLite, hashed passwords, lockout, and a secure sign-in cookie.
    public static void AddPoAuth(this IServiceCollection services)
    {
        services.AddIdentity<User, IdentityRole<int>>(o =>
            {
                // Password rules: at least 10 characters, with upper case, lower case, a number and a symbol.
                o.Password.RequiredLength = 10;
                o.Password.RequireUppercase = true;
                o.Password.RequireLowercase = true;
                o.Password.RequireDigit = true;
                o.Password.RequireNonAlphanumeric = true;

                // 5 wrong passwords in a row lock the account for 15 minutes.
                o.Lockout.MaxFailedAccessAttempts = 5;
                o.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
                o.Lockout.AllowedForNewUsers = true;

                o.User.RequireUniqueEmail = true;
                o.SignIn.RequireConfirmedAccount = false;   // accounts are created by an admin
                o.SignIn.RequireConfirmedEmail = false;
            })
            .AddEntityFrameworkStores<AppDbContext>()
            .AddClaimsPrincipalFactory<PoClaimsFactory>();

        services.ConfigureApplicationCookie(o =>
        {
            o.LoginPath = "/Login";
            o.LogoutPath = "/Logout";
            o.AccessDeniedPath = "/AccessDenied";
            o.ExpireTimeSpan = TimeSpan.FromHours(8);     // a working day
            o.SlidingExpiration = true;
            o.Cookie.Name = "po.auth";
            o.Cookie.HttpOnly = true;                     // scripts can't read it
            o.Cookie.SameSite = SameSiteMode.Strict;
            o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
        });

        // On every request, check the account's security stamp. When an admin changes someone's role, admin rights,
        // password or status, the stamp changes and that person's open sessions end at once.
        services.Configure<SecurityStampValidatorOptions>(o => o.ValidationInterval = TimeSpan.Zero);

        services.AddAuthorization(o =>
        {
            // Every page needs a signed-in person, unless it is marked as open (sign-in page, errors).
            o.FallbackPolicy = new Microsoft.AspNetCore.Authorization.AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build();
            o.AddPolicy(Policies.Admin, p => p.RequireRole("Admin"));
        });
    }

    // New and reset accounts must choose their own password before they can do anything else.
    public static IApplicationBuilder UseForcedPasswordChange(this IApplicationBuilder app) => app.Use(async (ctx, next) =>
    {
        if (ctx.User.Identity?.IsAuthenticated == true)
        {
            var path = ctx.Request.Path.Value ?? "";
            var allowed = path.StartsWith("/Account/ChangePassword", StringComparison.OrdinalIgnoreCase)
                       || path.StartsWith("/Logout", StringComparison.OrdinalIgnoreCase)
                       || path.StartsWith("/lib/") || path.StartsWith("/css/") || path.StartsWith("/js/");
            if (!allowed && int.TryParse(ctx.User.FindFirstValue(ClaimTypes.NameIdentifier), out var id))
            {
                var store = ctx.RequestServices.GetRequiredService<DataStore>();
                if (store.Read(d => d.Users.Any(u => u.Id == id && u.MustChangePassword)))
                {
                    ctx.Response.Redirect("/Account/ChangePassword");
                    return;
                }
            }
        }
        await next();
    });
}

// What goes into the sign-in cookie: Identity's claims (id, email, security stamp) plus the person's role,
// and "Admin" when they have admin rights (used to protect the /Admin pages).
public class PoClaimsFactory : UserClaimsPrincipalFactory<User, IdentityRole<int>>
{
    public PoClaimsFactory(UserManager<User> users, RoleManager<IdentityRole<int>> roles, IOptions<IdentityOptions> options)
        : base(users, roles, options) { }

    protected override async Task<ClaimsIdentity> GenerateClaimsAsync(User user)
    {
        var identity = await base.GenerateClaimsAsync(user);
        identity.AddClaim(new Claim("display_name", user.Name));
        identity.AddClaim(new Claim(Options.ClaimsIdentity.RoleClaimType, user.Role.ToString()));
        if (user.HasAdminRights) identity.AddClaim(new Claim(Options.ClaimsIdentity.RoleClaimType, "Admin"));
        return identity;
    }
}
