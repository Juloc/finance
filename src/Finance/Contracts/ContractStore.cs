using Base.Core;
using Base.Data;
using Finance.Accounts;
using Finance.Audit;
using Finance.Bookings;
using Finance.Expected;
using Finance.Hints;
using Finance.Logic;
using Finance.Services;
using Finance.Shares;
using Microsoft.Extensions.Logging;
using Npgsql;
using System.Text.Json.Serialization;

namespace Finance.Contracts;

/// <summary>What a person sets on a contract (ARCHITECTURE 14.1). The amount is the magnitude of one payment.</summary>
public sealed record ContractFields(string Direction, string Name, decimal Amount, string Currency, string Cycle, int Interval, DateOnly AnchorOn, DateOnly? EndsOn, Guid? AccountId, Guid? CategoryId,
    bool IsActive, bool CountsAsFixedCost, DateOnly? MinTermEndsOn, int? NoticeValue, string? NoticeUnit, bool AutoRenews, string CancelState, DateOnly? CancelSentOn, DateOnly? CancelConfirmedOn,
    string CustomerNumber, string Contact, string Note, bool AutoDetected = false, string MatchText = "", int? RenewMonths = null);

/// <summary>A contract as the browser sees it: its fields (the amount as text, like every amount of the API) and what is derived from them and from its payments (never stored).</summary>
public sealed record ContractRow(Guid Id, string Direction, string Name, string Amount, string Currency, string Cycle, int Interval, DateOnly AnchorOn, DateOnly? EndsOn, Guid? AccountId, Guid? CategoryId,
    bool IsActive, bool CountsAsFixedCost, bool AutoDetected, DateOnly? MinTermEndsOn, int? NoticeValue, string? NoticeUnit, bool AutoRenews, string CancelState, DateOnly? CancelSentOn, DateOnly? CancelConfirmedOn,
    string CustomerNumber, string Contact, string Note, DateOnly? NextDay, string PerMonth, string PerYear, DateOnly? CancelBy, DateOnly? MissingSince, long Payments, DateOnly? LastPaid, Guid? MerchantId, bool Ended, string MatchText)
{
    /// <summary>By how many months a term after the first one renews; null: by the payment rhythm.</summary>
    public int? RenewMonths { get; init; }

    /// <summary>The anchor the due days are counted from (<see cref="ContractSchedule.DueAnchor"/>): <see cref="AnchorOn"/>, unless the payments came on another day.</summary>
    [JsonIgnore] public DateOnly DueAnchor { get; init; }

    /// <summary>Set when the payments stopped (<see cref="ContractSchedule.Stopped"/>): the first due day nothing came for, until a payment comes again.</summary>
    public DateOnly? StoppedSince { get; init; }

    /// <summary>The day of the first booked payment, and the account the contract is paid from (its own, else the one of its newest payment).</summary>
    [JsonIgnore] public DateOnly? FirstPaid { get; init; }

    [JsonIgnore] public Guid? UsualAccount { get; init; }

    /// <summary>The newer contract this one is probably the same as, while that question is open (<see cref="ContractRenames"/>).</summary>
    [JsonIgnore] public Guid? ReplacedBy { get; init; }

    /// <summary>A question whether this contract and another are one is open: it has no hint of its own about payments meanwhile.</summary>
    [JsonIgnore] public bool InQuestion { get; init; }

    /// <summary>The newest payment that was missed (<see cref="MissingSince"/> is the oldest): the reason of the hint, so another missed payment is a new one.</summary>
    public DateOnly? MissingLast { get; init; }

    /// <summary>A running contract no payment was ever linked to ("Noch keine Zahlung gefunden"): there is nothing it could miss, so nothing is reported month after month.</summary>
    public bool NoPaymentYet { get; init; }

    /// <summary>The changes that are still to come before the contract ends (14.14), in the order of their days: <see cref="Amount"/> and the sums are those of today.</summary>
    public IReadOnlyList<ChangeAheadRow> Ahead { get; init; } = [];

    /// <summary>A confirmed cancellation of a contract that still runs: it is paid and counted until its last day.</summary>
    public bool Cancelled => !Ended && CancelState == "confirmed";
}

/// <summary>One line of a contract's "Änderungen": a "Gehört zu" (kind <c>attach</c>, with the provider it added and the payments it linked), a "Geändert ab" (<c>change</c>) or a merge (<c>merge</c>). Only the newest one that is not undone can be taken back.</summary>
public sealed record ContractChangeRow(Guid Id, string Kind, DateOnly Day, string Currency, string OldAmount, string NewAmount, string? AliasKey, int Payments, bool Undone, bool CanUndo)
{
    /// <summary>For a merge (kind <c>merge</c>): the names of the contracts it took in.</summary>
    public string Merged { get; init; } = "";
}

/// <summary>A past payment of a proposal, as its page lists it: the day, the signed amount, the account's name and the bank's own text.</summary>
public sealed record ProposalPayment(Guid Id, DateOnly? Day, decimal Amount, string Currency, string Account, string Counterparty, string Purpose)
{
    [System.Text.Json.Serialization.JsonIgnore] public Guid? AccountId { get; init; }
}

public sealed record PriceChangeRow(Guid Id, Guid ContractId, string ContractName, string Currency, string OldAmount, string NewAmount, decimal Percent, DateOnly DetectedOn, Guid? EvidenceId);

public sealed record ContractSum(string Currency, string PerMonth, string PerYear, long Contracts);

/// <summary>What a merge would do, or did: the bookings that move, per absorbed contract.</summary>
public sealed record MergePreview(string Survivor, IReadOnlyList<MergeAbsorbed> Absorbed, long Bookings)
{
    /// <summary>The names of the rows that become one, the survivor's first: the name of the merged contract is one of them or a new one.</summary>
    public IReadOnlyList<string> Names { get; init; } = [];

    /// <summary>The category the merged contract has when none is chosen.</summary>
    public Guid? CategoryId { get; init; }

    public string Currency { get; init; } = "";

    /// <summary>What one payment of the merged contract is, and the provider it is found by.</summary>
    public string Amount { get; init; } = "";

    public string Provider { get; init; } = "";

    /// <summary>When the payments changed from one row to the newest: the amount before, the day of its last payment and of the first new one.</summary>
    public string? OldAmount { get; init; }

    public DateOnly? OldUntil { get; init; }

    public DateOnly? NewFrom { get; init; }

    /// <summary>All payments of the merged contract.</summary>
    public long Total { get; init; }

    /// <summary>Set once the merge is written: what takes it back.</summary>
    public Guid? MergeId { get; init; }
}
public sealed record MergeAbsorbed(Guid Id, string Name, long Bookings);

/// <summary>What Verträge shows: the person's contracts, those of other people shared with them, the fixed costs per currency, what detection proposes and the price changes waiting for an answer. Computed together from one read.</summary>
public sealed record ContractsView(IReadOnlyList<ContractRow> Items, IReadOnlyList<SharedContractDto> Shared, IReadOnlyList<ContractSum> Summary, IReadOnlyList<ProposalDto> Proposals, IReadOnlyList<PriceChangeRow> PriceChanges)
{
    /// <summary>The list in groups, when a grouping was asked for: every contract of the list that runs (of <c>ended</c>: that has ended) is in exactly one.</summary>
    public IReadOnlyList<ContractGroup> Groups { get; init; } = [];

    /// <summary>The fixed costs per currency month by month: the average, this month with what is open, and the twelve months after it. All contracts, whatever the list is narrowed to.</summary>
    public IReadOnlyList<FixedCosts> FixedCosts { get; init; } = [];

    /// <summary>What needs a look about contracts and has no answer yet: deadlines, missing payments, changed prices, contracts that were found.</summary>
    public IReadOnlyList<Hint> Hints { get; init; } = [];

    /// <summary>The hints the person answered whose reason still stands, the newest answer first: the ones that can be taken back.</summary>
    public IReadOnlyList<Hint> Answered { get; init; } = [];

    /// <summary>What only the page of Verträge draws beside the list (every contract, the names of categories and accounts, the last price of each); not part of the answer of the tool.</summary>
    [JsonIgnore] public ContractsPageData Page { get; init; } = ContractsPageData.Empty;
}

public sealed record ContractCategory(string Name, Guid? Parent, int? Color, string? Icon);

/// <summary>The newest confirmed change of price of a contract: what it was and what it is, and since when.</summary>
public sealed record ContractPriceMove(decimal Old, decimal New, DateOnly Since);

public sealed record ContractsPageData(IReadOnlyList<ContractRow> All, IReadOnlyDictionary<Guid, ContractCategory> Categories, IReadOnlyDictionary<Guid, Finance.Accounts.AccountFace> Accounts, IReadOnlyDictionary<Guid, ContractPriceMove> Moves)
{
    public static readonly ContractsPageData Empty = new([], new Dictionary<Guid, ContractCategory>(), Finance.Accounts.AccountFaces.None, new Dictionary<Guid, ContractPriceMove>());
}

public sealed record ContractPayment(Guid Id, DateOnly? Day, decimal Amount, string Currency, string Status)
{
    [System.Text.Json.Serialization.JsonIgnore] public Guid? AccountId { get; init; }

    /// <summary>The account's name and the bank's purpose text, for the row on the contract's page (only <see cref="ContractDetail.ThisYear"/> has them).</summary>
    [JsonIgnore] public string Account { get; init; } = "";

    [JsonIgnore] public string Purpose { get; init; } = "";
}

/// <summary>One contract with what its page shows besides it: its latest payments (at most <see cref="ContractStore.PaymentsShown"/>), the price change waiting for an answer, and the contracts it could be merged with.</summary>
public sealed record ContractDetail(ContractRow Contract, IReadOnlyList<ContractPayment> Payments, PriceChangeRow? PriceChange, IReadOnlyList<ContractName> MergeWith, IReadOnlyList<PriceChangeRow> History, IReadOnlyList<ContractChangeRow> Changes)
{
    /// <summary>The last day "Gekündigt" proposes: the one the contract has already, else the end of the term that can still be left, else the day before the next payment. Null for a contract that has ended or is cancelled.</summary>
    public DateOnly? SuggestedEnd { get; init; }

    /// <summary>The open planned payments that belong to the contract (14.13).</summary>
    public IReadOnlyList<Finance.Services.PlannedView> Planned { get; init; } = [];

    /// <summary>The payments of this year, newest first, and the first day anything was paid; for the page, not part of the answer of the tool.</summary>
    [JsonIgnore] public IReadOnlyList<ContractPayment> ThisYear { get; init; } = [];

    /// <summary>The open hints about this contract, and every contract by its id (the question about two names says both); for the page, not part of the answer of the tool.</summary>
    [JsonIgnore] public IReadOnlyList<Hint> Hints { get; init; } = [];

    [JsonIgnore] public IReadOnlyDictionary<Guid, ContractRow> Rows { get; init; } = new Dictionary<Guid, ContractRow>();

    /// <summary>The payments the price is drawn from, oldest first: up to <see cref="ContractStore.CourseShown"/> booked ones.</summary>
    [JsonIgnore] public IReadOnlyList<ContractPayment> Course { get; init; } = [];

    /// <summary>The last four digits of the contract's account, for its page.</summary>
    [JsonIgnore] public string? AccountLast4 { get; init; }
}


/// <summary>
/// The contracts of a person (ARCHITECTURE 14): by hand or from a proposal, matched to bookings by provider and currency. Reads bookings and writes only their link
/// (<c>contract_id</c>, <c>contract_source</c>); an <c>auto</c> link is computed like a merchant and is recomputed whenever a contract is made or changed, while a
/// person's <c>manual</c> and <c>none</c> are never touched. Every statement names the owner (DATA-03). Reads run on the request's connection (<see cref="SqlScope"/>), writes in the call's transaction (<see cref="IWriteDb"/>).
/// </summary>
public sealed partial class ContractStore(DataSources sources, AppAuditStore audit, TimeProvider time, ILogger<ContractStore> logger, PersonDay days)
{
    public const int PaymentsShown = 12, CourseShown = 60, MaxKey = 200;
    public const int MaxContracts = 500;
    public static readonly string[] Directions = ["expense", "income"], NoticeUnits = ["days", "weeks", "months"], CancelStates = ["none", "planned", "sent", "confirmed"], States = ["active", "ended", "income", "cancelled", "running"];

    private DateOnly Today => days.Today;

