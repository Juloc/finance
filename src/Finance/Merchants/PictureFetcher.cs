using System.Globalization;
using System.Net;
using System.Net.Sockets;
using Base.Core;
using Finance.Banks;

namespace Finance.Merchants;

/// <summary>Resolves a host name to its addresses; the one place a name becomes an address, so a test can answer for it and the connection checks what it got.</summary>
public interface IAddressResolver
{
    Task<IPAddress[]> ResolveAsync(string host, CancellationToken ct);
}

public sealed class DnsAddressResolver : IAddressResolver
{
    public Task<IPAddress[]> ResolveAsync(string host, CancellationToken ct) => Dns.GetHostAddressesAsync(host, ct);
}

/// <summary>The connection was refused because an address is not a public one (or a redirect asked for something that is not allowed).</summary>
public sealed class AddressRefusedException(string message) : Exception(message);

/// <summary>
/// The HTTP handler of the logo fetch. Its <c>ConnectCallback</c> resolves the host itself, <b>refuses the connection unless every address it got is public</b>
/// (<see cref="PublicAddress"/>) and connects to the address it checked: a name that changes between a check and the connect (DNS rebinding) buys nothing.
/// No redirect is followed, no compressed answer is unpacked, no cookie is kept, no proxy is used.
/// </summary>
public class PublicHttp(IAddressResolver resolver)
{
    /// <summary>The handler of one fetch; a test answers for the network by overriding it.</summary>
    public virtual HttpMessageHandler Create() => new SocketsHttpHandler
    {
        AllowAutoRedirect = false, AutomaticDecompression = DecompressionMethods.None, UseCookies = false, UseProxy = false, ConnectTimeout = TimeSpan.FromSeconds(8),
        ConnectCallback = async (context, ct) =>
        {
            var addresses = await resolver.ResolveAsync(context.DnsEndPoint.Host, ct);
            if (addresses.Length == 0 || addresses.Any(a => !PublicAddress.Is(a))) throw new AddressRefusedException("The host is not on a public address.");
            var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(addresses[0], context.DnsEndPoint.Port, ct);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch { socket.Dispose(); throw; }
        },
    };
}

/// <summary>
/// "Logo holen" (ARCHITECTURE 13.7, DECISIONS "Merchant logos"): only on a person's action. The person types the website; the app builds the addresses of a fixed
/// list of icon paths on it, https and port 443 only, follows a redirect itself at most three times and puts every <c>Location</c> through the same rules,
/// reads at most 256 KB, and keeps a picture only when <see cref="PictureCheck"/> passes it as a fetched logo. Nothing of the person leaves: only the host is asked.
/// What fails is a code; no body, address or exception text of the other site leaves.
/// </summary>
public sealed class PictureFetcher(PublicHttp http, TimeProvider time, ILogger<PictureFetcher> log)
{
    public static readonly string[] Paths =
        ["/apple-touch-icon.png", "/apple-touch-icon-precomposed.png", "/android-chrome-512x512.png", "/android-chrome-192x192.png", "/favicon-196x196.png", "/favicon.png"];
    public const int MaxRedirects = 3, PerMinute = 10, AtOnce = 2;
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(1);
    public static readonly TimeSpan PerRequest = TimeSpan.FromSeconds(8), Overall = TimeSpan.FromSeconds(20);
    private static readonly string[] BadSuffixes = [".local", ".internal", ".localhost", ".test", ".invalid", ".lan"];
    public static readonly string[] Codes =
        ["picture.domain_invalid", "picture.address_refused", "picture.not_found", "picture.unreachable", "picture.too_large", "picture.type_refused", "picture.dimensions", "picture.not_a_mark", "picture.quota", "picture.fetch_off"];

    private readonly SemaphoreSlim _gate = new(AtOnce, AtOnce);
    private readonly Dictionary<Guid, Queue<DateTimeOffset>> _recent = [];
    private readonly HashSet<Guid> _running = [];

