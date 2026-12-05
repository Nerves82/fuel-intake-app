using FuelIntake.Core.Model;
using FuelIntake.Core.Storage;
using Microsoft.Data.SqlClient;

namespace FuelIntake.SqlStore.Tests;

/// <summary>A second throwaway database, standing in for PROD (made-up data only, like everything here).</summary>
public sealed class PretendProd : IAsyncLifetime
{
    public TestDatabase Db { get; } = new();
    public Task InitializeAsync() => Db.InitializeAsync();
    public Task DisposeAsync() => Db.DisposeAsync();
}

public class DeidentifiedCopyTests(TestDatabase dev, PretendProd prod) : IClassFixture<TestDatabase>, IClassFixture<PretendProd>
{
    /// <summary>A key only "PROD" has: the copy must never need it.</summary>
    private static readonly ISsnProtector ProdSsns = new AesGcmSsnProtector(Enumerable.Range(100, 32).Select(i => (byte)i).ToArray());

    /// <summary>Puts a client in pretend PROD as the app would (not test data, SSNs under PROD's key).</summary>
    private async Task<Guid> AddToProd(string folder, Action<IntakeRecord>? change = null)
    {
        var r = Fake.Family();
        r.IsTestData = false;
        r.Household[0].Ssn = "123-45-6789"; // looks real: the copy must not carry it
        change?.Invoke(r);
        var repo = new CaseRepository(prod.Db.ConnectionString, ProdSsns, () => "Pat Example");
        await using var conn = await repo.OpenAsync(default);
        await using var tx = await repo.BeginAsync(conn, default);
        var (caseId, _) = await repo.SaveAsync(conn, tx, null, folder, r, import: true, default);
        await tx.CommitAsync();
        return caseId;
    }

    private DeidentifiedCopy Copy() =>
        new(prod.Db.ConnectionString, dev.ConnectionString, Fake.Ssns(), () => "Steve Tester");

    [SkippableFact]
    public async Task Prod_cases_arrive_in_dev_as_made_up_test_clients_once()
    {
        Skip.If(string.IsNullOrWhiteSpace(TestDatabase.Server), "FUELINTAKE_TEST_SQL isn't set (no SQL Server to test against).");
        var caseId = await AddToProd("Sampleton, Testy");
        var prodRows = await prod.Db.ScalarAsync<int>("SELECT COUNT(*) FROM crm.Client");

        var dry = await Copy().RunAsync(dryRun: true);
        Assert.Equal((1, 1, 0), (dry.Cases, dry.Copied, dry.AlreadyInDev));
        Assert.Equal(0, await dev.ScalarAsync<int>("SELECT COUNT(*) FROM crm.ProgramCase"));

        var run = await Copy().RunAsync(dryRun: false);
        Assert.Equal((1, 1, 0, 0), (run.Cases, run.Copied, run.AlreadyInDev, run.Refused));
        var again = await Copy().RunAsync(dryRun: false);
        Assert.Equal((0, 1), (again.Copied, again.AlreadyInDev));

        // DEV has one made-up test client, nothing of the original
        var folder = await dev.ScalarAsync<string>("SELECT FolderName FROM crm.ProgramCase");
        Assert.StartsWith(ClientFolders.TestPrefix, folder);
        Assert.Equal(Deidentify.FolderName(Deidentify.Copy(Fake.Family(), DeidentifiedCopy.Seed(caseId)), DeidentifiedCopy.Seed(caseId)), folder);
        Assert.Equal(0, await dev.ScalarAsync<int>("SELECT COUNT(*) FROM crm.Client WHERE IsTestData = 0"));
        Assert.Equal(0, await dev.ScalarAsync<int>(
            "SELECT COUNT(*) FROM crm.Client WHERE LastName = 'Sampleton' OR FirstName = 'Testy' OR Phone LIKE '%0199%' OR Address LIKE '%Example Rd%'"));
        Assert.Equal(0, await dev.ScalarAsync<int>("SELECT COUNT(*) FROM crm.HouseholdMember WHERE LastName = 'Sampleton' OR SsnLast4 = '6789' OR SsnLast4 = '4321'"));
        Assert.Equal(0, await dev.ScalarAsync<int>("SELECT COUNT(*) FROM crm.ProgramCase WHERE Answers LIKE '%Sampleton%' OR Answers LIKE '%Called back%' OR Answers LIKE '%Example Rd%'"));

        var record = await new SqlClientStoreReader(dev.ConnectionString).LoadAsync(folder);
        Assert.True(record.IsTestData);
        Assert.Equal("St. Johnsbury", record.Client.City);
        Assert.Equal("Low on Fuel", record.Application.CrisisType);
        Assert.Equal(1800m, record.IncomeExpenses.Income["Earned"]);
        Assert.All(record.Household.Where(m => m.Ssn is not null), m => Assert.StartsWith("000", m.Ssn));
        Assert.Equal(3, record.Household.Count);

        // PROD only gained audit rows for reading the case
        Assert.Equal(prodRows, await prod.Db.ScalarAsync<int>("SELECT COUNT(*) FROM crm.Client"));
        Assert.Equal(0, await prod.Db.ScalarAsync<int>("SELECT COUNT(*) FROM crm.Client WHERE IsTestData = 1"));
    }

    [Fact]
    public void It_never_writes_to_a_database_that_looks_like_prod()
    {
        const string prodCs = "Server=tcp:nekca-prod-server.database.windows.net;Database=nekca_crm_prod;Authentication=Active Directory Interactive";
        Assert.Throws<InvalidOperationException>(() => new DeidentifiedCopy("Server=a;Database=b", prodCs, Fake.Ssns(), () => null));
        Assert.Throws<InvalidOperationException>(() => new DeidentifiedCopy("Server=a;Database=b", "Server=a;Database=b", Fake.Ssns(), () => null));
        Assert.Contains("→ DEV database nekca_client", new DeidentifiedCopy(prodCs, "Server=dev;Database=nekca_client", Fake.Ssns(), () => null).Description);
    }

    /// <summary>Reads a DEV case back with DEV's key.</summary>
    private sealed class SqlClientStoreReader(string cs)
    {
        public async Task<IntakeRecord> LoadAsync(string folder)
        {
            var repo = new CaseRepository(cs, Fake.Ssns(), () => "Test");
            await using var conn = await repo.OpenAsync(default);
            var found = await repo.FindByFolderAsync(conn, null, folder, default);
            return (await repo.LoadAsync(conn, found!.Value, default))!;
        }
    }
}
