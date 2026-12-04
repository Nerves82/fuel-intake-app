using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using FuelIntake.Core.Contacts;

namespace FuelIntake.Core.MicrosoftLists;

/// <summary>A vendor detail and the List column it goes in.</summary>
public enum VendorField { Name, Location, ContactEmails, ContactPhones, FuelOffered, MinimumDelivery, EmergencyTripFee, PressureTestFee, Notes }

/// <summary>
/// Turns rows of the Fuel Team Vendor List into vendors and back. Columns are found by the names people see (spellings as
/// in the List, the same names the CSV import accepts), so a copy of the List with the same columns works without setup.
/// </summary>
public sealed partial class VendorListMap
{
    /// <summary>The names each column may have in the List (the first is what's shown when it's missing).</summary>
    public static readonly IReadOnlyDictionary<VendorField, string[]> ColumnNames = new Dictionary<VendorField, string[]>
    {
        [VendorField.Name] = ["Vender Name", "Vendor Name", "Title", "Name"],
        [VendorField.Location] = ["Location"],
        [VendorField.ContactEmails] = ["Contact Emails", "Contact Email"],
        [VendorField.ContactPhones] = ["Contact Phone Numbers", "Contact Phones", "Phone"],
        [VendorField.FuelOffered] = ["Fuel Offered"],
        [VendorField.MinimumDelivery] = ["Minimum Delivery"],
        [VendorField.EmergencyTripFee] = ["Emergency Trip Fee"],
        [VendorField.PressureTestFee] = ["Preassure Test/Leak Check Fee", "Pressure Test/Leak Check Fee"],
        [VendorField.Notes] = ["Notes"],
    };

    /// <summary>Details that are lists (several emails, phones or fuels).</summary>
    private static readonly HashSet<VendorField> ListFields = [VendorField.ContactEmails, VendorField.ContactPhones, VendorField.FuelOffered];

    /// <summary>Money amounts: a Number column's 0 means "not set" (as in the CSV import).</summary>
    private static readonly HashSet<VendorField> Fees = [VendorField.EmergencyTripFee, VendorField.PressureTestFee];

    private readonly Dictionary<VendorField, ListColumn> columns = [];
    /// <summary>
    /// SharePoint's own Title column (every List has one), when the vendor name isn't already going there: the name is
    /// written to it too, since Title is what Lists shows as the row's name.
    /// </summary>
    private readonly ListColumn? title;

    /// <summary>Columns the List doesn't have (by the name people see); without "Vender Name" nothing works.</summary>
    public IReadOnlyList<string> Missing { get; }
    public IReadOnlyList<string> Found { get; }

    public bool CanWork => columns.ContainsKey(VendorField.Name);

    public VendorListMap(IReadOnlyList<ListColumn> listColumns)
    {
        foreach (var (field, names) in ColumnNames)
        {
            // the name people see first; SharePoint's internal name ("Title") second. Several columns can share a name:
            // a List's Title column (renamed "Vender Name") comes with read-only copies (LinkTitle, LinkTitleNoMenu) that
            // show the same name, so the column the app can write wins.
            var match = names.Select(n => Best(listColumns.Where(c => Same(c.DisplayName, n)))).FirstOrDefault(c => c is not null)
                ?? names.Select(n => Best(listColumns.Where(c => Same(c.Name, n)))).FirstOrDefault(c => c is not null);
            if (match is not null) columns[field] = match;
        }
        if (listColumns.FirstOrDefault(c => c.Name == "Title" && !c.ReadOnly && c.Type is ListColumnType.Text or ListColumnType.Note) is { } t
            && columns.Values.All(c => c.Name != "Title"))
            title = t;
        Missing = ColumnNames.Where(kv => !columns.ContainsKey(kv.Key)).Select(kv => kv.Value[0]).ToList();
        Found = ColumnNames.Where(kv => columns.ContainsKey(kv.Key)).Select(kv => kv.Value[0]).ToList();
    }

    /// <summary>Of columns with the same name: one the app can write, not hidden; SharePoint's own Title before its copies.</summary>
    private static ListColumn? Best(IEnumerable<ListColumn> candidates) => candidates
        .OrderBy(c => c.ReadOnly || c.Type == ListColumnType.Other ? 1 : 0)
        .ThenBy(c => c.Hidden ? 1 : 0)
        .ThenBy(c => c.Name.StartsWith("LinkTitle", StringComparison.OrdinalIgnoreCase) ? 1 : 0)
        .FirstOrDefault();

    /// <summary>Where the vendor name is written, for messages: "Vender Name (Title)".</summary>
    public string NameColumn => string.Join(" and ",
        new[] { Column(VendorField.Name), title }.OfType<ListColumn>().Select(c => $"\"{c.DisplayName}\" ({c.Name})").Distinct());

