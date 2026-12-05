using FuelIntake.Core.Model;
using FuelIntake.Core.Storage;
using Microsoft.Data.SqlClient;

namespace FuelIntake.SqlStore;

/// <summary>A client's Fuel Intake case row. <see cref="FolderName"/> is the client's folder-style name ("Smith, Jane").</summary>
public readonly record struct CaseRef(Guid CaseId, Guid ClientId, string FolderName, int FormVersion, string Answers, DateTimeOffset UpdatedAt)
{
    /// <summary>A case created before its first save (no intake record yet).</summary>
    public bool IsEmpty => FormVersion == 0 && Answers.Trim() == "{}";
}

/// <summary>A file kept with a case (crm.Document); its bytes are in blob storage under <see cref="BlobName"/>.</summary>
public sealed record DocumentRow(Guid DocumentId, Guid CaseId, string FileName, string BlobName, long SizeBytes, DateTimeOffset UpdatedAt);

/// <summary>
/// The SQL behind both database stores: cases, clients, household members, documents and the audit log.
/// Every write happens in the caller's transaction; nothing here decides which clients belong in the database (DataGuard does).
/// </summary>
public sealed class CaseRepository(string connectionString, ISsnProtector ssns, Func<string?> who)
{
    private const string CaseColumns = "CaseId, ClientId, FolderName, FormVersion, Answers, UpdatedAt";

    public async Task<SqlConnection> OpenAsync(CancellationToken ct)
    {
        return await SqlConnections.OpenAsync(connectionString, ct);
    }

