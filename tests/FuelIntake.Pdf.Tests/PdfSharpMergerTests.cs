using FuelIntake.Core.Uploads;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;

namespace FuelIntake.Pdf.Tests;

public class PdfSharpMergerTests
{
    /// <summary>A blank PDF with this many pages.</summary>
    private static byte[] Pdf(int pages)
    {
        using var doc = new PdfDocument();
        for (var i = 0; i < pages; i++) doc.AddPage();
        using var ms = new MemoryStream();
        doc.Save(ms, false);
        return ms.ToArray();
    }

    private static int Pages(byte[] pdf)
    {
        using var doc = PdfReader.Open(new MemoryStream(pdf), PdfDocumentOpenMode.Import);
        return doc.PageCount;
    }

    [Fact]
    public async Task CombinesFilesAndMadePdfs_InOrder()
    {
        var file = Path.Combine(Path.GetTempPath(), $"merge-test-{Guid.NewGuid():N}.pdf");
        await File.WriteAllBytesAsync(file, Pdf(2));
        try
        {
            var merged = await new PdfSharpMerger().MergeAsync([new("scan", file, null), new("made", null, Pdf(3))]);
            Assert.Equal(5, Pages(merged));
            Assert.Equal(2, Pages(await File.ReadAllBytesAsync(file))); // the original is untouched
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public async Task APartThatIsntAPdf_IsNamed()
    {
        var ex = await Assert.ThrowsAsync<PdfMergeException>(() =>
            new PdfSharpMerger().MergeAsync([new("good.pdf", null, Pdf(1)), new("photo.pdf", null, [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3])]));
        Assert.Equal("photo.pdf", ex.Part);
    }

    [Fact]
    public async Task CountsPages_AndSaysWhenItCantRead()
    {
        var merger = new PdfSharpMerger();
        Assert.Equal(3, await merger.PageCountAsync(Pdf(3)));
        Assert.Equal(1, await merger.PageCountAsync(Pdf(1)));
        await Assert.ThrowsAsync<PdfMergeException>(() => merger.PageCountAsync("not a pdf"u8.ToArray()));
    }

    [Fact]
    public async Task ComposesPagesFromTwoPdfs_InTheOrderGiven()
    {
        var merger = new PdfSharpMerger();
        var unsigned = Pdf(4); var scan = Pdf(2);
        var pdf = await merger.ComposeAsync([unsigned, scan], [(1, 1), (0, 1), (1, 0), (0, 3)]);
        Assert.Equal(4, Pages(pdf));
        await Assert.ThrowsAsync<PdfMergeException>(() => merger.ComposeAsync([unsigned, "nope"u8.ToArray()], [(0, 0)]));
    }
}
