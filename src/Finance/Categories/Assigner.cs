using Base.Data;
using Finance.Contracts;
using Finance.Merchants;
using Finance.Transfers;
using Npgsql;

namespace Finance.Categories;

/// <summary>
/// What a person's own data decides for a new booking, loaded once per apply or per sync page (ARCHITECTURE 13.3): the categories and rules
/// (<see cref="Categorizer"/>), the merchant spellings, the transfer rules that mark a booking by themselves and the active contracts it may be a payment of. A page of 2 000 rows costs a few small
/// queries, not 2 000.
/// </summary>
public sealed class AssignmentContext(Categorizer categorizer, MerchantIndex merchants, IReadOnlyDictionary<(Guid Account, string Counterparty, bool Income), Guid?> transferRules, ContractIndex contracts, Dictionary<string, Guid>? brands = null, OwnAccountTokens? ownAccounts = null)
{
    private readonly Dictionary<string, Guid> _brands = brands ?? new(StringComparer.Ordinal);
    private readonly OwnAccountTokens own = ownAccounts ?? OwnAccountTokens.Empty;

    public Categorizer Categorizer { get; } = categorizer;
    public MerchantIndex Merchants { get; } = merchants;

    /// <summary>
    /// Decides nothing: no merchant, no category, no transfer mark, no contract. A booking a guest made on a shared account is written with it (ARCHITECTURE 17.9): the owner's rules, merchants
    /// and contracts must not answer a stranger's text, so nothing is assigned until the owner runs "Regeln anwenden" or links it by hand.
    /// </summary>
    public static AssignmentContext None { get; } = new(new Categorizer([], new Dictionary<string, Guid>()), MerchantIndex.Empty, new Dictionary<(Guid, string, bool), Guid?>(), ContractIndex.Empty) { _none = true };

    private bool _none;

    /// <summary>What a booking is assigned for its facts: merchant, category (null when none) with its source, and a transfer mark.</summary>
    /// <summary>The contract a booking is a payment of (ARCHITECTURE 14.2), or null. Money that leaves as a transfer can pay a contract (a savings plan): it stays paid and counts as a transfer, not as spending. The arriving leg pays none.</summary>
    public Guid? MatchContract(Guid accountId, string counterparty, decimal amount, string currency, DateOnly? day, bool transfer, Guid? current = null, bool counts = true) =>
        transfer && amount > 0 ? null : contracts.Match(counterparty, amount, currency, day, accountId, current, counts);

    /// <summary>Whether the contract is active: a link to one that is not is the history of an ended contract and is not judged again.</summary>
    public bool IsActiveContract(Guid contractId) => contracts.Has(contractId);

    /// <param name="currency">The booking's currency, with <paramref name="day"/> what the contract matcher needs; null: no contract is looked at.</param>
    /// <param name="linkedContract">A contract the person linked the booking to (its category counts); <paramref name="contractRefused"/>: the person said it pays none.</param>
    public Assigned Assign(Guid accountId, Facts f, string? currency = null, DateOnly? day = null, Guid? linkedContract = null, bool contractRefused = false)
    {
        if (_none) return default;
        var merchant = Merchants.Find(f.CounterpartyNorm);
        // no spelling of the person matches: a built-in brand (Amazon) names the merchant, as a rule's work
        string? merchantSource = null;
        if (merchant is null && MerchantBrands.Find(f.CounterpartyNorm) is { } brand && _brands.TryGetValue(brand, out var brandId)) (merchant, merchantSource) = (brandId, "rule");
        // a transfer rule with no target account (cash, a savings account kept elsewhere) marks a booking by itself; one with a target only confirms a pair
        var byMemory = f.Amount != 0 && f.CounterpartyNorm.Length > 0 && transferRules.TryGetValue((accountId, f.CounterpartyNorm, f.Amount > 0), out var target) && target is null;
        // the counterparty is another account of the person (its IBAN token): money moved between their own accounts is an Umbuchung, not spending
        byMemory |= f.Amount != 0 && own.IsOther(accountId, f.IbanToken);
        // an earlier "Ja": the same other side with the same kind of purpose
        byMemory |= f.Amount != 0 && f.CounterpartyNorm.Length > 0 && transferRules.TryGetValue((accountId, TransferFacts.RuleKey(f.CounterpartyNorm, f.Purpose), f.Amount > 0), out var said) && said is null;
        // the contract the booking pays (a transfer pays none) gives its category to Decide, after the person's own rules
        Guid? contractCategory = null;
        if (!byMemory && !contractRefused && currency is not null && f.Amount != 0 && (linkedContract ?? contracts.Match(f.Counterparty, f.Amount, currency, day, accountId, counts: false)) is { } paid) contractCategory = contracts.CategoryOf(paid);
        var decision = Categorizer.Decide(f with { MerchantId = merchant, ContractCategoryId = contractCategory });
        return new(merchant, decision.CategoryId, decision.Source, decision.MarkTransfer || byMemory, merchantSource);
    }

