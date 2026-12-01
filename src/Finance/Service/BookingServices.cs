using Base.Core;
using Base.Service;
using Finance.Accounts;
using Finance.Audit;
using Finance.Budgets;
using Finance.Categories;
using Finance.Collections;
using Finance.Contracts;
using Finance.Shares;
using Finance.Transfers;
using Finance.Bookings;

namespace Finance.Services;

public sealed record BookingChange(Guid Id, string? Note, bool? IsIgnored);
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
    BookingDto Booking, IReadOnlyList<StoredLine> Lines, LinkedBooking? TransferPartner, LinkedBooking? RefundOf, IReadOnlyList<LinkedBooking> Refunds, ContractName? Contract, string? Shared);

public sealed record ContractName(Guid Id, string Name);

/// <summary>Buchungen: the day list in both directions by cursor, with the search and the filters of the address, the future above today, and the balance at the end of each day. Two trips.</summary>
[GuestMay(SharedAction.Read)]
public sealed class ReadBookings(TimeProvider time) : Service<BookingsQuery, BookingsView>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read);

    protected override Error? Validate(BookingsQuery input) => input.Check();

    protected override async ValueTask<Result<BookingsView>> Run(Call<BookingsQuery> c) =>
        await BookingsRead.LoadAsync(c.Sql, c.UserId, c.In, DateOnly.FromDateTime(time.GetLocalNow().DateTime), c.Ct);
}

/// <summary>A booking by hand: on an account of the person's own, or on a manual account shared with them for change (ARCHITECTURE 17.2).</summary>
[GuestMay(SharedAction.Book)]
// stopgap (move to base 1.0): replace with Op.Read/Op.Write over the request's connection in M7 (Teilen: SharedWrites becomes Logic)
public sealed class CreateBooking(SharedWrites writes, TimeProvider time) : StoreWrite<BookingRequest, BookingDto>
{
    protected override Error? Validate(BookingRequest input) => input.Check(DateOnly.FromDateTime(time.GetLocalNow().DateTime), out _, out _, out _, out _);

    protected override async ValueTask<Result<BookingDto>> Write(Call<BookingRequest> c)
    {
        c.In.Check(DateOnly.FromDateTime(time.GetLocalNow().DateTime), out var money, out var counterparty, out var purpose, out var note);
        var made = await writes.BookAsync(c.UserId, c.In.AccountId!.Value, c.In.Day!.Value, money!, counterparty, purpose, note, c.Ct);
        return made.Ok ? made.Value.Value : made.Error!;
    }
}

/// <summary>The note and the ignore mark of any booking of the person's own. A sync or an import never writes these.</summary>
public sealed class UpdateBooking(TimeProvider time) : Service<BookingChange, BookingDto>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write);

    protected override Error? Validate(BookingChange input) { var v = new Validator(); v.OptionalText("note", input.Note, BookingLimits.Note, multiline: true); return v.Error; }

    protected override async ValueTask<Result<BookingDto>> Run(Call<BookingChange> c)
    {
        var updated = await BookingsWrite.UpdateAsync(c.Tx, time, c.UserId, c.In.Id, c.In.Note?.Trim() ?? "", c.In.IsIgnored ?? false, c.Ct);
        return updated.Ok ? BookingDto.Of(updated.Value) : updated.Error!;
    }
}

/// <summary>Deletes a booking made by hand, or a pending row the bank no longer reports; any other is ignored instead (the next import would only bring it back).</summary>
public sealed class DeleteBooking(AppAuditStore audit, TimeProvider time) : Service<ById, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write);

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
public sealed class ReadBooking : Service<ById, BookingView>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read);

    private const string Linked = "select id, account_id, day, amount, currency, counterparty from bookings where user_id = $1 and ";

    private static LinkedBooking Link(Npgsql.NpgsqlDataReader r) => new(r.GetGuid(0), r.GetGuid(1), r.IsDBNull(2) ? null : r.GetFieldValue<DateOnly>(2), MoneyJson.Text(r.GetDecimal(3)), r.GetString(4), r.GetString(5));

    protected override async ValueTask<Result<BookingView>> Run(Call<ById> c)
    {
        var batch = c.Sql.Batch();
        var own = batch.Add($"select {BookingStore.Columns} from bookings where user_id = $1 and id = $2", BookingStore.Read, c.UserId, c.In.Id);
        var lines = batch.Add("select id, amount, category_id, note from booking_lines where user_id = $1 and booking_id = $2 order by sort, id",
            r => new StoredLine(r.GetGuid(0), MoneyJson.Text(r.GetDecimal(1)), r.IsDBNull(2) ? null : r.GetGuid(2), r.GetString(3)), c.UserId, c.In.Id);
        var partner = batch.Add(Linked + "transfer_id = (select transfer_id from bookings where user_id = $1 and id = $2) and id <> $2", Link, c.UserId, c.In.Id);
        var original = batch.Add(Linked + "id = (select refund_of_id from bookings where user_id = $1 and id = $2)", Link, c.UserId, c.In.Id);
        var refunds = batch.Add(Linked + "refund_of_id = $2 order by day, id", Link, c.UserId, c.In.Id);
        var contract = batch.Add("select k.id, k.name from contracts k where k.user_id = $1 and k.id = (select contract_id from bookings where user_id = $1 and id = $2)", r => new ContractName(r.GetGuid(0), r.GetString(1)), c.UserId, c.In.Id);
        var seen = batch.Add($"select {SharedReadStore.BookingColumns} from shared_bookings where person_id = $1 and id = $2", SharedReadStore.ReadBooking, c.UserId, c.In.Id);
        var seenLines = batch.Add("select id, amount, category_id, note from shared_booking_lines where person_id = $1 and booking_id = $2 order by sort, id",
            r => new StoredLine(r.GetGuid(0), MoneyJson.Text(r.GetDecimal(1)), r.IsDBNull(2) ? null : r.GetGuid(2), r.GetString(3)), c.UserId, c.In.Id);
        var mode = batch.Add("select access from shared_accounts where person_id = $1 and id = (select account_id from shared_bookings where person_id = $1 and id = $2)", r => r.GetString(0), c.UserId, c.In.Id);
        await batch.RunAsync(c.Ct);
        if (own.Items.Count == 0)
            return seen.Items.Count == 0 || mode.Items.Count == 0 ? Error.NotFound() : new BookingView(seen.Items[0], seenLines.Items, null, null, [], null, mode.Items[0]);
        return new BookingView(BookingDto.Of(own.Items[0]), lines.Items, partner.Items.FirstOrDefault(), original.Items.FirstOrDefault(), refunds.Items, contract.Items.FirstOrDefault(), null);
    }
}

