namespace FuelIntake.Core.Documents;

/// <summary>A file staff picked on this computer, read into memory to add to a client.</summary>
public sealed record PickedFile(string Name, byte[] Content);

/// <summary>
/// Adding PDF documents to a client (Print tab → Client documents): copies of PDFs staff pick, saved with the client's
/// other files (folder or database). An added file never replaces one already there; the originals aren't touched.
/// </summary>
public static class ClientDocuments
{
    /// <summary>Bigger than this isn't an application document (and would be slow to store and fetch).</summary>
    public const int MaxBytes = 50 * 1024 * 1024;

    /// <summary>A real PDF starts with "%PDF-" (a renamed Word file or picture doesn't).</summary>
    public static bool IsPdf(byte[] content)
    {
        if (content.Length < 5) return false;
        // allow a little junk before the header, as PDF readers do
        var head = System.Text.Encoding.ASCII.GetString(content, 0, Math.Min(content.Length, 1024));
        return head.Contains("%PDF-", StringComparison.Ordinal);
    }

    /// <summary>
    /// The name to save it under: characters Windows doesn't allow in names as "_", ".pdf" on the end, and " (2)", " (3)"…
    /// added when the client already has a file by that name (or one added in the same batch).
    /// </summary>
    public static string UniqueName(string picked, IEnumerable<string> existing)
    {
        var name = Path.GetFileName(picked.Replace('\\', '/'));
        var bad = Path.GetInvalidFileNameChars().Concat(['<', '>', ':', '"', '/', '\\', '|', '?', '*']).ToHashSet();
        name = new string(name.Where(c => !char.IsControl(c)).Select(c => bad.Contains(c) ? '_' : c).ToArray()).Trim().TrimEnd('.');
        var stem = name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) ? name[..^4].TrimEnd() : name;
        if (stem.Length == 0) stem = "Document";
        var taken = existing.Select(e => e.ToLowerInvariant()).ToHashSet();
        var candidate = stem + ".pdf";
        for (var n = 2; taken.Contains(candidate.ToLowerInvariant()); n++) candidate = $"{stem} ({n}).pdf";
        return candidate;
    }

    /// <summary>Which of the client's files staff can delete from the Print tab: PDFs only (never the intake record).</summary>
    public static bool CanDelete(string fileName) =>
        fileName.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) && Path.GetFileName(fileName) == fileName;

    /// <summary>What happened to each picked file.</summary>
    public sealed record Plan(IReadOnlyList<(PickedFile File, string SaveAs)> Add, IReadOnlyList<string> Skipped);

    /// <summary>Which picked files get added, under what names, and which are skipped (with why).</summary>
    public static Plan PlanAdd(IEnumerable<PickedFile> picked, IEnumerable<string> existing)
    {
        var names = existing.ToList();
        var add = new List<(PickedFile, string)>();
        var skipped = new List<string>();
        foreach (var f in picked)
        {
            if (f.Content.Length > MaxBytes) { skipped.Add($"{f.Name}: bigger than {MaxBytes / 1024 / 1024} MB"); continue; }
            if (!IsPdf(f.Content)) { skipped.Add($"{f.Name}: not a PDF"); continue; }
            var saveAs = UniqueName(f.Name, names);
            names.Add(saveAs);
            add.Add((f, saveAs));
        }
        return new Plan(add, skipped);
    }
}
