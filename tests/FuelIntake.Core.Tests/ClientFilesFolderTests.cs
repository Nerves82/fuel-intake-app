using FuelIntake.Core.Documents;
using FuelIntake.Core.Uploads;
using Xunit;

namespace FuelIntake.Core.Tests;

public class ClientFilesFolderTests
{
    private static Dictionary<string, string> D(params (string Name, string Hash)[] items) => items.ToDictionary(i => i.Name, i => i.Hash);

    [Fact]
    public void FolderNames_AreLastFirst_AndSafe()
    {
        Assert.Equal("Sampleton, Testy", ClientFilesFolder.FolderName("Testy", "Sampleton"));
        Assert.Equal("Sampleton", ClientFilesFolder.FolderName(null, " Sampleton "));
        Assert.Equal("Client", ClientFilesFolder.FolderName(" ", null));
        Assert.Equal("O'Example-Demo, Pat", ClientFilesFolder.FolderName("Pat", "O'Example-Demo"));
        Assert.DoesNotContain('/', ClientFilesFolder.FolderName("Te/sty", "Sam:ple?ton"));
        Assert.Equal("Sampleton, Testy (2)", ClientFilesFolder.Candidate("Sampleton, Testy", 2));
    }

    [Fact]
    public void UploadFolder_IsInsideTheClientsFolder_AndOnlyThoseOrTheOldOnesCanBeDeleted()
    {
        var up = ClientFilesFolder.UploadFolder("Sampleton, Testy");
        Assert.Equal(Path.Combine("Fuel Intake Files", "Sampleton, Testy", "GoEngage upload"), up);
        Assert.True(GoEngageUploads.IsUploadFolder(up));
        Assert.True(GoEngageUploads.IsUploadFolder("GoEngage Uploads for Testy Sampleton"));      // older folders still cleaned up
        Assert.False(GoEngageUploads.IsUploadFolder(Path.Combine("Fuel Intake Files", "Sampleton, Testy")));
        Assert.False(GoEngageUploads.IsUploadFolder(Path.Combine("Fuel Intake Files", "..", "GoEngage upload")));
        Assert.False(GoEngageUploads.IsUploadFolder(Path.Combine("Other", "Sampleton, Testy", "GoEngage upload")));
        Assert.False(GoEngageUploads.IsUploadFolder("GoEngage Uploads for x" + Path.DirectorySeparatorChar + "y"));
    }

    [Fact]
    public void Plan_CopiesNewAndNewerOriginals_KeepsChangedCopies_OffersNewPdfs()
    {
        var client = D(("a.pdf", "A2"), ("b.pdf", "B"), ("c.pdf", "C"), ("d.pdf", "D2"));
        var local = D(("a.pdf", "A1"), ("b.pdf", "B"), ("d.pdf", "Dx"), ("old.pdf", "O"), ("craft.pdf", "P"));
        var manifest = D(("a.pdf", "A1"), ("b.pdf", "B"), ("d.pdf", "D1"), ("old.pdf", "O"));
        var plan = ClientFilesFolder.Plan(client, local, manifest);
        Assert.Equal("a.pdf|c.pdf", string.Join("|", plan.Write));     // a: untouched copy of an older original; c: missing
        Assert.Equal("old.pdf", Assert.Single(plan.RemoveStale));       // the app's copy of a file no longer the client's
        Assert.Equal("craft.pdf", Assert.Single(plan.New));             // saved there by another program
        Assert.Equal("d.pdf", Assert.Single(plan.Changed));             // someone changed the copy: kept
        Assert.Equal("A2", plan.Manifest["a.pdf"]);
        Assert.Equal("D1", plan.Manifest["d.pdf"]);                     // still what the app copied
        Assert.False(plan.Manifest.ContainsKey("craft.pdf"));
        Assert.False(plan.Manifest.ContainsKey("old.pdf"));
    }

