using System.Security.Cryptography;
using FuelIntake.Core.Storage;

namespace FuelIntake.SqlStore.Tests;

/// <summary>The one-click DEV / PROD switch (Settings → Database) and the built-in DEV database it uses.</summary>
public sealed class DatabaseSwitchTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "fuelintake-switch-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(folder, true); } catch (DirectoryNotFoundException) { }
    }

    [Fact]
    public void Dev_is_built_in_like_prod()
    {
        var dev = SqlExperimentSettings.Parse("""{ "use": "DEV" }""", folder);
        Assert.Equal(DatabaseKind.Dev, dev.Kind);
        Assert.True(dev.IsBuiltIn);
        Assert.True(dev.ApplySchema);           // DEV keeps its tables up to date by itself
        Assert.True(dev.ClientsWithoutFolders); // client list and files like PROD
        Assert.True(dev.ListsFromDatabase);
        Assert.Contains("nekca-client-server.database.windows.net", dev.ConnectionString);
        Assert.Contains("Database=nekca_client;", dev.ConnectionString);
        Assert.Contains("Active Directory Interactive", dev.ConnectionString);
        Assert.DoesNotContain("Password", dev.ConnectionString, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("prod", dev.ConnectionString, StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith(folder, dev.SsnKeyFile);
        Assert.StartsWith(folder, dev.FilesFolder);

        // needs this computer's folder, and nothing else may be set alongside it
        Assert.Throws<InvalidOperationException>(() => SqlExperimentSettings.Parse("""{ "use": "DEV" }"""));
        Assert.Throws<InvalidOperationException>(() => SqlExperimentSettings.Parse("""{ "use": "DEV", "connectionString": "Server=x" }""", folder));
        Assert.Throws<InvalidOperationException>(() => SqlExperimentSettings.Parse("""{ "use": "TEST" }""", folder));
        // a hand-written file can't borrow DEV's on-this-computer key or files
        Assert.Throws<InvalidOperationException>(() => SqlExperimentSettings.Parse("""{ "connectionString": "Server=x", "ssnKey": "AAAA", "filesFolder": "C:\\x" }"""));
    }

    [Fact]
    public void The_switch_writes_the_choice_and_keeps_a_hand_written_file()
    {
        var path = Path.Combine(folder, SqlExperimentSettings.FileName);
        Directory.CreateDirectory(folder);
        const string handWritten = """{ "connectionString": "Server=x", "ssnKey": "AAAA", "database": "DEV" }""";
        File.WriteAllText(path, handWritten);

        SqlExperimentSettings.WriteSwitch(path, DatabaseKind.Prod);
        Assert.Equal(DatabaseKind.Prod, SqlExperimentSettings.TryLoad(path, folder)!.Kind);
        Assert.Equal(handWritten, File.ReadAllText(Path.Combine(folder, "sql-experiment.before-switch.json")));

        SqlExperimentSettings.WriteSwitch(path, DatabaseKind.Dev);
        var dev = SqlExperimentSettings.TryLoad(path, folder)!;
        Assert.Equal(DatabaseKind.Dev, dev.Kind);
        Assert.True(dev.IsBuiltIn);
        // switching back and forth never overwrites the kept copy
        Assert.Equal(handWritten, File.ReadAllText(Path.Combine(folder, "sql-experiment.before-switch.json")));

        Assert.True(SqlExperimentSettings.IsSwitchFile(SqlExperimentSettings.SwitchFile(DatabaseKind.Prod)));
        Assert.True(SqlExperimentSettings.IsSwitchFile(SqlExperimentSettings.SwitchFile(DatabaseKind.Dev)));
        Assert.False(SqlExperimentSettings.IsSwitchFile(handWritten));
        Assert.False(SqlExperimentSettings.IsSwitchFile("not json"));
    }

    [Fact]
    public async Task Dev_makes_its_test_ssn_key_once_and_keeps_it()
    {
        var dev = SqlExperimentSettings.Development(folder);
        Assert.False(File.Exists(dev.SsnKeyFile));
        var first = await dev.SsnProtectorAsync();
        Assert.True(File.Exists(dev.SsnKeyFile));
        var cipher = first.Protect("000-12-3456");
        // the next start reads the same key
        var again = await SqlExperimentSettings.Development(folder).SsnProtectorAsync();
        Assert.Equal("000-12-3456", again.Unprotect(cipher));

        // a test SSN saved with another key (another computer, an older DEV setup) reads as blank instead of failing
        var other = new AesGcmSsnProtector(RandomNumberGenerator.GetBytes(32)).Protect("000-98-7654");
        Assert.Equal("", again.Unprotect(other));

        File.WriteAllText(dev.SsnKeyFile!, "not a key");
        await Assert.ThrowsAsync<InvalidOperationException>(() => SqlExperimentSettings.Development(folder).SsnProtectorAsync());
    }

    [Fact]
    public async Task Dev_keeps_files_in_a_folder_on_this_computer()
    {
        var files = await SqlExperimentSettings.Development(folder).FilesAsync();
        var blobs = Assert.IsType<FolderBlobFiles>(files);
        var name = $"{Guid.NewGuid()}/{Guid.NewGuid()}";
        await blobs.UploadAsync(name, [1, 2, 3], "application/pdf");
        Assert.Equal([1, 2, 3], await blobs.DownloadAsync(name));
        Assert.StartsWith(Path.Combine(folder, "dev-files"), Directory.GetFiles(blobs.Root, "*", SearchOption.AllDirectories).Single());
        await Assert.ThrowsAsync<ArgumentException>(() => blobs.UploadAsync("../outside", [1], "application/pdf"));
        await Assert.ThrowsAsync<ArgumentException>(() => blobs.DownloadAsync("a//b"));
    }

    [Fact]
    public void Switching_says_what_happens()
    {
        Assert.Contains("test clients only", IDatabaseSwitch.Explain(DatabaseChoice.Dev));
        Assert.Contains("real clients", IDatabaseSwitch.Explain(DatabaseChoice.Prod));
    }
}
