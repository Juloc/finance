using System.Security.Cryptography;
using System.Text;
using Finance.Bookings;
using Npgsql;

namespace Finance.Merchants;

/// <summary>A name as the bank writes it: normalised, one example as written, how many bookings carry it, whether any of them has no merchant.</summary>
public sealed record BankName(string Norm, string Example, long Count, bool Open);

/// <summary>What the AI said belongs together (<see cref="Name"/> null: only that these were asked about).</summary>
public sealed record NameOffer(string? Name, IReadOnlyList<string> Spellings);

/// <summary>Bank texts that probably mean one shop. <see cref="Merchant"/>: the merchant there is already, else one is made. <see cref="Whole"/>: the name itself can be a spelling, so that every further text that holds it comes along.</summary>
public sealed record MerchantGroup(string Key, string Name, Guid? Merchant, bool ByAi, bool Whole, IReadOnlyList<BankName> Names)
{
    public long Bookings => Names.Sum(n => n.Count);

    /// <summary>Changes when the name or a text of the group does, so that a page left open cannot take what it did not show.</summary>
    public string Stamp => MerchantGroups.Hash(Name + "\n" + string.Join('\n', Names.Select(n => n.Norm)));
}

/// <summary>
/// "Gleicher Händler" (ARCHITECTURE 13.14), pure: which bank texts without a merchant belong together. Two reasons: the same words once numbers, legal forms and the bank's own additions are out ("Markthalle 0412", "MARKTHALLE GMBH"), or the
/// AI said so. A group never takes a booking from a merchant there is, and what a spelling would take along stands in the group.
/// </summary>
public static class MerchantGroups
{
    public const int Most = 100, MostNames = 40, MostRows = 5000, NameWord = 4;

    /// <summary>The start of the key in <c>hint_answers</c> that says these are not one merchant.</summary>
    public const string ApartPrefix = "names:";

    /// <summary>The person's bank texts, those with the most bookings first.</summary>
    public static string NamesSql(bool forAi) =>
        $"""
         select b.counterparty_norm, (array_agg(b.counterparty order by b.day desc nulls last, b.id desc))[1], count(*), bool_or(b.merchant_id is null)
         from bookings b{(forAi ? " join accounts a on a.user_id = $1 and a.id = b.account_id and not a.ai_hidden" : "")}
         where b.user_id = $1 and b.status = 'booked' and b.counterparty_norm <> '' and not b.is_transfer and not b.is_ignored group by 1 order by 3 desc, 1 limit {MostRows}
         """;

    public const string MerchantsSql = "select s.spelling_norm, m.id, m.name, s.created_at from merchant_spellings s join merchants m on m.user_id = $1 and m.id = s.merchant_id where s.user_id = $1";
    public const string OffersSql = "select name, spellings from tidy_name_offers where user_id = $1 order by created_at desc, id";
    public const string ApartSql = $"select key from hint_answers where user_id = $1 and key like '{ApartPrefix}%'";

    public static BankName ReadName(NpgsqlDataReader r) => new(r.GetString(0), r.GetString(1), r.GetInt64(2), r.GetBoolean(3));
    public static KnownSpelling ReadMerchant(NpgsqlDataReader r) => new(r.GetString(0), r.GetGuid(1), r.GetString(2), r.GetFieldValue<DateTimeOffset>(3));
    public static NameOffer ReadOffer(NpgsqlDataReader r) => new(r.IsDBNull(0) ? null : r.GetString(0), r.GetFieldValue<string[]>(1));

    public static async Task<IReadOnlyList<MerchantGroup>> LoadAsync(Finance.Logic.IWriteDb db, Guid userId, CancellationToken ct) => Build(
        await db.QueryAsync(NamesSql(false), ReadName, ct, userId), await db.QueryAsync(MerchantsSql, ReadMerchant, ct, userId), await db.QueryAsync(OffersSql, ReadOffer, ct, userId),
        (await db.QueryAsync(ApartSql, r => r.GetString(0), ct, userId)).ToHashSet(StringComparer.Ordinal));

    private static readonly HashSet<string> Noise = new(StringComparer.Ordinal)
    { "AG", "GMBH", "MBH", "KG", "KGAA", "OHG", "SE", "SA", "SAS", "SARL", "SCA", "BV", "NV", "INC", "LTD", "LLC", "PLC", "AB", "EK", "CO", "UND", "SAGT", "DANKE", "FIL", "FILIALE", "NR" };

