using FuelIntake.Core.Storage;

namespace FuelIntake.Core.Tests;

public class ClientStorageTests
{
    [Fact]
    public void Database_client_ids_are_told_apart_from_folder_paths()
    {
        Assert.True(ClientStorage.IsDatabaseClient("db:3f2504e0-4f89-11d3-9a0c-0305e82c3301"));
        Assert.False(ClientStorage.IsDatabaseClient(@"C:\Users\pexample\Documents\Client Files\_TEST Sampleton, Testy"));
        Assert.False(ClientStorage.IsDatabaseClient("_TEST Sampleton, Testy"));
        Assert.False(ClientStorage.IsDatabaseClient("DB:not-a-prefix-match"));
    }

    [Fact]
    public void Import_report_defaults_keep_older_callers_working()
    {
        var r = new ImportReport(true, 3, 1, 1, 0, 1, ["staff"], [], []);
        Assert.False(r.CopiesFiles);
        Assert.Equal(0, r.FilesCopied);
    }
}
