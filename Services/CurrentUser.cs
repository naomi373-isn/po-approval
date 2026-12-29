using System.Security.Claims;
using PoApproval.Data;
using PoApproval.Models;

namespace PoApproval.Services;

// The signed-in person, read fresh from the data on every request
// (so a changed role or a deactivated account takes effect at once).
public class CurrentUser
{
    public User? User { get; }

    public CurrentUser(IHttpContextAccessor http, DataStore store)
    {
        var principal = http.HttpContext?.User;
        if (principal?.Identity?.IsAuthenticated != true) return;
        if (int.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out var id))
            User = store.Read(d => d.Users.FirstOrDefault(u => u.Id == id && u.IsActive));
    }
}
