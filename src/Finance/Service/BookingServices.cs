using Base.Core;
using Base.Service;
using Finance.Accounts;
using Finance.Audit;
using Finance.Budgets;
using Finance.Categories;
using Finance.Collections;
using Finance.Contracts;
using Finance.Logic;
using Finance.Shares;
using Finance.Transfers;
using Finance.Bookings;

namespace Finance.Services;

public sealed record BookingChange(Guid Id, string? Note, bool? IsIgnored, decimal? Amount = null);
public sealed record LinesChange(Guid Id, LineRequest[]? Lines, DateTimeOffset? UpdatedAt);
public sealed record NoteChange(Guid Id, string? Note, DateTimeOffset? UpdatedAt);
public sealed record CategoryChange(Guid Id, Guid? CategoryId, bool? Learn, DateTimeOffset? UpdatedAt);
public sealed record CategorySet(BookingDto Booking, bool Learned, long Changed);
public sealed record CollectionsChange(Guid Id, Guid[]? Ids);
public sealed record TransferChange(Guid Id, bool? Mark, Guid? TargetAccountId);
public sealed record RefundChange(Guid Id, Guid? OriginalId);
public sealed record BulkChange(Guid[]? Ids, string? Action, Guid? CategoryId, Guid? CollectionId);

/// <summary>Everything the page of one booking shows: the row, its split lines, the other leg of a transfer, the booking a refund refunds and the refunds of this one, and the contract it pays.</summary>
public sealed record BookingView(
    BookingDto Booking, IReadOnlyList<StoredLine> Lines, LinkedBooking? TransferPartner, LinkedBooking? RefundOf, IReadOnlyList<LinkedBooking> Refunds, ContractName? Contract, string? Shared, IReadOnlyList<OriginLine>? Origins = null, Finance.Loans.PaymentSplit? Split = null, Finance.Transfers.PayLaterOther? PayLater = null)
{
    /// <summary>The planned payment this booking met (14.13).</summary>
    public ContractName? Planned { get; init; }

    /// <summary>The person's answer to "was it worth it?" (yes, so, no), of their own booking.</summary>
    public string? Worth { get; init; }

    /// <summary>The instalments this purchase is paid in (14.15), with their currency and the account of the card.</summary>
    public (Guid Account, string Currency, Finance.Cards.CardPlan Plan)? Rates { get; init; }
}

/// <summary>One source that touched a booking (<c>booking_origins</c>) with what the page names it by: the file's name of an import, the bank's name of a read. Never a value of the booking, only names of fields.</summary>
public sealed record OriginLine(DateTimeOffset At, string Kind, string Effect, Guid? ImportRunId, string Version, string[] Fields, string Label);

public sealed record ContractName(Guid Id, string Name);

/// <summary>Buchungen: the day list in both directions by cursor, with the search and the filters of the address, the future above today, and the balance at the end of each day. Two trips.</summary>
[GuestMay(SharedAction.Read)]
[Tool(Main = true)]
public sealed class ReadBookings(Finance.Expected.ExpectedStore expected, ToolReach reach, TimeProvider time) : Service<BookingsQuery, BookingsView>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read) { ForeignText = true };

    protected override Error? Validate(BookingsQuery input) => input.Check();

    protected override async ValueTask<Result<BookingsView>> Run(Call<BookingsQuery> c) =>
        await BookingsRead.LoadAsync(c.Sql, expected, c.UserId, c.In, DateOnly.FromDateTime(time.GetLocalNow().DateTime), c.Ct, await reach.HiddenOwnersAsync(c.Caller, c.Ct));
}

/// <summary>The figures of the filter of Buchungen: how many bookings a choice shows, their sum, and what the other choices would show. One trip.</summary>
[NoTool("only feeds the form of a page")]
public sealed class ReadBookingFilter(TimeProvider time) : Service<BookingsQuery, BookingFilterView>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read);

    protected override Error? Validate(BookingsQuery input) => input.Check();

    protected override async ValueTask<Result<BookingFilterView>> Run(Call<BookingsQuery> c) =>
        await BookingsFilterRead.LoadAsync(c.Sql, c.UserId, c.In, DateOnly.FromDateTime(time.GetLocalNow().DateTime), c.Ct);
}

