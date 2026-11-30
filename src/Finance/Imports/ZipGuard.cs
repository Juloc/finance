using System.Buffers.Binary;

namespace Finance.Imports;

/// <summary>
/// What every reader of a ZIP shares (ARCHITECTURE 5, 18.4): the end record read before the directory is, and a part that is unpacked through a cap of the size it declares.
/// The XLSX of Finanzguru and the export of a person both come through here, so the limits cannot drift apart.
/// </summary>
public static class ZipGuard
{
    /// <summary>What the end record of a ZIP says: its entries, the size of its directory and where that starts, and where the end record itself stands.</summary>
    public readonly record struct End(int Entries, long Size, long Start, long At);

    /// <summary>
    /// The end record of a ZIP, read before <see cref="System.IO.Compression.ZipArchive"/> reads the whole directory into memory; null when there is none. ZIP64 (which an export never needs)
    /// has marker values that no limit lets through. <paramref name="tail"/> is the end of the file (at least its last 22 plus 65 535 bytes, or all of it) and
    /// <paramref name="tailStart"/> where in the file it begins, so the positions are the file's own.
    /// </summary>
    public static End? EndRecord(ReadOnlySpan<byte> tail, long tailStart)
    {
        // the end record is 22 bytes plus a comment of at most 65 535, at the very end
        for (var i = tail.Length - 22; i >= Math.Max(0, tail.Length - 22 - ushort.MaxValue); i--)
            if (BinaryPrimitives.ReadUInt32LittleEndian(tail[i..]) == 0x06054b50)
                return new(BinaryPrimitives.ReadUInt16LittleEndian(tail[(i + 10)..]), BinaryPrimitives.ReadUInt32LittleEndian(tail[(i + 12)..]), BinaryPrimitives.ReadUInt32LittleEndian(tail[(i + 16)..]), tailStart + i);
        return null;
    }

    /// <summary>The end record of a ZIP in a stream that can seek: only its last 64 KB are read.</summary>
    public static End? EndRecord(Stream file)
    {
        var length = file.Length;
        var size = (int)Math.Min(length, 22 + ushort.MaxValue);
        var tail = new byte[size];
        file.Position = length - size;
        file.ReadExactly(tail);
        file.Position = 0;
        return EndRecord(tail, length - size);
    }

    /// <summary>A part of the ZIP as it is unpacked, refused as soon as it gives more bytes than its entry declares: the declared size is what the limits checked.</summary>
    public sealed class CappedStream(Stream inner, long max) : Stream
    {
        private long _read;

        public override int Read(byte[] buffer, int offset, int count) => Count(inner.Read(buffer, offset, count));
        public override int Read(Span<byte> buffer) => Count(inner.Read(buffer));

        private int Count(int n) => (_read += n) > max ? throw new InvalidDataException("A part of the ZIP is larger than it declares.") : n;

        protected override void Dispose(bool disposing)
        {
            if (disposing) inner.Dispose();
            base.Dispose(disposing);
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