/// <summary>The budgets a booking of the person's own counts toward ("Zählt zu: Lebensmittel, Dezember 2026").</summary>
// stopgap (move to base 1.0): replace with Op.Read/Op.Write over the request's connection in M5 (Planung: the budget ledger becomes Logic)
public sealed class ReadBookingBudgets(BudgetStore budgets) : StoreRead<ById, IReadOnlyList<BudgetHit>>
{
    protected override async ValueTask<Result<IReadOnlyList<BudgetHit>>> Run(Call<ById> c) => await budgets.CountsTowardAsync(c.UserId, c.In.Id, c.Ct);
}

[GuestMay(SharedAction.Split)]
// stopgap (move to base 1.0): replace with Op.Read/Op.Write over the request's connection in M7 (Teilen: SharedWrites becomes Logic)
public sealed class SetBookingLines(SharedWrites writes) : StoreWrite<LinesChange, None>
{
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

    protected override async ValueTask<Result<None>> Write(Call<LinesChange> c)
    {
        Lines(c.In, out var lines);
        var done = await writes.SplitAsync(c.UserId, c.In.Id, lines, c.In.UpdatedAt, c.Ct);
        return done.Ok ? new None() : done.Error!;
    }
}

/// <summary>The note alone: the one thing of <see cref="UpdateBooking"/> that a person who may change a shared account may set.</summary>
[GuestMay(SharedAction.Note)]
// stopgap (move to base 1.0): replace with Op.Read/Op.Write over the request's connection in M7 (Teilen: SharedWrites becomes Logic)
public sealed class SetBookingNote(SharedWrites writes, SharedAnswers answers) : StoreWrite<NoteChange, BookingDto>
{
    protected override Error? Validate(NoteChange input) { var v = new Validator(); v.OptionalText("note", input.Note, BookingLimits.Note, multiline: true); return v.Error; }

    protected override async ValueTask<Result<BookingDto>> Write(Call<NoteChange> c)
    {
        var done = await writes.NoteAsync(c.UserId, c.In.Id, c.In.Note?.Trim() ?? "", c.In.UpdatedAt, c.Ct);
        if (!done.Ok) return done.Error!;
        return await answers.BookingAsync(c.UserId, c.In.Id, c.Ct) is { } booking ? booking : Error.NotFound();
    }
}

/// <summary>The person's own act on a category, and the one a person who may change a shared account has (without "always like this", which makes the owner's rule).</summary>
[GuestMay(SharedAction.Categorise)]
// stopgap (move to base 1.0): replace with Op.Read/Op.Write over the request's connection in M7 (Teilen: SharedWrites becomes Logic; the category rules are M4)
public sealed class SetBookingCategory(SharedWrites writes, SharedAnswers answers) : StoreWrite<CategoryChange, CategorySet>
{
    protected override async ValueTask<Result<CategorySet>> Write(Call<CategoryChange> c)
    {
        var set = await writes.CategoriseAsync(c.UserId, c.In.Id, c.In.CategoryId, c.In.Learn ?? false, c.In.UpdatedAt, c.Ct);
        if (!set.Ok) return set.Error!;
        return await answers.BookingAsync(c.UserId, c.In.Id, c.Ct) is { } booking ? new CategorySet(booking, set.Value.Value.Learned, set.Value.Value.Changed) : Error.NotFound();
    }
}

