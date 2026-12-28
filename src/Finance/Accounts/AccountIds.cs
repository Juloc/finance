using System.Text.Json;
using System.Text.RegularExpressions;
using Finance.Banks.FinTs;

namespace Finance.Accounts;

/// <summary>One identification of an account as it is stored: its kind, its keyed token (never the value) and the last four characters for display.</summary>
public sealed record AccountIdValue(string Kind, byte[] Token, string? Last4);

/// <summary>How a reference of a file was read and the token that stands for it (hex, as the reader keys an account).</summary>
public sealed record MatchKey(string Via, string Token);

/// <summary>
/// The identifications an account is found by, besides its IBAN (ARCHITECTURE 1.3): kept as <see cref="IbanToken"/>s with a kind prefix so a dump holds none of them.
/// The prefixes: none for an IBAN, <c>email:</c> (lower case), <c>acct:</c> + bank code + account number without leading zeros, <c>num:</c> + a depot's or an account's
/// number without leading zeros, <c>other:</c> + a provider's own id. Pure: no database.
/// </summary>
public static partial class AccountIds
{
    public const string Iban = "iban", Email = "email", Acct = "acct", Depot = "depot", Account = "account", Other = "other", Pan = "pan";

    [GeneratedRegex(@"^[A-Z]{2}[0-9]{2}[A-Z0-9]{11,30}$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex IbanShape();
    [GeneratedRegex(@"[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex EmailIn();

    /// <summary>Digits without leading zeros ("0012" is "12"); null when it holds anything but digits or fewer than four.</summary>
    public static string? Number(string? value)
    {
        var digits = value is null ? "" : string.Concat(value.Where(c => !char.IsWhiteSpace(c)));
        if (digits.Length == 0 || !digits.All(char.IsAsciiDigit)) return null;
        var trimmed = digits.TrimStart('0');
        return trimmed.Length >= 4 ? trimmed : null;
    }

    /// <summary>
    /// The German IBAN of a bank code (8 digits) and an account number (10 digits, leading zeros kept): "DE", the two check digits (98 minus the remainder mod 97 of the
    /// number with the country moved to the end), the bank code and the number. Plain arithmetic.
    /// </summary>
    public static string GermanIban(string bankCode, string accountNumber)
    {
        var bban = bankCode + accountNumber;
        // "DE00" moved to the end is bban + "131400" (D = 13, E = 14)
        var rest = 0;
        foreach (var c in bban + "131400") rest = (rest * 10 + (c - '0')) % 97;
        return "DE" + (98 - rest).ToString("00", System.Globalization.CultureInfo.InvariantCulture) + bban;
    }

    /// <summary>Whether a reference without spaces is an IBAN: its shape and its two check digits (the number with its first four characters moved to the end, letters as 10 to 35, leaves 1 mod 97).</summary>
    public static bool IsIban(string normal)
    {
        if (!IbanShape().IsMatch(normal)) return false;
        var rest = 0;
        foreach (var c in normal[4..] + normal[..4]) rest = char.IsAsciiDigit(c) ? (rest * 10 + (c - '0')) % 97 : (rest * 100 + (c - 'A' + 10)) % 97;
        return rest == 1;
    }

    /// <summary>The IBAN a reference is, or stands for (18 digits: a German bank code and a ten-digit number), else null.</summary>
    public static string? IbanOf(string? reference)
    {
        if (reference is null) return null;
        var normal = IbanToken.Normalise(reference);
        if (IsIban(normal)) return normal;
        return normal.Length == 18 && normal.All(char.IsAsciiDigit) ? GermanIban(normal[..8], normal[8..]) : null;
    }

    /// <summary>The IBAN and the BIC of an Enable Banking account object (<c>account_id.iban</c>, else an IBAN among <c>all_account_ids</c>; <c>account_servicer.bic_fi</c>).</summary>
    public static (string? Iban, string? Bic) NumberOf(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object) return (null, null);
        var iban = item.TryGetProperty("account_id", out var one) && one.ValueKind == JsonValueKind.Object ? IbanOf(Text(one, "iban")) : null;
        if (iban is null && item.TryGetProperty("all_account_ids", out var all) && all.ValueKind == JsonValueKind.Array)
            iban = all.EnumerateArray().Take(20).Where(x => x.ValueKind == JsonValueKind.Object).Select(x => IbanOf(Text(x, "identification"))).FirstOrDefault(x => x is not null);
        return (iban, item.TryGetProperty("account_servicer", out var bank) && bank.ValueKind == JsonValueKind.Object ? AccountNumbers.Bic(Text(bank, "bic_fi")) : null);
    }

    /// <summary>The bank code (8 digits) a German reference holds: of a German IBAN, or of 18 digits (bank code and a ten-digit account number); null for anything else. A bank code is public.</summary>
    public static string? BankCodeOf(string reference)
    {
        var normal = IbanToken.Normalise(reference);
        if (normal.Length == 22 && normal.StartsWith("DE", StringComparison.Ordinal) && normal[2..].All(char.IsAsciiDigit)) return normal[4..12];
        return normal.Length == 18 && normal.All(char.IsAsciiDigit) ? normal[..8] : null;
    }

    public static string EmailText(string email) => "email:" + email.Trim().ToLowerInvariant();
    public static string AcctText(string bankCode, string number) => "acct:" + bankCode.Trim() + number;
    public static string NumText(string number) => "num:" + number;
    public static string OtherText(string value) => "other:" + IbanToken.Normalise(value);

    public static AccountIdValue Of(IbanToken tokens, string kind, string text, string? last4Source) =>
        new(kind, Convert.FromHexString(tokens.Of(text)), Last4(last4Source ?? text));

    private static string? Last4(string value)
    {
        var normal = IbanToken.Normalise(value);
        return normal.Length >= 4 && normal[^4..].All(char.IsAsciiLetterOrDigit) ? normal[^4..] : null;
    }

    private static void Add(List<AccountIdValue> ids, AccountIdValue id)
    {
        if (!ids.Any(x => x.Token.AsSpan().SequenceEqual(id.Token))) ids.Add(id);
    }

    public static void AddIban(List<AccountIdValue> ids, IbanToken tokens, string? iban)
    {
        if (string.IsNullOrWhiteSpace(iban) || !IbanShape().IsMatch(IbanToken.Normalise(iban))) return;
        var normal = IbanToken.Normalise(iban);
        Add(ids, Of(tokens, Iban, normal, normal));
        // a German IBAN holds the bank code (8) and the account number (10): the way a classic account is named
        if (normal.StartsWith("DE", StringComparison.Ordinal) && normal.Length == 22 && Number(normal[12..]) is { } number)
            Add(ids, Of(tokens, Acct, AcctText(normal[4..12], number), normal));
    }

    public static void AddEmail(List<AccountIdValue> ids, IbanToken tokens, string email) => Add(ids, Of(tokens, Email, EmailText(email), email.Trim()));

    /// <summary>A value the bank calls an identification: an IBAN, an e-mail, a masked card number (kept apart, for when nothing else exists), anything else a provider's own id.</summary>
    private static void AddGeneric(List<AccountIdValue> ids, List<AccountIdValue> pans, IbanToken tokens, string? value, string? scheme)
    {
        if (string.IsNullOrWhiteSpace(value)) return;
        var v = value.Trim();
        if (v.Length > 200) return;
        if (IbanShape().IsMatch(IbanToken.Normalise(v))) AddIban(ids, tokens, v);
        else if (EmailIn().Match(v) is { Success: true } m && m.Length == v.Length) AddEmail(ids, tokens, v);
        else if (scheme?.Contains("PAN", StringComparison.OrdinalIgnoreCase) == true) Add(pans, Of(tokens, Pan, "pan:" + IbanToken.Normalise(v), v));
        else if (scheme?.Contains("BBAN", StringComparison.OrdinalIgnoreCase) == true && Number(v) is { } n) Add(ids, Of(tokens, Account, NumText(n), v));
        else Add(ids, Of(tokens, Other, OtherText(v), v));
    }

    /// <summary>
    /// The ids of an Enable Banking account object (<c>GET /accounts/{uid}/details</c>, or an entry of a session): <c>account_id.iban</c>, <c>account_id.other.identification</c>,
    /// <c>all_account_ids[].identification</c>, and an e-mail in the account's <c>details</c> or <c>name</c> (a PayPal account is named by it) [unconfirmed against a real bank].
    /// A masked card number is kept only when nothing else exists.
    /// </summary>
    public static IReadOnlyList<AccountIdValue> FromEnableBanking(JsonElement item, IbanToken tokens)
    {
        var (ids, pans) = (new List<AccountIdValue>(), new List<AccountIdValue>());
        if (item.ValueKind != JsonValueKind.Object) return ids;
        if (item.TryGetProperty("account_id", out var accountId) && accountId.ValueKind == JsonValueKind.Object)
        {
            AddGeneric(ids, pans, tokens, Text(accountId, "iban"), "IBAN");
            if (accountId.TryGetProperty("other", out var other) && other.ValueKind == JsonValueKind.Object) AddGeneric(ids, pans, tokens, Text(other, "identification"), Text(other, "scheme_name"));
        }
        if (item.TryGetProperty("all_account_ids", out var all) && all.ValueKind == JsonValueKind.Array)
            foreach (var one in all.EnumerateArray().Take(20))
                if (one.ValueKind == JsonValueKind.Object) AddGeneric(ids, pans, tokens, Text(one, "identification"), Text(one, "scheme_name"));
        foreach (var field in new[] { "details", "name" })
            if (Text(item, field) is { Length: <= 300 } words && EmailIn().Match(words) is { Success: true } m) AddEmail(ids, tokens, m.Value);
        return ids.Count > 0 ? ids : pans;
    }

    /// <summary>The ids of a FinTS account: its IBAN, its account (or depot) number with the bank code, and the number alone, which is how a depot is named.</summary>
    public static IReadOnlyList<AccountIdValue> FromFinTs(FinTsAccount a, IbanToken tokens)
    {
        var ids = new List<AccountIdValue>();
        AddIban(ids, tokens, a.Iban);
        if (Number(a.AccountNumber) is { } number)
        {
            if (a.BankCode is { } code && code.Length == 8 && code.All(char.IsAsciiDigit)) Add(ids, Of(tokens, Acct, AcctText(code, number), a.AccountNumber));
            Add(ids, Of(tokens, a.IsDepot ? Depot : Account, NumText(number), a.AccountNumber));
        }
        return ids;
    }

    private static string? Text(JsonElement o, string name) => o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    /// <summary>
    /// The tokens a reference of a file ("Referenzkonto") can stand for, in the order they are tried, as (how it was read, token): an IBAN as itself, an e-mail, digits as
    /// an account (the 18 digits of a bank code and a ten-digit number as such) and their last ten as an account or depot number, anything else as a provider's own id.
    /// </summary>
    public static IReadOnlyList<MatchKey> Candidates(IbanToken tokens, string reference)
    {
        var v = reference.Trim();
        var normal = IbanToken.Normalise(v);
        var keys = new List<MatchKey>();
        void Add(string via, string text) => keys.Add(new(via, tokens.Of(text)));
        if (v.Contains('@')) { Add(Email, EmailText(v)); return keys; }
        if (IbanShape().IsMatch(normal)) { Add(Iban, normal); return keys; }
        if (normal.Length > 0 && normal.All(char.IsAsciiDigit))
        {
            if (normal.Length == 18 && Number(normal[8..]) is { } tail)
            {
                Add(Acct, AcctText(normal[..8], tail));
                // the same account as the IBAN a bank would name it by
                Add(Iban, GermanIban(normal[..8], normal[8..]));
            }
            else if (normal.TrimStart('0') is { Length: > 0 } whole) Add(Acct, "acct:" + whole);
            if (Number(normal.Length > 10 ? normal[^10..] : normal) is { } last) Add(Account, NumText(last));
            return keys;
        }
        if (normal.Length > 0) Add(Other, OtherText(v));
        return keys;
    }
}
