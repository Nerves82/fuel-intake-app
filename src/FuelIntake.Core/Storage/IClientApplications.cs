namespace FuelIntake.Core.Storage;

/// <summary>A client's details from the shared client record (crm.Client), as NEKCA CRM saved them: no SSN, no household.</summary>
public sealed record SharedClientDetails(
    string? FirstName, string? LastName, DateOnly? DateOfBirth, string? Phone, string? Email,
    string? Street, string? Town, string? State, string? Zip, bool IsTestData);

/// <summary>The client's Crisis Fuel application to open.</summary>
/// <param name="StartFrom">Set when the application is new: fill the new record from these details.</param>
public sealed record ClientApplication(ClientFolderInfo Folder, SharedClientDetails? StartFrom);

/// <summary>
/// "Start fuel application" from NEKCA CRM: the CRM names a client by its id in the shared client table (crm.Client) and
/// Fuel Intake opens that client's Crisis Fuel application, or starts one prefilled from the client record. Only when
/// clients are kept in the database (no client folders).
/// </summary>
public interface IClientApplications
{
    /// <summary>
    /// The client's live Crisis Fuel application, or a new one for them. Throws <see cref="InvalidOperationException"/>
    /// with a plain message when the client isn't in this database, isn't a client (a landlord, say), or is the wrong kind
    /// of data for it (DEV takes test clients only, PROD real clients only).
    /// </summary>
    Task<ClientApplication> FindOrStartAsync(Guid clientId, CancellationToken ct = default);
}

/// <summary>How NEKCA CRM asks Fuel Intake to open a client's application: a link, or the same on the command line.</summary>
public static class OpenClientLink
{
    /// <summary>Registered for the signed-in Windows user only (no admin rights needed).</summary>
    public const string Scheme = "nekca-fuel-intake";

    /// <summary>"nekca-fuel-intake://client/{id}": the link NEKCA CRM opens.</summary>
    public static string For(Guid clientId) => $"{Scheme}://client/{clientId:D}";

    /// <summary>The client id in a link or in the command line ("--client {id}"), or null.</summary>
    public static Guid? Parse(IReadOnlyList<string> args)
    {
        for (var i = 0; i < args.Count; i++)
        {
            var a = args[i].Trim().Trim('"');
            if (a.Equals("--client", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Count && Guid.TryParse(args[i + 1].Trim('"'), out var g))
                return g;
            if (a.StartsWith(Scheme + ":", StringComparison.OrdinalIgnoreCase) && Uri.TryCreate(a, UriKind.Absolute, out var uri)
                && uri.Host.Equals("client", StringComparison.OrdinalIgnoreCase) && Guid.TryParse(uri.AbsolutePath.Trim('/'), out var id))
                return id;
        }
        return null;
    }
}
