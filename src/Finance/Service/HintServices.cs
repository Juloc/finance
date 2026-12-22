using Base.Core;
using Base.Service;
using Finance.Hints;

namespace Finance.Services;

/// <summary>Which page of the hints: the rows after a cursor (the "next" of the page before), at most <see cref="Limit"/>.</summary>
public sealed record HintsQuery(int? Limit = null, string? Cursor = null);

/// <summary>One page of the hints, the most important first; <see cref="Incomplete"/> says a family of hints could not be worked out (the list is then not a whole one).</summary>
public sealed record HintsPage(IReadOnlyList<Hint> Items, string? Next, bool Incomplete);

/// <summary>The key of the hint to hide, as <see cref="Hint.Key"/> gave it.</summary>
public sealed record HintDismiss(string? Key);

/// <summary>
/// What needs the person's attention (a bank that wants them, a budget that is near or over, a contract to cancel in time, the forecast, spending that rose, data to check, the tax year), computed when asked from what is stored,
/// the most important first, a page at a time. The hints the person hid are left out until their day has passed. Nothing here takes the id of a thing: the key of a hint is its own.
/// </summary>
// stopgap (move to base 1.0): HintService opens its own connections (0.x stores); the reads move onto the request's connection in M7
[Tool]
public sealed class ReadHints(HintService hints) : StoreRead<HintsQuery, HintsPage>
{
    protected override async ValueTask<Result<HintsPage>> Run(Call<HintsQuery> c)
    {
        var list = await hints.AllAsync(c.UserId, c.Ct);
        var all = list.Items;
        var page = PageRequest.From(c.In.Limit, c.In.Cursor);
        if (Cursor.TryDecode(page.Cursor, 2, out var parts) && int.TryParse(parts[0], out var rank)) all = [.. all.Where(h => h.Rank > rank || h.Rank == rank && string.CompareOrdinal(h.Key, parts[1]) > 0)];
        var shown = Page<Hint>.From(all.Take(page.Limit + 1).ToList(), page.Limit, h => Cursor.Encode(h.Rank.ToString(), h.Key));
        return new HintsPage(shown.Items, shown.Next, list.Incomplete);
    }
}

/// <summary>Hides one hint for 30 days (the key names the specific thing, so the next period's hint is a new one). Hiding it again only moves the day; at most 500 hints are hidden at a time.</summary>
[NoTool("a StoreWrite wrapper is never a tool (AI-1); it needs a Service over the request transaction first")]
public sealed class DismissHint(HintStore store, TimeProvider time) : StoreWrite<HintDismiss, None>
{
    protected override Error? Validate(HintDismiss input)
    {
        var v = new Validator();
        v.Text("key", input.Key, 200);
        return v.Error;
    }

    protected override async ValueTask<Result<None>> Write(Call<HintDismiss> c)
    {
        var done = await store.DismissAsync(c.UserId, c.In.Key!.Trim(), DateOnly.FromDateTime(time.GetLocalNow().DateTime), c.Ct);
        return done.Ok ? new None() : done.Error!;
    }
}