    public ListColumn? Column(VendorField f) => columns.GetValueOrDefault(f);

    /// <summary>Notes on columns worth knowing about (names only, no data).</summary>
    /// <summary>Which List column each vendor detail goes in, for Test connection: "Vender Name → Title (single line of text)".</summary>
    public IEnumerable<string> Mapping()
    {
        foreach (var (field, col) in columns)
            yield return $"{ColumnNames[field][0]} → {col.DisplayName} ({col.Name}, {Kind(col)}{(col.ReadOnly ? ", read-only" : "")})";
        if (title is not null) yield return $"Vender Name also → {title.DisplayName} (Title, {Kind(title)})";
    }

    private static string Kind(ListColumn c) => c.Type switch
    {
        ListColumnType.Text => "single line of text",
        ListColumnType.Note => "multiple lines of text",
        ListColumnType.Choice => c.Multi ? "choices, several allowed" : "choice",
        ListColumnType.Number => "number",
        ListColumnType.Boolean => "yes/no",
        ListColumnType.DateTime => "date",
        ListColumnType.Person => "person",
        _ => "a kind the app can't write (lookup, calculated…)",
    };

    public IEnumerable<string> Notes()
    {
        foreach (var (field, col) in columns)
        {
            var label = ColumnNames[field][0];
            if (col.ReadOnly) yield return $"{label} is read-only in the List, so the app can't change it.";
            else if (col.Type is ListColumnType.Other or ListColumnType.Boolean or ListColumnType.DateTime or ListColumnType.Person)
                yield return $"{label} is a kind of column the app can't fill, so it's left as it is.";
            else if (col.Type == ListColumnType.Choice && !col.AllowsFillIn)
                yield return $"{label} only takes its own choices ({string.Join(", ", col.Choices)}); other values are left out of the List.";
        }
    }

    // ---------- reading ----------

    /// <summary>A List row as a vendor (null when it has no name).</summary>
    public Vendor? ToVendor(ListItem item)
    {
        string? Get(VendorField f) => columns.TryGetValue(f, out var c) ? Read(f, c, item[c.Name]) : null;
        var name = Get(VendorField.Name) ?? (title is not null && item[title.Name] is string t && t.Trim().Length > 0 ? t.Trim() : null);
        if (name is null) return null;
        return new Vendor(name, Get(VendorField.Location), Get(VendorField.ContactEmails), Get(VendorField.ContactPhones),
            Get(VendorField.FuelOffered), Get(VendorField.MinimumDelivery), Get(VendorField.EmergencyTripFee),
            Get(VendorField.PressureTestFee), Get(VendorField.Notes)) { ListItemId = item.Id };
    }

    private static string? Read(VendorField f, ListColumn c, object? value)
    {
        var text = value switch
        {
            null => null,
            string[] many => string.Join(", ", many.Select(m => m.Trim()).Where(m => m.Length > 0)),
            double d when Fees.Contains(f) => VendorCsv.Dollars(d.ToString(CultureInfo.InvariantCulture)),
            double d => d.ToString(CultureInfo.InvariantCulture),
            bool b => b ? "Yes" : "No",
            var x => Convert.ToString(x, CultureInfo.InvariantCulture),
        };
        if (text is null) return null;
        // "Enhanced rich text" Notes come back as HTML
        if (c.Type == ListColumnType.Note && text.Contains('<')) text = PlainText(text);
        if (f == VendorField.FuelOffered) text = VendorCsv.CleanChoices(text);
        return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
    }