/// <summary>A booking by hand: on an account of the person's own, or on a manual account shared with them for change (ARCHITECTURE 17.2).</summary>
[GuestMay(SharedAction.Book)]
[Tool]
public sealed class CreateBooking(SharedWrites writes, TimeProvider time) : Service<BookingRequest, BookingDto>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false, ForeignText = true };

    protected override Error? Validate(BookingRequest input) => input.Check(DateOnly.FromDateTime(time.GetLocalNow().DateTime), out _, out _, out _, out _);

    protected override async ValueTask<Result<BookingDto>> Run(Call<BookingRequest> c)
    {
        c.In.Check(DateOnly.FromDateTime(time.GetLocalNow().DateTime), out var money, out var counterparty, out var purpose, out var note);
        var made = await writes.BookAsync(c.Tx, c.Caller, c.In.AccountId!.Value, c.In.Day!.Value, money!, counterparty, purpose, note, c.Ct);
        if (!made.Ok) return made.Error!;
        if (c.In.CategoryId is not { } category) return made.Value.Value;
        var booked = made.Value.Value;
        var set = await writes.CategoriseAsync(c.Tx, c.Caller, booked.Id, category, false, booked.UpdatedAt, c.Ct);
        // the person's own categories do not fit an account of somebody else
        if (!set.Ok) return set.Error!.Kind == ErrorKind.NotFound ? NoCategory() : set.Error!;
        return await SharedWrites.SeenAsync(new TxDb(c.Tx), c.UserId, booked.Id, c.Ct) is { } seen ? seen : Error.NotFound();
    }

    private static Error NoCategory()
    {
        var v = new Validator();
        v.Fail("categoryId", "booking.category_elsewhere");
        return v.Error!;
    }
}

/// <summary>A transfer by hand between two accounts of the person's own (<see cref="SharedWrites.TransferAsync"/>): the answer is the leg that was booked, the outgoing one when both were.</summary>
[Tool]
public sealed class CreateTransfer(SharedWrites writes, TimeProvider time) : Service<TransferRequest, BookingDto>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false, ForeignText = true };

    protected override Error? Validate(TransferRequest input) => input.Check(DateOnly.FromDateTime(time.GetLocalNow().DateTime), out _, out _, out _);

    protected override async ValueTask<Result<BookingDto>> Run(Call<TransferRequest> c)
    {
        c.In.Check(DateOnly.FromDateTime(time.GetLocalNow().DateTime), out var money, out var purpose, out var note);
        return await writes.TransferAsync(c.Tx, c.UserId, c.In.FromId!.Value, c.In.ToId!.Value, c.In.Day!.Value, money!, c.In.Arrived, purpose, note, c.Ct);
    }
}

/// <summary>The note and the ignore mark of any booking of the person's own, and the amount of one made by hand. A sync or an import never writes these.</summary>
[Tool]
public sealed class UpdateBooking(TimeProvider time) : Service<BookingChange, BookingDto>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false, ForeignText = true };

    /// <summary>A booking of 0 moves no money; the digits the booking's currency allows are checked where the row is read (<see cref="BookingsWrite.UpdateAsync"/>), as the currency is the booking's.</summary>
    protected override Error? Validate(BookingChange input)
    {
        var v = new Validator();
        v.OptionalText("note", input.Note, BookingLimits.Note, multiline: true);
        if (input.Amount == 0) v.Fail("amount", "booking.zero");
        return v.Error;
    }

    protected override async ValueTask<Result<BookingDto>> Run(Call<BookingChange> c)
    {
        var updated = await BookingsWrite.UpdateAsync(c.Tx, time, c.UserId, c.In.Id, c.In.Note?.Trim() ?? "", c.In.IsIgnored ?? false, c.In.Amount, c.Ct);
        return updated.Ok ? BookingDto.Of(updated.Value) : updated.Error!;
    }
}

