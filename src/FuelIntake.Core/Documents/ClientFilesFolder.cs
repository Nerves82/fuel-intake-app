namespace FuelIntake.Core.Documents;

/// <summary>
/// A client's files folder: <c>Documents\Fuel Intake Files\Sampleton, Testy</c>, copies of the client's PDFs where every
/// file picker can reach them (GoEngage, PDFCraft, state sites), with the GoEngage upload packets in a subfolder.
/// <para>
/// The client's own files (database or team folder) are the originals; the folder only holds copies. A PDF that shows
/// up there that isn't one of the client's files (saved from PDFCraft, say), or a copy someone changed, is offered back
/// to the client's files and never cleaned away until it's been added. Unused folders are cleared after a few days.
/// </para>
/// </summary>
public static class ClientFilesFolder
{
    /// <summary>The folder in Documents that holds every client's folder (pinned to Quick Access).</summary>
    public const string RootName = "Fuel Intake Files";

    /// <summary>The subfolder "Prepare for upload" fills with the GoEngage packets.</summary>
    public const string UploadSubfolder = "GoEngage upload";

    /// <summary>A client's folder not opened for this long is cleared (copies only; un-added PDFs are kept).</summary>
    public static readonly TimeSpan KeepUnused = TimeSpan.FromDays(3);

    /// <summary>"Sampleton, Testy" (characters Windows doesn't allow in names taken out); "Client" when there's no name.</summary>
    public static string FolderName(string? first, string? last)
    {
        static string Clean(string? s) => new string((s ?? "").Trim()
            .Where(c => !char.IsControl(c) && !Path.GetInvalidFileNameChars().Contains(c) && c is not ('<' or '>' or ':' or '"' or '/' or '\\' or '|' or '?' or '*'))
            .ToArray()).Trim().TrimEnd('.');
        var l = Clean(last); var f = Clean(first);
        var name = l.Length > 0 && f.Length > 0 ? $"{l}, {f}" : l.Length > 0 ? l : f;
        return name.Length == 0 ? "Client" : name;
    }

    /// <summary>Two clients with the same name: "Sampleton, Testy", "Sampleton, Testy (2)"…</summary>
    public static string Candidate(string folderName, int n) => n <= 1 ? folderName : $"{folderName} ({n})";

    /// <summary>The GoEngage upload folder for a client's folder, relative to Documents.</summary>
    public static string UploadFolder(string clientFolderName) => Path.Combine(RootName, clientFolderName, UploadSubfolder);

    /// <summary>Whether a relative folder name is a client's GoEngage upload subfolder (the only kind the app deletes there).</summary>
    public static bool IsUploadFolder(string relative)
    {
        var parts = relative.Split(['\\', '/'], StringSplitOptions.None);
        return parts.Length == 3 && parts[0] == RootName && parts[2] == UploadSubfolder
               && parts[1].Length > 0 && parts[1] is not ("." or "..") && parts[1].IndexOfAny(Path.GetInvalidFileNameChars()) < 0;
    }

    /// <summary>
    /// What to do to bring a client's folder up to date. <paramref name="clientFiles"/>: the client's PDFs, name →
    /// content hash; <paramref name="local"/>: the PDFs in the folder now; <paramref name="manifest"/>: what the app
    /// last copied there (name → hash). Names compare without case, as Windows does.
    /// </summary>
    public static SyncPlan Plan(IReadOnlyDictionary<string, string> clientFiles, IReadOnlyDictionary<string, string> local,
        IReadOnlyDictionary<string, string> manifest)
    {
        var client = Ci(clientFiles); var here = Ci(local); var copied = Ci(manifest);
        var write = new List<string>(); var stale = new List<string>(); var added = new List<string>(); var changed = new List<string>();
        var after = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (name, hash) in client)
        {
            if (!here.TryGetValue(name, out var localHash)) { write.Add(name); after[name] = hash; }
            else if (Same(localHash, hash)) after[name] = hash;                          // already up to date
            else if (copied.TryGetValue(name, out var was) && Same(localHash, was))
            { write.Add(name); after[name] = hash; }                                      // untouched copy, newer original
            else
            {
                changed.Add(name);                                                        // someone changed the copy: keep it
                if (copied.TryGetValue(name, out var keep)) after[name] = keep;
            }
        }
        foreach (var (name, localHash) in here)
        {
            if (client.ContainsKey(name)) continue;
            if (copied.TryGetValue(name, out var was) && Same(localHash, was)) stale.Add(name); // the app's copy of a file since deleted or renamed
            else added.Add(name);                                                         // new here (PDFCraft, a scan…)
        }
        return new SyncPlan(Sorted(write), Sorted(stale), Sorted(added), Sorted(changed), after);
    }

    /// <summary>
    /// The PDFs in a folder that aren't the app's untouched copies (new or changed): offered to the client's files, and
    /// the reason clean-up keeps a folder.
    /// </summary>
    public static IReadOnlyList<string> Unsaved(IReadOnlyDictionary<string, string> local, IReadOnlyDictionary<string, string> manifest)
    {
        var copied = Ci(manifest);
        return Sorted(local.Where(kv => !(copied.TryGetValue(kv.Key, out var was) && Same(kv.Value, was))).Select(kv => kv.Key));
    }

    /// <summary>Whether a folder last opened at <paramref name="lastOpened"/> is due to be cleared.</summary>
    public static bool DueForCleanUp(DateTimeOffset lastOpened, DateTimeOffset now) => now - lastOpened >= KeepUnused;

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static Dictionary<string, string> Ci(IReadOnlyDictionary<string, string> d)
    {
        var r = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (k, v) in d) r[k] = v;
        return r;
    }

    private static List<string> Sorted(IEnumerable<string> names) => names.Order(StringComparer.OrdinalIgnoreCase).ToList();
}

