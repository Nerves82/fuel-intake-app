using System.IO.Compression;
using FuelIntake.Core.Import;
using FuelIntake.Core.Model;
using FuelIntake.Core.Packets;
using Xunit;

namespace FuelIntake.Core.Tests;

public class PageCodeTests
{
    private static readonly StaffStamp Pat = new("Pat Example", "pat.example@example.org");
    private static readonly DateTimeOffset At = new(2026, 12, 4, 10, 0, 0, TimeSpan.Zero);

    /// <summary>A fake scan: the page's marks drawn at 150 dpi, tilted, shrunk and offset, turned a number of quarter turns.</summary>
    private static GrayImage Scan(PageCode? code, bool wide, int quarterTurns = 0, double degrees = 1.3, IEnumerable<(double X, double Y, double W, double H)>? ink = null)
    {
        double pw = wide ? 11 : 8.5, ph = wide ? 8.5 : 11, dpi = 150, scale = 0.97;
        var rects = new List<(double X, double Y, double W, double H)>(ink ?? []);
        if (code is not null)
        {
            foreach (var (x, y) in ScanMarks.Corners(pw, ph)) rects.Add((x - ScanMarks.Size / 2, y - ScanMarks.Size / 2, ScanMarks.Size, ScanMarks.Size));
            var bits = PageCodes.Encode(code); var cells = PageCodes.CellsAt(ph).ToList();
            for (var i = 0; i < bits.Length; i++) if (bits[i]) rects.Add((cells[i].X, cells[i].Y, ScanMarks.CellSize, ScanMarks.CellSize));
        }
        var tw = quarterTurns % 2 == 0 ? pw : ph; var th = quarterTurns % 2 == 0 ? ph : pw;
        int w = (int)(tw * dpi), h = (int)(th * dpi);
        var px = new byte[w * h];
        var a = degrees * Math.PI / 180; var cos = Math.Cos(a); var sin = Math.Sin(a);
        for (var y = 0; y < h; y++)
        for (var x = 0; x < w; x++)
        {
            double u = x / dpi - tw / 2, v = y / dpi - th / 2;
            (u, v) = ((u * cos + v * sin) / scale, (-u * sin + v * cos) / scale);
            for (var t = 0; t < quarterTurns; t++) (u, v) = (v, -u);
            u += pw / 2; v += ph / 2;
            px[y * w + x] = rects.Any(r => u >= r.X && u <= r.X + r.W && v >= r.Y && v <= r.Y + r.H) ? (byte)25 : (byte)240;
        }
        return new GrayImage(w, h, px);
    }

    [Fact]
    public void Codes_RoundTrip_AndMisreadsAreRejected()
    {
        foreach (var f in new[] { FormId.IntakePage1, FormId.IntakePage2, FormId.Application, FormId.IncomeExpense })
        foreach (var page in new[] { 1, 2, 8 })
        foreach (var id in new[] { 0, 1, 517, PageCodes.MaxPrintId })
            Assert.Equal(new PageCode(f, page, id), PageCodes.Decode(PageCodes.Encode(new PageCode(f, page, id))));

        var bits = PageCodes.Encode(new PageCode(FormId.Application, 1, 300));
        for (var i = 1; i < PageCodes.Cells - 1; i++)
        {
            var one = (bool[])bits.Clone(); one[i] = !one[i];
            Assert.Null(PageCodes.Decode(one));                         // any single misread cell is caught
        }
        Assert.Null(PageCodes.Decode(bits.Reverse().ToArray()));      // read backwards (upside down)
        Assert.Throws<ArgumentException>(() => PageCodes.Encode(new PageCode(FormId.Access, 1, 1)));
        Assert.False(PageCodes.HasPageCodes(FormId.EligibilityReview201SF)); // the state's form keeps its corners clear
    }

