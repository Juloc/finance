using Base.Core;
using Base.Service;
using Finance.Accounts;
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
public sealed record BulkChange(Guid[]? Ids, string? Action, Guid? CategoryId, Guid? CollectionId, string? Note);

/// <summary>Everything the page of one booking shows: the row, its split lines, the other leg of a transfer, the booking a refund refunds and the refunds of this one, the contract it pays and the budgets it counts toward.</summary>
public sealed record BookingView(
    BookingDto Booking, IReadOnlyList<StoredLine> Lines, LinkedBooking? TransferPartner, LinkedBooking? RefundOf, IReadOnlyList<LinkedBooking> Refunds, ContractName? Contract, IReadOnlyList<BudgetHit> Budgets, string? Shared);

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
public sealed class CreateBooking(SharedWrites writes, SharedAnswers answers, TimeProvider time) : StoreWrite<BookingRequest, BookingDto>
{
    protected override Error? Validate(BookingRequest input) => input.Check(DateOnly.FromDateTime(time.GetLocalNow().DateTime), out _, out _, out _, out _);

    protected override async ValueTask<Result<BookingDto>> Write(Call<BookingRequest> c)
    {
        c.In.Check(DateOnly.FromDateTime(time.GetLocalNow().DateTime), out var money, out var counterparty, out var purpose, out var note);
        var made = await writes.BookAsync(c.UserId, c.In.AccountId!.Value, c.In.Day!.Value, money!, counterparty, purpose, note, c.Ct);
        if (!made.Ok) return made.Error!;
        return await answers.BookingAsync(c.UserId, made.Value.Value.Id, c.Ct) is { } booking ? booking : Error.NotFound();
    }
}

/// <summary>The note and the ignore mark of any booking of the person's own. A sync or an import never writes these.</summary>
public sealed class UpdateBooking(BookingStore bookings) : StoreWrite<BookingChange, BookingDto>
{
    protected override Error? Validate(BookingChange input) { var v = new Validator(); v.OptionalText("note", input.Note, BookingLimits.Note, multiline: true); return v.Error; }

    protected override async ValueTask<Result<BookingDto>> Write(Call<BookingChange> c)
    {
        var updated = await bookings.UpdateAsync(c.UserId, c.In.Id, c.In.Note?.Trim() ?? "", c.In.IsIgnored ?? false, c.Ct);
        return updated.Ok ? BookingDto.Of(updated.Value) : updated.Error!;
    }
}

/// <summary>Deletes a booking made by hand, or a pending row the bank no longer reports; any other is ignored instead (the next import would only bring it back).</summary>
public sealed class DeleteBooking(BookingStore bookings) : StoreWrite<ById, None>
{
    protected override async ValueTask<Result<None>> Write(Call<ById> c)
    {
        var done = await bookings.DeleteAsync(c.UserId, c.In.Id, c.Ct);
        return done.Ok ? new None() : done.Error!;
    }
}

/// <summary>What the page of a booking needs beyond the list: split lines, the other leg of its transfer, the booking it refunds, the refunds of it, the contract and the budgets. A booking of a shared account: the row and its lines as the shared views carry them, and nothing that points into the owner's other rows.</summary>
[GuestMay(SharedAction.Read)]
public sealed class ReadBooking(BookingStore bookings, SplitStore splits, ContractStore contracts, BudgetStore budgets, SharedReadStore shared) : StoreRead<ById, BookingView>
{
    protected override async ValueTask<Result<BookingView>> Run(Call<ById> c)
    {
        if (await bookings.FindAsync(c.UserId, c.In.Id, c.Ct) is not { } booking)
        {
            if (await shared.BookingAsync(c.UserId, c.In.Id, c.Ct) is not { } seen) return Error.NotFound();
            return new BookingView(seen.Booking, seen.Lines, null, null, [], null, [], seen.Mode);
        }
        var (partner, refundOf, refunds) = await bookings.RelatedAsync(c.UserId, booking, c.Ct);
        var contract = await contracts.LinkOfAsync(c.UserId, booking.ContractId, c.Ct);
        return new BookingView(BookingDto.Of(booking), await splits.LinesAsync(c.UserId, c.In.Id, c.Ct), partner, refundOf, refunds,
            contract is { Contract: { } id } ? new ContractName(id, contract.Value.Name) : null, await budgets.CountsTowardAsync(c.UserId, c.In.Id, c.Ct), null);
    }
}

[GuestMay(SharedAction.Split)]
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
public sealed class SetBookingCategory(SharedWrites writes, SharedAnswers answers) : StoreWrite<CategoryChange, CategorySet>
{
    protected override async ValueTask<Result<CategorySet>> Write(Call<CategoryChange> c)
    {
        var set = await writes.CategoriseAsync(c.UserId, c.In.Id, c.In.CategoryId, c.In.Learn ?? false, c.In.UpdatedAt, c.Ct);
        if (!set.Ok) return set.Error!;
        return await answers.BookingAsync(c.UserId, c.In.Id, c.Ct) is { } booking ? new CategorySet(booking, set.Value.Value.Learned, set.Value.Value.Changed) : Error.NotFound();
    }
}

