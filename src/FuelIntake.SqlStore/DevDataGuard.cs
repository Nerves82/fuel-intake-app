using FuelIntake.Core.Model;
using FuelIntake.Core.Storage;

namespace FuelIntake.SqlStore;

/// <summary>
/// The DEV database holds made-up test data only (NEKCA CRM hard rule). These checks run before anything is written,
/// so a real client can't reach it even if someone points the experiment at the team's SharePoint folder.
/// </summary>
public static class DevDataGuard
{
    /// <summary>Only test clients ("_TEST " folders) go to the DEV database; everyone else stays in intake.json.</summary>
    public static bool UsesDatabase(string folderName) =>
        folderName.StartsWith(ClientFolders.TestPrefix, StringComparison.Ordinal);

    /// <summary>Why this record mustn't be saved to the DEV database, or null when it's fine.</summary>
    public static string? Problem(string folderName, IntakeRecord record)
    {
        if (!UsesDatabase(folderName))
            return "Only test clients are saved to the development database.";
        if (!record.IsTestData)
            return "This record isn't marked as test data, so it can't go to the development database.";
        foreach (var m in record.Household)
        {
            var digits = new string((m.Ssn ?? "").Where(char.IsAsciiDigit).ToArray());
            if (digits.Length > 0 && !digits.StartsWith("000", StringComparison.Ordinal))
                return "Test clients in the development database must use made-up SSNs starting 000.";
        }
        return null;
    }
}
