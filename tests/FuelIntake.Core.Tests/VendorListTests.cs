using System.Text.Json;
using FuelIntake.Core.Contacts;
using FuelIntake.Core.MicrosoftLists;
using FuelIntake.Core.TestData;

namespace FuelIntake.Core.Tests;

public class VendorListTests
{
    private static FakeListClient List() => new FakeListClient().WithSamples();

    private static async Task<(FakeListClient List, VendorListMap Map, IReadOnlyList<Vendor> Vendors)> LoadAsync()
    {
        var list = List();
        var map = new VendorListMap(await list.GetColumnsAsync());
        return (list, map, VendorListSync.Vendors(await list.GetItemsAsync(), map));
    }

    private static async Task<VendorListResult> SaveAsync(FakeListClient list, IReadOnlyList<Vendor> before, IReadOnlyList<Vendor> after)
    {
        var map = new VendorListMap(await list.GetColumnsAsync());
        var plan = VendorListSync.Plan(before, after, await list.GetItemsAsync(), map);
        return await VendorListSync.ApplyAsync(list, map, plan, after);
    }

    [Fact]
    public async Task ReadsRows_AsVendors()
    {
        var (_, map, vendors) = await LoadAsync();
        Assert.Empty(map.Missing);
        Assert.Equal(3, vendors.Count);
        var oil = vendors[0];
        Assert.Equal("Example Fuel Co - Testville", oil.DisplayName);
        Assert.Equal("Oil, Kerosene", oil.FuelOffered);
        Assert.Null(oil.PressureTestFee); // 0 means not set
        Assert.Equal(1, oil.ListItemId);
        var propane = vendors[1];
        Assert.Equal("$75", propane.PressureTestFee);
        Assert.Equal("Call before noon", propane.Notes); // rich text comes back as plain text
        Assert.Equal("office@example.net, billing@example.net", Vendor.JoinLines(propane.ContactEmails));
        Assert.True(vendors[2].OffersElectric);
    }

    [Fact]
    public async Task NothingChanged_WritesNothing()
    {
        var (list, _, vendors) = await LoadAsync();
        // as the Settings editor gives them back: lists joined with commas
        var edited = vendors.Select(v => v with { ContactEmails = Vendor.JoinLines(v.ContactEmails) }).ToList();
        var r = await SaveAsync(list, vendors, edited);
        Assert.False(r.Plan.HasChanges);
        Assert.Equal(3, r.Plan.Unchanged);
        Assert.Equal(0, list.Writes);
    }

    [Fact]
    public async Task EditAddRemove_ChangesTheList()
    {
        var (list, _, vendors) = await LoadAsync();
        var after = new List<Vendor>
        {
            vendors[0] with { ContactPhones = "802-555-0199", FuelOffered = "Oil" },
            vendors[1],
            new("New Example Wood", "Nowhere", FuelOffered: "Wood", PressureTestFee: "$40"),
        };
        var r = await SaveAsync(list, vendors, after);
        Assert.Empty(r.Failed);
        Assert.Equal("1 added, 1 changed, 1 deleted", r.Plan.Summary());
        Assert.Contains("Contact Phone Numbers", r.Plan.Updates[0].Changes);
        Assert.Equal("Pretend Power", r.Plan.Deletes[0].Name);

        var rows = list.Items;
        Assert.Equal(3, rows.Count);
        Assert.DoesNotContain(rows, i => Equals(i["Title"], "Pretend Power"));
        Assert.Equal(new[] { "Oil" }, (string[])rows.First(i => i.Id == 1)["FuelOffered"]!);
        var added = rows.Single(i => Equals(i["Title"], "New Example Wood"));
        Assert.Equal(40d, added["PreassureTest_x002f_LeakCheckFee"]);
        // the new row's id comes back, so a later rename updates it
        Assert.True(r.IdsChanged);
        Assert.Equal(added.Id, r.Vendors.Single(v => v.Name == "New Example Wood").ListItemId);
    }