    /// <summary>
    /// SQL: the booking <paramref name="b"/> counts as a payment. A pending row that ended (<c>ended_at</c>: the bank dropped it, or a booking took its place) counts
    /// nowhere; a debit that came back (one booked refund of it, <c>refund_of_id</c>, of at least its amount) was not paid. A booking that is a planned payment (14.13) is a single one: it meets no regular payment, is no
    /// price change and says nothing about the rhythm.
    /// </summary>
    public static string Paid(string b) => $"{b}.ended_at is null and not exists (select 1 from bookings back where back.user_id = {b}.user_id and back.refund_of_id = {b}.id "
        + $"and back.status = 'booked' and not back.is_ignored and back.ended_at is null and back.amount >= -{b}.amount) "
        + $"and not exists (select 1 from planned_payments one where one.user_id = {b}.user_id and one.booking_id = {b}.id)";

    private static readonly string Columns =
        $"""
        c.id, c.direction, c.name, c.amount, c.currency, c.cycle, c.interval, c.anchor_on, c.ends_on, c.account_id, c.category_id, c.is_active, c.counts_as_fixed_cost,
        c.min_term_ends_on, c.notice_value, c.notice_unit, c.auto_renews, c.cancel_state, c.cancel_sent_on, c.cancel_confirmed_on, c.customer_number, c.contact, c.note, c.auto_detected,
        c.created_at,
        (select count(*) from bookings b where b.user_id = c.user_id and b.contract_id = c.id and {Paid("b")}),
        (select max(b.day) from bookings b where b.user_id = c.user_id and b.contract_id = c.id and b.status = 'booked' and {Paid("b")}),
        (select b.merchant_id from bookings b where b.user_id = c.user_id and b.contract_id = c.id and b.merchant_id is not null order by b.day desc nulls last, b.id desc limit 1),
        c.match_text,
        (select b.account_id from bookings b where b.user_id = c.user_id and b.contract_id = c.id and b.ended_at is null order by b.day desc nulls last, b.id desc limit 1),
        {RecentDays("c")},
        (select min(b.day) from bookings b where b.user_id = c.user_id and b.contract_id = c.id and b.status = 'booked' and not b.is_ignored and {Paid("b")}),
        c.renew_months
        """;

    /// <summary>SQL: the days of the newest booked payments of the contract <paramref name="c"/>, which tell its usual day.</summary>
    public static string RecentDays(string c) => $"array(select b.day from bookings b where b.user_id = {c}.user_id and b.contract_id = {c}.id and b.status = 'booked' and b.day is not null and not b.is_ignored and {Paid("b")} order by b.day desc limit {ContractSchedule.UsualOf})";

    private static DateOnly? Day(NpgsqlDataReader r, int i) => r.IsDBNull(i) ? null : r.GetFieldValue<DateOnly>(i);
    private static Guid? Id(NpgsqlDataReader r, int i) => r.IsDBNull(i) ? null : r.GetGuid(i);

    /// <summary><see cref="PaidFrom"/>: the account of the newest linked booking, null when none was ever linked.</summary>
    internal sealed record Raw(Guid Id, ContractFields Fields, DateTimeOffset CreatedAt, long Payments, DateOnly? LastPaid, Guid? MerchantId, Guid? PaidFrom, DateOnly[] Recent, DateOnly? FirstPaid)
    {
        public DateOnly DueAnchor => ContractSchedule.DueAnchor(Fields.AnchorOn, Fields.Cycle, Fields.Interval, Recent);
    }

    private static Raw ReadRaw(NpgsqlDataReader r) => new(r.GetGuid(0),
        new ContractFields(r.GetString(1), r.GetString(2), r.GetDecimal(3), r.GetString(4), r.GetString(5), r.GetInt32(6), r.GetFieldValue<DateOnly>(7), Day(r, 8), Id(r, 9), Id(r, 10), r.GetBoolean(11), r.GetBoolean(12),
            Day(r, 13), r.IsDBNull(14) ? null : r.GetInt32(14), r.TextOrNull(15), r.GetBoolean(16), r.GetString(17), Day(r, 18), Day(r, 19), r.GetString(20), r.GetString(21), r.GetString(22), r.GetBoolean(23), MatchText: r.GetString(28), RenewMonths: r.IsDBNull(32) ? null : r.GetInt32(32)),
        r.Time(24), r.GetInt64(25), Day(r, 26), Id(r, 27), Id(r, 29), r.GetFieldValue<DateOnly[]>(30), Day(r, 31));



    /// <summary>
    /// How far each account of the person has been read: the last complete read of its bank, else (a file or a manual account) its newest booked day. A payment that is not
    /// there counts as missing only up to that day (ARCHITECTURE 14.2).
    /// </summary>
    private const string ReadToSql =
        """
        select a.id,
          (select ba.last_complete_at from bank_accounts ba join bank_connections k on k.user_id = ba.user_id and k.id = ba.connection_id
            where ba.user_id = a.user_id and ba.account_id = a.id and k.state <> 'removed' limit 1),
          (select max(b.day) from bookings b where b.user_id = a.user_id and b.account_id = a.id and b.status = 'booked' and b.day <= $2)
        from accounts a where a.user_id = $1
        """;

