using FuelIntake.Core.Compliance;
using FuelIntake.Core.Contacts;
using FuelIntake.Core.Email;
using FuelIntake.Core.Lists;
using FuelIntake.Core.Model;
using FuelIntake.Core.Packets;

namespace FuelIntake.Core.Tests;

public class ExpeditedSeasonalFuelTests
{
    private static AgencySettings Settings() => new()
    {
        StateContacts = [new("ESD Example District Office", "esd.example@example.gov; other@example.gov"), new("No Email Office", null)],
    };

    private static (IntakeRecord R, IntakeCalculations C) Client()
    {
        var r = FuelIntake.Core.TestData.SampleIntakes.Vermont201SFOnly("Testy", "Sampleton", FakeIntake.Today);
        r.Application.ComplianceStandard = ComplianceSettings.ExpeditedSFName;
        r.Staff.StaffName = "Pat Example";
        r.Expedited.DistrictOffice = "esd example district office";
        r.Expedited.SfStatus = ChoiceLists.SfAttached;
        return (r, new IntakeCalculations(r, FakeIntake.Context() with { Settings = Settings() }));
    }

    [Fact]
    public void Email_GoesToThePickedOffice_WithoutTheSsn()
    {
        var (r, c) = Client();
        var mail = ExpeditedSeasonalFuelEmail.Build(r, c, Settings(), new DateOnly(2026, 12, 2));
        Assert.Equal("esd.example@example.gov|other@example.gov", string.Join("|", mail.To));
        Assert.Equal("Expedited Seasonal Fuel Request - Testy Sampleton", mail.Subject);
        Assert.Contains("SF application status: 201SF Attached", mail.Body);
        Assert.Contains("from NEKCA Crisis Fuel", mail.Body);
        Assert.DoesNotContain("000-12-36", mail.Body);
        Assert.DoesNotContain("{", mail.Body);
        Assert.Empty(ExpeditedSeasonalFuelEmail.Problems(r, Settings()));
    }

    [Fact]
    public void Problems_SayWhatsMissing()
    {
        var (r, _) = Client();
        Assert.Contains(ExpeditedSeasonalFuelEmail.Problems(r, new AgencySettings()), p => p.Contains("State of Vermont"));
        r.Expedited.DistrictOffice = "No Email Office";
        Assert.Contains(ExpeditedSeasonalFuelEmail.Problems(r, Settings()), p => p.Contains("has no email"));
        r.Expedited.DistrictOffice = null; r.Expedited.SfStatus = null;
        var problems = ExpeditedSeasonalFuelEmail.Problems(r, Settings());
        Assert.Contains(problems, p => p.Contains("district office"));
        Assert.Contains(problems, p => p.Contains("SF application status"));
    }

    [Fact]
    public void Pdf_IsTheCoverThenThe201SF_WhenAttached()
    {
        var (r, _) = Client();
        Assert.Equal("ExpeditedSeasonalFuel,EligibilityReview201SF", string.Join(",", ExpeditedSeasonalFuelEmail.Forms(r)));
        r.Expedited.SfStatus = "SF Active";
        Assert.Equal("ExpeditedSeasonalFuel", string.Join(",", ExpeditedSeasonalFuelEmail.Forms(r)));
        Assert.Equal("ExpeditedSeasonalFuel,EligibilityReview201SF",
            string.Join(",", PacketCatalog.FormsFor(PacketCatalog.ExpeditedSeasonalFuel, null)));
        Assert.Equal("T_Sampleton_expedited_seasonal_fuel_12_02_26.pdf", ExpeditedSeasonalFuelEmail.PdfFileName(r, new DateOnly(2026, 12, 2)));
        Assert.False(PacketCatalog.IsStaffOnly(FormId.ExpeditedSeasonalFuel));
    }

    [Fact]
    public void ItsOwnStandard_WithBothStateTabs()
    {
        var c = ComplianceSettings.Defaults();
        Assert.True(c.HasExpeditedSF);
        var (r, _) = Client();
        Assert.Equal($"{InputTabs.ExpeditedSF},{InputTabs.Vermont201SF}", string.Join(",", InputTabs.For(r, c).Select(t => t.Id)));
        var s = ComplianceSettings.ExpeditedSeasonalFuel();
        Assert.Contains("expedited.districtOffice", s.Required);
        Assert.Contains("household[*].ssn", s.Required);
        Assert.Equal(InputTabs.ExpeditedSFTitle, FieldCatalog.Find("expedited.sfStatus")!.Tab);
        // the 201SF standard itself is unchanged
        Assert.DoesNotContain("expedited.sfStatus", ComplianceSettings.Vermont201SF().Required);
        Assert.Empty(ComplianceRules.Missing(r, s).Where(m => m.Field.Key.StartsWith("expedited", StringComparison.Ordinal)));
    }
}
