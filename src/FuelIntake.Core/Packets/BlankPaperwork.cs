using FuelIntake.Core.Contacts;
using FuelIntake.Core.Model;

namespace FuelIntake.Core.Packets;

/// <summary>
/// Blank paperwork: the same packs and forms as a client's, printed with nothing about a client on them, either
/// completely blank or with one staff member's details (name, initials, phone, email) filled in.
/// </summary>
public static class BlankPaperwork
{
    /// <summary>Saved in the team's settings folder, so everyone can reprint them.</summary>
    public const string FolderName = "Blank forms";

    public static string Folder(string dataFolderRoot) =>
        System.IO.Path.Combine(Hosting.DataFolderRules.SettingsFolder(dataFolderRoot), FolderName);

    /// <summary>An empty record to print from (no state either), with <paramref name="staff"/> as the intake staff.</summary>
    public static IntakeRecord Record(StaffMember? staff = null)
    {
        var r = new IntakeRecord();
        r.Client.State = null;
        if (staff is not null) r.Staff.StaffName = staff.Name;
        return r;
    }

    /// <summary>
    /// "blank_fuel_assistance" for the Application Forms Pack (the pack's own file name without the client and date),
    /// "blank_forms" for a custom selection; "_PE" added for a staff member's copy (their initials, or their name).
    /// </summary>
    public static string FileName(PacketDefinition? pack, StaffMember? staff = null)
    {
        var what = (pack?.FileNamePattern ?? PacketCatalog.CustomFileNamePattern)
            .Replace("{Initial}", "").Replace("{First}", "").Replace("{Last}", "").Replace("{Date}", "")
            .Trim('_', ' ', '-');
        while (what.Contains("__", StringComparison.Ordinal)) what = what.Replace("__", "_", StringComparison.Ordinal);
        var who = staff is null ? "" : "_" + (string.IsNullOrWhiteSpace(staff.Initials) ? staff.Name.Trim().Replace(' ', '_') : staff.Initials.Trim());
        return Storage.ClientFolders.SafeName($"blank_{what}{who}");
    }
}
