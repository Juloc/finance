using Base.Core;
using Base.Service;
using Finance.Accounts;
using Finance.Categories;
using Finance.Collections;
using Finance.Rates;

namespace Finance.Services;

public sealed record CollectionsQuery(Guid? Id = null);
public sealed record CollectionInput(string? Name, string? Note, int? Color, string? Icon, DateOnly? StartsOn, DateOnly? EndsOn, string? Status)
{
    private const int MaxName = 100, MaxNote = 2000;

    /// <summary>The fields of the collection this describes, or the error that names every wrong one.</summary>
    public Error? Check(out CollectionFields fields)
    {
        var v = new Validator();
        var name = v.Text("name", Name, MaxName);
        var note = v.OptionalText("note", Note, MaxNote, multiline: true);
        var status = v.OneOf("status", string.IsNullOrEmpty(Status) ? "active" : Status, CollectionLimits.States);
        if (Color is { } c && c is < 0 or > 9) v.Fail("color", Validator.OutOfRange);
        if (!string.IsNullOrEmpty(Icon) && !CategoryDefaults.Symbols.Contains(Icon)) v.Fail("icon", Validator.NotValid);
        if (StartsOn is { } from && EndsOn is { } to && to < from) v.Fail("endsOn", "collection.dates");
        fields = new(name, note, Color, string.IsNullOrEmpty(Icon) ? null : Icon, StartsOn, EndsOn, status);
        return v.Error;
    }
}
public sealed record CollectionUpdate(Guid Id, CollectionInput Fields);
public sealed record MembersChange(Guid Id, Guid[]? Ids, bool Remove)
{
    public Error? Check(out Guid[] ids)
    {
        ids = [.. (Ids ?? []).Distinct()];
        if (ids.Length is > 0 and <= CollectionLimits.MaxMembers) return null;
        var v = new Validator();
        v.Fail("ids", ids.Length == 0 ? Validator.Required : Validator.OutOfRange);
        return v.Error;
    }
}

/// <summary>The collections of the person with their sums per currency, or one of them. One trip.</summary>
[Tool(Main = true)]
public sealed class ReadCollections : AiService<CollectionsQuery, CollectionsRead>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read);

    protected override async ValueTask<Result<CollectionsRead>> RunTool(Call<CollectionsQuery> c)
    {
        var read = await CollectionsLogic.ReadAsync(c.Sql, c.UserId, c.In.Id, c.Ct);
        return c.In.Id is not null && read.Rows.Count == 0 ? Error.NotFound() : read;
    }
}

/// <summary>What a collection's bookings come to in the report currency, every booking at the rate of its own day; a booking with no rate is left out and named, never counted 1:1.</summary>
// stopgap (move to base 1.0): the report currency is read on its own connection (the rates have an Op.Read overload since M6a, RateStore.LoadAsync(SqlScope, ...)); ReportCurrency moves with Start (M7), then this becomes an Op.Read
[NoTool("only feeds the form of a page")]
public sealed class ConvertCollections(RateStore rates, ReportCurrency report) : StoreRead<CollectionsRead, IReadOnlyDictionary<Guid, CollectionConverted>>
{
    protected override async ValueTask<Result<IReadOnlyDictionary<Guid, CollectionConverted>>> RunTool(Call<CollectionsRead> c)
    {
        var rows = c.In.Booked;
        if (rows.Count == 0) return new Dictionary<Guid, CollectionConverted>();
        var currency = await report.ResolveAsync(c.UserId, null, c.Ct);
        var book = await rates.LoadAsync(rows.Select(r => r.Currency).Append(currency), rows.Min(r => r.Day), rows.Max(r => r.Day), c.Ct);
        return rows.GroupBy(r => r.Collection).ToDictionary(g => g.Key, g =>
        {
            Sum outgoing = new(currency), incoming = new(currency);
            foreach (var row in g) (row.Total < 0 ? outgoing : incoming).Add(book.Convert(row.Total, row.Currency, currency, row.Day));
            return new CollectionConverted(TotalDto.From(outgoing.Total()), TotalDto.From(incoming.Total()));
        });
    }
}

[NoTool("the person arranges collections on the page (bulk_order adds bookings to one)")]
public sealed class CreateCollection(TimeProvider time) : Service<CollectionInput, CollectionRow>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write);

    protected override Error? Validate(CollectionInput input) => input.Check(out _);

    protected override async ValueTask<Result<CollectionRow>> Run(Call<CollectionInput> c)
    {
        c.In.Check(out var fields);
        return await CollectionsLogic.CreateAsync(c.Tx, time, c.UserId, fields, c.Ct);
    }
}

[NoTool("the person arranges collections on the page (bulk_order adds bookings to one)")]
public sealed class UpdateCollection(TimeProvider time) : Service<CollectionUpdate, CollectionRow>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write);

    protected override Error? Validate(CollectionUpdate input) => input.Fields.Check(out _);

    protected override async ValueTask<Result<CollectionRow>> Run(Call<CollectionUpdate> c)
    {
        c.In.Fields.Check(out var fields);
        return await CollectionsLogic.UpdateAsync(c.Tx, time, c.UserId, c.In.Id, fields, c.Ct);
    }
}

/// <summary>Deletes the collection; the bookings stay. One that a budget's scope names is refused (<c>collection.in_use</c>).</summary>
[NoTool("deletes data")]
public sealed class DeleteCollection(TimeProvider time) : Service<ById, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { Danger = Danger.Dangerous };

    protected override async ValueTask<Result<None>> Run(Call<ById> c)
    {
        var done = await CollectionsLogic.DeleteAsync(c.Tx, time, c.UserId, c.In.Id, c.Ct);
        return done.Ok ? new None() : done.Error!;
    }
}

/// <summary>Adds bookings to a collection or takes them out (up to 500; those that are not the person's are counted, never named).</summary>
[NoTool("the person arranges collections on the page (bulk_order adds bookings to one)")]
public sealed class ChangeCollectionMembers(TimeProvider time) : Service<MembersChange, BulkOutcome>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write);

    protected override Error? Validate(MembersChange input) => input.Check(out _);

    protected override async ValueTask<Result<BulkOutcome>> Run(Call<MembersChange> c)
    {
        c.In.Check(out var ids);
        return await CollectionsLogic.ChangeMembersAsync(c.Tx, time, c.UserId, c.In.Id, ids, c.In.Remove, c.Ct);
    }
}
