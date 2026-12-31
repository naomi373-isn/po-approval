using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using PoApproval.Data;
using PoApproval.Services;

namespace PoApproval.Pages.Account;

// Saves or removes the signed-in person's default signature (called from the signature popup).
// Only their own; the picture is checked the same way as any signature.
public class SignatureModel : PageModel
{
    private readonly DataStore _store;
    private readonly CurrentUser _current;

    public SignatureModel(DataStore store, CurrentUser current)
    {
        _store = store;
        _current = current;
    }

    public IActionResult OnGet() => RedirectToPage("/Account/Index");

    public IActionResult OnPostSave(string? signature)
    {
        var me = _current.User;
        if (me == null) return Unauthorized();
        if (!Signatures.IsValid(signature)) return BadRequest(new { error = "Not a valid signature." });
        _store.Write(d =>
        {
            var u = d.Users.First(x => x.Id == me.Id);
            u.DefaultSignature = signature;
            DataStore.Log(d, u, "Default signature saved", "");
            return 0;
        });
        return new JsonResult(new { ok = true });
    }

    public IActionResult OnPostForget()
    {
        var me = _current.User;
        if (me == null) return Unauthorized();
        _store.Write(d =>
        {
            var u = d.Users.First(x => x.Id == me.Id);
            u.DefaultSignature = null;
            DataStore.Log(d, u, "Default signature removed", "");
            return 0;
        });
        return new JsonResult(new { ok = true });
    }
}
