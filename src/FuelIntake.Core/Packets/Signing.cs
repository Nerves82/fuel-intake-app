using FuelIntake.Core.Import;
using FuelIntake.Core.Model;

namespace FuelIntake.Core.Packets;

/// <summary>
/// Forms the client signs. A PDF the app saves with any of them in it is "waiting for the signed copy" until staff add
/// the signed scan: that scan then takes the PDF's place (same name, so the GoEngage upload packets pick it up), and
/// the unsigned version is gone; the app can print it again any time from the client's answers.
/// </summary>
public static class Signing
{
    /// <summary>Forms with a line for the client's signature (Steve: not ACCESS, the Fuel Order or the Pledge).</summary>
    /// <summary>
    /// Forms the client signs (the workbook's cover sheet checklist, "Client sig": with the four consent forms; the state's
    /// 201SF too). The ACCESS
    /// Verification, Fuel Order and Electric Pledge aren't signed by the client.
    /// </summary>
    public static bool ClientSigns(FormId f) => NeedsSignature(f);

    /// <summary>
    /// Forms staff sign or initial (the workbook's cover sheet checklist, "Staff sig"; the state's Expedited Seasonal
    /// Fuel cover is "Signed by CF Worker"; Steve: staff sign the 201SF too).
    /// </summary>
    public static bool StaffSigns(FormId f) =>
        f is FormId.IntakePage1 or FormId.IntakePage2 or FormId.Application or FormId.Access or FormId.IncomeExpense
            or FormId.NekcaConsent or FormId.StatementOfUnderstanding
            or FormId.FuelOrder or FormId.ElectricPledge or FormId.ExpeditedSeasonalFuel or FormId.EligibilityReview201SF;

    public static bool NeedsSignature(FormId f) =>
        f is FormId.IntakePage1 or FormId.IntakePage2 or FormId.Application or FormId.IncomeExpense or FormId.EligibilityReview201SF
            or FormId.NekcaConsent or FormId.PartnersRelease or FormId.ThreeSquaresRelease or FormId.StatementOfUnderstanding;

    /// <summary>The packs "Print forms to sign" saves, each its own PDF as the GoEngage upload expects; the 201SF when
    /// the client has the 201SF tab.</summary>
    public static IReadOnlyList<PacketDefinition> SignaturePacks(bool stateReview) =>
        stateReview
            ? [PacketCatalog.IntakePackage, PacketCatalog.ConsentForms, PacketCatalog.ApplicationPack, PacketCatalog.EligibilityReview]
            : [PacketCatalog.IntakePackage, PacketCatalog.ConsentForms, PacketCatalog.ApplicationPack];

    /// <summary>Records that a PDF with forms to sign was saved (again): it's waiting for its signed copy.</summary>
    /// <param name="printId">The page codes' printout id, when the PDF's pages carry them.</param>
    /// <param name="pageMap">Each page's form and page in it; kept only when it matches the PDF's page count.</param>
    public static void Printed(IntakeRecord r, string fileName, IEnumerable<FormId> forms, int pages, StaffStamp by, DateTimeOffset at,
        int? printId = null, IReadOnlyList<PageRef?>? pageMap = null)
    {
        var list = forms.ToList();
        if (!list.Any(NeedsSignature)) return;
        r.Signatures.RemoveAll(s => Same(s.FileName, fileName));
        var map = pageMap is not null && pageMap.Count == pages && pageMap.All(p => p is not null)
            ? pageMap.Select(p => p!.ToString()).ToList() : [];
        r.Signatures.Add(new SignatureRecord
        {
            FileName = fileName, Forms = list.Select(f => f.ToString()).ToList(), Pages = pages, PrintedAt = at, PrintedBy = by.Name,
            PrintId = map.Count > 0 ? printId : null, PageMap = map,
        });
    }

    /// <summary>The signed copy took this PDF's place.</summary>
    public static void Signed(IntakeRecord r, string fileName, int pages, StaffStamp by, DateTimeOffset at)
    {
        var s = Find(r, fileName) ?? throw new InvalidOperationException($"{fileName} isn't waiting for a signed copy.");
        s.SignedAt = at; s.SignedBy = by.Name; s.SignedPages = pages;
        s.SignedPageNumbers = Enumerable.Range(1, Math.Max(pages, s.Pages)).ToList();
        r.Activity.Add(new Activity.ActivityEntry { At = at, By = by, Action = SignedAction, Changes = [new("Document", fileName, "signed copy")] });
    }