/// <summary>Deletes a booking made by hand, or a pending row the bank no longer reports; any other is ignored instead (the next import would only bring it back).</summary>
[Tool]
public sealed class DeleteBooking(AppAuditStore audit, TimeProvider time) : Service<ById, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { Danger = Danger.Dangerous, GoesOut = false };

    protected override async ValueTask<Result<None>> Run(Call<ById> c)
    {
        var outcome = await BookingsWrite.DeleteAsync(c.Tx, audit, time, c.UserId, [c.In.Id], c.Ct);
        return outcome.Changed == 1 ? new None()
            : outcome.NotFound == 1 ? Error.NotFound()
            : Error.Conflict("booking.not_manual", "Only a booking made by hand, or a pending row the bank no longer reports, can be deleted; ignore this one instead.");
    }
}

/// <summary>
/// What the page of a booking needs beyond the list: split lines, the other leg of its transfer, the booking it refunds, the refunds of it, and the contract. ONE trip (a batch of the person's own statements and of the shared
/// views'): a booking of a shared account is the row and its lines as the shared views carry them, and nothing that points into the owner's other rows. The budgets a booking counts toward are
/// <see cref="ReadBookingBudgets"/>: a computation of the plan (M5) that is no read of a row.
/// </summary>
[GuestMay(SharedAction.Read)]
[Tool(Main = true)]
public sealed class ReadBooking(ToolReach reach) : Service<ById, BookingView>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read) { ForeignText = true };

    private const string Linked = "select id, account_id, day, amount, currency, counterparty from bookings where user_id = $1 and ";

    /// <summary>The owner of the booking <c>$2</c> for the loan read: the person themselves, else the owner of the shared account it is on (<c>$3</c> the owners hidden from the person).</summary>
    private const string LoanOwner = "coalesce((select o.user_id from bookings o where o.user_id = $1 and o.id = $2), (select s.owner_id from shared_bookings s where s.person_id = $1 and s.id = $2 and s.owner_id <> all($3::uuid[])))";

    private static LinkedBooking Link(Npgsql.NpgsqlDataReader r) => new(r.GetGuid(0), r.GetGuid(1), r.IsDBNull(2) ? null : r.GetFieldValue<DateOnly>(2), MoneyJson.Text(r.GetDecimal(3)), r.GetString(4), r.GetString(5));

    protected override async ValueTask<Result<BookingView>> Run(Call<ById> c)
    {
        var hidden = await reach.HiddenOwnersAsync(c.Caller, c.Ct);
        var batch = c.Sql.Batch();
        var own = batch.Add($"select {BookingStore.Columns} from bookings where user_id = $1 and id = $2", BookingStore.Read, c.UserId, c.In.Id);
        var shown = batch.Add("select shown_day, shown_purpose from bookings where user_id = $1 and id = $2", r => (Day: r.IsDBNull(0) ? (DateOnly?)null : r.GetFieldValue<DateOnly>(0), Purpose: r.IsDBNull(1) ? null : r.GetString(1)), c.UserId, c.In.Id);
        var lines = batch.Add("select id, amount, category_id, note from booking_lines where user_id = $1 and booking_id = $2 order by sort, id",
            r => new StoredLine(r.GetGuid(0), MoneyJson.Text(r.GetDecimal(1)), r.IsDBNull(2) ? null : r.GetGuid(2), r.GetString(3)), c.UserId, c.In.Id);
        var partner = batch.Add(Linked + "transfer_id = (select transfer_id from bookings where user_id = $1 and id = $2) and id <> $2", Link, c.UserId, c.In.Id);
        var original = batch.Add(Linked + "id = (select refund_of_id from bookings where user_id = $1 and id = $2)", Link, c.UserId, c.In.Id);
        var refunds = batch.Add(Linked + "refund_of_id = $2 order by day, id", Link, c.UserId, c.In.Id);
        var contract = batch.Add("select k.id, k.name from contracts k where k.user_id = $1 and k.id = (select contract_id from bookings where user_id = $1 and id = $2)", r => new ContractName(r.GetGuid(0), r.GetString(1)), c.UserId, c.In.Id);
        var planned = batch.Add("select id, name from planned_payments where user_id = $1 and booking_id = $2", r => new ContractName(r.GetGuid(0), r.GetString(1)), c.UserId, c.In.Id);
        var rates = Finance.Cards.CardStore.AddPlanOf(batch, c.UserId, c.In.Id);
        var worth = batch.Add("select rating from booking_ratings where user_id = $1 and booking_id = $2", r => r.GetString(0), c.UserId, c.In.Id);
        var seen = batch.Add($"select {SharedReadStore.BookingColumns} from shared_bookings where person_id = $1 and id = $2 and owner_id <> all($3::uuid[])", SharedReadStore.ReadBooking, c.UserId, c.In.Id, (object)hidden);
        var seenLines = batch.Add("select id, amount, category_id, note from shared_booking_lines where person_id = $1 and booking_id = $2 order by sort, id",
            r => new StoredLine(r.GetGuid(0), MoneyJson.Text(r.GetDecimal(1)), r.IsDBNull(2) ? null : r.GetGuid(2), r.GetString(3)), c.UserId, c.In.Id);
        var mode = batch.Add("select access from shared_accounts where person_id = $1 and id = (select account_id from shared_bookings where person_id = $1 and id = $2 and owner_id <> all($3::uuid[])) and owner_id <> all($3::uuid[])", r => r.GetString(0), c.UserId, c.In.Id, (object)hidden);
        var origins = batch.Add(
            """
            select o.at, o.kind, o.effect, o.import_run_id, o.version, coalesce(o.fields, '{}'::text[]), coalesce(r.file_name, c.institution, '')
            from booking_origins o
              left join import_runs r on r.user_id = o.user_id and r.id = o.import_run_id
              left join bank_sync_runs s on s.user_id = o.user_id and s.id = o.sync_run_id
              left join bank_connections c on c.user_id = o.user_id and c.id = s.connection_id
            where o.user_id = $1 and o.booking_id = $2 order by o.at desc, o.id limit 30
            """, r => new OriginLine(r.GetFieldValue<DateTimeOffset>(0), r.GetString(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetGuid(3), r.GetString(4), r.GetFieldValue<string[]>(5), r.GetString(6)), c.UserId, c.In.Id);
        // the loan whose contract the booking pays, with its figures: of the person, or for a reader of a shared account of the owner (the one booking they may see; only the two numbers of the split leave the loan)
        var loan = batch.Add(
            $"select l.currency, l.interest_rate, l.payment, l.cycle, l.interval, l.first_payment_on from loans l where l.user_id = {LoanOwner} and l.interest_rate is not null and l.payment is not null and l.cycle is not null and l.first_payment_on is not null and l.contract_id = (select b.contract_id from bookings b where b.user_id = {LoanOwner} and b.id = $2)",
            r => (Currency: r.GetString(0), Plan: new Finance.Loans.LoanPlan(r.GetDecimal(1), r.GetDecimal(2), r.GetString(3), r.GetInt32(4), r.GetFieldValue<DateOnly>(5))), c.UserId, c.In.Id, (object)hidden);
        var figures = batch.Add(
            $"select f.as_of, f.amount from loan_balances f where f.user_id = {LoanOwner} and f.loan_id = (select l.id from loans l where l.user_id = {LoanOwner} and l.contract_id = (select b.contract_id from bookings b where b.user_id = {LoanOwner} and b.id = $2))",
            r => new Finance.Loans.LoanFigure(r.GetFieldValue<DateOnly>(0), r.GetDecimal(1)), c.UserId, c.In.Id, (object)hidden);
        var provider = batch.Add($"select 1 from bookings b join accounts a on a.user_id = b.user_id and a.id = b.account_id where b.user_id = $1 and b.id = $2 and {Finance.Transfers.PaymentProviders.AccountSql("a")}", r => r.GetInt32(0), c.UserId, c.In.Id);
        await batch.RunAsync(c.Ct);
        if (own.Items.Count == 0 && (seen.Items.Count == 0 || mode.Items.Count == 0)) return Error.NotFound();
        var booking = own.Items.Count == 0 ? seen.Items[0] : BookingDto.Of(own.Items[0]);
        var split = loan.Items.Count == 1 && booking.Day is { } day && booking.Value < 0 ? new Finance.Loans.LoanSplit(figures.Items, loan.Items[0].Plan, Money.Digits(loan.Items[0].Currency)).Of(day, booking.Value) : null;
        if (own.Items.Count == 0) return new BookingView(booking, seenLines.Items, null, null, [], null, mode.Items[0], null, split);
        // PayPal "pay later": only a debit the app made a transfer of, and a purchase of the PayPal account, can be one side of it
        var stored = own.Items[0];
        var later = booking.Value < 0 && (stored.TransferSource == "auto" || provider.Items.Count > 0)
            ? await Finance.Transfers.PayLaterStore.OtherAsync(new Finance.Logic.ScopeDb(c.Sql), c.UserId, c.In.Id, booking.Value, c.Ct) : null;
        return new BookingView(booking with { ShownDay = shown.Items.FirstOrDefault().Day, ShownPurpose = shown.Items.FirstOrDefault().Purpose }, lines.Items, partner.Items.FirstOrDefault(), original.Items.FirstOrDefault(), refunds.Items, contract.Items.FirstOrDefault(), null, origins.Items, split, later) { Planned = planned.Items.FirstOrDefault(), Worth = worth.Items.FirstOrDefault(), Rates = rates.Items.Count > 0 ? rates.Items[0] : null };
    }
}

