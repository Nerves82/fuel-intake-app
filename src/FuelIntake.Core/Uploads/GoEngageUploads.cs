namespace FuelIntake.Core.Uploads;

/// <summary>
/// "Prepare for upload": the client's PDFs copied into Documents\GoEngage Uploads for First Last, because GoEngage's
/// file picker can't easily reach the client's folder. The copies are temporary: staff delete the folder when the
/// upload is done, and the app removes any left over from an earlier day. Staff-only PDFs (SSNs and income) are never
/// copied. An exception to "client data only in the client's folder", agreed by Steve (2026-12-02).
/// </summary>
public static class GoEngageUploads
{
    public const string FolderPrefix = "GoEngage Uploads for ";

    /// <summary>"GoEngage Uploads for Testy Sampleton" (characters Windows doesn't allow in names taken out).</summary>
    public static string FolderName(string? first, string? last)
    {
        var name = $"{first?.Trim()} {last?.Trim()}".Trim();
        if (name.Length == 0) name = "this client";
        var clean = new string(name.Where(c => !Path.GetInvalidFileNameChars().Contains(c) && c is not ('<' or '>' or ':' or '"' or '/' or '\\' or '|' or '?' or '*')).ToArray()).Trim().TrimEnd('.');
        return FolderPrefix + (clean.Length == 0 ? "this client" : clean);
    }

    /// <summary>
    /// Whether a folder name (relative to Documents) is one of the app's upload folders, the only folders it will ever
    /// empty or delete there: a client's "Fuel Intake Files\&lt;client&gt;\GoEngage upload", or an older
    /// "GoEngage Uploads for …" folder.
    /// </summary>
    public static bool IsUploadFolder(string folderName) =>
        Documents.ClientFilesFolder.IsUploadFolder(folderName)
        || (folderName.StartsWith(FolderPrefix, StringComparison.OrdinalIgnoreCase) && folderName.Length > FolderPrefix.Length
            && folderName.IndexOfAny(['\\', '/']) < 0);

    /// <summary>
    /// A PDF that holds SSNs and income and must never be uploaded: the Cover Sheet + GoEngage Data packet (no longer made, but older ones stay in clients' files), "All forms",
    /// and custom selections with a staff-only form (all named so by the Print tab), or anything named "staff only".
    /// </summary>
    public static bool IsStaffOnly(string fileName)
    {
        var n = fileName.ToLowerInvariant().Replace(' ', '_').Replace('-', '_');
        return n.Contains("_cover_sheet_") || n.Contains("_all_forms_") || n.Contains("staff_only") || n.Contains("goengage_data");
    }

    /// <summary>The client's files that can go up: PDFs that aren't staff-only, in name order.</summary>
    public static IReadOnlyList<string> Uploadable(IEnumerable<string> fileNames) =>
        fileNames.Where(f => f.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) && !IsStaffOnly(f))
                 .Order(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>The client's PDFs that are kept back (staff-only).</summary>
    public static IReadOnlyList<string> KeptBack(IEnumerable<string> fileNames) =>
        fileNames.Where(f => f.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) && IsStaffOnly(f))
                 .Order(StringComparer.OrdinalIgnoreCase).ToList();
}

/// <summary>A file to put in the upload folder: a copy of a file on this computer, or a PDF made for the upload.</summary>
public sealed record UploadFile(string Name, string? Source, byte[]? Content);

/// <summary>The upload folders, on this computer (desktop: in Documents).</summary>
public interface IUploadFolders
{
    /// <summary>
    /// Makes (or empties) the folder and puts the files in it (copies of files on this computer, or made PDFs).
    /// The originals aren't touched. Returns the folder's location.
    /// </summary>
    Task<string> FillAsync(string folderName, IReadOnlyList<UploadFile> files, CancellationToken ct = default);

    /// <summary>The folder's location if it's there, else null.</summary>
    Task<string?> FindAsync(string folderName, CancellationToken ct = default);

    /// <summary>Opens the folder in File Explorer.</summary>
    Task OpenAsync(string folderName, CancellationToken ct = default);

    /// <summary>Deletes the folder and the copies in it (never anything else).</summary>
    Task DeleteAsync(string folderName, CancellationToken ct = default);

    /// <summary>Deletes upload folders made before today (copies someone forgot to delete). Returns how many.</summary>
    Task<int> CleanUpOldAsync(DateOnly today, CancellationToken ct = default);
}
