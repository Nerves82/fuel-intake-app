using System.Globalization;
using System.Text;
using FuelIntake.Core.Import;

namespace FuelIntake.Core.Packets;

/// <summary>Which form and page of which printout a printed page is.</summary>
/// <param name="PrintId">Made new for each PDF the app saves, so a page is matched to its own printout.</param>
public sealed record PageCode(FormId Form, int Page, int PrintId);

/// <summary>A page of a saved PDF: which form, and its page within that form.</summary>
public sealed record PageRef(FormId Form, int Page)
{
    public override string ToString() => $"{Form}:{Page.ToString(CultureInfo.InvariantCulture)}";

    public static PageRef? Parse(string? s)
    {
        var parts = (s ?? "").Split(':');
        return parts.Length == 2 && Enum.TryParse<FormId>(parts[0], out var f) && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var p)
            ? new PageRef(f, p) : null;
    }
}

/// <summary>
/// Page codes on the pages the client signs, so a scan of signed pages (a whole packet, one form, or a mixed stack)
/// can be put back into the right PDF page by page. Each page gets the four corner squares the scannable forms use
/// (<see cref="ScanMarks"/>) and, along the bottom edge right of the scan forms' own code, a strip of 24 small squares:
/// form, page, the printout's id and check bits. The state's 201SF doesn't get them: its corners hold the state's logo,
/// OnBase barcode and footer (signed 201SF pages are matched by hand).
/// </summary>
public static class PageCodes
{
    public const int Cells = 24;
    /// <summary>Left edge of the first cell, inches from the page's left edge (the scan forms' code ends at 2.05in).</summary>
    public const double Start = 2.30;
    public const int MaxPrintId = (1 << 10) - 1;
    public const int MaxPage = 8;

    /// <summary>Forms that carry page codes, and their number in the code (never renumber: printed pages carry it).</summary>
    private static readonly Dictionary<FormId, int> Numbers = new()
    {
        [FormId.IntakePage1] = 1,
        [FormId.IntakePage2] = 2,
        [FormId.Application] = 3,
        [FormId.IncomeExpense] = 4,
        [FormId.NekcaConsent] = 5,
        [FormId.PartnersRelease] = 6,
        [FormId.ThreeSquaresRelease] = 7,
        [FormId.StatementOfUnderstanding] = 8,
    };

    public static bool HasPageCodes(FormId f) => Numbers.ContainsKey(f);

    /// <summary>A new printout id.</summary>
    public static int NewPrintId() => Random.Shared.Next(1, MaxPrintId + 1);

    /// <summary>The cells' top-left corners on a page, inches.</summary>
    public static IEnumerable<(double X, double Y)> CellsAt(double pageH) =>
        Enumerable.Range(0, Cells).Select(i => (Start + i * ScanMarks.CellPitch, pageH - ScanMarks.Center - ScanMarks.CellSize / 2));

    /// <summary>On, form (4 bits), page − 1 (3), printout id (10), CRC-5 of those 17 bits, on.</summary>
    public static bool[] Encode(PageCode code)
    {
        if (!Numbers.TryGetValue(code.Form, out var form)) throw new ArgumentException($"{code.Form} has no page codes.", nameof(code));
        if (code.Page is < 1 or > MaxPage) throw new ArgumentOutOfRangeException(nameof(code), "page 1–8");
        if (code.PrintId is < 0 or > MaxPrintId) throw new ArgumentOutOfRangeException(nameof(code), "printout id 0–1023");
        var data = new List<bool>(17);
        Push(data, form, 4); Push(data, code.Page - 1, 3); Push(data, code.PrintId, 10);
        var bits = new bool[Cells];
        bits[0] = true; bits[^1] = true;
        for (var i = 0; i < 17; i++) bits[1 + i] = data[i];
        var crc = Crc5(data);
        for (var i = 0; i < 5; i++) bits[18 + i] = (crc >> (4 - i) & 1) == 1;
        return bits;
    }

    public static PageCode? Decode(IReadOnlyList<bool> bits)
    {
        if (bits.Count != Cells || !bits[0] || !bits[^1]) return null;
        var data = bits.Skip(1).Take(17).ToList();
        var crc = 0;
        for (var i = 0; i < 5; i++) crc = crc << 1 | (bits[18 + i] ? 1 : 0);
        if (crc != Crc5(data)) return null;
        var form = Take(data, 0, 4); var page = Take(data, 4, 3) + 1; var printId = Take(data, 7, 10);
        var id = Numbers.FirstOrDefault(kv => kv.Value == form);
        return id.Value == 0 ? null : new PageCode(id.Key, page, printId);
    }

