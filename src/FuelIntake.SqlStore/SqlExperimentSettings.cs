using System.Text.Json;
using Azure.Identity;
using Azure.Security.KeyVault.Secrets;

namespace FuelIntake.SqlStore;

/// <summary>
/// Switches Fuel Intake onto the database. Read from %LOCALAPPDATA%\FuelIntake\<see cref="FileName"/> (one laptop, for
/// trying things) or, failing that, from "_Fuel Intake Settings\<see cref="TeamFileName"/>" in the client files folder
/// (everyone using that folder, for the switch-over). No file = the normal intake.json storage.
/// </summary>
/// <param name="ConnectionString">
/// Use Microsoft Entra sign-in ("Authentication=Active Directory Interactive"), never a SQL password: no database
/// password sits on a laptop. PROD refuses a connection string with a password in it.
/// </param>
/// <param name="Database">"DEV" (test clients only) or "PROD" (real clients only).</param>
/// <param name="SsnKey">DEV only: base64 of 32 random bytes that encrypts test SSNs.</param>
/// <param name="SsnKeyVaultSecret">
/// PROD: the Key Vault secret holding the SSN key (base64 of 32 bytes), e.g. https://nekca-kv.vault.azure.net/secrets/fuel-ssn-key.
/// Read with the staff member's Microsoft sign-in, so only people given access to the vault can read SSNs.
/// </param>
/// <param name="UseDatabaseLists">Staff, vendors, agency settings and compliance standards come from the database too.</param>
/// <param name="ApplySchema">Create or upgrade the tables at start-up (needs a database admin's sign-in).</param>
public sealed record SqlExperimentSettings(
    string ConnectionString,
    string Database = "DEV",
    string? SsnKey = null,
    string? SsnKeyVaultSecret = null,
    bool UseDatabaseLists = false,
    bool ApplySchema = false)
{
    public const string FileName = "sql-experiment.json";
    public const string TeamFileName = "database.json";

    private static readonly JsonSerializerOptions Options = new() { PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    public DatabaseKind Kind => string.Equals(Database, "PROD", StringComparison.OrdinalIgnoreCase) ? DatabaseKind.Prod : DatabaseKind.Dev;

    /// <summary>The settings, or null when the file isn't there. Throws with a plain message when it's unusable.</summary>
    public static SqlExperimentSettings? TryLoad(string path) =>
        File.Exists(path) ? Parse(File.ReadAllText(path)) : null;

    public static SqlExperimentSettings Parse(string json)
    {
        SqlExperimentSettings? s;
        try { s = JsonSerializer.Deserialize<SqlExperimentSettings>(json, Options); }
        catch (JsonException ex) { throw new InvalidOperationException("The database settings file isn't valid JSON.", ex); }
        if (s is null || string.IsNullOrWhiteSpace(s.ConnectionString))
            throw new InvalidOperationException("The database settings file needs a connectionString.");
        if (!string.Equals(s.Database, "DEV", StringComparison.OrdinalIgnoreCase) && !string.Equals(s.Database, "PROD", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The database settings file: \"database\" must be \"DEV\" or \"PROD\".");
        if (s.Kind == DatabaseKind.Prod)
        {
            if (!string.IsNullOrWhiteSpace(s.SsnKey))
                throw new InvalidOperationException("PROD: the SSN key must be in Key Vault (ssnKeyVaultSecret), not in this file.");
            if (string.IsNullOrWhiteSpace(s.SsnKeyVaultSecret))
                throw new InvalidOperationException("PROD needs ssnKeyVaultSecret (the Key Vault secret holding the SSN key).");
            var cs = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(s.ConnectionString);
            if (!string.IsNullOrEmpty(cs.Password))
                throw new InvalidOperationException("PROD: sign in with Microsoft (Authentication=Active Directory Interactive), not a database password.");
        }
        else if (string.IsNullOrWhiteSpace(s.SsnKey))
            throw new InvalidOperationException("DEV needs ssnKey (base64 of 32 random bytes).");
        return s;
    }

    /// <summary>The SSN encryption key: from the file (DEV) or Key Vault (PROD, with the user's Microsoft sign-in).</summary>
    public async Task<ISsnProtector> SsnProtectorAsync(CancellationToken ct = default)
    {
        string text;
        if (Kind == DatabaseKind.Prod)
        {
            var uri = new Uri(SsnKeyVaultSecret!);
            // https://<vault>.vault.azure.net/secrets/<name>[/<version>]
            var parts = uri.AbsolutePath.Trim('/').Split('/');
            if (parts.Length < 2 || parts[0] != "secrets")
                throw new InvalidOperationException("ssnKeyVaultSecret should look like https://<vault>.vault.azure.net/secrets/<name>.");
            var client = new SecretClient(new Uri($"{uri.Scheme}://{uri.Host}"), new InteractiveBrowserCredential());
            var secret = await client.GetSecretAsync(parts[1], parts.Length > 2 ? parts[2] : null, ct);
            text = secret.Value.Value;
        }
        else text = SsnKey ?? "";

        byte[] key;
        try { key = Convert.FromBase64String(text.Trim()); }
        catch (FormatException) { throw new InvalidOperationException("The SSN key must be base64 of 32 random bytes."); }
        return new AesGcmSsnProtector(key);
    }

    /// <summary>DEV's key, without Key Vault (tests and the preview).</summary>
    public ISsnProtector SsnProtector() =>
        Kind == DatabaseKind.Dev ? SsnProtectorAsync().GetAwaiter().GetResult()
            : throw new InvalidOperationException("PROD reads its key from Key Vault: use SsnProtectorAsync.");
}
