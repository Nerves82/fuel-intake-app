using FuelIntake.Core.Storage;

namespace FuelIntake.SqlStore;

/// <summary>
/// Files for database clients ("db:" ids): saved to blob storage through <see cref="DatabaseClientStore"/>, and opened
/// or attached from a temporary copy under <paramref name="cacheRoot"/> on this computer (one subfolder per case,
/// named by its id, never by the client's name). Every other id (paths: the settings folder, folder clients) goes
/// to <paramref name="local"/> unchanged.
/// <para>The temporary copies are only for opening and attaching: editing one doesn't change the stored file.
/// <see cref="ClearCache"/> removes them (the app calls it at start).</para>
/// </summary>
public sealed class DatabaseFileOutput(IFileOutput local, DatabaseClientStore store, string cacheRoot) : IFileOutput
{
    public async Task<string> SaveAsync(string clientId, string fileName, byte[] content, CancellationToken ct = default)
    {
        if (!DatabaseClientStore.IsDatabaseId(clientId)) return await local.SaveAsync(clientId, fileName, content, ct);
        var name = await store.SaveFileAsync(clientId, fileName, content, ct);
        return await WriteCopyAsync(clientId, name, content, ct);
    }

    public async Task DeleteAsync(string clientId, string fileName, CancellationToken ct = default)
    {
        if (!DatabaseClientStore.IsDatabaseId(clientId)) { await local.DeleteAsync(clientId, fileName, ct); return; }
        var name = Path.GetFileName(fileName);
        if (!await store.DeleteFileAsync(clientId, name, ct)) throw new FileNotFoundException($"{name} isn't one of this client's files.");
        // and the temporary copy on this computer, if there is one
        var copy = Path.Combine(CaseFolder(clientId), name);
        try { if (File.Exists(copy)) File.Delete(copy); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    public async Task<string> LocateAsync(string clientId, string fileName, CancellationToken ct = default)
    {
        if (!DatabaseClientStore.IsDatabaseId(clientId)) return await local.LocateAsync(clientId, fileName, ct);
        var name = Path.GetFileName(fileName);
        var bytes = await store.ReadFileAsync(clientId, name, ct)
                    ?? throw new FileNotFoundException($"{name} isn't one of this client's files.");
        return await WriteCopyAsync(clientId, name, bytes, ct);
    }

    public async Task OpenAsync(string location, CancellationToken ct = default)
    {
        if (!DatabaseClientStore.IsDatabaseId(location)) { await local.OpenAsync(location, ct); return; }
        // a database client's "folder": copy all its files to the temporary folder and show that
        var dir = CaseFolder(location);
        foreach (var name in await store.ListFilesAsync(location, ct))
            if (await store.ReadFileAsync(location, name, ct) is { } bytes)
                await WriteCopyAsync(location, name, bytes, ct);
        Directory.CreateDirectory(dir);
        await local.OpenAsync(dir, ct);
    }

    /// <summary>The temporary folder for a database client's files.</summary>
    public string CaseFolder(string clientId) => Path.Combine(cacheRoot, DatabaseClientStore.CaseIdOf(clientId).ToString("N"));

    private async Task<string> WriteCopyAsync(string clientId, string name, byte[] bytes, CancellationToken ct)
    {
        var dir = CaseFolder(clientId);
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, name);
        try
        {
            await File.WriteAllBytesAsync(path, bytes, ct);
            return path;
        }
        catch (IOException)
        {
            // the earlier copy is open in a PDF viewer: put this one beside it
            var stem = Path.GetFileNameWithoutExtension(name);
            for (var n = 2; ; n++)
            {
                var alt = Path.Combine(dir, $"{stem} ({n}){Path.GetExtension(name)}");
                if (File.Exists(alt)) continue;
                await File.WriteAllBytesAsync(alt, bytes, ct);
                return alt;
            }
        }
    }

    /// <summary>Removes the temporary copies (any still open in another app are left for next time).</summary>
    public static void ClearCache(string cacheRoot)
    {
        if (!Directory.Exists(cacheRoot)) return;
        foreach (var file in Directory.EnumerateFiles(cacheRoot, "*", SearchOption.AllDirectories))
        {
            try { File.Delete(file); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        foreach (var dir in Directory.EnumerateDirectories(cacheRoot))
        {
            try { Directory.Delete(dir, recursive: false); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