public sealed class SetBookingCollections(CollectionStore collections) : StoreWrite<CollectionsChange, None>
{
    protected override Error? Validate(CollectionsChange input)
    {
        var v = new Validator();
        if (input.Ids is not { } ids || ids.Length > 100) v.Fail("ids", input.Ids is null ? Validator.Required : Validator.OutOfRange);
        return v.Error;
    }

    protected override async ValueTask<Result<None>> Write(Call<CollectionsChange> c)
    {
        var done = await collections.SetForBookingAsync(c.UserId, c.In.Id, [.. c.In.Ids!.Distinct()], c.Ct);
        return done.Ok ? new None() : done.Error!;
    }
}

public sealed class MarkTransfer(TransferService transfers) : StoreWrite<TransferChange, None>
{
    protected override async ValueTask<Result<None>> Write(Call<TransferChange> c)
    {
        var done = await transfers.MarkAsync(c.UserId, c.In.Id, c.In.Mark ?? true, c.In.TargetAccountId, c.Ct);
        return done.Ok ? new None() : done.Error!;
    }
}

public sealed class SetRefundOf(RefundStore refunds) : StoreWrite<RefundChange, None>
{
    protected override async ValueTask<Result<None>> Write(Call<RefundChange> c)
    {
        var done = await refunds.LinkAsync(c.UserId, c.In.Id, c.In.OriginalId, c.Ct);
        return done.Ok ? new None() : done.Error!;
    }
}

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
public sealed class DismissRefundCandidate(RefundStore refunds) : StoreWrite<RefundChange, None>
{
    protected override Error? Validate(RefundChange input) { var v = new Validator(); if (input.OriginalId is null) v.Fail("originalId", Validator.Required); return v.Error; }

    protected override async ValueTask<Result<None>> Write(Call<RefundChange> c)
    {
        var done = await refunds.DismissAsync(c.UserId, c.In.Id, c.In.OriginalId!.Value, c.Ct);
        return done.Ok ? new None() : done.Error!;
    }
}

/// <summary>
/// The chosen rows of Buchungen, all at once: a category (the person's own, or none), confirm the guessed category, ignore, take the mark off, add to or take out of a collection, a note, delete. Several of the rows may not be
/// the person's: they are counted, never named (DATA-03).
/// </summary>
public sealed class BulkBookings(BookingCategories assign, CollectionStore collections, BookingStore bookings) : StoreWrite<BulkChange, BulkOutcome>
{
    public static readonly string[] Actions = [.. BookingCategories.BulkActions, "note", "delete"];

    protected override Error? Validate(BulkChange input)
    {
        var v = new Validator();
        v.OneOf("action", input.Action, Actions);
        if (input.Ids is not { Length: > 0 and <= BookingCategories.MaxBulk }) v.Fail("ids", input.Ids is { Length: 0 } or null ? Validator.Required : Validator.OutOfRange);
        if (input.Action is "collection_add" or "collection_remove" && input.CollectionId is null) v.Fail("collectionId", Validator.Required);
        if (input.Action == "note") v.OptionalText("note", input.Note, BookingLimits.Note, multiline: true);
        return v.Error;
    }

    protected override async ValueTask<Result<BulkOutcome>> Write(Call<BulkChange> c)
    {
        var ids = c.In.Ids!.Distinct().ToArray();
        switch (c.In.Action)
        {
            case "collection_add" or "collection_remove":
                return await collections.ChangeMembersAsync(c.UserId, c.In.CollectionId!.Value, ids, c.In.Action == "collection_remove", c.Ct);
            case "note":
            {
                int changed = 0, other = 0;
                foreach (var id in ids)
                    if (await bookings.FindAsync(c.UserId, id, c.Ct) is { } b) { if ((await bookings.UpdateAsync(c.UserId, id, c.In.Note?.Trim() ?? "", b.IsIgnored, c.Ct)).Ok) changed++; } else other++;
                return new BulkOutcome(changed, ids.Length - changed - other, other);
            }
            case "delete":
            {
                int changed = 0, kept = 0, other = 0;
                foreach (var id in ids)
                {
                    var done = await bookings.DeleteAsync(c.UserId, id, c.Ct);
                    if (done.Ok) changed++; else if (done.Error!.Kind == ErrorKind.NotFound) other++; else kept++;
                }
                return new BulkOutcome(changed, kept, other);
            }
            default:
                try { return await assign.BulkAsync(c.UserId, ids, c.In.Action!, c.In.CategoryId, c.Ct); }
                catch (Npgsql.PostgresException e) when (e.SqlState == Npgsql.PostgresErrorCodes.ForeignKeyViolation) { return Error.NotFound(); }
        }
    }
}
