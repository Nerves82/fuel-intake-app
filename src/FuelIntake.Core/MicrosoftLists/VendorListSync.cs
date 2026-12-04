using FuelIntake.Core.Contacts;

namespace FuelIntake.Core.MicrosoftLists;

/// <summary>A List row the app will delete: its id and what it's called.</summary>
public sealed record ListRowRef(int Id, string Name);

/// <summary>
/// What saving the vendor list will do to the Microsoft List. Vendors are matched to rows by the row they came from
/// (<see cref="Vendor.ListItemId"/>), else by name and location. Only rows of vendors that were in the app's list and
/// were removed are deleted: rows someone added in Lists that the app never had are left alone (<see cref="NotInApp"/>).
/// </summary>
public sealed record VendorListPlan(
    IReadOnlyList<Vendor> Creates,
    IReadOnlyList<(int Id, Vendor Vendor, IReadOnlyList<string> Changes)> Updates,
    IReadOnlyList<ListRowRef> Deletes,
    int Unchanged,
    IReadOnlyList<string> NotInApp,
    IReadOnlyList<string> Problems)
{
    /// <summary>Each app vendor's row (display name → row id), for rows that exist already.</summary>
    public IReadOnlyDictionary<string, int> Matched { get; init; } = new Dictionary<string, int>();

    public bool HasChanges => Creates.Count + Updates.Count + Deletes.Count > 0;

    public string Summary()
    {
        var parts = new List<string>();
        if (Creates.Count > 0) parts.Add($"{Creates.Count} added");
        if (Updates.Count > 0) parts.Add($"{Updates.Count} changed");
        if (Deletes.Count > 0) parts.Add($"{Deletes.Count} deleted");
        return parts.Count == 0 ? "already up to date" : string.Join(", ", parts);
    }
}

/// <summary>What happened on the List.</summary>
/// <param name="Vendors">The app's vendor list with each vendor's row id filled in (save it, so renames stay matched).</param>
/// <param name="Failed">Rows that couldn't be written, with Microsoft's reason (the rest were done).</param>
public sealed record VendorListResult(VendorListPlan Plan, IReadOnlyList<Vendor> Vendors, IReadOnlyList<string> Failed)
{
    public bool IdsChanged { get; init; }

    public string Message()
    {
        var done = $"Microsoft List: {Plan.Summary()}";
        if (Failed.Count > 0) done += $". {Failed.Count} couldn't be saved to the List: " + string.Join(" ", Failed);
        return done + ".";
    }
}

