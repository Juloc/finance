using System.Text;

namespace Finance.Tax;

/// <summary>A counted row as the rules look at it (ARCHITECTURE 20.3): one booking, or one line of a split booking, <b>net of its refunds</b>. The rules read no other column, and never the raw row, a note or an IBAN.</summary>
public sealed record TaxRow(Guid BookingId, Guid? LineId, DateOnly Day, decimal Amount, string Currency, Guid? CategoryId, string? CategoryKey, Guid? MerchantId, string MerchantName,
    string Counterparty, string CounterpartyNorm, string Purpose, bool IsContractPayment);

/// <summary>What the person taught (<c>tax_mappings</c>): about a merchant, a counterparty or a category, to include with a code and a share, or to exclude.</summary>
public sealed record TaxMapping(Guid Id, string Kind, Guid? MerchantId, string? CounterpartyNorm, Guid? CategoryId, string Action, string? TaxCode, decimal EligiblePercent)
{
    public const string Merchant = "merchant", Counterparty = "counterparty_norm", Category = "category", Include = "include", Exclude = "exclude";
}

/// <summary>What the rules found: a code of the catalogue, how sure (never decisive), where it came from, why (a code with a text) and the share it starts with.</summary>
public sealed record TaxMatch(string Code, decimal Confidence, string Source, string Reason, decimal EligiblePercent);

/// <summary>The mappings of a person, looked up by what they are about; a merchant is the most specific, then the counterparty, then the category.</summary>
public sealed class TaxMappings(IEnumerable<TaxMapping> all)
{
    private readonly Dictionary<Guid, TaxMapping> _merchants = all.Where(m => m is { Kind: TaxMapping.Merchant, MerchantId: not null }).ToDictionary(m => m.MerchantId!.Value);
    private readonly Dictionary<string, TaxMapping> _counterparties = all.Where(m => m is { Kind: TaxMapping.Counterparty, CounterpartyNorm: not null }).ToDictionary(m => m.CounterpartyNorm!, StringComparer.Ordinal);
    private readonly Dictionary<Guid, TaxMapping> _categories = all.Where(m => m is { Kind: TaxMapping.Category, CategoryId: not null }).ToDictionary(m => m.CategoryId!.Value);

    public static readonly TaxMappings None = new([]);

    public TaxMapping? For(TaxRow row) =>
        row.MerchantId is { } m && _merchants.TryGetValue(m, out var byMerchant) ? byMerchant
        : row.CounterpartyNorm.Length > 0 && _counterparties.TryGetValue(row.CounterpartyNorm, out var byName) ? byName
        : row.CategoryId is { } c && _categories.TryGetValue(c, out var byCategory) ? byCategory : null;
}

/// <summary>
/// <b>The rules</b> (ARCHITECTURE 20.2), one pure function, ported with its tests from FullWorth's <c>TaxAnalysisService</c>. The first thing that decides wins: the person's mapping (an <c>exclude</c> yields no candidate), then the
/// booking's category by its stable key, then the keyword families on the merchant, the counterparty and the purpose, as whole words. When the category and a keyword name the same code the score is the higher plus
/// <see cref="Agreement"/>; a booking that is a contract's payment adds <see cref="Contract"/> (a recurring pattern); a receipt in Belege would add <see cref="Receipt"/>, which is never added until Belege answers (20.4).
/// The score is capped at <see cref="Cap"/> and below <see cref="Floor"/> nothing is shown. <b>Nothing here confirms</b>: a result is a suggestion.
/// </summary>
public static class TaxRules
{
    public const decimal Floor = 0.40m, Strong = 0.70m, Cap = 0.95m, MappingScore = 0.95m, Agreement = 0.08m, Contract = 0.10m, Receipt = 0.10m;

    /// <summary>What a code of a family is worth, where it came from and the sentence's code; a word of <see cref="Family.Words"/> that starts with <c>*</c> may also end a longer word (a German compound: "Haftpflichtversicherung").</summary>
    private sealed record Family(string Code, decimal Score, string Reason, string[] Words);

    private static readonly Family[] Families =
    [
        new("spenden", 0.78m, "donation_keyword", ["*spende", "spenden", "donation", "hilfswerk"]),
        // a foundation alone is a name, not a donation (Stiftung Warentest): a low score, "prüfen"
        new("spenden", 0.45m, "foundation_keyword", ["stiftung"]),
        new("werbungskosten.fortbildung", 0.72m, "education_keyword", ["udemy", "coursera", "linkedin learning", "*fortbildung", "*weiterbildung", "seminar", "fachkurs"]),
        new("werbungskosten.software", 0.62m, "software_keyword", ["adobe", "jetbrains", "microsoft 365", "office 365", "microsoft office", "github", "*software", "saas"]),
        new("haushalt.handwerker", 0.58m, "handyman_keyword", ["handwerker", "elektriker", "installateur", "malerbetrieb", "sanitär", "sanitaer"]),
        new("haushalt.nahe_dienstleistungen", 0.55m, "household_service_keyword", ["haushaltsnahe", "*reinigung", "*gartenpflege"]),
        new("sonderausgaben.versicherungen", 0.50m, "insurance_keyword", ["*versicherung", "*versicherungen", "insurance"]),
        // "dock" and "office" alone are left out: a harbour and a supplier's name (ARCHITECTURE 20.2); they return only as the phrases "docking station" and "microsoft office"
        new("werbungskosten.arbeitsmittel", 0.48m, "work_equipment_keyword", ["arbeitsmittel", "büro", "buero", "drucker", "monitor", "tastatur", "fachliteratur", "docking station"]),
    ];

