using System.Net;

namespace Finance.Banks.EnableBanking;

/// <summary>
/// What a bank may want to see of the person's browser while the person is there (ARCHITECTURE 6.2 "PSU headers"). A request of the person (the choice
/// of accounts, a manual refresh) carries these; the background runner never does. A bank lists the names it requires: the request then sends every
/// value it has when it has all of those, and none otherwise, because a partial set is answered with <c>PSU_HEADER_NOT_PROVIDED</c> and none says
/// plainly "a background read".
/// </summary>
public sealed class PsuContext
{
    /// <summary>The allowed names with the length each value is cut to. Anything else a bank might list is not sent.</summary>
    public static readonly IReadOnlyDictionary<string, int> Allowed = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
    {
        ["Psu-Ip-Address"] = 64, ["Psu-User-Agent"] = 1024, ["Psu-Referer"] = 2048, ["Psu-Accept"] = 1024,
        ["Psu-Accept-Charset"] = 512, ["Psu-Accept-Encoding"] = 512, ["Psu-Accept-Language"] = 512,
    };

    private readonly Dictionary<string, string> _values = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The values of this request. The address is the one the base resolved (<c>ProxyTrust</c>), never a header the browser could write itself.</summary>
    public PsuContext(IPAddress? address, IReadOnlyDictionary<string, string> browser)
    {
        if (address is not null) Set("Psu-Ip-Address", (address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address).ToString());
        foreach (var (name, value) in browser) if (name != "Psu-Ip-Address") Set(name, value);
    }

    private void Set(string name, string value)
    {
        if (Allowed.TryGetValue(name, out var max) && value.Trim() is { Length: > 0 } text && !text.Any(char.IsControl)) _values[name] = text.Length <= max ? text : text[..max];
    }

    /// <summary>The browser's headers a request of a person passes on: <c>Psu-X</c> is made of <c>X</c> (User-Agent, Referer, Accept, ...).</summary>
    public static PsuContext Of(HttpContext ctx) =>
        new(ctx.Connection.RemoteIpAddress, Allowed.Keys.Where(n => n != "Psu-Ip-Address").ToDictionary(n => n, n => ctx.Request.Headers[n["Psu-".Length..]].ToString()));

    /// <summary>The headers to send to a bank that requires <paramref name="required"/>: all the values there are when every required one is known, otherwise none.</summary>
    public IReadOnlyDictionary<string, string> For(IReadOnlyCollection<string> required)
    {
        var names = required.Where(Allowed.ContainsKey).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (_values.Count == 0 || names.Any(n => !_values.ContainsKey(n))) return new Dictionary<string, string>();
        return new Dictionary<string, string>(_values, StringComparer.OrdinalIgnoreCase);
    }
}
