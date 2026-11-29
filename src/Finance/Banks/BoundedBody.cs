namespace Finance.Banks;

/// <summary>
/// An answer of a provider is read through a bounded stream (review of phase B, finding 3): <c>MaxResponseContentBufferSize</c> only limits an answer that
/// the client buffers itself, and these calls ask for the headers first, so a provider (or whatever sits in its place) could otherwise send an answer as
/// large as memory. The limit is the same one the clients are configured with.
/// </summary>
public static class BoundedBody
{
    public const int Max = 16 * 1024 * 1024;

    /// <summary>The bytes of the body, or null when it is longer than <paramref name="max"/> (what was read so far is dropped).</summary>
    public static async Task<byte[]?> ReadAsync(HttpContent content, int max, CancellationToken ct)
    {
        if (content.Headers.ContentLength > max) return null;
        await using var stream = await content.ReadAsStreamAsync(ct);
        using var kept = new MemoryStream();
        var buffer = new byte[16 * 1024];
        int n;
        while ((n = await stream.ReadAsync(buffer, ct)) > 0)
        {
            if (kept.Length + n > max) return null;
            kept.Write(buffer, 0, n);
        }
        return kept.ToArray();
    }
}