    [Fact]
    public async Task Rename_UpdatesTheSameRow()
    {
        var (list, _, vendors) = await LoadAsync();
        var after = vendors.Select(v => v.ListItemId == 2 ? v with { Name = "Sample Propane Inc" } : v).ToList();
        var r = await SaveAsync(list, vendors, after);
        Assert.Equal("1 changed", r.Plan.Summary());
        Assert.Equal("Sample Propane Inc", list.Items.Single(i => i.Id == 2)["Title"]);
        Assert.Equal(3, list.Items.Count);
    }

    [Fact]
    public async Task VendorsWithoutRowIds_AreMatchedByNameAndLocation()
    {
        // e.g. a CSV import: no row ids, so the List rows are found by "Name - Location"
        var (list, _, vendors) = await LoadAsync();
        var imported = vendors.Select(v => v with { ListItemId = null }).ToList();
        var r = await SaveAsync(list, imported, imported.Take(2).ToList());
        Assert.Equal("1 deleted", r.Plan.Summary());
        Assert.Equal(2, list.Items.Count);
        Assert.All(r.Vendors, v => Assert.NotNull(v.ListItemId));
    }

    [Fact]
    public async Task RowsAddedInLists_AreNeverDeleted()
    {
        var (list, _, vendors) = await LoadAsync();
        list.Add(new() { ["Title"] = "Added In Lists Example" });
        var r = await SaveAsync(list, vendors, vendors);
        Assert.Empty(r.Plan.Deletes);
        Assert.Equal(["Added In Lists Example"], r.Plan.NotInApp);
        Assert.Equal(4, list.Items.Count);
    }

    [Fact]
    public async Task UnknownChoice_IsLeftOut_AndReported()
    {
        var (list, _, vendors) = await LoadAsync();
        var after = vendors.Select(v => v.ListItemId == 1 ? v with { FuelOffered = "Oil, Biodiesel" } : v).ToList();
        var r = await SaveAsync(list, vendors, after);
        Assert.Contains(r.Plan.Problems, p => p.Contains("Biodiesel"));
        Assert.Empty(r.Failed);
        Assert.Equal(new[] { "Oil" }, (string[])list.Items.First(i => i.Id == 1)["FuelOffered"]!);
        // and the next save doesn't keep "changing" it
        var again = await SaveAsync(list, after, after);
        Assert.False(again.Plan.HasChanges);
    }

    [Fact]
    public async Task OneRowFailing_DoesntStopTheOthers()
    {
        var (list, _, vendors) = await LoadAsync();
        list.RefuseName = "Refused Example";
        var after = vendors.Concat([new Vendor("Refused Example"), new Vendor("Accepted Example")]).ToList();
        var r = await SaveAsync(list, vendors, after);
        Assert.Single(r.Failed);
        Assert.Contains("Refused Example", r.Failed[0]);
        Assert.Contains(list.Items, i => Equals(i["Title"], "Accepted Example"));
        Assert.Null(r.Vendors.Single(v => v.Name == "Refused Example").ListItemId);
    }

    [Fact]
    public async Task Check_ReportsColumnsAndRows()
    {
        var c = await VendorListCheck.RunAsync(List());
        Assert.True(c.Ok);
        Assert.Equal(3, c.Rows);
        Assert.Contains("pat.example@example.org", c.SignedInAs);

        var down = List();
        down.FailWith = "Couldn't reach Microsoft 365.";
        var bad = await VendorListCheck.RunAsync(down);
        Assert.False(bad.Ok);
        Assert.Equal("Couldn't reach Microsoft 365.", bad.Problem);
    }

    [Fact]
    public async Task NameGoesInTheTitleColumn_NotItsReadOnlyCopies()
    {
        var (list, map, vendors) = await LoadAsync();
        Assert.Equal("Title", map.Column(VendorField.Name)!.Name);
        await SaveAsync(list, vendors, vendors.Append(new Vendor("Named Example", "Testville")).ToList());
        Assert.Contains(list.Items, i => Equals(i["Title"], "Named Example"));
    }

