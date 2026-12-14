namespace Finance.Banks;

/// <summary>
/// Which addresses the bank settings and the Enable Banking client may use (ARCHITECTURE 6.2 "Targets", 6.4). The rule is the same when a setting is
/// written and again at each call, so a typo or a changed setting never sends the person's key-signed requests anywhere but to the provider.
/// </summary>
public static class BankUrls
{
    public const string DefaultBaseUrl = "https://api.enablebanking.com";
    public const string CallbackPath = "/bank/callback";
    public const int MaxLength = 200;

    /// <summary>
    /// The hosts the person may be sent to for the bank's authorization (<c>PageResult.RedirectOut</c>, SEC-02): the provider's own page; its address is the one the provider answered with, never a request's. In Development
    /// only, the base lets a loopback host of this list use http and any port, for the fake bank; in production those entries do nothing.
    /// </summary>
    public static readonly string[] AuthHosts = ["auth.enablebanking.com", "tilisy.enablebanking.com", "localhost", "127.0.0.1", "::1"];

    /// <summary>
    /// The address of the Enable Banking API. <b>In production only the provider's own address</b> (https, its host, no other port): the application's
    /// key signs every request, so any other host would be handed a valid token (review of phase B, finding 2). In development, and only there (the
    /// dev override of Compose sets it), any host over https or plain http: the fake bank, a recorded provider.
    /// </summary>
    public static bool IsAllowedTarget(Uri uri, bool development)
    {
        if (!uri.IsAbsoluteUri || uri.UserInfo.Length != 0) return false;
        if (development) return uri.Scheme is "https" or "http";
        return uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && uri.Host == new Uri(DefaultBaseUrl).Host;
    }

    /// <summary>
    /// The setting <c>bank.base_url</c>: an allowed target without a path, a query or a fragment. Empty (the default) is allowed and returned as "".
    /// Returns the address in its plain form, or null when the value is not allowed.
    /// </summary>
    public static string? NormalizeBase(string value, bool development)
    {
        value = value.Trim();
        if (value.Length == 0) return "";
        if (value.Length > MaxLength || !Uri.TryCreate(value, UriKind.Absolute, out var uri)) return null;
        if (!IsAllowedTarget(uri, development) || uri.AbsolutePath != "/" || uri.Query.Length != 0 || uri.Fragment.Length != 0 || value.Contains('?') || value.Contains('#')) return null;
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
