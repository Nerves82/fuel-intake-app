using System.Collections.Concurrent;
using FuelIntake.Core.Contacts;
using FuelIntake.Core.Hosting;
using FuelIntake.Core.Model;
using FuelIntake.Core.Storage;
using FuelIntake.UI.Services;

namespace FuelIntake.DevHost;

/// <summary>Fake services for the browser preview. Data lives in memory only and is made up.</summary>
public static class DevServices
{
    public static void Add(IServiceCollection services, string contentRoot)
    {
        // EXPERIMENT: FUELINTAKE_SQL_SETTINGS = path to a sql-experiment.json puts test clients in that (DEV) database
        if (Environment.GetEnvironmentVariable("FUELINTAKE_SQL_SETTINGS") is { Length: > 0 } sqlPath
            && FuelIntake.SqlStore.SqlExperimentSettings.TryLoad(sqlPath) is { } sql)
        {
            if (sql.ApplySchema) FuelIntake.SqlStore.SqlSchema.ApplyAsync(sql.ConnectionString).GetAwaiter().GetResult();
            var folders = new MemoryClientStore();
            var dbLists = new FuelIntake.SqlStore.SqlListSource(sql.ConnectionString, new FakeUser());
            void Log(string m) => Console.WriteLine("Database: " + m);
            if (sql.FilesAsync().GetAwaiter().GetResult() is { } blobs)
            {
                // no client folders: list, records and files from the database and blob storage (Azurite)
                var repo = new FuelIntake.SqlStore.CaseRepository(sql.ConnectionString, sql.SsnProtector(), () => new FakeUser().DisplayName);
                var store = new FuelIntake.SqlStore.DatabaseClientStore(folders, repo, blobs, sql.Kind, log: Log);
                services.AddSingleton<IClientStore>(store);
                services.AddSingleton<IClientApplications>(store);
                services.AddSingleton(new ClientStorage("the DEV database (preview)", "Real clients"));
                services.AddSingleton<IDatabaseImport>(new FuelIntake.SqlStore.DatabaseImport(folders, store,
                    (_, _, _) => Task.FromResult(Array.Empty<byte>()), new FakeLists(), dbLists, "DEV database and file storage (preview)", Log));
            }
            else
            {
                var store = new FuelIntake.SqlStore.SqlClientStore(folders, sql.ConnectionString, sql.SsnProtector(), new FakeUser(), log: Log, kind: sql.Kind);
                services.AddSingleton<IClientStore>(store);
                services.AddSingleton<IDatabaseImport>(new FuelIntake.SqlStore.DatabaseImport(folders, store, new FakeLists(), dbLists,
                    "DEV database (preview)", Log));
            }
        }
        else
            services.AddSingleton<IClientStore, MemoryClientStore>();
        services.AddSingleton<IListSource, FakeLists>();
        // the DEV / PROD switch, pretend (FUELINTAKE_FAKE_DB=DEV or PROD): switching just flips it, no restart
        if (Environment.GetEnvironmentVariable("FUELINTAKE_FAKE_DB") is { Length: > 0 } fakeDb)
            services.AddSingleton<IDatabaseSwitch>(new PreviewDatabaseSwitch(
                fakeDb.Equals("PROD", StringComparison.OrdinalIgnoreCase) ? DatabaseChoice.Prod : DatabaseChoice.Dev));
        services.AddSingleton<ICurrentUser>(new FakeUser());
        // a pretend Fuel Team Vendor List (Settings → Vendors → Microsoft List)
        services.AddSingleton<FuelIntake.Core.MicrosoftLists.IMicrosoftListConnector>(new FuelIntake.Core.TestData.FakeListConnector(
            new FuelIntake.Core.TestData.FakeListClient { WriteDelay = TimeSpan.FromMilliseconds(300) }.WithSamples()));
        services.AddSingleton<IAppLog, ConsoleLog>();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(new HostInfo("0.0.0-dev (preview)", "Web (preview)", Environment.MachineName, contentRoot,
            System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription, "Browser"));
        services.AddSingleton<IEnumerable<CheckTarget>>([new CheckTarget("Temp folder", Path.GetTempPath())]);
        services.AddSingleton<IRecentClients, MemoryRecent>();
        services.AddSingleton<IDataFolder, PreviewDataFolder>();
        services.AddSingleton<FuelIntake.Core.TestData.ITestDataSets, FuelIntake.Core.TestData.MemoryTestDataSets>();
        services.AddScoped<IntakeSession>();
        services.AddScoped<ClientFiles>();
        services.AddSingleton<FuelIntake.Core.Import.IPdfPageImages, NoPageImages>();
        services.AddSingleton<IPrintFiles, NoPrintFiles>();
        services.AddSingleton<FuelIntake.Core.Documents.IClientFilesFolders, NoClientFiles>();
        services.AddScoped<FuelIntake.UI.Printing.PacketRenderer>();
        services.AddSingleton<IPdfPrinter, NoPdf>();
        services.AddSingleton<IFileOutput, NoFiles>();
        services.AddSingleton<IEmailComposer, NoEmail>();
        services.AddSingleton<FuelIntake.Core.Uploads.IUploadFolders, NoUploadFolders>();
        services.AddSingleton<FuelIntake.Core.Uploads.IPdfMerger, NoMerger>();
        services.AddSingleton<FuelIntake.Core.Import.IPendingImports, MemoryPendingImports>();
        services.AddSingleton<FuelIntake.Core.Import.IFilePicker, NoPicker>();
        services.AddSingleton<FuelIntake.Core.Import.IScanReader, NoReader>();
    }

