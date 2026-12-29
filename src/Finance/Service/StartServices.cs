using Base.Core;
using Base.Service;
using Base.Web.Settings;
using Finance.Accounts;
using Finance.Categories;
using Finance.Start;

namespace Finance.Services;

/// <summary>The start page as one read: what <see cref="StartService"/> works out (the figures, the hints and the person's cards). This only hands it to the page.</summary>
[NoTool("feeds the start page; the figures are the owning services' own")]
public sealed class ReadStart(StartService start) : StoreRead<StartAsk, StartAnswer>
{
    protected override async ValueTask<Result<StartAnswer>> Run(Call<StartAsk> c) => await start.AnswerAsync(c.UserId, c.Ct, c.In.Look is { } look ? [look] : null, every: c.In.Every);
}

/// <summary><see cref="Look"/> is a choice the window that puts a card together is looking at: its source is worked out beside those of the person's cards.</summary>
public sealed record StartAsk(OwnCard? Look = null, bool Every = false);

/// <summary>The preview of that window: only what one choice needs.</summary>
[NoTool("the preview of a window; its figures are the owning services' own")]
public sealed class ReadOwnCard(StartService start) : StoreRead<OwnCard, OwnLook>
{
    protected override async ValueTask<Result<OwnLook>> Run(Call<OwnCard> c) => await start.OwnAsync(c.UserId, c.In, c.Ct);
}

/// <summary>The parts an own card or chart names are the person's own: what it did not name before must be theirs now (the statements name the person, DATA-03).</summary>
internal static class OwnParts
{
    public static async Task<bool> OwnedAsync(Base.Data.SqlTx tx, Guid userId, OwnCard choice, CancellationToken ct, IReadOnlyList<string> before)
    {
        var table = choice.What switch
        {
            OwnCard.Worth => "(select id, user_id from accounts union all select id, user_id from assets union all select id, user_id from loans) things",
            OwnCard.Accounts => "accounts", OwnCard.Spending or OwnCard.Income or OwnCard.Contracts => "categories", OwnCard.Budgets => "budgets", OwnCard.Goals => "savings_goals", OwnCard.Depot => "securities", _ => null,
        };
        var ids = choice.Ids.Where(x => x != "none" && !before.Contains(x)).Select(x => Guid.TryParse(x, out var g) ? g : (Guid?)null).OfType<Guid>().ToArray();
        if (table is null || ids.Length == 0) return true;
        return (await tx.QueryAsync($"select 1 from {table} where user_id = $1 and id = any($2)", r => r.GetInt32(0), ct, userId, ids)).Count == ids.Length;
    }
}

/// <summary>
/// One change of the board: <see cref="Do"/> is <c>order</c> (the ids in <see cref="Order"/> come first), <c>width</c> and <c>remove</c> (the card <see cref="Id"/>), <c>add</c> (a <see cref="Kind"/>), <c>set</c> (the <see cref="Title"/>,
/// "" for the name of the kind, and the <see cref="Settings"/> of the card <see cref="Id"/>; the kind <c>own</c> takes both with <c>add</c>, see <see cref="OwnCard"/>), <c>put</c> (an own card of those settings in place of the card <see cref="Id"/>, or added; see <see cref="BoardLayout.Put"/>), <c>reset</c> (the default), <c>undo</c> (what the last reset replaced) or <c>show</c> (nothing). <see cref="Device"/> is <c>pc</c> (also when left out) or <c>phone</c>; a <c>put</c> without an <see cref="Id"/> may name <c>both</c> (see <see cref="BoardLayout.PutBoth"/>).
/// </summary>
public sealed record StartLayoutEdit(string? Do, string? Device = null, string? Id = null, string? Kind = null, string? Title = null, int? Width = null, Dictionary<string, string>? Settings = null, string[]? Order = null, int? Row = null, int? Col = null, bool Insert = false, int? Height = null);

/// <summary>The person's cards on the computer and on the phone, in their order.</summary>
public sealed record StartLayoutView(IReadOnlyList<BoardItem> Pc, IReadOnlyList<BoardItem> Phone)
{
    /// <summary>The card a <c>put</c> made or changed.</summary>
    public string? Card { get; init; }
}

/// <summary>
/// "Anpassen" (ARCHITECTURE 16.11): changes the person's own board in one transaction under the person's lock, so two changes at once do not lose one, and answers with the board as it then is. What is stored passes
/// <see cref="BoardLayout.Check"/>. A card that is not on the person's own board does not exist: another person's board is never read or written (the statements name the person, DATA-03). The old setting <c>start.layout</c> is read for a
/// person who has no board yet and never written.
/// </summary>
[Tool]
public sealed class EditStartLayout : Service<StartLayoutEdit, StartLayoutView>
{
    private static readonly string[] Actions = ["order", "place", "width", "remove", "add", "set", "put", "reset", "undo", "show"];

    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override Error? Validate(StartLayoutEdit input) =>
        input.Do is not { } what || !Actions.Contains(what) ? BoardLayout.Invalid("do") : input.Device is null or "pc" or "phone" || input is { Device: "both", Do: "put", Id: null } ? null : BoardLayout.Invalid("device");

