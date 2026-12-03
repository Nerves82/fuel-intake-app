using FuelIntake.Core.Contacts;
using FuelIntake.Core.Packets;
using Xunit;

namespace FuelIntake.Core.Tests;

public class BlankPaperworkTests
{
    private static readonly StaffMember Pat = new("Pat Example", "PE", "8025550100", "pat.example@example.org");

    [Fact]
    public void FileNames_SayWhatPackItIs_AndWhoseDetailsAreOnIt()
    {
        Assert.Equal("blank_fuel_assistance", BlankPaperwork.FileName(PacketCatalog.ApplicationPack));
        Assert.Equal("blank_signed_intake_PE", BlankPaperwork.FileName(PacketCatalog.IntakePackage, Pat));
        Assert.Equal("blank_201SF", BlankPaperwork.FileName(PacketCatalog.EligibilityReview));
        Assert.Equal("blank_all_forms", BlankPaperwork.FileName(PacketCatalog.All));
        Assert.Equal("blank_forms", BlankPaperwork.FileName(null));
        Assert.Equal("blank_forms_Testy_Sampleton", BlankPaperwork.FileName(null, new StaffMember("Testy Sampleton", null, null, null)));
    }

    [Fact]
    public void Record_HasNothingAboutAClient_OnlyTheStaffMember()
    {
        var blank = BlankPaperwork.Record();
        Assert.Null(blank.Client.State);
        Assert.Null(blank.Staff.StaffName);
        Assert.Null(blank.Staff.AppDate);
        Assert.Empty(blank.Household);

        var withStaff = BlankPaperwork.Record(Pat);
        Assert.Equal("Pat Example", withStaff.Staff.StaffName);
        Assert.Null(withStaff.Client.FirstName);
        Assert.Null(withStaff.Staff.AppDate);
    }

    [Fact]
    public void Folder_IsInTheTeamSettingsFolder()
    {
        var root = Path.Combine("team", "Fuel");
        Assert.Equal(Path.Combine(root, "_Fuel Intake Settings", "Blank forms"), BlankPaperwork.Folder(root));
    }

    [Fact]
    public void FileNameGuide_ShowsHowToNameAFile_WithoutAClientOrDate()
    {
        Assert.Equal("F_Last_signed_intake_mm_dd_yy", PacketCatalog.FileNameGuide(PacketCatalog.IntakePackage.FileNamePattern));
        Assert.Equal("F_Last_fuel_assistance_yyyy-mm-dd", PacketCatalog.FileNameGuide(PacketCatalog.ApplicationPack.FileNamePattern, "yyyy-MM-dd"));
    }
}
