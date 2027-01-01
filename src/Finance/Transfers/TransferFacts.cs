using Base.Data;
using Finance.Bookings;
using Npgsql;

namespace Finance.Transfers;

/// <summary>One of the person's own accounts, as far as a transfer is concerned.</summary>
public sealed record OwnAccount(Guid Id, string Kind, string Name, string Institution);

/// <summary>
/// What the detection knows about a person beside the bookings (ARCHITECTURE 13.2): their name, their accounts and the account references. <see cref="Of"/> adds it to a candidate.
/// </summary>
public sealed class TransferFacts
{
    // words of a settlement of a card, as banks write them on the account that pays it, and what the card's own account writes when the money arrives
    private static readonly string[] Settlement = ["KREDITKARTENABRECHNUNG", "KREDITKARTEN ABRECHNUNG", "KARTENABRECHNUNG", "KARTENABSCHLUSS", "KREDITKARTENABSCHLUSS", "KREDITKARTE ABRECHNUNG", "CREDIT CARD SETTLEMENT"];
    private static readonly string[] Arrival = [.. Settlement, "EINZUG", "ZAHLUNG ERHALTEN", "AUSGLEICH", "LASTSCHRIFT"];

    // words a bank or a person writes for the kind of a booking: alone, or with a date or a number, they name nobody
    private static readonly HashSet<string> Kinds = new(StringComparer.Ordinal)
    {
        "EINGANG", "GUTSCHRIFT", "UEBERWEISUNG", "DAUERAUFTRAG", "SPARPLAN", "UMBUCHUNG", "UEBERTRAG", "ZAHLUNG", "SPAREN", "EINZAHLUNG", "AUFLADUNG", "BANKGUTSCHRIFT",
        "INCOMING", "CREDIT", "TRANSFER", "STANDING", "ORDER", "SAVINGS", "PLAN", "PAYMENT", "DEPOSIT",
    };

    private static readonly string[] CashWords = ["BARGELD", "BARGELDAUSZAHLUNG", "BARGELDEINZAHLUNG", "BARAUSZAHLUNG", "BAREINZAHLUNG", "GELDAUTOMAT", "ATM", "CASH"];

    private static readonly string[] Months = ["JANUAR", "FEBRUAR", "MAERZ", "APRIL", "MAI", "JUNI", "JULI", "AUGUST", "SEPTEMBER", "OKTOBER", "NOVEMBER", "DEZEMBER", "JANUARY", "FEBRUARY", "MARCH", "MAY", "JUNE", "JULY", "OCTOBER", "DECEMBER"];

    /// <summary>Whether a counterparty (as a provider key) is only such words and numbers; a word beside a real name stays a name.</summary>
    public static bool NamesNobody(string key)
    {
        var words = key.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return words.Any(Kinds.Contains) && words.All(w => Kinds.Contains(w) || w.All(char.IsAsciiDigit));
    }

    // the small words between them
    private static readonly string[] Between = ["AUF", "VON", "AN", "NACH", "ZU", "VOM", "TO", "FROM", "ON"];

    /// <summary>Whether a purpose holds nothing but words for the kind of booking, the person's own names and accounts, dates and numbers: "Erstattung Finanzamt" names somebody else.</summary>
    private bool PurposeNamesNobody(string purpose)
    {
        var text = " " + Counterparty.ProviderKey(purpose) + " ";
        foreach (var account in _accounts.Where(a => a.Name.Length >= 3).OrderByDescending(a => a.Name.Length)) text = text.Replace(" " + account.Name + " ", " ", StringComparison.Ordinal);
        var own = _names.Words.ToHashSet(StringComparer.Ordinal);
        return text.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(w => Kinds.Contains(w) || own.Contains(w) || Between.Contains(w) || Months.Contains(w) || w.Any(char.IsAsciiDigit));
    }

