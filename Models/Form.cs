using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace PoApproval.Models;

// ---------- The structure of the purchase order form (edited by admins in Admin › Form builder) ----------
//
// The form is made of SECTIONS (e.g. "Your details") that hold FIELDS (e.g. "Full name").
// Every publish creates a new VERSION. Each purchase order remembers the version it was filled in on,
// so old orders still show exactly the questions they were asked, even after fields are renamed or removed.

public enum FieldType
{
    // Fields an admin can add
    Text,         // single line
    MultiLine,    // several lines
    Number,
    Date,
    Radio,        // choose one
    Checkboxes,   // checklist: choose any
    Dropdown,     // choose one from a list

    // Built-in fields the approval rules use (can be renamed and moved; some can't be removed)
    RequesterName,
    RequesterEmail,
    Supplier,
    Department,
    DateNeeded,
    Currency,
    LineItems,
    RequesterSignature
}

public class FieldDef
{
    public string Key { get; set; } = "";          // fixed id, never shown; used to store answers and comments
    public string Label { get; set; } = "";
    public FieldType Type { get; set; }
    public bool Required { get; set; } = true;
    public string? Help { get; set; }
    public string? Placeholder { get; set; }
    public List<string> Options { get; set; } = new();   // for Radio, Checkboxes, Dropdown

    [JsonIgnore] public bool IsBuiltIn => Type >= FieldType.RequesterName;

    // These can't be removed: without them the process can't route, total or notify.
    [JsonIgnore] public bool IsLocked => Type is FieldType.RequesterEmail or FieldType.Department or FieldType.Currency or FieldType.LineItems or FieldType.RequesterSignature;

    [JsonIgnore] public bool HasOptions => Type is FieldType.Radio or FieldType.Checkboxes or FieldType.Dropdown or FieldType.Currency;

    [JsonIgnore] public string TypeText => Type switch
    {
        FieldType.Text => "Single line",
        FieldType.MultiLine => "Multiple lines",
        FieldType.Number => "Number",
        FieldType.Date => "Date",
        FieldType.Radio => "Radio buttons (choose one)",
        FieldType.Checkboxes => "Checklist (choose any)",
        FieldType.Dropdown => "Drop-down (choose one)",
        FieldType.RequesterName => "Built-in: requester’s name",
        FieldType.RequesterEmail => "Built-in: requester’s email",
        FieldType.Supplier => "Built-in: supplier",
        FieldType.Department => "Built-in: department (decides who reviews)",
        FieldType.DateNeeded => "Built-in: order date (defaults to today)",
        FieldType.Currency => "Built-in: currency (edit the codes below)",
        FieldType.LineItems => "Built-in: line items with subtotal, VAT and total",
        FieldType.RequesterSignature => "Built-in: requester’s signature",
        _ => Type.ToString()
    };

    // Why a built-in field is locked, in plain words.
    [JsonIgnore] public string? LockReason => Type switch
    {
        FieldType.RequesterEmail => "Needed to email the requester.",
        FieldType.Department => "Decides which department manager reviews the order.",
        FieldType.Currency => "Needed to show the amounts correctly.",
        FieldType.LineItems => "Gives the total, which decides who approves.",
        FieldType.RequesterSignature => "The requester signs off every request.",
        _ => null
    };
}

public class SectionDef
{
    public string Key { get; set; } = "";
    public string Title { get; set; } = "";
    public string? Description { get; set; }
    public List<FieldDef> Fields { get; set; } = new();
}

public class FormSchema
{
    public int Version { get; set; }
    public DateTime? PublishedAt { get; set; }
    public string? PublishedBy { get; set; }
    public string? Note { get; set; }             // what changed, written by the admin
    public List<SectionDef> Sections { get; set; } = new();

    [JsonIgnore] public IEnumerable<FieldDef> AllFields => Sections.SelectMany(s => s.Fields);

    public FieldDef? Field(string key) => AllFields.FirstOrDefault(f => f.Key == key);
    public FieldDef? FieldOfType(FieldType t) => AllFields.FirstOrDefault(f => f.Type == t);
    public bool Has(FieldType t) => AllFields.Any(f => f.Type == t);
    public string LabelFor(string key) => Field(key)?.Label ?? key;

    // Each field gets its own colour, so a highlighted part and its comment are easy to match.
    private static readonly string[] Palette =
        { "#2f6fdd", "#7a3fd1", "#0f8a7e", "#c2410c", "#a16207", "#d6246e", "#0e7490", "#4d7c0f", "#9333ea", "#be123c", "#1d4ed8", "#b45309" };

    public string ColorFor(string key)
    {
        var i = AllFields.Select(f => f.Key).ToList().IndexOf(key);
        return i < 0 ? "#6b7190" : Palette[i % Palette.Length];
    }

    public FormSchema Copy() =>
        System.Text.Json.JsonSerializer.Deserialize<FormSchema>(System.Text.Json.JsonSerializer.Serialize(this))!;
}