/// <summary>The collections of one booking become exactly the chosen ones (the person's own).</summary>
public sealed class SetBookingCollections(TimeProvider time) : Service<CollectionsChange, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write);

    protected override Error? Validate(CollectionsChange input)
    {
        var v = new Validator();
        if (input.Ids is not { } ids || ids.Length > 100) v.Fail("ids", input.Ids is null ? Validator.Required : Validator.OutOfRange);
        return v.Error;
    }

    protected override async ValueTask<Result<None>> Run(Call<CollectionsChange> c)
    {
        var done = await CollectionsLogic.SetForBookingAsync(c.Tx, time, c.UserId, c.In.Id, [.. c.In.Ids!.Distinct()], c.Ct);
        return done.Ok ? new None() : done.Error!;
    }
}

// stopgap (move to base 1.0): replace with Op.Read/Op.Write over the request's connection in M4 (Ordnen: transfers become Logic)
public sealed class MarkTransfer(TransferService transfers) : StoreWrite<TransferChange, None>
{
    protected override async ValueTask<Result<None>> Write(Call<TransferChange> c)
    {
        var done = await transfers.MarkAsync(c.UserId, c.In.Id, c.In.Mark ?? true, c.In.TargetAccountId, c.Ct);
        return done.Ok ? new None() : done.Error!;
    }
}

// stopgap (move to base 1.0): replace with Op.Read/Op.Write over the request's connection in M4 (Ordnen: refunds become Logic)
public sealed class SetRefundOf(RefundStore refunds) : StoreWrite<RefundChange, None>
{
    protected override async ValueTask<Result<None>> Write(Call<RefundChange> c)
    {
        var done = await refunds.LinkAsync(c.UserId, c.In.Id, c.In.OriginalId, c.Ct);
        return done.Ok ? new None() : done.Error!;
    }
}

// stopgap (move to base 1.0): replace with Op.Read/Op.Write over the request's connection in M4 (Ordnen: refunds become Logic)
public sealed class ReadRefundCandidates(RefundStore refunds) : StoreRead<ById, List<RefundCandidate>>
{
    protected override async ValueTask<Result<List<RefundCandidate>>> Run(Call<ById> c)
    {
        var found = await refunds.CandidatesAsync(c.UserId, c.In.Id, c.Ct);
        if (found is null) return Error.NotFound();
        return found.ToList();
    }
}

/// <summary>"Nicht diese Ausgabe": the original is not offered for this refund again.</summary>
// stopgap (move to base 1.0): replace with Op.Read/Op.Write over the request's connection in M4 (Ordnen: refunds become Logic)
public sealed class DismissRefundCandidate(RefundStore refunds) : StoreWrite<RefundChange, None>
{
    protected override Error? Validate(RefundChange input) { var v = new Validator(); if (input.OriginalId is null) v.Fail("originalId", Validator.Required); return v.Error; }

    protected override async ValueTask<Result<None>> Write(Call<RefundChange> c)
    {
        var done = await refunds.DismissAsync(c.UserId, c.In.Id, c.In.OriginalId!.Value, c.Ct);
        return done.Ok ? new None() : done.Error!;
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
public sealed class NoteBookings(TimeProvider time) : Service<NoteBulk, BulkOutcome>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write);

    protected override Error? Validate(NoteBulk input)
    {
        var v = new Validator();
        BulkIds.Check(v, input.Ids);
        v.OptionalText("note", input.Note, BookingLimits.Note, multiline: true);
        return v.Error;
    }

    protected override async ValueTask<Result<BulkOutcome>> Run(Call<NoteBulk> c) =>
        await BookingsWrite.SetNotesAsync(c.Tx, time, c.UserId, c.In.Ids!.Distinct().ToArray(), c.In.Note?.Trim() ?? "", c.Ct);
}

/// <summary>Deletes the chosen rows that may be deleted (made by hand, or a pending row the bank dropped), in ONE transaction; the others are counted as kept.</summary>
public sealed class DeleteBookings(AppAuditStore audit, TimeProvider time) : Service<IdsBulk, BulkOutcome>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write);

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
public sealed class BulkOrder(TimeProvider time) : Service<BulkChange, BulkOutcome>
{
    public const int MaxBulk = BookingCategories.MaxBulk;
    public static readonly string[] Actions = ["category", "confirm_category", "ignore", "unignore", "collection_add", "collection_remove"];

    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write);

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
        if (c.In.Action is "collection_add" or "collection_remove") return await CollectionsLogic.ChangeMembersAsync(c.Tx, time, c.UserId, c.In.CollectionId!.Value, ids, c.In.Action == "collection_remove", c.Ct);
        try { return await BookingOrder.BulkAsync(c.Tx, time, c.UserId, ids, c.In.Action!, c.In.CategoryId, c.Ct); }
        catch (Npgsql.PostgresException e) when (e.SqlState == Npgsql.PostgresErrorCodes.ForeignKeyViolation) { return Error.NotFound(); }
    }
}
