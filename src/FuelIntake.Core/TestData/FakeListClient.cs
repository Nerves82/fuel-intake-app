using FuelIntake.Core.MicrosoftLists;

namespace FuelIntake.Core.TestData;

/// <summary>
/// A pretend Fuel Team Vendor List for tests and the browser preview, with the real List's columns (as SharePoint names
/// them) and obviously fake vendors.
/// </summary>
public sealed class FakeListClient : IListClient
{
    private readonly object gate = new();
    private readonly Dictionary<int, ListItem> items = [];
    private int nextId = 1;

    public static readonly string[] FuelChoices = ["Oil", "Propane", "Kerosene", "Pellets", "Wood", "Coal", "Electric"];

    public List<ListColumn> Columns { get; } =
    [
        // SharePoint's read-only copies of the Title column carry its display name too
        new("LinkTitleNoMenu", "Vender Name", ListColumnType.Other, [], ReadOnly: true),
        new("LinkTitle", "Vender Name", ListColumnType.Other, [], ReadOnly: true),
        new("Title", "Vender Name", ListColumnType.Text),
        new("Location", "Location", ListColumnType.Text),
        new("ContactEmails", "Contact Emails", ListColumnType.Note),
        new("ContactPhoneNumbers", "Contact Phone Numbers", ListColumnType.Note),
        new("FuelOffered", "Fuel Offered", ListColumnType.Choice, FuelChoices, Multi: true),
        new("MinimumDelivery", "Minimum Delivery", ListColumnType.Text),
        new("EmergencyTripFee", "Emergency Trip Fee", ListColumnType.Text),
        new("PreassureTest_x002f_LeakCheckFee", "Preassure Test/Leak Check Fee", ListColumnType.Number),
        new("Notes", "Notes", ListColumnType.Note),
        new("Modified", "Modified", ListColumnType.DateTime, [], ReadOnly: true),
    ];

    public (string Name, string? Email) Me { get; set; } = ("Pat Example", "pat.example@example.org");
    /// <summary>Set to make every call fail, as if Microsoft 365 couldn't be reached.</summary>
    public string? FailWith { get; set; }
    /// <summary>Set to a vendor name to make writes of that vendor fail like SharePoint refusing a value.</summary>
    public string? RefuseName { get; set; }
    /// <summary>How long each write takes (the preview uses a little; tests none).</summary>
    public TimeSpan WriteDelay { get; set; }

    public int Writes { get; private set; }
    /// <summary>Columns this pretend List quietly doesn't keep on a write (as SharePoint can do).</summary>
    public HashSet<string> Drops { get; } = [];

    private Dictionary<string, object?> Kept(IReadOnlyDictionary<string, object?> fields) =>
        fields.Where(kv => !Drops.Contains(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value);

    public IReadOnlyList<ListItem> Items { get { lock (gate) return items.Values.OrderBy(i => i.Id).ToList(); } }

    public FakeListClient WithSamples()
    {
        Add(new() { ["Title"] = "Example Fuel Co", ["Location"] = "Testville", ["ContactEmails"] = "orders@example.com",
            ["ContactPhoneNumbers"] = "802-555-0100", ["FuelOffered"] = new[] { "Oil", "Kerosene" }, ["MinimumDelivery"] = "100 gallons",
            ["PreassureTest_x002f_LeakCheckFee"] = 0d });
        Add(new() { ["Title"] = "Sample Propane", ["Location"] = "Faketown", ["ContactEmails"] = "office@example.net\nbilling@example.net",
            ["ContactPhoneNumbers"] = "802-555-0111", ["FuelOffered"] = new[] { "Propane" }, ["PreassureTest_x002f_LeakCheckFee"] = 75d,
            ["Notes"] = "<div><p>Call before noon</p></div>" });
        Add(new() { ["Title"] = "Pretend Power", ["ContactEmails"] = "pledges@example.org", ["FuelOffered"] = new[] { "Electric" } });
        return this;
    }

    public int Add(Dictionary<string, object?> fields)
    {
        lock (gate)
        {
            var id = nextId++;
            items[id] = new ListItem(id, fields);
            return id;
        }
    }

    private void Check()
    {
        if (FailWith is not null) throw new ListException(FailWith);
    }

    private async Task WriteAsync(IReadOnlyDictionary<string, object?> fields, CancellationToken ct)
    {
        Check();
        if (WriteDelay > TimeSpan.Zero) await Task.Delay(WriteDelay, ct);
        if (RefuseName is not null && fields.TryGetValue("Title", out var t) && Equals(t, RefuseName))
            throw new ListException("The List refused the change (invalidRequest).");
        foreach (var key in fields.Keys)
            if (Columns.FirstOrDefault(c => c.Name == key) is not { ReadOnly: false } col)
                throw new ListException($"The List has no writable column {key}.");
            else if (col.Type == ListColumnType.Choice && fields[key] is string[] many && many.Any(m => !col.Choices.Contains(m)))
                throw new ListException("The List refused the change (a choice isn't one of the column's).");
        Writes++;
    }

    public Task<IReadOnlyList<ListColumn>> GetColumnsAsync(CancellationToken ct = default) { Check(); return Task.FromResult<IReadOnlyList<ListColumn>>(Columns); }

    public Task<IReadOnlyList<ListItem>> GetItemsAsync(CancellationToken ct = default) { Check(); return Task.FromResult(Items); }

    public async Task<int> CreateItemAsync(IReadOnlyDictionary<string, object?> fields, CancellationToken ct = default)
    {
        await WriteAsync(fields, ct);
        return Add(Kept(fields));
    }

    public async Task UpdateItemAsync(int id, IReadOnlyDictionary<string, object?> fields, CancellationToken ct = default)
    {
        await WriteAsync(fields, ct);
        lock (gate)
        {
            if (!items.TryGetValue(id, out var item)) throw new ListException("A row of the List was deleted by someone else meanwhile.");
            var merged = item.Fields.ToDictionary();
            foreach (var (k, v) in Kept(fields)) merged[k] = v;
            items[id] = item with { Fields = merged };
        }
    }

    public async Task DeleteItemAsync(int id, CancellationToken ct = default)
    {
        Check();
        if (WriteDelay > TimeSpan.Zero) await Task.Delay(WriteDelay, ct);
        Writes++;
        lock (gate) items.Remove(id);
    }

    public Task<(string Name, string? Email)> GetMeAsync(CancellationToken ct = default) { Check(); return Task.FromResult(Me); }
}

/// <summary>Connects every List setting to the same pretend List (the browser preview and tests).</summary>
public sealed class FakeListConnector(FakeListClient list) : IMicrosoftListConnector
{
    public IListClient Connect(VendorListSettings settings) => list;
}
