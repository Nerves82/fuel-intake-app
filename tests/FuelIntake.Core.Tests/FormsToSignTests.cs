using FuelIntake.Core.Uploads;
using FuelIntake.Core.Packets;

namespace FuelIntake.Core.Tests;

public class FormsToSignTests
{
    [Fact]
    public void Pack_HasOnlyTheFormsTheClientSigns()
    {
        var pack = PacketCatalog.FormsToSign;
        Assert.Contains(pack, PacketCatalog.Packs);
        Assert.Equal([FormId.IntakePage1, FormId.IntakePage2, FormId.Application, FormId.IncomeExpense,
            FormId.NekcaConsent, FormId.PartnersRelease, FormId.ThreeSquaresRelease, FormId.StatementOfUnderstanding], PacketCatalog.FormsFor(pack, null));
        // the client doesn't sign the ACCESS Verification, Fuel Order or Pledge
        Assert.DoesNotContain(FormId.Access, pack.Forms);
        Assert.DoesNotContain(FormId.FuelOrder, pack.Forms);
        Assert.DoesNotContain(FormId.ElectricPledge, pack.Forms);
        Assert.False(pack.StaffOnly);
    }

    [Fact]
    public void Pack_AddsThe201SF_WhenTheClientHasIt()
    {
        Assert.Contains(FormId.EligibilityReview201SF, PacketCatalog.FormsFor(PacketCatalog.FormsToSign, null, stateReview: true));
        // other packs don't change
        Assert.Equal(PacketCatalog.FormsFor(PacketCatalog.ApplicationPack, null), PacketCatalog.FormsFor(PacketCatalog.ApplicationPack, null, stateReview: true));
    }

    [Fact]
    public void Pack_IsUploadable_AndKeepsTheDefaultPackFirst()
    {
        Assert.False(GoEngageUploads.IsStaffOnly("T_Sampleton_forms_to_sign_12_04_26.pdf"));
        Assert.Contains(PacketCatalog.DefaultPack, PacketCatalog.Packs); // the tabs' default
    }

    [Theory]
    [InlineData(FormId.IntakePage1, true, true)]
    [InlineData(FormId.Application, true, true)]
    [InlineData(FormId.IncomeExpense, true, true)]
    [InlineData(FormId.Access, false, true)]
    [InlineData(FormId.FuelOrder, false, true)]
    [InlineData(FormId.ElectricPledge, false, true)]
    [InlineData(FormId.EligibilityReview201SF, true, true)]
    [InlineData(FormId.ExpeditedSeasonalFuel, false, true)]
    [InlineData(FormId.NekcaConsent, true, true)]
    [InlineData(FormId.PartnersRelease, true, false)]
    [InlineData(FormId.ThreeSquaresRelease, true, false)]
    [InlineData(FormId.StatementOfUnderstanding, true, true)]
    public void WhoSigns(FormId form, bool client, bool staff)
    {
        Assert.Equal(client, Signing.ClientSigns(form));
        Assert.Equal(staff, Signing.StaffSigns(form));
    }

    [Fact]
    public void ConsentForms_AreAPack_WithPageCodes_AndGoInTheConsentUploadPacket()
    {
        var pack = PacketCatalog.ConsentForms;
        Assert.Contains(pack, PacketCatalog.Packs);
        Assert.Equal([FormId.NekcaConsent, FormId.PartnersRelease, FormId.ThreeSquaresRelease, FormId.StatementOfUnderstanding], PacketCatalog.FormsFor(pack, null));
        Assert.All(pack.Forms, f => Assert.True(PageCodes.HasPageCodes(f)));
        Assert.All(pack.Forms, f => Assert.Equal(f, PageCodes.Decode(PageCodes.Encode(new PageCode(f, 1, 42)))!.Form));
        // the print and each form on its own go in NEKCA's "Consent Forms Pack" upload, never the application's
        var consent = UploadPacks.Nekca().Single(p => p.Name == "Consent Forms Pack");
        foreach (var pattern in pack.Forms.Select(PacketCatalog.SingleFormPattern).Append(pack.FileNamePattern))
        {
            var file = PacketCatalog.ExpandFileName(pattern, "Testy", "Sampleton", new DateOnly(2026, 12, 4)) + ".pdf";
            Assert.True(UploadPacks.Matches(consent, file), file);
            Assert.False(GoEngageUploads.IsStaffOnly(file));
        }
    }

    [Fact]
    public void StaffAndAllSignaturePacks_PickTheRightForms()
    {
        var staff = PacketCatalog.FormsFor(PacketCatalog.StaffSignatures, null);
        Assert.Contains(FormId.Access, staff);
        Assert.Contains(FormId.FuelOrder, staff);                       // the crisis's order, not the pledge too
        Assert.DoesNotContain(FormId.ElectricPledge, staff);
        Assert.DoesNotContain(FormId.PartnersRelease, staff);           // the client signs it alone
        Assert.Contains(FormId.ElectricPledge, PacketCatalog.FormsFor(PacketCatalog.StaffSignatures, FuelIntake.Core.Lists.CrisisTypes.DisconnectNotice));
        Assert.Contains(FormId.EligibilityReview201SF, PacketCatalog.FormsFor(PacketCatalog.StaffSignatures, null, stateReview: true));
        Assert.All(staff, f => Assert.True(Signing.StaffSigns(f)));

        var all = PacketCatalog.FormsFor(PacketCatalog.AllSignatures, null);
        Assert.Contains(FormId.PartnersRelease, all);
        Assert.Contains(FormId.Access, all);
        Assert.All(all, f => Assert.True(Signing.ClientSigns(f) || Signing.StaffSigns(f)));
        Assert.Equal(PacketCatalog.AllForms.Where(f => (Signing.ClientSigns(f) || Signing.StaffSigns(f))
                && f is not (FormId.ElectricPledge or FormId.EligibilityReview201SF)), all);

        foreach (var pack in new[] { PacketCatalog.StaffSignatures, PacketCatalog.AllSignatures })
        {
            Assert.Contains(pack, PacketCatalog.Packs);
            Assert.False(GoEngageUploads.IsStaffOnly(PacketCatalog.ExpandFileName(pack.FileNamePattern, "Testy", "Sampleton", new DateOnly(2026, 12, 4)) + ".pdf"));
        }
    }
}