    /// <summary>The host of what a person typed, or null: cut to the host, lower case, punycode, with a dot, valid labels, no port, no user information, no IP address, no <c>localhost</c> and no private suffix.</summary>
    public static string? Host(string? typed)
    {
        var text = (typed ?? "").Trim();
        if (text.Length == 0 || text.Length > 300 || text.Any(char.IsControl) || text.Any(char.IsWhiteSpace)) return null;
        if (!text.Contains("://", StringComparison.Ordinal)) text = "https://" + text;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || uri.UserInfo.Length > 0 || !uri.IsDefaultPort) return null;
        return ValidHost(uri.IdnHost);
    }

    private static string? ValidHost(string host)
    {
        host = host.TrimEnd('.').ToLowerInvariant();
        if (host.Length is 0 or > 253 || host.StartsWith('[') || IPAddress.TryParse(host, out _) || host == "localhost") return null;
        string ascii;
        try { ascii = new IdnMapping().GetAscii(host); } catch (ArgumentException) { return null; }
        var labels = ascii.Split('.');
        if (labels.Length < 2 || ascii.Length > 253 || BadSuffixes.Any(s => ascii.EndsWith(s, StringComparison.Ordinal))) return null;
        foreach (var label in labels)
            if (label.Length is 0 or > 63 || label.StartsWith('-') || label.EndsWith('-') || !label.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-')) return null;
        return labels[^1].All(c => c is >= 'a' and <= 'z' or '-' || char.IsAsciiDigit(c)) && !labels[^1].All(char.IsAsciiDigit) ? ascii : null;
    }

    /// <summary>Fetches a logo for the website <paramref name="typed"/>: the bytes, what they are, and the host they came from; or the code of why not.</summary>
    public async Task<Result<(byte[] Bytes, PictureFacts Facts, string Host)>> FetchAsync(Guid userId, string? typed, CancellationToken ct) =>
        Host(typed) is { } host ? await FetchAsync(userId, host, [.. Paths.Select(p => new Uri($"https://{host}{p}"))], PerRequest, ct) : Error.Invalid("picture.domain_invalid", "That is not a website address.");

    /// <summary>Fetches the picture at one address of the app's own (a constant of the code, never something typed or read), under the same rules and limits; being the only one, it may take the whole time (some banks answer slowly).</summary>
    public Task<Result<(byte[] Bytes, PictureFacts Facts, string Host)>> FetchFixedAsync(Guid caller, Uri address, CancellationToken ct) => FetchAsync(caller, address.IdnHost, [address], Overall, ct);

    private async Task<Result<(byte[] Bytes, PictureFacts Facts, string Host)>> FetchAsync(Guid userId, string host, IReadOnlyList<Uri> addresses, TimeSpan each, CancellationToken ct)
    {
        if (!Allow(userId)) return Error.TooMany(60);
        // fair: one person holds at most one of the slots, so a person with many requests cannot keep every other person out
        lock (_running) if (!_running.Add(userId)) return Error.TooMany(10);
        if (!await _gate.WaitAsync(0, CancellationToken.None))
        {
            lock (_running) _running.Remove(userId);
            return Error.TooMany(10);
        }
        try
        {
            using var overall = new CancellationTokenSource(Overall, time);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, overall.Token);
            string? best = null;
            var unreachable = 0;
            foreach (var address in addresses)
            {
                var (found, refusal) = await TryAsync(address, each, linked.Token);
                if (found is { } ok) return (ok.Bytes, ok.Facts, host);
                if (refusal == "picture.address_refused") return Error.Invalid(refusal, "That website is not on a public address.");
                if (refusal == "picture.unreachable") unreachable++;
                else if (refusal is not null and not "picture.not_found") best ??= refusal;
                if (linked.IsCancellationRequested) break;
            }
            ct.ThrowIfCancellationRequested();
            var code = best ?? (unreachable == addresses.Count || overall.IsCancellationRequested ? "picture.unreachable" : "picture.not_found");
            return Error.Invalid(code, "No usable picture was found there.");
        }
        finally
        {
            _gate.Release();
            lock (_running) _running.Remove(userId);
        }
    }

    /// <summary>At most <see cref="PerMinute"/> fetches a minute for a person, counted in memory like the connect.</summary>
    private bool Allow(Guid userId)
    {
        lock (_recent)
        {
            var now = time.GetUtcNow();
            // a person who has not fetched for a minute leaves no entry behind
            foreach (var idle in _recent.Where(e => e.Value.Count == 0 || now - e.Value.Peek() >= Window && now - e.Value.Last() >= Window).Select(e => e.Key).ToList()) _recent.Remove(idle);
            if (!_recent.TryGetValue(userId, out var q)) _recent[userId] = q = new();
            while (q.Count > 0 && now - q.Peek() >= Window) q.Dequeue();
            if (q.Count >= PerMinute) return false;
            q.Enqueue(now);
            return true;
        }
    }

    /// <summary>One address, with up to three redirects by hand: each <c>Location</c> goes through the rules of an address again.</summary>
    private async Task<((byte[] Bytes, PictureFacts Facts)? Found, string? Refusal)> TryAsync(Uri start, TimeSpan each, CancellationToken ct)
    {
        var url = start;
        using var client = new HttpClient(http.Create(), disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan };
        for (var hop = 0; hop <= MaxRedirects; hop++)
        {
            if (url.Scheme != Uri.UriSchemeHttps || url.Port != 443 || url.UserInfo.Length > 0 || ValidHost(url.IdnHost) is null) return (null, "picture.address_refused");
            try
            {
                using var one = new CancellationTokenSource(each, time);
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, one.Token);
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.TryAddWithoutValidation("Accept", "image/png, image/jpeg, image/webp");
                request.Headers.TryAddWithoutValidation("User-Agent", "Finanzen");
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, linked.Token);
                if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308)
                {
                    if (response.Headers.Location is not { } location) return (null, "picture.not_found");
                    url = location.IsAbsoluteUri ? location : new Uri(url, location);
                    continue;
                }
                if (response.StatusCode != HttpStatusCode.OK) return (null, "picture.not_found");
                // the type the other site names is a hint: the bytes decide (PictureCheck); but a page that is plainly not an image ends here
                if (response.Content.Headers.ContentType?.MediaType is not { } type || !type.StartsWith("image/", StringComparison.OrdinalIgnoreCase)) return (null, "picture.not_found");
                if (response.Content.Headers.ContentLength > PictureCheck.MaxBytes) return (null, "picture.too_large");
                var bytes = await BoundedBody.ReadAsync(response.Content, PictureCheck.MaxBytes, linked.Token);
                if (bytes is null) return (null, "picture.too_large");
                var (facts, refusal) = PictureCheck.Check(bytes, fetched: true);
                return facts is null ? (null, refusal) : ((bytes, facts), null);
            }
            catch (HttpRequestException e) when (e.InnerException is AddressRefusedException) { return (null, "picture.address_refused"); }
            catch (Exception e) when (e is HttpRequestException or OperationCanceledException or IOException or SocketException)
            {
                if (ct.IsCancellationRequested) return (null, "picture.unreachable");
                // the address is not logged beyond its host: nothing of the other site's answer is kept
                log.LogInformation("A logo could not be fetched from {Host}: {Kind}", url.Host, e.GetType().Name);
                return (null, "picture.unreachable");
            }
        }
        return (null, "picture.address_refused");                                     // more redirects than allowed
    }
}
