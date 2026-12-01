using System.Collections.Concurrent;
using FuelIntake.Core.Hosting;
using FuelIntake.Core.Model;
using FuelIntake.Core.Storage;

namespace FuelIntake.SqlStore.Tests;

/// <summary>Obviously fake test data. Never use real client details in tests.</summary>
internal static class Fake
{
    public static readonly byte[] Key = Enumerable.Range(1, 32).Select(i => (byte)i).ToArray();
    public static ISsnProtector Ssns() => new AesGcmSsnProtector(Key);

    public static IntakeRecord Family()
    {
        var r = new IntakeRecord { IsTestData = true };
        r.Staff.AppDate = new DateOnly(2026, 11, 16);
        r.Staff.StaffName = "Pat Example";
        r.Staff.CaseNumber = "TEST-0001";
        r.Client.FirstName = "Testy";
        r.Client.LastName = "Sampleton";
        r.Client.DateOfBirth = new DateOnly(1980, 11, 17);
        r.Client.AddressPhysical = "1 Example Rd";
        r.Client.City = "St. Johnsbury";
        r.Client.Zip = "05819";
        r.Client.Phone = "8025550199";
        r.Household =
        [
            new() { Ssn = "000123456", IncomePerMonth = 1200m, IncomeSource = "Employment" },
            new() { FirstName = "Demo", LastName = "Sampleton", DateOfBirth = new DateOnly(1982, 1, 1), Ssn = "000-65-4321" },
            new() { FirstName = "Kid", LastName = "Sampleton", DateOfBirth = new DateOnly(2018, 5, 5) },
        ];
        r.IncomeExpenses.Income["Earned"] = 1800m;
        r.Application.CrisisType = "Low on Fuel";
        r.Notes.Add(new StaffNote { At = new DateTimeOffset(2026, 11, 16, 9, 0, 0, TimeSpan.Zero), By = new("Pat Example", null), Text = "Called back." });
        return r;
    }
}

internal sealed class FakeUser : ICurrentUser
{
    public string DisplayName => "Pat Example";
    public string? Email => "pexample@example.org";
}

/// <summary>Client folders in memory, like the browser preview's store. Ids are folder names.</summary>
internal sealed class MemoryFolders : IClientStore
{
    public readonly ConcurrentDictionary<string, string> Files = new();   // folder -> intake.json text
    public readonly ConcurrentDictionary<string, DateTimeOffset> Folders = new();

    public Task<IReadOnlyList<ClientFolderInfo>> ListClientsAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<ClientFolderInfo>>(Folders.OrderBy(f => f.Key)
            .Select(f => new ClientFolderInfo(f.Key, f.Key, f.Value, Files.ContainsKey(f.Key))).ToList());

    public Task<ClientFolderInfo> CreateClientAsync(string firstName, string lastName, CancellationToken ct = default)
    {
        var name = ClientFolders.FolderName(firstName, lastName);
        var when = Folders.GetOrAdd(name, DateTimeOffset.Now);
        return Task.FromResult(new ClientFolderInfo(name, name, when, Files.ContainsKey(name)));
    }

    public Task<IntakeRecord?> LoadAsync(string clientId, CancellationToken ct = default) =>
        Task.FromResult(Files.TryGetValue(clientId, out var f) ? IntakeJson.Deserialize(f) : null);

    public Task SaveAsync(string clientId, IntakeRecord record, CancellationToken ct = default)
    {
        Files[clientId] = IntakeJson.Serialize(record);
        Folders[clientId] = DateTimeOffset.Now;
        return Task.CompletedTask;
    }

    public Task<DateTimeOffset?> GetLastSavedAsync(string clientId, CancellationToken ct = default) =>
        Task.FromResult<DateTimeOffset?>(Files.ContainsKey(clientId) ? Folders[clientId] : null);

    /// <summary>Other files in a folder (PDFs, scans): folder -> name -> bytes. A name ending "\" is a subfolder.</summary>
    public readonly ConcurrentDictionary<string, ConcurrentDictionary<string, byte[]>> Other = new();

    public void AddFile(string folder, string name, byte[] content)
    {
        Folders.TryAdd(folder, DateTimeOffset.Now);
        Other.GetOrAdd(folder, _ => new())[name] = content;
    }

    public Task<byte[]> ReadFileAsync(string folder, string name, CancellationToken ct = default) => Task.FromResult(Other[folder][name]);

    public Task<IReadOnlyList<string>> ListFilesAsync(string clientId, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<string>>((Files.ContainsKey(clientId) ? [ClientFolders.IntakeFileName] : Array.Empty<string>())
            .Concat(Other.TryGetValue(clientId, out var o) ? o.Keys : []).ToList());

    public Task<ClientRenameResult> RenameClientAsync(string clientId, string newFolderName, IReadOnlyList<FileRename> files, CancellationToken ct = default)
    {
        if (Files.TryRemove(clientId, out var f)) Files[newFolderName] = f;
        Folders.TryRemove(clientId, out var when);
        Folders[newFolderName] = when;
        return Task.FromResult(new ClientRenameResult(new ClientFolderInfo(newFolderName, newFolderName, when, true), [], []));
    }

    public Task DeleteClientAsync(string clientId, CancellationToken ct = default)
    {
        Files.TryRemove(clientId, out _);
        Folders.TryRemove(clientId, out _);
        return Task.CompletedTask;
    }
}
