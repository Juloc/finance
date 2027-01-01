using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Finance.Banks.EnableBanking;

public sealed record EbApplication(string Kid, string Environment, bool Active, bool OffersAis, IReadOnlyList<string> RedirectUrls);

/// <summary>One bank of the provider's list: what the connect flow needs of it.</summary>
public sealed record EbBank(string Name, string Country, IReadOnlyList<string> PsuTypes, long? MaxConsentSeconds, IReadOnlyList<string> RequiredPsuHeaders, IReadOnlyList<EbAuthMethod>? AuthMethods = null)
{
    /// <summary>The ways to sign in at this bank that a person of this kind may pick: not hidden, and for this kind of person (or for any).</summary>
    public IReadOnlyList<EbAuthMethod> MethodsFor(string psuType) =>
        [.. (AuthMethods ?? []).Where(m => !m.Hidden && (m.PsuType is null || string.Equals(m.PsuType, psuType, StringComparison.OrdinalIgnoreCase)))];
}

/// <summary>One way to sign in at a bank (<c>auth_methods</c> of the provider's list): its name (sent back as <c>auth_method</c>), its title and the fields the bank wants typed into the app.</summary>
public sealed record EbAuthMethod(string Name, string Title, string? PsuType, bool Hidden, IReadOnlyList<EbCredentialField> Fields);

/// <summary>A field of a sign-in method as the provider describes it: <paramref name="Template"/> is a regular expression the value must match.</summary>
public sealed record EbCredentialField(string Name, string Title, string? Description, string? Template, bool Required);

/// <summary>An account of a session. <see cref="Iban"/> only lives in memory: what is stored is its token and its last four characters.</summary>
public sealed record EbAccount(string Uid, string Identity, string DisplayName, string? Currency, string? CashAccountType, string? Iban)
{
    /// <summary>The holder the bank names for the account, or empty: a booking to this name is a move between the person's own accounts.</summary>
    public string Holder { get; init; } = "";
}

public sealed record EbSession(string SessionId, DateTimeOffset ValidUntil, IReadOnlyList<EbAccount> Accounts, IReadOnlyList<string> BareUids);

/// <summary>
/// What the provider's answers hold, read in one place and never trusted: a missing or odd field is "not there", not a guess. Every shape here is
/// [unconfirmed] until B3 proves it against the sandbox; the field names are those FullWorth has read for a year.
/// </summary>
public static class EbData
{
    private static readonly Regex MachineName = new("^[A-Z0-9]+(_[A-Z0-9]+)+$", RegexOptions.CultureInvariant);