    public async Task<SqlTransaction> BeginAsync(SqlConnection conn, CancellationToken ct) =>
        (SqlTransaction)await conn.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct);

    public Task<CaseRef?> FindByFolderAsync(SqlConnection conn, SqlTransaction? tx, string folder, CancellationToken ct, bool forUpdate = false) =>
        FindAsync(conn, tx, "FolderName = @folder", ("@folder", folder), forUpdate, ct);

    public Task<CaseRef?> FindByIdAsync(SqlConnection conn, SqlTransaction? tx, Guid caseId, CancellationToken ct, bool forUpdate = false) =>
        FindAsync(conn, tx, "CaseId = @case", ("@case", caseId), forUpdate, ct);

    private async Task<CaseRef?> FindAsync(SqlConnection conn, SqlTransaction? tx, string where, (string, object?) arg, bool forUpdate, CancellationToken ct)
    {
        await using var cmd = Command(conn, tx,
            $"SELECT {CaseColumns} FROM crm.ProgramCase {(forUpdate ? "WITH (UPDLOCK, HOLDLOCK)" : "")} " +
            $"WHERE Program = @program AND {where} AND DeletedAt IS NULL", arg);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? Read(r) : null;
    }

    /// <summary>Every live case, newest first is not implied: callers sort.</summary>
    public async Task<IReadOnlyList<CaseRef>> ListAsync(SqlConnection conn, CancellationToken ct)
    {
        var list = new List<CaseRef>();
        await using var cmd = Command(conn, null,
            $"SELECT {CaseColumns} FROM crm.ProgramCase WHERE Program = @program AND DeletedAt IS NULL AND FolderName IS NOT NULL");
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) list.Add(Read(r));
        return list;
    }

    private static CaseRef Read(SqlDataReader r) =>
        new(r.GetGuid(0), r.GetGuid(1), r.IsDBNull(2) ? "" : r.GetString(2), r.GetInt32(3), r.GetString(4), r.GetDateTimeOffset(5));

    /// <summary>The intake record (SSNs decrypted), or null for a case with no record yet. Audited as View.</summary>
    public async Task<IntakeRecord?> LoadAsync(SqlConnection conn, CaseRef found, CancellationToken ct)
    {
        if (found.IsEmpty) return null;
        var members = new List<MemberRow>();
        await using (var cmd = Command(conn, null,
            "SELECT Position, FirstName, LastName, DateOfBirth, SsnCipher, SsnLast4 FROM crm.HouseholdMember WHERE ClientId = @client ORDER BY Position",
            ("@client", found.ClientId)))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct))
                members.Add(new MemberRow(r.GetInt32(0), Str(r, 1), Str(r, 2),
                    r.IsDBNull(3) ? null : DateOnly.FromDateTime(r.GetDateTime(3)),
                    r.IsDBNull(4) ? null : (byte[])r[4], Str(r, 5)));

        await AuditAsync(conn, null, "View", found.ClientId, found.CaseId, ct);
        return IntakeRows.Join(found.Answers, members, ssns);
    }

    /// <summary>The client's live Crisis Fuel case (the most recently changed, if there were ever two).</summary>
    public async Task<CaseRef?> FindByClientAsync(SqlConnection conn, SqlTransaction? tx, Guid clientId, CancellationToken ct, bool forUpdate = false)
    {
        await using var cmd = Command(conn, tx,
            $"SELECT TOP (1) {CaseColumns} FROM crm.ProgramCase {(forUpdate ? "WITH (UPDLOCK, HOLDLOCK)" : "")} " +
            "WHERE Program = @program AND ClientId = @client AND DeletedAt IS NULL AND FolderName IS NOT NULL ORDER BY UpdatedAt DESC",
            ("@client", clientId));
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? Read(r) : null;
    }

    /// <summary>A live client row (shared with NEKCA CRM) and its kind ("Client", "Landlord", ...), or null.</summary>
    public async Task<(SharedClientDetails Details, string Kind)?> GetSharedClientAsync(SqlConnection conn, SqlTransaction? tx, Guid clientId, CancellationToken ct)
    {
        await using var cmd = Command(conn, tx, """
            SELECT FirstName, LastName, DateOfBirth, Phone, Email, Address, City, State, Zip, IsTestData, Kind
            FROM crm.Client WHERE ClientId = @client AND DeletedAt IS NULL
            """, ("@client", clientId));
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct)) return null;
        return (new SharedClientDetails(Str(r, 0), Str(r, 1), r.IsDBNull(2) ? null : DateOnly.FromDateTime(r.GetDateTime(2)), Str(r, 3), Str(r, 4),
            Str(r, 5), Str(r, 6), Str(r, 7), Str(r, 8), r.GetBoolean(9)), r.GetString(10));
    }

    /// <summary>A new, empty Crisis Fuel case for a client already in crm.Client (one NEKCA CRM saved).</summary>
    public async Task<CaseRef> CreateEmptyForClientAsync(SqlConnection conn, SqlTransaction tx, Guid clientId, string folder, bool isTest, CancellationToken ct)
    {
        var caseKey = Guid.NewGuid();
        await ExecAsync(conn, tx, """
            INSERT crm.ProgramCase (CaseId, ClientId, Program, FolderName, FormVersion, Answers, IsTestData, UpdatedBy)
            VALUES (@case, @client, @program, @folder, 0, '{}', @test, @who)
            """, ct, ("@case", caseKey), ("@client", clientId), ("@folder", folder), ("@test", isTest));
        await AuditAsync(conn, tx, "Create", clientId, caseKey, ct);
        return (await FindByIdAsync(conn, tx, caseKey, ct))!.Value;
    }

    /// <summary>A case with names only, before the first save (database-only clients, which have no folder to show them).</summary>
    public async Task<CaseRef> CreateEmptyAsync(SqlConnection conn, SqlTransaction tx, string folder, string? first, string? last, bool isTest, CancellationToken ct,
        Guid? caseId = null)
    {
        var clientKey = Guid.NewGuid();
        var caseKey = caseId ?? Guid.NewGuid();
        await ExecAsync(conn, tx, """
            INSERT crm.Client (ClientId, FirstName, LastName, IsTestData, CreatedBy, UpdatedBy) VALUES (@client, @first, @last, @test, @who, @who)
            """, ct, ("@client", clientKey), ("@first", first), ("@last", last), ("@test", isTest));
        await ExecAsync(conn, tx, """
            INSERT crm.ProgramCase (CaseId, ClientId, Program, FolderName, FormVersion, Answers, IsTestData, UpdatedBy)
            VALUES (@case, @client, @program, @folder, 0, '{}', @test, @who)
            """, ct, ("@case", caseKey), ("@client", clientKey), ("@folder", folder), ("@test", isTest));
        await AuditAsync(conn, tx, "Create", clientKey, caseKey, ct);
        return (await FindByIdAsync(conn, tx, caseKey, ct))!.Value;
    }

    /// <summary>
    /// Writes the record: a new client + case when <paramref name="existing"/> is null, otherwise updates them. Returns
    /// the case id and the audit word used (Create, Import or Save).
    /// </summary>
    public async Task<(Guid CaseId, string Action)> SaveAsync(SqlConnection conn, SqlTransaction tx, CaseRef? existing, string folder,
        IntakeRecord record, bool import, CancellationToken ct, Guid? newCaseId = null)
    {
        var rows = IntakeRows.Split(record, ssns);
        Guid clientKey, caseKey;
        string action;
        if (existing is null)
        {
            clientKey = Guid.NewGuid();
            caseKey = newCaseId ?? Guid.NewGuid();
            action = import ? "Import" : "Create";
            await ExecAsync(conn, tx, """
                INSERT crm.Client (ClientId, FirstName, LastName, DateOfBirth, Phone, Email, Address, City, State, Zip, IsTestData, CreatedAt, CreatedBy, UpdatedBy)
                VALUES (@client, @first, @last, @dob, @phone, @email, @address, @city, @state, @zip, @test, COALESCE(@created, SYSDATETIMEOFFSET()), @createdBy, @who)
                """, ct, [.. ClientParams(clientKey, rows.Client), ("@created", record.CreatedAt), ("@createdBy", record.CreatedBy?.Name ?? who())]);
            await ExecAsync(conn, tx, """
                INSERT crm.ProgramCase (CaseId, ClientId, Program, CaseNumber, FolderName, FormVersion, Answers, IsTestData, CreatedAt, UpdatedBy)
                VALUES (@case, @client, @program, @caseNumber, @folder, @version, @answers, @test, COALESCE(@created, SYSDATETIMEOFFSET()), @who)
                """, ct, [.. CaseParams(caseKey, clientKey, folder, rows), ("@created", record.CreatedAt)]);
        }
        else
        {
            if (import && !existing.Value.IsEmpty) throw new InvalidOperationException("This client is already in the database; the import never overwrites.");
            (clientKey, caseKey) = (existing.Value.ClientId, existing.Value.CaseId);
            action = import ? "Import" : "Save";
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
        return (caseKey, action);
    }

    /// <summary>Marks the case (and the client, when it has no other live case) deleted. Rows and files are kept.</summary>
    public async Task SoftDeleteAsync(SqlConnection conn, SqlTransaction tx, CaseRef found, CancellationToken ct)
    {
        await ExecAsync(conn, tx, "UPDATE crm.ProgramCase SET DeletedAt = SYSDATETIMEOFFSET(), UpdatedBy = @who WHERE CaseId = @case", ct,
            ("@case", found.CaseId));
        await ExecAsync(conn, tx, """
            UPDATE crm.Client SET DeletedAt = SYSDATETIMEOFFSET(), UpdatedBy = @who
            WHERE ClientId = @client AND NOT EXISTS (SELECT 1 FROM crm.ProgramCase WHERE ClientId = @client AND DeletedAt IS NULL)
            """, ct, ("@client", found.ClientId));
        await AuditAsync(conn, tx, "Delete", found.ClientId, found.CaseId, ct);
    }

    public async Task RenameAsync(SqlConnection conn, SqlTransaction tx, CaseRef found, string newFolder, CancellationToken ct)
    {
        await ExecAsync(conn, tx, "UPDATE crm.ProgramCase SET FolderName = @folder, UpdatedBy = @who WHERE CaseId = @case", ct,
            ("@folder", newFolder), ("@case", found.CaseId));
        await AuditAsync(conn, tx, "Rename", found.ClientId, found.CaseId, ct);
    }

    // --- documents ---

    public async Task<IReadOnlyList<DocumentRow>> ListDocumentsAsync(SqlConnection conn, SqlTransaction? tx, Guid caseId, CancellationToken ct)
    {
        var list = new List<DocumentRow>();
        await using var cmd = Command(conn, tx,
            "SELECT DocumentId, CaseId, FileName, BlobName, SizeBytes, UpdatedAt FROM crm.Document WHERE CaseId = @case AND DeletedAt IS NULL ORDER BY FileName",
            ("@case", caseId));
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) list.Add(new(r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetString(3), r.GetInt64(4), r.GetDateTimeOffset(5)));
        return list;
    }

    /// <summary>Records a file (or a new version of one with the same name). The blob must already be uploaded.</summary>
    public async Task PutDocumentAsync(SqlConnection conn, SqlTransaction tx, Guid caseId, string fileName, string blobName, long size, string contentType, CancellationToken ct)
    {
        await ExecAsync(conn, tx, """
            UPDATE crm.Document SET BlobName = @blob, SizeBytes = @size, ContentType = @type, UpdatedAt = SYSDATETIMEOFFSET(), UpdatedBy = @who
            WHERE CaseId = @case AND FileName = @name AND DeletedAt IS NULL;
            IF @@ROWCOUNT = 0
                INSERT crm.Document (CaseId, FileName, BlobName, SizeBytes, ContentType, UpdatedBy) VALUES (@case, @name, @blob, @size, @type, @who);
            """, ct, ("@case", caseId), ("@name", fileName), ("@blob", blobName), ("@size", size), ("@type", contentType));
        var client = await ClientOfAsync(conn, tx, caseId, ct);
        await AuditAsync(conn, tx, "FileSaved", client, caseId, ct);
    }

    /// <summary>Marks a file deleted (it stays in storage). False when there's no such file.</summary>
    public async Task<bool> DeleteDocumentAsync(SqlConnection conn, SqlTransaction tx, Guid caseId, string fileName, CancellationToken ct)
    {
        await using var cmd = Command(conn, tx,
            "UPDATE crm.Document SET DeletedAt = SYSDATETIMEOFFSET(), UpdatedBy = @who WHERE CaseId = @case AND FileName = @name AND DeletedAt IS NULL",
            ("@case", caseId), ("@name", fileName));
        var n = await cmd.ExecuteNonQueryAsync(ct);
        if (n == 0) return false;
        await AuditAsync(conn, tx, "FileDeleted", await ClientOfAsync(conn, tx, caseId, ct), caseId, ct);
        return true;
    }

    public async Task RenameDocumentAsync(SqlConnection conn, SqlTransaction tx, Guid caseId, string from, string to, CancellationToken ct) =>
        await ExecAsync(conn, tx, "UPDATE crm.Document SET FileName = @to, UpdatedBy = @who WHERE CaseId = @case AND FileName = @from AND DeletedAt IS NULL", ct,
            ("@case", caseId), ("@from", from), ("@to", to));

    public async Task AuditFileOpenedAsync(SqlConnection conn, Guid caseId, CancellationToken ct) =>
        await AuditAsync(conn, null, "FileOpened", await ClientOfAsync(conn, null, caseId, ct), caseId, ct);

    private async Task<Guid> ClientOfAsync(SqlConnection conn, SqlTransaction? tx, Guid caseId, CancellationToken ct)
    {
        await using var cmd = Command(conn, tx, "SELECT ClientId FROM crm.ProgramCase WHERE CaseId = @case", ("@case", caseId));
        return (Guid)(await cmd.ExecuteScalarAsync(ct))!;
    }

    // --- plumbing ---

    public SqlCommand Command(SqlConnection conn, SqlTransaction? tx, string sql, params (string Name, object? Value)[] values)
    {
        var cmd = new SqlCommand(sql, conn, tx);
        cmd.Parameters.AddWithValue("@program", IntakeRows.Program);
        cmd.Parameters.AddWithValue("@who", (object?)who() ?? DBNull.Value);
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

    public Task AuditAsync(SqlConnection conn, SqlTransaction? tx, string action, Guid client, Guid caseId, CancellationToken ct) =>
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

    private static string? Str(SqlDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);
}