    /// <summary>The categories of Finanzen by their stable key (13.2: identity is the key, never the name), each with the code it points to; a key's children point there too (<c>insurance.health</c>).</summary>
    private static readonly (string Key, string Code, decimal Score, string Reason)[] Categories =
    [
        ("insurance", "sonderausgaben.versicherungen", 0.50m, "category_insurance"),
        ("donations", "spenden", 0.78m, "category_donations"),
        ("education", "werbungskosten.fortbildung", 0.72m, "category_education"),
        ("subscriptions.software", "werbungskosten.software", 0.62m, "category_software"),
    ];

    /// <summary>The reasons the rules can give, in the order of their texts (<c>tax.reason.&lt;code&gt;</c>); a test makes sure every one has a text in both languages.</summary>
    public static readonly IReadOnlyList<string> Reasons =
    [
        "user_mapping", "combined", "manual", .. Categories.Select(c => c.Reason), .. Families.Select(f => f.Reason),
    ];

    /// <summary>Whether a row is the kind of thing the rules look at at all: an outgoing amount. Income, a zero and a booking refunded in full are never candidates (20.2).</summary>
    public static bool IsExpense(TaxRow row) => row.Amount < 0;

    public static TaxMatch? Evaluate(TaxRow row, TaxMappings mappings)
    {
        if (!IsExpense(row)) return null;
        if (mappings.For(row) is { } mapping)
            return mapping.Action == TaxMapping.Exclude || mapping.TaxCode is null ? null : new(mapping.TaxCode, MappingScore, "mapping", "user_mapping", mapping.EligiblePercent);

        TaxMatch? category = null;
        if (row.CategoryKey is { } key)
            foreach (var (prefix, code, score, reason) in Categories)
                if (key == prefix || key.StartsWith(prefix + ".", StringComparison.Ordinal)) { category = new(code, score, "category", reason, 100); break; }

        var tokens = Tokens(string.Join(' ', row.MerchantName, row.Counterparty, row.Purpose));
        TaxMatch? keyword = null;
        foreach (var family in Families)
            if (family.Words.Any(w => Has(tokens, w)) && (keyword is null || family.Score > keyword.Confidence)) keyword = new(family.Code, family.Score, "keyword", family.Reason, 100);

        TaxMatch? best;
        if (category is not null && keyword is not null && category.Code == keyword.Code)
            best = category with { Confidence = Math.Max(category.Confidence, keyword.Confidence) + Agreement, Reason = "combined" };
        else best = category is null ? keyword : keyword is null ? category : keyword.Confidence > category.Confidence ? keyword : category;
        if (best is null) return null;
        if (row.IsContractPayment) best = best with { Confidence = best.Confidence + Contract };
        best = best with { Confidence = Math.Min(Cap, best.Confidence) };
        return best.Confidence < Floor ? null : best;
    }

    /// <summary>The score as a word the page uses (<c>tax.strength.&lt;word&gt;</c>): a strong hint from 0.70, else "check".</summary>
    public static string Strength(decimal confidence) => confidence >= Strong ? "strong" : "check";

    // ---- whole words (the engine of 13.2: token phrases, never a part of a word)

    /// <summary>Lower case, every run of characters that are not letters or digits as one space: the words of a text.</summary>
    public static string[] Tokens(string text)
    {
        var s = new StringBuilder(text.Length);
        foreach (var c in text.ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(c)) s.Append(c);
            else if (s.Length > 0 && s[^1] != ' ') s.Append(' ');
        }
        return s.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries);
    }

    /// <summary>Whether the words contain the phrase as a run of whole words; a one-word phrase that starts with <c>*</c> may also be the end of a longer word (the head noun of a German compound).</summary>
    public static bool Has(string[] words, string phrase)
    {
        var compound = phrase.StartsWith('*');
        var wanted = Tokens(compound ? phrase[1..] : phrase);
        if (wanted.Length == 0) return false;
        for (var i = 0; i + wanted.Length <= words.Length; i++)
        {
            var last = wanted.Length - 1;
            var inner = true;
            for (var j = 0; j < last && inner; j++) inner = words[i + j] == wanted[j];
            if (!inner) continue;
            var end = words[i + last];
            if (end == wanted[last] || (compound && wanted.Length == 1 && end.Length > wanted[last].Length && end.EndsWith(wanted[last], StringComparison.Ordinal))) return true;
        }
        return false;
    }
}