    [Fact]
    public async Task RowsSavedWithoutAName_GetTheirNameOnTheNextSave()
    {
        var (list, _, vendors) = await LoadAsync();
        var id = list.Add(new() { ["Location"] = "Testville" }); // what an earlier save left behind
        var app = vendors.Append(new Vendor("Unnamed Example", "Testville") { ListItemId = id }).ToList();
        var r = await SaveAsync(list, app, app);
        Assert.Equal("1 changed", r.Plan.Summary());
        Assert.Equal("Unnamed Example", list.Items.Single(i => i.Id == id)["Title"]);
    }

    [Fact]
    public async Task NameAlsoGoesInTitle_WhenVenderNameIsItsOwnColumn()
    {
        // a List whose "Vender Name" is a column of its own, with SharePoint's Title left as "Title"
        var list = new FakeListClient();
        list.Columns.RemoveAll(c => c.DisplayName == "Vender Name");
        list.Columns.Insert(0, new ListColumn("Title", "Title", ListColumnType.Text));
        list.Columns.Insert(1, new ListColumn("VenderName", "Vender Name", ListColumnType.Text));
        var map = new VendorListMap(await list.GetColumnsAsync());
        Assert.Equal("VenderName", map.Column(VendorField.Name)!.Name);
        Assert.Contains(map.Mapping(), m => m.Contains("(Title,"));
        var r = await SaveAsync(list, [], [new Vendor("Example Fuel", "Testville")]);
        Assert.Empty(r.Failed);
        var row = Assert.Single(list.Items);
        Assert.Equal("Example Fuel", row["VenderName"]);
        Assert.Equal("Example Fuel", row["Title"]);
    }

    [Fact]
    public async Task NameOnlyInTitle_IsReadBack()
    {
        var list = new FakeListClient();
        list.Columns.RemoveAll(c => c.DisplayName == "Vender Name");
        list.Columns.Insert(0, new ListColumn("Title", "Title", ListColumnType.Text));
        list.Columns.Insert(1, new ListColumn("VenderName", "Vender Name", ListColumnType.Other)); // e.g. a lookup
        list.Add(new() { ["Title"] = "Example Fuel", ["Location"] = "Testville" });
        var map = new VendorListMap(await list.GetColumnsAsync());
        var v = Assert.Single(VendorListSync.Vendors(await list.GetItemsAsync(), map));
        Assert.Equal("Example Fuel", v.Name);
    }

    [Fact]
    public async Task ANameTheListDoesntKeep_IsReported()
    {
        var (list, _, vendors) = await LoadAsync();
        list.Drops.Add("Title");
        var r = await SaveAsync(list, vendors, vendors.Append(new Vendor("Dropped Example")).ToList());
        var problem = Assert.Single(r.Failed);
        Assert.Contains("didn't keep the vendor name", problem);
        Assert.Contains("(Title)", problem);
    }

    [Fact]
    public void MissingNameColumn_CantWork()
    {
        var map = new VendorListMap([new ListColumn("Location", "Location", ListColumnType.Text)]);
        Assert.False(map.CanWork);
        Assert.Contains("Vender Name", map.Missing);
    }

    [Theory]
    [InlineData("https://example.sharepoint.com/sites/CrisisFuel/Lists/Fuel%20Team%20Vendor%20List/AllItems.aspx", "/sites/CrisisFuel")]
    [InlineData("https://example.sharepoint.com/sites/CrisisFuel/", "/sites/CrisisFuel")]
    [InlineData("https://example.sharepoint.com/", "")]
    public void SiteAddress_IsTakenFromAListLink(string url, string path)
    {
        var s = new VendorListSettings { UseList = true, SiteUrl = url };
        Assert.Equal(("example.sharepoint.com", path), s.Site());
    }