    private static (Guid Account, DateOnly? Day) ReadToRow(NpgsqlDataReader r, TimeZoneInfo zone) =>
        (r.GetGuid(0), r.IsDBNull(1) ? Day(r, 2) : DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(r.Time(1), zone).DateTime));

    private (Guid Account, DateOnly? Day) ReadReadTo(NpgsqlDataReader r) => ReadToRow(r, days.Zone);

    private static Dictionary<Guid, DateOnly> ReadTo(IEnumerable<(Guid Account, DateOnly? Day)> rows) => rows.Where(r => r.Day is not null).ToDictionary(r => r.Account, r => r.Day!.Value);

    /// <summary>The derived parts of a contract at <paramref name="today"/>; <paramref name="payments"/> are its linked bookings of the last days, <paramref name="readTo"/> how far each account has been read (none: nothing is missing).</summary>
    private static ContractRow Derive(Raw raw, DateOnly today, IReadOnlyCollection<Payment> payments, TimeZoneInfo zone, IReadOnlyDictionary<Guid, DateOnly>? readTo = null)
    {
        var f = raw.Fields;
        var ended = !f.IsActive || (f.EndsOn is { } end && end < today);
        var anchor = raw.DueAnchor;
        DateOnly? next = null;
        if (!ended)
        {
            var from = today > anchor ? today : anchor;      // before its anchor a contract has not begun: its first day is the anchor, never a day before it
            var day = ContractCycle.Occurrence(anchor, f.Cycle, f.Interval, ContractCycle.IndexOnOrAfter(anchor, f.Cycle, f.Interval, from));
            next = f.EndsOn is { } last && day > last ? null : day;
        }
        var digits = Money.Digits(f.Currency);
        // the contract's account, else the one it was last paid from: what has not been read cannot be missing
        DateOnly? read = (f.AccountId ?? raw.PaidFrom) is { } of && readTo is not null && readTo.TryGetValue(of, out var until) ? until : null;
        var watched = !ended && f.CountsAsFixedCost && read is not null && raw.PaidFrom is not null;
        IReadOnlyList<DateOnly> missed = watched ? ContractSchedule.Unmet(anchor, f.Cycle, f.Interval, f.EndsOn, PersonDay.DayOf(raw.CreatedAt, zone), payments, today, readTo: read) : [];
        // the newest booked payments can be older than what the page reads of every contract: a yearly one was paid a year ago
        var paid = payments.Concat(raw.Recent.Where(d => payments.All(p => p.Day != d)).Select(d => new Payment(Guid.NewGuid(), d))).ToList();
        var gap = watched ? ContractSchedule.Gap(anchor, f.AnchorOn, f.Cycle, f.Interval, f.EndsOn, paid, today, read!.Value) : [];
        DateOnly? stopped = ContractSchedule.Stopped(f.Cycle, f.Interval, gap, today) ? gap[0] : null;
        if (stopped is not null) next = null;
        return new(raw.Id, f.Direction, f.Name, MoneyJson.Text(f.Amount), f.Currency, f.Cycle, f.Interval, f.AnchorOn, f.EndsOn, f.AccountId, f.CategoryId, f.IsActive, f.CountsAsFixedCost, f.AutoDetected, f.MinTermEndsOn,
            f.NoticeValue, f.NoticeUnit, f.AutoRenews, f.CancelState, f.CancelSentOn, f.CancelConfirmedOn, f.CustomerNumber, f.Contact, f.Note, next,
            MoneyJson.Text(ContractCycle.PerMonth(f.Amount, f.Cycle, f.Interval, digits)), MoneyJson.Text(ContractCycle.PerYear(f.Amount, f.Cycle, f.Interval, digits)),
            ended ? null : ContractTerm.NextCancelBy(f.MinTermEndsOn, f.NoticeValue, f.NoticeUnit, f.AutoRenews, f.Cycle, f.Interval, today, f.CancelState, f.RenewMonths), stopped ?? (missed.Count == 0 ? null : missed[0]), raw.Payments, raw.LastPaid, raw.MerchantId, ended, f.MatchText) { RenewMonths = f.RenewMonths, DueAnchor = anchor, StoppedSince = stopped, FirstPaid = raw.FirstPaid, UsualAccount = f.AccountId ?? raw.PaidFrom, MissingLast = stopped is not null ? gap[^1] : missed.Count == 0 ? null : missed[^1], NoPaymentYet = !ended && raw.PaidFrom is null };
    }

    private static readonly string PaymentsSql = $"select contract_id, id, day from bookings where user_id = $1 and contract_id is not null and not is_ignored and day >= $2 and {Paid("bookings")}";

    private static Dictionary<Guid, List<Payment>> ByContract(IEnumerable<(Guid Contract, Payment Payment)> rows) => rows.GroupBy(r => r.Contract).ToDictionary(g => g.Key, g => g.Select(r => r.Payment).ToList());

    private static (Guid Contract, Payment Payment) ReadPayment(NpgsqlDataReader r) => (r.GetGuid(0), new Payment(r.GetGuid(1), r.GetFieldValue<DateOnly>(2)));

    private static List<ContractRow> Filtered(IEnumerable<ContractRow> rows, string? state) =>
        [.. OfState(rows, state).OrderBy(c => c.Ended).ThenBy(c => c.NextDay ?? DateOnly.MaxValue).ThenBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(c => c.Id)];

    /// <summary>All contracts of one person as they stand today, read by statements of a batch of the caller's: what each was paid and how far its account is read. Verträge, the future and the forecast ask it.</summary>
    public sealed class Standing
    {
        private readonly SqlBatch.Rows<Raw> _raws;
        private readonly SqlBatch.Rows<(Guid Contract, Payment Payment)> _payments;
        private readonly SqlBatch.Rows<(Guid Account, DateOnly? Day)> _read;
        private readonly SqlBatch.Rows<string> _answered;
        private readonly SqlBatch.Rows<ChangeAhead> _ahead;
        private readonly DateOnly _today;
        private readonly TimeZoneInfo _zone;
        private List<ContractRow>? _rows;

        internal Standing(SqlBatch batch, Guid userId, DateOnly today, TimeZoneInfo zone)
        {
            (_today, _zone) = (today, zone);
            _raws = batch.Add($"select {Columns} from contracts c where c.user_id = $1", ReadRaw, userId);
            _payments = batch.Add(PaymentsSql, ReadPayment, userId, today.AddDays(-140));
            _read = batch.Add(ReadToSql, r => ReadToRow(r, zone), userId, today);
            _answered = batch.Add("select key from hint_answers where user_id = $1 and key like 'rename:%'", r => r.GetString(0), userId);
            _ahead = ChangesAhead.AddAll(batch, userId);
        }

        internal IReadOnlyList<Raw> Raws => _raws.Items;
        public Dictionary<Guid, DateOnly> ReadTo() => ContractStore.ReadTo(_read.Items);
        public Dictionary<Guid, List<Payment>> Payments() => ByContract(_payments.Items);

        /// <summary>Every contract with what is derived from it (call after the batch ran).</summary>
        public List<ContractRow> Rows()
        {
            if (_rows is not null) return _rows;
            var (payments, readTo) = (Payments(), ReadTo());
            var ahead = _ahead.Items.ToLookup(a => a.ContractId);
            var rows = _raws.Items.Select(r => Derive(r, _today, payments.GetValueOrDefault(r.Id) ?? [], _zone, readTo) with { Ahead = [.. ahead[r.Id].Where(a => !(a.Day > r.Fields.EndsOn)).Select(a => new ChangeAheadRow(a.Id, a.Day, a.Amount is { } to ? MoneyJson.Text(to) : null, a.AccountId))] }).ToList();
            return _rows = ContractRenames.Open(rows, _answered.Items.ToHashSet(StringComparer.Ordinal));
        }

        private bool Counted(ContractFields f, DateOnly endedSince) => f.IsActive && f.CountsAsFixedCost && (f.EndsOn is not { } end || end >= endedSince);

        /// <summary>The contracts the future expects something of: active, counting as fixed costs, not over before <paramref name="endedSince"/>, and their payments not stopped.</summary>
        public List<ExpectedContract> Expected(DateOnly endedSince)
        {
            var ahead = _ahead.Items.ToLookup(a => a.ContractId);
            var (payments, stopped) = (Payments(), Rows().Where(r => r.StoppedSince is not null).Select(r => r.Id).ToHashSet());
            return [.. _raws.Items.Where(r => Counted(r.Fields, endedSince) && !stopped.Contains(r.Id)).Select(r => new ExpectedContract(r.Id, r.Fields.Name, r.Fields.Direction, r.Fields.Amount, r.Fields.Currency,
                r.Fields.Cycle, r.Fields.Interval, r.DueAnchor, r.Fields.EndsOn, r.Fields.AccountId, r.Fields.CategoryId, PersonDay.DayOf(r.CreatedAt, _zone), payments.GetValueOrDefault(r.Id) ?? []) { Ahead = [.. ahead[r.Id]] })];
        }

        /// <summary>The contracts whose payments are no everyday spending: the expected ones and those that stopped.</summary>
        public HashSet<Guid> Explained(DateOnly endedSince) => [.. _raws.Items.Where(r => Counted(r.Fields, endedSince)).Select(r => r.Id)];
    }

    public static Standing AddStanding(SqlBatch batch, Guid userId, DateOnly today, TimeZoneInfo zone) => new(batch, userId, today, zone);

    private static IEnumerable<ContractRow> OfState(IEnumerable<ContractRow> rows, string? state) => rows.Where(c => state switch
        {
            "active" => !c.Ended && c.Direction == "expense",
            "ended" => c.Ended,
            "income" => !c.Ended && c.Direction == "income",
            "cancelled" => c.Cancelled,
            "running" => !c.Ended && !c.Cancelled,
            _ => true,
        });

    /// <summary>The contracts of the person, newest rhythm first by next day (a short list the page keeps whole, so it is not paged). <paramref name="state"/>: <c>active</c> (expenses that run), <c>ended</c>, <c>income</c>, <c>cancelled</c> (runs until its last day); none: all.</summary>
    public async Task<List<ContractRow>> ListAsync(SqlScope sql, Guid userId, string? state, CancellationToken ct = default)
    {
        var batch = sql.Batch();
        var standing = AddStanding(batch, userId, Today, days.Zone);
        await batch.RunAsync(ct);
        return Filtered(standing.Rows(), state);
    }

    /// <summary><see cref="ListAsync(SqlScope, Guid, string?, CancellationToken)"/> as statements of the caller's batch; call the answer after it ran.</summary>
    public Func<List<ContractRow>> AddList(SqlBatch batch, Guid userId, string? state)
    {
        var standing = AddStanding(batch, userId, Today, days.Zone);
        return () => Filtered(standing.Rows(), state);
    }

    /// <summary><see cref="ListAsync(SqlScope, Guid, string?, CancellationToken)"/> for a part that has not moved yet (the start page, the hints): on a scope of its own.</summary>
    public async Task<List<ContractRow>> ListAsync(Guid userId, string? state, CancellationToken ct = default)
    {
        await using var sql = new SqlScope(sources.Read);
        return await ListAsync(sql, userId, state, ct);
    }

    internal const string PriceChangesSql =
        """
        select p.id, p.contract_id, c.name, c.currency, p.old_amount, p.new_amount, p.percent, p.detected_on, p.evidence_id
        from contract_price_changes p join contracts c on c.user_id = p.user_id and c.id = p.contract_id
        where p.user_id = $1 and p.status = 'pending' order by p.detected_on desc, p.id
        """;

    /// <summary>The changes of price the person confirmed or made by hand ("changed from"), newest first: the history of one contract.</summary>
    private const string HistorySql =
        """
        select p.id, p.contract_id, c.name, c.currency, p.old_amount, p.new_amount, p.percent, p.detected_on, p.evidence_id
        from contract_price_changes p join contracts c on c.user_id = p.user_id and c.id = p.contract_id
        where p.user_id = $1 and p.contract_id = $2 and p.status = 'confirmed' order by p.detected_on desc, p.id limit 20
        """;

    internal static PriceChangeRow ReadPriceChange(NpgsqlDataReader r) =>
        new(r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetString(3), MoneyJson.Text(r.GetDecimal(4)), MoneyJson.Text(r.GetDecimal(5)), r.GetDecimal(6), r.GetFieldValue<DateOnly>(7), Id(r, 8));

    public async Task<List<PriceChangeRow>> PriceChangesAsync(Guid userId, CancellationToken ct = default)
    {
        await using var sql = new SqlScope(sources.Read);
        return await sql.QueryAsync(PriceChangesSql, ReadPriceChange, ct, userId);
    }

    private static readonly string LinkedSql =
        $"""
        select b.contract_id, b.id, b.day, b.amount, b.currency, b.status = 'booked' from bookings b join contracts c on c.user_id = b.user_id and c.id = b.contract_id
        where b.user_id = $1 and not b.is_ignored and b.day >= $2 and c.direction = 'expense' and c.counts_as_fixed_cost and {Paid("b")}
        """;

    /// <summary>
    /// Everything Verträge shows, from one read (one trip, and the contracts of other people a person may see after it when there are any): the contracts as <paramref name="filter"/> narrows and groups them, the fixed costs per currency
    /// and month, what detection proposes, the price changes waiting, and the hints with the person's answers.
    /// </summary>
    public async Task<ContractsView> ViewAsync(SqlScope sql, SharedPlanning shared, Guid userId, ContractFilter filter, CancellationToken ct = default, Guid[]? hidden = null)
    {
        var today = Today;
        var batch = sql.Batch();
        var standing = AddStanding(batch, userId, today, days.Zone);
        var linked = batch.Add(LinkedSql, r => new LinkedPayment(r.GetGuid(0), r.GetGuid(1), r.GetFieldValue<DateOnly>(2), r.GetDecimal(3), r.GetString(4), r.GetBoolean(5)), userId, new DateOnly(today.Year, today.Month, 1));
        var found = AddDetection(batch, userId, today);
        var changes = batch.Add(PriceChangesSql, ReadPriceChange, userId);
        var answers = HintStore.AddAnswers(batch, userId, today);
        var verdicts = batch.Add(SharedPlanning.VerdictSql("shared_contracts"), SharedPlanning.ReadVerdict, userId, (object)(hidden ?? []));
        var categories = batch.Add("select id, name, parent_id, color, icon from categories where user_id = $1",
            r => (Id: r.GetGuid(0), Category: new ContractCategory(r.GetString(1), Id(r, 2), r.IsDBNull(3) ? null : r.GetInt16(3), r.IsDBNull(4) ? null : r.GetString(4))), userId);
        // accounts of one name carry their last digits, as in every picker
        var accounts = batch.Add("select id, name || case when iban_last4 is not null and count(*) over (partition by lower(name)) > 1 then ' …' || iban_last4 else '' end, institution, kind, iban_last4 from accounts where user_id = $1",
            r => (Id: r.GetGuid(0), Face: new Finance.Accounts.AccountFace(r.GetString(1), r.IsDBNull(2) ? "" : r.GetString(2), r.GetString(3), r.IsDBNull(4) ? null : r.GetString(4))), userId);
        var moves = batch.Add("select distinct on (contract_id) contract_id, old_amount, new_amount, detected_on from contract_price_changes where user_id = $1 and status = 'confirmed' order by contract_id, detected_on desc, id",
            r => (Id: r.GetGuid(0), Move: new ContractPriceMove(r.GetDecimal(1), r.GetDecimal(2), r.GetFieldValue<DateOnly>(3))), userId);
        await batch.RunAsync(ct);

        var all = Filtered(standing.Rows(), null);
        var names = new ContractGroups.Names(categories.Items.ToDictionary(c => c.Id, c => (c.Category.Name, c.Category.Parent)), accounts.Items.ToDictionary(a => a.Id, a => a.Face.Name));
        var items = Narrowed(all, filter, names);
        var fields = standing.Raws.ToDictionary(r => r.Id, r => r.Fields);
        // without a state the list shows the ended ones apart, below the running ones: they are in no group
        var grouped = filter.Group is null ? [] : ContractGroups.Of(filter.Group, [.. items.Where(c => filter.State == "ended" || !c.Ended).Select(c => (c, fields[c.Id]))], names, today);

        // a contract whose payments stopped is in no figure until one comes again
        var stopped = all.Where(c => c.StoppedSince is not null).Select(c => c.Id).ToHashSet();
        var summary = FixedCosts(standing.Raws.Where(r => !stopped.Contains(r.Id)).Select(r => r.Fields), today).Select(s => new ContractSum(s.Currency, MoneyJson.Text(s.PerMonth), MoneyJson.Text(s.PerYear), s.Contracts)).ToList();
        var running = standing.Expected(today);

        var proposals = found.Proposals(today, standing.ReadTo()).Select(p => (Dto: Present(p.Proposal), p.Answer)).ToList();
        var hints = answers.Apply(ContractHints.Of(all, changes.Items, today))
            .Concat(proposals.Select(p => ContractHints.Of(p.Dto) with { Answer = p.Answer?.Answer, AnsweredAt = p.Answer?.At })).ToList();
        var answered = hints.Where(h => h.Answer is not null).ToDictionary(h => h.Key, h => h.Answer);
        return new(items, await shared.ContractsAsync(sql, this, verdicts.Items, ct), summary, [.. proposals.Where(p => p.Answer is null).Select(p => p.Dto)],
            // a price change the person answered as a hint asks no more here either; hidden for some days, it is still in the list
            [.. changes.Items.Where(p => answered.GetValueOrDefault(ContractHints.PriceKey(p.Id)) is null or HintStore.Hidden)])
        {
            Groups = grouped,
            Page = new(all, categories.Items.ToDictionary(c => c.Id, c => c.Category), Finance.Accounts.AccountFaces.Of(accounts.Items), moves.Items.ToDictionary(m => m.Id, m => m.Move)),
            FixedCosts = FixedCostPlan.Of(summary, running, linked.Items, today),
            Hints = [.. hints.Where(h => h.Answer is null).OrderBy(h => h.Rank).ThenBy(h => h.Key, StringComparer.Ordinal)],
            Answered = [.. hints.Where(h => h.Answer is not null).OrderByDescending(h => h.AnsweredAt ?? DateTimeOffset.MinValue).ThenBy(h => h.Key, StringComparer.Ordinal)],
        };
    }

    /// <summary>The contracts that stay after the filters of the page: the state, words of the name, the usual account, a category with the ones under it, the rhythm.</summary>
    private static List<ContractRow> Narrowed(List<ContractRow> all, ContractFilter f, ContractGroups.Names names)
    {
        bool InCategory(Guid? id) => id is { } own && f.CategoryIds!.Any(c => c == own || names.Categories.TryGetValue(own, out var mine) && mine.Parent == c);
        return [.. OfState(all, f.State).Where(c =>
            (f.Text is not { Length: > 0 } text || c.Name.Contains(text, StringComparison.CurrentCultureIgnoreCase))
            && (f.AccountIds is not { Length: > 0 } accounts || c.AccountId is { } account && accounts.Contains(account))
            && (f.CategoryIds is not { Length: > 0 } || InCategory(c.CategoryId))
            && (f.Cycles is not { Length: > 0 } cycles || cycles.Contains(c.Cycle) || cycles.Contains(ContractGroups.CycleKey(c.Cycle, c.Interval))))];
    }

    public static ProposalDto Present(ContractProposal p) =>
        new(p.ProviderKey, CounterpartyName.Display(p.Name), p.Direction, p.Currency, p.Cycle, p.Interval, MoneyJson.Text(p.Amount), p.Confidence, p.Confidence >= ContractDetection.Sure, p.Payments, p.FirstDay, p.LastDay, p.NextDay, p.CategoryId, p.AccountId);

    public async Task<ContractRow?> GetAsync(SqlScope sql, Guid userId, Guid id, CancellationToken ct = default) =>
        (await ListAsync(sql, userId, null, ct)).FirstOrDefault(c => c.Id == id);

    /// <summary>One contract for its page: the contract, its latest payments, the price change waiting and the contracts of its currency and direction it could be merged with. One trip.</summary>
    public async Task<ContractDetail?> DetailAsync(SqlScope sql, Guid userId, Guid id, CancellationToken ct = default)
    {
        var today = Today;
        var batch = sql.Batch();
        // every contract, not only this one: the hints at the top of the page are those of "Braucht dich", and one of them names two
        var standing = AddStanding(batch, userId, today, days.Zone);
        var answers = HintStore.AddAnswers(batch, userId, today);
        var last = batch.Add($"select id, day, amount, currency, status from bookings where user_id = $1 and contract_id = $2 and not is_ignored and ended_at is null order by day desc nulls last, id desc limit {PaymentsShown}",
            r => new ContractPayment(r.GetGuid(0), r.IsDBNull(1) ? null : r.GetFieldValue<DateOnly>(1), r.GetDecimal(2), r.GetString(3), r.GetString(4)), userId, id);
        var changes = batch.Add(PriceChangesSql, ReadPriceChange, userId);
        var others = batch.Add("select o.id, o.name from contracts o, contracts c where c.user_id = $1 and c.id = $2 and o.user_id = $1 and o.id <> c.id and o.currency = c.currency and o.direction = c.direction order by lower(o.name), o.id limit 100",
            r => new ContractName(r.GetGuid(0), r.GetString(1)), userId, id);
        var history = batch.Add(HistorySql, ReadPriceChange, userId, id);
        var log = batch.Add(
            """
            select ch.id, ch.kind, ch.day, c.currency, ch.old_amount, ch.new_amount, ch.alias_key, jsonb_array_length(ch.booking_ids), ch.undone_at is not null, ch.created_at, ''
            from contract_changes ch join contracts c on c.user_id = ch.user_id and c.id = ch.contract_id
            where ch.user_id = $1 and ch.contract_id = $2
            union all
            select m.id, 'merge', m.created_at::date, c.currency,
              (select (e->>'amount')::numeric from jsonb_array_elements(m.snapshot->'contracts') e where (e->>'id')::uuid = m.contract_id), c.amount, null,
              (select count(*)::int from jsonb_array_elements(m.snapshot->'bookings') e where e->>'contract_id' is distinct from m.contract_id::text), m.undone_at is not null, m.created_at,
              (select coalesce(string_agg(e->>'name', ', ' order by e->>'name'), '') from jsonb_array_elements(m.snapshot->'contracts') e where (e->>'id')::uuid <> m.contract_id)
            from contract_merges m join contracts c on c.user_id = m.user_id and c.id = m.contract_id
            where m.user_id = $1 and m.contract_id = $2
            order by 10 desc, 1 desc limit 20
            """, r => (r.GetGuid(0), r.GetString(1), r.GetFieldValue<DateOnly>(2), r.GetString(3), MoneyJson.Text(r.GetDecimal(4)), MoneyJson.Text(r.GetDecimal(5)), r.IsDBNull(6) ? null : r.GetString(6), r.GetInt32(7), r.GetBoolean(8), r.GetString(10)), userId, id);
        var year = batch.Add(
            """
            select b.id, b.day, b.amount, b.currency, b.status, a.name, b.purpose, b.account_id from bookings b join accounts a on a.user_id = b.user_id and a.id = b.account_id
            where b.user_id = $1 and b.contract_id = $2 and not b.is_ignored and b.ended_at is null and b.day >= $3 and b.day <= $4 order by b.day desc, b.id desc limit 200
            """, r => new ContractPayment(r.GetGuid(0), r.IsDBNull(1) ? null : r.GetFieldValue<DateOnly>(1), r.GetDecimal(2), r.GetString(3), r.GetString(4)) { Account = r.GetString(5), Purpose = r.GetString(6), AccountId = r.GetGuid(7) }, userId, id, new DateOnly(today.Year, 1, 1), today);
        var course = batch.Add($"select id, day, amount, currency, status from bookings where user_id = $1 and contract_id = $2 and not is_ignored and status = 'booked' and day is not null and {Paid("bookings")} order by day desc, id desc limit {CourseShown}",
            r => new ContractPayment(r.GetGuid(0), r.GetFieldValue<DateOnly>(1), r.GetDecimal(2), r.GetString(3), r.GetString(4)), userId, id);
        var digits = batch.Add("select a.iban_last4 from contracts c join accounts a on a.user_id = c.user_id and a.id = c.account_id where c.user_id = $1 and c.id = $2 and a.iban_last4 is not null",
            r => r.GetString(0), userId, id);
        var planned = Finance.Planned.PlannedStore.AddList(batch, userId, id, open: true);
        await batch.RunAsync(ct);
        var newest = log.Items.FirstOrDefault(l => !l.Item9).Item1;
        var raw = standing.Raws.FirstOrDefault(r => r.Id == id);
        if (raw is null) return null;
        var rows = standing.Rows();
        var (own, asked) = (id.ToString("N"), changes.Items.Where(c => c.ContractId == id).Select(c => ContractHints.PriceKey(c.Id)).ToHashSet(StringComparer.Ordinal));
        var hints = answers.Apply(ContractHints.Of(rows, changes.Items, today))
            .Where(h => h.Answer is null && (asked.Contains(h.Key) || (h.Key.StartsWith("contract:", StringComparison.Ordinal) || h.Key.StartsWith("rename:", StringComparison.Ordinal)) && h.Key.Contains(own, StringComparison.Ordinal))).ToList();
        return new(rows.First(r => r.Id == id), last.Items, changes.Items.FirstOrDefault(c => c.ContractId == id), others.Items, history.Items,
            [.. log.Items.Select(l => new ContractChangeRow(l.Item1, l.Item2, l.Item3, l.Item4, l.Item5, l.Item6, l.Item7, l.Item8, l.Item9, !l.Item9 && l.Item1 == newest) { Merged = l.Item10 })]) { Hints = hints, Planned = [.. planned.Items.Select(p => Finance.Services.PlannedView.Of(p, today))], Rows = rows.ToDictionary(r => r.Id), SuggestedEnd = SuggestedEnd(raw, today, today, days.Zone), ThisYear = year.Items, Course = [.. course.Items.AsEnumerable().Reverse()], AccountLast4 = digits.Items.FirstOrDefault() };
    }

    private static DateOnly? SuggestedEnd(Raw raw, DateOnly today, DateOnly cancelledOn, TimeZoneInfo zone)
    {
        var (f, row) = (raw.Fields, Derive(raw, today, [], zone));
        return row.Ended || row.Cancelled ? null : f.EndsOn ?? ContractTerm.SuggestedEnd(f.MinTermEndsOn, f.NoticeValue, f.NoticeUnit, f.AutoRenews, f.Cycle, f.Interval, row.DueAnchor, f.CancelSentOn ?? cancelledOn, today, f.RenewMonths);
    }

    // ---- one contract

    /// <summary>
    /// What changes the links of bookings across accounts (a contract made, changed, deleted or merged, a price confirmed) takes the person's lock first (the cap is counted
    /// under it) and then the locks of all their accounts in the order of their ids (ARCHITECTURE 3.1, 13.11), like every writer: a sync or an import of an account never
    /// writes its bookings while a link is judged again.
    /// </summary>
    private static async Task LockAllAsync(IWriteDb db, Guid userId, CancellationToken ct)
    {
        await PersonLock.TakeAsync(db, userId, ct);
        await AccountLock.TakeAllAsync(db, userId, ct);
    }

    private const string Insert =
        """
        insert into contracts (id, user_id, direction, name, provider_key, amount, currency, cycle, interval, anchor_on, ends_on, account_id, category_id, is_active, counts_as_fixed_cost, auto_detected,
          min_term_ends_on, notice_value, notice_unit, auto_renews, cancel_state, cancel_sent_on, cancel_confirmed_on, customer_number, contact, note, created_at, updated_at, match_text, renew_months)
        values ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13, $14, $15, $16, $17, $18, $19, $20, $21, $22, $23, $24, $25, $26, $27, $27, $28, $29)
        """;

    private static object?[] Arguments(Guid id, Guid userId, ContractFields f, DateTimeOffset now) =>
    [
        id, userId, f.Direction, f.Name, Counterparty.ProviderKey(MatchTextOf(f)), f.Amount, f.Currency, f.Cycle, f.Interval, f.AnchorOn, f.EndsOn, f.AccountId, f.CategoryId, f.IsActive, f.CountsAsFixedCost, f.AutoDetected,
        f.MinTermEndsOn, f.NoticeValue, f.NoticeUnit, f.AutoRenews, f.CancelState, f.CancelSentOn, f.CancelConfirmedOn, f.CustomerNumber, f.Contact, f.Note, now, MatchTextOf(f), f.RenewMonths,
    ];

    /// <summary>The text a contract is found by in the statement: what the person set, else the name it started with. Renaming a contract never changes it.</summary>
    private static string MatchTextOf(ContractFields f) => f.MatchText.Length > 0 ? f.MatchText : f.Name;

    /// <summary>Makes the contract and judges the links of the person's bookings again; the id of it. An account or a category of somebody else is "not found".</summary>
    public async Task<Result<Guid>> CreateAsync(IWriteDb db, Guid userId, ContractFields f, CancellationToken ct = default)
    {
        var id = Ids.New();
        try
        {
            await LockAllAsync(db, userId, ct);
            if ((await db.QueryAsync("select count(*) from contracts where user_id = $1", r => r.GetInt64(0), ct, userId))[0] >= MaxContracts) return Error.Conflict("contract.too_many", "There are too many contracts.");
            await db.ExecAsync(Insert, ct, Arguments(id, userId, f, time.GetUtcNow()));
            var linked = await RelinkAsync(db, userId, ct);
            await audit.AddAsync(db, userId, "contract.created", id, new Dictionary<string, string> { ["detected"] = f.AutoDetected.ToString(), ["linked"] = linked.ToString() }, ct);
            return id;
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.ForeignKeyViolation) { return Error.NotFound(); }
    }

    public async Task<Result> UpdateAsync(IWriteDb db, Guid userId, Guid id, ContractFields f, CancellationToken ct = default)
    {
        try
        {
            await LockAllAsync(db, userId, ct);
            var before = await db.QueryAsync("select amount, currency from contracts where user_id = $1 and id = $2 for update", r => (Amount: r.GetDecimal(0), Currency: r.GetString(1)), ct, userId, id);
            var changed = await db.ExecAsync(
                """
                update contracts set direction = $3, name = $4, amount = $6, currency = $7, cycle = $8, interval = $9, anchor_on = $10, ends_on = $11, account_id = $12, category_id = $13,
                  is_active = $14, counts_as_fixed_cost = $15, min_term_ends_on = $16, notice_value = $17, notice_unit = $18, auto_renews = $19, cancel_state = $20, cancel_sent_on = $21,
                  cancel_confirmed_on = $22, customer_number = $23, contact = $24, note = $25, updated_at = $26,
                  match_text = case when $27 = '' then match_text else $27 end, provider_key = case when $27 = '' then provider_key else $5 end, renew_months = $28
                where user_id = $1 and id = $2
                """, ct, userId, id, f.Direction, f.Name, Counterparty.ProviderKey(f.MatchText), f.Amount, f.Currency, f.Cycle, f.Interval, f.AnchorOn, f.EndsOn, f.AccountId, f.CategoryId, f.IsActive, f.CountsAsFixedCost,
                f.MinTermEndsOn, f.NoticeValue, f.NoticeUnit, f.AutoRenews, f.CancelState, f.CancelSentOn, f.CancelConfirmedOn, f.CustomerNumber, f.Contact, f.Note, time.GetUtcNow(), f.MatchText, f.RenewMonths);
            if (changed == 0) return Error.NotFound();
            // an amount set in the form holds from today, like "Geändert ab" (an amount in another currency is not a change of the price)
            if (before is [var old] && old.Currency == f.Currency && old.Amount != f.Amount) await SetPriceAsync(db, userId, id, old.Amount, f.Amount, Today, ct);
            // an amount ahead in the old currency says nothing about the new one
            if (before is [var was] && was.Currency != f.Currency) await db.ExecAsync("delete from contract_changes_ahead where user_id = $1 and contract_id = $2 and amount is not null", ct, userId, id);
            // a person's manual and none are never touched; the rest is judged again against the contract as it is now
            await RelinkAsync(db, userId, ct);
            return Result.Success;
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.ForeignKeyViolation) { return Error.NotFound(); }
    }

    /// <summary>
    /// "Gekündigt": the contract gets its last day and the state "confirmed". It runs until that day and counts as a fixed cost until then, and nothing is expected after it; the deadline to cancel by is gone. Without
    /// <paramref name="endsOn"/> it ends on the proposed day (<see cref="ContractDetail.SuggestedEnd"/>). A contract that is cancelled already takes the new day; one that has ended has nothing to cancel. The last day.
    /// </summary>
    public async Task<Result<DateOnly>> CancelAsync(IWriteDb db, Guid userId, Guid id, DateOnly? endsOn, DateOnly? cancelledOn = null, string? note = null, CancellationToken ct = default)
    {
        await LockAllAsync(db, userId, ct);
        var found = await db.QueryAsync($"select {Columns} from contracts c where c.user_id = $1 and c.id = $2 for update", ReadRaw, ct, userId, id);
        if (found.Count == 0) return Error.NotFound();
        var (raw, today) = (found[0], Today);
        if (Derive(raw, today, [], days.Zone).Ended) return Error.Conflict("contract.already_ended", "This contract has ended already.");
        var end = endsOn ?? SuggestedEnd(raw, today, today, days.Zone) ?? raw.Fields.EndsOn ?? today;
        await db.ExecAsync("update contracts set ends_on = $3, cancel_state = 'confirmed', cancel_confirmed_on = coalesce($4, cancel_confirmed_on), updated_at = $5, note = coalesce($6, note) where user_id = $1 and id = $2", ct, userId, id, end, cancelledOn, time.GetUtcNow(), note);
        await RelinkAsync(db, userId, ct);
        await audit.AddAsync(db, userId, "contract.cancelled", id, null, ct);
        return end;
    }

    /// <summary>Deletes the contract: its bookings lose the link (the source with it, which the key alone cannot clear), its price changes go.</summary>
    public async Task<Result> DeleteAsync(IWriteDb db, Guid userId, Guid id, CancellationToken ct = default)
    {
        await LockAllAsync(db, userId, ct);
        await db.ExecAsync("update bookings set contract_id = null, contract_source = null where user_id = $1 and contract_id = $2", ct, userId, id);
        if (await db.ExecAsync("delete from contracts where user_id = $1 and id = $2", ct, userId, id) == 0) return Error.NotFound();
        await audit.AddAsync(db, userId, "contract.deleted", id, null, ct);
        await RelinkAsync(db, userId, ct);
        return Result.Success;
    }

    // ---- the link of a booking

    /// <summary>The active contracts as the matcher reads them.</summary>
    public static async Task<ContractIndex> LoadIndexAsync(IWriteDb db, Guid userId, CancellationToken ct) => new(await db.QueryAsync(IndexSql, ReadRef, ct, userId));

    private static ContractRef ReadRef(NpgsqlDataReader r) =>
        new(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetDecimal(4), Day(r, 5), Id(r, 6), Id(r, 7),
            ContractSchedule.DueAnchor(r.GetFieldValue<DateOnly>(8), r.GetString(9), r.GetInt32(10), r.GetFieldValue<DateOnly[]>(12)), r.GetString(9), r.GetInt32(10)) { Paid = r.GetFieldValue<DateOnly[]>(11) };

    /// <summary>The active contracts and their aliases; $1 person. The days paid are read only where two contracts share an amount, which is where the matcher spreads payments.</summary>
    private static readonly string IndexSql =
        $"""
        with live as (
          select c.id, c.user_id, c.provider_key, c.direction, c.currency, c.amount, c.ends_on, c.category_id, c.account_id, c.anchor_on, c.cycle, c.interval,
            case when count(*) over (partition by c.direction, c.currency, c.amount) > 1
              then array(select b.day from bookings b where b.user_id = c.user_id and b.contract_id = c.id and b.day is not null and not b.is_ignored and {Paid("b")})
              else array[]::date[] end as paid,
            {RecentDays("c")} as recent
          from contracts c where c.user_id = $1 and c.is_active)
        select id, provider_key, direction, currency, amount, ends_on, category_id, account_id, anchor_on, cycle, interval, paid, recent from live
        union all
        select l.id, a.provider_key, l.direction, l.currency, l.amount, l.ends_on, l.category_id, l.account_id, l.anchor_on, l.cycle, l.interval, l.paid, l.recent
        from contract_aliases a join live l on l.user_id = a.user_id and l.id = a.contract_id where a.user_id = $1
        """;

    /// <summary>
    /// Judges the <c>auto</c> and missing links of the person again against their active contracts (ARCHITECTURE 14.2): a booking whose counterparty is a provider of a
    /// contract may be linked, a link that stopped matching goes. A person's <c>manual</c> and <c>none</c> are never touched, a link to a contract that is not active
    /// is left as the history it is, and a transfer is no payment. Only the link is written, and <c>updated_at</c> is not.
    /// </summary>
    public static async Task<int> RelinkAsync(IWriteDb db, Guid userId, CancellationToken ct)
    {
        var index = await LoadIndexAsync(db, userId, ct);
        var keys = await db.QueryAsync("select provider_key from contracts where user_id = $1 and is_active union select a.provider_key from contract_aliases a join contracts c on c.user_id = a.user_id and c.id = a.contract_id where a.user_id = $1 and c.is_active", r => r.GetString(0), ct, userId);
        // the counterparties that could be a provider of a contract are told apart first (a few thousand texts), so the bookings read are only those
        var norms = new List<string>();
        if (keys.Count > 0)
            foreach (var norm in await db.QueryAsync("select counterparty_norm from bookings where user_id = $1 and counterparty_norm <> '' and not is_transfer and contract_source is null group by counterparty_norm", r => r.GetString(0), ct, userId))
            {
                var key = Counterparty.ProviderKey(norm);
                if (keys.Any(k => Counterparty.SameKey(k, key))) norms.Add(norm);
            }
        // oldest first, so contracts that share an amount are filled payment by payment
        var rows = await db.QueryAsync(
            $"""
            select id, counterparty, amount, currency, day, is_transfer, contract_id, account_id, not is_ignored and {Paid("bookings")} from bookings
            where user_id = $1 and ((contract_source is null and counterparty_norm = any($2) and not is_transfer)
              or (contract_source = 'auto' and contract_id in (select id from contracts where user_id = $1 and is_active)))
            order by day nulls last, id
            """, r => (Id: r.GetGuid(0), Counterparty: r.GetString(1), Amount: r.GetDecimal(2), Currency: r.GetString(3), Day: Day(r, 4), Transfer: r.GetBoolean(5), Current: Id(r, 6), Account: r.GetGuid(7), Counts: r.GetBoolean(8)), ct, userId, norms.ToArray());
        var changes = rows.Select(b => (b.Id, Target: b.Transfer ? null : index.Match(b.Counterparty, b.Amount, b.Currency, b.Day, b.Account, b.Current, b.Counts), b.Current)).Where(b => b.Target != b.Current).ToArray();
        foreach (var batch in changes.Chunk(2000))
            await db.ExecAsync(
                """
                update bookings b set contract_id = t.c, contract_source = case when t.c is null then null else 'auto' end
                from unnest($2::uuid[], $3::uuid[]) as t(id, c) where b.user_id = $1 and b.id = t.id and (b.contract_source is null or b.contract_source = 'auto')
                """, ct, userId, batch.Select(c => c.Id).ToArray(), batch.Select(c => c.Target).ToArray());
        return changes.Length;
    }

    /// <summary>
    /// The person's own say on one booking (ARCHITECTURE 14.2): a contract (<c>manual</c>), "not a payment of any contract" (<c>none</c>), or back to what the app
    /// judges (<paramref name="contractId"/> null and <paramref name="none"/> false). A contract of another currency or of the other direction is refused: it could never be one.
    /// </summary>
    public async Task<Result> SetBookingContractAsync(IWriteDb db, Guid userId, Guid bookingId, Guid? contractId, bool none, CancellationToken ct = default)
    {
        await AccountLock.TakeForBookingsAsync(db, userId, [bookingId], ct);
        var found = await db.QueryAsync("select amount, currency, counterparty, day, is_transfer, account_id, contract_id from bookings where user_id = $1 and id = $2 for update",
            r => (Amount: r.GetDecimal(0), Currency: r.GetString(1), Counterparty: r.GetString(2), Day: Day(r, 3), Transfer: r.GetBoolean(4), Account: r.GetGuid(5), Current: Id(r, 6)), ct, userId, bookingId);
        if (found.Count == 0) return Error.NotFound();
        var (amount, currency, counterparty, day, transfer, account, current) = found[0];
        Guid? target = null;
        string? source = none ? "none" : null;
        if (contractId is { } chosen)
        {
            var contract = await db.QueryAsync("select direction, currency from contracts where user_id = $1 and id = $2", r => (Direction: r.GetString(0), Currency: r.GetString(1)), ct, userId, chosen);
            if (contract.Count == 0) return Error.NotFound();
            if (contract[0].Currency != currency || (contract[0].Direction == "income") != (amount > 0)) return Error.Conflict("contract.mismatch", "A payment of another currency or direction cannot belong to this contract.");
            (target, source) = (chosen, "manual");
        }
        else if (!none && !transfer)
        {
            target = (await LoadIndexAsync(db, userId, ct)).Match(counterparty, amount, currency, day, account, current);
            source = target is null ? null : "auto";
        }
        await db.ExecAsync("update bookings set contract_id = $3, contract_source = $4, updated_at = $5 where user_id = $1 and id = $2", ct, userId, bookingId, target, source, time.GetUtcNow());
        return Result.Success;
    }

    /// <summary>
    /// The payments a proposal stands for (newest first): the bookings of its rhythm's lookback whose provider is the proposal's, of its currency and direction and within the allowed variation of its amount. Two reads: the counterparties that could be the provider are told apart first.
    /// </summary>
    public async Task<List<ProposalPayment>> ProposalPaymentsAsync(SqlScope sql, Guid userId, string providerKey, string currency, string direction, decimal amount, CancellationToken ct = default, string? cycle = null)
    {
        var today = Today;
        var income = direction == "income";
        var norms = (await sql.QueryAsync("select counterparty_norm from bookings where user_id = $1 and counterparty_norm <> '' and not is_transfer group by counterparty_norm", r => r.GetString(0), ct, userId))
            .Where(n => Counterparty.ProviderKey(n) == providerKey).ToArray();
        if (norms.Length == 0) return [];
        var rows = await sql.QueryAsync(
            $"""
            select b.id, b.day, b.amount, b.currency, a.name, b.counterparty, b.purpose, b.account_id from bookings b join accounts a on a.user_id = b.user_id and a.id = b.account_id
            where b.user_id = $1 and b.counterparty_norm = any($2) and b.currency = $3 and not b.is_ignored and not b.is_transfer and b.day >= $4 and b.day <= $5 and (b.amount > 0) = $6 and b.refund_of_id is null and {Paid("b")}
              and not exists (select 1 from contracts k where k.user_id = b.user_id and k.id = b.contract_id and k.ends_on < $5 and b.day <= k.ends_on)
            order by b.day desc, b.id desc limit 200
            """, r => new ProposalPayment(r.GetGuid(0), r.IsDBNull(1) ? null : r.GetFieldValue<DateOnly>(1), r.GetDecimal(2), r.GetString(3), r.GetString(4), r.GetString(5), r.GetString(6)) { AccountId = r.GetGuid(7) },
            ct, userId, norms, currency, today.AddDays(-Lookback(cycle)), today, income);
        var tolerance = income ? ContractDetection.IncomeVariation : ContractDetection.MaxVariation;
        return [.. rows.Where(b => Math.Abs(Math.Abs(b.Amount) - amount) <= amount * tolerance)];
    }

    // ---- proposals

    private static int Lookback(string? cycle) => cycle == "yearly" ? ContractDetection.YearlyLookbackDays : ContractDetection.LookbackDays;

    /// <summary>What detection reads: the bookings of the lookback with a counterparty, what the person said no to, and the contracts that exist.</summary>
    public sealed class Detection(SqlBatch.Rows<DetectionRow> rows, SqlBatch.Rows<ProposalAnswer> answers, SqlBatch.Rows<Covered> covered)
    {
        /// <summary>Every proposal, with the answer the person gave when there is one: only the ones without are offered.</summary>
        public List<(ContractProposal Proposal, ProposalAnswer? Answer)> Proposals(DateOnly today, IReadOnlyDictionary<Guid, DateOnly> readTo) =>
            [.. Find(rows.Items, today, [], covered.Items, readTo).Select(p => (p, answers.Items.Where(a => ContractDetection.Answers(p, a.Key, a.Currency, a.Amount)).OrderByDescending(a => a.At).FirstOrDefault()))];
    }

    /// <summary>A provider a contract covers: the contract's currency, direction and amount, and its end.</summary>
    public sealed record Covered(string Key, string Currency, string Direction, decimal Amount, DateOnly? EndsOn);

    /// <summary>Detection with the contracts told apart: one that has ended covers its provider only up to its end.</summary>
    private static List<ContractProposal> Find(IReadOnlyList<DetectionRow> rows, DateOnly today, IReadOnlyCollection<(string, string, decimal)> dismissed, IReadOnlyList<Covered> covered, IReadOnlyDictionary<Guid, DateOnly> readTo) =>
        ContractDetection.Find(rows, today, dismissed,
            [.. covered.Where(c => !(c.EndsOn < today)).Select(c => (c.Key, c.Currency, c.Direction, c.Amount))],
            [.. covered.Where(c => c.EndsOn < today).Select(c => (c.Key, c.Currency, c.Direction, c.Amount, c.EndsOn!.Value))], readTo);

    /// <summary>The person's answer to a proposal: the provider, the currency and the size it was given for (0: every size).</summary>
    public sealed record ProposalAnswer(string Key, string Currency, decimal Amount, string Answer, DateTimeOffset At);

    /// <summary>The provider keys that contracts cover: each contract's own and its aliases, with the contract's currency, direction, amount and end.</summary>
    private const string ExistingSql =
        """
        select provider_key, currency, direction, amount, ends_on from contracts where user_id = $1
        union all
        select a.provider_key, c.currency, c.direction, c.amount, c.ends_on from contract_aliases a join contracts c on c.user_id = a.user_id and c.id = a.contract_id where a.user_id = $1
        """;

    private static Covered ReadCovered(NpgsqlDataReader r) => new(r.GetString(0), r.GetString(1), r.GetString(2), r.GetDecimal(3), Day(r, 4));

    /// <summary>
    /// The bookings detection looks at; $1 person, $2 first day of a year's rhythm, $3 today, $4 first day of every other one. What lies before $4 is read only of a
    /// counterparty that is not paid often: a yearly one, not the shop of every week.
    /// </summary>
    private static readonly string DetectionSql =
        $"""
        select id, day, amount, currency, counterparty, category_id, account_id, key from (
          select b.id, b.day, b.amount, b.currency, b.counterparty, b.category_id, b.account_id, k.key, count(*) over (partition by b.counterparty_norm) as often
          from bookings b left join categories k on k.user_id = b.user_id and k.id = b.category_id
          where b.user_id = $1 and not b.is_ignored and not b.is_transfer and b.day >= $2 and b.day <= $3 and b.counterparty_norm <> '' and b.contract_source is distinct from 'none' and b.refund_of_id is null and {Paid("b")}
        ) seen
        where day >= $4 or often <= {OftenPaid}
        """;

    private const int OftenPaid = 60;

    private static DetectionRow ReadDetection(NpgsqlDataReader r) => new(r.GetGuid(0), r.GetFieldValue<DateOnly>(1), r.GetDecimal(2), r.GetString(3), r.GetString(4), Id(r, 5), r.GetGuid(6), r.TextOrNull(7));

    private static Detection AddDetection(SqlBatch batch, Guid userId, DateOnly today) =>
        new(batch.Add(DetectionSql, ReadDetection, userId, today.AddDays(-ContractDetection.YearlyLookbackDays), today, today.AddDays(-ContractDetection.LookbackDays)),
            batch.Add("select provider_key, currency, amount, answer, dismissed_at from contract_dismissals where user_id = $1", r => new ProposalAnswer(r.GetString(0), r.GetString(1), r.GetDecimal(2), r.GetString(3), r.Time(4)), userId),
            batch.Add(ExistingSql, ReadCovered, userId));

    private async Task<(List<ContractProposal> Proposals, List<(string, string, decimal)> Dismissed)> FindAsync(IWriteDb db, Guid userId, CancellationToken ct, DateOnly today)
    {
        var rows = await db.QueryAsync(DetectionSql, ReadDetection, ct, userId, today.AddDays(-ContractDetection.YearlyLookbackDays), today, today.AddDays(-ContractDetection.LookbackDays));
        var dismissed = await db.QueryAsync("select provider_key, currency, amount from contract_dismissals where user_id = $1", r => (r.GetString(0), r.GetString(1), r.GetDecimal(2)), ct, userId);
        var covered = await db.QueryAsync(ExistingSql, ReadCovered, ct, userId);
        var read = await db.QueryAsync(ReadToSql, ReadReadTo, ct, userId, today);
        return (Find(rows, today, dismissed, covered, ReadTo(read)), dismissed);
    }

    /// <summary>
    /// "Anlegen": the person's yes to one proposal, which is found again by what identifies it, its size included (the list may have changed since the page drew it, and one provider can have two
    /// plans). The contract is found in the statement by the text of the proposal, whatever its name is called later.
    /// </summary>
    public async Task<Result<Guid>> AcceptProposalAsync(IWriteDb db, Guid userId, string providerKey, string currency, string direction, string cycle, int interval, decimal amount, CancellationToken ct = default)
    {
        var p = await FindOneAsync(db, userId, providerKey, currency, direction, cycle, interval, amount, ct);
        if (p is null) return Error.Conflict("contract.proposal_gone", "This proposal is not there any more.");
        return await CreateAsync(db, userId, FieldsOf(p, p.AnchorOn ?? p.LastDay, null), ct);
    }

    /// <summary>The proposal that the identifying fields name, as it is now, or null when it is gone.</summary>
    private async Task<ContractProposal?> FindOneAsync(IWriteDb db, Guid userId, string providerKey, string currency, string direction, string cycle, int interval, decimal amount, CancellationToken ct)
    {
        var digits = Money.Digits(currency);
        return (await FindAsync(db, userId, ct, Today)).Proposals.FirstOrDefault(x => x.ProviderKey == providerKey && x.Currency == currency && x.Direction == direction && x.Cycle == cycle && x.Interval == interval
            && Math.Round(x.Amount, digits, MidpointRounding.AwayFromZero) == Math.Round(amount, digits, MidpointRounding.AwayFromZero));
    }

    /// <summary>The contract a proposal makes: the name as people read it (the bank's text stays the text it is found by), and its end when it is one that has ended.</summary>
    private static ContractFields FieldsOf(ContractProposal p, DateOnly anchor, DateOnly? endsOn) =>
        new(p.Direction, CounterpartyName.Display(p.Name) is { Length: > 0 } name ? name : p.Name, p.Amount, p.Currency, p.Cycle, p.Interval, anchor, endsOn, p.AccountId, p.CategoryId, true, true, null, null, null, false, "none", null, null, "", "", "", true, p.Name);

    /// <summary>
    /// "Gekündigt": the proposal becomes a contract that has already ended. It ends on <paramref name="endsOn"/>, or on the day of the last payment; the payments up to that day are linked, and it shows under "Ended", not in the forecast.
    /// </summary>
    public async Task<Result<Guid>> AcceptEndedAsync(IWriteDb db, Guid userId, string providerKey, string currency, string direction, string cycle, int interval, decimal amount, DateOnly? endsOn, CancellationToken ct = default)
    {
        var p = await FindOneAsync(db, userId, providerKey, currency, direction, cycle, interval, amount, ct);
        if (p is null) return Error.Conflict("contract.proposal_gone", "This proposal is not there any more.");
        var end = endsOn ?? p.LastDay;
        return await CreateAsync(db, userId, FieldsOf(p, end < p.LastDay ? end : p.LastDay, end), ct);
    }

    /// <summary>
    /// "Gehört zu": the proposal is the same contract as an existing one, under a new amount and/or on another account. The contract takes the proposal's amount and account (a price change is recorded from the proposal's first
    /// payment), the proposal's payments become the contract's (<c>manual</c>, so judging the links again keeps them), and an end day before them is cleared: the payments show it goes on. A contract of another currency or direction is refused.
    /// </summary>
    public async Task<Result<Guid>> AttachProposalAsync(IWriteDb db, Guid userId, string providerKey, string currency, string direction, string cycle, int interval, decimal amount, Guid contractId, CancellationToken ct = default)
    {
        var p = await FindOneAsync(db, userId, providerKey, currency, direction, cycle, interval, amount, ct);
        if (p is null) return Error.Conflict("contract.proposal_gone", "This proposal is not there any more.");
        await LockAllAsync(db, userId, ct);
        var target = await db.QueryAsync("select direction, currency, ends_on, amount, account_id, provider_key from contracts where user_id = $1 and id = $2 for update",
            r => (Direction: r.GetString(0), Currency: r.GetString(1), EndsOn: Day(r, 2), Amount: r.GetDecimal(3), Account: Id(r, 4), Key: r.GetString(5)), ct, userId, contractId);
        if (target.Count == 0) return Error.NotFound();
        var before = target[0];
        if (before.Direction != p.Direction || before.Currency != p.Currency) return Error.Conflict("contract.attach_mismatch", "A contract of another currency or direction cannot take this proposal.");
        var changed = await ChangeCoreAsync(db, userId, contractId, p.Amount, p.AccountId, p.FirstDay, false, ct);
        if (!changed.Ok) return changed.Error!;
        if (before.EndsOn is { } end && end < p.LastDay) await db.ExecAsync("update contracts set ends_on = null where user_id = $1 and id = $2", ct, userId, contractId);
        // the provider of the proposal becomes one more provider of the contract: its future payments link to it, and its proposal is not made again
        var alias = Counterparty.SameKey(before.Key, p.ProviderKey) ? null : p.ProviderKey;
        // one the contract has already is not this change's to take back
        if (alias is not null && await db.ExecAsync("insert into contract_aliases (user_id, contract_id, provider_key, created_at) values ($1, $2, $3, $4) on conflict (user_id, contract_id, provider_key) do nothing", ct, userId, contractId, alias, time.GetUtcNow()) == 0)
            alias = null;
        var mine = (await ProposalBookingsAsync(db, userId, p, ct)).Select(b => b.Id).ToArray();
        await db.ExecAsync("update bookings set contract_id = $3, contract_source = 'manual', updated_at = $4 where user_id = $1 and id = any($2)", ct, userId, mine, contractId, time.GetUtcNow());
        await RelinkAsync(db, userId, ct);
        var after = (await db.QueryAsync("select amount, account_id from contracts where user_id = $1 and id = $2", r => (Amount: r.GetDecimal(0), Account: Id(r, 1)), ct, userId, contractId))[0];
        await db.ExecAsync(
            """
            insert into contract_changes (id, user_id, contract_id, kind, day, old_amount, new_amount, old_account_id, new_account_id, old_ends_on, alias_key, booking_ids, created_at)
            values ($1, $2, $3, 'attach', $4, $5, $6, $7, $8, $9, $10, $11::text::jsonb, $12)
            """, ct, Ids.New(), userId, contractId, p.FirstDay, before.Amount, after.Amount, before.Account, after.Account, before.EndsOn, alias, System.Text.Json.JsonSerializer.Serialize(mine), time.GetUtcNow());
        await audit.AddAsync(db, userId, "contract.attached", contractId, new Dictionary<string, string> { ["payments"] = mine.Length.ToString() }, ct);
        return contractId;
    }

    /// <summary>The payments "Gehört zu" (and a merge) takes from a proposal: the provider's, of about its amount, that no person gave to something else, with the contract they are linked to now.</summary>
    private async Task<List<(Guid Id, Guid? Contract)>> ProposalBookingsAsync(IWriteDb db, Guid userId, ContractProposal p, CancellationToken ct)
    {
        var rows = await db.QueryAsync(
            """
            select id, counterparty, amount, contract_id from bookings b
            where user_id = $1 and not is_ignored and ended_at is null and not is_transfer and currency = $2 and day >= $3 and day <= $4 and counterparty_norm <> '' and (contract_source is null or contract_source = 'auto')
              and not exists (select 1 from contracts k where k.user_id = $1 and k.id = b.contract_id and k.ends_on < $4 and b.day <= k.ends_on)
            """, r => (Id: r.GetGuid(0), Counterparty: r.GetString(1), Amount: r.GetDecimal(2), Contract: Id(r, 3)), ct, userId, p.Currency, Today.AddDays(-Lookback(p.Cycle)), Today);
        return [.. rows.Where(b => Counterparty.ProviderKey(b.Counterparty) == p.ProviderKey && (b.Amount > 0) == (p.Direction == "income") && Math.Abs(Math.Abs(b.Amount) - p.Amount) <= p.Amount * ContractDetection.MaxVariation).Select(b => (b.Id, b.Contract))];
    }

    /// <summary>
    /// "Rückgängig" on a line of the contract's changes: the old amount and account (and end) come back, the payments that this change linked are unlinked (only those), the provider it added is removed, and the links are judged again, so a proposal that was gone returns by itself.
    /// Only the newest change that is not undone can be taken back (an older one would restore what a later one has changed since).
    /// </summary>
    public async Task<Result> UndoChangeAsync(IWriteDb db, Guid userId, Guid changeId, CancellationToken ct = default)
    {
        await LockAllAsync(db, userId, ct);
        var found = await db.QueryAsync(
            "select contract_id, old_amount, new_amount, old_account_id, old_ends_on, alias_key, booking_ids::text, undone_at is not null from contract_changes where user_id = $1 and id = $2 for update",
            r => (Contract: r.GetGuid(0), Old: r.GetDecimal(1), New: r.GetDecimal(2), Account: Id(r, 3), EndsOn: Day(r, 4), Alias: r.IsDBNull(5) ? null : r.GetString(5), Bookings: r.GetString(6), Undone: r.GetBoolean(7)), ct, userId, changeId);
        if (found.Count == 0) return await UndoMergeAsync(db, userId, changeId, ct);      // a line of the changes that is a merge
        var c = found[0];
        if (c.Undone) return Error.Conflict("contract.undo_done", "This change is already taken back.");
        var newest = await db.QueryAsync("select id from contract_changes where user_id = $1 and contract_id = $2 and undone_at is null order by created_at desc, id desc limit 1", r => r.GetGuid(0), ct, userId, c.Contract);
        var mergedSince = await db.QueryAsync("select count(*) from contract_merges m join contract_changes h on h.user_id = m.user_id and h.id = $2 where m.user_id = $1 and m.contract_id = h.contract_id and m.undone_at is null and m.created_at > h.created_at",
            r => r.GetInt64(0), ct, userId, changeId);
        if (newest.Count == 0 || newest[0] != changeId || mergedSince[0] > 0) return Error.Conflict("contract.undo_not_latest", "Only the newest change can be taken back.");
        var now = time.GetUtcNow();
        await db.ExecAsync(
            """
            update contracts set amount = $3, account_id = (select a.id from accounts a where a.user_id = $1 and a.id = $4), ends_on = case when ends_on is null then $5 else ends_on end, updated_at = $6
            where user_id = $1 and id = $2
            """, ct, userId, c.Contract, c.Old, c.Account, c.EndsOn, now);
        if (c.Old != c.New)
            await db.ExecAsync("delete from contract_price_changes where user_id = $1 and contract_id = $2 and new_amount = $3 and old_amount = $4 and status = 'confirmed'", ct, userId, c.Contract, c.New, c.Old);
        if (c.Alias is not null) await db.ExecAsync("delete from contract_aliases where user_id = $1 and contract_id = $2 and provider_key = $3", ct, userId, c.Contract, c.Alias);
        var ids = System.Text.Json.JsonSerializer.Deserialize<Guid[]>(c.Bookings) ?? [];
        var unlinked = ids.Length == 0 ? 0 : await db.ExecAsync("update bookings set contract_id = null, contract_source = null, updated_at = $4 where user_id = $1 and contract_id = $2 and contract_source = 'manual' and id = any($3)", ct, userId, c.Contract, ids, now);
        await db.ExecAsync("update contract_changes set undone_at = $3 where user_id = $1 and id = $2", ct, userId, changeId, now);
        await RelinkAsync(db, userId, ct);
        await audit.AddAsync(db, userId, "contract.change_undone", c.Contract, new Dictionary<string, string> { ["unlinked"] = unlinked.ToString(), ["alias"] = (c.Alias is not null).ToString() }, ct);
        return Result.Success;
    }

    /// <summary>
    /// "Geändert ab": the contract takes a new amount and/or another account, from <paramref name="from"/>. A new amount is recorded as a price change (confirmed: the old and the new amount with the day), so the contract's history shows it.
    /// A value that is the one it has is no change; the links of bookings are judged again after it (the amount decides what a payment is matched with).
    /// </summary>
    public async Task<Result> ChangeAsync(IWriteDb db, Guid userId, Guid id, decimal? amount, Guid? accountId, DateOnly from, CancellationToken ct = default)
    {
        var done = await ChangeCoreAsync(db, userId, id, amount, accountId, from, true, ct);
        return done.Ok ? Result.Success : done.Error!;
    }

    /// <summary>
    /// "Geändert ab" for a day to come: kept apart from the contract's amount of today (<see cref="ChangesAhead"/>), one per day; a second one for the same day takes its place. What is the same as just before that day is no change.
    /// <paramref name="replaces"/> is the change ahead that is edited: it goes, whatever its day was; when the new day has come, the change is made at once.
    /// </summary>
    public async Task<Result> ChangeFromAsync(IWriteDb db, Guid userId, Guid id, decimal? amount, Guid? accountId, DateOnly from, Guid? replaces, CancellationToken ct = default)
    {
        await LockAllAsync(db, userId, ct);
        if (replaces is { } old && await db.ExecAsync("delete from contract_changes_ahead where user_id = $1 and id = $2 and contract_id = $3", ct, userId, old, id) == 0) return Error.NotFound();
        if (from <= Today) return await ChangeAsync(db, userId, id, amount, accountId, from, ct);
        var found = await db.QueryAsync("select amount, account_id, currency, ends_on from contracts where user_id = $1 and id = $2 for update", r => (Amount: r.GetDecimal(0), Account: Id(r, 1), Currency: r.GetString(2), Ends: Day(r, 3)), ct, userId, id);
        if (found.Count == 0) return Error.NotFound();
        var now = found[0];
        if (now.Ends < from) return Error.Invalid("invalid", "Some fields are not valid.") with { Fields = new Dictionary<string, string> { ["from"] = "contract.change_after_end" } };
        var ahead = (await ChangesAhead.OfAsync(db, userId, id, ct)).Where(a => a.Day != from).ToList();
        var before = ChangesAhead.On(now.Amount, now.Account, ahead, from);
        var newAmount = amount is { } a ? Math.Round(a, Money.Digits(now.Currency), MidpointRounding.AwayFromZero) : before.Amount;
        decimal? price = newAmount == before.Amount ? null : newAmount;
        var account = accountId == before.AccountId ? null : accountId;
        if (price is null && account is null)
        {
            await db.ExecAsync("delete from contract_changes_ahead where user_id = $1 and contract_id = $2 and day = $3", ct, userId, id, from);
            return Result.Success;
        }
        if (ahead.Count >= ChangesAhead.MaxPerContract) return Error.Conflict("contract.too_many_changes", "There are too many changes ahead.");
        try
        {
            await db.ExecAsync(
                """
                insert into contract_changes_ahead (id, user_id, contract_id, day, amount, account_id, created_at, updated_at) values ($1, $2, $3, $4, $5, $6, $7, $7)
                on conflict (contract_id, day) do update set amount = excluded.amount, account_id = excluded.account_id, updated_at = excluded.updated_at
                """, ct, replaces ?? Ids.New(), userId, id, from, price, account, time.GetUtcNow());      // an edited one keeps its address
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.ForeignKeyViolation) { return Error.NotFound(); }      // an account of somebody else
        await audit.AddAsync(db, userId, "contract.change_planned", id, new Dictionary<string, string> { ["price"] = (price is not null).ToString(), ["account"] = (account is not null).ToString() }, ct);
        return Result.Success;
    }

    /// <summary>A change ahead is taken out before its day: the contract stays as it is.</summary>
    public async Task<Result<Guid>> RemoveChangeAheadAsync(IWriteDb db, Guid userId, Guid changeId, CancellationToken ct = default)
    {
        await PersonLock.TakeAsync(db, userId, ct);
        var gone = await db.QueryAsync("delete from contract_changes_ahead where user_id = $1 and id = $2 returning contract_id", r => r.GetGuid(0), ct, userId, changeId);
        return gone.Count == 0 ? Error.NotFound() : gone[0];
    }

    /// <summary>
    /// The changes whose day has come become the contract's amount and account, exactly like "Geändert ab" with that day (history, way back); the row ahead goes with it, so a second run finds nothing. A contract that is over keeps its changes: when it
    /// runs on after all they are due at once.
    /// </summary>
    private async Task ApplyChangesAsync(Guid userId, DateOnly today, CancellationToken ct) => await sources.Write.InTransactionAsync(async (conn, tx) =>
    {
        var db = new ConnDb(conn, tx);
        const string due = "from contract_changes_ahead a join contracts c on c.user_id = a.user_id and c.id = a.contract_id where a.user_id = $1 and a.day <= $2 and c.is_active and (c.ends_on is null or c.ends_on >= $2)";
        if ((await db.QueryAsync("select count(*) " + due, r => r.GetInt64(0), ct, userId, today))[0] == 0) return;
        await LockAllAsync(db, userId, ct);
        foreach (var change in await db.QueryAsync("select a.id, a.contract_id, a.day, a.amount, a.account_id " + due + " order by a.contract_id, a.day", ChangesAhead.Read, ct, userId, today))
        {
            await ChangeCoreAsync(db, userId, change.ContractId, change.Amount, change.AccountId, change.Day, true, ct);
            await db.ExecAsync("delete from contract_changes_ahead where user_id = $1 and id = $2", ct, userId, change.Id);
        }
    }, ct);

    /// <summary><see cref="ChangeAsync"/>; with <paramref name="log"/> a change is kept in the contract's changes so that it can be taken back (the attach of a proposal keeps its own line).</summary>
    private async Task<Result<bool>> ChangeCoreAsync(IWriteDb db, Guid userId, Guid id, decimal? amount, Guid? accountId, DateOnly from, bool log, CancellationToken ct)
    {
        try
        {
            await LockAllAsync(db, userId, ct);
            var found = await db.QueryAsync("select amount, account_id, currency from contracts where user_id = $1 and id = $2 for update", r => (Amount: r.GetDecimal(0), Account: Id(r, 1), Currency: r.GetString(2)), ct, userId, id);
            if (found.Count == 0) return Error.NotFound();
            var now = found[0];
            var newAmount = amount is { } a ? Math.Round(a, Money.Digits(now.Currency), MidpointRounding.AwayFromZero) : now.Amount;
            var priceChanged = newAmount != now.Amount;
            var accountChanged = accountId is { } acc && acc != now.Account;
            if (!priceChanged && !accountChanged) return false;
            await db.ExecAsync("update contracts set amount = $3, account_id = $4, updated_at = $5 where user_id = $1 and id = $2", ct, userId, id, newAmount, accountChanged ? accountId : now.Account, time.GetUtcNow());
            if (priceChanged) await SetPriceAsync(db, userId, id, now.Amount, newAmount, from, ct);
            if (log)
                await db.ExecAsync(
                    """
                    insert into contract_changes (id, user_id, contract_id, kind, day, old_amount, new_amount, old_account_id, new_account_id, created_at) values ($1, $2, $3, 'change', $4, $5, $6, $7, $8, $9)
                    """, ct, Ids.New(), userId, id, from, now.Amount, newAmount, now.Account, accountChanged ? accountId : now.Account, time.GetUtcNow());
            await RelinkAsync(db, userId, ct);
            await audit.AddAsync(db, userId, "contract.changed", id, new Dictionary<string, string> { ["price"] = priceChanged.ToString(), ["account"] = accountChanged.ToString() }, ct);
            return true;
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.ForeignKeyViolation) { return Error.NotFound(); }
    }

    /// <summary>
    /// A price the person set (the form, "Geändert ab", "Gehört zu"): kept as a confirmed change of that day, so a payment before the day is no sign of another price (14.2),
    /// and a change that waits for an answer from such a payment is gone.
    /// </summary>
    private async Task SetPriceAsync(IWriteDb db, Guid userId, Guid id, decimal old, decimal amount, DateOnly from, CancellationToken ct)
    {
        await db.ExecAsync("delete from contract_price_changes where user_id = $1 and contract_id = $2 and status = 'pending' and detected_on < $3", ct, userId, id, from);
        await db.ExecAsync(
            """
            insert into contract_price_changes (id, user_id, contract_id, old_amount, new_amount, percent, detected_on, status, created_at) values ($1, $2, $3, $4, $5, $6, $7, 'confirmed', $8)
            on conflict (contract_id, new_amount) do update set old_amount = excluded.old_amount, percent = excluded.percent, detected_on = excluded.detected_on, evidence_id = null, status = 'confirmed'
            """, ct, Ids.New(), userId, id, old, amount, old > 0 ? Math.Round((amount - old) / old * 100m, 2, MidpointRounding.AwayFromZero) : 0m, from, time.GetUtcNow());
    }

    /// <summary>
    /// "Nein" to a proposal, per size: the provider, the currency and the amount of the proposal (the amount is rounded to the currency's digits, as an accepted one is found). An <paramref name="amount"/> of null says no to every size of the provider.
    /// Only a proposal that is there is remembered (one that is not has nothing to refuse), so the table cannot be filled with keys nobody was offered; the same answer twice is the same answer.
    /// </summary>
    public async Task<Result> DismissProposalAsync(IWriteDb db, Guid userId, string providerKey, string currency, decimal? amount, CancellationToken ct = default, string answer = "ignored")
    {
        var digits = Money.Digits(currency);
        var size = amount is { } a ? Math.Round(a, digits, MidpointRounding.AwayFromZero) : 0m;
        var found = await FindAsync(db, userId, ct, Today);
        var offered = found.Proposals.Any(x => x.ProviderKey == providerKey && x.Currency == currency && (size == 0 || Math.Round(x.Amount, digits, MidpointRounding.AwayFromZero) == size));
        if (!offered && !found.Dismissed.Any(d => d.Item1 == providerKey && d.Item2 == currency && d.Item3 == size))
            return Error.Conflict("contract.proposal_gone", "This proposal is not there any more.");
        await db.ExecAsync("insert into contract_dismissals (user_id, provider_key, currency, amount, dismissed_at, answer) values ($1, $2, $3, $4, $5, $6) on conflict (user_id, provider_key, currency, amount) do update set answer = excluded.answer", ct, userId, providerKey, currency, size, time.GetUtcNow(), answer);
        return Result.Success;
    }

    /// <summary>"Rückgängig" of an answer to a proposal: every answer about its size goes (one for all sizes of the provider too), and it is offered again.</summary>
    public async Task<Result> UndismissProposalAsync(IWriteDb db, Guid userId, string providerKey, string currency, decimal amount, CancellationToken ct = default) =>
        await db.ExecAsync($"delete from contract_dismissals where user_id = $1 and provider_key = $2 and currency = $3 and (amount = 0 or abs($4 - amount) <= amount * {ContractDetection.MaxVariation.ToString(System.Globalization.CultureInfo.InvariantCulture)})", ct, userId, providerKey, currency, amount) == 0
            ? Error.NotFound() : Result.Success;

    // ---- price changes

    /// <summary>Confirming makes the new amount the contract's; ignoring remembers it, so it is not proposed again. Another person's change is "not found".</summary>
    public async Task<Result> ResolvePriceChangeAsync(IWriteDb db, Guid userId, Guid id, bool confirm, CancellationToken ct = default)
    {
        await LockAllAsync(db, userId, ct);
        var found = await db.QueryAsync("select contract_id, new_amount from contract_price_changes where user_id = $1 and id = $2 and status = 'pending' for update", r => (Contract: r.GetGuid(0), Amount: r.GetDecimal(1)), ct, userId, id);
        if (found.Count == 0) return Error.NotFound();
        var (contract, amount) = found[0];
        await db.ExecAsync("update contract_price_changes set status = $3 where user_id = $1 and id = $2", ct, userId, id, confirm ? "confirmed" : "ignored");
        // the question is answered here, so an answer to its hint has done its work: when this price comes back after another one, that is a new reason
        await db.ExecAsync("delete from hint_answers where user_id = $1 and key = $2", ct, userId, ContractHints.PriceKey(id));
        if (confirm)
        {
            await db.ExecAsync("update contracts set amount = $3, updated_at = $4 where user_id = $1 and id = $2", ct, userId, contract, amount, time.GetUtcNow());
            // the contract's amount decides what a booking is matched with: the links are judged again
            await RelinkAsync(db, userId, ct);
        }
        await audit.AddAsync(db, userId, confirm ? "contract.price_confirmed" : "contract.price_ignored", contract, new Dictionary<string, string> { ["change"] = id.ToString("D") }, ct);
        return Result.Success;
    }

    /// <summary>
    /// "Zurück" of an answer to a price: the change is a question again and, when it was confirmed, the contract has its old amount back. Only while the answer is the newest thing that happened to the contract: the last answer
    /// about a price of it, nothing changed on it since (<c>updated_at</c>, its changes), its amount still what the answer left, and no newer question waiting. Another person's change is "not found", like one that waits.
    /// </summary>
    public async Task<Result> UndoPriceAnswerAsync(IWriteDb db, Guid userId, Guid id, CancellationToken ct = default)
    {
        await LockAllAsync(db, userId, ct);
        var found = await db.QueryAsync("select contract_id, old_amount, new_amount, status from contract_price_changes where user_id = $1 and id = $2 and status <> 'pending' for update",
            r => (Contract: r.GetGuid(0), Old: r.GetDecimal(1), New: r.GetDecimal(2), Status: r.GetString(3)), ct, userId, id);
        if (found.Count == 0) return Error.NotFound();
        var c = found[0];
        var confirmed = c.Status == "confirmed";
        var late = Error.Conflict("contract.price_undo_late", "The contract has changed since this answer.");
        var answered = await db.QueryAsync("select at, detail->>'change' from app_audit where user_id = $1 and subject = $2 and action in ('contract.price_confirmed', 'contract.price_ignored') order by at desc, id desc limit 1",
            r => (At: r.Time(0), Change: r.TextOrNull(1)), ct, userId, c.Contract);
        if (answered.Count == 0 || answered[0].Change != id.ToString("D")) return late;
        var newer = await db.QueryAsync(
            """
            select count(*) from contracts k where k.user_id = $1 and k.id = $2 and (k.amount <> $3 or k.updated_at > $4
              or exists (select 1 from contract_changes h where h.user_id = $1 and h.contract_id = $2 and h.created_at > $4)
              or exists (select 1 from contract_price_changes p where p.user_id = $1 and p.contract_id = $2 and p.status = 'pending'))
            """, r => r.GetInt64(0), ct, userId, c.Contract, confirmed ? c.New : c.Old, answered[0].At);
        if (newer[0] > 0) return late;
        await db.ExecAsync("update contract_price_changes set status = 'pending' where user_id = $1 and id = $2", ct, userId, id);
        if (confirmed)
        {
            await db.ExecAsync("update contracts set amount = $3, updated_at = $4 where user_id = $1 and id = $2", ct, userId, c.Contract, c.Old, time.GetUtcNow());
            await RelinkAsync(db, userId, ct);
        }
        await audit.AddAsync(db, userId, "contract.price_undone", c.Contract, new Dictionary<string, string> { ["change"] = id.ToString("D") }, ct);
        return Result.Success;
    }

    /// <summary>
    /// The job <c>contracts</c> (ARCHITECTURE 14.5): for every person with an active contract, the changes ahead whose day has come (14.14) and then the price changes of their contracts. A proposal is refreshed while it
    /// stays pending; it goes when the payments agree with the contract again; an ignored amount is not proposed again, a confirmed one that comes back is.
    /// </summary>
    public async Task DetectPriceChangesAsync(CancellationToken ct = default)
    {
        foreach (var userId in await sources.Write.QueryAsync("select distinct user_id from contracts where is_active and not access_halted(user_id)", r => r.GetGuid(0), ct))
        {
            // one person that fails (a database error, a row that cannot be read) is logged and skipped: the others are still done today
            try
            {
                using var zone = days.As(await days.ZoneOfAsync(userId, ct));
                var today = Today;
                await ApplyChangesAsync(userId, today, ct);
                await DetectForAsync(userId, today, ct);
            }
            catch (Exception e) when (e is not OperationCanceledException) { logger.LogWarning(e, "The price changes of one person could not be looked for."); }
        }
    }

    private async Task DetectForAsync(Guid userId, DateOnly today, CancellationToken ct)
    {
        var contracts = await sources.Write.QueryAsync("select id from contracts where user_id = $1 and is_active and (ends_on is null or ends_on >= $2)", r => r.GetGuid(0), ct, userId, today);
        // the newest payments of each contract, however old: the ones before the newest tell how much the amount usually varies
        var linked = (await sources.Write.QueryAsync(
            $"""
            select contract_id, id, day, amount from (
              select contract_id, id, day, amount, row_number() over (partition by contract_id order by day desc, id desc) as n from bookings
              where user_id = $1 and contract_id is not null and made_by is null and status = 'booked' and not is_ignored and day <= $2 and {Paid("bookings")}) newest
            where n <= $3
            """, r => (Contract: r.GetGuid(0), Row: (r.GetGuid(1), r.GetFieldValue<DateOnly>(2), r.GetDecimal(3))), ct, userId, today, PriceChanges.RangePayments + 1)).ToLookup(r => r.Contract, r => r.Row);
        foreach (var id in contracts)
            await sources.Write.InTransactionAsync(async (conn, tx) =>
            {
                // under the person's lock and with the amount as it is now: a price the person confirmed or a contract they changed meanwhile is not judged by the amount read before
                await PersonLock.TakeAsync(conn, tx, userId, ct);
                // with the amount, the day from which the person set it: payments before are no sign of another price
                decimal amount;
                DateOnly? since;
                await using (var find = conn.Cmd(tx,
                    """
                    select c.amount, (select max(p.detected_on) from contract_price_changes p where p.user_id = c.user_id and p.contract_id = c.id and p.status = 'confirmed' and p.new_amount = c.amount)
                    from contracts c where c.user_id = $1 and c.id = $2 and c.is_active
                    """, userId, id))
                await using (var row = await find.ExecuteReaderAsync(ct))
                {
                    if (!await row.ReadAsync(ct)) return;
                    (amount, since) = (row.GetDecimal(0), Day(row, 1));
                }
                var change = PriceChanges.Find(amount, [.. linked[id]], today, since);
                // a payment that has the amount of a change ahead already says nothing new
                if (change is not null && (await new ConnDb(conn, tx).QueryAsync("select 1 from contract_changes_ahead where user_id = $1 and contract_id = $2 and amount = $3 limit 1", r => r.GetInt32(0), ct, userId, id, change.NewAmount)).Count > 0) change = null;
                await conn.ExecAsync(tx, "delete from contract_price_changes where user_id = $1 and contract_id = $2 and status = 'pending' and new_amount is distinct from $3", ct, userId, id, change?.NewAmount);
                if (change is null) return;
                // a pending proposal for the same amount is refreshed (the payments since may have moved its evidence); a confirmed one that comes back is pending again; an ignored one stays ignored
                await conn.ExecAsync(tx,
                    """
                    insert into contract_price_changes (id, user_id, contract_id, old_amount, new_amount, percent, detected_on, evidence_id, created_at) values ($1, $2, $3, $4, $5, $6, $7, $8, $9)
                    on conflict (contract_id, new_amount) do update set old_amount = excluded.old_amount, percent = excluded.percent, detected_on = excluded.detected_on, evidence_id = excluded.evidence_id,
                      status = 'pending' where contract_price_changes.status in ('confirmed', 'pending')
                    """, ct, Ids.New(), userId, id, amount, change.NewAmount, change.Percent, change.DetectedOn, change.EvidenceId, time.GetUtcNow());
            }, ct);
    }

    // ---- sums

    /// <summary>Per currency, the cost per month and per year of the active expense contracts that count as fixed costs: derived, shown rounded to the currency's minor unit.</summary>
    private List<(string Currency, decimal PerMonth, decimal PerYear, long Contracts)> FixedCosts(IEnumerable<ContractFields> contracts, DateOnly today) =>
        [.. contracts.Where(c => c.IsActive && c.Direction == "expense" && c.CountsAsFixedCost && (c.EndsOn is not { } end || end >= today)).GroupBy(c => c.Currency).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g =>
        {
            var year = g.Sum(r => r.Amount * ContractCycle.PeriodsPerYear(r.Cycle, r.Interval));
            var digits = Money.Digits(g.Key);
            return (g.Key, Math.Round(year / 12m, digits, MidpointRounding.AwayFromZero), Math.Round(year, digits, MidpointRounding.AwayFromZero), (long)g.Count());
        })];
}
