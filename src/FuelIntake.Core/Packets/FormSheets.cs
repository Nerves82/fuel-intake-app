using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using FuelIntake.Core.Model;

namespace FuelIntake.Core.Packets;

/// <summary>Where a form stands, for its card on the Forms tab.</summary>
public enum SheetStatus
{
    /// <summary>Nobody signs it: always made fresh from the answers.</summary>
    NoSignature,
    /// <summary>The client signs it and it hasn't been printed for signing yet.</summary>
    NeedsSignature,
    /// <summary>Printed for signing; the signed copy isn't back yet.</summary>
    Waiting,
    /// <summary>The signed copy is in: it's used instead of a fresh one.</summary>
    Signed,
}

/// <summary>Pages of a PDF among the client's files (0-based page numbers).</summary>
public sealed record SheetSource(string FileName, IReadOnlyList<int> Pages);

/// <summary>One form's card on the Forms tab.</summary>
/// <param name="Signed">The signed copy's pages (its own file, or its pages in an older signed packet).</param>
/// <param name="Changed">The answers on the form changed since the copy that was signed was printed.</param>
public sealed record FormSheet(FormId Form, SheetStatus Status, SheetSource? Signed, DateTimeOffset? SignedAt, string? SignedBy,
    DateTimeOffset? PrintedAt, bool Changed)
{
    public string Title => PacketCatalog.Title(Form);
}

/// <summary>A scanned page put in as a page of a form's signed copy (pages 1-based; scan page 0-based).</summary>
public sealed record ScanAssignment(int ScanPage, FormId Form, int Page);

/// <summary>
/// The Forms tab: every form is its own sheet. A form the client signs shows its signed copy once that's in (its own PDF,
/// named "..._application_signed_...") and a fresh copy until then; forms nobody signs are always made fresh. Signed scans
/// (a whole stack, one form, or a mix) are split into one signed PDF per form using the page codes; the scan itself is
/// kept too. Older packets signed on the Print tab still count: their pages are used for the forms in them.
/// </summary>
public static partial class FormSheets
{
    /// <summary>The forms shown for this client: the 201SF and the Expedited SF cover only when the client has their tabs.</summary>
    public static IReadOnlyList<FormId> FormsFor(bool stateReview, bool expedited) =>
        PacketCatalog.AllForms.Where(f => f switch
        {
            FormId.EligibilityReview201SF => stateReview,
            FormId.ExpeditedSeasonalFuel => expedited,
            _ => true,
        }).ToList();

    /// <summary>The cards, in packet order.</summary>
    /// <param name="fingerprintNow">What each form says now (<see cref="Fingerprint"/>); null when not worked out.</param>
    public static IReadOnlyList<FormSheet> Build(IntakeRecord r, IEnumerable<FormId> forms, IEnumerable<string> clientFiles,
        Func<FormId, string?>? fingerprintNow = null)
    {
        var files = new HashSet<string>(clientFiles, StringComparer.OrdinalIgnoreCase);
        var list = new List<FormSheet>();
        foreach (var f in forms.Distinct().OrderBy(f => (int)f))
        {
            if (!Signing.ClientSigns(f)) { list.Add(new FormSheet(f, SheetStatus.NoSignature, null, null, null, null, false)); continue; }
            var name = f.ToString();
            var printed = LastPrinted(r, f);

            // its own signed copy (the newest still among the client's files), else its pages in an older signed packet
            var own = r.SignedForms.Where(s => s.Form == name && files.Contains(s.FileName)).MaxBy(s => s.SignedAt);
            var packet = r.Signatures.Where(s => s.SignedAt is not null && files.Contains(s.FileName) && s.PageMap.Any(p => PageRef.Parse(p)?.Form == f))
                .MaxBy(s => s.SignedAt);
            SheetSource? source = null; DateTimeOffset? at = null; string? by = null; string? fingerprint = null;
            if (own is not null && (packet is null || own.SignedAt >= packet.SignedAt))
            {
                source = new SheetSource(own.FileName, Enumerable.Range(0, Math.Max(own.Pages, 1)).ToList());
                at = own.SignedAt; by = own.SignedBy; fingerprint = own.Fingerprint;
            }
            else if (packet is not null)
            {
                source = new SheetSource(packet.FileName, packet.PageMap.Select((p, i) => (Ref: PageRef.Parse(p), i)).Where(x => x.Ref?.Form == f).Select(x => x.i).ToList());
                at = packet.SignedAt; by = packet.SignedBy;
            }

            if (source is not null && (printed is null || printed <= at))
            {
                var now = fingerprint is null ? null : fingerprintNow?.Invoke(f);
                list.Add(new FormSheet(f, SheetStatus.Signed, source, at, by, null, now is not null && now != fingerprint));
            }
            else if (printed is not null)
                list.Add(new FormSheet(f, SheetStatus.Waiting, source, at, by, printed, false));
            else
                list.Add(new FormSheet(f, SheetStatus.NeedsSignature, null, null, null, null, false));
        }
        return list;
    }

