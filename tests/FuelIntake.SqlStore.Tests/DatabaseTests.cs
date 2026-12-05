using FuelIntake.Core.Storage;
using Microsoft.Data.SqlClient;

namespace FuelIntake.SqlStore.Tests;

/// <summary>
/// Against a real SQL Server: a fresh, throwaway database per test class run, dropped afterwards.
/// Set FUELINTAKE_TEST_SQL to a server connection string (e.g. a local SQL Server container) to run them.
/// </summary>
public sealed class TestDatabase : IAsyncLifetime
{
    public static readonly string? Server = Environment.GetEnvironmentVariable("FUELINTAKE_TEST_SQL");
    private readonly string name = "FuelIntakeTest_" + Guid.NewGuid().ToString("N")[..12];
    public string ConnectionString { get; private set; } = "";

    public async Task InitializeAsync()
    {
        if (string.IsNullOrWhiteSpace(Server)) return;
        // a container that has just started can refuse logins for a few seconds
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await using var conn = new SqlConnection(Server);
                await conn.OpenAsync();
                await using var cmd = new SqlCommand($"CREATE DATABASE [{name}]", conn);
                await cmd.ExecuteNonQueryAsync();
                break;
            }
            catch (SqlException) when (attempt < 30)
            {
                SqlConnection.ClearAllPools();
                await Task.Delay(2000);
            }
        }
        ConnectionString = new SqlConnectionStringBuilder(Server) { InitialCatalog = name }.ConnectionString;
        await SqlSchema.ApplyAsync(ConnectionString);
    }

    public async Task DisposeAsync()
    {
        if (ConnectionString.Length == 0) return;
        SqlConnection.ClearAllPools();
        await using var conn = new SqlConnection(Server);
        await conn.OpenAsync();
        await using var cmd = new SqlCommand($"ALTER DATABASE [{name}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{name}]", conn);
        await cmd.ExecuteNonQueryAsync();
    }

    public async Task<T> ScalarAsync<T>(string sql)
    {
        await using var conn = new SqlConnection(ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new SqlCommand(sql, conn);
        return (T)(await cmd.ExecuteScalarAsync())!;
    }
}

public class DatabaseTests(TestDatabase db) : IClassFixture<TestDatabase>
{
    private const string TestFolder = "_TEST Sampleton, Testy";

    private (SqlClientStore Store, MemoryFolders Folders) NewStore()
    {
        Skip.If(string.IsNullOrWhiteSpace(TestDatabase.Server), "FUELINTAKE_TEST_SQL isn't set (no SQL Server to test against).");
        var folders = new MemoryFolders();
        return (new SqlClientStore(folders, db.ConnectionString, Fake.Ssns(), new FakeUser(), id => folders.Folders.ContainsKey(id)), folders);
    }

    private static async Task<string> NewTestClientAsync(SqlClientStore store, string first = "Testy", string last = "Sampleton") =>
        (await store.CreateClientAsync(first, ClientFolders.TestPrefix + last)).Id;

    [SkippableFact]
    public async Task Schema_is_applied_once()
    {
        NewStore();
        Assert.Equal(0, await SqlSchema.ApplyAsync(db.ConnectionString));
        Assert.Equal(SqlSchema.LatestVersion, await db.ScalarAsync<int>("SELECT MAX(Version) FROM crm.SchemaVersion"));
    }

    [SkippableFact]
    public async Task Fuel_Intake_clients_are_NEKCA_CRM_contacts_of_kind_Client()
    {
        var (store, _) = NewStore();
        var id = await NewTestClientAsync(store, "Kindy", "Sampleton");
        await store.SaveAsync(id, Fake.Family());
        // every client row Fuel Intake writes is a contact of kind Client, with no organization
        Assert.True(await db.ScalarAsync<int>("SELECT COUNT(*) FROM crm.Client") > 0);
        Assert.Equal(0, await db.ScalarAsync<int>("SELECT COUNT(*) FROM crm.Client WHERE Kind <> 'Client' OR Organization IS NOT NULL"));
        Assert.Equal(0, await db.ScalarAsync<int>("SELECT COUNT(*) FROM crm.ClientStaffGroup"));
        Assert.NotEmpty(id);
    }

    [SkippableFact]
    public async Task A_test_client_saves_to_the_database_not_intake_json()
    {
        var (store, folders) = NewStore();
        var id = await NewTestClientAsync(store, "Saveme", "Dbonly");

        var record = Fake.Family();
        await store.SaveAsync(id, record);

        Assert.False(folders.Files.ContainsKey(id));
        var back = await store.LoadAsync(id);
        Assert.Equal(IntakeJson.Serialize(record), IntakeJson.Serialize(back!));
        Assert.NotNull(await store.GetLastSavedAsync(id));
        Assert.Contains(await store.ListClientsAsync(), c => c.Id == id && c.HasIntake);
    }

