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
/// <param name="FilesContainerUrl">
/// Clients without folders: the private blob container for their files (PDFs, scans, consent forms), e.g.
/// https://nekcaprodfiles.blob.core.windows.net/client-files. Signed in with the staff member's Microsoft account.
/// With this (or <paramref name="FilesConnectionString"/>), the client list and files come from the database and storage,
/// not from client folders, and the lists come from the database too.
/// </param>
/// <param name="FilesConnectionString">DEV only: a storage connection string (Azurite on a dev machine). Holds an account key, so PROD refuses it.</param>
/// <param name="FilesContainer">With <paramref name="FilesConnectionString"/>: the container name (made if missing).</param>
/// <param name="Use">
/// <c>"PROD"</c>: use NEKCA's production database, vault and file storage, whose names are built into the app
/// (<see cref="Production"/>). The file then needs nothing else; <c>applySchema</c> may be added (an admin's first start).
/// </param>
public sealed record SqlExperimentSettings(
    string ConnectionString,
    string Database = "DEV",
    string? SsnKey = null,
    string? SsnKeyVaultSecret = null,
    bool UseDatabaseLists = false,
    bool ApplySchema = false,
    string? FilesContainerUrl = null,
    string? FilesConnectionString = null,
    string? FilesContainer = null,
    string? Use = null)
{
    /// <summary>
    /// NEKCA's production resources (names only: nothing secret). Staff sign in with their NEKCA Microsoft accounts; access
    /// comes from the "Fuel Intake staff" Entra group. Used only when a settings file says <c>"use": "PROD"</c>.
    /// </summary>
    public static SqlExperimentSettings Production { get; } = new(
        ConnectionString: "Server=tcp:nekca-prod-server.database.windows.net,1433;Database=nekca_crm_prod;" +
                          "Authentication=Active Directory Interactive;Encrypt=True;Connection Timeout=60",
        Database: "PROD",
        SsnKeyVaultSecret: "https://nekca-prod-kv.vault.azure.net/secrets/fuel-ssn-key",
        UseDatabaseLists: true,
        FilesContainerUrl: "https://nekcaprodfiles.blob.core.windows.net/client-files");

    public const string FileName = "sql-experiment.json";
    public const string TeamFileName = "database.json";

    private static readonly JsonSerializerOptions Options = new() { PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    /// <summary>Clients live only in the database and blob storage (no client folders).</summary>
    public bool ClientsWithoutFolders => !string.IsNullOrWhiteSpace(FilesContainerUrl) || !string.IsNullOrWhiteSpace(FilesConnectionString);

    /// <summary>Staff, vendors, settings and compliance come from the database (always, once clients have no folders).</summary>
    public bool ListsFromDatabase => UseDatabaseLists || ClientsWithoutFolders;

    /// <summary>
    /// One Microsoft sign-in for Key Vault and blob storage per run of the app (the database connection signs in through
    /// its own driver).
    /// </summary>
    private static readonly Lazy<Azure.Core.TokenCredential> SignIn = new(() => new InteractiveBrowserCredential());

    public DatabaseKind Kind => string.Equals(Database, "PROD", StringComparison.OrdinalIgnoreCase) ? DatabaseKind.Prod : DatabaseKind.Dev;

    /// <summary>The settings, or null when the file isn't there. Throws with a plain message when it's unusable.</summary>
    public static SqlExperimentSettings? TryLoad(string path) =>
        File.Exists(path) ? Parse(File.ReadAllText(path)) : null;

    public static SqlExperimentSettings Parse(string json)
    {
        SqlExperimentSettings? s;
        try { s = JsonSerializer.Deserialize<SqlExperimentSettings>(json, Options); }
        catch (JsonException ex) { throw new InvalidOperationException("The database settings file isn't valid JSON.", ex); }
        if (s is { Use: { } use })
        {
            if (!string.Equals(use, "PROD", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The database settings file: \"use\" can only be \"PROD\".");
            if (!string.IsNullOrWhiteSpace(s.ConnectionString) || s.SsnKey is not null || s.SsnKeyVaultSecret is not null
                || s.FilesContainerUrl is not null || s.FilesConnectionString is not null)
                throw new InvalidOperationException("The database settings file: with \"use\": \"PROD\", leave everything else out (the names are built in).");
            return Production with { ApplySchema = s.ApplySchema };
        }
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

        if (!string.IsNullOrWhiteSpace(s.FilesConnectionString))
        {
            if (s.Kind == DatabaseKind.Prod)
                throw new InvalidOperationException("PROD: file storage signs in with Microsoft (filesContainerUrl), not a storage key.");
            if (string.IsNullOrWhiteSpace(s.FilesContainer))
                throw new InvalidOperationException("filesConnectionString needs filesContainer (the container name).");
            if (!string.IsNullOrWhiteSpace(s.FilesContainerUrl))
                throw new InvalidOperationException("Use filesContainerUrl or filesConnectionString, not both.");
        }
        if (!string.IsNullOrWhiteSpace(s.FilesContainerUrl)
            && (!Uri.TryCreate(s.FilesContainerUrl, UriKind.Absolute, out var u) || u.Scheme != "https" || u.AbsolutePath.Trim('/').Length == 0
                || u.AbsolutePath.Trim('/').Contains('/') || u.Query.Length > 0))
            throw new InvalidOperationException("filesContainerUrl should look like https://<account>.blob.core.windows.net/<container>, with nothing after it.");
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
            var client = new SecretClient(new Uri($"{uri.Scheme}://{uri.Host}"), SignIn.Value);
            var secret = await client.GetSecretAsync(parts[1], parts.Length > 2 ? parts[2] : null, ct);
            text = secret.Value.Value;
        }
        else text = SsnKey ?? "";

        byte[] key;
        try { key = Convert.FromBase64String(text.Trim()); }
        catch (FormatException) { throw new InvalidOperationException("The SSN key must be base64 of 32 random bytes."); }
        return new AesGcmSsnProtector(key);
    }

    /// <summary>Where clients' files are kept, or null when clients still have folders.</summary>
    public async Task<IBlobFiles?> FilesAsync(CancellationToken ct = default)
    {
        if (!string.IsNullOrWhiteSpace(FilesConnectionString))
        {
            var dev = AzureBlobFiles.FromConnectionString(FilesConnectionString, FilesContainer!);
            await dev.EnsureContainerAsync(ct);
            return dev;
        }
        return string.IsNullOrWhiteSpace(FilesContainerUrl) ? null : AzureBlobFiles.FromUrl(new Uri(FilesContainerUrl), SignIn.Value);
    }

    /// <summary>DEV's key, without Key Vault (tests and the preview).</summary>
    public ISsnProtector SsnProtector() =>
        Kind == DatabaseKind.Dev ? SsnProtectorAsync().GetAwaiter().GetResult()
            : throw new InvalidOperationException("PROD reads its key from Key Vault: use SsnProtectorAsync.");
}
