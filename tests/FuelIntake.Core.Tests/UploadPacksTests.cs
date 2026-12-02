using System.Text.Json;
using FuelIntake.Core.Model;
using FuelIntake.Core.Packets;
using FuelIntake.Core.Uploads;

namespace FuelIntake.Core.Tests;

public class UploadPacksTests
{
    private static readonly DateOnly Day = new(2026, 12, 2);

    [Fact]
    public void NekcasFourPackets_AreTheDefault_WithTheChecklistsNames()
    {
        var packs = new AgencySettings().UploadPacks;
        Assert.Equal("Intake Form Package|Consent Forms Pack|Application Forms Pack|Invoice Packet", string.Join("|", packs.Select(p => p.Name)));
        Assert.Equal("T_Sampleton_signed_intake_12_02_26.pdf|T_Sampleton_fa_consent_forms_26-27.pdf|T_Sampleton_fuel_assistance_12_02_26.pdf|T_Sampleton_invoice_packet_12_02_26.pdf",
            string.Join("|", packs.Select(p => UploadPacks.FileName(p, "Testy", "Sampleton", Day))));
    }

    [Theory]
    [InlineData(2026, 12, "26-27")]
    [InlineData(2027, 3, "26-27")]
    [InlineData(2027, 7, "27-28")]
    [InlineData(2099, 9, "99-00")]
    public void Season_StartsInJuly(int y, int m, string season) => Assert.Equal(season, UploadPacks.Season(new DateOnly(y, m, 1)));

    [Fact]
    public void DocumentsGoWhereTheirNamesSay_ExtrasToTheApplicationPack_NeverStaffOnly()
    {
        var packs = UploadPacks.Nekca();
        string[] docs =
        [
            "GoEngage intake printout.pdf", "NEKCA consent signed.pdf", "3SquaresVT Release.pdf", "Pay stub.pdf",
            "T_Sampleton_fuel_order_12_02_26.pdf", "Vendor invoice 1234.pdf", "T_Sampleton_cover_sheet_12_02_26.pdf", "intake.json",
        ];
        var c = UploadPacks.DefaultChoices(packs, docs);
        Assert.Equal("GoEngage intake printout.pdf", string.Join("|", c[0].Order()));
        Assert.Equal("3SquaresVT Release.pdf|NEKCA consent signed.pdf", string.Join("|", c[1].Order()));
        Assert.Equal("Pay stub.pdf|T_Sampleton_fuel_order_12_02_26.pdf", string.Join("|", c[2].Order()));   // extra docs + Fuel Order/Pledge
        Assert.Equal("T_Sampleton_fuel_order_12_02_26.pdf|Vendor invoice 1234.pdf", string.Join("|", c[3].Order()));
        Assert.DoesNotContain(c, set => set.Any(d => d.Contains("cover_sheet")));
    }

    [Fact]
    public void FreshForms_NeverStaffOnly_AndTheFuelOrderOrPledgeFollowsTheCrisis()
    {
        var pack = new UploadPack { Forms = ["CoverSheet", "Application", "NoSuchForm"], AddsFuelOrderOrPledge = true };
        Assert.Equal("Application,FuelOrder", string.Join(",", UploadPacks.FormsFor(pack, "No Heat")));
        Assert.Equal("Application,ElectricPledge", string.Join(",", UploadPacks.FormsFor(pack, FuelIntake.Core.Lists.CrisisTypes.DisconnectNotice)));
        Assert.DoesNotContain(FormId.GoEngageData, UploadPacks.AllowedForms);
    }

    [Fact]
    public void SavedWithTheAgencySettings_FormsByName()
    {
        var s = new AgencySettings { UploadPacks = [new() { Name = "Mine", FileNamePattern = "{Last}_mine", Forms = ["IncomeExpense"], DocumentKeywords = ["stub"] }] };
        var json = JsonSerializer.Serialize(s);
        Assert.Contains("\"IncomeExpense\"", json);
        var back = JsonSerializer.Deserialize<AgencySettings>(json)!;
        Assert.Equal("Mine", Assert.Single(back.UploadPacks).Name);
        // settings saved before packs existed get NEKCA's four
        Assert.Equal(4, JsonSerializer.Deserialize<AgencySettings>("{}")!.UploadPacks.Count);
        // and a list emptied on purpose stays empty
        Assert.Empty(JsonSerializer.Deserialize<AgencySettings>("{\"UploadPacks\":[]}")!.UploadPacks);
    }
}
