using FuelIntake.Core.Model;
using FuelIntake.Core.Storage;
using Microsoft.Data.SqlClient;

namespace FuelIntake.SqlStore;

/// <summary>
/// Clients without folders: the database holds the record and the list, blob storage holds the files
/// (PDF packets, scans, consent forms). Client ids are "db:{CaseId}".
/// <para>
/// Clients that don't belong in this database (DEV: real clients; PROD: practice clients) are passed to
/// <paramref name="others"/>, the folder store on this computer, exactly as before.
/// Folders that do belong in the database aren't listed from the folder any more: Settings → Database copies them in.
/// </para>
/// </summary>
public sealed class DatabaseClientStore(
    IClientStore others,
    CaseRepository repo,
    IBlobFiles blobs,
    DatabaseKind kind,
    Func<CancellationToken, Task<string>>? folderNameSeparator = null,
    Action<string>? log = null,
    Action<string, IntakeRecord>? backup = null) : IClientStore, IClientApplications
{
    public const string IdPrefix = ClientStorage.DatabaseIdPrefix;

    public DatabaseKind Kind => kind;

    public static bool IsDatabaseId(string clientId) => ClientStorage.IsDatabaseClient(clientId);

    public static string IdOf(Guid caseId) => IdPrefix + caseId.ToString("D");

    public static Guid CaseIdOf(string clientId) =>
        IsDatabaseId(clientId) && Guid.TryParse(clientId[IdPrefix.Length..], out var g)
            ? g : throw new ArgumentException("Not a database client id.", nameof(clientId));

    private void Log(string message) => log?.Invoke(message);

    private static ClientFolderInfo Info(CaseRef c) => new(IdOf(c.CaseId), c.FolderName, c.IsEmpty ? null : c.UpdatedAt, !c.IsEmpty);

    public async Task<IReadOnlyList<ClientFolderInfo>> ListClientsAsync(CancellationToken ct = default)
    {
        IReadOnlyList<CaseRef> cases;
        await using (var conn = await repo.OpenAsync(ct))
            cases = await repo.ListAsync(conn, ct);
        var local = await others.ListClientsAsync(ct);
        return cases.Where(c => DataGuard.UsesDatabase(kind, c.FolderName)).Select(Info)
            .Concat(local.Where(c => !DataGuard.UsesDatabase(kind, SqlClientStore.FolderNameOf(c.Id))))
            .OrderBy(c => c.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    public async Task<ClientFolderInfo> CreateClientAsync(string firstName, string lastName, CancellationToken ct = default)
    {
        var separator = folderNameSeparator is null ? ", " : await folderNameSeparator(ct);
        var name = ClientFolders.FolderName(firstName, lastName, separator);
        if (!DataGuard.UsesDatabase(kind, name)) return await others.CreateClientAsync(firstName, lastName, ct);

        await using var conn = await repo.OpenAsync(ct);
        await using var tx = await repo.BeginAsync(conn, ct);
        var found = await repo.FindByFolderAsync(conn, tx, name, ct, forUpdate: true)
                    ?? await repo.CreateEmptyAsync(conn, tx, name, firstName.Trim(), StripTest(lastName).Trim(),
                        lastName.StartsWith(ClientFolders.TestPrefix, StringComparison.Ordinal), ct);
        await tx.CommitAsync(ct);
        Log($"create: client is in the {kind} database (case {found.CaseId})");
        return Info(found);
    }

    public async Task<ClientApplication> FindOrStartAsync(Guid clientId, CancellationToken ct = default)
    {
        var separator = folderNameSeparator is null ? ", " : await folderNameSeparator(ct);
        await using var conn = await repo.OpenAsync(ct);
        await using var tx = await repo.BeginAsync(conn, ct);
        var shared = await repo.GetSharedClientAsync(conn, tx, clientId, ct)
                     ?? throw new InvalidOperationException("That client isn't in this database (or was deleted), so there's no application to open.");
        var (details, clientKind) = shared;
        if (!string.Equals(clientKind, "Client", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"This contact is a {clientKind.ToLowerInvariant()}, not a client, so it can't have a fuel application.");
        if (details.IsTestData != (kind == DatabaseKind.Dev))
            throw new InvalidOperationException(kind == DatabaseKind.Dev
                ? "This client isn't test data, so it can't be opened in the development database."
                : "This client is test data, so it can't be opened in the production database.");

        if (await repo.FindByClientAsync(conn, tx, clientId, ct, forUpdate: true) is { } existing)
        {
            await tx.CommitAsync(ct);
            Log($"open for client: existing case {existing.CaseId}");
            return new ClientApplication(Info(existing), existing.IsEmpty ? details : null);
        }

        // "Last, First" like any client; test clients' names start "_TEST "; a second person with the same name gets " (2)"
        var baseName = ClientFolders.FolderName(details.FirstName, (details.IsTestData ? ClientFolders.TestPrefix : "") + (details.LastName ?? ""), separator);
        var name = baseName;
        for (var n = 2; await repo.FindByFolderAsync(conn, tx, name, ct, forUpdate: true) is not null; n++) name = $"{baseName} ({n})";
        var created = await repo.CreateEmptyForClientAsync(conn, tx, clientId, name, details.IsTestData, ct);
        await tx.CommitAsync(ct);
        Log($"open for client: new case {created.CaseId}");
        return new ClientApplication(Info(created), details);
    }

    private static string StripTest(string last) =>
        last.StartsWith(ClientFolders.TestPrefix, StringComparison.Ordinal) ? last[ClientFolders.TestPrefix.Length..] : last;

    public async Task<IntakeRecord?> LoadAsync(string clientId, CancellationToken ct = default)
    {
        if (!IsDatabaseId(clientId)) return await others.LoadAsync(clientId, ct);
        await using var conn = await repo.OpenAsync(ct);
        var found = await repo.FindByIdAsync(conn, null, CaseIdOf(clientId), ct) ?? throw Gone();
        return await repo.LoadAsync(conn, found, ct);
    }

    public async Task SaveAsync(string clientId, IntakeRecord record, CancellationToken ct = default)
    {
        if (!IsDatabaseId(clientId)) { await others.SaveAsync(clientId, record, ct); return; }
        await using var conn = await repo.OpenAsync(ct);
        await using var tx = await repo.BeginAsync(conn, ct);
        // never re-create a client someone deleted while this one was open (same rule as the folders)
        var found = await repo.FindByIdAsync(conn, tx, CaseIdOf(clientId), ct, forUpdate: true) ?? throw Gone();
        if (DataGuard.Problem(kind, found.FolderName, record) is { } problem)
        {
            Log("save refused: " + problem);
            throw new InvalidOperationException(problem + " Changes weren't saved.");
        }
        var (caseKey, action) = await repo.SaveAsync(conn, tx, found, found.FolderName, record, import: false, ct);
        await tx.CommitAsync(ct);
        Log($"save: client saved to the database ({action}, case {caseKey})");
        try { backup?.Invoke(clientId, record); }
        catch (Exception ex) { Log("backup copy not written: " + ex.GetType().Name); }   // the database save already worked
    }

    public async Task<IReadOnlyList<string>> ListFilesAsync(string clientId, CancellationToken ct = default)
    {
        if (!IsDatabaseId(clientId)) return await others.ListFilesAsync(clientId, ct);
        await using var conn = await repo.OpenAsync(ct);
        return (await repo.ListDocumentsAsync(conn, null, CaseIdOf(clientId), ct)).Select(d => d.FileName)
            .OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public async Task DeleteClientAsync(string clientId, CancellationToken ct = default)
    {
        if (!IsDatabaseId(clientId)) { await others.DeleteClientAsync(clientId, ct); return; }
        await using var conn = await repo.OpenAsync(ct);
        await using var tx = await repo.BeginAsync(conn, ct);
        // kept, marked deleted (record-keeping); its files stay in storage
        if (await repo.FindByIdAsync(conn, tx, CaseIdOf(clientId), ct, forUpdate: true) is { } found)
            await repo.SoftDeleteAsync(conn, tx, found, ct);
        await tx.CommitAsync(ct);
        Log("delete: client marked deleted in the database");
    }

    public async Task<ClientRenameResult> RenameClientAsync(string clientId, string newFolderName, IReadOnlyList<FileRename> files, CancellationToken ct = default)
    {
        if (!IsDatabaseId(clientId)) return await others.RenameClientAsync(clientId, newFolderName, files, ct);
        if (newFolderName.Length == 0 || ClientFolders.SafeName(newFolderName) != newFolderName
            || (newFolderName.StartsWith(ClientFolders.HiddenPrefix, StringComparison.Ordinal) && !newFolderName.StartsWith(ClientFolders.TestPrefix, StringComparison.Ordinal)))
            throw new InvalidOperationException("That isn't a usable client name.");

        await using var conn = await repo.OpenAsync(ct);
        await using var tx = await repo.BeginAsync(conn, ct);
        var found = await repo.FindByIdAsync(conn, tx, CaseIdOf(clientId), ct, forUpdate: true) ?? throw Gone();
        if (!DataGuard.UsesDatabase(kind, newFolderName))
            throw new InvalidOperationException(kind == DatabaseKind.Prod
                ? "A real client can't be renamed into a test or hidden name."
                : "A test client must keep \"_TEST \" at the start of its name.");
        if (await repo.FindByFolderAsync(conn, tx, newFolderName, ct) is { } other && other.CaseId != found.CaseId)
            throw new IOException($"There's already a client named \"{newFolderName}\". Is this client already in the list under the corrected name?");
        if (!string.Equals(found.FolderName, newFolderName, StringComparison.Ordinal))
            await repo.RenameAsync(conn, tx, found, newFolderName, ct);

        var names = (await repo.ListDocumentsAsync(conn, tx, found.CaseId, ct)).Select(d => d.FileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var renamed = new List<FileRename>();
        var problems = new List<string>();
        foreach (var f in files)
        {
            if (f.To.Length == 0 || ClientFolders.SafeName(f.To) != f.To || f.From.Contains('\\') || f.From.Contains('/')) { problems.Add($"{f.From}: not a plain file name"); continue; }
            if (!names.Contains(f.From)) { problems.Add($"{f.From}: not found"); continue; }
            if (names.Contains(f.To) && !string.Equals(f.From, f.To, StringComparison.OrdinalIgnoreCase)) { problems.Add($"{f.From}: {f.To} already exists"); continue; }
            await repo.RenameDocumentAsync(conn, tx, found.CaseId, f.From, f.To, ct);
            names.Remove(f.From);
            names.Add(f.To);
            renamed.Add(f);
        }
        await tx.CommitAsync(ct);
        Log($"rename: client renamed in the database ({renamed.Count} file(s) renamed, {problems.Count} skipped)");
        var after = (await FindAsync(found.CaseId, ct))!.Value;
        return new ClientRenameResult(Info(after), renamed, problems);
    }

    public async Task<DateTimeOffset?> GetLastSavedAsync(string clientId, CancellationToken ct = default)
    {
        if (!IsDatabaseId(clientId)) return await others.GetLastSavedAsync(clientId, ct);
        return await FindAsync(CaseIdOf(clientId), ct) is { IsEmpty: false } found ? found.UpdatedAt : null;
    }

    private async Task<CaseRef?> FindAsync(Guid caseId, CancellationToken ct)
    {
        await using var conn = await repo.OpenAsync(ct);
        return await repo.FindByIdAsync(conn, null, caseId, ct);
    }

    private static DirectoryNotFoundException Gone() =>
        new("This client is no longer in the database (it may have been deleted). Changes weren't saved.");

    // --- files ---

    /// <summary>
    /// Keeps a file with the client: uploads it, then records it. A file with the same name is replaced in the list;
    /// the earlier copy stays in storage. Returns the file name.
    /// </summary>
    public async Task<string> SaveFileAsync(string clientId, string fileName, byte[] content, CancellationToken ct = default)
    {
        var caseId = CaseIdOf(clientId);
        fileName = Path.GetFileName(fileName);
        if (fileName.Length == 0 || ClientFolders.SafeName(fileName) != fileName) throw new InvalidOperationException("That isn't a usable file name.");
        var blobName = $"{caseId:D}/{Guid.NewGuid():D}";
        await blobs.UploadAsync(blobName, content, ContentTypeOf(fileName), ct);   // a failed upload changes nothing
        await using var conn = await repo.OpenAsync(ct);
        await using var tx = await repo.BeginAsync(conn, ct);
        _ = await repo.FindByIdAsync(conn, tx, caseId, ct, forUpdate: true) ?? throw Gone();
        await repo.PutDocumentAsync(conn, tx, caseId, fileName, blobName, content.LongLength, ContentTypeOf(fileName), ct);
        await tx.CommitAsync(ct);
        Log($"file: saved to storage (case {caseId}, {content.LongLength} bytes)");
        return fileName;
    }

    /// <summary>
    /// Takes a file off the client's list (record-keeping: it stays in storage, marked deleted). Audited as FileDeleted.
    /// False when the client has no file with that name.
    /// </summary>
    public async Task<bool> DeleteFileAsync(string clientId, string fileName, CancellationToken ct = default)
    {
        var caseId = CaseIdOf(clientId);
        await using var conn = await repo.OpenAsync(ct);
        await using var tx = await repo.BeginAsync(conn, ct);
        var gone = await repo.DeleteDocumentAsync(conn, tx, caseId, Path.GetFileName(fileName), ct);
        await tx.CommitAsync(ct);
        if (gone) Log($"file: taken off the client's list (case {caseId})");
        return gone;
    }

    /// <summary>A file's bytes, or null when the client has no file with that name. Audited as FileOpened.</summary>
    public async Task<byte[]?> ReadFileAsync(string clientId, string fileName, CancellationToken ct = default)
    {
        var caseId = CaseIdOf(clientId);
        await using var conn = await repo.OpenAsync(ct);
        var doc = (await repo.ListDocumentsAsync(conn, null, caseId, ct))
            .FirstOrDefault(d => string.Equals(d.FileName, fileName, StringComparison.OrdinalIgnoreCase));
        if (doc is null) return null;
        var bytes = await blobs.DownloadAsync(doc.BlobName, ct);
        await repo.AuditFileOpenedAsync(conn, caseId, ct);
        return bytes;
    }

    public static string ContentTypeOf(string fileName) => Path.GetExtension(fileName).ToLowerInvariant() switch
    {
        ".pdf" => "application/pdf",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".png" => "image/png",
        ".tif" or ".tiff" => "image/tiff",
        ".json" => "application/json",
        ".txt" => "text/plain",
        ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        ".xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        _ => "application/octet-stream",
    };

    // --- the import ---

    /// <summary>
    /// Copies a folder client into the database: the record (when there is one) and every file in the folder
    /// (read with <paramref name="readFile"/>). All or nothing: the files are uploaded first, then the record and the file
    /// list go in together, so a failure part way leaves the client out and the next run tries it again.
    /// Never overwrites: throws when the client is already there.
    /// </summary>
    public async Task<Guid> ImportAsync(string folderName, IntakeRecord? record, IReadOnlyList<string> fileNames,
        Func<string, CancellationToken, Task<byte[]>> readFile, CancellationToken ct = default)
    {
        if (!DataGuard.UsesDatabase(kind, folderName)) throw new InvalidOperationException($"Not a client for the {kind} database.");
        if (record is not null && DataGuard.Problem(kind, folderName, record) is { } problem) throw new InvalidOperationException(problem);
        if (await HasClientAsync(folderName, ct)) throw new InvalidOperationException("This client is already in the database; the import never overwrites.");

        var caseId = Guid.NewGuid();
        var uploaded = new List<(string Name, string Blob, long Size)>();
        foreach (var name in fileNames)
        {
            var file = Path.GetFileName(name);
            if (file.Length == 0 || ClientFolders.SafeName(file) != file) throw new InvalidOperationException($"{name}: not a usable file name.");
            var bytes = await readFile(name, ct);
            var blob = $"{caseId:D}/{Guid.NewGuid():D}";
            await blobs.UploadAsync(blob, bytes, ContentTypeOf(file), ct);
            uploaded.Add((file, blob, bytes.LongLength));
        }

        await using var conn = await repo.OpenAsync(ct);
        await using var tx = await repo.BeginAsync(conn, ct);
        if (await repo.FindByFolderAsync(conn, tx, folderName, ct, forUpdate: true) is not null)
            throw new InvalidOperationException("This client is already in the database; the import never overwrites.");
        if (record is not null)
            await repo.SaveAsync(conn, tx, null, folderName, record, import: true, ct, caseId);
        else
        {
            var (first, last, isTest) = ClientRename.ParseFolderName(folderName) is { } p ? (p.First, p.Last, p.IsTest) : (null, folderName, false);
            await repo.CreateEmptyAsync(conn, tx, folderName, first, last, isTest, ct, caseId);
        }
        foreach (var (name, blob, size) in uploaded)
            await repo.PutDocumentAsync(conn, tx, caseId, name, blob, size, ContentTypeOf(name), ct);
        await tx.CommitAsync(ct);
        return caseId;
    }

    /// <summary>True when the database already has a client with this folder name.</summary>
    public async Task<bool> HasClientAsync(string folderName, CancellationToken ct = default)
    {
        await using var conn = await repo.OpenAsync(ct);
        return await repo.FindByFolderAsync(conn, null, folderName, ct) is not null;
    }
}