    /// <summary>
    /// Makes sure the merchant of every brand that one of the texts belongs to exists (found by its name, upper or lower case, else made once), before they are assigned. Writes, so a dry run does not call it.
    /// </summary>
    public async Task EnsureBrandsAsync(Finance.Logic.IWriteDb db, Guid userId, IEnumerable<string> counterpartyNorms, DateTimeOffset now, CancellationToken ct)
    {
        if (_none) return;
        foreach (var brand in counterpartyNorms.Select(MerchantBrands.Find).Where(b => b is not null).Distinct())
        {
            if (_brands.ContainsKey(brand!)) continue;
            var norm = MerchantIndex.Spelling(brand!);
            await db.ExecAsync("insert into merchants (id, user_id, name, name_norm, created_at, updated_at) values ($1, $2, $3, $4, $5, $5) on conflict (user_id, name_norm) do nothing", ct, Base.Core.Ids.New(), userId, brand, norm, now);
            var found = await db.QueryAsync("select id from merchants where user_id = $1 and name_norm = $2", r => r.GetGuid(0), ct, userId, norm);
            if (found.Count == 1) _brands[brand!] = found[0];
        }
    }
}

public readonly record struct Assigned(Guid? MerchantId, Guid? CategoryId, string? CategorySource, bool Transfer, string? MerchantSource = null);

/// <summary>Which bookings a re-assignment looks at: all of the person's, or those of one account, one merchant, one counterparty or direction, or the ones named.</summary>
public sealed record AssignScope(Guid? AccountId = null, Guid[]? Ids = null, Guid? MerchantId = null, string? CounterpartyNorm = null, bool? Income = null);

public sealed record AssignExample(Guid Id, DateOnly? Day, string Counterparty, string Amount, string Currency, Guid? Before, Guid? After);
public sealed record AssignResult(long Changes, long Protected, long Merchants, IReadOnlyList<AssignExample> Examples);

/// <summary>
/// The one place that decides again for bookings that exist (ARCHITECTURE 13.3): after a rule, a merchant, a spelling or a correction, in a sync that
/// changed a booking's words, and for "Erneut anwenden". It derives the merchant afresh, decides the category with <see cref="Categorizer"/> only where
/// the gate lets it (a category a person set or a file brought stays) and marks a transfer by a rule. It never changes <c>updated_at</c>: that is the moment
/// a person last changed a booking, and the rollback of an import trusts it.
/// </summary>
public sealed class Assigner(CategoryStore categories)
{
    private const int Chunk = 5000, Batch = 2000;

    /// <summary>Loads what <see cref="AssignmentContext"/> needs; seeds the person's categories first if this is the first time.</summary>
    public async Task<AssignmentContext> LoadAsync(Finance.Logic.IWriteDb db, Guid userId, CancellationToken ct)
    {
        await categories.EnsureSeededAsync(db, userId, ct);
        var active = await CategoryStore.ActiveByKeyAsync(db, userId, ct);
        var rules = await db.QueryAsync(
            """
            select id, origin, priority, match_field, match_mode, pattern, merchant_id, iban_token, direction, min_amount, max_amount, mcc, category_id, mark_transfer, stop
            from category_rules where user_id = $1 and is_enabled order by priority, created_at, id
            """, RuleStore.ReadRule, ct, userId);
        var spellings = await db.QueryAsync("select spelling_norm, merchant_id, created_at from merchant_spellings where user_id = $1", r => (r.GetString(0), r.GetGuid(1), r.Time(2)), ct, userId);
        var brandNorms = MerchantBrands.Names.Select(MerchantIndex.Spelling).ToArray();
        var brands = (await db.QueryAsync("select name_norm, id from merchants where user_id = $1 and name_norm = any($2::text[])", r => (Norm: r.GetString(0), Id: r.GetGuid(1)), ct, userId, brandNorms))
            .ToDictionary(m => MerchantBrands.Names.First(n => MerchantIndex.Spelling(n) == m.Norm), m => m.Id, StringComparer.Ordinal);
        return new(new Categorizer(rules, active, await LearnedHistory.LoadAsync(db, userId, ct)), new MerchantIndex(spellings), await Transfers.TransferRuleStore.LoadMarksAsync(db, userId, ct), await ContractStore.LoadIndexAsync(db, userId, ct), brands, await OwnAccountTokens.LoadAsync(db, userId, ct));
    }

