using FuelIntake.Core.Model;
using FuelIntake.Core.Storage;

namespace FuelIntake.SqlStore.Tests;

/// <summary>"Start fuel application" from NEKCA CRM: a client saved in crm.Client gets (or opens) its Crisis Fuel case. Made-up data only.</summary>
public class ClientApplicationTests(TestDatabase db) : IClassFixture<TestDatabase>
{
    private DatabaseClientStore Store(DatabaseKind kind = DatabaseKind.Dev)
    {
        Skip.If(string.IsNullOrWhiteSpace(TestDatabase.Server), "FUELINTAKE_TEST_SQL isn't set (no SQL Server to test against).");
        return new DatabaseClientStore(new MemoryFolders(), new CaseRepository(db.ConnectionString, Fake.Ssns(), () => "Robin Frontdesk"),
            new MemoryBlobFiles(), kind);
    }

    /// <summary>A contact as NEKCA CRM saves it (no SSN, no household, no case).</summary>
    private async Task<Guid> CrmContact(string first, string last, string kind = "Client", bool test = true)
    {
        var id = Guid.NewGuid();
        await db.ScalarAsync<int>($"""
            INSERT crm.Client (ClientId, Kind, FirstName, LastName, Phone, Email, Address, City, State, Zip, IsTestData, CreatedBy)
            VALUES ('{id}', '{kind}', '{first}', '{last}', '8025550123', 'pretend@example.com', '5 Pretend Rd', 'Newport', 'VT', '05855', {(test ? 1 : 0)}, 'NEKCA CRM');
            SELECT 1
            """);
        return id;
    }

    [SkippableFact]
    public async Task A_CRM_client_gets_a_new_application_filled_from_their_record_then_reopens_it()
    {
        var store = Store();
        var id = await CrmContact("Casey", "Startfuel");

        var started = await store.FindOrStartAsync(id);
        Assert.Equal("_TEST Startfuel, Casey", started.Folder.DisplayName);
        Assert.False(started.Folder.HasIntake);
        var d = Assert.IsType<SharedClientDetails>(started.StartFrom);
        Assert.Equal(("Casey", "Startfuel", "8025550123", "5 Pretend Rd", "Newport", "05855", true), (d.FirstName, d.LastName, d.Phone, d.Street, d.Town, d.Zip, d.IsTestData));

        // not saved yet: the same (empty) application, still to be filled in
        var again = await store.FindOrStartAsync(id);
        Assert.Equal(started.Folder.Id, again.Folder.Id);
        Assert.NotNull(again.StartFrom);

        var record = Fake.Family();
        (record.Client.FirstName, record.Client.LastName) = ("Casey", "Startfuel");
        await store.SaveAsync(started.Folder.Id, record);
        var saved = await store.FindOrStartAsync(id);
        Assert.Equal(started.Folder.Id, saved.Folder.Id);
        Assert.Null(saved.StartFrom);
        // one client row: the application is the CRM contact's, not a copy
        Assert.Equal(1, await db.ScalarAsync<int>("SELECT COUNT(*) FROM crm.Client WHERE LastName = 'Startfuel'"));
        Assert.Equal(1, await db.ScalarAsync<int>($"SELECT COUNT(*) FROM crm.ProgramCase WHERE ClientId = '{id}'"));
        Assert.Equal("Client", await db.ScalarAsync<string>($"SELECT Kind FROM crm.Client WHERE ClientId = '{id}'"));
    }

    [SkippableFact]
    public async Task A_client_Fuel_Intake_made_opens_its_own_application()
    {
        var store = Store();
        var created = await store.CreateClientAsync("Jamie", ClientFolders.TestPrefix + "Fuelmade");
        await store.SaveAsync(created.Id, Fake.Family());
        var clientId = await db.ScalarAsync<Guid>($"SELECT ClientId FROM crm.ProgramCase WHERE FolderName = '{created.DisplayName}'");
        var opened = await store.FindOrStartAsync(clientId);
        Assert.Equal(created.Id, opened.Folder.Id);
        Assert.Null(opened.StartFrom);
    }

    [SkippableFact]
    public async Task Two_people_with_the_same_name_get_their_own_applications()
    {
        var store = Store();
        var a = await store.FindOrStartAsync(await CrmContact("Sam", "Twinname"));
        var b = await store.FindOrStartAsync(await CrmContact("Sam", "Twinname"));
        Assert.NotEqual(a.Folder.Id, b.Folder.Id);
        Assert.Equal("_TEST Twinname, Sam (2)", b.Folder.DisplayName);
    }

    [SkippableFact]
    public async Task Landlords_real_clients_in_DEV_and_unknown_ids_are_refused()
    {
        var store = Store();
        var landlord = await Assert.ThrowsAsync<InvalidOperationException>(async () => await store.FindOrStartAsync(await CrmContact("Lee", "Rentals", kind: "Landlord")));
        Assert.Contains("landlord", landlord.Message);
        var real = await Assert.ThrowsAsync<InvalidOperationException>(async () => await store.FindOrStartAsync(await CrmContact("Real", "Looking", test: false)));
        Assert.Contains("isn't test data", real.Message);
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.FindOrStartAsync(Guid.NewGuid()));
        // and PROD never opens test data
        var prodStore = Store(DatabaseKind.Prod);
        var test = await Assert.ThrowsAsync<InvalidOperationException>(async () => await prodStore.FindOrStartAsync(await CrmContact("Test", "Only")));
        Assert.Contains("is test data", test.Message);
    }
}
