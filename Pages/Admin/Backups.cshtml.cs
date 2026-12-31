using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using PoApproval.Data;
using PoApproval.Services;

namespace PoApproval.Pages.Admin;

// Admin › Backups: nightly copies of the database, plus "Back up now" and download.
public class BackupsModel : PageModel
{
    private readonly BackupService _backups;
    private readonly DataStore _store;
    private readonly CurrentUser _current;
    public BackupOptions Options { get; }
    public IReadOnlyList<BackupService.BackupFile> Files { get; private set; } = Array.Empty<BackupService.BackupFile>();

    public BackupsModel(BackupService backups, BackupOptions options, DataStore store, CurrentUser current)
    {
        _backups = backups;
        Options = options;
        _store = store;
        _current = current;
    }

    public void OnGet() => Files = _backups.List();

    public async Task<IActionResult> OnPostNowAsync()
    {
        var file = await _backups.BackUpNowAsync($"by {_current.User!.Name}");
        _store.Write(d => { DataStore.Log(d, _current.User, "Backup made", file.Name); return 0; });
        TempData["Message"] = $"Backup made: {file.Name}";
        return RedirectToPage();
    }

    public IActionResult OnGetDownload(string name)
    {
        var path = _backups.PathOf(name);
        if (path == null) return NotFound();
        _store.Write(d => { DataStore.Log(d, _current.User, "Backup downloaded", name); return 0; });
        return PhysicalFile(Path.GetFullPath(path), "application/octet-stream", name);
    }
}
