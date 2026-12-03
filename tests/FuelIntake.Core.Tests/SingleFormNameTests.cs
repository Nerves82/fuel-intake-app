using FuelIntake.Core.Contacts;
using FuelIntake.Core.Packets;
using FuelIntake.Core.Uploads;
using Xunit;

namespace FuelIntake.Core.Tests;

public class SingleFormNameTests
{
    private static string Name(string pattern) => PacketCatalog.ExpandFileName(pattern, "Testy", "Sampleton", new DateOnly(2026, 12, 3), "MM_dd_yy");

    [Fact]
    public void OneForm_IsNamedAfterIt()
    {
        Assert.Equal("T_Sampleton_fuel_order_12_03_26", Name(PacketCatalog.CustomPattern([FormId.FuelOrder])));
        Assert.Equal("T_Sampleton_access_verification_12_03_26", Name(PacketCatalog.CustomPattern([FormId.Access])));
        Assert.Equal("T_Sampleton_forms_12_03_26", Name(PacketCatalog.CustomPattern([FormId.FuelOrder, FormId.Access])));
        Assert.Equal("T_Sampleton_staff_only_forms_12_03_26", Name(PacketCatalog.CustomPattern([FormId.CoverSheet, FormId.Access])));
        Assert.Equal(PacketCatalog.CustomFileNamePattern, PacketCatalog.CustomPattern([]));
    }

    [Fact]
    public void EveryForm_HasItsOwnName_AndStaffOnlyOnesAreNeverUploaded()
    {
        var names = PacketCatalog.AllForms.Select(f => Name(PacketCatalog.SingleFormPattern(f)) + ".pdf").ToList();
        Assert.Equal(names.Count, names.Distinct().Count());
        foreach (var f in PacketCatalog.AllForms)
            Assert.Equal(PacketCatalog.IsStaffOnly(f), GoEngageUploads.IsStaffOnly(Name(PacketCatalog.SingleFormPattern(f)) + ".pdf"));
    }

    [Fact]
    public void AFuelOrderOnItsOwn_GoesInTheUploadPacksThatTakeFuelOrders()
    {
        var packs = UploadPacks.Nekca();
        var file = Name(PacketCatalog.SingleFormPattern(FormId.FuelOrder)) + ".pdf";
        Assert.Equal(["Application Forms Pack", "Invoice Packet"], packs.Where(p => UploadPacks.Matches(p, file)).Select(p => p.Name).ToArray());
    }

    [Fact]
    public void AutoNames_IncludeSingleForms_SoTheNameFollowsTheSelection()
    {
        var auto = PacketCatalog.AutoNamePatterns.ToList();
        Assert.Contains(PacketCatalog.SingleFormPattern(FormId.FuelOrder), auto);
        Assert.Contains(PacketCatalog.ApplicationPack.FileNamePattern, auto);
        Assert.Contains(PacketCatalog.CustomFileNamePattern, auto);
    }

    [Fact]
    public void BlankPaperwork_OneFormIsNamedAfterItToo()
    {
        var pat = new StaffMember("Pat Example", "PE", null, null);
        Assert.Equal("blank_fuel_order", BlankPaperwork.FileName(null, null, [FormId.FuelOrder]));
        Assert.Equal("blank_forms_PE", BlankPaperwork.FileName(null, pat, [FormId.FuelOrder, FormId.Access]));
        Assert.True(BlankPaperwork.IsAutoName("blank_fuel_order_PE", [pat]));
        Assert.True(BlankPaperwork.IsAutoName("blank_fuel_assistance", [pat]));
        Assert.False(BlankPaperwork.IsAutoName("my fuel order", [pat]));
    }
}