    [SkippableFact]
    public async Task Ssns_are_encrypted_in_the_database()
    {
        var (store, _) = NewStore();
        var id = await NewTestClientAsync(store, "Cipher", "Check");
        await store.SaveAsync(id, Fake.Family());

        var folder = SqlClientStore.FolderNameOf(id).Replace("'", "''");
        var answers = await db.ScalarAsync<string>($"SELECT Answers FROM crm.ProgramCase WHERE FolderName = '{folder}'");
        Assert.DoesNotContain("000123456", answers);
        var last4 = await db.ScalarAsync<string>(
            $"SELECT m.SsnLast4 FROM crm.HouseholdMember m JOIN crm.ProgramCase c ON c.ClientId = m.ClientId WHERE c.FolderName = '{folder}' AND m.Position = 1");
        Assert.Equal("3456", last4);
    }

    [SkippableFact]
    public async Task Saving_again_updates_the_same_rows()
    {
        var (store, _) = NewStore();
        var id = await NewTestClientAsync(store, "Twice", "Saved");
        var record = Fake.Family();
        await store.SaveAsync(id, record);
        var first = await store.GetLastSavedAsync(id);

        record.Household.RemoveAt(2);
        record.Client.City = "Newport";
        await Task.Delay(20);
        await store.SaveAsync(id, record);

        var back = (await store.LoadAsync(id))!;
        Assert.Equal(2, back.Household.Count);
        Assert.Equal("Newport", back.Client.City);
        Assert.True(await store.GetLastSavedAsync(id) > first);
        var folder = SqlClientStore.FolderNameOf(id);
        Assert.Equal(1, await db.ScalarAsync<int>($"SELECT COUNT(*) FROM crm.ProgramCase WHERE FolderName = '{folder.Replace("'", "''")}'"));
    }

    [SkippableFact]
    public async Task A_real_client_stays_in_intake_json()
    {
        var (store, folders) = NewStore();
        var id = (await store.CreateClientAsync("Real", "Person")).Id;   // no _TEST prefix
        var record = Fake.Family();
        record.IsTestData = false;

        await store.SaveAsync(id, record);

        Assert.True(folders.Files.ContainsKey(id));
        Assert.Equal(0, await db.ScalarAsync<int>("SELECT COUNT(*) FROM crm.ProgramCase WHERE FolderName = 'Person, Real'"));
    }

    [SkippableFact]
    public async Task A_record_that_fails_the_guard_is_not_saved()
    {
        var (store, _) = NewStore();
        var id = await NewTestClientAsync(store, "Bad", "Guard");
        var record = Fake.Family();
        record.Household[0].Ssn = "123456789";

        await Assert.ThrowsAsync<InvalidOperationException>(() => store.SaveAsync(id, record));
        Assert.Null(await store.LoadAsync(id));
    }

    [SkippableFact]
    public async Task A_test_client_from_intake_json_moves_on_first_save()
    {
        var (store, folders) = NewStore();
        var id = await NewTestClientAsync(store, "Moving", "Over");
        await folders.SaveAsync(id, Fake.Family());   // saved before the experiment was on

        var loaded = await store.LoadAsync(id);
        Assert.Equal("Testy", loaded!.Client.FirstName);
        loaded.Client.City = "Island Pond";
        await store.SaveAsync(id, loaded);

        folders.Files[id] = "{ \"this file\": \"is no longer read\" }";
        Assert.Equal("Island Pond", (await store.LoadAsync(id))!.Client.City);
    }

    [SkippableFact]
    public async Task Rename_follows_the_folder()
    {
        var (store, _) = NewStore();
        var id = await NewTestClientAsync(store, "Speling", "Mistake");
        await store.SaveAsync(id, Fake.Family());

        var result = await store.RenameClientAsync(id, "_TEST Mistake, Spelling", []);

        Assert.NotNull(await store.LoadAsync(result.Folder.Id));
        Assert.Null(await store.GetLastSavedAsync(id));
    }

    [SkippableFact]
    public async Task Delete_marks_rows_deleted_and_a_later_save_is_refused()
    {
        var (store, _) = NewStore();
        var id = await NewTestClientAsync(store, "Gone", "Soon");
        await store.SaveAsync(id, Fake.Family());

        await store.DeleteClientAsync(id);

        Assert.Null(await store.LoadAsync(id));
        Assert.Equal(1, await db.ScalarAsync<int>("SELECT COUNT(*) FROM crm.ProgramCase WHERE FolderName = '_TEST Soon, Gone' AND DeletedAt IS NOT NULL"));
        await Assert.ThrowsAsync<DirectoryNotFoundException>(() => store.SaveAsync(id, Fake.Family()));
    }

    [SkippableFact]
    public async Task Views_and_changes_are_audited_without_client_details()
    {
        var (store, _) = NewStore();
        var id = await NewTestClientAsync(store, "Audit", "Trail");
        await store.SaveAsync(id, Fake.Family());
        await store.SaveAsync(id, Fake.Family());
        await store.LoadAsync(id);

        var actions = await db.ScalarAsync<string>("""
            SELECT STRING_AGG(a.Action, ',') WITHIN GROUP (ORDER BY a.AuditId)
            FROM crm.AuditLog a JOIN crm.ProgramCase c ON c.CaseId = a.CaseId WHERE c.FolderName = '_TEST Trail, Audit'
            """);
        Assert.Equal("Create,Save,View", actions);
        Assert.Equal("Pat Example", await db.ScalarAsync<string>("SELECT TOP 1 Who FROM crm.AuditLog"));
    }
}