    [Fact]
    public void ListName_IsTakenFromAListLink() =>
        Assert.Equal("Fuel Team Vendor List",
            VendorListSettings.ListNameFromUrl("https://example.sharepoint.com/sites/CrisisFuel/Lists/Fuel%20Team%20Vendor%20List/AllItems.aspx"));

    [Fact]
    public void Problems_NeedASiteAddress()
    {
        Assert.Empty(new VendorListSettings().Problems()); // off: nothing to check
        Assert.NotEmpty(new VendorListSettings { UseList = true, SiteUrl = "https://example.com/x" }.Problems());
        Assert.NotEmpty(new VendorListSettings { UseList = true, SiteUrl = "https://example.sharepoint.com/:l:/g/abc" }.Problems());
        Assert.Empty(new VendorListSettings { UseList = true, SiteUrl = "https://example.sharepoint.com/sites/CrisisFuel" }.Problems());
    }

    [Fact]
    public void SettingsAndRowIds_SurviveSaving()
    {
        var settings = new Core.Model.AgencySettings { VendorList = new VendorListSettings { UseList = true, SiteUrl = "https://example.sharepoint.com/sites/X" } };
        var back = JsonSerializer.Deserialize<Core.Model.AgencySettings>(JsonSerializer.Serialize(settings))!;
        Assert.True(back.VendorList.UseList);
        Assert.Equal("Fuel Team Vendor List", back.VendorList.ListName);

        var v = JsonSerializer.Deserialize<Vendor>(JsonSerializer.Serialize(new Vendor("Example") { ListItemId = 7 }))!;
        Assert.Equal(7, v.ListItemId);
        // older files have no settings or ids
        Assert.False(JsonSerializer.Deserialize<Core.Model.AgencySettings>("{}")!.VendorList.UseList);
        Assert.Null(JsonSerializer.Deserialize<Vendor>("{\"Name\":\"Example\"}")!.ListItemId);
    }

    [Fact]
    public void Wire_SendsSeveralChoicesAsACollection()
    {
        var cols = new FakeListClient().Columns;
        var w = GraphListClient.Wire(new Dictionary<string, object?> { ["FuelOffered"] = "Oil", ["Title"] = "X" }, cols);
        Assert.Equal("Collection(Edm.String)", w["FuelOffered@odata.type"]);
        Assert.Equal(new[] { "Oil" }, w["FuelOffered"]);
        Assert.False(w.ContainsKey("Title@odata.type"));
    }

    [Fact]
    public void ParsesGraphColumnsAndItems()
    {
        using var cols = JsonDocument.Parse("""
            {"value":[{"name":"Title","displayName":"Vender Name","text":{"allowMultipleLines":false}},
              {"name":"FuelOffered","displayName":"Fuel Offered","choice":{"allowTextEntry":false,"choices":["Oil","Propane"],"displayAs":"checkBoxes"}},
              {"name":"Fee","displayName":"Preassure Test/Leak Check Fee","number":{}},
              {"name":"Modified","displayName":"Modified","readOnly":true,"dateTime":{}},
              {"name":"LinkTitle","displayName":"Vender Name","readOnly":true,"hidden":true}]}
            """);
        var parsed = GraphListClient.ParseColumns(cols.RootElement);
        Assert.Equal(ListColumnType.Text, parsed[0].Type);
        Assert.True(parsed[1].Multi);
        Assert.Equal(ListColumnType.Number, parsed[2].Type);
        Assert.True(parsed[3].ReadOnly);
        Assert.True(parsed[4].Hidden);
        Assert.Equal("Title", new VendorListMap(parsed).Column(VendorField.Name)!.Name);

        using var item = JsonDocument.Parse("""{"id":"12","fields":{"Title":"Example","FuelOffered":["Oil","Propane"],"Fee":85}}""");
        var i = GraphListClient.ParseItem(item.RootElement);
        Assert.Equal(12, i.Id);
        Assert.Equal(new[] { "Oil", "Propane" }, i["FuelOffered"]);
        Assert.Equal(85d, i["Fee"]);
    }
}
