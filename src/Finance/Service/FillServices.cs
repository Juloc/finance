using Base.Core;
using Base.Service;
using Finance.Categories;

namespace Finance.Services;

/// <summary>The notice of the one open fill, or none (<see cref="Notice"/> null).</summary>
public sealed record FillNoticeView(FillNotice? Notice);

/// <summary>A fill by its id (the id of <see cref="FillNotice.RunId"/>).</summary>
public sealed record FillRef(Guid? Id);

/// <summary>What the notice on Start and Buchungen says: how many bookings the last fill categorised, while the person has not hidden or taken it back.</summary>
[NoTool("feeds the notice of Start and Buchungen; the person's own view of what the app did for them")]
public sealed class ReadFillNotice(CategoryFillStore store) : StoreRead<None, FillNoticeView>
{
    protected override async ValueTask<Result<FillNoticeView>> Run(Call<None> c) => new FillNoticeView(await store.NoticeAsync(c.UserId, c.Ct));
}

/// <summary>"Ansehen": the bookings of a fill with what it gave them, newest first (at most 500).</summary>
[NoTool("feeds the list behind the notice of Start and Buchungen")]
public sealed class ReadFillList(CategoryFillStore store) : StoreRead<FillRef, FillList>
{
    protected override Error? Validate(FillRef input) => input.Id is null ? Error.NotFound() : null;

    protected override async ValueTask<Result<FillList>> Run(Call<FillRef> c) =>
        await store.ListAsync(c.UserId, c.In.Id!.Value, c.Ct) is { } list ? list : Error.NotFound();
}

/// <summary>"Rückgängig": the bookings of the open fill that are still as it left them go back to no category; the answer is how many.</summary>
[NoTool("the person takes back what the app did for them on the page; an undo is not a tool's to ask")]
public sealed class UndoFill(CategoryFillStore store) : StoreWrite<FillRef, FillUndone>
{
    protected override Error? Validate(FillRef input) => input.Id is null ? Error.NotFound() : null;

    protected override async ValueTask<Result<FillUndone>> Write(Call<FillRef> c)
    {
        var done = await store.UndoAsync(c.UserId, c.In.Id!.Value, c.Ct);
        return done.Ok ? new FillUndone(done.Value) : done.Error!;
    }
}

public sealed record FillUndone(long Count);

/// <summary>"Ausblenden": the notice goes; what the fill did stays.</summary>
[Tool]
public sealed class DismissFill(TimeProvider time) : Service<FillRef, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override Error? Validate(FillRef input) => input.Id is null ? Error.NotFound() : null;

    protected override async ValueTask<Result<None>> Run(Call<FillRef> c)
    {
        var closed = await c.Tx.ExecAsync("update category_fills set closed_at = $3, closed_by = 'dismissed' where user_id = $1 and id = $2 and closed_at is null", c.Ct, c.UserId, c.In.Id!.Value, time.GetUtcNow());
        if (closed != 1) return Error.NotFound();
        return new None();
    }
}
