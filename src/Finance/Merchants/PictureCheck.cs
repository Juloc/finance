using System.Buffers.Binary;

namespace Finance.Merchants;

/// <summary>What <see cref="PictureCheck"/> found in a picture's own header: the type the signature says and the size in pixels.</summary>
public sealed record PictureFacts(string ContentType, int Width, int Height);

/// <summary>
/// The one check of a merchant's picture, for an upload and for a fetch alike (ARCHITECTURE 13.7). It reads the file's own header and nothing else: a PNG
/// (signature and <c>IHDR</c>), a JPEG (<c>FF D8</c> and the first frame marker), a WebP (<c>RIFF</c>…<c>WEBP</c> with <c>VP8 </c>, <c>VP8L</c> or <c>VP8X</c>). The
/// type is the one the signature says, never the name or a header; an SVG, a GIF or anything else is refused. Nothing is decoded or re-encoded (CODE-02):
/// the browser decodes the bytes, which is why the limits are on the header and on the size. A fetched logo is also held to a shape that reads in a small
/// circle (at least 64 px, not wider or taller than 1.25 : 1); a person's own upload is their choice.
/// </summary>
public static class PictureCheck
{
    public const int MaxBytes = 256 * 1024, MaxSide = 1024, MinFetchedSide = 64;
    public const double MaxFetchedRatio = 1.25;

    public static readonly string[] Refusals = ["picture.type_refused", "picture.too_large", "picture.dimensions", "picture.not_a_mark"];

    /// <summary>The facts of a picture, or the code of what is wrong with it.</summary>
    public static (PictureFacts? Facts, string? Refusal) Check(ReadOnlySpan<byte> bytes, bool fetched)
    {
        if (bytes.Length > MaxBytes) return (null, "picture.too_large");
        if (Read(bytes) is not { } facts) return (null, "picture.type_refused");
        if (facts.Width is < 1 or > MaxSide || facts.Height is < 1 or > MaxSide) return (null, "picture.dimensions");
        if (fetched && (Math.Min(facts.Width, facts.Height) < MinFetchedSide || (double)Math.Max(facts.Width, facts.Height) / Math.Min(facts.Width, facts.Height) > MaxFetchedRatio))
            return (null, "picture.not_a_mark");
        return (facts, null);
    }

    /// <summary>The type and size a header says, or null when it is not a PNG, a JPEG or a WebP.</summary>
    public static PictureFacts? Read(ReadOnlySpan<byte> b)
    {
        if (b.Length >= 24 && b[..8].SequenceEqual((byte[])[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]) && b[12..16].SequenceEqual("IHDR"u8))
            return new("image/png", (int)BinaryPrimitives.ReadUInt32BigEndian(b[16..]), (int)BinaryPrimitives.ReadUInt32BigEndian(b[20..]));
        if (b.Length >= 4 && b[0] == 0xFF && b[1] == 0xD8) return Jpeg(b);
        if (b.Length >= 30 && b[..4].SequenceEqual("RIFF"u8) && b[8..12].SequenceEqual("WEBP"u8)) return Webp(b);
        return null;
    }

    private static PictureFacts? Jpeg(ReadOnlySpan<byte> b)
    {
        var at = 2;
        while (at + 4 <= b.Length)
        {
            if (b[at] != 0xFF) return null;
            var marker = b[at + 1];
            if (marker == 0xFF) { at++; continue; }                               // fill bytes
            if (marker is 0xD8 or 0x01 or >= 0xD0 and <= 0xD7) { at += 2; continue; }   // markers without a length
            if (marker == 0xD9 || marker == 0xDA) return null;                    // the end, or the scan: no frame header came
            var length = BinaryPrimitives.ReadUInt16BigEndian(b[(at + 2)..]);
            if (marker is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC)
                return at + 9 <= b.Length ? new("image/jpeg", BinaryPrimitives.ReadUInt16BigEndian(b[(at + 7)..]), BinaryPrimitives.ReadUInt16BigEndian(b[(at + 5)..])) : null;
            if (length < 2) return null;
            at += 2 + length;
        }
        return null;
    }

    private static PictureFacts? Webp(ReadOnlySpan<byte> b)
    {
        var chunk = b[12..16];
        if (chunk.SequenceEqual("VP8 "u8))
            return b[23] == 0x9D && b[24] == 0x01 && b[25] == 0x2A
                ? new("image/webp", BinaryPrimitives.ReadUInt16LittleEndian(b[26..]) & 0x3FFF, BinaryPrimitives.ReadUInt16LittleEndian(b[28..]) & 0x3FFF) : null;
        if (chunk.SequenceEqual("VP8L"u8))
            return b[20] == 0x2F
                ? new("image/webp", 1 + (b[21] | (b[22] & 0x3F) << 8), 1 + ((b[22] >> 6) | b[23] << 2 | (b[24] & 0x0F) << 10)) : null;
        if (chunk.SequenceEqual("VP8X"u8))
            return new("image/webp", 1 + (b[24] | b[25] << 8 | b[26] << 16), 1 + (b[27] | b[28] << 8 | b[29] << 16));
        return null;
    }
}