    /// <summary>
    /// The page code on a scanned page, trying it each way round (fed sideways or upside down); null when the page
    /// has none or it can't be read (a corner cut off, a signature over the strip…).
    /// </summary>
    public static PageCode? Read(GrayImage image)
    {
        if (ScanMarks.FindCorners(image) is not { } corners) return null;
        var imageWide = image.Width > image.Height;
        for (var turn = 0; turn < 4; turn++)
        {
            var at = Enumerable.Range(0, 4).Select(i => corners[(i + turn) % 4]).ToArray();
            var wide = turn % 2 == 0 ? imageWide : !imageWide;
            var (pw, ph) = wide ? (11.0, 8.5) : (8.5, 11.0);
            Homography h;
            try { h = Homography.FromPoints(ScanMarks.Corners(pw, ph), at); }
            catch (InvalidOperationException) { continue; }
            var bits = CellsAt(ph)
                .Select(c => ScanMarks.Ink(image, h, c.X + ScanMarks.CellSize * 0.25, c.Y + ScanMarks.CellSize * 0.25,
                    ScanMarks.CellSize * 0.5, ScanMarks.CellSize * 0.5) > 0.5)
                .ToList();
            if (Decode(bits) is { } code) return code;
        }
        return null;
    }

    /// <summary>The marks for one page, as HTML (absolutely placed inside the page's sheet).</summary>
    public static string MarksHtml(PageCode code)
    {
        static string In(double inches) => inches.ToString("0.###", CultureInfo.InvariantCulture) + "in";
        var sb = new StringBuilder("<div class=\"scan-code page-code\" aria-hidden=\"true\">");
        var inset = In(ScanMarks.Inset); var size = In(ScanMarks.Size);
        sb.Append($"<i style=\"left:{inset}; top:{inset}; width:{size}; height:{size}\"></i>");
        sb.Append($"<i style=\"right:{inset}; top:{inset}; width:{size}; height:{size}\"></i>");
        sb.Append($"<i style=\"right:{inset}; bottom:{inset}; width:{size}; height:{size}\"></i>");
        sb.Append($"<i style=\"left:{inset}; bottom:{inset}; width:{size}; height:{size}\"></i>");
        var bits = Encode(code);
        for (var k = 0; k < bits.Length; k++)
            if (bits[k])
                sb.Append($"<i style=\"left:{In(Start + k * ScanMarks.CellPitch)}; bottom:{In(ScanMarks.Center - ScanMarks.CellSize / 2)}; width:{In(ScanMarks.CellSize)}; height:{In(ScanMarks.CellSize)}\"></i>");
        return sb.Append("</div>").ToString();
    }

    /// <summary>The marker the packet document puts before each form's pages.</summary>
    public static string FormMarker(FormId f) => $"<i data-fi-form=\"{f}\" hidden></i>";

    /// <summary>
    /// Goes through a rendered packet's pages (each <c>&lt;div class="sheet…"&gt;</c> is one printed page) and returns
    /// which form and page each is. With <paramref name="printIdOf"/>, the pages of forms with page codes get their
    /// marks, carrying that form's printout id (null: no marks).
    /// </summary>
    public static (string Html, IReadOnlyList<PageRef?> Pages) Mark(string html, Func<FormId, int?>? printIdOf)
    {
        var pages = new List<PageRef?>();
        var sb = new StringBuilder(html.Length + 4096);
        FormId? form = null;
        var pageInForm = 0;
        var i = 0;
        while (i < html.Length)
        {
            var marker = html.IndexOf("data-fi-form=\"", i, StringComparison.Ordinal);
            var sheet = html.IndexOf("<div class=\"sheet", i, StringComparison.Ordinal);
            if (sheet < 0) { sb.Append(html, i, html.Length - i); break; }
            if (marker >= 0 && marker < sheet)
            {
                var end = html.IndexOf('"', marker + 14);
                form = Enum.TryParse<FormId>(html[(marker + 14)..end], out var f) ? f : null;
                pageInForm = 0;
                sb.Append(html, i, end - i);
                i = end;
                continue;
            }
            var close = html.IndexOf('>', sheet);
            sb.Append(html, i, close + 1 - i);
            i = close + 1;
            pageInForm++;
            if (form is not { } current) { pages.Add(null); continue; } // a page before any form marker (not expected)
            pages.Add(new PageRef(current, pageInForm));
            if (HasPageCodes(current) && pageInForm <= MaxPage && printIdOf?.Invoke(current) is { } printId)
                sb.Append(MarksHtml(new PageCode(current, pageInForm, printId)));
        }
        return (sb.ToString(), pages);
    }

    private static void Push(List<bool> bits, int value, int count)
    {
        for (var i = count - 1; i >= 0; i--) bits.Add((value >> i & 1) == 1);
    }

    private static int Take(List<bool> bits, int from, int count)
    {
        var v = 0;
        for (var i = 0; i < count; i++) v = v << 1 | (bits[from + i] ? 1 : 0);
        return v;
    }

    /// <summary>CRC-5 (x⁵ + x² + 1) of the bits, start 0b11111.</summary>
    private static int Crc5(IEnumerable<bool> bits)
    {
        var crc = 0x1F;
        foreach (var b in bits)
        {
            var top = (crc >> 4 & 1) == 1;
            crc = crc << 1 & 0x1F;
            if (top ^ b) crc ^= 0x05;
        }
        return crc;
    }
}