[GuestMay(SharedAction.Split)]
[Tool]
public sealed class SetBookingLines(SharedWrites writes) : Service<LinesChange, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override Error? Validate(LinesChange input) => Lines(input, out _);

    private static Error? Lines(LinesChange input, out SplitLine[] lines)
    {
        var v = new Validator();
        lines = [.. (input.Lines ?? []).Select((l, i) =>
        {
            if (l.Amount is null) v.Fail($"lines.{i}.amount", Validator.Required);
            return new SplitLine(l.Amount ?? 0, l.CategoryId, v.OptionalText($"lines.{i}.note", l.Note, SplitStore.MaxNote, multiline: true));
        })];
        if (lines.Length > SplitStore.MaxLines) v.Fail("lines", Validator.OutOfRange);
        return v.Error;
    }

    protected override async ValueTask<Result<None>> Run(Call<LinesChange> c)
    {
        Lines(c.In, out var lines);
        var done = await writes.SplitAsync(c.Tx, c.Caller, c.In.Id, lines, c.In.UpdatedAt, c.Ct);
        return done.Ok ? new None() : done.Error!;
    }
}

/// <summary>The note alone: the one thing of <see cref="UpdateBooking"/> that a person who may change a shared account may set.</summary>
[GuestMay(SharedAction.Note)]
[Tool]
public sealed class SetBookingNote(SharedWrites writes) : Service<NoteChange, BookingDto>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false, ForeignText = true };

    protected override Error? Validate(NoteChange input) { var v = new Validator(); v.OptionalText("note", input.Note, BookingLimits.Note, multiline: true); return v.Error; }

    protected override async ValueTask<Result<BookingDto>> Run(Call<NoteChange> c)
    {
        var done = await writes.NoteAsync(c.Tx, c.Caller, c.In.Id, c.In.Note?.Trim() ?? "", c.In.UpdatedAt, c.Ct);
        if (!done.Ok) return done.Error!;
        return await SharedWrites.SeenAsync(new TxDb(c.Tx), c.UserId, c.In.Id, c.Ct) is { } booking ? booking : Error.NotFound();
    }
}

