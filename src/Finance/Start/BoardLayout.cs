using System.Text.Json;
using System.Text.Json.Nodes;
using Base.Core;

namespace Finance.Start;

/// <summary>One card of the start page on one device: <see cref="Width"/> is 1 to 4 quarters on a computer and 1 or 2 halves on a phone, <see cref="Title"/> replaces the name of its kind.</summary>
public sealed record BoardItem(string Id, string Kind, int Width, string? Title, IReadOnlyDictionary<string, string> Settings)
{
    /// <summary>Where the card stands (<see cref="BoardGrid"/>): its row and its first column, both from 0. Null only before the board is laid.</summary>
    public int? Row { get; init; }
    public int? Col { get; init; }

    /// <summary>How high the person made the card, in steps of 40 pixels; what does not fit scrolls inside it. Null: as high as what it shows.</summary>
    public int? Height { get; init; }
}

/// <summary>A kind of card: its symbol, whether it is one figure (added narrow) and its choices. The name is the text <c>start.w.{kind}</c>.</summary>
public sealed record BoardKind(string Kind, string Icon, bool Figure, bool Titled, WidgetSetting[] Settings);

/// <summary>What "Zurücksetzen" replaced, so that "Zurück" in its message can bring it back; any other change forgets it.</summary>
public sealed record BoardBefore(bool Phone, IReadOnlyList<BoardItem> Cards, IReadOnlyList<BoardItem>? Other = null);

/// <summary>
/// The start page as a person arranged it (<c>start.board</c>, ARCHITECTURE 16.11): the cards of the computer and those of the phone, each where it was put (<see cref="BoardGrid"/>), at most <see cref="MaxCards"/> each. One place checks it (<see cref="Check"/>):
/// the rule of the setting, the service, the page and a restore use it. A card that stands on both devices has the same id there, and an id is one kind.
/// Nothing stored: the old layout (<see cref="StartLayout.Key"/>) is shown in the new form, or the draft's default; reading writes nothing and the old setting is never changed.
/// </summary>
public sealed record BoardLayout
{
    public BoardLayout(IReadOnlyList<BoardItem> pc, IReadOnlyList<BoardItem> phone) => (Pc, Phone) = (BoardGrid.Lay(pc, BoardGrid.Columns(false)), BoardGrid.Lay(phone, BoardGrid.Columns(true)));

    /// <summary>The cards of the computer and those of the phone, in reading order, each with its place.</summary>
    public IReadOnlyList<BoardItem> Pc { get; }
    public IReadOnlyList<BoardItem> Phone { get; }

    public const string Key = "start.board";
    public const string FreeCard = "free", OwedCard = "owed";
    public const int MaxCards = 24, MaxTitle = 60, MaxId = 32, MinHeight = 3, MaxHeight = 20;

    public BoardBefore? Before { get; init; }

    private static WidgetSetting Rows(string usual, params string[] values) => new("rows", values, usual);

    /// <summary>The kinds in the order "Hinzufügen" offers them.</summary>
    public static readonly IReadOnlyList<BoardKind> Kinds =
    [
        // the two on top: their headings say what they show ("bis zum Gehalt" or "bis zum 15."), so they have no title of their own; a page where one has nothing to show leaves it out
        new(FreeCard, "wallet", false, false, [new("parts", ["closed", "open"], "closed")]),
        new(OwedCard, "card", false, false, []),
        new("worth", "coins", true, true, []),
        new("income", "arrow-down", true, true, []),
        new("spending", "arrow-up", true, true, []),
        new("left", "wallet", true, true, []),
        new("balance", "bank", true, true, []),
        new("important", "bell", false, true, [Rows("5", "3", "5")]),
        new("budgets", "gauge", false, true, [Rows("4", "4", "6", "10")]),
        new("categories", "tag", false, true, [Rows("6", "4", "6", "10")]),
        new("wealth", "coins", false, true, []),
        new("flow", "chart", false, true, []),
        new("sofar", "chart", false, true, []),
        new("upcoming", "clock", false, true, [Rows("5", "3", "5", "7", "10"), new("days", ["7", "30"], "7")]),
        new("recent", "list", false, true, [Rows("5", "5", "8", "10", "15")]),
        new("accounts", "bank", false, true, [Rows("6", "4", "6", "10")]),
        new("goals", "target", false, true, [Rows("5", "3", "5", "10")]),
        new("available", "wallet", false, false, []),
        new("hints", "bell", false, false, [Rows("5", "3", "5", "7", "10")]),
        new("month", "calendar", false, true, []),
        // a card a person put together: its settings are their own (OwnCard), not choices of a list
        new(OwnCard.Kind, "sliders", false, true, []),
    ];

