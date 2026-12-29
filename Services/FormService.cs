using PoApproval.Data;
using PoApproval.Models;

namespace PoApproval.Services;

// Changing the structure of the purchase order form (admins only).
//  - Changes are saved as a DRAFT first; nothing changes for requesters until the admin PUBLISHES.
//  - Publishing creates a new version. Orders already filled in keep their own version.
//  - Any older version can be loaded back into the draft and published again.
//  - Strict checks (FormRules) refuse any form that would break the process.
public class FormService
{
    private readonly DataStore _store;

    public FormService(DataStore store) => _store = store;

    public FormSchema GetDraftOrLive() => _store.Read(d => (d.FormDraft ?? d.LiveForm).Copy());

    public void SaveDraft(User admin, FormSchema draft)
    {
        RequireAdmin(admin);
        _store.Write(d =>
        {
            Check(draft, d);
            draft.Version = d.LiveForm.Version + 1;
            draft.PublishedAt = null;
            draft.PublishedBy = null;
            d.FormDraft = draft;
            DataStore.Log(d, admin, "Form draft saved", Summary(d.LiveForm, draft));
            return 0;
        });
    }

    public FormSchema Publish(User admin, FormSchema draft, string? note)
    {
        RequireAdmin(admin);
        note = (note ?? "").Trim();
        if (note.Length < 3) throw new WorkflowException("Write a short note about what changed, for the version history.");
        return _store.Write(d =>
        {
            Check(draft, d);
            var summary = Summary(d.LiveForm, draft);
            draft.Version = d.LiveForm.Version + 1;
            draft.PublishedAt = DateTime.Now;
            draft.PublishedBy = admin.Name;
            draft.Note = note;
            d.FormVersions.Add(draft);
            d.FormDraft = null;
            DataStore.Log(d, admin, "Form published", $"Version {draft.Version}: {note}. {summary}");
            return draft;
        });
    }

    public void DiscardDraft(User admin)
    {
        RequireAdmin(admin);
        _store.Write(d =>
        {
            if (d.FormDraft == null) throw new WorkflowException("There is no draft to discard.");
            d.FormDraft = null;
            DataStore.Log(d, admin, "Form draft discarded", "");
            return 0;
        });
    }

    // Load an older version into the draft (it still has to be published).
    public void RestoreToDraft(User admin, int version)
    {
        RequireAdmin(admin);
        _store.Write(d =>
        {
            var old = d.FormVersions.FirstOrDefault(f => f.Version == version) ?? throw new WorkflowException("That version doesn’t exist.");
            var draft = old.Copy();
            draft.Version = d.LiveForm.Version + 1;
            draft.PublishedAt = null;
            draft.PublishedBy = null;
            d.FormDraft = draft;
            DataStore.Log(d, admin, "Form version loaded into draft", $"Version {version}");
            return 0;
        });
    }

    private static void Check(FormSchema draft, AppData d)
    {
        var problems = FormRules.Problems(draft, d.LiveForm);
        // Built-in fields keep the same id across versions (fields the live form doesn't know are also checked against older versions).
        foreach (var f in draft.AllFields.Where(f => f.IsBuiltIn))
            if (d.FormVersions.SelectMany(v => v.AllFields).FirstOrDefault(x => x.Key == f.Key) is { } known && known.Type != f.Type)
                problems.Add($"“{f.Label}” can’t change type.");
        if (problems.Count > 0) throw new WorkflowException(string.Join(" ", problems.Distinct()));
    }

    private static void RequireAdmin(User u)
    {
        if (!Permissions.CanEditForm(u)) throw new WorkflowException("Only an admin can change the form.");
    }

    // A short "what changed" line for the audit log.
    private static string Summary(FormSchema before, FormSchema after)
    {
        var b = before.AllFields.ToDictionary(f => f.Key);
        var a = after.AllFields.ToDictionary(f => f.Key);
        var added = a.Keys.Except(b.Keys).Select(k => a[k].Label).ToList();
        var removed = b.Keys.Except(a.Keys).Select(k => b[k].Label).ToList();
        var renamed = a.Keys.Intersect(b.Keys).Where(k => a[k].Label != b[k].Label).Select(k => $"{b[k].Label} → {a[k].Label}").ToList();
        var parts = new List<string>();
        if (added.Count > 0) parts.Add("Added: " + string.Join(", ", added));
        if (removed.Count > 0) parts.Add("Removed: " + string.Join(", ", removed));
        if (renamed.Count > 0) parts.Add("Renamed: " + string.Join(", ", renamed));
        return parts.Count == 0 ? "Layout or settings changed." : string.Join(". ", parts) + ".";
    }
}