    protected override async ValueTask<Result<StartLayoutView>> Run(Call<StartLayoutEdit> c)
    {
        var edit = c.In;
        var phone = edit.Device == "phone";
        await c.Tx.ExecAsync(PersonLock.Sql, c.Ct, c.UserId);
        var stored = (await c.Tx.QueryAsync("select key, value::text from user_settings where user_id = $1 and key = any($2)", r => (Key: r.GetString(0), Value: r.GetString(1)), c.Ct, c.UserId, new[] { BoardLayout.Key, StartLayout.Key }))
            .ToDictionary(x => x.Key, x => x.Value);
        var board = BoardLayout.Read(stored.GetValueOrDefault(BoardLayout.Key), stored.GetValueOrDefault(StartLayout.Key));
        if (edit.Do == "show") return new StartLayoutView(board.Pc, board.Phone);

        var card = board.Of(phone).FirstOrDefault(w => w.Id == edit.Id);
        BoardLayout changed;
        string? put = null;
        // the parts an own card names are the person's own: what was not on the card before must be there now
        if (edit.Do is "add" or "set" or "put" && edit.Settings is { Count: > 0 } given && (edit.Kind == OwnCard.Kind || edit.Do == "put" || card?.Kind == OwnCard.Kind) && OwnCard.Parse(given) is { Ids.Count: > 0 } chosen
            && !await OwnParts.OwnedAsync(c.Tx, c.UserId, chosen, c.Ct, card?.Kind == OwnCard.Kind ? OwnCard.Parse(card.Settings)?.Ids ?? [] : []))
            return BoardLayout.Invalid("settings.ids");
        switch (edit.Do)
        {
            case "place" or "width" or "remove" or "set" when card is null: return Error.NotFound();
            case "order":
                if (edit.Order is not { Length: > 0 } order) return BoardLayout.Invalid("order");
                changed = board.Order(phone, order);
                break;
            case "place":
                if (edit.Row is not >= 0 || edit.Col is not >= 0) return BoardLayout.Invalid("row");
                if (edit.Width is { } wide && (wide < 1 || wide > BoardGrid.Columns(phone))) return BoardLayout.Invalid("width");
                if (edit.Height is { } tall && tall != 0 && tall is < BoardLayout.MinHeight or > BoardLayout.MaxHeight) return BoardLayout.Invalid("height");
                changed = board.Place(phone, card!.Id, edit.Row.Value, edit.Col.Value, edit.Insert, edit.Width, edit.Height);
                break;
            case "width":
                if (edit.Width is not { } width || width < 1 || width > (phone ? 2 : 4)) return BoardLayout.Invalid("width");
                changed = board.Width(phone, card!.Id, width);
                break;
            case "remove": changed = board.Remove(phone, card!.Id); break;
            case "add":
                if (BoardLayout.Find(edit.Kind) is null) return BoardLayout.Invalid("kind");
                if (board.Add(phone, edit.Kind!, string.IsNullOrWhiteSpace(edit.Title) ? null : edit.Title.Trim(), edit.Settings) is not { } added) return BoardLayout.Invalid("cards");
                // an own card is stored only with a choice that holds
                if (edit.Kind == OwnCard.Kind && BoardLayout.Why(added.Of(phone)[^1], phone) is { } wrong) return BoardLayout.Invalid(wrong);
                changed = edit.Row is { } line and >= 0 && edit.Col is { } first and >= 0 ? added.Place(phone, added.Of(phone)[^1].Id, line, first, edit.Insert, edit.Width is { } w && w >= 1 && w <= BoardGrid.Columns(phone) ? w : null) : added;
                put = added.Of(phone)[^1].Id;
                break;
            case "set":
                // an own card's settings are one choice: given ones replace all of it
                var settings = card!.Kind == OwnCard.Kind && edit.Settings is { Count: > 0 } ? [] : new Dictionary<string, string>(card.Settings);
                foreach (var (key, value) in edit.Settings ?? []) settings[key] = value;
                var next = card with { Title = edit.Title is null ? card.Title : edit.Title.Trim().Length == 0 ? null : edit.Title.Trim(), Settings = settings };
                if (BoardLayout.Why(next, phone) is { } bad) return BoardLayout.Invalid(bad);
                changed = board.Set(card.Id, next.Title, next.Settings);
                break;
            case "put":
                if (edit.Id is not null && card is null) return Error.NotFound();
                var choice = edit.Settings ?? [];
                if (OwnCard.Why(choice) is { } no) return BoardLayout.Invalid("settings." + no);
                var name = string.IsNullOrWhiteSpace(edit.Title) ? null : edit.Title.Trim();
                if ((edit.Device == "both" ? board.PutBoth(name, choice) : board.Put(phone, card?.Id, name, choice)) is not { } made) return BoardLayout.Invalid("cards");
                if (BoardLayout.Why(made.Board.Of(phone).First(x => x.Id == made.Id), phone) is { } off) return BoardLayout.Invalid(off);
                (changed, put) = made;
                break;
            case "reset": changed = board.Reset(phone); break;
            default: changed = board.Undo(); break;
        }
        await c.Tx.ExecAsync("insert into user_settings (user_id, key, value) values ($1, $2, $3::text::jsonb) on conflict (user_id, key) do update set value = excluded.value, updated_at = now()", c.Ct, c.UserId, BoardLayout.Key, changed.Write());
        return new StartLayoutView(changed.Pc, changed.Phone) { Card = put };
    }
}

/// <summary>The person's cards (the default when nothing is stored): the small read of the window that changes one, without the figures of the start page.</summary>
[NoTool("edit_start_layout answers with the same cards (do = show)")]
public sealed class ReadStartLayout(SettingRules rules) : Service<None, StartLayoutView>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read);

    protected override async ValueTask<Result<StartLayoutView>> Run(Call<None> c)
    {
        var stored = await c.Sql.PersonAsync(rules, c.UserId, c.Ct);
        var board = BoardLayout.Read(stored.GetValueOrDefault(BoardLayout.Key), stored.GetValueOrDefault(StartLayout.Key));
        return new StartLayoutView(board.Pc, board.Phone);
    }
}
