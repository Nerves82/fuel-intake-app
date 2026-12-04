using FuelIntake.Core.Contacts;
using FuelIntake.Core.MicrosoftLists;

namespace FuelIntake.UI.Services;

/// <summary>
/// The vendor list's link to the Fuel Team Vendor List in Microsoft Lists (Settings → Vendors): what a save will change
/// there, making the change, and loading the List's rows. Every call runs off the window's thread, so the app stays
/// usable while a Microsoft sign-in is open in the browser.
/// </summary>
public sealed class VendorListLink(IntakeSession session, IMicrosoftListConnector connector)
{
    public VendorListSettings Settings => session.Settings.VendorList;

    /// <summary>Saving the vendor list also changes the List.</summary>
    public bool On => Settings.UseList && !Settings.Problems().Any();

    private async Task<(IListClient List, VendorListMap Map, IReadOnlyList<ListItem> Rows)> ReadAsync(VendorListSettings? settings = null)
    {
        var list = connector.Connect(settings ?? Settings);
        var map = new VendorListMap(await list.GetColumnsAsync());
        if (!map.CanWork) throw new ListException("That List has no \"Vender Name\" column, so it doesn't look like the Fuel Team Vendor List.");
        return (list, map, await list.GetItemsAsync());
    }

    /// <summary>Tests settings (before saving them): signs in, reads the columns, counts the rows.</summary>
    public Task<VendorListCheck> TestAsync(VendorListSettings settings) => Task.Run(() => VendorListCheck.RunAsync(connector.Connect(settings)));

    /// <summary>What saving <paramref name="next"/> will do to the List (nothing is changed).</summary>
    public Task<VendorListPlan> PreviewAsync(IReadOnlyList<Vendor> next) => Task.Run(async () =>
    {
        var (_, map, rows) = await ReadAsync();
        return VendorListSync.Plan(session.Vendors.Vendors, next, rows, map);
    });

    /// <summary>The List's rows as vendors (each knowing its row).</summary>
    public Task<IReadOnlyList<Vendor>> LoadAsync() => Task.Run(async () =>
    {
        var (_, map, rows) = await ReadAsync();
        return VendorListSync.Vendors(rows, map);
    });

    /// <summary>
    /// Saves the vendor list in the app, then makes the List match (the app's save stands even if the List can't be
    /// changed), and saves the List's row ids with the vendors so renames stay matched. Returns what to tell the user.
    /// </summary>
    public async Task<string> SaveAsync(IReadOnlyList<Vendor> next)
    {
        var previous = session.Vendors.Vendors;
        await session.SaveVendorsAsync(next);
        VendorListResult result;
        try
        {
            result = await Task.Run(async () =>
            {
                var (list, map, rows) = await ReadAsync();
                var plan = VendorListSync.Plan(previous, next, rows, map);
                return await VendorListSync.ApplyAsync(list, map, plan, next);
            });
        }
        catch (ListException ex)
        {
            return $"Vendor list saved in the app, but the Microsoft List wasn't changed: {ex.Message} Save again once that's fixed to send the additions and changes; any vendors you removed need deleting in Lists by hand.";
        }
        if (result.IdsChanged) await session.SaveVendorsAsync(result.Vendors);
        var text = "Vendor list saved. " + result.Message();
        if (result.Plan.Problems.Count > 0) text += " " + string.Join(" ", result.Plan.Problems);
        if (result.Plan.NotInApp.Count > 0)
            text += $" {result.Plan.NotInApp.Count} row(s) on the List aren't in the app's list and were left alone ({string.Join(", ", result.Plan.NotInApp.Take(5))}{(result.Plan.NotInApp.Count > 5 ? "…" : "")}); Load from the List brings them in.";
        return text;
    }
}