    private static string? Text(JsonElement o, string name) => o.ValueKind == JsonValueKind.Object && o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static string[] Texts(JsonElement o, string name) =>
        o.ValueKind == JsonValueKind.Object && o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array
            ? [.. v.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!)] : [];

    /// <summary><c>GET /application</c>: who the provider says this application is. Null when it is not an object with a <c>kid</c>.</summary>
    public static EbApplication? ParseApplication(JsonElement body)
    {
        if (Text(body, "kid") is not { Length: > 0 } kid) return null;
        // a missing "active" is not "inactive": the provider says false when it means it [unconfirmed]
        var active = !body.TryGetProperty("active", out var a) || a.ValueKind != JsonValueKind.False;
        var services = Texts(body, "services");
        return new(kid, (Text(body, "environment") ?? "").ToLowerInvariant(), active, services.Length == 0 || services.Contains("AIS", StringComparer.OrdinalIgnoreCase), Texts(body, "redirect_urls"));
    }

    /// <summary><c>GET /aspsps</c>: the banks, each with the names that matter for a connect. Banks without a name are left out.</summary>
    public static List<EbBank> ParseBanks(JsonElement body, string country)
    {
        var banks = new List<EbBank>();
        if (body.ValueKind != JsonValueKind.Object || !body.TryGetProperty("aspsps", out var list) || list.ValueKind != JsonValueKind.Array) return banks;
        foreach (var b in list.EnumerateArray())
        {
            if (Text(b, "name") is not { Length: > 0 } name) continue;
            long? max = b.TryGetProperty("maximum_consent_validity", out var m) && m.ValueKind == JsonValueKind.Number && m.TryGetInt64(out var s) && s > 0 ? s : null;
            var headers = Texts(b, "required_psu_headers").Where(PsuContext.Allowed.ContainsKey).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            banks.Add(new(name, (Text(b, "country") ?? country).ToUpperInvariant(), Texts(b, "psu_types"), max, headers, ParseMethods(b)));
        }
        return banks;
    }

    /// <summary>The sign-in methods of one bank. A method needs a name; a field needs a name, and without a title it is called by its name. What the provider says is cut to a sane length; nothing here is a secret.</summary>
    private static List<EbAuthMethod> ParseMethods(JsonElement bank)
    {
        var methods = new List<EbAuthMethod>();
        if (!bank.TryGetProperty("auth_methods", out var list) || list.ValueKind != JsonValueKind.Array) return methods;
        foreach (var m in list.EnumerateArray())
        {
            if (Text(m, "name") is not { Length: > 0 } name || name.Length > 100) continue;
            var fields = new List<EbCredentialField>();
            if (m.TryGetProperty("credentials", out var creds) && creds.ValueKind == JsonValueKind.Array)
                foreach (var f in creds.EnumerateArray())
                {
                    if (Text(f, "name") is not { Length: > 0 } fieldName || fieldName.Length > 100) continue;
                    var required = !f.TryGetProperty("required", out var r) || r.ValueKind != JsonValueKind.False;
                    fields.Add(new(fieldName, Cut(Text(f, "title")) ?? fieldName, Cut(Text(f, "description")), Cut(Text(f, "template")), required));
                }
            var hidden = m.TryGetProperty("hidden_method", out var hm) && hm.ValueKind == JsonValueKind.True;
            methods.Add(new(name, Cut(Text(m, "title")) ?? name, Text(m, "psu_type")?.ToLowerInvariant(), hidden, fields));
        }
        return methods;
    }

    private static string? Cut(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim() is { Length: > 300 } wide ? wide[..300] : text.Trim();

    /// <summary>
    /// <c>POST /sessions</c>: the session and its accounts. Null when there is no <c>session_id</c> or no readable <c>access.valid_until</c>, which makes the
    /// session useless. An account needs its <c>uid</c> and <c>identification_hash</c>; one that is only a uid is returned in <c>BareUids</c> to be resolved.
    /// </summary>
    public static EbSession? ParseSession(JsonElement body, string institution)
    {
        if (Text(body, "session_id") is not { Length: > 0 } id) return null;
        if (!body.TryGetProperty("access", out var access) || Text(access, "valid_until") is not { } until
            || !DateTimeOffset.TryParse(until, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var validUntil)) return null;
        var accounts = new List<EbAccount>();
        var bare = new List<string>();
        foreach (var name in new[] { "accounts_data", "accounts" })
        {
            if (!body.TryGetProperty(name, out var list) || list.ValueKind != JsonValueKind.Array) continue;
            foreach (var item in list.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String && item.GetString() is { Length: > 0 } uid) { bare.Add(uid); continue; }
                if (ParseAccount(item, institution) is { } account) accounts.Add(account);
            }
        }
        // the same account may come in both lists and as a bare uid: once per uid
        var seen = accounts.Select(a => a.Uid).ToHashSet(StringComparer.Ordinal);
        return new(id, validUntil, [.. accounts.DistinctBy(a => a.Uid, StringComparer.Ordinal)], [.. bare.Where(seen.Add)]);
    }

    /// <summary>One account object (of a session, or of <c>GET /accounts/{uid}/details</c>). Null without a <c>uid</c> and an <c>identification_hash</c>.</summary>
    public static EbAccount? ParseAccount(JsonElement item, string institution)
    {
        if (Text(item, "uid") is not { Length: > 0 } uid || Text(item, "identification_hash") is not { Length: > 0 } identity) return null;
        // the name of the account: the product, else the details; a machine-like name (WORD_WORD) is no name, and the holder's name is never one
        var name = new[] { Text(item, "product"), Text(item, "details") }.Select(n => n?.Trim()).FirstOrDefault(n => !string.IsNullOrEmpty(n) && !MachineName.IsMatch(n)) ?? institution;
        // a currency the bank does not state is not EUR; XXX is the code for "none"
        var currency = Text(item, "currency")?.ToUpperInvariant() is { Length: 3 } c && c != "XXX" && c.All(char.IsAsciiLetterUpper) ? c : null;
        var iban = item.TryGetProperty("account_id", out var id) && Text(id, "iban") is { Length: > 0 } i ? IbanToken.Normalise(i) : null;
        var holder = Text(item, "name")?.Trim() ?? "";
        return new(uid, identity, name.Length <= 100 ? name : name[..100], currency, Text(item, "cash_account_type"), iban) { Holder = holder.Length <= 100 ? holder : holder[..100] };
    }

    /// <summary>
    /// The kind of account the bank's <c>cash_account_type</c> says [unconfirmed]; anything else is "other". <c>DEPOT</c> is not the provider's word: it
    /// is what a FinTS depot is stored as, since FinTS says nothing of the kind.
    /// </summary>
    public static string KindOf(string? cashAccountType) => cashAccountType?.ToUpperInvariant() switch
    {
        "DEPOT" => "depot",
        "CACC" => "current", "SVGS" => "savings", "CARD" => "credit_card", "LOAN" => "loan", _ => "other",
    };

    /// <summary><c>GET /sessions/{id}</c>: the status (<c>AUTHORIZED</c> while the consent lives) and the end of the consent. Either is null when the answer does not say.</summary>
    public static (string? Status, DateTimeOffset? ValidUntil) ParseSessionState(JsonElement body) =>
        (Text(body, "status")?.ToUpperInvariant(),
         body.ValueKind == JsonValueKind.Object && body.TryGetProperty("access", out var access) && Text(access, "valid_until") is { } until
            && DateTimeOffset.TryParse(until, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var validUntil) ? validUntil : null);

    /// <summary>The session id of an answer that is otherwise unusable, so the session can still be closed at the bank.</summary>
    public static string? SessionId(JsonElement body) => Text(body, "session_id");

    /// <summary>The URL of <c>POST /auth</c>'s answer, only when it is an address the person's browser can safely be sent to: https, or http on this machine (the fake of development).</summary>
    public static string? ParseAuthUrl(JsonElement body) =>
        Text(body, "url") is { } url && Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback)) ? url : null;
}
