using FuelIntake.Core.Model;
using FuelIntake.Core.Storage;

namespace FuelIntake.SqlStore;

/// <summary>Which database the app is pointed at. They never hold the same kind of client.</summary>
public enum DatabaseKind
{
    /// <summary>Made-up test data only (NEKCA CRM hard rule): test clients go here, real clients stay in intake.json.</summary>
    Dev,
    /// <summary>Real clients only: practice clients stay in intake.json so they never mix with real records.</summary>
    Prod,
}

/// <summary>
/// Decides which clients a database may hold, and checks every record before it's written. DEV must never receive a real
/// client, even if someone points the app at the team's SharePoint folder; PROD never receives practice data.
/// </summary>
public static class DataGuard
{
    /// <summary>True when this client folder's record belongs in the database rather than intake.json.</summary>
    public static bool UsesDatabase(DatabaseKind kind, string folderName)
    {
        var test = folderName.StartsWith(ClientFolders.TestPrefix, StringComparison.Ordinal);
        return kind == DatabaseKind.Dev
            ? test
            : !test && !folderName.StartsWith(ClientFolders.HiddenPrefix, StringComparison.Ordinal);
    }

    /// <summary>Why this record mustn't be saved to the database, or null when it's fine.</summary>
    public static string? Problem(DatabaseKind kind, string folderName, IntakeRecord record)
    {
        if (!UsesDatabase(kind, folderName))
            return kind == DatabaseKind.Dev
                ? "Only test clients are saved to the development database."
                : "Test and app folders aren't saved to the production database.";

        if (kind == DatabaseKind.Prod)
            return record.IsTestData ? "This is test data, so it can't go to the production database." : null;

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