    public const string SignedAction = "Added a signed copy";

    /// <summary>Staff say the signatures are all in (the 201SF's other pages need none, say).</summary>
    public static void MarkSigned(IntakeRecord r, string fileName, StaffStamp by, DateTimeOffset at)
    {
        var s = Find(r, fileName) ?? throw new InvalidOperationException($"{fileName} isn't waiting for signatures.");
        s.SignedAt = at; s.SignedBy = by.Name;
        r.Activity.Add(new Activity.ActivityEntry { At = at, By = by, Action = MarkedSignedAction, Changes = [new("Document", fileName, "all signatures in")] });
    }

    public const string MarkedSignedAction = "Marked signed";

    public static SignatureRecord? Find(IntakeRecord r, string fileName) => r.Signatures.LastOrDefault(s => Same(s.FileName, fileName));

    /// <summary>PDFs (still among the client's files) waiting for their signed copy, oldest first.</summary>
    public static IReadOnlyList<SignatureRecord> Waiting(IntakeRecord r, IEnumerable<string> clientFiles)
    {
        var files = new HashSet<string>(clientFiles, StringComparer.OrdinalIgnoreCase);
        return r.Signatures.Where(s => s.SignedAt is null && files.Contains(s.FileName)).OrderBy(s => s.PrintedAt).ToList();
    }

    public static bool IsSigned(IntakeRecord r, string fileName) => Find(r, fileName) is { SignedAt: not null };

    public static bool IsWaiting(IntakeRecord r, string fileName) => Find(r, fileName) is { SignedAt: null };

    /// <summary>
    /// Null when the scan looks like the printed PDF; otherwise what to check. More pages is common (blank backs from
    /// double-sided scanning); fewer means a page is missing.
    /// </summary>
    public static string? PageCheck(int printed, int scanned) =>
        printed <= 0 || scanned == printed ? null
        : scanned < printed ? $"The scan has {scanned} page{(scanned == 1 ? "" : "s")} but {printed} were printed: is a page missing?"
        : $"The scan has {scanned} pages but {printed} were printed: blank backs from double-sided scanning, or another form in the stack?";

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}

/// <summary>A page of a scan of signed pages: its page code if one was read, and whether it's (nearly) blank.</summary>
public sealed record ScannedPage(int Index, PageCode? Code, bool Blank);

/// <summary>A scanned page put in place of page <paramref name="TargetPage"/> (1-based) of a waiting PDF.</summary>
public sealed record PagePlacement(int ScanPage, string FileName, int TargetPage, string Label);

/// <summary>A scanned page left out, and why.</summary>
public sealed record PageLeftOut(int ScanPage, string Reason, bool Blank);

/// <summary>Where a scanned page can be put by hand (the 201SF, a code that couldn't be read).</summary>
public sealed record PageSpot(string FileName, int TargetPage, string Label)
{
    public string Key => $"{FileName}|{TargetPage}";
}

public sealed record SignedPagesPlan(IReadOnlyList<PagePlacement> Placed, IReadOnlyList<PageLeftOut> LeftOut, IReadOnlyList<PageSpot> Spots);

/// <summary>
/// Putting a scan of signed pages back into the PDFs waiting for signatures, page by page: each page with a page code
/// goes in place of the same form and page of its own printout; pages without one (the 201SF, a code under a staple)
/// are offered to staff to place by hand; blank pages (double-sided scanning) are skipped.
/// </summary>
public static class SignedPages
{
    /// <summary>A share of dark pixels below this is a blank page.</summary>
    public const double BlankInk = 0.004;

    public static bool IsBlank(GrayImage image)
    {
        var small = image.Shrink(Math.Max(1, image.Width / 400));
        var dark = 0;
        for (var y = small.Height / 20; y < small.Height * 19 / 20; y++)       // ignore scanner edge shadows
        for (var x = small.Width / 20; x < small.Width * 19 / 20; x++)
            if (small.At(x, y) < GrayImage.InkLevel) dark++;
        return dark < small.Width * small.Height * BlankInk;
    }

    /// <summary>The PDF's pages the client signs (1-based): pages of forms with a signature line, or every page when
    /// the page map isn't known.</summary>
    public static IReadOnlyList<int> SignaturePages(SignatureRecord r) =>
        r.PageMap.Count == 0
            ? Enumerable.Range(1, Math.Max(r.Pages, 0)).ToList()
            : r.PageMap.Select((p, i) => (Ref: PageRef.Parse(p), Page: i + 1))
                .Where(x => x.Ref is { } pr && Signing.NeedsSignature(pr.Form)).Select(x => x.Page).ToList();

