namespace Finance.Categories;

/// <summary>What a rule looks at: the booking as it stands (never its raw row).</summary>
public sealed record Facts(decimal Amount, string Counterparty, string CounterpartyNorm, string Purpose, string? Mcc, byte[]? IbanToken, Guid? MerchantId, Guid? ContractCategoryId = null);

/// <summary>
/// One rule of a person, or what the app learned from a correction (<c>origin = learned</c>): one table, one engine (ARCHITECTURE 13.1).
/// <see cref="Matches"/> is pure and ported from FullWorth's <c>TransactionRuleEngine.MatchesRule</c> with its tests.
/// </summary>
public sealed record CategoryRule(
    Guid Id, string Origin, int Priority, string MatchField, string MatchMode, string Pattern, Guid? MerchantId, byte[]? IbanToken, string Direction,
    decimal? MinAmount, decimal? MaxAmount, string? Mcc, Guid? CategoryId, bool MarkTransfer, bool Stop)
{
    public const string Own = "own", Learned = "learned";
    public static readonly string[] Fields = ["any", "counterparty", "counterparty_norm", "purpose", "merchant", "mcc", "iban"];
    public static readonly string[] Modes = ["contains", "equals", "starts_with", "ends_with"];
    public static readonly string[] Directions = ["any", "in", "out"];

    /// <summary>Whether the rule applies to the booking. An empty pattern matches every booking (a rule may be only "from 500 €, outgoing").</summary>
    public bool Matches(Facts f)
    {
        if (Direction == "in" && f.Amount <= 0 || Direction == "out" && f.Amount >= 0) return false;
        var abs = Math.Abs(f.Amount);
        if (MinAmount is { } min && abs < min || MaxAmount is { } max && abs > max) return false;
        if (!string.IsNullOrWhiteSpace(Mcc) && !string.Equals(Mcc.Trim(), f.Mcc?.Trim(), StringComparison.OrdinalIgnoreCase)) return false;
        switch (MatchField)
        {
            case "merchant": return MerchantId is { } m && f.MerchantId == m;
            case "iban": return IbanToken is { } token && f.IbanToken is { } own && token.AsSpan().SequenceEqual(own);
        }
        var text = MatchField switch
        {
            "counterparty" => f.Counterparty,
            "counterparty_norm" => f.CounterpartyNorm,
            "purpose" => f.Purpose,
            "mcc" => f.Mcc,
            _ => string.Join(' ', new[] { f.Counterparty, f.CounterpartyNorm, f.Purpose, f.Mcc }.Where(x => !string.IsNullOrWhiteSpace(x))),
        };
        return TextMatches(text, Pattern, MatchMode);
    }

    /// <summary>A text against a pattern, case-insensitively, after trimming both: an empty pattern matches everything, a missing text never matches a pattern.</summary>
    public static bool TextMatches(string? text, string pattern, string mode)
    {
        if (string.IsNullOrWhiteSpace(pattern)) return true;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var (t, p) = (text.Trim(), pattern.Trim());
        return mode switch
        {
            "equals" => string.Equals(t, p, StringComparison.OrdinalIgnoreCase),
            "starts_with" => t.StartsWith(p, StringComparison.OrdinalIgnoreCase),
            "ends_with" => t.EndsWith(p, StringComparison.OrdinalIgnoreCase),
            _ => t.Contains(p, StringComparison.OrdinalIgnoreCase),
        };
    }
}

/// <summary>What <see cref="Categorizer"/> decided: a category and who decided it (null for none), and whether a rule marks the booking as a transfer.</summary>
public readonly record struct Decision(Guid? CategoryId, string? Source, bool MarkTransfer)
{
    public static readonly Decision None = new(null, null, false);
}

/// <summary>
/// The one order in which the app assigns a category (ARCHITECTURE 13.2), pure, called by the writer, the recategorising and the preview so the three can
/// never differ. The gate in front of it (a category the person set or a file brought is never changed by anything automatic) is the caller's
/// (<see cref="IsProtected"/>): this decides only for a booking that may be decided. Then: the person's rules in their order, the category of the contract the booking pays, the learned ones (the
/// merchant first, then the counterparty, each for its direction), what the person's own history shows (<see cref="LearnedHistory"/>: the merchant, else the counterparty, with at least three
/// decided bookings, all the same category), the built-in catalogue; nothing matched is no category.
/// </summary>
public sealed class Categorizer
{
    /// <summary>Who decided: <c>chain</c>, <c>word</c> and <c>mcc</c> are the catalogue's ways, <c>catalog</c> its purpose words (and what it decided before the ways were told apart); <c>ai</c> is kept for a category the AI gives.</summary>
    public const string Manual = "manual", Import = "import", Rule = "rule", Learned = "learned", CatalogSource = "catalog", ContractSource = "contract", Chain = "chain", Word = "word", Mcc = "mcc", Ai = "ai";