/// <summary>The person's own act on a category, and the one a person who may change a shared account has (without "always like this", which makes the owner's rule).</summary>
[GuestMay(SharedAction.Categorise)]
[Tool(Main = true)]
public sealed class SetBookingCategory(SharedWrites writes) : Service<CategoryChange, CategorySet>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false, ForeignText = true };

    protected override async ValueTask<Result<CategorySet>> Run(Call<CategoryChange> c)
    {
        var set = await writes.CategoriseAsync(c.Tx, c.Caller, c.In.Id, c.In.CategoryId, c.In.Learn ?? false, c.In.UpdatedAt, c.Ct);
        if (!set.Ok) return set.Error!;
        return await SharedWrites.SeenAsync(new TxDb(c.Tx), c.UserId, c.In.Id, c.Ct) is { } booking ? new CategorySet(booking, set.Value.Value.Learned, set.Value.Value.Changed) : Error.NotFound();
    }
}

/// <summary>
/// What a bulk write tells the base about what it changed (TOOL-06, AI-11): the bookings' note, category, ignore mark and collections before and after, one change per booking that differs, so "what my AI did" shows them and the person can see what happened.
/// Read inside the call's own transaction; nothing is read when the call is not recorded (a page).
/// </summary>
internal static class BookingJournal
{
    public static async Task<Dictionary<Guid, System.Text.Json.Nodes.JsonObject>?> BeforeAsync<T>(Call<T> c, Guid[] ids)
    {
        if (!c.Recording) return null;
        var rows = await c.Tx.QueryAsync(
            "select b.id, b.note, b.category_id, b.is_ignored, array(select bc.collection_id from booking_collections bc where bc.user_id = b.user_id and bc.booking_id = b.id order by 1) from bookings b where b.user_id = $1 and b.id = any($2)",
            r => (Id: r.GetGuid(0), Note: r.IsDBNull(1) ? null : r.GetString(1), Category: r.IsDBNull(2) ? (Guid?)null : r.GetGuid(2), Ignored: r.GetBoolean(3), Collections: r.GetFieldValue<Guid[]>(4)),
            c.Ct, c.UserId, ids);
        return rows.ToDictionary(r => r.Id, r => new System.Text.Json.Nodes.JsonObject
        {
            ["note"] = r.Note, ["categoryId"] = r.Category?.ToString("D"), ["ignored"] = r.Ignored,
            ["collections"] = new System.Text.Json.Nodes.JsonArray([.. r.Collections.Select(x => (System.Text.Json.Nodes.JsonNode?)x.ToString("D"))]),
        });
    }

