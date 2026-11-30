using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace Finance.Tests;

/// <summary>
/// Generated pictures for the tests (SEC-06: no real brand logo is in this repository). <c>Png</c>, <c>Jpeg</c> and <c>Webp*</c> are headers with the size a
/// test wants and padding to a size: what <c>PictureCheck</c> reads. <see cref="RealPng"/> is a whole picture a browser can draw.
/// </summary>
internal static class Images
{
    public static byte[] Png(int width, int height, int padTo = 0)
    {
        var bytes = new List<byte> { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R' };
        bytes.AddRange(Be32(width)); bytes.AddRange(Be32(height));
        bytes.AddRange(new byte[] { 8, 2, 0, 0, 0, 0, 0, 0, 0 });
        return Pad(bytes, padTo);
    }

    public static byte[] Jpeg(int width, int height, int padTo = 0)
    {
        var bytes = new List<byte> { 0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x04, 0x4A, 0x46,                         // an APP0 segment first, as a real file has
                                     0xFF, 0xC0, 0x00, 0x0B, 0x08, (byte)(height >> 8), (byte)height, (byte)(width >> 8), (byte)width, 0x01, 0x01, 0x11, 0x00 };
        return Pad(bytes, padTo);
    }

    public static byte[] WebpLossy(int width, int height) => Webp("VP8 ", [0, 0, 0, 0x9D, 0x01, 0x2A, (byte)width, (byte)(width >> 8), (byte)height, (byte)(height >> 8)]);

    public static byte[] WebpLossless(int width, int height)
    {
        var (w, h) = (width - 1, height - 1);
        return Webp("VP8L", [0x2F, (byte)w, (byte)(((w >> 8) & 0x3F) | ((h & 0x03) << 6)), (byte)(h >> 2), (byte)((h >> 10) & 0x0F), 0, 0, 0, 0, 0]);
    }

    public static byte[] WebpExtended(int width, int height)
    {
        var (w, h) = (width - 1, height - 1);
        return Webp("VP8X", [0, 0, 0, 0, (byte)w, (byte)(w >> 8), (byte)(w >> 16), (byte)h, (byte)(h >> 8), (byte)(h >> 16)]);
    }

    private static byte[] Webp(string chunk, byte[] payload)
    {
        var bytes = new List<byte>();
        bytes.AddRange("RIFF"u8.ToArray()); bytes.AddRange(new byte[4]); bytes.AddRange("WEBP"u8.ToArray());
        bytes.AddRange(Encoding.ASCII.GetBytes(chunk)); bytes.AddRange(new byte[4]); bytes.AddRange(payload);
        return [.. bytes];
    }

    public const string Svg = "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"128\" height=\"128\"><circle cx=\"64\" cy=\"64\" r=\"60\"/></svg>";
    public static byte[] Gif => [.. "GIF89a"u8.ToArray(), 64, 0, 64, 0, 0, 0, 0];

    /// <summary>A whole PNG a browser can draw: a flat colour, <paramref name="side"/> pixels square.</summary>
    public static byte[] RealPng(int side, byte red = 40, byte green = 120, byte blue = 200)
    {
        var raw = new byte[side * (1 + side * 3)];
        for (var y = 0; y < side; y++)
            for (var x = 0; x < side; x++) { var at = y * (1 + side * 3) + 1 + x * 3; raw[at] = red; raw[at + 1] = green; raw[at + 2] = blue; }
        using var compressed = new MemoryStream();
        using (var z = new ZLibStream(compressed, CompressionLevel.Optimal, true)) z.Write(raw);
        using var png = new MemoryStream();
        png.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        Chunk(png, "IHDR", [.. Be32(side), .. Be32(side), 8, 2, 0, 0, 0]);
        Chunk(png, "IDAT", compressed.ToArray());
        Chunk(png, "IEND", []);
        return png.ToArray();
    }

    private static void Chunk(Stream to, string type, byte[] data)
    {
        to.Write(Be32(data.Length));
        var body = new byte[4 + data.Length];
        Encoding.ASCII.GetBytes(type).CopyTo(body, 0); data.CopyTo(body, 4);
        to.Write(body);
        to.Write(Be32((int)Crc32(body)));
    }

    private static uint Crc32(byte[] data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in data)
        {
            crc ^= b;
            for (var k = 0; k < 8; k++) crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
        }
        return ~crc;
    }

    private static byte[] Be32(int v) { var b = new byte[4]; BinaryPrimitives.WriteInt32BigEndian(b, v); return b; }

    private static byte[] Pad(List<byte> bytes, int to)
    {
        while (bytes.Count < to) bytes.Add(0);
        return [.. bytes];
    }
}