    public static BoardKind? Find(string? kind) => Kinds.FirstOrDefault(k => k.Kind == kind);

    public IReadOnlyList<BoardItem> Of(bool phone) => phone ? Phone : Pc;

    private BoardLayout With(bool phone, IReadOnlyList<BoardItem> cards) => phone ? new(Pc, cards) : new(cards, Phone);

    private static BoardItem Make(string kind, string id, int width) => new(id, kind, width, null, Find(kind)!.Settings.ToDictionary(s => s.Key, s => s.Default));

    /// <summary>A card as it is when it is added.</summary>
    public static BoardItem Fresh(string kind, string id) => Make(kind, id, WidthOf(Find(kind)!));

    private static int WidthOf(BoardKind kind) => kind.Figure ? 1 : 2;

    private static List<BoardItem> Standard(params (string Kind, int Width)[] cards) => [.. cards.Select(c => Make(c.Kind, c.Kind, c.Width))];

    /// <summary>The default of the draft for one device.</summary>
    public static IReadOnlyList<BoardItem> DefaultOf(bool phone) => phone
        ? Standard((FreeCard, 2), (OwedCard, 2), ("worth", 2), ("income", 1), ("spending", 1), ("important", 2), ("budgets", 2), ("wealth", 2))
        : Standard((FreeCard, 4), (OwedCard, 4), ("worth", 1), ("income", 1), ("spending", 1), ("left", 1), ("important", 2), ("flow", 2), ("budgets", 1), ("categories", 1), ("wealth", 2));

    public static BoardLayout Default() => new(DefaultOf(false), DefaultOf(true));

    /// <summary>The stored board; else the old layout in the new form; else the default. A stored text that is not valid is never shown half.</summary>
    public static BoardLayout Read(string? board, string? oldLayout)
    {
        if (board is not null)
        {
            try { using var doc = JsonDocument.Parse(board); if (Check(doc.RootElement, out var read, out _)) return read; }
            catch (JsonException) { }
        }
        if (oldLayout is null) return Default();
        try { using var doc = JsonDocument.Parse(oldLayout); return StartLayout.Check(doc.RootElement, out var old, out _) ? From(old) : Default(); }
        catch (JsonException) { return Default(); }
    }

