using Base.Core;
using Base.Service;
using Finance.Accounts;
using Finance.Depot;
using Finance.Jobs;
using Finance.Logic;
using Finance.Rates;
using Finance.Wealth;
using Npgsql;

namespace Finance.Services;

// The depots (M6b): a depot is an account of kind depot; its ledger, the proposals of purchases from the giro bookings, the securities and their prices. The money core (the ledger, the oversell rule, the positions, the performance) is the
// code of 0.x moved, not rewritten (Depot/). The reads of the ledger and of the securities are real Op.Read over the request's connection and the writes of the ledger, of a security and of a price are real Op.Write over the call's
// transaction; what is made of several stores (the list and the detail of a depot, the proposals, the performance) is an Op.Execute wrapper until the depot becomes Logic with Start (M7), and what calls a price source is Op.Execute
// because it holds no connection of the request while it waits for the other server. None of these was a shared action (a guest reads and writes nothing of a depot), so no service is marked for a guest.

public sealed record DepotsQuery(string? Currency = null);
public sealed record DepotQuery(Guid Id, DateOnly? On = null, string? Currency = null);
public sealed record TradesQuery(Guid Id, int? Limit = null, string? Cursor = null);
public sealed record TradeAdd(Guid AccountId, TradeRequest Fields);
public sealed record TradeUpdate(Guid AccountId, Guid Id, TradeRequest Fields);
public sealed record TradeRef(Guid AccountId, Guid Id);
public sealed record ProposalsAccept(Guid AccountId, AcceptItem[]? Items);
public sealed record ProposalsDismiss(Guid AccountId, Guid[]? BookingIds);
public sealed record PerformanceQuery(Guid Id, DateOnly? From = null, DateOnly? To = null, Guid? SecurityId = null);
public sealed record SecurityChange(Guid Id, SecurityRequest Fields);
public sealed record PriceChange(Guid Id, ManualPriceRequest Fields);
public sealed record Proposals(IReadOnlyList<ProposalView> Items);
public sealed record PricesAsked(int Asked);

/// <summary>The depots of the person: value, bank, the day of the bank's report and the number of positions of each, in the report currency or the one asked. A depot with no positions shows the balance entered by hand.</summary>
// stopgap (move to base 1.0): the positions, prices, rates and reports are read through stores that own their connections; M7 (Start) makes this an Op.Read
[Tool]
public sealed class ReadDepots(DepotService depots) : StoreRead<DepotsQuery, List<DepotSummary>>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read) { ForeignText = true };

    protected override Error? Validate(DepotsQuery input) => TradeInput.Currency(input.Currency);

    protected override async ValueTask<Result<List<DepotSummary>>> Run(Call<DepotsQuery> c) => await depots.ListAsync(c.UserId, c.In.Currency, c.Ct);
}

/// <summary>One depot on a day (today when it is left out): each position with its quantity, price (and the day of it), value, cost and gain, and what the ledger does not explain or no price covers. An account that is no depot is "not found".</summary>
// stopgap (move to base 1.0): see ReadDepots
[Tool]
public sealed class ReadDepot(DepotService depots) : StoreRead<DepotQuery, DepotView>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read) { ForeignText = true };

    protected override Error? Validate(DepotQuery input) => TradeInput.Currency(input.Currency);

    protected override async ValueTask<Result<DepotView>> Run(Call<DepotQuery> c) => await depots.GetAsync(c.UserId, c.In.Id, c.In.On, c.In.Currency, c.Ct) is { } view ? view : Error.NotFound();
}

/// <summary>The ledger of a depot, newest day first, page after page.</summary>
[Tool]
public sealed class ReadTrades : Service<TradesQuery, Page<TradeDto>>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read) { ForeignText = true };

    protected override async ValueTask<Result<Page<TradeDto>>> Run(Call<TradesQuery> c)
    {
        if (!await DepotStore.IsDepotAsync(c.Sql, c.UserId, c.In.Id, c.Ct)) return Error.NotFound();
        var page = await DepotStore.ListAsync(c.Sql, c.UserId, c.In.Id, PageRequest.From(c.In.Limit, c.In.Cursor), c.Ct);
        return new Page<TradeDto>([.. page.Items.Select(TradeInput.ToDto)], page.Next);
    }
}