    /// <summary>The browser preview can't make PDFs; use Preview, or the desktop app.</summary>
    private sealed class NoPdf : IPdfPrinter
    {
        public Task<byte[]> PrintAsync(string html, CancellationToken ct = default) =>
            throw new NotSupportedException("PDF saving works in the desktop app. Use Preview here.");
    }

    /// <summary>Paper applications in memory (no scans: the preview can't pick files).</summary>
    public sealed class MemoryPendingImports : FuelIntake.Core.Import.IPendingImports
    {
        private readonly ConcurrentDictionary<string, string> imports = new();

        public Task<IReadOnlyList<FuelIntake.Core.Import.PendingImportInfo>> ListAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<FuelIntake.Core.Import.PendingImportInfo>>(imports.Select(kv =>
            {
                var i = Read(kv.Value);
                return new FuelIntake.Core.Import.PendingImportInfo(kv.Key, FuelIntake.Core.Import.PaperImportRules.DisplayName(i), i.CreatedBy,
                    i.CreatedAt, FuelIntake.Core.Import.PaperImportRules.ConfirmedCount(i), i.Fields.Count);
            }).ToList());

        public Task<string> CreateAsync(FuelIntake.Core.Import.PaperImport import, IReadOnlyList<string> scanLocations, CancellationToken ct = default)
        {
            var id = FuelIntake.Core.Import.PaperImportRules.HoldingPrefix + Guid.NewGuid().ToString("N")[..6];
            import.ScanFiles = scanLocations.Select(Path.GetFileName).ToList()!;
            imports[id] = Write(import);
            return Task.FromResult(id);
        }

        public Task<FuelIntake.Core.Import.PaperImport> GetAsync(string id, CancellationToken ct = default) => Task.FromResult(Read(imports[id]));
        public Task SaveAsync(string id, FuelIntake.Core.Import.PaperImport import, CancellationToken ct = default) { imports[id] = Write(import); return Task.CompletedTask; }
        public string? ViewUrl(string id, string scanFile) => null;
        public string? ScanLocation(string id, string scanFile) => null;
        public Task FinishAsync(string id, string clientId, CancellationToken ct = default) { imports.TryRemove(id, out _); return Task.CompletedTask; }
        public Task<string?> DiscardAsync(string id, CancellationToken ct = default) { imports.TryRemove(id, out _); return Task.FromResult<string?>(null); }

        private static readonly System.Text.Json.JsonSerializerOptions Json = new() { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };
        private static string Write(FuelIntake.Core.Import.PaperImport i) => System.Text.Json.JsonSerializer.Serialize(i, Json);
        private static FuelIntake.Core.Import.PaperImport Read(string s) => System.Text.Json.JsonSerializer.Deserialize<FuelIntake.Core.Import.PaperImport>(s, Json)!;
    }