    /// <summary>When the form was last printed for signing (the Forms tab, or a packet saved on the Print tab), if ever.</summary>
    private static DateTimeOffset? LastPrinted(IntakeRecord r, FormId f)
    {
        var name = f.ToString();
        var fromTab = r.FormPrintouts.Where(p => p.Form == name).Select(p => (DateTimeOffset?)p.PrintedAt).Max();
        var fromPacket = r.Signatures.Where(s => s.Forms.Contains(name)).Select(s => (DateTimeOffset?)s.PrintedAt).Max();
        return fromTab > fromPacket || fromPacket is null ? fromTab : fromPacket;
    }

    /// <summary>
    /// What the form says, as a short fingerprint of the rendered form's text (the markup left out), so a form whose
    /// answers changed since it was signed can be flagged.
    /// </summary>
    public static string Fingerprint(string formHtml)
    {
        var text = Tags().Replace(formHtml, " ");
        text = Space().Replace(System.Net.WebUtility.HtmlDecode(text), " ").Trim();
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16];
    }

    [GeneratedRegex("<style[^>]*>.*?</style>|<[^>]+>", RegexOptions.Singleline)] private static partial Regex Tags();
    [GeneratedRegex(@"\s+")] private static partial Regex Space();

    /// <summary>Records the forms just printed for signing (only forms the client signs).</summary>
    public static void Printed(IntakeRecord r, IEnumerable<(FormId Form, int Pages, string? Fingerprint)> forms, int printId, StaffStamp by, DateTimeOffset at)
    {
        foreach (var (f, pages, fingerprint) in forms.Where(x => Signing.ClientSigns(x.Form)))
            r.FormPrintouts.Add(new FormPrintout { Form = f.ToString(), PrintId = printId, Pages = pages, PrintedAt = at, PrintedBy = by.Name, Fingerprint = fingerprint });
        // keep the last few per form: enough to match a late scan, without growing forever
        foreach (var g in r.FormPrintouts.GroupBy(p => p.Form).Where(g => g.Count() > 10).ToList())
            foreach (var old in g.OrderByDescending(p => p.PrintedAt).Skip(10)) r.FormPrintouts.Remove(old);
    }

    /// <summary>How many pages the form had when printed with this printout id (Forms tab or Print tab packet).</summary>
    public static int? PagesPrinted(IntakeRecord r, FormId f, int printId)
    {
        if (r.FormPrintouts.LastOrDefault(p => p.Form == f.ToString() && p.PrintId == printId) is { } p) return p.Pages;
        var packet = r.Signatures.LastOrDefault(s => s.PrintId == printId && s.PageMap.Any(m => PageRef.Parse(m)?.Form == f));
        return packet?.PageMap.Count(m => PageRef.Parse(m)?.Form == f);
    }

    /// <summary>The fingerprint the form had when printed with this printout id, if known.</summary>
    public static string? PrintedFingerprint(IntakeRecord r, FormId f, int? printId) =>
        printId is null ? null : r.FormPrintouts.LastOrDefault(p => p.Form == f.ToString() && p.PrintId == printId)?.Fingerprint;

    /// <summary>
    /// Matches a scan's pages to forms: a page with a page code from one of this client's printouts goes in as that
    /// form's page; blank pages are skipped; anything else is left for staff to place (the 201SF has no codes).
    /// </summary>
    public static (IReadOnlyList<ScanAssignment> Placed, IReadOnlyList<PageLeftOut> LeftOut) Match(IntakeRecord r, IReadOnlyList<ScannedPage> scan)
    {
        var placed = new List<ScanAssignment>();
        var left = new List<PageLeftOut>();
        var taken = new Dictionary<(FormId, int), int>();
        foreach (var page in scan)
        {
            if (page.Code is not { } code)
            {
                left.Add(page.Blank
                    ? new PageLeftOut(page.Index, "Blank page: skipped.", true)
                    : new PageLeftOut(page.Index, "No page code (the 201SF has none, or it couldn't be read): pick which form and page it is.", false));
                continue;
            }
            if (!Signing.ClientSigns(code.Form))
            {
                left.Add(new PageLeftOut(page.Index, $"{PacketCatalog.Title(code.Form)}: the client doesn't sign it.", false));
                continue;
            }
            if (PagesPrinted(r, code.Form, code.PrintId) is null)
            {
                left.Add(new PageLeftOut(page.Index, $"{PacketCatalog.Title(code.Form)} from a printout this client doesn't have (another client's?): pick where it goes if it belongs here.", false));
                continue;
            }
            if (taken.TryGetValue((code.Form, code.Page), out var first))
            {
                left.Add(new PageLeftOut(page.Index, $"Same page as scan page {first + 1}: skipped.", false));
                continue;
            }
            taken[(code.Form, code.Page)] = page.Index;
            placed.Add(new ScanAssignment(page.Index, code.Form, code.Page));
        }
        return (placed, left);
    }

    /// <summary>The page codes' printout id on the scan's pages for this form (the newest one if they differ).</summary>
    public static int? PrintIdOf(IReadOnlyList<ScannedPage> scan, FormId f) =>
        scan.Select(p => p.Code).Where(c => c?.Form == f).Select(c => c!.PrintId).LastOrDefault() is var id && id != 0 ? id : null;

    /// <summary>
    /// The pages of a form's signed copy: each page from the scan where it was scanned, else from a fresh copy (a page
    /// with no signature line left out of the stack). <paramref name="pages"/> is how many pages the form has.
    /// Returns (FromScan, Index) per page, 0-based.
    /// </summary>
    public static IReadOnlyList<(bool FromScan, int Index)> Compose(int pages, IEnumerable<ScanAssignment> assignments)
    {
        var byPage = assignments.GroupBy(a => a.Page).ToDictionary(g => g.Key, g => g.First().ScanPage);
        var count = Math.Max(pages, byPage.Count == 0 ? 0 : byPage.Keys.Max());
        return Enumerable.Range(1, count).Select(p => byPage.TryGetValue(p, out var s) ? (true, s) : (false, p - 1)).ToList();
    }

    /// <summary>"T_Sampleton_application_signed_12_04_26" (no extension).</summary>
    public static string SignedFileName(FormId f, string? first, string? last, DateOnly date, string dateFormat = "MM_dd_yy") =>
        PacketCatalog.ExpandFileName($"{{Initial}}_{{Last}}_{PacketCatalog.FileSlug(f)}_signed_{{Date}}", first, last, date, dateFormat);

    /// <summary>Records a form's signed copy.</summary>
    public static void Signed(IntakeRecord r, FormId f, string fileName, int pages, string? fingerprint, string? fromScan, StaffStamp by, DateTimeOffset at)
    {
        r.SignedForms.Add(new SignedFormCopy
        {
            Form = f.ToString(), FileName = fileName, Pages = pages, SignedAt = at, SignedBy = by.Name, Fingerprint = fingerprint, FromScan = fromScan,
        });
        r.Activity.Add(new Activity.ActivityEntry
        {
            At = at, By = by, Action = Signing.SignedAction,
            Changes = [new("Document", fileName, $"signed {PacketCatalog.Title(f)}" + (fromScan is null ? "" : $" (from {fromScan})"))],
        });
    }

    /// <summary>Files that are a form's signed copy (shown on the form's card, not again as documents).</summary>
    public static IReadOnlySet<string> SignedFiles(IntakeRecord r) =>
        r.SignedForms.Select(s => s.FileName).ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// A file name for what's picked: a pack's name when the forms are exactly a pack, one form's name, else "forms".
    /// </summary>
    public static string NamePattern(IReadOnlyCollection<FormId> forms, string? crisisType, bool stateReview, bool withDocuments)
    {
        if (!withDocuments)
            foreach (var pack in PacketCatalog.Packs.Where(p => p != PacketCatalog.All))
                if (PacketCatalog.FormsFor(pack, crisisType, stateReview).ToHashSet().SetEquals(forms)) return pack.FileNamePattern;
        return forms.Count == 1 && !withDocuments ? PacketCatalog.SingleFormPattern(forms.First()) : PacketCatalog.CustomFileNamePattern;
    }
}
