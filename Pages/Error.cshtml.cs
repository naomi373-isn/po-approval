using System.Diagnostics;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace PoApproval.Pages;

// Friendly error pages: "not found", "too many attempts", and "something went wrong" (with a reference to quote).
// Details of the error are written to the log, never shown on the page.
[ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
[IgnoreAntiforgeryToken]
public class ErrorModel : PageModel
{
    private readonly ILogger<ErrorModel> _logger;
    public ErrorModel(ILogger<ErrorModel> logger) => _logger = logger;

    public int Code { get; private set; } = 500;
    public string Reference { get; private set; } = "";

    public void OnGet(int? code) => Handle(code);
    public void OnPost(int? code) => Handle(code);

    private void Handle(int? code)
    {
        Code = code ?? 500;
        Reference = Activity.Current?.Id ?? HttpContext.TraceIdentifier;
        var error = HttpContext.Features.Get<IExceptionHandlerPathFeature>();
        if (error != null)
            _logger.LogError(error.Error, "Unhandled error on {Path} (ref {Reference})", error.Path, Reference);
        if (code.HasValue) Response.StatusCode = code.Value;
    }
}
