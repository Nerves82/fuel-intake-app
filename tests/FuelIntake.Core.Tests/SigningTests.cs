using FuelIntake.Core.Activity;
using FuelIntake.Core.Model;
using FuelIntake.Core.Packets;
using FuelIntake.Core.Storage;
using Xunit;

namespace FuelIntake.Core.Tests;

public class SigningTests
{
    private static readonly StaffStamp Pat = new("Pat Example", "pat.example@example.org");
    private static readonly DateTimeOffset At = new(2026, 12, 4, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void TheClientSigns_IntakeApplicationIncomeAnd201SF_NotAccessFuelOrderOrPledge()
    {
        var signed = PacketCatalog.AllForms.Where(Signing.NeedsSignature).ToHashSet();
        Assert.Equal([FormId.IntakePage1, FormId.IntakePage2, FormId.Application, FormId.IncomeExpense,
                FormId.NekcaConsent, FormId.PartnersRelease, FormId.ThreeSquaresRelease, FormId.StatementOfUnderstanding, FormId.EligibilityReview201SF],
            PacketCatalog.AllForms.Where(signed.Contains).ToArray());
        Assert.False(Signing.NeedsSignature(FormId.Access));
        Assert.False(Signing.NeedsSignature(FormId.FuelOrder));
        Assert.False(Signing.NeedsSignature(FormId.ElectricPledge));
    }

    [Fact]
    public void FormsToSign_AreTheGoEngagePackets_PlusThe201SFWhenTheClientHasIt()
    {
        Assert.Equal([PacketCatalog.IntakePackage, PacketCatalog.ConsentForms, PacketCatalog.ApplicationPack], Signing.SignaturePacks(false).ToArray());
        Assert.Equal([PacketCatalog.IntakePackage, PacketCatalog.ConsentForms, PacketCatalog.ApplicationPack, PacketCatalog.EligibilityReview], Signing.SignaturePacks(true).ToArray());
    }

    [Fact]
    public void APrintedPacketWaits_UntilItsSignedCopyIsAdded()
    {
        var r = new IntakeRecord { IsTestData = true };
        Signing.Printed(r, "T_Sampleton_fuel_assistance_12_04_26.pdf", [FormId.Application, FormId.Access, FormId.IncomeExpense, FormId.FuelOrder], 6, Pat, At);
        Signing.Printed(r, "T_Sampleton_cover_sheet_12_04_26.pdf", [FormId.CoverSheet, FormId.GoEngageData], 2, Pat, At);  // nothing to sign
        var files = new[] { "T_Sampleton_fuel_assistance_12_04_26.pdf", "T_Sampleton_cover_sheet_12_04_26.pdf" };

        var waiting = Assert.Single(Signing.Waiting(r, files));
        Assert.Equal(6, waiting.Pages);
        Assert.True(Signing.IsWaiting(r, "t_sampleton_FUEL_assistance_12_04_26.pdf"));

        Signing.Signed(r, "T_Sampleton_fuel_assistance_12_04_26.pdf", 6, Pat, At.AddHours(1));
        Assert.Empty(Signing.Waiting(r, files));
        Assert.True(Signing.IsSigned(r, "T_Sampleton_fuel_assistance_12_04_26.pdf"));
        Assert.Equal(Signing.SignedAction, r.Activity[^1].Action);
    }

    [Fact]
    public void PrintingAgain_StartsWaitingAgain_AndADeletedPdfIsntWaitedFor()
    {
        var r = new IntakeRecord { IsTestData = true };
        Signing.Printed(r, "a.pdf", [FormId.IntakePage1], 1, Pat, At);
        Signing.Signed(r, "a.pdf", 1, Pat, At);
        Signing.Printed(r, "a.pdf", [FormId.IntakePage1, FormId.IntakePage2], 2, Pat, At.AddDays(1));
        Assert.Single(r.Signatures);
        Assert.True(Signing.IsWaiting(r, "a.pdf"));
        Assert.Empty(Signing.Waiting(r, ["b.pdf"]));
        Assert.Throws<InvalidOperationException>(() => Signing.Signed(r, "b.pdf", 1, Pat, At));
    }

    [Fact]
    public void PageCheck_SaysWhatToLookFor()
    {
        Assert.Null(Signing.PageCheck(6, 6));
        Assert.Null(Signing.PageCheck(0, 9));   // page count unknown: no check
        Assert.Contains("missing", Signing.PageCheck(6, 5));
        Assert.Contains("blank backs", Signing.PageCheck(6, 12));
    }

    [Fact]
    public void Signatures_AreBookkeeping_NotFieldChanges_AndSurviveSaving()
    {
        var r = new IntakeRecord { IsTestData = true };
        var before = IntakeJson.Serialize(r);
        Signing.Printed(r, "a.pdf", [FormId.Application], 3, Pat, At);
        Assert.Empty(ActivityLog.Diff(before, IntakeJson.Serialize(r)));
        Assert.DoesNotContain(FuelIntake.Core.Compliance.FieldCatalog.All, f => f.Key.StartsWith("signatures", StringComparison.Ordinal));
        var back = IntakeJson.Deserialize(IntakeJson.Serialize(r));
        Assert.Equal("a.pdf", Assert.Single(back.Signatures).FileName);
        Assert.Empty(IntakeJson.Deserialize("{}").Signatures);
    }
}
