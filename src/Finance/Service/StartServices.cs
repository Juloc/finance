using Base.Core;
using Base.Service;
using Base.Web.Settings;
using Finance.Accounts;
using Finance.Categories;
using Finance.Start;

namespace Finance.Services;

/// <summary>What the start page shows: the figures (<see cref="Answer"/>) and the widgets the person chose for them, in order (<see cref="Layout"/>; <see cref="Custom"/> false: nobody changed it, it is the default).</summary>
public sealed record StartScreen(StartAnswer Answer, IReadOnlyList<StartWidget> Layout, bool Custom, Finance.Categories.FillNotice? Fill = null);

/// <summary>
/// The start page as one read: what <see cref="StartService"/> works out (the five tiles and the hints), unchanged. Every figure is the answer of the function that owns it; this only hands it to the page. The one thing it adds is the
/// name of the category a "spending" hint is about (the hint holds its id), so the sentence can be written.
/// </summary>
// stopgap (move to base 1.0): StartService opens its own connections (0.x stores); the reads move onto the request's connection in M7
[NoTool("feeds the start page; the figures are the owning services' own")]
public sealed class ReadStart(StartService start, CategoryStore categories, SettingsStore settings, CategoryFillStore fill) : StoreRead<None, StartScreen>
{
    protected override async ValueTask<Result<StartScreen>> Run(Call<None> c)
    {
        var stored = (await settings.GetAllAsync(c.UserId, c.Ct)).TryGetValue(StartLayout.Key, out var json) ? json : null;
        var layout = StartLayout.Read(stored);
        var answer = await start.AnswerAsync(c.UserId, c.Ct);
        var notice = await fill.NoticeAsync(c.UserId, c.Ct);
        if (!answer.Hints.Items.Any(h => h.Args.ContainsKey("categoryId"))) return new StartScreen(answer, layout, stored is not null, notice);
        var names = (await categories.ListAsync(c.UserId, c.Ct)).ToDictionary(x => x.Id.ToString(), x => x.Name);
        var items = answer.Hints.Items.Select(h => h.Args.TryGetValue("categoryId", out var id) && names.TryGetValue(id, out var name)
            ? h with { Args = new Dictionary<string, string>(h.Args) { ["category"] = name } } : h).ToList();
        return new StartScreen(answer with { Hints = answer.Hints with { Items = items } }, layout, stored is not null, notice);
    }
}

/// <summary>One change of the layout: <c>up</c>, <c>down</c> and <c>remove</c> name a widget by <see cref="Id"/>; <c>add</c> a <see cref="Kind"/> of the catalogue; <c>set</c> the <see cref="Title"/> ("" for the name of its kind), the <see cref="Width"/> and the <see cref="Settings"/> of a widget; <c>order</c> every id in a new <see cref="Order"/>; <c>reset</c> the default.</summary>
public sealed record StartLayoutEdit(string? Do, string? Id = null, string? Kind = null, string? Title = null, int? Width = null, Dictionary<string, string>? Settings = null, string[]? Order = null);

/// <summary>
/// "Anpassen" (ARCHITECTURE 16.11): changes the person's own layout of the start page in one transaction under the person's lock, so two changes at once do not lose one. What is stored passes <see cref="StartLayout"/> or is refused as
/// <c>start.layout_invalid</c> naming the field. A widget that is not the person's own layout does not exist: another person's layout is never read or written (the statements name the person, DATA-03).
/// </summary>
[NoTool("the person arranges their own page")]
public sealed class EditStartLayout : Service<StartLayoutEdit, None>
{
    private static readonly string[] Actions = ["up", "down", "remove", "add", "set", "order", "reset"];

    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write);

    protected override Error? Validate(StartLayoutEdit input) => input.Do is { } what && Actions.Contains(what) ? null : StartLayout.Invalid("do");

    protected override async ValueTask<Result<None>> Run(Call<StartLayoutEdit> c)
    {
        var edit = c.In;
        await c.Tx.ExecAsync(PersonLock.Sql, c.Ct, c.UserId);
        if (edit.Do == "reset")
        {
            await c.Tx.ExecAsync("delete from user_settings where user_id = $1 and key = $2", c.Ct, c.UserId, StartLayout.Key);
            return new None();
        }
        var stored = (await c.Tx.QueryAsync("select value::text from user_settings where user_id = $1 and key = $2", r => r.GetString(0), c.Ct, c.UserId, StartLayout.Key)).FirstOrDefault();
        var list = StartLayout.Read(stored).ToList();
        var at = list.FindIndex(w => w.Id == edit.Id);
        switch (edit.Do)
        {
            case "up" or "down" or "remove" or "set" when at < 0: return Error.NotFound();
            case "up": if (at > 0) (list[at - 1], list[at]) = (list[at], list[at - 1]); break;
            case "down": if (at < list.Count - 1) (list[at + 1], list[at]) = (list[at], list[at + 1]); break;
            case "remove": list.RemoveAt(at); break;
            case "add":
                if (StartLayout.Find(edit.Kind) is not { } kind) return StartLayout.Invalid("kind");
                if (list.Count >= StartLayout.MaxWidgets) return StartLayout.Invalid("widgets");
                list.Add(StartLayout.Make(kind, StartLayout.NewId(list)));
                break;
            case "set":
                var w = list[at];
                var settings = edit.Settings is null ? w.Settings : new Dictionary<string, string>(w.Settings).Merge(edit.Settings);
                var changed = w with { Title = edit.Title is null ? w.Title : edit.Title.Trim().Length == 0 ? null : edit.Title.Trim(), Width = edit.Width ?? w.Width, Settings = settings };
                if (StartLayout.Why(changed, [.. list.Where(x => x.Id != w.Id)]) is { } bad) return StartLayout.Invalid(bad);
                list[at] = changed;
                break;
            case "order":
                if (edit.Order is not { } order || order.Length != list.Count || order.Distinct().Count() != order.Length || list.Any(x => !order.Contains(x.Id))) return StartLayout.Invalid("order");
                list = [.. order.Select(id => list.First(x => x.Id == id))];
                break;
        }
        await c.Tx.ExecAsync("insert into user_settings (user_id, key, value) values ($1, $2, $3::text::jsonb) on conflict (user_id, key) do update set value = excluded.value, updated_at = now()", c.Ct, c.UserId, StartLayout.Key, StartLayout.Write(list));
        return new None();
    }
}

internal static class SettingsMerge
{
    /// <summary>The settings of a widget with the given ones put over them.</summary>
    public static Dictionary<string, string> Merge(this Dictionary<string, string> into, Dictionary<string, string> over)
    {
        foreach (var (k, v) in over) into[k] = v;
        return into;
    }
}

/// <summary>The person's widgets in order.</summary>
public sealed record StartLayoutView(IReadOnlyList<StartWidget> Widgets);

/// <summary>The person's widgets in order (the default when nothing is stored): the small read of the pages that arrange them, without the figures of the start page.</summary>
[NoTool("feeds the pages that arrange the start page")]
public sealed class ReadStartLayout(SettingRules rules) : Service<None, StartLayoutView>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read);

    protected override async ValueTask<Result<StartLayoutView>> Run(Call<None> c)
    {
        var stored = await c.Sql.PersonAsync(rules, c.UserId, c.Ct);
        return new StartLayoutView(StartLayout.Read(stored.GetValueOrDefault(StartLayout.Key)));
    }
}