    [Fact]
    public void Plan_NamesCompareWithoutCase()
    {
        var plan = ClientFilesFolder.Plan(D(("Pay Stub.pdf", "H")), D(("pay stub.PDF", "H")), D());
        Assert.Empty(plan.Write); Assert.Empty(plan.New); Assert.Empty(plan.Changed);
    }

    [Fact]
    public void Unsaved_IsAnythingThatIsntAnUntouchedCopy()
    {
        Assert.Equal("craft.pdf|d.pdf", string.Join("|", ClientFilesFolder.Unsaved(D(("b.pdf", "B"), ("d.pdf", "Dx"), ("craft.pdf", "P")), D(("b.pdf", "B"), ("d.pdf", "D1")))));
    }

    [Fact]
    public void CleanUp_AfterThreeDaysUnused()
    {
        var opened = new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);
        Assert.False(ClientFilesFolder.DueForCleanUp(opened, opened.AddDays(2.9)));
        Assert.True(ClientFilesFolder.DueForCleanUp(opened, opened.AddDays(3)));
    }
}

/// <summary>The real folder handling, on a temporary folder (no client data: made-up bytes).</summary>
public sealed class FileSystemClientFilesFoldersTests : IDisposable
{
    private readonly string temp = Path.Combine(Path.GetTempPath(), "fi-files-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly List<string> shown = [];
    private int pins;

    private string Root => Path.Combine(temp, "Documents", ClientFilesFolder.RootName);
    private FileSystemClientFilesFolders Make() => new(Root, shown.Add, _ => { pins++; return Task.CompletedTask; });

    private string Source(string name, string text)
    {
        var dir = Path.Combine(temp, "store"); Directory.CreateDirectory(dir);
        var p = Path.Combine(dir, name); File.WriteAllText(p, "%PDF-1.4 " + text); return p;
    }

    public void Dispose() { if (Directory.Exists(temp)) Directory.Delete(temp, true); }

    [Fact]
    public async Task Sync_CopiesThePdfs_FindsNewOnes_AndAddingBackSettlesThem()
    {
        var f = Make();
        var folder = await f.SyncAsync("db:case-1", "Testy", "Sampleton", [("a.pdf", Source("a.pdf", "one")), ("intake.json", Source("intake.json", "{}"))]);
        Assert.Equal(Path.Combine(Root, "Sampleton, Testy"), folder.Path);
        Assert.True(File.Exists(Path.Combine(folder.Path, "a.pdf")));
        Assert.False(File.Exists(Path.Combine(folder.Path, "intake.json")));   // PDFs only
        Assert.Equal(1, pins);

        File.WriteAllText(Path.Combine(folder.Path, "craft.pdf"), "%PDF-1.4 made in another program");
        var found = await f.FindAsync("db:case-1", ["a.pdf"]);
        Assert.Equal("craft.pdf", Assert.Single(found!.New));

        // added to the client's files: the app puts its copy, and it's no longer "new"
        await f.PutAsync("db:case-1", "craft.pdf", await f.ReadAsync("db:case-1", "craft.pdf"));
        Assert.Empty((await f.FindAsync("db:case-1", ["a.pdf", "craft.pdf"]))!.Unsaved);
    }

    [Fact]
    public async Task AChangedCopy_IsKept_UntilAddedAsANewFile_ThenTheOriginalComesBack()
    {
        var f = Make();
        var folder = await f.SyncAsync("db:case-1", "Testy", "Sampleton", [("a.pdf", Source("a.pdf", "original"))]);
        var copy = Path.Combine(folder.Path, "a.pdf");
        File.WriteAllText(copy, "%PDF-1.4 signed in PDFCraft");

        var again = await f.SyncAsync("db:case-1", "Testy", "Sampleton", [("a.pdf", Source("a.pdf", "original"))]);
        Assert.Equal("a.pdf", Assert.Single(again.Changed));
        Assert.Contains("signed", File.ReadAllText(copy));               // not overwritten

        // staff add it as "a (2).pdf": the original's copy comes back next time
        await f.AcknowledgeAsync("db:case-1", "a.pdf");
        await f.PutAsync("db:case-1", "a (2).pdf", File.ReadAllBytes(copy));
        var settled = await f.SyncAsync("db:case-1", "Testy", "Sampleton", [("a.pdf", Source("a.pdf", "original")), ("a (2).pdf", copy)]);
        Assert.Empty(settled.Unsaved);
        Assert.Contains("original", File.ReadAllText(copy));
    }

    [Fact]
    public async Task DeletedOriginals_LoseTheirCopies_ButOtherFilesStay()
    {
        var f = Make();
        var folder = await f.SyncAsync("db:case-1", "Testy", "Sampleton", [("a.pdf", Source("a.pdf", "1")), ("b.pdf", Source("b.pdf", "2"))]);
        File.WriteAllText(Path.Combine(folder.Path, "notes.pdf"), "%PDF-1.4 mine");
        await f.SyncAsync("db:case-1", "Testy", "Sampleton", [("a.pdf", Source("a.pdf", "1"))]);
        Assert.False(File.Exists(Path.Combine(folder.Path, "b.pdf")));
        Assert.True(File.Exists(Path.Combine(folder.Path, "notes.pdf")));
    }

    [Fact]
    public async Task SameNames_GetTheirOwnFolders_AndARenameMovesTheFolder()
    {
        var f = Make();
        var one = await f.SyncAsync("db:case-1", "Testy", "Sampleton", []);
        var two = await f.SyncAsync("db:case-2", "Testy", "Sampleton", []);
        Assert.Equal("Sampleton, Testy", one.Name);
        Assert.Equal("Sampleton, Testy (2)", two.Name);
        Assert.Equal("Sampleton, Testy", await f.EnsureAsync("db:case-1", "Testy", "Sampleton"));

        var renamed = await f.SyncAsync("db:case-1", "Testy", "Demo", []);
        Assert.Equal("Demo, Testy", renamed.Name);
        Assert.False(Directory.Exists(one.Path));
    }

    [Fact]
    public async Task CleanUp_ClearsUnusedFolders_ButKeepsOnesWithUnsavedPdfs()
    {
        var f = Make();
        var quiet = await f.SyncAsync("db:case-1", "Testy", "Sampleton", [("a.pdf", Source("a.pdf", "1"))]);
        var busy = await f.SyncAsync("db:case-2", "Demo", "Example", [("a.pdf", Source("a.pdf", "1"))]);
        File.WriteAllText(Path.Combine(busy.Path, "craft.pdf"), "%PDF-1.4 not added yet");
        Directory.CreateDirectory(Path.Combine(quiet.Path, ClientFilesFolder.UploadSubfolder));

        Assert.Equal(0, await f.CleanUpAsync(DateTimeOffset.Now.AddDays(1)));
        Assert.Equal(1, await f.CleanUpAsync(DateTimeOffset.Now.AddDays(4)));
        Assert.False(Directory.Exists(quiet.Path));
        Assert.True(File.Exists(Path.Combine(busy.Path, "craft.pdf")));
    }

    [Fact]
    public async Task FoldersTheAppDidntMake_AreNeverTouched()
    {
        var mine = Path.Combine(Root, "Sampleton, Testy");
        Directory.CreateDirectory(mine);
        File.WriteAllText(Path.Combine(mine, "keep.pdf"), "%PDF-1.4 someone's own");
        var f = Make();
        var folder = await f.SyncAsync("db:case-1", "Testy", "Sampleton", []);
        Assert.Equal("Sampleton, Testy (2)", folder.Name);
        Assert.Equal(1, await f.CleanUpAsync(DateTimeOffset.Now.AddDays(10)));   // only the app's own folder goes
        Assert.True(File.Exists(Path.Combine(mine, "keep.pdf")));
        Assert.Null(await f.FindAsync("db:case-9", []));
        await f.PutAsync("db:case-9", "x.pdf", [1]);                     // no folder for that client: nothing made
        Assert.Single(Directory.GetDirectories(Root));
    }
}
