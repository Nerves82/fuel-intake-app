using FuelIntake.Core.Forms;
using FuelIntake.Core.Model;
using Xunit;

namespace FuelIntake.Core.Tests;

public class AccessVerificationTests
{
    private static IReadOnlyList<string> Blank(IntakeRecord r) => AccessVerification.StillBlank(r, new IntakeCalculations(r, FakeIntake.Context()));

    private static IntakeRecord Complete()
    {
        var r = new IntakeRecord { IsTestData = true };
        r.Client.FirstName = "Testy"; r.Client.LastName = "Sampleton";
        r.Household = [new() { Ssn = "000-12-3401", Disabled = "N", IncomePerMonth = 900m, IncomeSource = "Employment", IncomeVerifiedDate = FakeIntake.Today }];
        r.Client.Benefits.Snap = true; r.Client.Benefits.SnapAmount = 50m; r.Client.Benefits.SnapVerifiedDate = FakeIntake.Today;
        r.Application.SeasonalFuelStatus = "Active";
        r.FuelElectric.SeasonalFuelAmountGranted = 1200m; r.FuelElectric.SeasonalFuelDateGranted = FakeIntake.Today;
        r.FuelElectric.FuelType = "Oil"; r.FuelElectric.Vendor = "Example Fuel Co"; r.FuelElectric.VendorAccount = "TEST-1";
        return r;
    }

    [Fact]
    public void NothingListed_WhenTheFormIsFilledIn() => Assert.Empty(Blank(Complete()));

    [Fact]
    public void ListsEachMembersBlanks_OnlyForTheFourOnTheForm()
    {
        var r = Complete();
        r.Household[0].IncomeVerifiedDate = null;
        for (var i = 2; i <= 5; i++) r.Household.Add(new() { FirstName = $"Demo{i}", LastName = "Sampleton", Disabled = "N", Ssn = "000-12-340" + i });
        r.Household[2].Ssn = null;            // member 3
        r.Household[4].Ssn = null;            // member 5: not on the form
        r.Household[1].IncomePerMonth = 100m; // member 2: income, not verified
        Assert.Equal("Head of household: income verified date|Member 2: income verified date|Member 3: SSN", string.Join("|", Blank(r)));
    }

    [Fact]
    public void SnapAndSeasonalFuel_OnlyAskedForWhenTheyApply()
    {
        var r = Complete();
        r.Client.Benefits.SnapVerifiedDate = null;
        r.FuelElectric.SeasonalFuelAmountGranted = null;
        Assert.Equal("SNAP verified date|Seasonal Fuel amount granted", string.Join("|", Blank(r)));

        r.Client.Benefits.Snap = false;                 // no SNAP: nothing to verify
        r.Application.SeasonalFuelStatus = "Pending";   // not granted yet: no amount or date
        Assert.Empty(Blank(r));

        r.Application.SeasonalFuelStatus = null;
        Assert.Equal("Seasonal Fuel status", Assert.Single(Blank(r)));
    }

    [Fact]
    public void VendorOrElectricProvider_AndTheirAccountNumbers()
    {
        var r = Complete();
        r.FuelElectric.Vendor = null; r.FuelElectric.VendorAccount = null; r.FuelElectric.FuelType = null;
        Assert.Equal("Fuel type|Fuel vendor or electric provider", string.Join("|", Blank(r)));

        r.FuelElectric.FuelType = "Electric"; r.FuelElectric.ElectricProvider = "Example Electric";
        Assert.Equal("Electric account #", Assert.Single(Blank(r)));
    }
}