    private static string PlainText(string html)
    {
        var t = Breaks().Replace(html, "\n");
        t = Tags().Replace(t, "");
        t = WebUtility.HtmlDecode(t).Replace('​', ' ');
        return string.Join("\n", t.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0));
    }

    [GeneratedRegex(@"<br\s*/?>|</p>|</div>", RegexOptions.IgnoreCase)] private static partial Regex Breaks();
    [GeneratedRegex("<[^>]+>")] private static partial Regex Tags();

    // ---------- writing ----------

    /// <summary>
    /// The vendor as List fields (internal column names). Every column the app can write is included, empty ones as null,
    /// so an update clears what was cleared in the app. <paramref name="problems"/> gets values a column won't take.
    /// </summary>
    public Dictionary<string, object?> ToFields(Vendor v, List<string>? problems = null)
    {
        var fields = new Dictionary<string, object?>();
        foreach (var (field, c) in columns)
        {
            if (c.ReadOnly || c.Type is not (ListColumnType.Text or ListColumnType.Note or ListColumnType.Choice or ListColumnType.Number)) continue;
            var value = Value(v, field);
            switch (c.Type)
            {
                case ListColumnType.Number:
                    if (value is null) fields[c.Name] = null;
                    else if (Number(value) is { } n) fields[c.Name] = (double)n;
                    else problems?.Add($"{v.DisplayName}: {ColumnNames[field][0]} \"{value}\" isn't a number, so the List's value was left as it is.");
                    break;
                case ListColumnType.Choice:
                    var picked = new List<string>();
                    foreach (var part in Parts(value))
                    {
                        var choice = c.Choices.FirstOrDefault(x => Same(x, part));
                        if (choice is not null) picked.Add(choice);
                        else if (c.AllowsFillIn) picked.Add(part);
                        else problems?.Add($"{v.DisplayName}: {ColumnNames[field][0]} \"{part}\" isn't one of the List's choices, so it's left out of the List.");
                    }
                    fields[c.Name] = c.Multi ? picked.Distinct().ToArray() : picked.FirstOrDefault();
                    break;
                default:
                    // several emails or phones: one per line in a multi-line column (as the List has them)
                    fields[c.Name] = value is null ? null
                        : ListFields.Contains(field) ? string.Join(c.Type == ListColumnType.Note ? "\n" : ", ", Parts(value))
                        : c.Type == ListColumnType.Text && value.Length > 255 ? value[..255] : value;
                    break;
            }
        }
        if (title is not null && Value(v, VendorField.Name) is { } name) fields[title.Name] = name.Length > 255 ? name[..255] : name;
        return fields;
    }

    /// <summary>The row's name as the List keeps it (the vendor name column, else Title), to check a save took.</summary>
    public string? NameOf(ListItem row) =>
        (columns.TryGetValue(VendorField.Name, out var c) ? row[c.Name] as string : null) is { Length: > 0 } n ? n.Trim()
        : title is not null && row[title.Name] is string t && t.Trim().Length > 0 ? t.Trim() : null;

    /// <summary>True when the List row already says what the app's vendor says (ignoring how lists are separated, "$" and so on).</summary>
    public bool SameAs(Vendor app, Vendor row) =>
        columns.Keys.All(f => Normal(f, Value(app, f)) == Normal(f, Value(row, f)));

    /// <summary>Which details differ (labels), for the summary.</summary>
    public IReadOnlyList<string> Differences(Vendor app, Vendor row) =>
        columns.Keys.Where(f => Normal(f, Value(app, f)) != Normal(f, Value(row, f))).Select(f => ColumnNames[f][0]).ToList();

    private string Normal(VendorField f, string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        var c = columns[f];
        if (c.Type == ListColumnType.Number) return Number(value) is { } n ? (Fees.Contains(f) && n == 0 ? "" : n.ToString(CultureInfo.InvariantCulture)) : value.Trim();
        if (ListFields.Contains(f) || c.Type == ListColumnType.Choice)
        {
            var parts = Parts(value);
            if (c.Type == ListColumnType.Choice)
                parts = parts.Select(p => c.Choices.FirstOrDefault(x => Same(x, p)) ?? (c.AllowsFillIn ? p : null)).OfType<string>().ToList();
            return string.Join("|", parts);
        }
        if (c.Type == ListColumnType.Text && value.Trim().Length > 255) return value.Trim()[..255];
        return string.Join("\n", value.Replace("\r", "").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0));
    }

    public static string? Value(Vendor v, VendorField f) => f switch
    {
        VendorField.Name => v.Name,
        VendorField.Location => v.Location,
        VendorField.ContactEmails => v.ContactEmails,
        VendorField.ContactPhones => v.ContactPhones,
        VendorField.FuelOffered => v.FuelOffered,
        VendorField.MinimumDelivery => v.MinimumDelivery,
        VendorField.EmergencyTripFee => v.EmergencyTripFee,
        VendorField.PressureTestFee => v.PressureTestFee,
        VendorField.Notes => v.Notes,
        _ => null,
    } is { } s && !string.IsNullOrWhiteSpace(s) ? s.Trim() : null;

    private static List<string> Parts(string? value) =>
        (value ?? "").Split([',', ';', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    /// <summary>"$1,250.50" → 1250.5; null when it isn't a number.</summary>
    public static decimal? Number(string? value)
    {
        var t = (value ?? "").Trim().Replace("$", "").Replace(",", "").Trim();
        return decimal.TryParse(t, NumberStyles.Number, CultureInfo.InvariantCulture, out var d) ? d : null;
    }

    private static bool Same(string? a, string? b) => string.Equals(a?.Trim(), b?.Trim(), StringComparison.OrdinalIgnoreCase);
}