    public static async Task RecordAsync<T>(Call<T> c, Guid[] ids, Dictionary<Guid, System.Text.Json.Nodes.JsonObject>? before)
    {
        if (before is null) return;
        var after = await BeforeAsync(c, ids);
        foreach (var (id, was) in before)
            if (after!.TryGetValue(id, out var now) && was.ToJsonString() != now.ToJsonString())
                c.Changed("update", "booking", id.ToString("D"), was, now);
    }
}

/// <summary>The collections of one booking become exactly the chosen ones (the person's own).</summary>
[Tool]
public sealed class SetBookingCollections(TimeProvider time) : Service<CollectionsChange, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override Error? Validate(CollectionsChange input)
    {
        var v = new Validator();
        if (input.Ids is not { } ids || ids.Length > 100) v.Fail("ids", input.Ids is null ? Validator.Required : Validator.OutOfRange);
        return v.Error;
    }

    protected override async ValueTask<Result<None>> Run(Call<CollectionsChange> c)
    {
        var before = await BookingJournal.BeforeAsync(c, [c.In.Id]);
        var done = await CollectionsLogic.SetForBookingAsync(c.Tx, time, c.UserId, c.In.Id, [.. c.In.Ids!.Distinct()], c.Ct);
        if (!done.Ok) return done.Error!;
        await BookingJournal.RecordAsync(c, [c.In.Id], before);
        return new None();
    }
}

/// <summary>Bulk, the part that is a plain write of the bookings: one note for the chosen rows, or their deletion. At most <see cref="BookingCategories.MaxBulk"/> rows (more is refused, not cut); another person's id is counted as not found, never named.</summary>
public sealed record IdsBulk(Guid[]? Ids);
public sealed record NoteBulk(Guid[]? Ids, string? Note);

