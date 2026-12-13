using System.Net;
using System.Net.Sockets;
using Base.Core;

namespace Base.Web.Net;

/// <summary>
/// What an outbound connection to an address that a person or a hub names may reach (SEC-09). The default is the strictest: a name (no number, no localhost, no
/// name of a local network) that resolves to public addresses only, on any port.
/// </summary>
/// <param name="AllowPrivate">Also this machine and private networks (127/8, ::1, 10/8, 172.16/12, 192.168/16, fc00::/7, the rest of the non-public ranges). Never "any", multicast or link-local, whatever this says.</param>
/// <param name="Ports">The ports a connection may go to; null means any.</param>
/// <param name="AllowLiterals">An address typed as numbers (<c>192.0.2.7</c>, <c>[2001:db8::1]</c>) instead of a name.</param>
/// <param name="AllowLocalNames">A name without a dot, <c>localhost</c> and the names of a local network (the suffixes <c>.localhost</c>, <c>.local</c>, <c>.internal</c>, <c>.lan</c>, <c>.home.arpa</c>).</param>
/// <param name="SkipRefused">When a name resolves to several addresses, connect to the ones that pass and skip the others; by default the whole name is refused when one address fails.</param>
public sealed record OutboundRules(bool AllowPrivate = false, IReadOnlySet<int>? Ports = null, bool AllowLiterals = false, bool AllowLocalNames = false, bool SkipRefused = false);

/// <summary>
/// The connection was refused by the rules (SEC-09): the address, the name or what it resolves to is not allowed. <see cref="Code"/> is one of the codes of <see cref="Outbound"/>
/// (<c>outbound.address</c>, <c>.host</c>, <c>.port</c>, <c>.literal</c>, <c>.local_name</c>, <c>.plain_http</c>, <c>.private</c> and, at the connection, <c>.unresolved</c> for a name that resolves to nothing),
/// each with a text <c>err.&lt;code&gt;</c> in the base, so an app can show the reason in the person's language.
/// </summary>
public sealed class OutboundRefusedException(string code, string message) : IOException(message)
{
    public string Code { get; } = code;
}

/// <summary>
/// The one guard for every connection from this server to an address that a person or a hub names (SEC-09, SSRF): the check of the typed address
/// (<see cref="CheckAddress"/>, <see cref="CheckHost"/>), a client that checks the address the socket really connects to (<see cref="CreateHandler"/>) and a plain
/// connection for other protocols (<see cref="ConnectAsync"/>). The typed address is only the first check; the name is looked up again when the connection is
/// made and every address is judged then, so a name cannot point at a private address between the check and the connection.
/// </summary>
public static class Outbound
{
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(5);
    private static readonly IPAddress AlibabaMetadata = new(new byte[] { 100, 100, 100, 200 }), OracleMetadata = new(new byte[] { 192, 0, 0, 192 });
    private static readonly string[] LocalSuffixes = [".localhost", ".local", ".internal", ".lan", ".home.arpa"];

