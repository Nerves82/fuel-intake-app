using System.Diagnostics;
using System.Globalization;
using System.IO;
using FuelIntake.Core.Uploads;

namespace FuelIntake.Desktop.Hosting;

/// <summary>
/// GoEngage upload folders in the user's Documents (easy to reach from a browser's file picker). Each holds a hidden
/// marker with the day it was made; the app only empties or deletes folders that have that marker and the
/// "GoEngage Uploads for " name, so nothing else in Documents is ever touched.
/// </summary>
public sealed class LocalUploadFolders(string? root = null) : IUploadFolders
{
    private const string Marker = ".fuelintake-upload";

    private string Root { get; } = root ?? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);

    private string PathOf(string folderName)
    {
        // a client's "Fuel Intake Files\<client>\GoEngage upload", or an older "GoEngage Uploads for …" folder
        if (!GoEngageUploads.IsUploadFolder(folderName)
            || folderName.Split('\\', '/').Any(part => part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
            throw new ArgumentException("Not an upload folder name.", nameof(folderName));
        return Path.Combine(Root, folderName);
    }

    private static bool Ours(string dir) => File.Exists(Path.Combine(dir, Marker));

    public async Task<string> FillAsync(string folderName, IReadOnlyList<UploadFile> files, CancellationToken ct = default)
    {
        var dir = PathOf(folderName);
        if (Directory.Exists(dir))
        {
            if (!Ours(dir))
                throw new IOException($"There's already a folder called \"{folderName}\" in Documents that the app didn't make. Rename or move it, then try again.");
            foreach (var old in Directory.GetFiles(dir).Where(f => Path.GetFileName(f) != Marker))
            {
                File.SetAttributes(old, FileAttributes.Normal);   // a read-only copy can't be deleted otherwise
                File.Delete(old);
            }
        }
        Directory.CreateDirectory(dir);
        var marker = Path.Combine(dir, Marker);
        // Windows refuses to overwrite a hidden file ("Access denied"), which broke "Prepare again": unhide it first
        if (File.Exists(marker)) File.SetAttributes(marker, FileAttributes.Normal);
        await File.WriteAllTextAsync(marker, DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), ct);
        File.SetAttributes(marker, FileAttributes.Hidden);
        foreach (var f in files)
        {
            ct.ThrowIfCancellationRequested();
            var safe = Path.GetFileName(f.Name);
            if (safe.Length == 0 || safe == Marker) continue;
            var target = Path.Combine(dir, safe);
            if (File.Exists(target)) File.SetAttributes(target, FileAttributes.Normal);
            if (f.Content is not null) await File.WriteAllBytesAsync(target, f.Content, ct);
            else if (f.Source is not null)
            {
                File.Copy(f.Source, target, overwrite: true);
                File.SetAttributes(target, FileAttributes.Normal);   // don't carry a read-only flag over from the original
            }
        }
        return dir;
    }

    public Task<string?> FindAsync(string folderName, CancellationToken ct = default)
    {
        var dir = PathOf(folderName);
        return Task.FromResult(Directory.Exists(dir) && Ours(dir) ? dir : null);
    }

    public Task OpenAsync(string folderName, CancellationToken ct = default)
    {
        var dir = PathOf(folderName);
        if (!Directory.Exists(dir)) throw new DirectoryNotFoundException("The upload folder isn't there any more.");
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
        return Task.CompletedTask;
    }

    public Task DeleteAsync(string folderName, CancellationToken ct = default)
    {
        var dir = PathOf(folderName);
        if (!Directory.Exists(dir)) return Task.CompletedTask;
        if (!Ours(dir)) throw new IOException("That folder wasn't made by the app, so it wasn't deleted.");
        // permanently (not the Recycle Bin): these are copies, and they hold client details
        foreach (var f in Directory.GetFiles(dir)) File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(dir, recursive: true);
        return Task.CompletedTask;
    }

    public Task<int> CleanUpOldAsync(DateOnly today, CancellationToken ct = default)
    {
        var removed = 0;
        if (!Directory.Exists(Root)) return Task.FromResult(0);
        // older "GoEngage Uploads for …" folders, and the upload subfolders in clients' files folders
        var clients = Path.Combine(Root, FuelIntake.Core.Documents.ClientFilesFolder.RootName);
        var uploads = Directory.GetDirectories(Root, GoEngageUploads.FolderPrefix + "*").Concat(
            Directory.Exists(clients)
                ? Directory.GetDirectories(clients).Select(c => Path.Combine(c, FuelIntake.Core.Documents.ClientFilesFolder.UploadSubfolder)).Where(Directory.Exists)
                : []);
        foreach (var dir in uploads)
        {
            try
            {
                var marker = Path.Combine(dir, Marker);
                if (!File.Exists(marker)) continue;
                var made = DateOnly.TryParseExact(File.ReadAllText(marker).Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
                    ? d : DateOnly.FromDateTime(File.GetLastWriteTime(marker));
                if (made >= today) continue;
                DeleteAsync(Path.GetRelativePath(Root, dir), ct).GetAwaiter().GetResult();
                removed++;
            }
            catch (Exception ex) { StartupLog.Write("Couldn't remove an old GoEngage upload folder.", ex); }
        }
        return Task.FromResult(removed);
    }
}
