using System.IO.Compression;

namespace FuelIntake.Core.Import;

/// <summary>A small grey PNG of a scanned page (the review screen's thumbnails), written without an image library.</summary>
public static class GrayPng
{
    /// <summary>The image shrunk to fit <paramref name="maxSide"/> pixels, as PNG bytes.</summary>
    public static byte[] Thumbnail(GrayImage image, int maxSide = 220)
    {
        var f = Math.Max(1, (int)Math.Ceiling(Math.Max(image.Width, image.Height) / (double)maxSide));
        return Encode(image.Shrink(f));
    }

    public static byte[] Encode(GrayImage image)
    {
        using var raw = new MemoryStream();
        using (var z = new ZLibStream(raw, CompressionLevel.Fastest, leaveOpen: true))
            for (var y = 0; y < image.Height; y++)
            {
                z.WriteByte(0); // no filter
                z.Write(image.Pixels, y * image.Width, image.Width);
            }
        using var png = new MemoryStream();
        png.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        var ihdr = new byte[13];
        BigEndian(ihdr, 0, image.Width); BigEndian(ihdr, 4, image.Height);
        ihdr[8] = 8; ihdr[9] = 0; // 8-bit greyscale
        Chunk(png, "IHDR", ihdr);
        Chunk(png, "IDAT", raw.ToArray());
        Chunk(png, "IEND", []);
        return png.ToArray();
    }

    private static void Chunk(Stream s, string type, byte[] data)
    {
        var len = new byte[4]; BigEndian(len, 0, data.Length); s.Write(len);
        var typeAndData = new byte[4 + data.Length];
        for (var i = 0; i < 4; i++) typeAndData[i] = (byte)type[i];
        data.CopyTo(typeAndData, 4);
        s.Write(typeAndData);
        var crc = new byte[4]; BigEndian(crc, 0, (int)Crc32(typeAndData)); s.Write(crc);
    }

    private static void BigEndian(byte[] b, int at, int v) { b[at] = (byte)(v >> 24); b[at + 1] = (byte)(v >> 16); b[at + 2] = (byte)(v >> 8); b[at + 3] = (byte)v; }

    private static readonly uint[] Table = Enumerable.Range(0, 256).Select(n =>
    {
        var c = (uint)n;
        for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
        return c;
    }).ToArray();

    private static uint Crc32(byte[] data)
    {
        var c = 0xFFFFFFFFu;
        foreach (var b in data) c = Table[(c ^ b) & 0xFF] ^ (c >> 8);
        return c ^ 0xFFFFFFFFu;
    }
}

/// <summary>A PDF's pages as images (desktop: Windows' PDF renderer), for reading page codes off a scan.</summary>
public interface IPdfPageImages
{
    /// <summary>False where pages can't be rendered (the browser preview): signed pages are then placed by hand.</summary>
    bool Available { get; }

    Task<IReadOnlyList<GrayImage>> RenderAsync(byte[] pdf, CancellationToken ct = default);

    /// <summary>One page (0-based), for a thumbnail; null when there's no such page. Hosts can draw just that page, smaller.</summary>
    async Task<GrayImage?> PageAsync(byte[] pdf, int page, CancellationToken ct = default)
    {
        var all = await RenderAsync(pdf, ct);
        return page >= 0 && page < all.Count ? all[page] : null;
    }
}
