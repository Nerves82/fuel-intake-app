using FuelIntake.Core.Compliance;
using FuelIntake.Core.Contacts;
using FuelIntake.Core.Model;
using FuelIntake.Core.Storage;

namespace FuelIntake.SqlStore.Tests;

/// <summary>Lists in the database, and the import from client folders. Made-up data only.</summary>
public class ImportTests(TestDatabase db) : IClassFixture<TestDatabase>
{
    private void NeedsServer() =>
        Skip.If(string.IsNullOrWhiteSpace(TestDatabase.Server), "FUELINTAKE_TEST_SQL isn't set (no SQL Server to test against).");

    [SkippableFact]
    public async Task Lists_round_trip_and_start_from_defaults()
    {
        NeedsServer();
        var lists = new SqlListSource(db.ConnectionString, new FakeUser());
        Assert.Empty((await lists.GetStaffAsync()).Members);
        Assert.NotEmpty((await lists.GetVendorsAsync()).Vendors);   // built-in vendor list until one is saved

        await lists.SaveStaffAsync([new StaffMember("Pat Example", "PE", "8025550100", "pexample@example.org")]);
        await lists.SaveStaffAsync([new StaffMember("Pat Example", "PE", "8025550100", "pexample@example.org"), new StaffMember("Sam Sample", null, null, null)]);
        var settings = new AgencySettings { DefaultInvoiceEmail = "fuel@example.org" };
        await lists.SaveSettingsAsync(settings);

        Assert.Equal(["Pat Example", "Sam Sample"], (await lists.GetStaffAsync()).Members.Select(m => m.Name));
        Assert.Equal("fuel@example.org", (await lists.GetSettingsAsync()).DefaultInvoiceEmail);
        Assert.Contains("staff", await lists.ExistingAsync());
    }

    private sealed class FolderLists : IListSource
    {
        public Task<StaffDirectory> GetStaffAsync(CancellationToken ct = default) => Task.FromResult(new StaffDirectory([new StaffMember("Folder Person", null, null, null)]));
        public Task<VendorDirectory> GetVendorsAsync(CancellationToken ct = default) => Task.FromResult(new VendorDirectory([new Vendor("Example Oil", null, null, null, "Oil")]));
        public Task<AgencySettings> GetSettingsAsync(CancellationToken ct = default) => Task.FromResult(new AgencySettings { DefaultInvoicePhone = "8025550000" });
        public Task<ComplianceSettings> GetComplianceAsync(CancellationToken ct = default) => Task.FromResult(ComplianceSettings.Defaults());
        public Task SaveStaffAsync(IEnumerable<StaffMember> staff, CancellationToken ct = default) => throw new InvalidOperationException("the import never writes to the folder");
        public Task SaveVendorsAsync(IEnumerable<Vendor> vendors, CancellationToken ct = default) => throw new InvalidOperationException();
        public Task SaveSettingsAsync(AgencySettings settings, CancellationToken ct = default) => throw new InvalidOperationException();
        public Task SaveComplianceAsync(ComplianceSettings compliance, CancellationToken ct = default) => throw new InvalidOperationException();
    }

    [SkippableFact]
    public async Task Dev_import_dry_run_writes_nothing_then_copies_test_clients_only()
    {
        NeedsServer();
        // its own database, so the lists start empty whatever other tests did
        var own = new TestDatabase();
        await own.InitializeAsync();
        try
        {
            var folders = new MemoryFolders();
            var store = new SqlClientStore(folders, own.ConnectionString, Fake.Ssns(), new FakeUser(), id => folders.Folders.ContainsKey(id));
            var lists = new SqlListSource(own.ConnectionString);
            var import = new DatabaseImport(folders, store, new FolderLists(), lists, "test db");

            await folders.SaveAsync("_TEST Sampleton, Testy", Fake.Family());
            var bad = Fake.Family(); bad.Household[0].Ssn = "123456789";
            await folders.SaveAsync("_TEST Bad, Ssn", bad);
            var real = Fake.Family(); real.IsTestData = false;
            await folders.SaveAsync("Person, Real", real);
            folders.Folders["_TEST Empty, Folder"] = DateTimeOffset.Now;

            var dry = await import.RunAsync(dryRun: true);
            Assert.Equal((4, 1, 1, 0, 1), (dry.Folders, dry.Copied, dry.NotForThisDatabase, dry.AlreadyInDatabase, dry.NoRecord));
            Assert.Single(dry.Problems, p => p.Folder == "_TEST Bad, Ssn");
            Assert.Equal(SqlListSource.Names, dry.ListsCopied);
            Assert.Equal(0, await own.ScalarAsync<int>("SELECT COUNT(*) FROM crm.ProgramCase"));
            Assert.Empty(await lists.ExistingAsync());

            var run = await import.RunAsync(dryRun: false);
            Assert.Equal(1, run.Copied);
            Assert.Equal("Import", await own.ScalarAsync<string>("SELECT Action FROM crm.AuditLog"));
            Assert.Equal(["Folder Person"], (await lists.GetStaffAsync()).Members.Select(m => m.Name));
            Assert.Equal("Testy", (await store.LoadAsync("_TEST Sampleton, Testy"))!.Client.FirstName);
            Assert.True(folders.Files.ContainsKey("_TEST Sampleton, Testy"));   // intake.json is left as a backup

            // again: nothing new, nothing overwritten
            await lists.SaveStaffAsync([new StaffMember("Changed In Db", null, null, null)]);
            var again = await import.RunAsync(dryRun: false);
            Assert.Equal((0, 1), (again.Copied, again.AlreadyInDatabase));
            Assert.Empty(again.ListsCopied);
            Assert.Equal(["Changed In Db"], (await lists.GetStaffAsync()).Members.Select(m => m.Name));
        }
        finally { await own.DisposeAsync(); }
    }

    [SkippableFact]
    public async Task Prod_import_takes_real_clients_and_keeps_test_ones_out()
    {
        NeedsServer();
        var folders = new MemoryFolders();
        var store = new SqlClientStore(folders, db.ConnectionString, Fake.Ssns(), new FakeUser(), id => folders.Folders.ContainsKey(id), kind: DatabaseKind.Prod);
        var import = new DatabaseImport(folders, store, new FolderLists(), new SqlListSource(db.ConnectionString), "test db");
        // obviously fake, but not marked as test data: stands in for a real client
        var real = Fake.Family(); real.IsTestData = false; real.Client.LastName = "Prodimport";
        await folders.SaveAsync("Prodimport, Testy", real);
        await folders.SaveAsync("_TEST Prodimport, Practice", Fake.Family());

        var run = await import.RunAsync(dryRun: false);

        Assert.Equal((1, 1), (run.Copied, run.NotForThisDatabase));
        Assert.Equal(1, await db.ScalarAsync<int>("SELECT COUNT(*) FROM crm.ProgramCase WHERE FolderName LIKE '%Prodimport%'"));
        Assert.NotNull(await store.LoadAsync("Prodimport, Testy"));
    }
}
