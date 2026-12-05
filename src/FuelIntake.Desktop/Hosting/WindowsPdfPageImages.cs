using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using FuelIntake.Core.Import;
using Windows.Data.Pdf;
using Windows.Storage.Streams;

namespace FuelIntake.Desktop.Hosting;

/// <summary>A PDF's pages as grey images with Windows' own PDF renderer (for reading page codes off signed scans).</summary>
public sealed class WindowsPdfPageImages : IPdfPageImages
{
    /// <summary>Enough for the 0.1in code squares (15 pixels each) and a readable thumbnail; quick to render.</summary>
    private const double Dpi = 150;

    public bool Available => true;

    /// <summary>Just one page, at thumbnail size (the Forms tab's cards).</summary>
    public async Task<GrayImage?> PageAsync(byte[] pdf, int page, CancellationToken ct = default)
    {
        using var source = new InMemoryRandomAccessStream();
        await source.WriteAsync(pdf.AsBuffer());
        source.Seek(0);
        var doc = await PdfDocument.LoadFromStreamAsync(source);
        if (page < 0 || page >= doc.PageCount) return null;
        using var p = doc.GetPage((uint)page);
        using var stream = new InMemoryRandomAccessStream();
        await p.RenderToStreamAsync(stream, new PdfPageRenderOptions
        {
            DestinationWidth = (uint)Math.Round(p.Size.Width / 96 * 60),
            DestinationHeight = (uint)Math.Round(p.Size.Height / 96 * 60),
        });
        return await PaddleScanReader.GrayAsync(stream, null);
    }

    public async Task<IReadOnlyList<GrayImage>> RenderAsync(byte[] pdf, CancellationToken ct = default)
    {
        using var source = new InMemoryRandomAccessStream();
        await source.WriteAsync(pdf.AsBuffer());
        source.Seek(0);
        var doc = await PdfDocument.LoadFromStreamAsync(source);
        var pages = new List<GrayImage>();
        for (uint n = 0; n < doc.PageCount; n++)
        {
            ct.ThrowIfCancellationRequested();
            using var page = doc.GetPage(n);
            using var stream = new InMemoryRandomAccessStream();
            // page.Size is in 1/96 inch
            await page.RenderToStreamAsync(stream, new PdfPageRenderOptions
            {
                DestinationWidth = (uint)Math.Round(page.Size.Width / 96 * Dpi),
                DestinationHeight = (uint)Math.Round(page.Size.Height / 96 * Dpi),
            });
            pages.Add(await PaddleScanReader.GrayAsync(stream, null));
        }
        return pages;
    }
}

/// <summary>
/// PDFs only for printing (the pages to sign on their own): %LOCALAPPDATA%\FuelIntake\to-print, emptied at start-up,
/// opened in the PDF viewer to print. They hold client details, so they don't stay.
/// </summary>
public sealed class LocalPrintFiles(string appDataFolder) : FuelIntake.Core.Hosting.IPrintFiles
{
    private string Folder => Path.Combine(appDataFolder, "to-print");

    public async Task OpenAsync(string fileName, byte[] pdf, CancellationToken ct = default)
    {
        Directory.CreateDirectory(Folder);
        var path = Path.Combine(Folder, Path.GetFileName(fileName));
        if (File.Exists(path)) File.SetAttributes(path, FileAttributes.Normal);
        await File.WriteAllBytesAsync(path, pdf, ct);
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true });
    }

    /// <summary>At start-up: last session's print-only PDFs go.</summary>
    public void Clear()
    {
        try
        {
            if (!Directory.Exists(Folder)) return;
            foreach (var f in Directory.GetFiles(Folder))
            {
                try { File.SetAttributes(f, FileAttributes.Normal); File.Delete(f); }
                catch (IOException) { /* still open in the viewer: next time */ }
            }
        }
        catch (Exception ex) { StartupLog.Write("Couldn't clear the print-only PDFs.", ex); }
    }
}
