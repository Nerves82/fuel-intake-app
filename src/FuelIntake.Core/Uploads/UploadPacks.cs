using System.Globalization;
using FuelIntake.Core.Packets;

namespace FuelIntake.Core.Uploads;

/// <summary>
/// One PDF to upload to GoEngage, made by combining some of the client's documents (scans, added PDFs, saved packets)
/// and, optionally, forms made fresh by the app. Agency-wide (Settings → GoEngage upload packs), so every worker
/// uploads the packets the way the supervisor wants them.
/// </summary>
public sealed class UploadPack
{
    public string Name { get; set; } = "";

    /// <summary>What goes in it, as the supervisor's checklist says (shown to staff).</summary>
    public string? Contains { get; set; }

    /// <summary>Codes: {Initial} {First} {Last} {Date} {Season}.</summary>
    public string FileNamePattern { get; set; } = "";

    /// <summary>The client's documents whose file names contain any of these (any case; spaces, - and _ alike) go in by default.</summary>
    public List<string> DocumentKeywords { get; set; } = [];

    /// <summary>Documents that match no pack's words go in this one (the "extra docs").</summary>
    public bool OtherDocuments { get; set; }

    /// <summary>Forms made fresh by the app and put after the documents (FormId names; staff-only forms are never used).</summary>
    public List<string> Forms { get; set; } = [];

    /// <summary>Also makes the Fuel Order, or the Electric Pledge for a disconnect notice.</summary>
    public bool AddsFuelOrderOrPledge { get; set; }

    public UploadPack Copy() => new()
    {
        Name = Name, Contains = Contains, FileNamePattern = FileNamePattern, DocumentKeywords = [.. DocumentKeywords],
        OtherDocuments = OtherDocuments, Forms = [.. Forms], AddsFuelOrderOrPledge = AddsFuelOrderOrPledge,
    };
}

public static class UploadPacks
{
    /// <summary>The four packets on NEKCA's checklist ("scan and combine into these 4 PDF packets before uploading").</summary>
    public static List<UploadPack> Nekca() =>
    [
        new()
        {
            Name = "Intake Form Package", Contains = "GoEngage intake printout (paper intake only if backup was used)",
            FileNamePattern = "{Initial}_{Last}_signed_intake_{Date}", DocumentKeywords = ["intake"],
        },
        new()
        {
            Name = "Consent Forms Pack", Contains = "NEKCA Consent; Partners Release; 3SquaresVT Release; Stmt of Understanding",
            FileNamePattern = "{Initial}_{Last}_fa_consent_forms_{Season}",
            DocumentKeywords = ["consent", "release", "understanding", "3squares"],
        },
        new()
        {
            Name = "Application Forms Pack", Contains = "NEKCA Application; ACCESS; Income/Expense; extra docs; Fuel Order/Pledge",
            FileNamePattern = "{Initial}_{Last}_fuel_assistance_{Date}",
            DocumentKeywords = ["fuel_assistance", "application", "access", "income", "fuel_order", "electric_pledge"], OtherDocuments = true,
        },
        new()
        {
            Name = "Invoice Packet", Contains = "Vendor invoice; signed GoEngage profile; Fuel Order; signed page if profile unsigned",
            FileNamePattern = "{Initial}_{Last}_invoice_packet_{Date}",
            DocumentKeywords = ["invoice", "profile", "fuel_order", "signed_page"],
        },
    ];

    /// <summary>"26-27" for the fuel season a date falls in (a season starts in July).</summary>
    public static string Season(DateOnly d)
    {
        var start = d.Month >= 7 ? d.Year : d.Year - 1;
        return $"{start % 100:00}-{(start + 1) % 100:00}";
    }

    /// <summary>A pack's file name for this client, with ".pdf".</summary>
    public static string FileName(UploadPack pack, string? first, string? last, DateOnly today, string dateFormat = "MM_dd_yy")
    {
        var pattern = string.IsNullOrWhiteSpace(pack.FileNamePattern) ? "{Initial}_{Last}_" + pack.Name + "_{Date}" : pack.FileNamePattern;
        return PacketCatalog.ExpandFileName(pattern.Replace("{Season}", Season(today)), first, last, today, dateFormat) + ".pdf";
    }

    private static string Simple(string s) => s.ToLowerInvariant().Replace(' ', '_').Replace('-', '_');

    /// <summary>Whether a document's name has one of the pack's words.</summary>
    public static bool Matches(UploadPack pack, string fileName) =>
        pack.DocumentKeywords.Any(k => !string.IsNullOrWhiteSpace(k) && Simple(fileName).Contains(Simple(k.Trim())));

    /// <summary>
    /// The starting ticks: for each pack, the client's documents that go in it (by its words; the "other documents"
    /// pack takes those no pack's words match). Staff-only documents are never in any pack.
    /// </summary>
    public static List<HashSet<string>> DefaultChoices(IReadOnlyList<UploadPack> packs, IEnumerable<string> documents)
    {
        var docs = GoEngageUploads.Uploadable(documents);
        var choices = packs.Select(p => docs.Where(d => Matches(p, d)).ToHashSet(StringComparer.OrdinalIgnoreCase)).ToList();
        var unmatched = docs.Where(d => !choices.Any(c => c.Contains(d))).ToList();
        for (var i = 0; i < packs.Count; i++)
            if (packs[i].OtherDocuments) choices[i].UnionWith(unmatched);
        return choices;
    }

    /// <summary>The app forms a pack makes fresh for this crisis type, never staff-only ones, in form order.</summary>
    public static IReadOnlyList<FormId> FormsFor(UploadPack pack, string? crisisType)
    {
        var forms = pack.Forms.Select(f => Enum.TryParse<FormId>(f, out var id) ? id : (FormId?)null).OfType<FormId>().ToList();
        var def = new PacketDefinition(pack.Name, pack.FileNamePattern, forms, pack.AddsFuelOrderOrPledge);
        return PacketCatalog.FormsFor(def, crisisType).Where(f => !PacketCatalog.IsStaffOnly(f)).ToList();
    }

    /// <summary>The forms an upload pack can make (not the staff-only ones).</summary>
    public static IReadOnlyList<FormId> AllowedForms => PacketCatalog.AllForms.Where(f => !PacketCatalog.IsStaffOnly(f)).ToList();

    internal static string Invariant(int n) => n.ToString(CultureInfo.InvariantCulture);
}

/// <summary>One part of a combined PDF: a file on this computer, or a PDF the app just made.</summary>
public sealed record PdfPart(string Label, string? Location, byte[]? Content);

/// <summary>Combines PDFs into one (desktop: PDFsharp).</summary>
public interface IPdfMerger
{
    /// <summary>The parts' pages, in order, as one PDF. Throws <see cref="PdfMergeException"/> naming a part it can't read.</summary>
    Task<byte[]> MergeAsync(IReadOnlyList<PdfPart> parts, CancellationToken ct = default);

    /// <summary>How many pages a PDF has. Throws <see cref="PdfMergeException"/> when it can't be read.</summary>
    Task<int> PageCountAsync(byte[] pdf, CancellationToken ct = default);

    /// <summary>A new PDF made of these pages (each from one of <paramref name="sources"/>, 0-based), in order.</summary>
    Task<byte[]> ComposeAsync(IReadOnlyList<byte[]> sources, IReadOnlyList<(int Source, int Page)> pages, CancellationToken ct = default);
}

public sealed class PdfMergeException(string part, string reason) : Exception($"{part} couldn't be combined: {reason}")
{
    public string Part { get; } = part;
}