    /// <summary>What kind of booking a purpose says it is: its words without numbers, references and month names.</summary>
    public static string PurposeKind(string purpose) =>
        string.Join(' ', Counterparty.ProviderKey(purpose).Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => !w.Any(char.IsAsciiDigit) && !Months.Contains(w)));

    /// <summary>What a "Ja" teaches for later: this other side with this kind of purpose (the bar never stands in a normalised name).</summary>
    public static string RuleKey(string counterpartyNorm, string purpose) => counterpartyNorm + "|" + PurposeKind(purpose);

    private readonly OwnNames _names;
    private readonly List<(Guid Id, string Kind, string Name, string Institution)> _accounts;
    private readonly HashSet<string> _tokens;

    public TransferFacts(OwnNames names, IReadOnlyList<OwnAccount> accounts, IEnumerable<byte[]> tokens)
    {
        _names = names;
        _accounts = [.. accounts.Select(a => (a.Id, a.Kind, Counterparty.ProviderKey(a.Name), Counterparty.ProviderKey(a.Institution)))];
        _tokens = [.. tokens.Select(Convert.ToHexString)];
    }

    /// <summary>The own accounts a counterparty names by the account's name, or by the bank or broker that holds it (whole words; a name too short or too common says nothing).</summary>
    private Guid[]? Named(Guid own, string counterparty)
    {
        if (counterparty.Length == 0) return null;
        var text = " " + counterparty + " ";
        bool Says(string name) => name.Length >= 3 && name is not ("BANK" or "KONTO" or "GIRO" or "CASH" or "BAR" or "BARGELD") && text.Contains(" " + name + " ", StringComparison.Ordinal);
        var found = _accounts.Where(a => a.Id != own && (Says(a.Name) || Says(a.Institution))).Select(a => a.Id).ToArray();
        return found.Length == 0 ? null : found;
    }

    private static bool Says(string text, string[] words)
    {
        if (text.Length == 0) return false;
        var padded = " " + text + " ";
        return words.Any(w => padded.Contains(" " + w + " ", StringComparison.Ordinal));
    }

    public TransferCandidate Of(TransferCandidate c)
    {
        var counterparty = Counterparty.ProviderKey(c.CounterpartyNorm);
        var account = _accounts.FirstOrDefault(a => a.Id == c.AccountId);
        // the text of a leg that was marked by hand may be the app's own, which is no evidence of the bank's
        var named = c.Marked ? null : Named(c.AccountId, counterparty);
        var text = " " + counterparty + " ";
        var byName = named?.Where(id => _accounts.Any(a => a.Id == id && a.Name.Length >= 3 && !_accounts.Any(o => o.Institution == a.Name) && text.Contains(" " + a.Name + " ", StringComparison.Ordinal))).ToArray();
        var own = _names.Is(c.CounterpartyNorm);
        return c with
        {
            OwnName = own,
            Named = named,
            AccountNamed = byName is { Length: > 0 } ? byName : null,
            BankOnly = !own && byName is not { Length: > 0 } && _accounts.Any(a => a.Institution.Length >= 3 && text.Contains(" " + a.Institution + " ", StringComparison.Ordinal)),
            Generic = NamesNobody(counterparty),
            PlainPurpose = PurposeNamesNobody(c.Purpose),
            Cash = Says(counterparty, CashWords) || Says(Counterparty.ProviderKey(c.Purpose), CashWords),
            OnCash = account.Kind == "cash",
            Card = account.Kind == "credit_card",
            Settles = Says(counterparty, Settlement) || Says(Counterparty.ProviderKey(c.Purpose), Settlement),
            CardSide = Says(counterparty, Arrival),
            Stranger = c.CounterToken is { Length: > 0 } token && !_tokens.Contains(Convert.ToHexString(token)),
        };
    }

    // which funding rows of a provider's account stand beside the purchase they paid: the same other side, the opposite amount, a day apart at most, each purchase once
    private static List<TransferCandidate> Bought(List<TransferCandidate> all)
    {
        var purchases = all.Where(c => c.ProviderAccount && c.Amount < 0).ToList();
        for (var i = 0; i < all.Count && purchases.Count > 0; i++)
        {
            var row = all[i];
            if (!row.ProviderAccount || row.Amount <= 0) continue;
            var paid = purchases.FindIndex(p => p.AccountId == row.AccountId && p.Amount == -row.Amount && p.CounterpartyNorm == row.CounterpartyNorm && TransferDetection.Gap(p, row) <= 1);
            if (paid < 0) continue;
            purchases.RemoveAt(paid);
            all[i] = row with { Bought = true };
        }
        return all;
    }

    /// <summary>The pairs of the free bookings of a person: a booking whose rule says "to an account that is not kept here" has no partner to find; refused pairs are never linked or offered.</summary>
    public IReadOnlyList<TransferPair> Pairs(IEnumerable<TransferCandidate> free, IReadOnlyDictionary<(Guid Account, string Counterparty, bool Income), Guid?> rules, IReadOnlyCollection<(Guid A, Guid B)> refused, Guid[]? accounts = null) =>
        TransferDetection.Find(TransferCandidates.Possible(Bought([.. free.Where(c => !Elsewhere(c, rules)).Select(Of)]), accounts), rules, refused);

    private static bool Elsewhere(TransferCandidate c, IReadOnlyDictionary<(Guid Account, string Counterparty, bool Income), Guid?> rules) =>
        rules.TryGetValue((c.AccountId, c.CounterpartyNorm, c.Amount > 0), out var t) && t is null;

    // words of a broker, a depot or a savings plan
    private static readonly string[] Savings = ["SPARPLAN", "SPARVERTRAG", "SPARRATE", "BAUSPAR", "BAUSPARKASSE", "DEPOT", "TAGESGELD", "FESTGELD", "TRADE REPUBLIC", "SCALABLE", "FLATEX", "SMARTBROKER"];

    private static bool SavingsWords(TransferCandidate c)
    {
        var padded = " " + Counterparty.ProviderKey(c.CounterpartyNorm) + " " + Counterparty.ProviderKey(c.Purpose) + " ";
        return Savings.Any(w => padded.Contains(" " + w + " ", StringComparison.Ordinal));
    }

    /// <summary>
    /// The bookings to ask "Ist das eine Umbuchung?" about without a counterpart: the other side is the person's own name, an own account or its bank, or a broker or savings plan. Those of the same other side and kind of purpose
    /// on the same account in the same direction are one question, newest first: <paramref name="answered"/> are asked no more, <paramref name="paired"/> the bookings that are asked about as a pair.
    /// </summary>
    public IReadOnlyList<IReadOnlyList<TransferCandidate>> OneSidedGroups(IEnumerable<TransferCandidate> free, IReadOnlySet<(Guid Account, string Counterparty, bool Income)> answered, IReadOnlySet<Guid> paired) =>
        [.. free.Where(c => !c.Marked && c.CounterpartyNorm.Length > 0 && !paired.Contains(c.Id) && !answered.Contains((c.AccountId, c.CounterpartyNorm, c.Amount > 0)) && !answered.Contains((c.AccountId, RuleKey(c.CounterpartyNorm, c.Purpose), c.Amount > 0)))
            .Select(Of).Where(c => c.OwnName || c.Named is not null || SavingsWords(c))
            .GroupBy(c => (c.AccountId, Key: RuleKey(c.CounterpartyNorm, c.Purpose), c.Amount > 0)).Select(g => (IReadOnlyList<TransferCandidate>)[.. g.OrderByDescending(c => c.Day).ThenBy(c => c.Id)])];

    /// <summary>One of each question, the newest.</summary>
    public IReadOnlyList<TransferCandidate> OneSided(IEnumerable<TransferCandidate> free, IReadOnlySet<(Guid Account, string Counterparty, bool Income)> answered, IReadOnlySet<Guid> paired) =>
        [.. OneSidedGroups(free, answered, paired).Select(g => g[0]).OrderByDescending(c => c.Day).ThenBy(c => c.Id)];

    /// <summary>
    /// The open questions: equal ones are one. Pairs the app is not sure of by their two accounts, the other side of the leaving leg (dates and numbers aside) and the kind of its purpose.
    /// The first of each pair is the leaving leg. Biggest sum first.
    /// </summary>
    public IReadOnlyList<IReadOnlyList<(TransferCandidate First, TransferCandidate? Second)>> Groups(IReadOnlyList<TransferCandidate> free, IReadOnlyDictionary<(Guid Account, string Counterparty, bool Income), Guid?> rules,
        IReadOnlyCollection<(Guid A, Guid B)> refused, IReadOnlySet<(Guid Account, string Counterparty, bool Income)> answered)
    {
        var byId = free.ToDictionary(c => c.Id);
        var offered = Pairs(free, rules, refused).Where(p => p.Confidence != TransferPair.Auto)
            .Select(p => byId[p.First].Amount < 0 ? (First: byId[p.First], Second: byId[p.Second]) : (First: byId[p.Second], Second: byId[p.First])).ToList();
        static string Who(string norm) => string.Join(' ', norm.Split(' ').Where(w => !w.All(char.IsAsciiDigit)));
        var pairs = offered.GroupBy(p => (p.First.AccountId, Other: p.Second.AccountId, Who(p.First.CounterpartyNorm), PurposeKind(p.First.Purpose)))
            .Select(g => (IReadOnlyList<(TransferCandidate First, TransferCandidate? Second)>)[.. g.OrderByDescending(p => p.First.Day).ThenBy(p => p.First.Id).Select(p => (p.First, (TransferCandidate?)p.Second))]);
        var alone = OneSidedGroups(free, answered, offered.SelectMany(p => new[] { p.First.Id, p.Second.Id }).ToHashSet())
            .Select(g => (IReadOnlyList<(TransferCandidate First, TransferCandidate? Second)>)[.. g.Select(c => (c, (TransferCandidate?)null))]);
        return [.. pairs.Concat(alone).OrderByDescending(g => g.Sum(i => Math.Abs(i.First.Amount))).ThenBy(g => g[0].First.Id)];
    }

    /// <summary>The one own account a counterparty names, or null: where "Ja" saves at once.</summary>
    public static Guid? Recognised(TransferCandidate asked) => asked.Named is { Count: 1 } one ? one.First() : null;

    /// <summary>The counterparts one booking can have, the best first: the other accounts' free bookings of the same amount with the other sign, up to <paramref name="days"/> days apart.</summary>
    public IReadOnlyList<(TransferCandidate Other, int Score, int Gap)> Matches(TransferCandidate of, IEnumerable<TransferCandidate> free, IReadOnlyDictionary<(Guid Account, string Counterparty, bool Income), Guid?> rules, int days)
    {
        var mine = Of(of);
        return [.. free.Where(c => c.AccountId != mine.AccountId && c.Amount == -mine.Amount && c.Currency == mine.Currency && TransferDetection.Gap(c, mine) <= days)
            .Select(Of).Select(c => (Other: c, Score: TransferDetection.Score(mine, c, rules), Gap: TransferDetection.Gap(mine, c))).OrderByDescending(x => x.Score).ThenBy(x => x.Gap).ThenBy(x => x.Other.Id)];
    }

    /// <summary>The statements, for a batch or a connection of the caller's; every one names the owner (<c>$1</c>).</summary>
    public const string AccountsSql = "select id, kind, name, institution from accounts where user_id = $1";
    public const string TokensSql = "select iban_token from accounts where user_id = $1 and iban_token is not null union select token from account_ids where user_id = $1 and kind = 'iban'";

    /// <summary>The person's name in the app, the holders the banks named, and what stood on moves whose account reference was one of theirs.</summary>
    public const string NamesSql =
        """
        select name from users where id = $1
        union select holder_name from bank_accounts where user_id = $1 and holder_name <> ''
        union select distinct b.counterparty from bookings b
          where b.user_id = $1 and b.counter_iban_token is not null and exists (select 1 from accounts a where a.user_id = $1 and a.iban_token = b.counter_iban_token and a.id <> b.account_id)
        """;

    public static OwnAccount ReadAccount(NpgsqlDataReader r) => new(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3));

    public static async Task<TransferFacts> LoadAsync(Finance.Logic.IWriteDb db, Guid userId, CancellationToken ct) =>
        new(OwnNames.From(await db.QueryAsync(NamesSql, r => r.GetString(0), ct, userId)), await db.QueryAsync(AccountsSql, ReadAccount, ct, userId),
            await db.QueryAsync(TokensSql, r => r.GetFieldValue<byte[]>(0), ct, userId));

    public static Func<TransferFacts> Add(SqlBatch batch, Guid userId)
    {
        var names = batch.Add(NamesSql, r => r.GetString(0), userId);
        var accounts = batch.Add(AccountsSql, ReadAccount, userId);
        var tokens = batch.Add(TokensSql, r => r.GetFieldValue<byte[]>(0), userId);
        return () => new(OwnNames.From(names.Items), accounts.Items, tokens.Items);
    }
}
