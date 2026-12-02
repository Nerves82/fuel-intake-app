using System.Text;
using FuelIntake.Core.Model;
using FuelIntake.Core.Storage;

namespace FuelIntake.SqlStore.Tests;

/// <summary>Clients without folders: list, records and files in the database and blob storage. Made-up data only.</summary>
public class FolderlessTests(TestDatabase db) : IClassFixture<TestDatabase>
{
    private void NeedsServer() =>
        Skip.If(string.IsNullOrWhiteSpace(TestDatabase.Server), "FUELINTAKE_TEST_SQL isn't set (no SQL Server to test against).");

    private (DatabaseClientStore Store, MemoryFolders Folders, MemoryBlobFiles Blobs, List<string> Backups) Make(DatabaseKind kind = DatabaseKind.Dev)
    {
        var folders = new MemoryFolders();
        var blobs = new MemoryBlobFiles();
        var backups = new List<string>();
        var repo = new CaseRepository(db.ConnectionString, Fake.Ssns(), () => "Pat Example");
        var store = new DatabaseClientStore(folders, repo, blobs, kind, backup: (id, _) => backups.Add(id));
        return (store, folders, blobs, backups);
    }

    private static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);

    [SkippableFact]
    public async Task Test_client_lives_in_the_database_from_creation_to_delete()
    {
        NeedsServer();
        var (store, folders, _, backups) = Make();

        var created = await store.CreateClientAsync("Testy", ClientFolders.TestPrefix + "Folderless");
        Assert.True(DatabaseClientStore.IsDatabaseId(created.Id));
        Assert.Equal("_TEST Folderless, Testy", created.DisplayName);
        Assert.False(created.HasIntake);
        Assert.Empty(folders.Folders);                                        // no folder made
        Assert.Equal(created.Id, (await store.CreateClientAsync("Testy", "_TEST Folderless")).Id);   // same name: same client
        Assert.Null(await store.LoadAsync(created.Id));
        Assert.Null(await store.GetLastSavedAsync(created.Id));

        var record = Fake.Family();
        record.Client.LastName = "Folderless";
        await store.SaveAsync(created.Id, record);
        Assert.Equal([created.Id], backups);
        var back = await store.LoadAsync(created.Id);
        Assert.Equal(IntakeJson.Serialize(record), IntakeJson.Serialize(back!));
        Assert.NotNull(await store.GetLastSavedAsync(created.Id));
        var listed = (await store.ListClientsAsync()).Single(c => c.Id == created.Id);
        Assert.True(listed.HasIntake);

        // rename: the client and its files
        await store.SaveFileAsync(created.Id, "Folderless_Testy fuel order.pdf", Bytes("%PDF fake"));
        var renamed = await store.RenameClientAsync(created.Id, "_TEST Foldarless, Testy",
            [new FileRename("Folderless_Testy fuel order.pdf", "Foldarless_Testy fuel order.pdf"), new FileRename("missing.pdf", "x.pdf")]);
        Assert.Equal("_TEST Foldarless, Testy", renamed.Folder.DisplayName);
        Assert.Equal(created.Id, renamed.Folder.Id);                          // ids don't change with the name
        Assert.Single(renamed.Renamed);
        Assert.Single(renamed.Problems);
        Assert.Equal(["Foldarless_Testy fuel order.pdf"], await store.ListFilesAsync(created.Id));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.RenameClientAsync(created.Id, "Foldarless, Testy", []));   // DEV: stays _TEST

        await store.DeleteClientAsync(created.Id);
        Assert.DoesNotContain(await store.ListClientsAsync(), c => c.Id == created.Id);
        await Assert.ThrowsAsync<DirectoryNotFoundException>(() => store.SaveAsync(created.Id, record));   // never re-created
        Assert.Equal(1, await db.ScalarAsync<int>(
            $"SELECT COUNT(*) FROM crm.ProgramCase WHERE CaseId = '{DatabaseClientStore.CaseIdOf(created.Id)}' AND DeletedAt IS NOT NULL"));   // kept, marked deleted
    }

    [SkippableFact]
    public async Task Dev_keeps_real_clients_in_their_folders_and_refuses_real_ssns()
    {
        NeedsServer();
        var (store, folders, _, _) = Make();
        var real = await store.CreateClientAsync("Pat", "Realfolder");
        Assert.False(DatabaseClientStore.IsDatabaseId(real.Id));
        Assert.True(folders.Folders.ContainsKey(real.Id));
        Assert.Contains(await store.ListClientsAsync(), c => c.Id == real.Id);

        var test = await store.CreateClientAsync("Testy", "_TEST Realssn");
        var bad = Fake.Family();
        bad.Household[0].Ssn = "123-45-6789";
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.SaveAsync(test.Id, bad));
    }

    [SkippableFact]
    public async Task Prod_takes_real_clients_and_leaves_practice_ones_local()
    {
        NeedsServer();
        var (store, folders, _, _) = Make(DatabaseKind.Prod);
        var practice = await store.CreateClientAsync("Testy", "_TEST Prodpractice");
        Assert.False(DatabaseClientStore.IsDatabaseId(practice.Id));
        var real = await store.CreateClientAsync("Testy", "Prodfolderless");
        Assert.True(DatabaseClientStore.IsDatabaseId(real.Id));

        var test = Fake.Family();
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.SaveAsync(real.Id, test));   // test data never in PROD
        test.IsTestData = false;
        await store.SaveAsync(real.Id, test);
        Assert.NotNull(await store.LoadAsync(real.Id));
    }

    [SkippableFact]
    public async Task Files_go_to_storage_and_open_from_a_temporary_copy()
    {
        NeedsServer();
        var (store, _, blobs, _) = Make();
        var c = await store.CreateClientAsync("Testy", "_TEST Fileholder");
        var cache = Path.Combine(Path.GetTempPath(), "fi-test-" + Guid.NewGuid().ToString("N")[..8]);
        var local = new RecordingOutput();
        var output = new DatabaseFileOutput(local, store, cache);
        try
        {
            var path = await output.SaveAsync(c.Id, "packet.pdf", Bytes("first"));
            Assert.StartsWith(cache, path);
            Assert.Equal("first", File.ReadAllText(path));
            await output.SaveAsync(c.Id, "packet.pdf", Bytes("second"));      // same name: replaced in the list…
            Assert.Equal(["packet.pdf"], await store.ListFilesAsync(c.Id));
            Assert.Equal(2, blobs.Names.Count);                               // …and the earlier copy kept in storage
            Assert.All(blobs.Names, n => Assert.StartsWith(DatabaseClientStore.CaseIdOf(c.Id).ToString("D") + "/", n));   // no names in storage

            DatabaseFileOutput.ClearCache(cache);
            var located = await output.LocateAsync(c.Id, "packet.pdf");
            Assert.Equal("second", File.ReadAllText(located));
            await Assert.ThrowsAsync<FileNotFoundException>(() => output.LocateAsync(c.Id, "nope.pdf"));

            await output.OpenAsync(c.Id);                                     // the "folder": a temporary copy of every file
            Assert.Equal(output.CaseFolder(c.Id), local.Opened.Single());
            Assert.Equal(2, await db.ScalarAsync<int>(
                $"SELECT COUNT(*) FROM crm.AuditLog WHERE Action = 'FileOpened' AND CaseId = '{DatabaseClientStore.CaseIdOf(c.Id)}'"));

            await output.SaveAsync("C:\\settings", "blank.pdf", Bytes("x"));  // not a database id: the computer's own folders
            Assert.Equal("C:\\settings", local.Saved.Single());
            await Assert.ThrowsAsync<InvalidOperationException>(() => store.SaveFileAsync(c.Id, "bad:name?.pdf", Bytes("x")));
        }
        finally { if (Directory.Exists(cache)) Directory.Delete(cache, true); }
    }

    [SkippableFact]
    public async Task Deleting_a_file_takes_it_off_the_list_but_keeps_it_in_storage()
    {
        NeedsServer();
        var (store, _, blobs, _) = Make();
        var c = await store.CreateClientAsync("Testy", "_TEST Deleter");
        var cache = Path.Combine(Path.GetTempPath(), "fi-test-" + Guid.NewGuid().ToString("N")[..8]);
        var local = new RecordingOutput();
        var output = new DatabaseFileOutput(local, store, cache);
        try
        {
            var path = await output.SaveAsync(c.Id, "extra.pdf", Bytes("x"));
            await output.SaveAsync(c.Id, "keep.pdf", Bytes("y"));
            await output.DeleteAsync(c.Id, "extra.pdf");
            Assert.Equal(["keep.pdf"], await store.ListFilesAsync(c.Id));
            Assert.False(File.Exists(path));                                  // the temporary copy goes too
            Assert.Equal(2, blobs.Names.Count);                               // record-keeping: storage keeps it
            Assert.Equal(1, await db.ScalarAsync<int>(
                $"SELECT COUNT(*) FROM crm.AuditLog WHERE Action = 'FileDeleted' AND CaseId = '{DatabaseClientStore.CaseIdOf(c.Id)}'"));
            await Assert.ThrowsAsync<FileNotFoundException>(() => output.DeleteAsync(c.Id, "extra.pdf"));

            await output.SaveAsync(c.Id, "extra.pdf", Bytes("again"));        // the name can be used again
            Assert.Equal("again", File.ReadAllText(await output.LocateAsync(c.Id, "extra.pdf")));

            await output.DeleteAsync("C:\\clients\\x", "a.pdf");              // not a database id: the computer's own folders
            Assert.Equal("C:\\clients\\x/a.pdf", local.Deleted.Single());
        }
        finally { if (Directory.Exists(cache)) Directory.Delete(cache, true); }
    }

    [SkippableFact]
    public async Task Import_copies_records_and_files_all_or_nothing()
    {
        NeedsServer();
        var own = new TestDatabase();   // its own database: the import looks at every client
        await own.InitializeAsync();
        try
        {
            var folders = new MemoryFolders();
            var blobs = new MemoryBlobFiles();
            var store = new DatabaseClientStore(folders, new CaseRepository(own.ConnectionString, Fake.Ssns(), () => "Pat Example"), blobs, DatabaseKind.Dev);
            var failOn = "consent.pdf";
            Task<byte[]> Read(string folder, string name, CancellationToken ct) =>
                name == failOn ? throw new IOException("file is locked") : folders.ReadFileAsync(folder, name, ct);
            var import = new DatabaseImport(folders, store, Read, new MemoryLists(), new SqlListSource(own.ConnectionString), "test db");

            await folders.SaveAsync("_TEST Importee, Testy", Fake.Family());
            folders.AddFile("_TEST Importee, Testy", "fuel order.pdf", Bytes("pdf"));
            folders.AddFile("_TEST Importee, Testy", "consent.pdf", Bytes("consent"));
            folders.AddFile("_TEST Importee, Testy", "intake.json.saving", Bytes("{}"));
            folders.AddFile("_TEST Norecord, Testy", "scan.jpg", Bytes("jpg"));
            folders.AddFile("_TEST Norecord, Testy", "old\\", []);
            await folders.SaveAsync("Realperson, Pat", Fake.Family());

            var dry = await import.RunAsync(dryRun: true);
            Assert.True(dry.CopiesFiles);
            Assert.Equal(2, dry.Copied);
            Assert.Equal(3, dry.FilesCopied);                                 // not intake.json, its temp copy, or the subfolder
            Assert.Equal(1, dry.NoRecord);
            Assert.Equal(1, dry.NotForThisDatabase);
            Assert.Contains(dry.Problems, p => p.Message.Contains("subfolder old"));
            Assert.Empty(blobs.Names);
            Assert.Equal(0, await own.ScalarAsync<int>("SELECT COUNT(*) FROM crm.ProgramCase"));

            // a file that can't be read: that client isn't half-copied
            var run = await import.RunAsync(dryRun: false);
            Assert.Equal(1, run.Copied);
            Assert.Contains(run.Problems, p => p.Folder == "_TEST Importee, Testy" && p.Message.Contains("locked"));
            Assert.Equal(0, await own.ScalarAsync<int>("SELECT COUNT(*) FROM crm.ProgramCase WHERE FolderName = '_TEST Importee, Testy'"));

            failOn = "";
            var again = await import.RunAsync(dryRun: false);
            Assert.Equal(1, again.Copied);
            Assert.Equal(1, again.AlreadyInDatabase);
            var listed = await store.ListClientsAsync();
            var importee = listed.Single(c => c.DisplayName == "_TEST Importee, Testy");
            Assert.True(importee.HasIntake);
            Assert.Equal(["consent.pdf", "fuel order.pdf"], await store.ListFilesAsync(importee.Id));
            Assert.Equal("consent", Encoding.UTF8.GetString((await store.ReadFileAsync(importee.Id, "consent.pdf"))!));
            Assert.Equal("Sampleton", (await store.LoadAsync(importee.Id))!.Client.LastName);
            var norecord = listed.Single(c => c.DisplayName == "_TEST Norecord, Testy");
            Assert.False(norecord.HasIntake);
            Assert.Equal(["scan.jpg"], await store.ListFilesAsync(norecord.Id));
            Assert.Contains(listed, c => c.DisplayName == "Realperson, Pat");    // real client: still its folder in DEV
            Assert.Equal(1, await own.ScalarAsync<int>("SELECT COUNT(*) FROM crm.AuditLog WHERE Action = 'Import'"));
        }
        finally { await own.DisposeAsync(); }
    }

    [SkippableFact]
    public async Task Azure_blob_storage_round_trip()
    {
        Skip.If(string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("FUELINTAKE_TEST_BLOBS")),
            "FUELINTAKE_TEST_BLOBS isn't set (no Azurite to test against).");
        var files = AzureBlobFiles.FromConnectionString(Environment.GetEnvironmentVariable("FUELINTAKE_TEST_BLOBS")!, "fuelintake-test");
        await files.EnsureContainerAsync();
        var name = $"{Guid.NewGuid():D}/{Guid.NewGuid():D}";
        await files.UploadAsync(name, Bytes("%PDF made up"), "application/pdf");
        Assert.Equal("%PDF made up", Encoding.UTF8.GetString(await files.DownloadAsync(name)));
    }

    private sealed class RecordingOutput : IFileOutput
    {
        public readonly List<string> Saved = [];
        public readonly List<string> Opened = [];
        public Task<string> SaveAsync(string clientId, string fileName, byte[] content, CancellationToken ct = default) { Saved.Add(clientId); return Task.FromResult(clientId + "/" + fileName); }
        public Task<string> LocateAsync(string clientId, string fileName, CancellationToken ct = default) => Task.FromResult(clientId + "/" + fileName);
        public Task OpenAsync(string location, CancellationToken ct = default) { Opened.Add(location); return Task.CompletedTask; }
        public readonly List<string> Deleted = [];
        public Task DeleteAsync(string clientId, string fileName, CancellationToken ct = default) { Deleted.Add(clientId + "/" + fileName); return Task.CompletedTask; }
    }

    private sealed class MemoryLists : IListSource
    {
        public Task<Core.Contacts.StaffDirectory> GetStaffAsync(CancellationToken ct = default) => Task.FromResult(new Core.Contacts.StaffDirectory([]));
        public Task<Core.Contacts.VendorDirectory> GetVendorsAsync(CancellationToken ct = default) => Task.FromResult(new Core.Contacts.VendorDirectory([]));
        public Task<AgencySettings> GetSettingsAsync(CancellationToken ct = default) => Task.FromResult(new AgencySettings());
        public Task<Core.Compliance.ComplianceSettings> GetComplianceAsync(CancellationToken ct = default) => Task.FromResult(Core.Compliance.ComplianceSettings.Defaults());
        public Task SaveStaffAsync(IEnumerable<Core.Contacts.StaffMember> staff, CancellationToken ct = default) => Task.CompletedTask;
        public Task SaveVendorsAsync(IEnumerable<Core.Contacts.Vendor> vendors, CancellationToken ct = default) => Task.CompletedTask;
        public Task SaveSettingsAsync(AgencySettings settings, CancellationToken ct = default) => Task.CompletedTask;
        public Task SaveComplianceAsync(Core.Compliance.ComplianceSettings compliance, CancellationToken ct = default) => Task.CompletedTask;
    }
}