/// <summary>
/// Bringing a client's folder up to date: copies to write (new or newer originals), the app's own copies to remove
/// (the original was deleted or renamed), and PDFs to offer to the client's files (new here, or a changed copy).
/// <see cref="Manifest"/> is what the app has copied afterwards.
/// </summary>
public sealed record SyncPlan(IReadOnlyList<string> Write, IReadOnlyList<string> RemoveStale, IReadOnlyList<string> New,
    IReadOnlyList<string> Changed, IReadOnlyDictionary<string, string> Manifest);

/// <summary>A client's files folder on this computer, after it was opened or checked.</summary>
/// <param name="Path">Where it is.</param>
/// <param name="Name">Its name under <see cref="ClientFilesFolder.RootName"/> ("Sampleton, Testy").</param>
/// <param name="New">PDFs there that aren't the client's files yet.</param>
/// <param name="Changed">The client's files whose copy there was changed (kept; can be added as a new file).</param>
public sealed record ClientFolder(string Path, string Name, IReadOnlyList<string> New, IReadOnlyList<string> Changed)
{
    public IEnumerable<string> Unsaved => New.Concat(Changed);
}

/// <summary>A client's files folder in Documents (desktop). Copies only: it never changes the client's own files.</summary>
public interface IClientFilesFolders
{
    /// <summary>The client's folder if there is one (it's never made here), with what's new or changed in it.</summary>
    Task<ClientFolder?> FindAsync(string clientId, IReadOnlyCollection<string> clientFiles, CancellationToken ct = default);

    /// <summary>
    /// Makes the client's folder if needed (named after the client, renamed if the client was), copies the client's
    /// PDFs in (<see cref="ClientFilesFolder.Plan"/>), and pins the Fuel Intake Files folder to Quick Access the first time.
    /// <paramref name="files"/>: name and where a readable copy is on this computer.
    /// </summary>
    Task<ClientFolder> SyncAsync(string clientId, string? first, string? last, IReadOnlyList<(string Name, string Source)> files, CancellationToken ct = default);

    /// <summary>Makes the client's folder (no copying), e.g. for the GoEngage upload subfolder. Returns its name.</summary>
    Task<string> EnsureAsync(string clientId, string? first, string? last, CancellationToken ct = default);

    /// <summary>Puts one file's copy in the client's folder, if there is one and its copy there hasn't been changed.</summary>
    Task PutAsync(string clientId, string name, byte[] content, CancellationToken ct = default);

    /// <summary>A PDF in the client's folder (to add it to the client's files).</summary>
    Task<byte[]> ReadAsync(string clientId, string name, CancellationToken ct = default);

    /// <summary>A changed copy was added to the client's files under another name: the original's copy can come back.</summary>
    Task AcknowledgeAsync(string clientId, string name, CancellationToken ct = default);

    /// <summary>Opens the client's folder in File Explorer.</summary>
    Task OpenAsync(string clientId, CancellationToken ct = default);

    /// <summary>Clears client folders not opened for <see cref="ClientFilesFolder.KeepUnused"/> that hold nothing unsaved.</summary>
    Task<int> CleanUpAsync(DateTimeOffset now, CancellationToken ct = default);
}
