using FuelIntake.Core.Uploads;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;

namespace FuelIntake.Pdf;

/// <summary>Combines PDFs page by page with PDFsharp. The parts are only read; nothing is changed in them.</summary>
public sealed class PdfSharpMerger : IPdfMerger
{
    public async Task<byte[]> MergeAsync(IReadOnlyList<PdfPart> parts, CancellationToken ct = default)
    {
        if (parts.Count == 0) throw new ArgumentException("Nothing to combine.", nameof(parts));
        using var output = new PdfDocument();
        foreach (var part in parts)
        {
            ct.ThrowIfCancellationRequested();
            var bytes = part.Content ?? await File.ReadAllBytesAsync(part.Location ?? throw new ArgumentException("A part needs a file or content."), ct);
            PdfDocument input;
            try { input = PdfReader.Open(new MemoryStream(bytes), PdfDocumentOpenMode.Import); }
            catch (Exception ex) { throw new PdfMergeException(part.Label, Reason(ex)); }
            using (input)
            {
                foreach (var page in input.Pages) output.AddPage(page);
            }
        }
        using var ms = new MemoryStream();
        output.Save(ms, false);
        return ms.ToArray();
    }

    public Task<int> PageCountAsync(byte[] pdf, CancellationToken ct = default)
    {
        try
        {
            using var doc = PdfReader.Open(new MemoryStream(pdf), PdfDocumentOpenMode.Import);
            return Task.FromResult(doc.PageCount);
        }
        catch (Exception ex) { throw new PdfMergeException("The PDF", Reason(ex)); }
    }

    public Task<byte[]> ComposeAsync(IReadOnlyList<byte[]> sources, IReadOnlyList<(int Source, int Page)> pages, CancellationToken ct = default)
    {
        if (pages.Count == 0) throw new ArgumentException("No pages.", nameof(pages));
        var docs = new List<PdfDocument>();
        try
        {
            for (var i = 0; i < sources.Count; i++)
            {
                try { docs.Add(PdfReader.Open(new MemoryStream(sources[i]), PdfDocumentOpenMode.Import)); }
                catch (Exception ex) { throw new PdfMergeException(i == 0 ? "The PDF" : "The scan", Reason(ex)); }
            }
            using var output = new PdfDocument();
            foreach (var (source, page) in pages)
            {
                ct.ThrowIfCancellationRequested();
                output.AddPage(docs[source].Pages[page]);
            }
            using var ms = new MemoryStream();
            output.Save(ms, false);
            return Task.FromResult(ms.ToArray());
        }
        finally { foreach (var d in docs) d.Dispose(); }
    }

    private static string Reason(Exception ex) =>
        ex.Message.Contains("password", StringComparison.OrdinalIgnoreCase) || ex.Message.Contains("encrypt", StringComparison.OrdinalIgnoreCase)
            ? "it's password-protected"
            : "it isn't a PDF this app can read (" + ex.Message + ")";
}
