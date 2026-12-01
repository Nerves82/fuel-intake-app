using FuelIntake.Core.Hosting;
using FuelIntake.Core.Model;
using FuelIntake.Core.Storage;
using Microsoft.Data.SqlClient;

namespace FuelIntake.SqlStore;

/// <summary>
/// EXPERIMENT: test clients' intake records live in the DEV database (NEKCA CRM core tables) instead of intake.json.
/// Wraps the normal folder store, which still does everything else:
/// <list type="bullet">
/// <item>Client folders stay where they are, for PDFs, scans and consent forms. A case's FolderName links them.</item>
/// <item>Real clients (not "_TEST ") are passed straight to the folder store and never touch the database.</item>
/// <item>A test client with an intake.json but no database row opens from the file; its first save moves it to the database.</item>
/// </list>
/// Client ids are still folder ids, so screens, printing and file output work unchanged.
/// </summary>
public sealed class SqlClientStore(
    IClientStore folders,
    string connectionString,
    ISsnProtector ssns,
    ICurrentUser? user = null,
    Func<string, bool>? folderExists = null,
    Action<string>? log = null,
    DatabaseKind kind = DatabaseKind.Dev) : IClientStore
{
    /// <summary>Notes for the app log: where a save went. Never client names or details.</summary>
    private void Log(string message) => log?.Invoke(message);

    private readonly CaseRepository repo = new(connectionString, ssns, () => user?.DisplayName);

    public DatabaseKind Kind => kind;

    private bool UsesDatabase(string folderName) => DataGuard.UsesDatabase(kind, folderName);

    /// <summary>"_TEST Smith, Jane" from "C:\...\_TEST Smith, Jane" (desktop) or a bare name (preview).</summary>
    public static string FolderNameOf(string clientId)
    {
        var trimmed = clientId.TrimEnd('\\', '/');
        var i = trimmed.LastIndexOfAny(['\\', '/']);
        return i < 0 ? trimmed : trimmed[(i + 1)..];
    }

    public async Task<IReadOnlyList<ClientFolderInfo>> ListClientsAsync(CancellationToken ct = default)
    {
        var list = await folders.ListClientsAsync(ct);
        Dictionary<string, DateTimeOffset> saved;
        try
        {
            await using var conn = await repo.OpenAsync(ct);
            saved = (await repo.ListAsync(conn, ct))
                .GroupBy(c => c.FolderName, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().UpdatedAt, StringComparer.OrdinalIgnoreCase);
        }
        catch (SqlException)
        {
            // database unreachable: still list every client (real clients don't need it); opening a test client says why
            return list;
        }

        return list.Select(c =>
            UsesDatabase(FolderNameOf(c.Id)) && saved.TryGetValue(FolderNameOf(c.Id), out var at)
                ? c with { LastModified = at, HasIntake = true }
                : c).ToList();
    }

    public Task<ClientFolderInfo> CreateClientAsync(string firstName, string lastName, CancellationToken ct = default) =>
        folders.CreateClientAsync(firstName, lastName, ct);   // the database row comes with the first save

    public async Task<IntakeRecord?> LoadAsync(string clientId, CancellationToken ct = default)
    {
        var folder = FolderNameOf(clientId);
        if (!UsesDatabase(folder))
        {
            Log($"load: not a client for the {kind} database, opened from intake.json");
            return await folders.LoadAsync(clientId, ct);
        }

        await using var conn = await repo.OpenAsync(ct);
        var found = await repo.FindByFolderAsync(conn, null, folder, ct);
        if (found is null || found.Value.IsEmpty)
        {
            Log("load: client has no database row yet, opened from intake.json if there is one");
            return await folders.LoadAsync(clientId, ct);   // not moved yet: open intake.json
        }
        return await repo.LoadAsync(conn, found.Value, ct);
    }

    public Task SaveAsync(string clientId, IntakeRecord record, CancellationToken ct = default) =>
        SaveCoreAsync(clientId, record, import: false, ct);

    /// <summary>Copies a client's intake.json record into the database (the import). Audited as "Import".</summary>
    public Task ImportAsync(string clientId, IntakeRecord record, CancellationToken ct = default) =>
        SaveCoreAsync(clientId, record, import: true, ct);

    /// <summary>True when the database already holds this client's record.</summary>
    public async Task<bool> HasRecordAsync(string clientId, CancellationToken ct = default)
    {
        await using var conn = await repo.OpenAsync(ct);
        return await repo.FindByFolderAsync(conn, null, FolderNameOf(clientId), ct) is { IsEmpty: false };
    }

    /// <summary>True when this client's record belongs in this database (DEV: test clients; PROD: real clients).</summary>
    public bool BelongsInDatabase(string clientId) => UsesDatabase(FolderNameOf(clientId));

    private async Task SaveCoreAsync(string clientId, IntakeRecord record, bool import, CancellationToken ct)
    {
        var folder = FolderNameOf(clientId);
        if (!UsesDatabase(folder))
        {
            Log($"save: not a client for the {kind} database, saved to intake.json");
            await folders.SaveAsync(clientId, record, ct);
            return;
        }
        if (DataGuard.Problem(kind, folder, record) is { } problem)
        {
            Log("save refused: " + problem);
            throw new InvalidOperationException(problem + " Changes weren't saved.");
        }
        // never re-create a client someone deleted while this one was open (same rule as intake.json)
        if (folderExists is not null && !folderExists(clientId))
            throw new DirectoryNotFoundException("This client's folder no longer exists (it may have been deleted). Changes weren't saved.");

        await using var conn = await repo.OpenAsync(ct);
        await using var tx = await repo.BeginAsync(conn, ct);
        var found = await repo.FindByFolderAsync(conn, tx, folder, ct, forUpdate: true);
        var (caseKey, action) = await repo.SaveAsync(conn, tx, found, folder, record, import, ct);
        await tx.CommitAsync(ct);
        Log($"save: client saved to the database ({action}, case {caseKey}, database {conn.Database})");
    }

    public Task<IReadOnlyList<string>> ListFilesAsync(string clientId, CancellationToken ct = default) =>
        folders.ListFilesAsync(clientId, ct);

    public async Task DeleteClientAsync(string clientId, CancellationToken ct = default)
    {
        await folders.DeleteClientAsync(clientId, ct);
        var folder = FolderNameOf(clientId);
        if (!UsesDatabase(folder)) return;
        await using var conn = await repo.OpenAsync(ct);
        await using var tx = await repo.BeginAsync(conn, ct);
        // kept, marked deleted (record-keeping); the folder went to the Recycle Bin and can be restored
        if (await repo.FindByFolderAsync(conn, tx, folder, ct, forUpdate: true) is { } found)
            await repo.SoftDeleteAsync(conn, tx, found, ct);
        await tx.CommitAsync(ct);
    }

    public async Task<ClientRenameResult> RenameClientAsync(string clientId, string newFolderName, IReadOnlyList<FileRename> files, CancellationToken ct = default)
    {
        var result = await folders.RenameClientAsync(clientId, newFolderName, files, ct);   // throws (nothing changed) if the folder can't move
        var from = FolderNameOf(clientId);
        if (!UsesDatabase(from)) return result;
        await using var conn = await repo.OpenAsync(ct);
        await using var tx = await repo.BeginAsync(conn, ct);
        if (await repo.FindByFolderAsync(conn, tx, from, ct, forUpdate: true) is { } found)
            await repo.RenameAsync(conn, tx, found, FolderNameOf(result.Folder.Id), ct);
        await tx.CommitAsync(ct);
        return result;
    }

    public async Task<DateTimeOffset?> GetLastSavedAsync(string clientId, CancellationToken ct = default)
    {
        var folder = FolderNameOf(clientId);
        if (!UsesDatabase(folder)) return await folders.GetLastSavedAsync(clientId, ct);
        await using var conn = await repo.OpenAsync(ct);
        return await repo.FindByFolderAsync(conn, null, folder, ct) is { IsEmpty: false } found
            ? found.UpdatedAt
            : await folders.GetLastSavedAsync(clientId, ct);
    }
}