    // says what is sold, not who sells it: alone it is no name
    private static readonly HashSet<string> Kinds = new(StringComparer.Ordinal)
    {
        "APOTHEKE", "BAECKEREI", "BANK", "BAR", "BISTRO", "BUCHHANDLUNG", "CAFE", "FRISEUR", "GASTHAUS", "GEHALT", "HOTEL", "IMBISS", "KAUFHAUS", "KINO", "KIOSK", "LOHN", "MARKT", "METZGEREI", "MIETE", "MUSEUM", "PARKHAUS", "PIZZERIA",
        "PRAXIS", "RESTAURANT", "SPARKASSE", "STADT", "STADTWERKE", "STREAMING", "SUPERMARKT", "TANKSTELLE", "TAXI", "THEATER", "VERSICHERUNG", "ZAHNARZT",
    };

    /// <summary>The words that make the name, upper case with folded umlauts: without what the bank adds, numbers and legal forms. Empty when nothing is left.</summary>
    public static string Stem(string text) =>
        string.Join(' ', Counterparty.ProviderKey(CounterpartyName.Display(text)).Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(t => !t.Any(char.IsDigit) && !Noise.Contains(t)));

    public static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..20];

    internal static bool Holds(string norm, string spelling) => norm.Length >= spelling.Length && (" " + norm + " ").Contains(" " + spelling + " ", StringComparison.Ordinal);

    /// <summary>Whether a name can stand as a spelling of its own: a word of four letters that is not only a kind of shop.</summary>
    private static bool Says(string stem) => stem.Contains(' ') || stem.Length >= NameWord && !Kinds.Contains(stem);

    /// <summary>The spellings that are enough: one that holds another is found by the shorter one.</summary>
    public static IReadOnlyList<string> Enough(IEnumerable<string> spellings)
    {
        var kept = new List<string>();
        foreach (var s in spellings.Distinct(StringComparer.Ordinal).OrderBy(s => s.Length).ThenBy(s => s, StringComparer.Ordinal))
            if (!kept.Exists(k => Holds(s, k))) kept.Add(s);
        return kept;
    }

    /// <summary>The texts that have no merchant and that no spelling finds.</summary>
    public static List<BankName> Open(IReadOnlyList<BankName> names, IReadOnlyList<KnownSpelling> known)
    {
        var index = new MerchantIndex(known.Select(k => (k.Spelling, k.Merchant, k.Created)));
        return [.. names.Where(n => n.Open && index.Find(n.Norm) is null && MerchantBrands.Find(n.Norm) is null)];
    }

    public static IReadOnlyList<MerchantGroup> Build(IReadOnlyList<BankName> names, IReadOnlyList<KnownSpelling> known, IReadOnlyList<NameOffer> offers, IReadOnlySet<string> apart)
    {
        var open = Open(names, known);
        var free = open.ToDictionary(n => n.Norm, StringComparer.Ordinal);
        var byName = new Dictionary<string, (Guid Id, string Name)>(StringComparer.Ordinal);
        // a merchant by the words of its spellings; words two merchants share name neither
        var byStem = known.Select(k => (Stem: Stem(k.Spelling), k.Merchant, k.Name)).Concat(known.Select(k => (Stem: Stem(k.Name), k.Merchant, k.Name))).Where(x => x.Stem.Length > 0 && Says(x.Stem)).GroupBy(x => x.Stem)
            .Where(g => g.Select(x => x.Merchant).Distinct().Count() == 1).ToDictionary(g => g.Key, g => (Id: g.First().Merchant, g.First().Name), StringComparer.Ordinal);
        foreach (var k in known) { byName.TryAdd(MerchantIndex.Spelling(k.Name), (k.Merchant, k.Name)); byName.TryAdd(k.Spelling, (k.Merchant, k.Name)); }

        var found = new List<(string Reason, string Name, (Guid Id, string Name)? Merchant, bool Ai, List<BankName> Names)>();
        var stems = open.Select(n => (Name: n, Stem: Stem(n.Example))).Where(x => x.Stem.Length > 0).GroupBy(x => x.Stem).ToDictionary(g => g.Key, g => g.Select(x => x.Name).ToList(), StringComparer.Ordinal);
        // "Markthalle" with "Markthalle Nord": the shorter name is a text of its own and no mere kind of shop
        foreach (var stem in stems.Keys.OrderBy(s => s.Length).ThenBy(s => s, StringComparer.Ordinal).ToList())
        {
            var words = stem.Split(' ');
            var parent = Enumerable.Range(1, words.Length - 1).Select(n => string.Join(' ', words, 0, n)).FirstOrDefault(p => Says(p) && stems.ContainsKey(p));
            if (parent is null) continue;
            stems[parent].AddRange(stems[stem]);
            stems.Remove(stem);
        }
        foreach (var (stem, members) in stems)
        {
            var merchant = byStem.TryGetValue(stem, out var m) ? m : ((Guid, string)?)null;
            if (merchant is null && (members.Count < 2 || !Says(stem))) continue;
            found.Add((stem, merchant?.Item2 ?? Nice(members), merchant, false, members));
            foreach (var n in members) free.Remove(n.Norm);
        }
        foreach (var offer in offers)
        {
            if (offer.Name is not { } name || MerchantIndex.Spelling(name) is not { Length: > 0 } norm) continue;
            var members = offer.Spellings.Distinct().Select(s => free.GetValueOrDefault(s)).OfType<BankName>().ToList();
            var merchant = byName.TryGetValue(norm, out var m) ? m : ((Guid, string)?)null;
            if (members.Count < (merchant is null ? 2 : 1)) continue;
            found.Add(("ai " + norm, merchant?.Item2 ?? name, merchant, true, members));
            foreach (var n in members) free.Remove(n.Norm);
        }

        var groups = new List<MerchantGroup>();
        var texts = new Texts(names);
        var unowned = open.Select(n => n.Norm).ToHashSet(StringComparer.Ordinal);
        var index = new Lazy<MerchantIndex>(() => new(known.Select(k => (k.Spelling, k.Merchant, k.Created))));
        var mine = known.Select(k => (k.Merchant, k.Spelling)).ToLookup(k => k.Merchant, k => k.Spelling);
        foreach (var (reason, name, merchant, ai, members) in found.OrderByDescending(f => f.Names.Sum(n => n.Count)).ThenBy(f => f.Reason, StringComparer.Ordinal))
        {
            var key = Hash(reason);
            if (apart.Contains(ApartPrefix + key)) continue;
            var spellings = Enough(members.Select(n => n.Norm));
            // what the spellings would take along although nobody named it, as long as no other group has it
            foreach (var other in spellings.SelectMany(texts.Holding)) if (free.Remove(other.Norm)) members.Add(other);
            if (Takes(spellings, merchant?.Id, texts, index, mine)) continue;
            var own = MerchantIndex.Spelling(name);
            var whole = merchant is null && Says(Stem(name)) && texts.Holding(own).Where(n => unowned.Contains(n.Norm)).All(members.Contains) && !Takes([own], null, texts, index, mine);
            groups.Add(new(key, name, merchant?.Id, ai, whole, [.. members.OrderByDescending(n => n.Count).ThenBy(n => n.Norm, StringComparer.Ordinal).Take(MostNames)]));
        }
        return groups;
    }

    /// <summary>Whether a spelling would win a text that another merchant has: it is longer than what that merchant is found by.</summary>
    private static bool Takes(IReadOnlyList<string> spellings, Guid? merchant, Texts texts, Lazy<MerchantIndex> index, ILookup<Guid, string> mine)
    {
        if (mine.Count == 0) return false;
        foreach (var n in spellings.SelectMany(texts.Holding).DistinctBy(n => n.Norm))
            if (spellings.Where(s => Holds(n.Norm, s)).MaxBy(s => s.Length) is { } s && index.Value.Find(n.Norm) is { } has && has != merchant && !mine[has].Any(x => x.Length >= s.Length && Holds(n.Norm, x))) return true;
        return false;
    }

    /// <summary>The bank's texts by their words, so that the ones holding a spelling are found without looking at all of them for every group.</summary>
    private sealed class Texts
    {
        private readonly Dictionary<string, List<BankName>> _byWord = new(StringComparer.Ordinal);

        public Texts(IReadOnlyList<BankName> names)
        {
            foreach (var n in names)
                foreach (var word in n.Norm.Split(' ', StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.Ordinal))
                    if (_byWord.TryGetValue(word, out var with)) with.Add(n); else _byWord[word] = [n];
        }

        /// <summary>The texts that hold the spelling as whole words: looked for among those with its rarest word.</summary>
        public IEnumerable<BankName> Holding(string spelling)
        {
            List<BankName>? rarest = null;
            foreach (var word in spelling.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                if (!_byWord.TryGetValue(word, out var with)) return [];
                if (rarest is null || with.Count < rarest.Count) rarest = with;
            }
            return rarest?.Where(n => Holds(n.Norm, spelling)) ?? [];
        }
    }

    /// <summary>The name to offer: the shortest text as a page shows it, without numbers and the legal form.</summary>
    private static string Nice(IReadOnlyList<BankName> members)
    {
        var shown = members.Select(n => CounterpartyName.Display(n.Example)).OrderBy(x => Stem(x).Length).ThenBy(x => x.All(c => !char.IsLower(c))).ThenBy(x => x.Length).ThenBy(x => x, StringComparer.Ordinal).First();
        var words = shown.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => Counterparty.ProviderKey(w) is { Length: > 0 } k && !k.Any(char.IsDigit) && !Noise.Contains(k));
        var name = string.Join(' ', words).Trim(' ', ',', '-', '.');
        return name.Length == 0 ? shown : name.Length <= 100 ? name : name[..100].TrimEnd();
    }
}

/// <summary>A spelling of a merchant there is.</summary>
public sealed record KnownSpelling(string Spelling, Guid Merchant, string Name, DateTimeOffset Created);