/// <summary>One trade of a depot, for its page. A trade of another depot or of another person is "not found".</summary>
[NoTool("the ledger is read by read_trades; a page asks for one trade")]
public sealed class ReadTrade : Service<TradeRef, TradeDto>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read);

    protected override async ValueTask<Result<TradeDto>> Run(Call<TradeRef> c) =>
        await DepotStore.FindAsync(c.Sql, c.UserId, c.In.Id, c.Ct) is { } t && t.AccountId == c.In.AccountId ? TradeInput.ToDto(t) : Error.NotFound();
}

/// <summary>A trade the person says happened. A security is named by its id or by an ISIN (a new one is made); a sale that would take a position below zero on any day is refused with <c>depot.oversell</c>. The id of the new trade.</summary>
[Tool]
public sealed class AddTrade(DepotStore depot, SecurityStore securities, PersonDay days) : Service<TradeAdd, Guid>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override async ValueTask<Result<Guid>> Run(Call<TradeAdd> c)
    {
        var w = new TxDb(c.Tx);
        // the account first: another person's is "not found" before any field is judged
        if ((await c.Tx.QueryAsync("select kind from accounts where user_id = $1 and id = $2", r => r.GetString(0), c.Ct, c.UserId, c.In.AccountId)).FirstOrDefault() != "depot") return Error.NotFound();
        var parts = TradeInput.Read(c.In.Fields, days.Today, out var failure);
        if (parts is null) return failure!;
        var fields = parts.Fields;
        if (parts.NeedsSecurity)
        {
            await PersonLock.TakeAsync(w, c.UserId, c.Ct);
            var made = await securities.FindOrCreateAsync(w, c.UserId, parts.Isin, parts.Wkn, parts.Name, c.Ct);
            if (!made.Ok) return made.Error!;
            fields = fields with { SecurityId = made.Value.Id };
        }
        return await depot.AddAsync(w, c.UserId, c.In.AccountId, fields, "manual", null, c.Ct);
    }
}

/// <summary>Changes a trade. A trade made from a booking stays a buy.</summary>
[Tool]
public sealed class UpdateTrade(DepotStore depot, SecurityStore securities, PersonDay days) : Service<TradeUpdate, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override async ValueTask<Result<None>> Run(Call<TradeUpdate> c)
    {
        var w = new TxDb(c.Tx);
        var existing = (await c.Tx.QueryAsync("select account_id, source from depot_trades where user_id = $1 and id = $2", r => (r.GetGuid(0), r.GetString(1)), c.Ct, c.UserId, c.In.Id)).Cast<(Guid, string)?>().FirstOrDefault();
        if (existing is not { } found || found.Item1 != c.In.AccountId) return Error.NotFound();
        if (found.Item2 == "booking" && c.In.Fields.Type != "buy") return Error.Invalid("depot.booking_trade", "A trade made from a booking stays a buy.");
        var parts = TradeInput.Read(c.In.Fields, days.Today, out var failure);
        if (parts is null) return failure!;
        var fields = parts.Fields;
        if (parts.NeedsSecurity)
        {
            await PersonLock.TakeAsync(w, c.UserId, c.Ct);
            var made = await securities.FindOrCreateAsync(w, c.UserId, parts.Isin, parts.Wkn, parts.Name, c.Ct);
            if (!made.Ok) return made.Error!;
            fields = fields with { SecurityId = made.Value.Id };
        }
        var done = await depot.UpdateAsync(w, c.UserId, c.In.Id, fields, c.Ct);
        return done.Ok ? new None() : done.Error!;
    }
}

/// <summary>Takes a trade out of the ledger. Taking out a buy that a later sale needs is refused with <c>depot.oversell</c>, and nothing changes.</summary>
[Tool]
public sealed class DeleteTrade(DepotStore depot) : Service<TradeRef, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { Danger = Danger.Dangerous, GoesOut = false };

    protected override async ValueTask<Result<None>> Run(Call<TradeRef> c)
    {
        var account = (await c.Tx.QueryAsync("select account_id from depot_trades where user_id = $1 and id = $2", r => r.GetGuid(0), c.Ct, c.UserId, c.In.Id)).Cast<Guid?>().FirstOrDefault();
        if (account != c.In.AccountId) return Error.NotFound();
        var done = await depot.DeleteAsync(new TxDb(c.Tx), c.UserId, c.In.Id, c.Ct);
        return done.Ok ? new None() : done.Error!;
    }
}

