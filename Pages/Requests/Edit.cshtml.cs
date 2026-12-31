using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using PoApproval.Data;
using PoApproval.Models;
using PoApproval.Services;

namespace PoApproval.Pages.Requests;

// One page for both: a new request, and fixing a request that was sent back.
// Only the requester can edit, and only while the form is with them.
public class EditModel : PageModel
{
    private readonly DataStore _store;
    private readonly WorkflowService _workflow;
    private readonly CurrentUser _current;

    [BindProperty] public PoInput Input { get; set; } = new();
    public PurchaseOrder? Existing { get; private set; }
    // ?admin=1: an admin changing a stored form (any folder). Needs a reason; signatures are kept.
    [BindProperty(SupportsGet = true, Name = "admin")] public bool AdminMode { get; set; }
    public FormSchema Form { get; private set; } = DefaultForm.Create();          // the form to fill in
    public List<string> Answer(string key) => Input.Answers.GetValueOrDefault(key) ?? new();
    public User? Me => _current.User;
    public decimal ManagerLimit => _workflow.ManagerLimit;
    public decimal FinanceLimit => _workflow.FinanceLimit;
    public decimal VatRate => _workflow.VatRate;
    public bool LimitsIncludeVat => _workflow.LimitsIncludeVat;
    public string VatPercent => $"{_workflow.VatRate * 100:0.##}%";
    public List<string> Suppliers { get; private set; } = new();

    public EditModel(DataStore store, WorkflowService workflow, CurrentUser current)
    {
        _store = store;
        _workflow = workflow;
        _current = current;
    }

    public IActionResult OnGet(int? id)
    {
        if (Me == null) return RedirectToPage("/Login");
        if (id == null && !Permissions.CanCreateRequest(Me)) return NotARequester();
        if (id is int poId)
        {
            var check = LoadExisting(poId);
            if (check != null) return check;
            Input = new PoInput
            {
                RequesterName = Existing!.RequesterName,
                RequesterEmail = Existing.RequesterEmail,
                SupplierName = Existing.SupplierName,
                Department = Existing.Department,
                NeededBy = AdminMode || Existing.NeededBy >= DateTime.Today ? Existing.NeededBy : DateTime.Today,
                Currency = Existing.Currency,
                Lines = Existing.Lines.Select(l => new LineItem { Description = l.Description, Quantity = l.Quantity, UnitAmount = l.UnitAmount }).ToList(),
                Answers = Existing.Answers.ToDictionary(a => a.Key, a => a.Value.ToList())
            };
        }
        else
        {
            // Filled in from the account, like Laserfiche's current-user variables. The requester can change them.
            Input.RequesterName = Me.Name;
            Input.RequesterEmail = Me.Email ?? "";
        }
        LoadForm();
        EnsureOneLine();
        return Page();
    }

    public IActionResult OnPost(int? id)
    {
        if (Me == null) return RedirectToPage("/Login");
        if (id == null && !Permissions.CanCreateRequest(Me)) return NotARequester();
        Input.Answers = ReadAnswers();
        try
        {
            if (id is int poId)
            {
                var check = LoadExisting(poId);
                if (check != null) return check;
                if (AdminMode)
                {
                    _workflow.AdminEdit(poId, Me, Input, Input.Comment);
                    TempData["Message"] = $"{Existing!.Number} was changed. The change is in its History.";
                    return RedirectToPage("/Orders", new { id = poId, f = "all" });
                }
                _workflow.Resubmit(poId, Me, Input);
                TempData["Message"] = $"{Existing!.Number} was corrected and sent again.";
                return RedirectToPage("/Orders", new { id = poId });
            }

            var po = _workflow.Submit(Me, Input);
            TempData["Message"] = $"{po.Number} submitted. It is with the {_workflow.StepName(po)}.";
            return RedirectToPage("/Orders", new { id = po.Id });
        }
        catch (WorkflowException ex)
        {
            ModelState.AddModelError("", ex.Message);
            if (id is int poId2) LoadExisting(poId2);
            LoadForm();
            EnsureOneLine();
            return Page();
        }
    }

    // A new request uses the live form. A sent-back request keeps the form version it was filled in on.
    private void LoadForm()
    {
        (Form, Suppliers) = _store.Read(d => (
            (Existing != null ? d.FormFor(Existing) : d.LiveForm).Copy(),
            d.Suppliers.Concat(d.Orders.Select(o => o.SupplierName)).Where(x => !string.IsNullOrWhiteSpace(x))
                .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x).ToList()));
    }

    // Answers to admin-added fields arrive as answers[fieldKey] (several values for a checklist).
    private Dictionary<string, List<string>> ReadAnswers()
    {
        var result = new Dictionary<string, List<string>>();
        foreach (var (key, values) in Request.Form)
        {
            var m = System.Text.RegularExpressions.Regex.Match(key, @"^answers\[([A-Za-z][A-Za-z0-9_]{0,39})\]$");
            if (m.Success) result[m.Groups[1].Value] = values.Select(v => v ?? "").ToList();
        }
        return result;
    }

    // Managers, finance and the director approve orders; only requesters raise them.
    private IActionResult NotARequester()
    {
        TempData["Message"] = "Only requesters can raise purchase orders.";
        return RedirectToPage("/Orders");
    }

    private IActionResult? LoadExisting(int id)
    {
        Existing = _store.Read(d => d.Orders.FirstOrDefault(o => o.Id == id));
        if (Existing == null) return NotFound();
        if (AdminMode) return Me!.HasAdminRights ? null : Forbid();
        // Only the requester can edit, and only when it has been sent back to them.
        if (Existing.RequesterId != Me!.Id || Existing.Stage != Stage.ReturnedToRequester)
            return RedirectToPage("/Orders", new { id });
        return null;
    }

    // The form starts with ONE line; the requester adds more with "Add item".
    private void EnsureOneLine()
    {
        Input.Lines ??= new();
        Input.Lines = Input.Lines.Where(l => !string.IsNullOrWhiteSpace(l.Description) || l.Quantity > 0 || l.UnitAmount > 0).ToList();
        if (Input.Lines.Count == 0) Input.Lines.Add(new LineItem());
    }
}
