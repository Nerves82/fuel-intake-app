using FuelIntake.Core.Packets;
using FuelIntake.Core.Uploads;

namespace FuelIntake.Core.Tests;

public class GoEngageUploadsTests
{
    private static string File(string pattern) => PacketCatalog.ExpandFileName(pattern, "Testy", "Sampleton", new DateOnly(2026, 12, 2)) + ".pdf";

    [Fact]
    public void FolderName_IsTheClientsName()
    {
        Assert.Equal("GoEngage Uploads for Testy Sampleton", GoEngageUploads.FolderName(" Testy ", "Sampleton"));
        Assert.Equal("GoEngage Uploads for Testy OBrien", GoEngageUploads.FolderName("Testy", "O\"Brien"));
        Assert.Equal("GoEngage Uploads for this client", GoEngageUploads.FolderName(null, " "));
        Assert.True(GoEngageUploads.IsUploadFolder("GoEngage Uploads for Testy Sampleton"));
        Assert.False(GoEngageUploads.IsUploadFolder("GoEngage Uploads for "));
        Assert.False(GoEngageUploads.IsUploadFolder("Client Files"));
    }

    [Fact]
    public void StaffOnlyPdfs_AreNeverCopied()
    {
        // every staff-only packet the Print tab saves is recognised by its name
        foreach (var pack in PacketCatalog.Packs)
            Assert.Equal(pack.StaffOnly, GoEngageUploads.IsStaffOnly(File(pack.FileNamePattern)));
        Assert.True(GoEngageUploads.IsStaffOnly(File(PacketCatalog.CustomStaffOnlyFileNamePattern))); // older PDFs with the dropped forms
        Assert.False(GoEngageUploads.IsStaffOnly(File(PacketCatalog.CustomPattern([FormId.IntakePage1, FormId.FuelOrder]))));
        Assert.True(GoEngageUploads.IsStaffOnly("Sampleton GoEngage Data.pdf"));

        string[] files = ["T_Sampleton_cover_sheet_12_02_26.pdf", "T_Sampleton_fuel_assistance_12_02_26.pdf", "intake.json",
                          "scan 1.PDF", "T_Sampleton_all_forms_12_02_26.pdf", "T_Sampleton_staff_only_forms_12_02_26.pdf", "photo.jpg"];
        Assert.Equal("scan 1.PDF|T_Sampleton_fuel_assistance_12_02_26.pdf", string.Join("|", GoEngageUploads.Uploadable(files)));
        Assert.Equal(3, GoEngageUploads.KeptBack(files).Count);
    }
}