    private sealed class NoReader : FuelIntake.Core.Import.IScanReader
    {
        public string? Unavailable => "The browser preview can't read scans; the desktop app uses Windows' built-in text recognition.";
        public Task<IReadOnlyList<FuelIntake.Core.Import.OcrPage>> ReadAsync(IReadOnlyList<(string File, string Location)> scans,
            IProgress<string>? progress = null, CancellationToken ct = default) => throw new NotSupportedException(Unavailable);
    }

    private sealed class NoPicker : FuelIntake.Core.Import.IFilePicker
    {
        public bool CanPick => false;
        public Task<IReadOnlyList<string>> PickScansAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<string>>([]);
        public Task<IReadOnlyList<FuelIntake.Core.Documents.PickedFile>> PickPdfsAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<FuelIntake.Core.Documents.PickedFile>>([]);
    }

    private sealed class NoEmail : IEmailComposer
    {
        public Task<ComposeResult> ComposeAsync(FuelIntake.Core.Email.EmailDraft draft, string? attachmentLocation, EmailRoute route = EmailRoute.Auto, CancellationToken ct = default) =>
            throw new NotSupportedException("Email works in the desktop app.");
    }

    /// <summary>Preview: combining PDFs needs the desktop app.</summary>
    private sealed class NoMerger : FuelIntake.Core.Uploads.IPdfMerger
    {
        public Task<byte[]> MergeAsync(IReadOnlyList<FuelIntake.Core.Uploads.PdfPart> parts, CancellationToken ct = default) =>
            throw new NotSupportedException("Combining PDFs works in the desktop app.");
        public Task<byte[]> ComposeAsync(IReadOnlyList<byte[]> sources, IReadOnlyList<(int Source, int Page)> pages, CancellationToken ct = default) =>
            throw new NotSupportedException("Putting signed pages in works in the desktop app.");
        // a rough count is enough for the preview
        public Task<int> PageCountAsync(byte[] pdf, CancellationToken ct = default) =>
            Task.FromResult(System.Text.RegularExpressions.Regex.Matches(System.Text.Encoding.Latin1.GetString(pdf), @"/Type\s*/Page[^s]").Count);
    }

