namespace FuelIntake.Core.Storage;

/// <summary>
/// Present (registered by the host) when clients are kept in a database instead of folders. Screens use it to talk about
/// clients rather than client folders. Clients that stay in folders on this computer (practice clients in production,
/// real ones in development) still have folder ids.
/// </summary>
/// <param name="Where">Shown on the Clients page, e.g. "the NEKCA database (PROD)".</param>
/// <param name="LocalClients">What still lives in the folder on this computer, e.g. "Practice clients".</param>
public sealed record ClientStorage(string Where, string LocalClients)
{
    /// <summary>Ids of clients kept in the database start with this (followed by the case id).</summary>
    public const string DatabaseIdPrefix = "db:";

    public static bool IsDatabaseClient(string clientId) => clientId.StartsWith(DatabaseIdPrefix, StringComparison.Ordinal);
}