/// <summary>The purchases the giro bookings suggest (a booking that names a security the person holds or knows, not yet a trade and not set aside): the booking, the security, the amount and the pieces when they can be told.</summary>
// stopgap (move to base 1.0): the proposals are matched across the bookings, the securities, the prices and the ledger, which are read through stores that own their connections; M7 makes this an Op.Read
[Tool]
public sealed class ReadProposals(DepotService depots, AccountStore accounts) : StoreRead<ById, Proposals>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read) { ForeignText = true };

    protected override async ValueTask<Result<Proposals>> Run(Call<ById> c) =>
        await accounts.FindAsync(c.UserId, c.In.Id, c.Ct) is { Kind: "depot" } ? new Proposals(await depots.ProposalsAsync(c.UserId, c.In.Id, c.Ct)) : Error.NotFound();
}

/// <summary>Makes the trades the person said yes to: one buy per booking, the pieces of the proposal or the ones typed. A proposal with no pieces and none typed is refused, and then none of them is made.</summary>
// the proposals are matched by reads of their own (see ReadProposals); the trades, their checks under the account's lock and the audit row are the call's one transaction
[Tool]
public sealed class AcceptProposals(DepotService depots) : Service<ProposalsAccept, int>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override async ValueTask<Result<int>> Run(Call<ProposalsAccept> c)
    {
        var v = new Validator();
        if (c.In.Items is not { Length: > 0 and <= 200 } items) v.Fail("items", Validator.OutOfRange);
        else if (items.Any(i => i.BookingId is null || i.Quantity is <= 0 || i.Quantity is { } q && !TradeInput.Plain(q, 8))) v.Fail("items", Validator.NotValid);
        if (v.Error is { } error) return error;
        if ((await c.Tx.QueryAsync("select kind from accounts where user_id = $1 and id = $2", r => r.GetString(0), c.Ct, c.UserId, c.In.AccountId)).FirstOrDefault() != "depot") return Error.NotFound();
        try { return await depots.AcceptAsync(new TxDb(c.Tx), c.UserId, c.In.AccountId, [.. c.In.Items!.Select(i => (i.BookingId!.Value, i.Quantity))], c.Ct); }
        // the same booking taken over into another depot at the same moment: the check under this account's lock cannot see it, the unique index does
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation) { return Error.Conflict("depot.booking_used", "That booking is a trade already."); }
    }
}

/// <summary>"Kein Wertpapierkauf": the bookings are not proposed again. A booking that is not the person's is left out.</summary>
[Tool]
public sealed class DismissProposals(DepotStore depot) : Service<ProposalsDismiss, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override async ValueTask<Result<None>> Run(Call<ProposalsDismiss> c)
    {
        if (c.In.BookingIds is not { Length: > 0 and <= 200 } ids) return Error.Invalid("invalid", "Some fields are not valid.");
        if ((await c.Tx.QueryAsync("select kind from accounts where user_id = $1 and id = $2", r => r.GetString(0), c.Ct, c.UserId, c.In.AccountId)).FirstOrDefault() != "depot") return Error.NotFound();
        await depot.DismissAsync(new TxDb(c.Tx), c.UserId, ids, c.Ct);
        return new None();
    }
}

/// <summary>How a depot did over a span (a year back to today when left out): the time-weighted and the money-weighted return as fractions, or the reason there is none. Never a percentage from half the data.</summary>
// stopgap (move to base 1.0): see ReadProposals
[Tool]
public sealed class ReadPerformance(DepotService depots, AccountStore accounts, PersonDay days) : StoreRead<PerformanceQuery, PerformanceDto>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read) { ForeignText = true };

    protected override async ValueTask<Result<PerformanceDto>> Run(Call<PerformanceQuery> c)
    {
        if (await accounts.FindAsync(c.UserId, c.In.Id, c.Ct) is not { Kind: "depot" }) return Error.NotFound();
        var today = days.Today;
        var (end, begin) = (c.In.To ?? today, c.In.From ?? (c.In.To ?? today).AddYears(-1));
        var v = new Validator();
        PlanDates.CheckPast(v, "from", begin, today);
        PlanDates.CheckPast(v, "to", end, today);
        if (v.Error is { } dates) return dates;
        if (begin >= end) return Error.Invalid("invalid", "Some fields are not valid.");
        var (result, start) = await depots.PerformanceAsync(c.UserId, c.In.Id, c.In.SecurityId, begin, end, c.Ct);
        string? Fraction(decimal? x) => x is { } d ? MoneyJson.Text(Math.Round(d, 8)) : null;
        return new PerformanceDto(start, end, Fraction(result.Twr), Fraction(result.Mwr), result.Reason, result.Missing);
    }
}

