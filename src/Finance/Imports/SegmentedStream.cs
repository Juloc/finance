namespace Finance.Imports;

/// <summary>
/// A stream that is written once from the front and then read from the start, kept in segments below the large object heap's limit instead of one array.
/// The sealed plan of a hundred thousand rows is tens of megabytes: collected from its pieces into one array it stood twice in memory (the pieces, then the
/// copy), and a growing array copies itself at every doubling. Here a piece is written as it is made and the whole is handed to the database as a stream.
/// </summary>
internal sealed class SegmentedStream : Stream
{
    private const int SegmentSize = 64 * 1024;
    private readonly List<byte[]> segments = [];
    private long length, position;

    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => true;
    public override long Length => length;
    public override long Position { get => position; set => position = value; }

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        while (!buffer.IsEmpty)
        {
            if (length == (long)segments.Count * SegmentSize) segments.Add(new byte[SegmentSize]);
            var offset = (int)(length % SegmentSize);
            var n = Math.Min(buffer.Length, SegmentSize - offset);
            buffer[..n].CopyTo(segments[^1].AsSpan(offset));
            buffer = buffer[n..];
            length += n;
        }
    }

    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        var read = 0;
        while (!buffer.IsEmpty && position < length)
        {
            var offset = (int)(position % SegmentSize);
            var n = (int)Math.Min(Math.Min(buffer.Length, SegmentSize - offset), length - position);
            segments[(int)(position / SegmentSize)].AsSpan(offset, n).CopyTo(buffer);
            buffer = buffer[n..];
            position += n;
            read += n;
        }
        return read;
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override long Seek(long offset, SeekOrigin origin) =>
        position = origin switch { SeekOrigin.Begin => offset, SeekOrigin.Current => position + offset, _ => length + offset };

    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Flush() { }
}