    /// <summary>The old layout as a board: order and titles stay, 1 column becomes 2 quarters and 2 become 4 ("categories" right after "budgets" shared one half: a quarter each), a phone shows each at full width. "tiles" becomes the four figures (on a phone: without what is left).</summary>
    public static BoardLayout From(IReadOnlyList<StartWidget> old)
    {
        var pc = new List<BoardItem>();
        var phone = new List<BoardItem>();
        var used = new Dictionary<string, int>();
        // "Frei" and what is owed stood over the old page
        foreach (var top in new[] { FreeCard, OwedCard }) { pc.Add(Make(top, top, 4)); phone.Add(Make(top, top, 2)); }
        BoardItem Next(string kind, int width, string? title, IReadOnlyDictionary<string, string> settings)
        {
            var n = used[kind] = used.GetValueOrDefault(kind) + 1;
            return new(n == 1 ? kind : kind + "-" + n, kind, width, title, settings);
        }
        for (var i = 0; i < old.Count; i++)
        {
            var w = old[i];
            // "categories" right after "budgets", one column each, stood together in one half: a quarter each
            var half = w is { Kind: "budgets", Width: 1 } && i + 1 < old.Count && old[i + 1] is { Kind: "categories", Width: 1 }
                || w is { Kind: "categories", Width: 1 } && i > 0 && old[i - 1] is { Kind: "budgets", Width: 1 };
            if (w.Kind == "tiles")
            {
                foreach (var (kind, width) in new[] { ("worth", 2), ("income", 1), ("spending", 1), ("left", 0) })
                {
                    var card = Next(kind, 1, null, new Dictionary<string, string>());
                    pc.Add(card);
                    if (width > 0) phone.Add(card with { Width = width });
                }
                continue;
            }
            var one = Next(w.Kind, half ? 1 : w.Width * 2, w.Title, w.Settings);
            pc.Add(one);
            phone.Add(one with { Width = 2 });
        }
        return new([.. pc.Take(MaxCards)], [.. phone.Take(MaxCards)]);
    }

    // ---- the changes of the board; a card the device does not have is left alone ----

    /// <summary>The named cards first, in that order; the others behind them. The board is laid anew: each takes the first room from the top.</summary>
    public BoardLayout Order(bool phone, IReadOnlyList<string> ids)
    {
        var cards = Of(phone);
        var named = ids.Distinct().Select(id => cards.FirstOrDefault(c => c.Id == id)).OfType<BoardItem>().ToList();
        return With(phone, [.. named.Concat(cards.Where(c => !named.Contains(c))).Select(c => c with { Row = null, Col = null })]);
    }

    public BoardLayout Width(bool phone, string id, int width) =>
        width >= 1 && width <= BoardGrid.Columns(phone) && Of(phone).FirstOrDefault(c => c.Id == id) is { } card ? Place(phone, id, card.Row!.Value, card.Col!.Value, false, width) : With(phone, Of(phone));

    /// <summary>Puts a card at a row and column, or into a new row before that one; the others make room (<see cref="BoardGrid.Place"/>).</summary>
    /// <param name="height">0: as high as what it shows; null: as it is.</param>
    public BoardLayout Place(bool phone, string id, int row, int col, bool insert = false, int? width = null, int? height = null)
    {
        var cards = Of(phone);
        return cards.FirstOrDefault(c => c.Id == id) is not { } card ? With(phone, cards) : With(phone, BoardGrid.Place(cards, card with { Width = width ?? card.Width, Height = height is { } h ? h == 0 ? null : h : card.Height }, row, col, insert, BoardGrid.Columns(phone)));
    }

    /// <summary>"Zurück" brings the card back.</summary>
    public BoardLayout Remove(bool phone, string id) => With(phone, [.. Of(phone).Where(c => c.Id != id)]) with { Before = new(phone, Of(phone)) };

    /// <summary>A card of the kind at the end; the other device's card of that kind is taken over (id, title, settings) when this one does not have it. Null: unknown kind or the device is full.
    /// An own card (<see cref="OwnCard"/>) is always a new one with the <paramref name="title"/> and <paramref name="settings"/> given.</summary>
    public BoardLayout? Add(bool phone, string kind, string? title = null, IReadOnlyDictionary<string, string>? settings = null)
    {
        var cards = Of(phone);
        if (Find(kind) is not { } k || cards.Count >= MaxCards) return null;
        var width = WidthOf(k);
        var card = kind != OwnCard.Kind && Of(!phone).FirstOrDefault(o => o.Kind == kind && cards.All(c => c.Id != o.Id)) is { } other ? other with { Width = width, Height = null } : null;
        // a new card stands under the others; one that is to stand elsewhere is put there next (Place)
        var last = cards.Count == 0 ? 0 : cards[^1].Row!.Value + 1;
        if (card is null)
        {
            var id = kind;
            for (var n = 2; Pc.Concat(Phone).Any(c => c.Id == id); n++) id = kind + "-" + n;
            card = Make(kind, id, width);
            if (kind == OwnCard.Kind) card = card with { Title = title, Settings = settings ?? new Dictionary<string, string>() };
        }
        return With(phone, [.. cards, card with { Row = last, Col = 0 }]);
    }

