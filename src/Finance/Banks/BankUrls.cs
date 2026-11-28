namespace Finance.Banks;

/// <summary>
/// Which addresses the bank settings and the Enable Banking client may use (ARCHITECTURE 6.2 "Targets", 6.4). The rule is the same when a setting is
/// written and again at each call: https, or plain http only to a machine that cannot be reached over the internet, so a typo or a changed setting
/// never sends the person's key-signed requests over an open network.
/// </summary>
public static class BankUrls
{
    public const string DefaultBaseUrl = "https://api.enablebanking.com";
    public const string CallbackPath = "/bank/callback";
    public const int MaxLength = 200;

    /// <summary>
    /// A host with a single label (<c>fake-bank</c>, a Compose service name) cannot be an internet address, so plain http to it is as safe as to loopback.
    /// An address literal never counts: IPv4 has dots, IPv6 has colons.
    /// </summary>
    private static bool IsSingleLabel(Uri uri) => uri.HostNameType == UriHostNameType.Dns && !uri.Host.Contains('.');

    /// <summary>The address of the Enable Banking API: https, or http to this machine or to a single-label host (the fake of development).</summary>
    public static bool IsAllowedTarget(Uri uri) =>
        uri.IsAbsoluteUri && uri.UserInfo.Length == 0 && (uri.Scheme == Uri.UriSchemeHttps || (uri.Scheme == Uri.UriSchemeHttp && (uri.IsLoopback || IsSingleLabel(uri))));

    /// <summary>
    /// The setting <c>bank.base_url</c>: an allowed target without a path, a query or a fragment. Empty (the default) is allowed and returned as "".
    /// Returns the address in its plain form, or null when the value is not allowed.
    /// </summary>
    public static string? NormalizeBase(string value)
    {
        value = value.Trim();
        if (value.Length == 0) return "";
        if (value.Length > MaxLength || !Uri.TryCreate(value, UriKind.Absolute, out var uri)) return null;
        if (!IsAllowedTarget(uri) || uri.AbsolutePath != "/" || uri.Query.Length != 0 || uri.Fragment.Length != 0 || value.Contains('?') || value.Contains('#')) return null;
        return uri.GetLeftPart(UriPartial.Authority);
    }

    /// <summary>
    /// The setting <c>bank.redirect_url</c>: where the bank sends the browser back to. https, or http to this machine; the page of the app itself,
    /// <see cref="CallbackPath"/>, with no query and no fragment. Empty means "not set" and is returned as "". Null when the value is not allowed.
    /// </summary>
    public static string? NormalizeRedirect(string value)
    {
        value = value.Trim();
        if (value.Length == 0) return "";
        if (value.Length > MaxLength || !Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.UserInfo.Length != 0) return null;
        var plainHttpToThisMachine = uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback;
        if (uri.Scheme != Uri.UriSchemeHttps && !plainHttpToThisMachine) return null;
        if (uri.AbsolutePath != CallbackPath || uri.Query.Length != 0 || uri.Fragment.Length != 0 || value.Contains('?') || value.Contains('#')) return null;
        return uri.GetLeftPart(UriPartial.Path);
    }
}