/// <summary>The securities of the person: ISIN, WKN, name, the symbol of the price source and the last error of asking it (a code).</summary>
[Tool]
public sealed class ReadSecurities : Service<None, List<SecurityDto>>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read) { ForeignText = true };

    protected override async ValueTask<Result<List<SecurityDto>>> Run(Call<None> c) =>
        (await SecurityStore.ListAsync(c.Sql, c.UserId, c.Ct)).Select(s => new SecurityDto(s.Id, s.Isin, s.Wkn, s.Name, s.PriceSymbol, s.PriceError)).ToList();
}

/// <summary>Renames a security and sets the symbol its prices are asked by (empty: found again by the ISIN).</summary>
[Tool]
public sealed class UpdateSecurity(SecurityStore securities) : Service<SecurityChange, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = true };

    protected override Error? Validate(SecurityChange input) => Read(input.Fields, out _, out _);

    private static Error? Read(SecurityRequest b, out string name, out string? symbol)
    {
        var v = new Validator();
        name = v.Text("name", b.Name, 200);
        symbol = string.IsNullOrWhiteSpace(b.PriceSymbol) ? null : b.PriceSymbol.Trim();
        if (symbol is not null && !PriceFeed.IsSymbol(symbol)) v.Fail("priceSymbol", Validator.NotValid);
        return v.Error;
    }

    protected override async ValueTask<Result<None>> Run(Call<SecurityChange> c)
    {
        Read(c.In.Fields, out var name, out var symbol);
        var done = await securities.UpdateAsync(new TxDb(c.Tx), c.UserId, c.In.Id, name, symbol, c.Ct);
        return done.Ok ? new None() : done.Error!;
    }
}

/// <summary>Deletes a security that no trade and no report names; one that is named is a conflict.</summary>
[Tool]
public sealed class DeleteSecurity(SecurityStore securities) : Service<ById, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { Danger = Danger.Dangerous, GoesOut = false };

    protected override async ValueTask<Result<None>> Run(Call<ById> c)
    {
        var done = await securities.DeleteAsync(new TxDb(c.Tx), c.UserId, c.In.Id, c.Ct);
        return done.Ok ? new None() : done.Error!;
    }
}

/// <summary>A price the person types for a security on a day (one per day: a new one replaces it). The day is a day that has been.</summary>
[Tool]
public sealed class AddSecurityPrice(SecurityStore securities, PersonDay days) : Service<PriceChange, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override async ValueTask<Result<None>> Run(Call<PriceChange> c)
    {
        // the security first: another person's is "not found" before any field is judged
        if ((await c.Tx.QueryAsync("select 1 from securities where user_id = $1 and id = $2", r => r.GetInt32(0), c.Ct, c.UserId, c.In.Id)).Count == 0) return Error.NotFound();
        var b = c.In.Fields;
        var v = new Validator();
        if (b.Day is not { } day) v.Fail("day", Validator.Required);
        else PlanDates.CheckPast(v, "day", day, days.Today);
        if (b.Price is not (> 0m and < 1_000_000_000m) || !TradeInput.Plain(b.Price.Value, 6)) v.Fail("price", Validator.OutOfRange);
        var currency = MoneyJson.Currency(v, b.Currency);
        if (v.Error is { } error) return error;
        var done = await securities.AddManualPriceAsync(new TxDb(c.Tx), c.UserId, c.In.Id, b.Day!.Value, b.Price!.Value, currency, c.Ct);
        return done.Ok ? new None() : done.Error!;
    }
}

