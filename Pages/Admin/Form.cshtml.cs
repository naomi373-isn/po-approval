using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using PoApproval.Data;
using PoApproval.Models;
using PoApproval.Services;

namespace PoApproval.Pages.Admin;

// The form builder. Admins change the structure of the purchase order form here:
// rename, move, add or remove sections and fields, then publish it as a new version.
public class FormModel : PageModel
{
    private readonly DataStore _store;
    private readonly FormService _forms;
    private readonly CurrentUser _current;

    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    public FormSchema Working { get; private set; } = DefaultForm.Create();   // the draft, or the live form if there is no draft
    public FormSchema Live { get; private set; } = DefaultForm.Create();
    public bool HasDraft { get; private set; }
    public List<FormSchema> Versions { get; private set; } = new();
    public List<string> Problems { get; private set; } = new();

    public FormModel(DataStore store, FormService forms, CurrentUser current)
    {
        _store = store;
        _forms = forms;
        _current = current;
    }

    public void OnGet() => Load();

    public IActionResult OnPostSave(string? schema) => Run(schema, s => { _forms.SaveDraft(_current.User!, s); return "Draft saved. Requesters still see the live form until you publish."; });

    public IActionResult OnPostPublish(string? schema, string? note) =>
        Run(schema, s => { var v = _forms.Publish(_current.User!, s, note); return $"Version {v.Version} is now live. New requests use it; existing orders keep their own version."; });

    public IActionResult OnPostDiscard() => Run(null, _ => { _forms.DiscardDraft(_current.User!); return "Draft discarded. The live form is unchanged."; });

    public IActionResult OnPostRestore(int version) =>
        Run(null, _ => { _forms.RestoreToDraft(_current.User!, version); return $"Version {version} loaded into the draft. Check it, then publish it to make it live."; });

    private IActionResult Run(string? schemaJson, Func<FormSchema, string> action)
    {
        FormSchema? schema = null;
        try
        {
            if (schemaJson != null)
            {
                schema = JsonSerializer.Deserialize<FormSchema>(schemaJson, Json) ?? throw new WorkflowException("The form could not be read.");
                foreach (var f in schema.AllFields) f.Options = f.Options.Select(o => o.Trim()).Where(o => o.Length > 0).ToList();
            }
            TempData["Message"] = action(schema!);
            return RedirectToPage();
        }
        catch (Exception ex) when (ex is WorkflowException or JsonException)
        {
            Problems = ex.Message.Split(". ", StringSplitOptions.RemoveEmptyEntries).Select(p => p.TrimEnd('.') + ".").ToList();
            Load();
            if (schema != null) Working = schema;   // keep the admin's unsaved work on screen
            return Page();
        }
    }

    private void Load()
    {
        (Working, Live, HasDraft, Versions) = _store.Read(d => (
            (d.FormDraft ?? d.LiveForm).Copy(), d.LiveForm.Copy(), d.FormDraft != null,
            d.FormVersions.OrderByDescending(v => v.Version).Select(v => v.Copy()).ToList()));
    }
}
