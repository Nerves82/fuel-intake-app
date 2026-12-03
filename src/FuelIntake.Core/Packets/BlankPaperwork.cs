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

    /// <summary>Whether a name is one the page made (so changing the choice may rename it).</summary>
    public static bool IsAutoName(string name, IEnumerable<StaffMember> staff)
    {
        var who = staff.Select(s => (StaffMember?)s).Prepend(null).ToList();
        var packs = PacketCatalog.Packs.Select(p => (PacketDefinition?)p).Prepend(null).ToList();
        return name.Length == 0
            || who.Any(s => packs.Any(p => name == FileName(p, s))
                         || PacketCatalog.AllForms.Any(f => name == FileName(null, s, [f])));
    }

    /// <summary>
    /// "blank_fuel_order" for a single form, "blank_fuel_assistance" for the Application Forms Pack (the pack's own file name without the client and date),
    /// "blank_forms" for a custom selection; "_PE" added for a staff member's copy (their initials, or their name).
    /// </summary>
    public static string FileName(PacketDefinition? pack, StaffMember? staff = null, IEnumerable<FormId>? forms = null)
    {
        var custom = forms?.Distinct().ToList() is { Count: 1 } one ? PacketCatalog.SingleFormPattern(one[0]) : PacketCatalog.CustomFileNamePattern;
        var what = (pack?.FileNamePattern ?? custom)
            .Replace("{Initial}", "").Replace("{First}", "").Replace("{Last}", "").Replace("{Date}", "")
            .Trim('_', ' ', '-');
        while (what.Contains("__", StringComparison.Ordinal)) what = what.Replace("__", "_", StringComparison.Ordinal);
        var who = staff is null ? "" : "_" + (string.IsNullOrWhiteSpace(staff.Initials) ? staff.Name.Trim().Replace(' ', '_') : staff.Initials.Trim());
        return Storage.ClientFolders.SafeName($"blank_{what}{who}");
    }
}