    [Theory]
    [InlineData(FormId.Application, false, 0)]
    [InlineData(FormId.Application, false, 2)]
    [InlineData(FormId.IntakePage1, true, 0)]
    [InlineData(FormId.IntakePage1, true, 1)]
    [InlineData(FormId.IncomeExpense, false, 3)]
    public void ReadsTheCodeOffAScan_HoweverThePageWasFed(FormId form, bool wide, int turns)
    {
        var code = new PageCode(form, 1, 742);
        Assert.Equal(code, PageCodes.Read(Scan(code, wide, turns)));
    }

    [Fact]
    public void APageWithoutACode_ReadsAsNone()
    {
        Assert.Null(PageCodes.Read(Scan(null, false, ink: [(1, 1, 6, 0.3), (1, 9, 5, 0.02)])));
    }

    [Fact]
    public void Mark_GivesEachPageItsFormAndPage_AndCodesOnlyTheFormsWithThem()
    {
        var html = "<html><body>" + PageCodes.FormMarker(FormId.Application) + "<div class=\"sheet app\">A</div>"
            + PageCodes.FormMarker(FormId.Access) + "<div class=\"sheet\">B</div>"
            + PageCodes.FormMarker(FormId.EligibilityReview201SF) + "<div class=\"sheet state-form\">1</div><div class=\"sheet state-form\">2</div>"
            + "</body></html>";
        var (marked, pages) = PageCodes.Mark(html, _ => 99);
        Assert.Equal("Application:1|Access:1|EligibilityReview201SF:1|EligibilityReview201SF:2", string.Join("|", pages));
        Assert.Equal(1, marked.Split("page-code").Length - 1);         // only the Application page
        Assert.Contains("<div class=\"sheet app\"><div class=\"scan-code page-code\"", marked);
        var (plain, _) = PageCodes.Mark(html, null);
        Assert.DoesNotContain("page-code", plain);
    }

    private static SignatureRecord Waiting(IntakeRecord r, string file, int printId, params string[] map)
    {
        Signing.Printed(r, file, map.Select(m => PageRef.Parse(m)!.Form).Distinct(), map.Length, Pat, At, printId, map.Select(PageRef.Parse).ToList());
        return Signing.Find(r, file)!;
    }

    [Fact]
    public void SignedPages_GoToTheirOwnPrintout_OthersAreExplained()
    {
        var r = new IntakeRecord { IsTestData = true };
        var intake = Waiting(r, "intake.pdf", 11, "IntakePage1:1", "IntakePage2:1");
        var app = Waiting(r, "fuel.pdf", 22, "Application:1", "Access:1", "IncomeExpense:1", "FuelOrder:1");
        var scan = new ScannedPage[]
        {
            new(0, new PageCode(FormId.IncomeExpense, 1, 22), false),
            new(1, new PageCode(FormId.IntakePage1, 1, 11), false),
            new(2, null, true),                                             // blank back
            new(3, new PageCode(FormId.Application, 1, 5), false),          // an older printout
            new(4, null, false),                                            // 201SF, or unreadable
            new(5, new PageCode(FormId.IntakePage1, 1, 11), false),         // the same page twice
        };
        var plan = SignedPages.Plan(scan, [intake, app]);
        Assert.Equal("0>fuel.pdf:3|1>intake.pdf:1", string.Join("|", plan.Placed.OrderBy(p => p.ScanPage).Select(p => $"{p.ScanPage}>{p.FileName}:{p.TargetPage}")));
        Assert.Equal([2, 3, 4, 5], plan.LeftOut.Select(l => l.ScanPage).Order().ToArray());
        Assert.True(plan.LeftOut.Single(l => l.ScanPage == 2).Blank);
        Assert.Contains("another printout", plan.LeftOut.Single(l => l.ScanPage == 3).Reason);
        Assert.Contains("Same page", plan.LeftOut.Single(l => l.ScanPage == 5).Reason);
        // places a page can go by hand: the pages the client signs (not ACCESS or the Fuel Order)
        Assert.Equal("intake.pdf|1,intake.pdf|2,fuel.pdf|1,fuel.pdf|3", string.Join(",", plan.Spots.Select(s => s.Key)));
        Assert.StartsWith("Income/Expense Worksheet: page 3 of fuel.pdf", plan.Spots.Single(s => s.Key == "fuel.pdf|3").Label);
    }