    /// <summary>Preview: pretends to make the upload folder (nothing is written).</summary>
    private sealed class NoUploadFolders : FuelIntake.Core.Uploads.IUploadFolders
    {
        private readonly HashSet<string> made = [];
        public Task<string> FillAsync(string folderName, IReadOnlyList<FuelIntake.Core.Uploads.UploadFile> files, CancellationToken ct = default)
        { made.Add(folderName); return Task.FromResult(@"C:\Users\you\Documents\" + folderName); }
        public Task<string?> FindAsync(string folderName, CancellationToken ct = default) =>
            Task.FromResult(made.Contains(folderName) ? @"C:\Users\you\Documents\" + folderName : null);
        public Task OpenAsync(string folderName, CancellationToken ct = default) => Task.CompletedTask;
        public Task DeleteAsync(string folderName, CancellationToken ct = default) { made.Remove(folderName); return Task.CompletedTask; }
        public Task<int> CleanUpOldAsync(DateOnly today, CancellationToken ct = default) => Task.FromResult(0);
    }

    private sealed class NoFiles : IFileOutput
    {
        public Task<string> SaveAsync(string clientId, string fileName, byte[] content, CancellationToken ct = default) => Task.FromResult(fileName);
        public Task OpenAsync(string location, CancellationToken ct = default) => Task.CompletedTask;
        public Task<string> LocateAsync(string clientId, string fileName, CancellationToken ct = default) => Task.FromResult(fileName);
        public Task DeleteAsync(string clientId, string fileName, CancellationToken ct = default) => Task.CompletedTask;
    }

    /// <summary>The preview keeps everything in memory; it shows the folder card but can't pick a folder.</summary>
    private sealed class PreviewDataFolder : IDataFolder
    {
        private const string Default = @"C:\Users\pexample\Documents\Client Files - Fuel 26-27";
        public DataFolderInfo Current => new(Default, Default, true, true, null);
        public bool CanPick => false;
        public Task<string?> PickAsync(CancellationToken ct = default) => Task.FromResult<string?>(null);
        public string? Problem(string path) => "The browser preview keeps data in memory.";
        public string? Warning(string path) => null;
        public Task UseAsync(string? path, bool copyLists, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class MemoryRecent : IRecentClients
    {
        private List<RecentClient> list = [];
        public Task<IReadOnlyList<RecentClient>> GetAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<RecentClient>>(list);
        public Task TouchAsync(ClientFolderInfo client, DateTimeOffset at, CancellationToken ct = default)
        { list = RecentClientList.Touch(list, client, at); return Task.CompletedTask; }
    }

    /// <summary>The browser preview can't render PDF pages: signed pages are placed by hand there.</summary>
    private sealed class NoPageImages : FuelIntake.Core.Import.IPdfPageImages
    {
        public bool Available => false;
        public Task<IReadOnlyList<FuelIntake.Core.Import.GrayImage>> RenderAsync(byte[] pdf, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<FuelIntake.Core.Import.GrayImage>>([]);
    }

    private sealed class NoPrintFiles : IPrintFiles
    {
        public Task OpenAsync(string fileName, byte[] pdf, CancellationToken ct = default) =>
            throw new NotSupportedException("Printing works in the desktop app.");
    }

    /// <summary>The browser preview has no Documents folder: nothing is copied anywhere.</summary>
    private sealed class NoClientFiles : FuelIntake.Core.Documents.IClientFilesFolders
    {
        private static FuelIntake.Core.Documents.ClientFolder Folder(string? first, string? last) =>
            new("(preview)", FuelIntake.Core.Documents.ClientFilesFolder.FolderName(first, last), [], []);
        public Task<FuelIntake.Core.Documents.ClientFolder?> FindAsync(string clientId, IReadOnlyCollection<string> clientFiles, CancellationToken ct = default) =>
            Task.FromResult<FuelIntake.Core.Documents.ClientFolder?>(null);
        public Task<FuelIntake.Core.Documents.ClientFolder> SyncAsync(string clientId, string? first, string? last, IReadOnlyList<(string Name, string Source)> files, CancellationToken ct = default) =>
            Task.FromResult(Folder(first, last));
        public Task<string> EnsureAsync(string clientId, string? first, string? last, CancellationToken ct = default) =>
            Task.FromResult(FuelIntake.Core.Documents.ClientFilesFolder.FolderName(first, last));
        public Task PutAsync(string clientId, string name, byte[] content, CancellationToken ct = default) => Task.CompletedTask;
        public Task<byte[]> ReadAsync(string clientId, string name, CancellationToken ct = default) => throw new NotSupportedException("Not in the browser preview.");
        public Task AcknowledgeAsync(string clientId, string name, CancellationToken ct = default) => Task.CompletedTask;
        public Task OpenAsync(string clientId, CancellationToken ct = default) => throw new NotSupportedException("Not in the browser preview.");
        public Task<int> CleanUpAsync(DateTimeOffset now, CancellationToken ct = default) => Task.FromResult(0);
    }

    private sealed class ConsoleLog : IAppLog
    {
        public void Write(string message, Exception? ex = null) => Console.WriteLine($"{message}: {ex}");
    }

    private sealed class FakeUser : ICurrentUser
    {
        public string DisplayName => "pexample";
        public string? Email => "pexample@example.org";
    }

    private sealed class FakeLists : IListSource
    {
        private List<StaffMember> staff =
        [
            new StaffMember("Pat Example", "PE", "8025550100", "pexample@example.org"),
            new StaffMember("Sam Placeholder", null, "8025550101", "splaceholder@example.org"),
        ];
        private List<Vendor>? vendors;
        private AgencySettings settings = new()
        {
            DefaultInvoiceEmail = "fuel@example.org", DefaultInvoicePhone = "8025550000",
            GrantSources = [new() { Name = "Crisis Fuel", Code = "PREVIEW-01", MaxPerAssist = 1000m, Notes = "Preview example" }, new() { Name = "Example Electric Fund", ForFuel = false, MaxPerAssist = 400m }],
        };

        public Task SaveStaffAsync(IEnumerable<StaffMember> s, CancellationToken ct = default) { staff = s.ToList(); return Task.CompletedTask; }
        public Task SaveVendorsAsync(IEnumerable<Vendor> v, CancellationToken ct = default) { vendors = v.ToList(); return Task.CompletedTask; }
        public Task SaveSettingsAsync(AgencySettings s, CancellationToken ct = default) { settings = s; return Task.CompletedTask; }
        private FuelIntake.Core.Compliance.ComplianceSettings compliance = FuelIntake.Core.Compliance.ComplianceSettings.Defaults();
        public Task<FuelIntake.Core.Compliance.ComplianceSettings> GetComplianceAsync(CancellationToken ct = default) => Task.FromResult(compliance);
        public Task SaveComplianceAsync(FuelIntake.Core.Compliance.ComplianceSettings c, CancellationToken ct = default) { compliance = c; return Task.CompletedTask; }

        public Task<StaffDirectory> GetStaffAsync(CancellationToken ct = default) => Task.FromResult(new StaffDirectory(staff));

        public Task<VendorDirectory> GetVendorsAsync(CancellationToken ct = default) =>
            Task.FromResult(new VendorDirectory(vendors ??= VendorCsv.BuiltIn().Vendors.ToList()));

        public Task<AgencySettings> GetSettingsAsync(CancellationToken ct = default) => Task.FromResult(settings);
    }

    private sealed class MemoryClientStore : IClientStore
    {
        private readonly ConcurrentDictionary<string, (string Json, DateTimeOffset Saved)> files = new();
        private readonly ConcurrentDictionary<string, DateTimeOffset> folders = new();

        public Task<IReadOnlyList<ClientFolderInfo>> ListClientsAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ClientFolderInfo>>(folders.OrderBy(f => f.Key)
                .Select(f => new ClientFolderInfo(f.Key, f.Key, files.TryGetValue(f.Key, out var x) ? x.Saved : f.Value, files.ContainsKey(f.Key)))
                .ToList());

        public Task<ClientFolderInfo> CreateClientAsync(string firstName, string lastName, CancellationToken ct = default)
        {
            var name = ClientFolders.FolderName(firstName, lastName);
            var when = folders.GetOrAdd(name, DateTimeOffset.Now);
            return Task.FromResult(new ClientFolderInfo(name, name, when, files.ContainsKey(name)));
        }

        public Task<IntakeRecord?> LoadAsync(string clientId, CancellationToken ct = default) =>
            Task.FromResult(files.TryGetValue(clientId, out var f) ? IntakeJson.Deserialize(f.Json) : null);

        public Task SaveAsync(string clientId, IntakeRecord record, CancellationToken ct = default)
        {
            files[clientId] = (IntakeJson.Serialize(record), DateTimeOffset.Now);
            return Task.CompletedTask;
        }

        public Task<DateTimeOffset?> GetLastSavedAsync(string clientId, CancellationToken ct = default) =>
            Task.FromResult<DateTimeOffset?>(files.TryGetValue(clientId, out var f) ? f.Saved : null);

        public Task<IReadOnlyList<string>> ListFilesAsync(string clientId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<string>>(files.ContainsKey(clientId) ? [ClientFolders.IntakeFileName] : []);

        public Task<ClientRenameResult> RenameClientAsync(string clientId, string newFolderName, IReadOnlyList<FileRename> files, CancellationToken ct = default)
        {
            if (clientId != newFolderName)
            {
                if (folders.ContainsKey(newFolderName)) throw new IOException($"There's already a folder named \"{newFolderName}\".");
                if (this.files.TryRemove(clientId, out var f)) this.files[newFolderName] = f;
                folders.TryRemove(clientId, out var when);
                folders[newFolderName] = when == default ? DateTimeOffset.Now : when;
            }
            return Task.FromResult(new ClientRenameResult(new ClientFolderInfo(newFolderName, newFolderName, DateTimeOffset.Now, true), [], []));
        }

        public Task DeleteClientAsync(string clientId, CancellationToken ct = default)
        {
            files.TryRemove(clientId, out _);
            folders.TryRemove(clientId, out _);
            return Task.CompletedTask;
        }
    }
}

/// <summary>The preview's DEV / PROD switch: flips in memory (the real app restarts).</summary>
internal sealed class PreviewDatabaseSwitch(DatabaseChoice current) : IDatabaseSwitch
{
    public DatabaseChoice Current { get; private set; } = current;
    public async Task SwitchAsync(DatabaseChoice to) { await Task.Delay(400); Current = to; }
}