    /// <summary>A card put together in the window: with <paramref name="id"/> it takes the place of that card of this device (an own card keeps its id and changes on both devices, any other becomes a new own card), without it is added.
    /// A figure is one quarter wide or as it was, anything else two at least. "Zurück" brings both devices back. Null: the device is full.</summary>
    public (BoardLayout Board, string Id)? Put(bool phone, string? id, string? title, IReadOnlyDictionary<string, string> settings)
    {
        var card = OwnCard.Parse(settings)!;
        var figure = card.How == OwnCard.Number && !card.Apart;
        var cards = Of(phone);
        var before = new BoardBefore(phone, cards, Of(!phone));
        var old = cards.FirstOrDefault(c => c.Id == id);
        var width = figure ? old?.Width ?? 1 : Math.Max(old?.Width ?? 2, 2);
        if (old is { Kind: OwnCard.Kind })
            return (Set(old.Id, title, settings).Width(phone, old.Id, width) with { Before = before }, old.Id);
        if (old is null && cards.Count >= MaxCards) return null;
        var name = OwnCard.Kind;
        for (var n = 2; Pc.Concat(Phone).Any(c => c.Id == name); n++) name = OwnCard.Kind + "-" + n;
        var made = new BoardItem(name, OwnCard.Kind, width, title, settings) { Row = old?.Row ?? (cards.Count == 0 ? 0 : cards[^1].Row!.Value + 1), Col = 0, Height = old?.Height };
        if (old is null) return (With(phone, [.. cards, made]) with { Before = before }, name);
        // the new card stands where the old one stood, first as wide as that one: then nothing else moves unless it needs more room
        var next = With(phone, [.. cards.Select(c => c.Id == old.Id ? made with { Width = old.Width, Col = old.Col } : c)]);
        return (next.Width(phone, name, width) with { Before = before }, name);
    }

    /// <summary>An own card at the end of both devices, with one id, so a later change of it holds on both. "Zurück" takes it off again. Null: one of them is full.</summary>
    public (BoardLayout Board, string Id)? PutBoth(string? title, IReadOnlyDictionary<string, string> settings)
    {
        var card = OwnCard.Parse(settings)!;
        if (Pc.Count >= MaxCards || Phone.Count >= MaxCards) return null;
        var name = OwnCard.Kind;
        for (var n = 2; Pc.Concat(Phone).Any(c => c.Id == name); n++) name = OwnCard.Kind + "-" + n;
        var width = card.How == OwnCard.Number && !card.Apart ? 1 : 2;
        BoardItem At(IReadOnlyList<BoardItem> cards) => new(name, OwnCard.Kind, width, title, settings) { Row = cards.Count == 0 ? 0 : cards[^1].Row!.Value + 1, Col = 0 };
        return (new BoardLayout([.. Pc, At(Pc)], [.. Phone, At(Phone)]) { Before = new(false, Pc, Phone) }, name);
    }

    public BoardLayout Reset(bool phone) => With(phone, DefaultOf(phone)).Renamed(phone) with { Before = new(phone, Of(phone)) };

    // a default card whose id the other device uses for another kind gets a free one
    private BoardLayout Renamed(bool phone)
    {
        var other = Of(!phone);
        return With(phone, [.. Of(phone).Select(c => other.Any(o => o.Id == c.Id && o.Kind != c.Kind) ? c with { Id = c.Id + "-" + (phone ? "p" : "w") } : c)]);
    }

    /// <summary>"Zurück" after a reset; without one nothing changes.</summary>
    public BoardLayout Undo() => Before is not { } b ? this : b.Other is { } other ? With(b.Phone, b.Cards).With(!b.Phone, other) : With(b.Phone, b.Cards);