    public static string Label(SignatureRecord r, int page)
    {
        var form = page - 1 < r.PageMap.Count && PageRef.Parse(r.PageMap[page - 1]) is { } pr
            ? $"{PacketCatalog.Title(pr.Form)}{(pr.Page > 1 ? $" (page {pr.Page})" : "")}"
            : $"Page {page}";
        return $"{form}: page {page} of {r.FileName}";
    }

    public static SignedPagesPlan Plan(IReadOnlyList<ScannedPage> scan, IReadOnlyList<SignatureRecord> waiting)
    {
        var placed = new List<PagePlacement>();
        var left = new List<PageLeftOut>();
        var taken = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var page in scan)
        {
            if (page.Code is not { } code)
            {
                left.Add(page.Blank
                    ? new PageLeftOut(page.Index, "Blank page: skipped.", true)
                    : new PageLeftOut(page.Index, "No page code (the 201SF has none, or it couldn't be read): pick where it goes.", false));
                continue;
            }
            var key = $"{code.Form}:{code.Page}";
            var target = waiting.FirstOrDefault(r => r.PrintId == code.PrintId && r.PageMap.Contains(key));
            if (target is null)
            {
                var sameForm = waiting.Any(r => r.PageMap.Contains(key));
                left.Add(new PageLeftOut(page.Index, sameForm
                    ? $"{PacketCatalog.Title(code.Form)} from another printout (an older one, or another client's): pick where it goes if it belongs here."
                    : $"{PacketCatalog.Title(code.Form)}: no PDF of this client is waiting for it.", false));
                continue;
            }
            var targetPage = target.PageMap.IndexOf(key) + 1;
            var spot = $"{target.FileName}|{targetPage}";
            if (taken.TryGetValue(spot, out var first))
            {
                left.Add(new PageLeftOut(page.Index, $"Same page as scan page {first + 1}: skipped.", false));
                continue;
            }
            taken[spot] = page.Index;
            placed.Add(new PagePlacement(page.Index, target.FileName, targetPage, Label(target, targetPage)));
        }
        var spots = waiting.SelectMany(r => SignaturePages(r).Select(p => new PageSpot(r.FileName, p, Label(r, p)))).ToList();
        return new SignedPagesPlan(placed, left, spots);
    }

    /// <summary>
    /// The pages of the new PDF: for each page of the waiting PDF, the scanned page put in its place (Scan = true) or
    /// its own page. Indexes are 0-based.
    /// </summary>
    public static IReadOnlyList<(bool Scan, int Index)> Compose(int pages, IEnumerable<PagePlacement> placements)
    {
        var byPage = placements.ToDictionary(p => p.TargetPage, p => p.ScanPage);
        return Enumerable.Range(1, pages).Select(p => byPage.TryGetValue(p, out var s) ? (true, s) : (false, p - 1)).ToList();
    }

    /// <summary>Records the pages put in; the PDF is signed once all its signature pages are. Returns true when it is.</summary>
    public static bool Apply(IntakeRecord r, string fileName, IReadOnlyCollection<int> pages, StaffStamp by, DateTimeOffset at)
    {
        var s = Signing.Find(r, fileName) ?? throw new InvalidOperationException($"{fileName} isn't waiting for signatures.");
        foreach (var p in pages) if (!s.SignedPageNumbers.Contains(p)) s.SignedPageNumbers.Add(p);
        s.SignedPageNumbers.Sort();
        var done = SignaturePages(s).All(s.SignedPageNumbers.Contains);
        if (done) { s.SignedAt = at; s.SignedBy = by.Name; s.SignedPages = s.Pages; }
        r.Activity.Add(new Activity.ActivityEntry
        {
            At = at, By = by, Action = done ? Signing.SignedAction : SignedPagesAction,
            Changes = [new("Document", fileName, $"signed page{(pages.Count == 1 ? "" : "s")} {string.Join(", ", pages.Order())}")],
        });
        return done;
    }

    public const string SignedPagesAction = "Added signed pages";

    /// <summary>Signature pages still to come for a waiting PDF.</summary>
    public static IReadOnlyList<int> StillToSign(SignatureRecord r) => SignaturePages(r).Where(p => !r.SignedPageNumbers.Contains(p)).ToList();
}