public static class VendorListSync
{
    /// <summary>Works out what to add, change and delete on the List so it matches <paramref name="next"/>.</summary>
    /// <param name="previous">The vendor list as it was before this save (to know which vendors were removed).</param>
    public static VendorListPlan Plan(IReadOnlyList<Vendor> previous, IReadOnlyList<Vendor> next, IReadOnlyList<ListItem> rows, VendorListMap map)
    {
        var listed = rows.Select(r => (Row: r, Vendor: map.ToVendor(r))).ToList();
        var byId = listed.ToDictionary(x => x.Row.Id);
        var claimed = new HashSet<int>();
        var creates = new List<Vendor>();
        var updates = new List<(int, Vendor, IReadOnlyList<string>)>();
        var matched = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var problems = new List<string>();
        var unchanged = 0;

        int? Find(Vendor v)
        {
            if (v.ListItemId is { } id && byId.ContainsKey(id) && !claimed.Contains(id)) return id;
            var byName = listed.FirstOrDefault(x => x.Vendor is not null && !claimed.Contains(x.Row.Id) &&
                string.Equals(x.Vendor.DisplayName, v.DisplayName, StringComparison.OrdinalIgnoreCase));
            return byName.Vendor is null ? null : byName.Row.Id;
        }

        foreach (var v in next.Where(v => !string.IsNullOrWhiteSpace(v.Name)))
        {
            map.ToFields(v, problems); // collects values the List won't take
            if (Find(v) is { } id)
            {
                claimed.Add(id);
                matched[v.DisplayName] = id;
                var row = byId[id].Vendor;
                if (row is not null && map.SameAs(v, row)) unchanged++;
                else updates.Add((id, v, row is null ? ["Vender Name"] : map.Differences(v, row)));
            }
            else creates.Add(v);
        }

        // vendors removed in the app: delete their rows (only rows the app had; matched by row, else name and location)
        var deletes = new List<ListRowRef>();
        var kept = next.Select(v => v.DisplayName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var keptIds = next.Where(v => v.ListItemId is not null).Select(v => v.ListItemId!.Value).ToHashSet();
        foreach (var old in previous)
        {
            if (old.ListItemId is { } oid ? keptIds.Contains(oid) || kept.Contains(old.DisplayName) : kept.Contains(old.DisplayName)) continue;
            if (Find(old) is { } id)
            {
                claimed.Add(id);
                deletes.Add(new ListRowRef(id, byId[id].Vendor?.DisplayName ?? old.DisplayName));
            }
        }

        var notInApp = listed.Where(x => !claimed.Contains(x.Row.Id))
            .Select(x => x.Vendor?.DisplayName ?? "(a row with no Vender Name)").ToList();
        return new VendorListPlan(creates, updates, deletes, unchanged, notInApp, problems.Distinct().ToList()) { Matched = matched };
    }

    /// <summary>
    /// Makes the List match: adds, changes and deletes rows as planned. One row failing doesn't stop the others; the
    /// failures are listed. Never throws for a single row (it does when the List can't be reached at all).
    /// </summary>
    public static async Task<VendorListResult> ApplyAsync(IListClient list, VendorListMap map, VendorListPlan plan, IReadOnlyList<Vendor> next, CancellationToken ct = default)
    {
        var ids = new Dictionary<string, int>(plan.Matched, StringComparer.OrdinalIgnoreCase);
        var failed = new List<string>();
        foreach (var (id, v, _) in plan.Updates)
            try { await list.UpdateItemAsync(id, map.ToFields(v), ct); }
            catch (ListException ex) { failed.Add($"{v.DisplayName}: {ex.Message}"); }
        foreach (var v in plan.Creates)
            try { ids[v.DisplayName] = await list.CreateItemAsync(WithoutBlanks(map.ToFields(v)), ct); }
            catch (ListException ex) { failed.Add($"{v.DisplayName}: {ex.Message}"); }
        foreach (var d in plan.Deletes)
            try { await list.DeleteItemAsync(d.Id, ct); }
            catch (ListException ex) { failed.Add($"{d.Name} (delete): {ex.Message}"); }

        // check the names stuck: a List can take a row and quietly drop a value it won't keep
        var written = plan.Updates.Select(u => (Id: (int?)u.Id, u.Vendor)).Concat(plan.Creates.Select(v => (Id: ids.TryGetValue(v.DisplayName, out var i) ? (int?)i : null, Vendor: v)))
            .Where(x => x.Id is not null).ToList();
        if (written.Count > 0)
        {
            try
            {
                var rows = (await list.GetItemsAsync(ct)).ToDictionary(r => r.Id);
                foreach (var (id, v) in written)
                    if (rows.TryGetValue(id!.Value, out var row) && !string.Equals(map.NameOf(row), v.Name.Trim(), StringComparison.Ordinal))
                        failed.Add($"{v.DisplayName}: the List took the row but didn't keep the vendor name (sent to {map.NameColumn}). " +
                            "Settings → Vendors → Test connection shows which column each detail goes in.");
            }
            catch (ListException) { /* couldn't check; the writes themselves went through */ }
        }

        var changed = false;
        var withIds = next.Select(v =>
        {
            int? id = ids.TryGetValue(v.DisplayName, out var i) ? i : v.ListItemId;
            if (id == v.ListItemId) return v;
            changed = true;
            return v with { ListItemId = id };
        }).ToList();
        return new VendorListResult(plan, withIds, failed) { IdsChanged = changed };
    }

    /// <summary>The List's rows as the app's vendor list (to load from the List instead of a CSV export).</summary>
    public static IReadOnlyList<Vendor> Vendors(IReadOnlyList<ListItem> rows, VendorListMap map) =>
        rows.Select(map.ToVendor).OfType<Vendor>().ToList();

    private static Dictionary<string, object?> WithoutBlanks(Dictionary<string, object?> fields) =>
        fields.Where(kv => kv.Value is not null && kv.Value is not string[] { Length: 0 }).ToDictionary(kv => kv.Key, kv => kv.Value);
}

/// <summary>What "Test connection" found: who signed in, which vendor columns the List has, and how many rows.</summary>
public sealed record VendorListCheck(string? SignedInAs, IReadOnlyList<string> Found, IReadOnlyList<string> Missing, int Rows, IReadOnlyList<string> Notes, string? Problem)
{
    /// <summary>Which List column each vendor detail goes in.</summary>
    public IReadOnlyList<string> Mapping { get; init; } = [];

    public bool Ok => Problem is null && !Missing.Contains(VendorListMap.ColumnNames[VendorField.Name][0]);

    /// <summary>Signs in, reads the List's columns and counts its rows. Never throws.</summary>
    public static async Task<VendorListCheck> RunAsync(IListClient list, CancellationToken ct = default)
    {
        string? me = null;
        try
        {
            var (name, email) = await list.GetMeAsync(ct);
            me = email is null ? name : $"{name} ({email})";
            var map = new VendorListMap(await list.GetColumnsAsync(ct));
            var rows = (await list.GetItemsAsync(ct)).Count;
            return new VendorListCheck(me, map.Found, map.Missing, rows, map.Notes().ToList(), null) { Mapping = map.Mapping().ToList() };
        }
        catch (ListException ex) { return new VendorListCheck(me, [], [], 0, [], ex.Message); }
    }
}