    /// <summary>
    /// The first check of an address typed as a URL (http or https, no user info): its host and port against the rules. Returns the parsed address. Plain http is refused at once
    /// (<c>outbound.plain_http</c>) unless <see cref="OutboundRules.AllowPrivate"/>, because the connection allows plain http only to a private address anyway.
    /// </summary>
    public static Result<Uri> CheckAddress(string text, OutboundRules rules)
    {
        if (string.IsNullOrWhiteSpace(text) || !Uri.TryCreate(text.Trim(), UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") || uri.UserInfo.Length > 0)
            return Error.Invalid("outbound.address", "The address is not a web address.");
        if (uri.Scheme == "http" && !rules.AllowPrivate) return Error.Invalid("outbound.plain_http", "Plain http is allowed only inside the own network.");
        var host = CheckHost(uri.IdnHost, uri.Port, rules);
        return host.Ok ? uri : host.Error!;
    }

    /// <summary>The first check of a host and port (a mail server): the form of the host (a name or, if allowed, a number) and the port. What a name resolves to is judged at the connection.</summary>
    public static Result CheckHost(string host, int port, OutboundRules rules)
    {
        host = (host ?? "").Trim().Trim('[', ']').TrimEnd('.').ToLowerInvariant();
        if (host.Length == 0 || host.Length > 253 || host.Any(char.IsWhiteSpace)) return Error.Invalid("outbound.host", "The host is not valid.");
        if (port is < 1 or > 65535 || (rules.Ports is { } ports && !ports.Contains(port))) return Error.Invalid("outbound.port", "This port is not allowed.");
        if (IPAddress.TryParse(host, out var ip))
            return !rules.AllowLiterals ? Error.Invalid("outbound.literal", "Use a name, not a number.")
                : IsAllowed(ip, rules) ? Result.Success : Error.Invalid("outbound.private", "This address is not allowed.");
        if (!rules.AllowLocalNames && (!host.Contains('.') || host == "localhost" || LocalSuffixes.Any(suffix => host.EndsWith(suffix, StringComparison.Ordinal))))
            return Error.Invalid("outbound.local_name", "The name of a local network is not allowed.");
        return Result.Success;
    }

    /// <summary>
    /// Whether the rules allow a connection to this address. Always refused (<see cref="Never"/>): "any" (0.0.0.0, ::), 0/8, multicast and the reserved range above it (224/4 and 240/4, also the broadcast address),
    /// ff00::/8, link-local (169.254/16, fe80::/10, where cloud metadata lives), the old site-local range fec0::/10, the metadata addresses <c>fd00:ec2::/32</c> (AWS), the single metadata address of Alibaba
    /// and the single one of Oracle (both are /32 in the code), and an address of the local-use NAT64 range <c>64:ff9b:1::/48</c> that does not carry an IPv4 address as RFC 6052 says. Without <see cref="OutboundRules.AllowPrivate"/>
    /// also everything that is not public (loopback, private, CGNAT, documentation, 6to4, Teredo, the whole of <c>64:ff9b:1::/48</c>). An IPv4 address inside an IPv6 one (mapped, NAT64, compatible)
    /// is judged as the IPv4 address.
    /// </summary>
    public static bool IsAllowed(IPAddress address, OutboundRules rules)
    {
        var a = Unwrap(address);
        return !Never(a) && (rules.AllowPrivate || (Public(a) && !LocalNat64(address)));
    }

    /// <summary>Whether the address is this machine or a private network (127/8, ::1, 10/8, 172.16/12, 192.168/16, fc00::/7); an IPv4 address inside an IPv6 one is judged as the IPv4 address.</summary>
    public static bool IsPrivate(IPAddress address)
    {
        var a = Unwrap(address);
        if (IPAddress.IsLoopback(a)) return true;
        var b = a.GetAddressBytes();
        return a.AddressFamily == AddressFamily.InterNetwork
            ? b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168)
            : (b[0] & 0xfe) == 0xfc;
    }

    /// <summary>
    /// A handler for an <see cref="HttpClient"/> that connects only as the rules allow, judged on what the name RESOLVES to when the socket connects: no redirect, no proxy,
    /// no cookie, five seconds to connect. A request over plain http goes only to a private address (so only with <see cref="OutboundRules.AllowPrivate"/>): nothing public travels in clear.
    /// The caller sets the rest (pooling, limits) and the time limit of the client.
    /// </summary>
    public static SocketsHttpHandler CreateHandler(OutboundRules rules) => new()
    {
        AllowAutoRedirect = false, UseProxy = false, UseCookies = false, ConnectTimeout = ConnectTimeout,
        ConnectCallback = async (context, ct) =>
        {
            var plain = !string.Equals(context.InitialRequestMessage.RequestUri?.Scheme, "https", StringComparison.OrdinalIgnoreCase);
            return new NetworkStream(await OpenAsync(context.DnsEndPoint.Host, context.DnsEndPoint.Port, rules, plain, ct).ConfigureAwait(false), ownsSocket: true);
        },
    };

    /// <summary>
    /// A connection to a host and port (a mail server): the name is looked up, every address judged, and the socket connects to a checked one; five seconds to connect.
    /// The stream is the bare connection: the caller wraps it in TLS (<c>SslStream</c>) for a server that speaks TLS. Throws <see cref="OutboundRefusedException"/> when the rules refuse.
    /// </summary>
    public static async Task<Stream> ConnectAsync(string host, int port, OutboundRules rules, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(ConnectTimeout);
        return new NetworkStream(await OpenAsync(host, port, rules, plain: false, limit.Token).ConfigureAwait(false), ownsSocket: true);
    }

    /// <summary>Only for tests: names resolved by the test instead of DNS, for the calls of this async flow.</summary>
    internal static readonly AsyncLocal<Func<string, IPAddress[]>?> TestResolve = new();

    private static async Task<Socket> OpenAsync(string host, int port, OutboundRules rules, bool plain, CancellationToken ct)
    {
        var form = CheckHost(host, port, rules);
        if (!form.Ok) throw new OutboundRefusedException(form.Error!.Code, form.Error.Message);
        var resolved = TestResolve.Value is { } resolve ? resolve(host) : await Dns.GetHostAddressesAsync(host, ct).ConfigureAwait(false);
        bool Fits(IPAddress a) => IsAllowed(a, rules) && (!plain || IsPrivate(a));
        var addresses = rules.SkipRefused ? resolved.Where(Fits).ToArray() : resolved.All(Fits) ? resolved : [];
        if (resolved.Length == 0) throw new OutboundRefusedException("outbound.unresolved", "The name does not lead anywhere.");
        if (addresses.Length == 0)
            throw plain && resolved.Any(a => IsAllowed(a, rules)) ? new OutboundRefusedException("outbound.plain_http", "Plain http is allowed only inside the own network.")
                : new OutboundRefusedException("outbound.private", "The address is not allowed.");
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try { await socket.ConnectAsync(addresses, port, ct).ConfigureAwait(false); return socket; }
        catch { socket.Dispose(); throw; }
    }

    /// <summary>
    /// The IPv4 address an IPv6 address carries, if it carries one: IPv4-mapped (<c>::ffff:a.b.c.d</c>), NAT64 (<c>64:ff9b::/96</c>, RFC 6052), the local-use NAT64 prefix
    /// <c>64:ff9b:1::/48</c> (RFC 8215), where the IPv4 address sits in bytes 6, 7, 9 and 10 (RFC 6052 for a /48 prefix) and the rest must be zero, and the old IPv4-compatible form
    /// (<c>::a.b.c.d</c>); else the address itself (also an address of <c>64:ff9b:1::/48</c> that is not built that way). The checks look at what is inside.
    /// </summary>
    internal static IPAddress Unwrap(IPAddress a)
    {
        if (a.IsIPv4MappedToIPv6) return a.MapToIPv4();
        if (a.AddressFamily != AddressFamily.InterNetworkV6) return a;
        var b = a.GetAddressBytes();
        if (LocalNat64(a)) return b[8] == 0 && b[11..].All(x => x == 0) ? new IPAddress(new[] { b[6], b[7], b[9], b[10] }) : a;
        var nat64 = b[0] == 0x00 && b[1] == 0x64 && b[2] == 0xff && b[3] == 0x9b && b[4..12].All(x => x == 0);
        var compatible = b[..12].All(x => x == 0) && !(b[12] == 0 && b[13] == 0 && b[14] == 0 && b[15] <= 1);     // not :: and not ::1
        return nat64 || compatible ? new IPAddress(b[12..16]) : a;
    }

    /// <summary>Whether the address is in <c>64:ff9b:1::/48</c>, the local-use NAT64 range (RFC 8215).</summary>
    private static bool LocalNat64(IPAddress a)
    {
        if (a.AddressFamily != AddressFamily.InterNetworkV6) return false;
        var b = a.GetAddressBytes();
        return b[0] == 0x00 && b[1] == 0x64 && b[2] == 0xff && b[3] == 0x9b && b[4] == 0x00 && b[5] == 0x01;
    }

    /// <summary>What no rule allows (the address is already unwrapped; what is still in <c>64:ff9b:1::/48</c> then is not a well-formed translation).</summary>
    private static bool Never(IPAddress a)
    {
        if (LocalNat64(a)) return true;
        if (a.Equals(IPAddress.Any) || a.Equals(IPAddress.IPv6Any) || a.IsIPv6Multicast || a.IsIPv6LinkLocal || a.IsIPv6SiteLocal) return true;
        var b = a.GetAddressBytes();
        if (a.AddressFamily == AddressFamily.InterNetwork) return b[0] == 0 || (b[0] == 169 && b[1] == 254) || b[0] >= 224 || a.Equals(AlibabaMetadata) || a.Equals(OracleMetadata);
        return b[0] == 0xfd && b[1] == 0x00 && b[2] == 0x0e && b[3] == 0xc2;
    }

    /// <summary>A public address (the address is already unwrapped): not loopback, not private, not CGNAT, not documentation, not a tunnel.</summary>
    private static bool Public(IPAddress a)
    {
        if (IPAddress.IsLoopback(a)) return false;
        var b = a.GetAddressBytes();
        if (a.AddressFamily == AddressFamily.InterNetwork)
            return !(b[0] is 10 or 127 || b[0] == 100 && b[1] is >= 64 and <= 127 || b[0] == 172 && b[1] is >= 16 and <= 31 || b[0] == 192 && b[1] == 168
                || b[0] == 192 && b[1] == 0 && b[2] is 0 or 2 || b[0] == 198 && b[1] is 18 or 19 || b[0] == 198 && b[1] == 51 && b[2] == 100 || b[0] == 203 && b[1] == 0 && b[2] == 113);
        if (a.AddressFamily != AddressFamily.InterNetworkV6 || a.IsIPv6UniqueLocal) return false;
        if (b[..12].All(x => x == 0)) return false;                                  // ::/96: what is left of it after unwrapping is the unspecified and the loopback
        if (b[0] == 0x20 && b[1] == 0x02) return false;                              // 2002::/16 (6to4): an IPv4 address inside
        if (b[0] == 0x20 && b[1] == 0x01 && b[2] == 0x00 && b[3] == 0x00) return false;   // 2001::/32 (Teredo): a tunnel
        return !(b[0] == 0x20 && b[1] == 0x01 && b[2] == 0x0d && b[3] == 0xb8);       // the range for documentation
    }
}
