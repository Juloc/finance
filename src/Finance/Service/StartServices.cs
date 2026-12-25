using Base.Core;
using Base.Service;
using Base.Web.Settings;
using Finance.Accounts;
using Finance.Categories;
using Finance.Start;

namespace Finance.Services;

/// <summary>The start page as one read: what <see cref="StartService"/> works out (the figures, the hints and the person's cards). This only hands it to the page.</summary>
[NoTool("feeds the start page; the figures are the owning services' own")]
public sealed class ReadStart(StartService start) : StoreRead<None, StartAnswer>
{
    protected override async ValueTask<Result<StartAnswer>> Run(Call<None> c) => await start.AnswerAsync(c.UserId, c.Ct);
}

/// <summary>
/// One change of the board: <see cref="Do"/> is <c>order</c> (the ids in <see cref="Order"/> come first), <c>width</c> and <c>remove</c> (the card <see cref="Id"/>), <c>add</c> (a <see cref="Kind"/>), <c>set</c> (the <see cref="Title"/>,
/// "" for the name of the kind, and the <see cref="Settings"/> of the card <see cref="Id"/>; the kind <c>own</c> takes both with <c>add</c>, see <see cref="OwnCard"/>), <c>reset</c> (the default), <c>undo</c> (what the last reset replaced) or <c>show</c> (nothing). <see cref="Device"/> is <c>pc</c> (also when left out) or <c>phone</c>.
/// </summary>
public sealed record StartLayoutEdit(string? Do, string? Device = null, string? Id = null, string? Kind = null, string? Title = null, int? Width = null, Dictionary<string, string>? Settings = null, string[]? Order = null);

/// <summary>The person's cards on the computer and on the phone, in their order.</summary>
public sealed record StartLayoutView(IReadOnlyList<BoardItem> Pc, IReadOnlyList<BoardItem> Phone);

/// <summary>
/// "Anpassen" (ARCHITECTURE 16.11): changes the person's own board in one transaction under the person's lock, so two changes at once do not lose one, and answers with the board as it then is. What is stored passes
/// <see cref="BoardLayout.Check"/>. A card that is not on the person's own board does not exist: another person's board is never read or written (the statements name the person, DATA-03). The old setting <c>start.layout</c> is read for a
/// person who has no board yet and never written.
/// </summary>
[Tool]
public sealed class EditStartLayout : Service<StartLayoutEdit, StartLayoutView>
{
    private static readonly string[] Actions = ["order", "width", "remove", "add", "set", "reset", "undo", "show"];

    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override Error? Validate(StartLayoutEdit input) =>
        input.Do is not { } what || !Actions.Contains(what) ? BoardLayout.Invalid("do") : input.Device is null or "pc" or "phone" ? null : BoardLayout.Invalid("device");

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
        switch (edit.Do)
        {
            case "width" or "remove" or "set" when card is null: return Error.NotFound();
            case "order":
                if (edit.Order is not { Length: > 0 } order) return BoardLayout.Invalid("order");
                changed = board.Order(phone, order);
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
                changed = added;
                break;
            case "set":
                // an own card's settings are one choice: given ones replace all of it
                var settings = card!.Kind == OwnCard.Kind && edit.Settings is { Count: > 0 } ? [] : new Dictionary<string, string>(card.Settings);
                foreach (var (key, value) in edit.Settings ?? []) settings[key] = value;
                var next = card with { Title = edit.Title is null ? card.Title : edit.Title.Trim().Length == 0 ? null : edit.Title.Trim(), Settings = settings };
                if (BoardLayout.Why(next, phone) is { } bad) return BoardLayout.Invalid(bad);
                changed = board.Set(card.Id, next.Title, next.Settings);
                break;
            case "reset": changed = board.Reset(phone); break;
            default: changed = board.Undo(); break;
        }
        await c.Tx.ExecAsync("insert into user_settings (user_id, key, value) values ($1, $2, $3::text::jsonb) on conflict (user_id, key) do update set value = excluded.value, updated_at = now()", c.Ct, c.UserId, BoardLayout.Key, changed.Write());
        return new StartLayoutView(changed.Pc, changed.Phone);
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
