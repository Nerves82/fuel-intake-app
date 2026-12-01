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

    private string? Who => user?.DisplayName;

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
        var saved = new Dictionary<string, DateTimeOffset>(StringComparer.OrdinalIgnoreCase);
        try
        {
            await using var conn = await OpenAsync(ct);
            await using var cmd = Command(conn, null,
                "SELECT FolderName, UpdatedAt FROM crm.ProgramCase WHERE Program = @program AND DeletedAt IS NULL AND FolderName IS NOT NULL");
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct)) saved[r.GetString(0)] = r.GetDateTimeOffset(1);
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

        await using var conn = await OpenAsync(ct);
        var found = await FindCaseAsync(conn, null, folder, ct);
        if (found is null)
        {
            Log("load: client has no database row yet, opened from intake.json if there is one");
            return await folders.LoadAsync(clientId, ct);   // not moved yet: open intake.json
        }

        var members = new List<MemberRow>();
        await using (var cmd = Command(conn, null,
            "SELECT Position, FirstName, LastName, DateOfBirth, SsnCipher, SsnLast4 FROM crm.HouseholdMember WHERE ClientId = @client ORDER BY Position",
            ("@client", found.Value.ClientId)))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct))
                members.Add(new MemberRow(r.GetInt32(0), NullableString(r, 1), NullableString(r, 2),
                    r.IsDBNull(3) ? null : DateOnly.FromDateTime(r.GetDateTime(3)),
                    r.IsDBNull(4) ? null : (byte[])r[4], NullableString(r, 5)));

        await AuditAsync(conn, null, "View", found.Value.ClientId, found.Value.CaseId, ct);
        return IntakeRows.Join(found.Value.Answers, members, ssns);
    }

    public Task SaveAsync(string clientId, IntakeRecord record, CancellationToken ct = default) =>
        SaveCoreAsync(clientId, record, import: false, ct);

    /// <summary>Copies a client's intake.json record into the database (the import). Audited as "Import".</summary>
    public Task ImportAsync(string clientId, IntakeRecord record, CancellationToken ct = default) =>
        SaveCoreAsync(clientId, record, import: true, ct);

    /// <summary>True when the database already holds this client's record.</summary>
    public async Task<bool> HasRecordAsync(string clientId, CancellationToken ct = default)
    {
        await using var conn = await OpenAsync(ct);
        return await FindCaseAsync(conn, null, FolderNameOf(clientId), ct) is not null;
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

        var rows = IntakeRows.Split(record, ssns);
        await using var conn = await OpenAsync(ct);
        await using var tx = (SqlTransaction)await conn.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct);
        var found = await FindCaseAsync(conn, tx, folder, ct, forUpdate: true);
        Guid clientKey, caseKey;
        string action;
        if (found is null)
        {
            clientKey = Guid.NewGuid();
            caseKey = Guid.NewGuid();
            action = import ? "Import" : "Create";
            await ExecAsync(conn, tx, """
                INSERT crm.Client (ClientId, FirstName, LastName, DateOfBirth, Phone, Email, Address, City, State, Zip, IsTestData, CreatedAt, CreatedBy, UpdatedBy)
                VALUES (@client, @first, @last, @dob, @phone, @email, @address, @city, @state, @zip, @test, COALESCE(@created, SYSDATETIMEOFFSET()), @createdBy, @who)
                """, ct, [.. ClientParams(clientKey, rows.Client), ("@created", record.CreatedAt), ("@createdBy", record.CreatedBy?.Name ?? Who)]);
            await ExecAsync(conn, tx, """
                INSERT crm.ProgramCase (CaseId, ClientId, Program, CaseNumber, FolderName, FormVersion, Answers, IsTestData, CreatedAt, UpdatedBy)
                VALUES (@case, @client, @program, @caseNumber, @folder, @version, @answers, @test, COALESCE(@created, SYSDATETIMEOFFSET()), @who)
                """, ct, [.. CaseParams(caseKey, clientKey, folder, rows), ("@created", record.CreatedAt)]);
        }
        else
        {
            if (import) throw new InvalidOperationException("This client is already in the database; the import never overwrites.");
            (clientKey, caseKey) = (found.Value.ClientId, found.Value.CaseId);
            action = "Save";
            await ExecAsync(conn, tx, """
                UPDATE crm.Client SET FirstName = @first, LastName = @last, DateOfBirth = @dob, Phone = @phone, Email = @email,
                    Address = @address, City = @city, State = @state, Zip = @zip, IsTestData = @test,
                    UpdatedAt = SYSDATETIMEOFFSET(), UpdatedBy = @who
                WHERE ClientId = @client
                """, ct, ClientParams(clientKey, rows.Client));
            await ExecAsync(conn, tx, """
                UPDATE crm.ProgramCase SET CaseNumber = @caseNumber, FormVersion = @version, Answers = @answers, IsTestData = @test,
                    UpdatedAt = SYSDATETIMEOFFSET(), UpdatedBy = @who
                WHERE CaseId = @case
                """, ct, CaseParams(caseKey, clientKey, folder, rows));
            await ExecAsync(conn, tx, "DELETE crm.HouseholdMember WHERE ClientId = @client", ct, ("@client", clientKey));
        }
        foreach (var m in rows.Members)
            await ExecAsync(conn, tx, """
                INSERT crm.HouseholdMember (ClientId, Position, FirstName, LastName, DateOfBirth, SsnCipher, SsnLast4)
                VALUES (@client, @pos, @first, @last, @dob, @cipher, @last4)
                """, ct, ("@client", clientKey), ("@pos", m.Position), ("@first", m.FirstName), ("@last", m.LastName),
                ("@dob", m.DateOfBirth), ("@cipher", m.SsnCipher), ("@last4", m.SsnLast4));
        await AuditAsync(conn, tx, action, clientKey, caseKey, ct);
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
        await using var conn = await OpenAsync(ct);
        await using var tx = (SqlTransaction)await conn.BeginTransactionAsync(ct);
        if (await FindCaseAsync(conn, tx, folder, ct, forUpdate: true) is { } found)
        {
            // kept, marked deleted (record-keeping); the folder went to the Recycle Bin and can be restored
            await ExecAsync(conn, tx, "UPDATE crm.ProgramCase SET DeletedAt = SYSDATETIMEOFFSET(), UpdatedBy = @who WHERE CaseId = @case", ct,
                ("@case", found.CaseId));
            await ExecAsync(conn, tx, """
                UPDATE crm.Client SET DeletedAt = SYSDATETIMEOFFSET(), UpdatedBy = @who
                WHERE ClientId = @client AND NOT EXISTS (SELECT 1 FROM crm.ProgramCase WHERE ClientId = @client AND DeletedAt IS NULL)
                """, ct, ("@client", found.ClientId));
            await AuditAsync(conn, tx, "Delete", found.ClientId, found.CaseId, ct);
        }
        await tx.CommitAsync(ct);
    }

    public async Task<ClientRenameResult> RenameClientAsync(string clientId, string newFolderName, IReadOnlyList<FileRename> files, CancellationToken ct = default)
    {
        var result = await folders.RenameClientAsync(clientId, newFolderName, files, ct);   // throws (nothing changed) if the folder can't move
        var from = FolderNameOf(clientId);
        if (!UsesDatabase(from)) return result;
        await using var conn = await OpenAsync(ct);
        await using var tx = (SqlTransaction)await conn.BeginTransactionAsync(ct);
        if (await FindCaseAsync(conn, tx, from, ct, forUpdate: true) is { } found)
        {
            await ExecAsync(conn, tx, "UPDATE crm.ProgramCase SET FolderName = @folder, UpdatedBy = @who WHERE CaseId = @case", ct,
                ("@folder", FolderNameOf(result.Folder.Id)), ("@case", found.CaseId));
            await AuditAsync(conn, tx, "Rename", found.ClientId, found.CaseId, ct);
        }
        await tx.CommitAsync(ct);
        return result;
    }

    public async Task<DateTimeOffset?> GetLastSavedAsync(string clientId, CancellationToken ct = default)
    {
        var folder = FolderNameOf(clientId);
        if (!UsesDatabase(folder)) return await folders.GetLastSavedAsync(clientId, ct);
        await using var conn = await OpenAsync(ct);
        return await FindCaseAsync(conn, null, folder, ct) is { } found
            ? found.UpdatedAt
            : await folders.GetLastSavedAsync(clientId, ct);
    }

    // --- database helpers ---

    private readonly record struct CaseRef(Guid CaseId, Guid ClientId, string Answers, DateTimeOffset UpdatedAt);

    private async Task<CaseRef?> FindCaseAsync(SqlConnection conn, SqlTransaction? tx, string folder, CancellationToken ct, bool forUpdate = false)
    {
        await using var cmd = Command(conn, tx,
            $"SELECT CaseId, ClientId, Answers, UpdatedAt FROM crm.ProgramCase {(forUpdate ? "WITH (UPDLOCK, HOLDLOCK)" : "")} " +
            "WHERE Program = @program AND FolderName = @folder AND DeletedAt IS NULL", ("@folder", folder));
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? new CaseRef(r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetDateTimeOffset(3)) : null;
    }

    private async Task<SqlConnection> OpenAsync(CancellationToken ct)
    {
        var conn = new SqlConnection(connectionString);
        await conn.OpenAsync(ct);
        return conn;
    }

    private SqlCommand Command(SqlConnection conn, SqlTransaction? tx, string sql, params (string Name, object? Value)[] values)
    {
        var cmd = new SqlCommand(sql, conn, tx);
        cmd.Parameters.AddWithValue("@program", IntakeRows.Program);
        cmd.Parameters.AddWithValue("@who", (object?)Who ?? DBNull.Value);
        foreach (var (name, value) in values)
        {
            var p = cmd.Parameters.AddWithValue(name, value switch
            {
                null => DBNull.Value,
                DateOnly d => d.ToDateTime(TimeOnly.MinValue),
                _ => value,
            });
            if (value is DateOnly || (value is null && name is "@dob")) p.SqlDbType = System.Data.SqlDbType.Date;
            if (value is null && name is "@cipher") p.SqlDbType = System.Data.SqlDbType.VarBinary;
            if (value is null && name is "@created") p.SqlDbType = System.Data.SqlDbType.DateTimeOffset;
        }
        return cmd;
    }

    private async Task ExecAsync(SqlConnection conn, SqlTransaction? tx, string sql, CancellationToken ct, params (string, object?)[] values)
    {
        await using var cmd = Command(conn, tx, sql, values);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private Task AuditAsync(SqlConnection conn, SqlTransaction? tx, string action, Guid client, Guid caseId, CancellationToken ct) =>
        ExecAsync(conn, tx, "INSERT crm.AuditLog (Who, Action, ClientId, CaseId) VALUES (@who, @action, @client, @case)", ct,
            ("@action", action), ("@client", client), ("@case", caseId));

    private static (string, object?)[] ClientParams(Guid client, ClientRow c) =>
    [
        ("@client", client), ("@first", c.FirstName), ("@last", c.LastName), ("@dob", c.DateOfBirth), ("@phone", c.Phone),
        ("@email", c.Email), ("@address", c.Address), ("@city", c.City), ("@state", c.State), ("@zip", c.Zip), ("@test", c.IsTestData),
    ];

    private static (string, object?)[] CaseParams(Guid caseId, Guid client, string folder, IntakeRowSet rows) =>
    [
        ("@case", caseId), ("@client", client), ("@caseNumber", rows.CaseNumber), ("@folder", folder),
        ("@version", rows.FormVersion), ("@answers", rows.AnswersJson), ("@test", rows.Client.IsTestData),
    ];

    private static string? NullableString(SqlDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);
}
