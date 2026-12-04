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
        Assert.Equal([FormId.IntakePage1, FormId.IntakePage2, FormId.Application, FormId.IncomeExpense], PacketCatalog.FormsFor(pack, null));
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
        Assert.Equal(2, PacketCatalog.Packs.ToList().IndexOf(PacketCatalog.ApplicationPack)); // the tabs' default
    }

    [Theory]
    [InlineData(FormId.IntakePage1, true, true)]
    [InlineData(FormId.Application, true, true)]
    [InlineData(FormId.IncomeExpense, true, true)]
    [InlineData(FormId.Access, false, true)]
    [InlineData(FormId.FuelOrder, false, true)]
    [InlineData(FormId.ElectricPledge, false, true)]
    [InlineData(FormId.EligibilityReview201SF, true, false)]
    [InlineData(FormId.ExpeditedSeasonalFuel, false, true)]
    [InlineData(FormId.CoverSheet, false, false)]
    [InlineData(FormId.GoEngageData, false, false)]
    public void WhoSigns(FormId form, bool client, bool staff)
    {
        Assert.Equal(client, Signing.ClientSigns(form));
        Assert.Equal(staff, Signing.StaffSigns(form));
    }
}