    private readonly CategoryRule[] _own;
    private readonly Dictionary<(Guid, bool), Guid> _byMerchant = [];
    private readonly Dictionary<(string, bool), Guid> _byText = new();
    private readonly IReadOnlyDictionary<string, Guid> _activeByKey;
    private readonly Dictionary<(string, string, bool, bool, bool), Decision> _remembered = new();
    private readonly LearnedHistory _history;
    private readonly HashSet<Guid> _active;

    /// <param name="rules">Every enabled rule, the person's already in the order they apply (priority, then age, then id).</param>
    /// <param name="activeByKey">The person's categories that are not archived, by key.</param>
    /// <param name="history">What the person's decided bookings show (null: nothing).</param>
    public Categorizer(IEnumerable<CategoryRule> rules, IReadOnlyDictionary<string, Guid> activeByKey, LearnedHistory? history = null)
    {
        _activeByKey = activeByKey;
        _history = history ?? LearnedHistory.Empty;
        _active = [.. activeByKey.Values];
        var all = rules.ToArray();
        _own = [.. all.Where(r => r.Origin == CategoryRule.Own)];
        foreach (var r in all.Where(r => r is { Origin: CategoryRule.Learned, CategoryId: not null }))
        {
            if (r.MatchField == "merchant" && r.MerchantId is { } m) _byMerchant[(m, r.Direction == "in")] = r.CategoryId!.Value;
            else if (r.MatchField == "counterparty_norm") _byText[(r.Pattern, r.Direction == "in")] = r.CategoryId!.Value;
        }
    }

    /// <summary>A source the app itself decided: the person may confirm it, and a run may decide it again.</summary>
    public static bool IsAutomatic(string? source) => source is not null && !IsProtected(source);

    /// <summary>One of the catalogue's ways (a guess from public facts, not the person's own word).</summary>
    public static bool IsCatalogue(string? source) => source is CatalogSource or Chain or Word or Mcc;

    /// <summary>A category that a person set or a file brought: nothing automatic changes it.</summary>
    public static bool IsProtected(string? source) => source is Manual or Import;

    public Decision Decide(Facts f)
    {
        var mark = false;
        Guid? chosen = null;
        foreach (var rule in _own)
        {
            if (!rule.Matches(f)) continue;
            (chosen, mark) = (rule.CategoryId, rule.MarkTransfer);
            if (rule.Stop) break;
        }
        if (chosen is { } byRule) return new(byRule, Rule, mark);

        // a booking that pays a contract with a category has it (a transfer rule's mark means it pays nothing); a category archived since is no answer
        if (!mark && f.ContractCategoryId is { } byContract && _active.Contains(byContract)) return new(byContract, ContractSource, false);

        if (f.Amount != 0)
        {
            var income = f.Amount > 0;
            if (f.MerchantId is { } merchant && _byMerchant.TryGetValue((merchant, income), out var m)) return new(m, Learned, mark);
            if (f.CounterpartyNorm.Length > 0 && _byText.TryGetValue((f.CounterpartyNorm, income), out var t)) return new(t, Learned, mark);
            // the person's history: the merchant, else the counterparty (a category that is archived since is no answer)
            if (f.MerchantId is { } known ? _history.ByMerchant.TryGetValue((known, income), out var h) : f.CounterpartyNorm.Length > 0 && _history.ByText.TryGetValue((f.CounterpartyNorm, income), out h))
                if (_active.Contains(h)) return new(h, Learned, mark);
        }

        // the catalogue answers the same for the same words, and a person's bookings repeat their counterparties: ask it once per text
        var key = (f.Counterparty, f.Purpose, f.Amount > 0, f.Amount < 0, f.IbanToken is not null);
        if (f.Mcc is null && _remembered.TryGetValue(key, out var seen)) return seen with { MarkTransfer = mark };
        var found = Catalog.Explain(f.Amount, f.Counterparty, f.Purpose, f.Mcc, f.IbanToken is not null) is { } shop && Resolve(shop.Key) is { } id ? new Decision(id, shop.Source, false) : Decision.None;
        if (f.Mcc is null) _remembered[key] = found;
        return found with { MarkTransfer = mark };
    }

    /// <summary>A key to the person's active category, falling up the dotted path (<c>a.b.c</c>, <c>a.b</c>, <c>a</c>) until one exists; none when none does.</summary>
    private Guid? Resolve(string key)
    {
        while (key.Length > 0)
        {
            if (_activeByKey.TryGetValue(key, out var id)) return id;
            var dot = key.LastIndexOf('.');
            if (dot < 0) break;
            key = key[..dot];
        }
        return null;
    }
}