    /// <summary>The same on a connection and transaction a store opened itself (an import, a sync).</summary>
    public Task<AssignmentContext> LoadAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, Guid userId, CancellationToken ct) => LoadAsync(new Finance.Logic.ConnDb(conn, tx), userId, ct);

    /// <summary>
    /// Decides again for the bookings of <paramref name="scope"/> and, unless <paramref name="dryRun"/>, writes what changed in chunks of 2 000 rows. The caller
    /// holds the account's lock for a write (the sync and the writer already do; a re-assignment of everything takes it account by account).
    /// </summary>
    public async Task<AssignResult> ReassignAsync(Finance.Logic.IWriteDb db, Guid userId, AssignmentContext ctx, AssignScope scope, bool dryRun, int examples, CancellationToken ct)
    {
        long changes = 0, blocked = 0, merchantsOnly = 0;
        var shown = new List<AssignExample>();
        var after = Guid.Empty;
        while (true)
        {
            var rows = await db.QueryAsync(
                $"""
                select b.id, b.account_id, b.counterparty, b.counterparty_norm, b.purpose, b.mcc, b.counter_iban_token, b.amount, b.currency, b.merchant_id, b.category_id,
                  b.category_source, b.is_transfer, b.transfer_source, b.transfer_id, b.day, b.contract_id, b.contract_source, b.merchant_source,
                  b.transfer_id is not null and exists (select 1 from bookings o join accounts oa on oa.user_id = o.user_id and oa.id = o.account_id
                    where o.user_id = b.user_id and o.transfer_id = b.transfer_id and o.id <> b.id and {PaymentProviders.AccountSql("oa")})
                    or (b.transfer_id is null and coalesce(b.transfer_source, '') = 'auto') as via_provider,
                  not b.is_ignored and {Finance.Contracts.ContractStore.Paid("b")} as is_payment
                from bookings b
                where b.user_id = $1 and b.id > $2 and ($3::uuid is null or b.account_id = $3) and ($4::uuid[] is null or b.id = any($4))
                  and ($5::uuid is null or b.merchant_id = $5) and ($6::text is null or b.counterparty_norm = $6) and ($7::boolean is null or (b.amount > 0) = $7)
                order by b.id limit $8
                """,
                r => new Row(r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetString(3), r.GetString(4), r.TextOrNull(5), r.IsDBNull(6) ? null : r.GetFieldValue<byte[]>(6), r.GetDecimal(7), r.GetString(8),
                    r.IsDBNull(9) ? null : r.GetGuid(9), r.IsDBNull(10) ? null : r.GetGuid(10), r.TextOrNull(11), r.GetBoolean(12), r.TextOrNull(13), !r.IsDBNull(14), r.IsDBNull(15) ? null : r.GetFieldValue<DateOnly>(15), r.IsDBNull(16) ? null : r.GetGuid(16), r.TextOrNull(17), r.TextOrNull(18), r.GetBoolean(19), r.GetBoolean(20)),
                ct, userId, after, scope.AccountId, scope.Ids, scope.MerchantId, scope.CounterpartyNorm, scope.Income, Chunk);
            if (rows.Count == 0) break;
            after = rows[^1].Id;

            if (!dryRun) await ctx.EnsureBrandsAsync(db, userId, rows.Select(r => r.CounterpartyNorm), DateTimeOffset.UtcNow, ct);
            var write = new List<(Row Row, Assigned Now, string? CategorySource, Guid? Category, bool Transfer, string? TransferSource, Guid? Contract, string? ContractSource)>();
            foreach (var row in rows)
            {
                var a = ctx.Assign(row.AccountId, new Facts(row.Amount, row.Counterparty, row.CounterpartyNorm, row.Purpose, row.Mcc, row.IbanToken, null), row.Currency, row.Day,
                    row.ContractSource == "manual" ? row.ContractId : null, row.ContractSource == "none");
                // a merchant the person or a file's name chose is theirs (a provider's only while the debit is linked to the provider account), like a category set by hand: the spellings do not decide it again (while the merchant exists)
                if (row.MerchantId is not null && (row.MerchantSource is "import" or "manual" || row.MerchantSource == "provider" && row.ViaProvider)) a = a with { MerchantId = row.MerchantId, MerchantSource = null };
                // the merchant a debit to PayPal got from the payment it funded stays while the pair is linked (ProviderMerchants); a merchant the bank's own text gives wins
                if (a.MerchantId is null && row.ViaProvider) a = a with { MerchantId = row.MerchantId, MerchantSource = null };
                var (category, source) = (row.CategoryId, row.CategorySource);
                if (Categorizer.IsProtected(source)) { if (a.CategoryId != category) blocked++; }
                else (category, source) = (a.CategoryId, a.CategorySource);
                // a transfer a person or a file marked, and a pair that is linked, are not ours to change; a mark of a rule follows the rules
                var movable = !row.Linked && row.TransferSource is null or "rule";
                var (transfer, transferSource) = movable ? (a.Transfer, a.Transfer ? "rule" : null) : (row.IsTransfer, row.TransferSource);
                var assigned = category != row.CategoryId || source != row.CategorySource || transfer != row.IsTransfer;
                // the catalogue telling its way better than before (catalog, now chain or word) is written but is no change anybody sees
                var seen = category != row.CategoryId || transfer != row.IsTransfer || source != row.CategorySource && !(Categorizer.IsCatalogue(source) && Categorizer.IsCatalogue(row.CategorySource));
                // a contract a person chose (or refused) stays, and so does an automatic link to a contract that is not active any more (its history, as RelinkAsync leaves it);
                // any other automatic link follows the contracts as they are now
                var (contract, contractSource) = row.ContractSource is "manual" or "none" || (transfer && row.ContractId is not null) || (row.ContractSource == "auto" && row.ContractId is { } linked && !ctx.IsActiveContract(linked)) ? (row.ContractId, row.ContractSource)
                    : ctx.MatchContract(row.AccountId, row.Counterparty, row.Amount, row.Currency, row.Day, transfer, row.ContractId, row.IsPayment) is { } found ? (found, "auto") : ((Guid?)null, (string?)null);
                // the source of the merchant: a brand's is "rule"; one that stays is what it was (a "rule" no brand gives any more is dropped)
                a = a with { MerchantSource = a.MerchantId is null ? null : a.MerchantSource ?? (a.MerchantId == row.MerchantId && row.MerchantSource != "rule" ? row.MerchantSource : null) };
                if (!assigned && a.MerchantId == row.MerchantId && a.MerchantSource == row.MerchantSource && contract == row.ContractId) continue;
                if (seen)
                {
                    changes++;
                    if (shown.Count < examples) shown.Add(new(row.Id, row.Day, row.Counterparty, MoneyJson.Text(row.Amount), row.Currency, row.CategoryId, category));
                }
                else if (a.MerchantId != row.MerchantId) merchantsOnly++;
                write.Add((row, a, source, category, transfer, transferSource, contract, contractSource));
            }
            if (dryRun) continue;
            foreach (var batch in write.Chunk(Batch))
                await db.ExecAsync(
                    """
                    update bookings b set merchant_id = t.m, merchant_source = t.ms, category_id = t.c, category_source = t.s, is_transfer = t.it, transfer_source = t.ts, contract_id = t.k, contract_source = t.ks
                    from unnest($2::uuid[], $3::uuid[], $4::uuid[], $5::text[], $6::boolean[], $7::text[], $8::uuid[], $9::text[], $10::text[]) as t(id, m, c, s, it, ts, k, ks, ms)
                    where b.user_id = $1 and b.id = t.id
                    """, ct, userId, batch.Select(w => w.Row.Id).ToArray(), batch.Select(w => w.Now.MerchantId).ToArray(), batch.Select(w => w.Category).ToArray(),
                    batch.Select(w => w.CategorySource).ToArray(), batch.Select(w => w.Transfer).ToArray(), batch.Select(w => w.TransferSource).ToArray(),
                    batch.Select(w => w.Contract).ToArray(), batch.Select(w => w.ContractSource).ToArray(), batch.Select(w => w.Now.MerchantSource).ToArray());
        }
        return new(changes, blocked, merchantsOnly, shown);
    }

    /// <summary>The same on a connection and transaction a store opened itself.</summary>
    public Task<AssignResult> ReassignAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, Guid userId, AssignmentContext ctx, AssignScope scope, bool dryRun, int examples, CancellationToken ct) =>
        ReassignAsync(new Finance.Logic.ConnDb(conn, tx), userId, ctx, scope, dryRun, examples, ct);

    private sealed record Row(Guid Id, Guid AccountId, string Counterparty, string CounterpartyNorm, string Purpose, string? Mcc, byte[]? IbanToken, decimal Amount, string Currency,
        Guid? MerchantId, Guid? CategoryId, string? CategorySource, bool IsTransfer, string? TransferSource, bool Linked, DateOnly? Day, Guid? ContractId, string? ContractSource, string? MerchantSource, bool ViaProvider, bool IsPayment);
}
