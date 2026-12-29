using System.Globalization;
using Base.Core;
using Base.Ui;
using Base.Web;
using Finance.Services;
using Finance.Start;

namespace Finance.Pages;

/// <summary>
/// What the window that puts a card together posted (<see cref="StartWindow"/>), read the same way for a card of Start and a chart of Analyse › Eigene: the choice, what its source answers to it and what of it holds.
/// </summary>
/// <param name="Ids">The parts as they were ticked, a whole group as the group; empty when the list belonged to another source.</param>
internal sealed record OwnPosted(OwnPick Pick, OwnLook Look, OwnShape Shape, IReadOnlyList<string> Ids)
{
    /// <summary>The chosen parts the source does not have. One that was on the card before is gone and left out; any other was never the person's and is refused.</summary>
    public IReadOnlyList<string> Unknown => Look.Data is { } data ? [.. Ids.Where(x => data.Parts.All(p => p.Id != x))] : [];

    /// <summary>The choice can be kept: the source was worked out and something of it is chosen.</summary>
    public bool Holds => Look.Data is not null && !Shape.Nothing && !Shape.TooMany;

    public static async Task<Result<OwnPosted>> Read(PageContext c, FormData form, ReadOwnCard preview)
    {
        var what = OwnCard.Goes.Any(g => g.What == form.Get("what")) ? form.Get("what") : OwnCard.Worth;
        // the list of the parts belongs to what it was made for: after another "Was" everything is chosen
        IReadOnlyList<string>? ids = form.Get("for") == what ? form.GetAll("ids") : null;
        var months = int.TryParse(form.Get("months"), NumberStyles.None, CultureInfo.InvariantCulture, out var m) && OwnCard.Spans.Contains(m) ? m : 12;
        var colour = form.Get("colour") is [var digit] && char.IsAsciiDigit(digit) ? digit - '0' : (int?)null;
        var title = form.Get("title").Trim();
        var pick = new OwnPick(what, form.Get("how"), form.Get("split") == "apart", ids, months, OwnCard.Comparisons.Contains(form.Get("compare")) ? form.Get("compare") : "none", form.Get("target").Trim(), colour,
            title.Length > OwnCard.MaxName ? title[..OwnCard.MaxName] : title);
        var found = await c.Run(preview, pick.Look(ids ?? []));
        if (!found.Ok) return found.Error!;
        if (ids is not null && found.Value.Data is { } got) pick = pick with { Ids = OwnPick.Gather(ids, got) };
        return new OwnPosted(pick, found.Value, pick.Shape(found.Value.Data ?? OwnData.None(what)), ids ?? []);
    }
}