    /// <summary>Title and settings of a card, on every device that has it.</summary>
    public BoardLayout Set(string id, string? title, IReadOnlyDictionary<string, string> settings)
    {
        BoardItem Change(BoardItem c) => c.Id == id ? c with { Title = title, Settings = settings } : c;
        return new([.. Pc.Select(Change)], [.. Phone.Select(Change)]);
    }

    // ---- the one check ----

    /// <summary>The first thing wrong with a card, or null.</summary>
    public static string? Why(BoardItem c, bool phone)
    {
        if (c.Id.Length is < 1 or > MaxId || !c.Id.All(x => char.IsAsciiLetterOrDigit(x) || x == '-')) return "id";
        if (Find(c.Kind) is not { } kind) return "kind";
        if (c.Width < 1 || c.Width > (phone ? 2 : 4)) return "width";
        if (c.Height is < MinHeight or > MaxHeight) return "height";
        if (c.Title is { } t && (t.Trim().Length > (c.Kind == OwnCard.Kind ? OwnCard.MaxName : MaxTitle) || t.Any(char.IsControl))) return "title";
        if (c.Kind == OwnCard.Kind) return OwnCard.Why(c.Settings) is { } bad ? "settings." + bad : null;
        foreach (var (key, value) in c.Settings)
            if (kind.Settings.FirstOrDefault(s => s.Key == key) is not { } s || !s.Values.Contains(value)) return "settings." + key;
        return null;
    }

    /// <summary>The rule of the setting: the board in its stored form, or null when it is not valid.</summary>
    public static string? Normalize(JsonElement value) => Check(value, out var board, out _) ? board.Write() : null;

    /// <summary>Checks a board given as JSON; on failure <paramref name="field"/> names the first wrong place (<c>phone[2].width</c>).</summary>
    public static bool Check(JsonElement value, out BoardLayout board, out string field)
    {
        board = new([], []);
        field = "board";
        if (value.ValueKind != JsonValueKind.Object) return false;
        List<BoardItem>? pc = null, phone = null;
        BoardBefore? before = null;
        foreach (var p in value.EnumerateObject())
        {
            switch (p.Name)
            {
                case "pc": if ((pc = Cards(p.Value, false, "pc", ref field)) is null) return false; break;
                case "phone": if ((phone = Cards(p.Value, true, "phone", ref field)) is null) return false; break;
                case "before" when p.Value.ValueKind == JsonValueKind.Object && p.Value.TryGetProperty("device", out var d) && d.ValueKind == JsonValueKind.String && d.GetString() is "pc" or "phone" && p.Value.TryGetProperty("cards", out var old):
                    var small = d.GetString() == "phone";
                    if (Cards(old, small, "before", ref field) is not { } kept) return false;
                    IReadOnlyList<BoardItem>? second = null;
                    if (p.Value.TryGetProperty("other", out var two) && (second = Cards(two, !small, "before", ref field)) is null) return false;
                    before = new(small, kept, second);
                    break;
                default: field = p.Name; return false;
            }
        }
        if (pc is null || phone is null) { field = pc is null ? "pc" : "phone"; return false; }
        for (var i = 0; i < phone.Count; i++)
            if (pc.Any(c => c.Id == phone[i].Id && c.Kind != phone[i].Kind)) { field = $"phone[{i}].id"; return false; }
        board = new(pc, phone) { Before = before };
        field = "";
        return true;
    }

