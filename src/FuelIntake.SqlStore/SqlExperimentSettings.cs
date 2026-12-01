using System.Text.Json;

namespace FuelIntake.SqlStore;

/// <summary>
/// Switches the SQL experiment on for one Windows user: a file named <see cref="FileName"/> next to the app's other
/// per-user settings (%LOCALAPPDATA%\FuelIntake). No file = the normal intake.json storage, as before.
/// </summary>
/// <param name="ConnectionString">
/// The DEV database. Prefer Microsoft Entra sign-in ("Authentication=Active Directory Interactive") over a SQL
/// password, so no database password sits on the laptop.
/// </param>
/// <param name="SsnKey">Base64 of 32 random bytes: encrypts SSNs before they're saved. DEV only.</param>
/// <param name="Database">Must be "DEV". The experiment never writes to a production database.</param>
/// <param name="ApplySchema">Create or upgrade the tables at start-up (DEV only).</param>
public sealed record SqlExperimentSettings(string ConnectionString, string SsnKey, string Database = "DEV", bool ApplySchema = false)
{
    public const string FileName = "sql-experiment.json";

    private static readonly JsonSerializerOptions Options = new() { PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    /// <summary>The settings, or null when the file isn't there. Throws with a plain message when it's unusable.</summary>
    public static SqlExperimentSettings? TryLoad(string path) =>
        File.Exists(path) ? Parse(File.ReadAllText(path)) : null;

    public static SqlExperimentSettings Parse(string json)
    {
        SqlExperimentSettings? s;
        try { s = JsonSerializer.Deserialize<SqlExperimentSettings>(json, Options); }
        catch (JsonException ex) { throw new InvalidOperationException($"{FileName} isn't valid JSON.", ex); }
        if (s is null || string.IsNullOrWhiteSpace(s.ConnectionString))
            throw new InvalidOperationException($"{FileName} needs a connectionString.");
        if (!string.Equals(s.Database, "DEV", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"{FileName}: the experiment only uses the DEV database (\"database\": \"DEV\").");
        return s;
    }

    public ISsnProtector SsnProtector()
    {
        byte[] key;
        try { key = Convert.FromBase64String(SsnKey ?? ""); }
        catch (FormatException) { throw new InvalidOperationException($"{FileName}: ssnKey must be base64 of 32 random bytes."); }
        return new AesGcmSsnProtector(key);
    }
}
