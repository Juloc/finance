using Base.Core;
using Base.Service;
using Base.Web.Settings;
using Finance.Accounts;
using Finance.Analysis;
using Finance.Start;

namespace Finance.Services;

/// <summary>A choice that is only being looked at (the window of a chart) is worked out beside those of the kept charts.</summary>
public sealed record OwnChartsAsk(OwnCard? Look = null);

/// <summary>The person's charts in their order and what they are drawn from; <see cref="Sources"/> is null when there is nothing to draw.</summary>
public sealed record OwnChartsView(IReadOnlyList<OwnChart> Charts, OwnSources? Sources);

/// <summary>The person's own charts with the figures of all of them, each source read once (the person's own rows only, as on Start).</summary>
[NoTool("the figures of a page; they are the owning services' own")]
public sealed class ReadOwnCharts(StartService start, SettingRules rules) : StoreRead<OwnChartsAsk, OwnChartsView>
{
    protected override async ValueTask<Result<OwnChartsView>> Run(Call<OwnChartsAsk> c)
    {
        var charts = OwnCharts.Read((await c.Sql.PersonAsync(rules, c.UserId, c.Ct)).GetValueOrDefault(OwnCharts.Key)).Charts;
        var choices = charts.Select(x => OwnCard.Parse(x.Settings)!).ToList();
        if (c.In.Look is { } look) choices.Add(look);
        return new OwnChartsView(charts, choices.Count == 0 ? null : await start.SourcesAsync(c.UserId, choices, c.Ct));
    }
}

/// <summary>
/// One change of the own charts: <see cref="Do"/> is <c>put</c> (a chart of the <see cref="Title"/> and <see cref="Settings"/> in place of <see cref="Id"/>, or added without one), <c>remove</c>, <c>up</c>, <c>down</c> (the chart <see cref="Id"/>)
/// or <c>restore</c> (the one removed last).
/// </summary>
public sealed record OwnChartsEdit(string? Do, string? Id = null, string? Title = null, Dictionary<string, string>? Settings = null);

/// <summary>The charts after the change; <see cref="Id"/> is the one a <c>put</c> made or changed.</summary>
public sealed record OwnChartsEdited(IReadOnlyList<OwnChart> Charts, string? Id = null);

/// <summary>Changes the person's own charts under the person's lock, so two changes at once do not lose one. A chart that is not in the person's list does not exist.</summary>
[NoTool("a page of the person's own charts; Start's cards have edit_start_layout")]
public sealed class EditOwnCharts : Service<OwnChartsEdit, OwnChartsEdited>
{
    private static readonly string[] Actions = ["put", "remove", "up", "down", "restore"];

    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override Error? Validate(OwnChartsEdit input) => input.Do is { } what && Actions.Contains(what) ? null : OwnCharts.Invalid("do");

    protected override async ValueTask<Result<OwnChartsEdited>> Run(Call<OwnChartsEdit> c)
    {
        var edit = c.In;
        await c.Tx.ExecAsync(PersonLock.Sql, c.Ct, c.UserId);
        var stored = (await c.Tx.QueryAsync("select value::text from user_settings where user_id = $1 and key = $2", r => r.GetString(0), c.Ct, c.UserId, OwnCharts.Key)).FirstOrDefault();
        var charts = OwnCharts.Read(stored);
        var old = edit.Id is null ? null : charts.Find(edit.Id);
        if (old is null && (edit.Id is not null && edit.Do != "restore" || edit.Id is null && edit.Do is "remove" or "up" or "down")) return Error.NotFound();
        string? put = null;
        OwnCharts next;
        switch (edit.Do)
        {
            case "put":
                var chart = new OwnChart(old?.Id ?? Guid.CreateVersion7().ToString("N"), string.IsNullOrWhiteSpace(edit.Title) ? null : edit.Title.Trim(), edit.Settings ?? []);
                if (OwnCharts.Why(chart) is { } bad) return OwnCharts.Invalid(bad);
                var choice = OwnCard.Parse(chart.Settings)!;
                if (!await OwnParts.OwnedAsync(c.Tx, c.UserId, choice, c.Ct, old is null ? [] : OwnCard.Parse(old.Settings)!.Ids)) return OwnCharts.Invalid("settings.ids");
                if (charts.Put(chart with { Settings = choice.Settings() }) is not { } made) return OwnCharts.Invalid("charts");
                (next, put) = (made, chart.Id);
                break;
            case "remove": next = charts.Remove(old!.Id); break;
            case "up": next = charts.Move(old!.Id, -1); break;
            case "down": next = charts.Move(old!.Id, 1); break;
            default: next = charts.Restore(); break;
        }
        await c.Tx.ExecAsync("insert into user_settings (user_id, key, value) values ($1, $2, $3::text::jsonb) on conflict (user_id, key) do update set value = excluded.value, updated_at = now()", c.Ct, c.UserId, OwnCharts.Key, next.Write());
        return new OwnChartsEdited(next.Charts, put);
    }
}