    private static List<BoardItem>? Cards(JsonElement value, bool phone, string name, ref string field)
    {
        field = name;
        if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() > MaxCards) return null;
        var list = new List<BoardItem>();
        foreach (var item in value.EnumerateArray())
        {
            var at = $"{name}[{list.Count}]";
            field = at;
            if (item.ValueKind != JsonValueKind.Object) return null;
            string? id = null, kind = null, title = null;
            var width = 0;
            int? row = null, col = null, height = null;
            var settings = new Dictionary<string, string>();
            foreach (var p in item.EnumerateObject())
            {
                switch (p.Name)
                {
                    case "id" when p.Value.ValueKind == JsonValueKind.String: id = p.Value.GetString(); break;
                    case "kind" when p.Value.ValueKind == JsonValueKind.String: kind = p.Value.GetString(); break;
                    case "width" when p.Value.ValueKind == JsonValueKind.Number && p.Value.TryGetInt32(out var w): width = w; break;
                    case "row" when p.Value.ValueKind == JsonValueKind.Number && p.Value.TryGetInt32(out var r) && r is >= 0 and < MaxCards: row = r; break;
                    case "col" when p.Value.ValueKind == JsonValueKind.Number && p.Value.TryGetInt32(out var l) && l is >= 0 and < 4: col = l; break;
                    case "height" when p.Value.ValueKind == JsonValueKind.Number && p.Value.TryGetInt32(out var tall): height = tall; break;
                    case "title" when p.Value.ValueKind is JsonValueKind.String or JsonValueKind.Null: title = p.Value.GetString(); break;
                    case "settings" when p.Value.ValueKind == JsonValueKind.Object:
                        foreach (var s in p.Value.EnumerateObject())
                        {
                            if (s.Value.ValueKind != JsonValueKind.String) { field = $"{at}.settings.{s.Name}"; return null; }
                            settings[s.Name] = s.Value.GetString()!;
                        }
                        break;
                    default: field = $"{at}.{p.Name}"; return null;
                }
            }
            var card = new BoardItem(id ?? "", kind ?? "", width, string.IsNullOrWhiteSpace(title) ? null : title.Trim(), settings) { Row = row, Col = col, Height = height };
            if (Why(card, phone) is { } bad) { field = $"{at}.{bad}"; return null; }
            if (list.Any(c => c.Id == card.Id)) { field = $"{at}.id"; return null; }
            // a place is both or none (a board from before the places), inside the columns, and no other card's
            if ((row is null) != (col is null) || col + card.Width > BoardGrid.Columns(phone)
                || list.Any(c => c.Row is not null && c.Row == row && c.Col < col + card.Width && col < c.Col + c.Width)) { field = $"{at}.col"; return null; }
            list.Add(card);
        }
        return list;
    }

    private static JsonArray Json(IReadOnlyList<BoardItem> cards) => [.. cards.Select(c =>
    {
        var o = new JsonObject { ["id"] = c.Id, ["kind"] = c.Kind, ["width"] = c.Width };
        if (c is { Row: { } row, Col: { } col }) { o["row"] = row; o["col"] = col; }
        if (c.Height is { } height) o["height"] = height;
        if (c.Title is not null) o["title"] = c.Title;
        if (c.Settings.Count > 0) o["settings"] = new JsonObject(c.Settings.OrderBy(s => s.Key, StringComparer.Ordinal).Select(s => KeyValuePair.Create(s.Key, (JsonNode?)s.Value)));
        return (JsonNode)o;
    })];

    /// <summary>The stored form.</summary>
    public string Write()
    {
        var o = new JsonObject { ["pc"] = Json(Pc), ["phone"] = Json(Phone) };
        if (Before is { } b)
        {
            var kept = new JsonObject { ["device"] = b.Phone ? "phone" : "pc", ["cards"] = Json(b.Cards) };
            if (b.Other is { } other) kept["other"] = Json(other);
            o["before"] = kept;
        }
        return o.ToJsonString();
    }

    /// <summary>The setting of a card, or what its kind has when nothing is said.</summary>
    public static string Setting(BoardItem c, string key) =>
        c.Settings.TryGetValue(key, out var v) ? v : Find(c.Kind)?.Settings.FirstOrDefault(s => s.Key == key)?.Default ?? "";

    /// <summary>The error of a board that is not valid (<c>start.layout_invalid</c>), naming the field.</summary>
    public static Error Invalid(string field) => StartLayout.Invalid(field);
}