internal static class BulkIds
{
    public static void Check(Validator v, Guid[]? ids)
    {
        if (ids is not { Length: > 0 and <= BookingCategories.MaxBulk }) v.Fail("ids", ids is { Length: 0 } or null ? Validator.Required : Validator.OutOfRange);
    }
}

/// <summary>One note for the chosen rows, in ONE transaction (all or nothing).</summary>
[Tool]
public sealed class NoteBookings(TimeProvider time) : Service<NoteBulk, BulkOutcome>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override Error? Validate(NoteBulk input)
    {
        var v = new Validator();
        BulkIds.Check(v, input.Ids);
        v.OptionalText("note", input.Note, BookingLimits.Note, multiline: true);
        return v.Error;
    }

    protected override async ValueTask<Result<BulkOutcome>> Run(Call<NoteBulk> c)
    {
        var ids = c.In.Ids!.Distinct().ToArray();
        var before = await BookingJournal.BeforeAsync(c, ids);
        var done = await BookingsWrite.SetNotesAsync(c.Tx, time, c.UserId, ids, c.In.Note?.Trim() ?? "", c.Ct);
        await BookingJournal.RecordAsync(c, ids, before);
        return done;
    }
}

/// <summary>Deletes the chosen rows that may be deleted (made by hand, or a pending row the bank dropped), in ONE transaction; the others are counted as kept.</summary>
[Tool]
public sealed class DeleteBookings(AppAuditStore audit, TimeProvider time) : Service<IdsBulk, BulkOutcome>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { Danger = Danger.Dangerous, GoesOut = false };

    protected override Error? Validate(IdsBulk input)
    {
        var v = new Validator();
        BulkIds.Check(v, input.Ids);
        return v.Error;
    }

    protected override async ValueTask<Result<BulkOutcome>> Run(Call<IdsBulk> c) =>
        await BookingsWrite.DeleteAsync(c.Tx, audit, time, c.UserId, c.In.Ids!.Distinct().ToArray(), c.Ct);
}

/// <summary>
/// The chosen rows of Buchungen that are ordered: a category (the person's own, or none), confirm the guessed category, ignore, take the mark off, add to or take out of a collection. ONE transaction (all or nothing), at most
/// <see cref="MaxBulk"/> rows. Rows that are not the person's are counted, never named (DATA-03).
/// </summary>
[Tool]
public sealed class BulkOrder(TimeProvider time) : Service<BulkChange, BulkOutcome>
{
    public const int MaxBulk = BookingCategories.MaxBulk;
    public static readonly string[] Actions = ["category", "confirm_category", "ignore", "unignore", "collection_add", "collection_remove"];

    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override Error? Validate(BulkChange input)
    {
        var v = new Validator();
        v.OneOf("action", input.Action, Actions);
        if (input.Ids is not { Length: > 0 and <= MaxBulk }) v.Fail("ids", input.Ids is { Length: 0 } or null ? Validator.Required : Validator.OutOfRange);
        if (input.Action is "collection_add" or "collection_remove" && input.CollectionId is null) v.Fail("collectionId", Validator.Required);
        return v.Error;
    }

    protected override async ValueTask<Result<BulkOutcome>> Run(Call<BulkChange> c)
    {
        var ids = c.In.Ids!.Distinct().ToArray();
        var before = await BookingJournal.BeforeAsync(c, ids);
        Result<BulkOutcome> done;
        if (c.In.Action is "collection_add" or "collection_remove") done = await CollectionsLogic.ChangeMembersAsync(c.Tx, time, c.UserId, c.In.CollectionId!.Value, ids, c.In.Action == "collection_remove", c.Ct);
        else
        {
            try { done = await BookingOrder.BulkAsync(c.Tx, time, c.UserId, ids, c.In.Action!, c.In.CategoryId, c.Ct); }
            catch (Npgsql.PostgresException e) when (e.SqlState == Npgsql.PostgresErrorCodes.ForeignKeyViolation) { return Error.NotFound(); }
        }
        if (done.Ok) await BookingJournal.RecordAsync(c, ids, before);
        return done;
    }
}