public static class DefaultForm
{
    // Version 1. The order follows the work: the date, then what is being bought and from whom,
    // then the money, and the sign-off at the bottom.
    public static FormSchema Create() => new()
    {
        Version = 1,
        PublishedAt = DateTime.Now,
        PublishedBy = "System",
        Note = "The purchase order form.",
        Sections =
        {
            new SectionDef
            {
                Key = "request", Title = "Order",
                Fields =
                {
                    new FieldDef { Key = "Date", Label = "Date", Type = FieldType.DateNeeded },
                    new FieldDef { Key = "Department", Label = "Department", Type = FieldType.Department },
                    new FieldDef { Key = "Supplier", Label = "Supplier", Type = FieldType.Supplier, Placeholder = "Supplier" },
                }
            },
            new SectionDef
            {
                Key = "items", Title = "Items",
                Fields =
                {
                    new FieldDef { Key = "Currency", Label = "Currency", Type = FieldType.Currency, Options = new(CurrencyNames.Default) },
                    new FieldDef { Key = "LineItems", Label = "Items", Type = FieldType.LineItems },
                }
            },
            new SectionDef
            {
                Key = "signoff", Title = "Sign-off",
                Fields =
                {
                    new FieldDef { Key = "RequesterName", Label = "Name", Type = FieldType.RequesterName },
                    new FieldDef { Key = "RequesterEmail", Label = "Email", Type = FieldType.RequesterEmail },
                    new FieldDef { Key = "Signature", Label = "Signature", Type = FieldType.RequesterSignature },
                }
            },
        }
    };
}

// Checks a form before it is saved or published. Strict: a form that would break the process is refused.
public static class FormRules
{
    private static readonly Regex KeyPattern = new("^[A-Za-z][A-Za-z0-9_]{0,39}$");
    private static readonly Dictionary<FieldType, string> BuiltInKeys =
        DefaultForm.Create().AllFields.ToDictionary(f => f.Type, f => f.Key);

    public static List<string> Problems(FormSchema f, FormSchema current)
    {
        var p = new List<string>();
        if (f.Sections.Count == 0) p.Add("The form needs at least one section.");

        var keys = new HashSet<string>();
        foreach (var s in f.Sections)
        {
            if (string.IsNullOrWhiteSpace(s.Title)) p.Add("Every section needs a title.");
            if (s.Title?.Length > 80) p.Add($"Section title “{s.Title[..30]}…” is too long (80 characters at most).");
            if (s.Fields.Count == 0) p.Add($"Section “{s.Title}” has no fields. Add a field or remove the section.");
            foreach (var fd in s.Fields)
            {
                var name = string.IsNullOrWhiteSpace(fd.Label) ? "(no name)" : fd.Label;
                if (!KeyPattern.IsMatch(fd.Key ?? "")) p.Add($"Field “{name}” has an invalid id.");
                else if (!keys.Add(fd.Key!)) p.Add($"Two fields share the id “{fd.Key}”.");
                if (string.IsNullOrWhiteSpace(fd.Label)) p.Add("Every field needs a name.");
                if (fd.Label?.Length > 80) p.Add($"Field name “{fd.Label[..30]}…” is too long (80 characters at most).");
                if (fd.Type == FieldType.Currency)
                {
                    var codes = fd.Options.Select(o => o.Trim()).Where(o => o.Length > 0).ToList();
                    if (codes.Count == 0) p.Add($"“{name}” needs at least one currency.");
                    if (codes.Any(c => !System.Text.RegularExpressions.Regex.IsMatch(c, "^[A-Z]{3}$"))) p.Add($"“{name}”: use 3-letter codes, e.g. ZAR.");
                    if (codes.Distinct().Count() != codes.Count) p.Add($"“{name}” has the same currency twice.");
                }
                else if (fd.HasOptions)
                {
                    var opts = fd.Options.Select(o => o.Trim()).Where(o => o.Length > 0).ToList();
                    if (opts.Count < 2) p.Add($"“{name}” needs at least 2 options.");
                    if (opts.Distinct(StringComparer.OrdinalIgnoreCase).Count() != opts.Count) p.Add($"“{name}” has the same option twice.");
                }

                // A built-in field keeps its type and id, so the rules keep working.
                // (Its id is always the one from the original form, even if it was removed and put back later.)
                if (fd.IsBuiltIn && fd.Key != BuiltInKeys[fd.Type]) p.Add($"“{name}” can’t be changed into a built-in field.");
                if (!fd.IsBuiltIn && BuiltInKeys.ContainsValue(fd.Key ?? "")) p.Add($"“{name}” uses an id that belongs to a built-in field.");
                if (fd.IsLocked) fd.Required = true;   // always required
            }
        }

        foreach (var t in new[] { FieldType.RequesterEmail, FieldType.Department, FieldType.Currency, FieldType.LineItems, FieldType.RequesterSignature })
        {
            var n = f.AllFields.Count(x => x.Type == t);
            var label = current.FieldOfType(t)?.Label ?? t.ToString();
            if (n == 0) p.Add($"“{label}” can’t be removed. {current.FieldOfType(t)?.LockReason}");
            if (n > 1) p.Add($"“{label}” can only appear once.");
        }
        foreach (var t in new[] { FieldType.RequesterName, FieldType.Supplier, FieldType.DateNeeded })
            if (f.AllFields.Count(x => x.Type == t) > 1) p.Add($"The built-in field “{t}” can only appear once.");

        return p.Distinct().ToList();
    }
}