    [Fact]
    public void ComposingKeepsTheUnsignedPages_AndSigningCompletesWhenEverySignaturePageIsIn()
    {
        var placements = new[] { new PagePlacement(4, "fuel.pdf", 3, ""), new PagePlacement(0, "fuel.pdf", 1, "") };
        Assert.Equal([(true, 0), (false, 1), (true, 4), (false, 3)], SignedPages.Compose(4, placements).ToArray());

        var r = new IntakeRecord { IsTestData = true };
        var app = Waiting(r, "fuel.pdf", 22, "Application:1", "Access:1", "IncomeExpense:1", "FuelOrder:1");
        Assert.False(SignedPages.Apply(r, "fuel.pdf", [1], Pat, At));
        Assert.Equal([3], SignedPages.StillToSign(app).ToArray());
        Assert.True(Signing.IsWaiting(r, "fuel.pdf"));
        Assert.Equal(SignedPages.SignedPagesAction, r.Activity[^1].Action);
        Assert.True(SignedPages.Apply(r, "fuel.pdf", [3], Pat, At));
        Assert.True(Signing.IsSigned(r, "fuel.pdf"));
        Assert.Equal(Signing.SignedAction, r.Activity[^1].Action);
    }

    [Fact]
    public void A201SFCanBeMarkedSigned_WhenOnlySomeOfItsPagesAreSigned()
    {
        var r = new IntakeRecord { IsTestData = true };
        Waiting(r, "201sf.pdf", 7, "EligibilityReview201SF:1", "EligibilityReview201SF:2", "EligibilityReview201SF:3");
        SignedPages.Apply(r, "201sf.pdf", [3], Pat, At);
        Assert.True(Signing.IsWaiting(r, "201sf.pdf"));
        Signing.MarkSigned(r, "201sf.pdf", Pat, At);
        Assert.True(Signing.IsSigned(r, "201sf.pdf"));
    }

    [Fact]
    public void APdfSavedWithoutAPageMap_TakesPagesByHand()
    {
        var r = new IntakeRecord { IsTestData = true };
        Signing.Printed(r, "old.pdf", [FormId.Application], 2, Pat, At);           // before page codes
        var s = Signing.Find(r, "old.pdf")!;
        Assert.Null(s.PrintId);
        Assert.Equal([1, 2], SignedPages.SignaturePages(s).ToArray());
        Signing.Printed(r, "odd.pdf", [FormId.Application], 3, Pat, At, 9, [new PageRef(FormId.Application, 1)]); // count doesn't match
        Assert.Empty(Signing.Find(r, "odd.pdf")!.PageMap);
    }

    [Fact]
    public void BlankPages_AreTold()
    {
        Assert.True(SignedPages.IsBlank(Scan(null, false)));
        Assert.False(SignedPages.IsBlank(Scan(null, false, ink: [(1, 1, 6.5, 0.4), (1, 2, 6.5, 0.4), (1, 3, 6.5, 0.4)])));
    }

    [Fact]
    public void Thumbnails_AreValidGreyPngs()
    {
        var png = GrayPng.Thumbnail(Scan(new PageCode(FormId.Application, 1, 3), false), 200);
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }, png[..8]);
        int w = png[16] << 24 | png[17] << 16 | png[18] << 8 | png[19], h = png[20] << 24 | png[21] << 16 | png[22] << 8 | png[23];
        Assert.True(w <= 200 && h <= 200 && h > w);
        var idatLen = png[33] << 24 | png[34] << 16 | png[35] << 8 | png[36];
        using var z = new ZLibStream(new MemoryStream(png, 41, idatLen), CompressionMode.Decompress);
        using var rows = new MemoryStream(); z.CopyTo(rows);
        Assert.Equal(h * (w + 1), rows.Length);
        Assert.Equal("IEND", System.Text.Encoding.ASCII.GetString(png, png.Length - 8, 4));
    }
}
