using System.Security.Cryptography;
using System.Text.Json;

namespace FuelIntake.Core.Documents;

/// <summary>
/// Clients' files folders (see <see cref="ClientFilesFolder"/>). Each client folder
/// holds a hidden manifest (which client, when it was last opened, a hash of each copy the app put there). The app
/// only ever changes or deletes folders with that manifest, and inside them only its own untouched copies: a PDF
/// someone saved or changed there is kept until it's been added to the client's files.
/// </summary>
/// <para>The host supplies the folder (desktop: Documents\Fuel Intake Files), how to show a folder, the Quick Access
/// pin and the log; everything else is plain file handling.</para>
public sealed class FileSystemClientFilesFolders(string root, Action<string> showFolder, Func<string, Task>? pinOnce = null,
    Action<string, Exception?>? log = null) : IClientFilesFolders
{
    private const string ManifestName = ".fuelintake-client.json";

    private string Root { get; } = root;

    private void Log(string message, Exception? ex = null) => log?.Invoke(message, ex);

    private sealed class Manifest
    {
        public string ClientId { get; set; } = "";
        public DateTimeOffset LastOpened { get; set; }
        public Dictionary<string, string> Copied { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    // ---- the interface

    public Task<ClientFolder?> FindAsync(string clientId, IReadOnlyCollection<string> clientFiles, CancellationToken ct = default)
    {
        if (DirOf(clientId) is not { } dir || Read(dir) is not { } m) return Task.FromResult<ClientFolder?>(null);
        return Task.FromResult<ClientFolder?>(StateOf(dir, m, clientFiles));
    }

    public async Task<ClientFolder> SyncAsync(string clientId, string? first, string? last, IReadOnlyList<(string Name, string Source)> files, CancellationToken ct = default)
    {
        var name = await EnsureAsync(clientId, first, last, ct);
        var dir = Path.Combine(Root, name);
        var m = Read(dir) ?? new Manifest { ClientId = clientId };

        var sources = new Dictionary<string, (string Hash, string Source)>(StringComparer.OrdinalIgnoreCase);
        foreach (var (fileName, source) in files)
        {
            var safe = Path.GetFileName(fileName);
            if (!safe.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) || !File.Exists(source)) continue;
            sources[safe] = (HashFile(source), source);
        }
        var plan = ClientFilesFolder.Plan(sources.ToDictionary(kv => kv.Key, kv => kv.Value.Hash), LocalPdfs(dir), m.Copied);
        var copied = new Dictionary<string, string>(plan.Manifest, StringComparer.OrdinalIgnoreCase);
        foreach (var fileName in plan.Write)
        {
            ct.ThrowIfCancellationRequested();
            var target = Path.Combine(dir, fileName);
            try
            {
                if (File.Exists(target)) File.SetAttributes(target, FileAttributes.Normal);
                File.Copy(sources[fileName].Source, target, overwrite: true);
                File.SetAttributes(target, FileAttributes.Normal);   // no read-only flag carried over
            }
            catch (IOException ex)
            {
                // open in another program: leave the old copy, try again next time
                Log("Couldn't refresh a copy in a client's files folder.", ex);
                if (m.Copied.TryGetValue(fileName, out var was)) copied[fileName] = was; else copied.Remove(fileName);
            }
        }
        foreach (var fileName in plan.RemoveStale)
        {
            try
            {
                var path = Path.Combine(dir, fileName);
                File.SetAttributes(path, FileAttributes.Normal);
                File.Delete(path);
            }
            catch (IOException ex) { Log("Couldn't remove an old copy from a client's files folder.", ex); }
        }
        m.Copied = copied;
        m.LastOpened = DateTimeOffset.Now;
        Write(dir, m);
        if (pinOnce is not null)
        {
            try { await pinOnce(Root); }
            catch (Exception ex) { Log("Couldn't pin the client files folder.", ex); }
        }
        return new ClientFolder(dir, name, plan.New, plan.Changed);
    }

    public Task<string> EnsureAsync(string clientId, string? first, string? last, CancellationToken ct = default)
    {
        var wanted = ClientFilesFolder.FolderName(first, last);
        if (DirOf(clientId) is { } existing)
        {
            var current = Path.GetFileName(existing);
            // the client was renamed: move the folder to the new name when it's free
            if (!IsNameFor(current, wanted) && FreeName(wanted) is { } free)
            {
                try
                {
                    Directory.Move(existing, Path.Combine(Root, free));
                    return Task.FromResult(free);
                }
                catch (IOException ex) { Log("Couldn't rename a client's files folder (a file in it may be open).", ex); }
            }
            return Task.FromResult(current);
        }
        Directory.CreateDirectory(Root);
        var name = FreeName(wanted) ?? throw new IOException("Couldn't find a free folder name in Documents\\" + ClientFilesFolder.RootName + ".");
        var dir = Path.Combine(Root, name);
        Directory.CreateDirectory(dir);
        Write(dir, new Manifest { ClientId = clientId, LastOpened = DateTimeOffset.Now });
        return Task.FromResult(name);
    }

    public Task PutAsync(string clientId, string name, byte[] content, CancellationToken ct = default)
    {
        if (DirOf(clientId) is not { } dir || Read(dir) is not { } m) return Task.CompletedTask; // no folder: nothing to keep up to date
        var safe = Path.GetFileName(name);
        var target = Path.Combine(dir, safe);
        var hash = Hash(content);
        try
        {
            if (File.Exists(target))
            {
                var here = HashFile(target);
                var untouched = m.Copied.TryGetValue(safe, out var was) && Same(was, here);
                if (!untouched && !Same(here, hash)) return Task.CompletedTask;   // someone changed that copy: leave it
                File.SetAttributes(target, FileAttributes.Normal);
            }
            File.WriteAllBytes(target, content);
            m.Copied[safe] = hash;
            Write(dir, m);
        }
        catch (IOException ex) { Log("Couldn't put a copy in a client's files folder.", ex); }
        return Task.CompletedTask;
    }

    public Task<byte[]> ReadAsync(string clientId, string name, CancellationToken ct = default)
    {
        var dir = DirOf(clientId) ?? throw new DirectoryNotFoundException("This client's files folder isn't there any more.");
        return File.ReadAllBytesAsync(Path.Combine(dir, Path.GetFileName(name)), ct);
    }

    public Task AcknowledgeAsync(string clientId, string name, CancellationToken ct = default)
    {
        if (DirOf(clientId) is { } dir && Read(dir) is { } m)
        {
            var path = Path.Combine(dir, Path.GetFileName(name));
            if (File.Exists(path)) { m.Copied[Path.GetFileName(name)] = HashFile(path); Write(dir, m); }
        }
        return Task.CompletedTask;
    }

    public Task OpenAsync(string clientId, CancellationToken ct = default)
    {
        var dir = DirOf(clientId) ?? throw new DirectoryNotFoundException("This client's files folder isn't there any more.");
        if (Read(dir) is { } m) { m.LastOpened = DateTimeOffset.Now; Write(dir, m); }
        showFolder(dir);
        return Task.CompletedTask;
    }

    public Task<int> CleanUpAsync(DateTimeOffset now, CancellationToken ct = default)
    {
        var removed = 0;
        if (!Directory.Exists(Root)) return Task.FromResult(0);
        foreach (var dir in Directory.GetDirectories(Root))
        {
            try
            {
                if (Read(dir) is not { } m || !ClientFilesFolder.DueForCleanUp(m.LastOpened, now)) continue;
                if (ClientFilesFolder.Unsaved(LocalPdfs(dir), m.Copied).Count > 0) continue; // a PDF not added yet: keep
                // permanently (not the Recycle Bin): copies, and they hold client details
                foreach (var f in Directory.GetFiles(dir, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
                Directory.Delete(dir, recursive: true);
                removed++;
            }
            catch (Exception ex) { Log("Couldn't clear an unused client files folder.", ex); }
        }
        return Task.FromResult(removed);
    }

    // ---- helpers

    private string? DirOf(string clientId)
    {
        if (!Directory.Exists(Root)) return null;
        foreach (var dir in Directory.GetDirectories(Root))
            if (Read(dir) is { } m && string.Equals(m.ClientId, clientId, StringComparison.Ordinal)) return dir;
        return null;
    }

    private static bool IsNameFor(string current, string wanted) =>
        current == wanted || (current.StartsWith(wanted + " (", StringComparison.Ordinal) && current.EndsWith(')'));

    private string? FreeName(string wanted)
    {
        for (var n = 1; n < 100; n++)
        {
            var candidate = ClientFilesFolder.Candidate(wanted, n);
            if (!Directory.Exists(Path.Combine(Root, candidate))) return candidate;
        }
        return null;
    }

    private static ClientFolder StateOf(string dir, Manifest m, IReadOnlyCollection<string> clientFiles)
    {
        var names = new HashSet<string>(clientFiles, StringComparer.OrdinalIgnoreCase);
        var unsaved = ClientFilesFolder.Unsaved(LocalPdfs(dir), m.Copied);
        return new ClientFolder(dir, Path.GetFileName(dir), unsaved.Where(n => !names.Contains(n)).ToList(), unsaved.Where(names.Contains).ToList());
    }

    private static Dictionary<string, string> LocalPdfs(string dir) =>
        Directory.GetFiles(dir, "*.pdf").ToDictionary(p => Path.GetFileName(p), HashFile, StringComparer.OrdinalIgnoreCase);

    private static Manifest? Read(string dir)
    {
        try
        {
            var path = Path.Combine(dir, ManifestName);
            if (!File.Exists(path)) return null;
            var m = JsonSerializer.Deserialize<Manifest>(File.ReadAllText(path));
            if (m is null || m.ClientId.Length == 0) return null;
            m.Copied = new Dictionary<string, string>(m.Copied ?? [], StringComparer.OrdinalIgnoreCase);
            return m;
        }
        catch (Exception) { return null; }
    }

    private static void Write(string dir, Manifest m)
    {
        var path = Path.Combine(dir, ManifestName);
        // Windows won't overwrite a hidden file: unhide, write, hide again
        if (File.Exists(path)) File.SetAttributes(path, FileAttributes.Normal);
        File.WriteAllText(path, JsonSerializer.Serialize(m));
        File.SetAttributes(path, FileAttributes.Hidden);
    }

    private static string Hash(byte[] content) => Convert.ToHexString(SHA256.HashData(content));

    private static string HashFile(string path)
    {
        using var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Convert.ToHexString(SHA256.HashData(s));
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