/// <summary>
/// "Kurse aktualisieren": asks the price source for the securities of the open positions. The work runs beside the request as a job of the registry (the one live part of the long jobs); the answer is the id of the job, and its end carries
/// how many securities it asked. A source that is off, a minute with too many asks, or a refresh that is already running ends the job with that reason.
/// </summary>
// Op.Execute: it calls another server (the price source) and holds no connection of the request while it waits; the run is the price service of 0.x, with its pace, its limits and its codes
[Tool]
public sealed class StartPriceRefresh(PriceService prices, JobRegistry jobs) : Service<None, Guid>
{
    public override ServiceInfo Info => new(Op.Execute, FinanzenHost.Perm.Write) { GoesOut = true };

    protected override ValueTask<Result<Guid>> Run(Call<None> c)
    {
        var (user, id) = (c.UserId, Ids.New());
        var started = jobs.Start(user, id, async (progress, ct) =>
        {
            var done = await prices.RefreshAsync(user, ct, progress);
            return done.Ok ? new JobEnd("done", new PricesAsked(done.Value)) : JobEnd.Failed(done.Error!);
        });
        return ValueTask.FromResult<Result<Guid>>(started ? id : Error.TooMany(5));
    }
}

public sealed record DepotCardsQuery(string? Window = null, Guid? Account = null);
/// <summary>One depot as its card on Vermögen shows it: the detail of today, the purchases the bookings suggest, the newest trades and the performance over the window (null with a reason when there is none).</summary>
public sealed record DepotCard(DepotSummary Summary, DepotView? View, IReadOnlyList<ProposalView> Proposals, IReadOnlyList<TradeDto> Trades, PerformanceDto? Performance);
public sealed record DepotCards(DateOnly Today, string Window, IReadOnlyList<DepotCard> Items, IReadOnlyDictionary<Guid, string> Names);

/// <summary>Everything the page of a depot shows, in one call (decision 7: a heavy page computes it for the request and shows it at once): each depot with its positions, proposals, the newest 50 trades and the performance over the window.</summary>
// stopgap (move to base 1.0): see ReadDepots
[NoTool("feeds the page; the tools read the depots, their trades, proposals and performance one by one")]
public sealed class ReadDepotCards(DepotService depots, DepotStore store, ReportCurrency report, PersonDay days) : StoreRead<DepotCardsQuery, DepotCards>
{
    public static readonly string[] Windows = ["1m", "3m", "ytd", "1y", "all"];
    public const int Newest = 50;

    public static DateOnly Start(string window, DateOnly today) => window switch
    {
        "1m" => today.AddMonths(-1),
        "3m" => today.AddMonths(-3),
        "1y" => today.AddYears(-1),
        "all" => PlanDates.Earliest,
        _ => new DateOnly(today.Year, 1, 1),
    };

    protected override async ValueTask<Result<DepotCards>> Run(Call<DepotCardsQuery> c)
    {
        var window = c.In.Window is { } w && Windows.Contains(w) ? w : "ytd";
        var today = days.Today;
        // everything the figures of the cards are made of, in one trip; the currency is asked once
        var read = await DepotService.ReadPageAsync(c.Sql, c.UserId, c.Ct);
        var currency = await report.ResolveAsync(c.UserId, null, c.Ct);
        var names = read.Securities.ToDictionary(s => s.Id, s => s.Name);
        var cards = new List<DepotCard>();
        foreach (var summary in await depots.ListAsync(c.UserId, currency, c.Ct, read))
        {
            if (c.In.Account is { } only && summary.AccountId != only) continue;
            var view = await depots.GetAsync(c.UserId, summary.AccountId, null, currency, c.Ct, read);
            var proposals = await depots.ProposalsAsync(c.UserId, summary.AccountId, c.Ct, read);
            var trades = await store.ListAsync(c.UserId, summary.AccountId, new PageRequest(Newest, null), c.Ct);
            PerformanceDto? performance = null;
            var from = Start(window, today);
            if (from < today)
            {
                var (result, start) = await depots.PerformanceAsync(c.UserId, summary.AccountId, null, from, today, c.Ct, read);
                string? Fraction(decimal? x) => x is { } d ? MoneyJson.Text(Math.Round(d, 8)) : null;
                performance = new PerformanceDto(start, today, Fraction(result.Twr), Fraction(result.Mwr), result.Reason, result.Missing);
            }
            cards.Add(new(summary, view, proposals, [.. trades.Items.Select(TradeInput.ToDto)], performance));
        }
        return new DepotCards(today, window, cards, names);
    }
}
