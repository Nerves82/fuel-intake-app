using FuelIntake.Core.Documents;
using FuelIntake.Core.Storage;

namespace FuelIntake.UI.Services;

/// <summary>
/// The open client's files folder in Documents (<see cref="ClientFilesFolder"/>): copies of their PDFs where every
/// file picker can reach them, PDFs saved there taken back into the client's files, and the GoEngage upload subfolder.
/// </summary>
public sealed class ClientFiles(IntakeSession session, IFileOutput output, IClientFilesFolders folders)
{
    private string Id => session.Folder?.Id ?? throw new InvalidOperationException("No client is open.");

    private async Task<IReadOnlyList<string>> PdfsAsync() =>
        (await session.ClientFilesAsync()).Where(f => f.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)).ToList();

    /// <summary>Brings the folder up to date with the client's PDFs (making it if needed).</summary>
    public async Task<ClientFolder> SyncAsync()
    {
        var files = new List<(string, string)>();
        foreach (var name in await PdfsAsync())
            files.Add((name, await output.LocateAsync(Id, name))); // a database client's file is fetched first
        var c = session.Record!.Client;
        return await folders.SyncAsync(Id, c.FirstName, c.LastName, files);
    }

    /// <summary>Brings the folder up to date and shows it in File Explorer.</summary>
    public async Task<ClientFolder> OpenAsync()
    {
        var folder = await SyncAsync();
        await folders.OpenAsync(Id);
        return folder;
    }

    /// <summary>Where a file's copy is in the folder (brought up to date first), to paste into a file picker.</summary>
    public async Task<string> PathOfAsync(string name) => Path.Combine((await SyncAsync()).Path, name);

    /// <summary>The folder with what's new or changed in it, when there is one (nothing is copied or made).</summary>
    public async Task<ClientFolder?> CheckAsync() => session.Folder is null ? null : await folders.FindAsync(Id, await PdfsAsync());

    /// <summary>
    /// Adds a PDF from the folder to the client's files. A changed copy of one of their files is added as a new file
    /// ("name (2).pdf"), never over the original. Returns the name it was saved under.
    /// </summary>
    public async Task<string> AddToClientAsync(string name)
    {
        var bytes = await folders.ReadAsync(Id, name);
        if (bytes.Length > ClientDocuments.MaxBytes) throw new InvalidOperationException($"{name} is bigger than {ClientDocuments.MaxBytes / 1024 / 1024} MB.");
        if (!ClientDocuments.IsPdf(bytes)) throw new InvalidOperationException($"{name} isn't a PDF.");
        var saveAs = ClientDocuments.UniqueName(name, await session.ClientFilesAsync());
        await output.SaveAsync(Id, saveAs, bytes);
        if (!string.Equals(saveAs, name, StringComparison.OrdinalIgnoreCase))
            await folders.AcknowledgeAsync(Id, name); // the original's copy can come back on the next refresh
        await folders.PutAsync(Id, saveAs, bytes);
        return saveAs;
    }

    /// <summary>A file was saved or added in the app: its copy goes in the folder too, if there is one.</summary>
    public async Task SavedAsync(string name, byte[] content)
    {
        if (session.Folder is null) return;
        try { await folders.PutAsync(Id, name, content); }
        catch (Exception) { /* the folder is a convenience: never fail a save over it */ }
    }

    /// <summary>The GoEngage upload subfolder's name relative to Documents (made when <paramref name="create"/>), or null.</summary>
    public async Task<string?> UploadFolderAsync(bool create)
    {
        if (session.Folder is null) return null;
        if (create)
        {
            var c = session.Record!.Client;
            return ClientFilesFolder.UploadFolder(await folders.EnsureAsync(Id, c.FirstName, c.LastName));
        }
        return await folders.FindAsync(Id, []) is { } f ? ClientFilesFolder.UploadFolder(f.Name) : null;
    }
}
