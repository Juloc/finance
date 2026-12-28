using System.Globalization;
using Base.Ui;
using Finance.Start;

namespace Finance.Pages;

/// <summary>
/// "Karte zusammenstellen": the card as the choices make it, drawn by the card's own component from the person's figures, and the choices (<see cref="CardFields"/>), in the look <paramref name="kind"/>.
/// It is one form. "Vorschau" (only without script) shows the choice as a page; with script <c>StartPage.js</c> posts the same after every choice and takes over only the picture and the fields whose choices are others now.
/// </summary>
internal sealed class StartWindow(OwnPick pick, OwnLook look, Amounts amounts, string action, string back, char kind) : IComponent
{
    public const string FormId = "sp-make";

    private OwnData Data => look.Data ?? OwnData.None(pick.What);

    public void Write(ref Html h)
    {
        var shape = pick.Shape(Data);
        var apply = new Button("start.own.apply", ButtonKind.Primary) { FormId = FormId, IconName = Ic.Check, Name = "do", Value = "own-apply", Disabled = shape.Nothing || shape.TooMany };
        var fields = new CardFields(pick, Data, shape, amounts, look.Currency);
        var picture = new CardPicture(new Piece((ref Html w) => Picture(ref w, Data, shape)));
        IComponent body = kind switch
        {
            'b' => Tabs(fields, picture),
            'c' => new Piece((ref Html w) => Columns(ref w, "sp-three", [fields.What(true)], [picture, fields.How(), fields.Course()], [fields.Which(), fields.Name()])),
            _ => new Piece((ref Html w) => Columns(ref w, "sp-short", [picture, fields.How(), fields.Course()], [fields.What(false), fields.Which(), fields.Name()])),
        };
        new DialogCard("start.own.title", back, [Frame(action, body, new HiddenField("for", pick.What))], [], [new LinkButton(back, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, apply], 'l') { Over = true }.Write(ref h);
    }

    /// <summary>The form of the window; <paramref name="hidden"/> stands first in it.</summary>
    internal static IComponent Frame(string action, IComponent body, IComponent? hidden = null) =>
        new Form(action, hidden ?? new Piece(static (ref Html _) => { }), body) { Id = FormId, Layout = "" };

    internal static void Columns(ref Html h, string layout, params IComponent[][] columns)
    {
        h.Open(Tag.Div); h.Class("sp-make"u8); h.Class(layout);
        foreach (var column in columns)
        {
            h.Open(Tag.Div); h.Class("sp-col"u8);
            foreach (var part in column) part.Write(ref h);
            h.Close(Tag.Div);
        }
        h.Close(Tag.Div);
    }

    // two fields beside each other where there is room
    private static Piece Pair(params IComponent[] fields) => new((ref Html h) =>
    {
        h.Open(Tag.Div); h.Class("sp-pair"u8);
        foreach (var f in fields) f.Write(ref h);
        h.Close(Tag.Div);
    });

    // the picture over three tabs, turned by the choice itself, without script
    private static Piece Tabs(CardFields fields, CardPicture picture)
    {
        const string part = "see";
        var state = fields.State;
        ShownWhen[] panels =
        [
            new(state, part, ["content"], Pair(fields.What(true), fields.Which())),
            new(state, part, ["look"], Pair(fields.How(), fields.Course())),
            new(state, part, ["name"], Pair(fields.Name())),
        ];
        var tabs = new FormSegmented(part, "start.own.f.part", state, [new("content", "start.own.part.content", "layers"), new("look", "start.own.part.look", "chart"), new("name", "start.own.part.name", "edit")], "content");
        return new Piece((ref Html h) =>
        {
            h.Open(Tag.Div); h.Class("sp-make"u8); h.Class("sp-tabs"u8);
            picture.Write(ref h);
            tabs.Write(ref h);
            foreach (var p in panels) p.Write(ref h);
            h.Close(Tag.Div);
        });
    }

    // the card as it will stand on the board
    private void Picture(ref Html h, OwnData data, OwnShape shape)
    {
        if (shape.Nothing || shape.TooMany)
        {
            h.Open(Tag.Div); h.Class("card"u8); h.Class("pad"u8);
            new Muted(shape.Nothing ? "start.own.choose_one" : "start.own.too_many").Write(ref h);
            h.Close(Tag.Div);
            return;
        }
        var title = string.IsNullOrWhiteSpace(pick.Title) ? null : pick.Title.Trim();
        var item = new BoardItem("preview", OwnCard.Kind, 2, title, shape.Card.Settings());
        var own = look.Data is null ? new Dictionary<string, OwnData>() : new Dictionary<string, OwnData> { [pick.What] = look.Data };
        var board = new StartBoard(look.Currency, look.Today, null, null, [], true, 0, look.Today, [], [], [], [], [], []) { Own = own };
        new StartOwn(item, board, amounts, "start-own-preview").Write(ref h);
    }
}

/// <summary>The place of the window where the card stands, which the script fills anew after a choice; the key for a browser without script stands under it.</summary>
internal sealed class CardPicture(IComponent card) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Div); h.Class("sp-view"u8);
        h.Open(Tag.Div); h.Class("sp-make-card"u8); h.Set(Attr.Data("part"), "picture"); h.Set(Attr.Role, "group"); h.AttrT(Attr.AriaLabel, "start.own.preview"); h.Set(Attr.Of("aria-live"), "polite");
        h.Open(Tag.Div); h.Flag(Attr.Of("inert")); card.Write(ref h); h.Close(Tag.Div);
        h.Close(Tag.Div);
        h.Open(Tag.Div); h.Class("sp-make-again"u8); new Button("start.own.again", ButtonKind.Tonal) { Name = "do", Value = "own", IconName = Ic.Refresh }.Write(ref h); h.Close(Tag.Div);
        h.Close(Tag.Div);
    }
}

/// <summary>The choices a card is put together from, each a field of the base. A field that does not apply is written hidden, so nothing chosen in it is lost.</summary>
internal sealed class CardFields(OwnPick pick, OwnData data, OwnShape shape, Amounts amounts, string currency)
{
    // the colours the window offers, in the draft's order
    private static readonly int[] Colours = [0, 2, 4, 7, 1, 5, 8, 3, 6];

    private static readonly (string What, string Icon, int Colour)[] Sources =
    [
        (OwnCard.Accounts, "bank", 0), (OwnCard.Worth, "coins", 5), (OwnCard.InOut, "arrows", 2), (OwnCard.Spending, "cart", 1), (OwnCard.Income, "arrow-down", 4),
        (OwnCard.Budgets, "gauge", 3), (OwnCard.Contracts, "clock", 6), (OwnCard.Goals, "target", 7), (OwnCard.Depot, "chart", 8),
    ];

    private static readonly Dictionary<string, string> Ways = new() { [OwnCard.Number] = "percent", [OwnCard.Line] = "trend-up", [OwnCard.Bars] = "chart", [OwnCard.Pie] = "contrast", [OwnCard.Meters] = "list" };

    public FormState State { get; } = FormState.New();

    /// <summary>A field with its name, so the script finds it in the answer.</summary>
    internal static IComponent Field(string name, bool shown, IComponent field) => new Piece((ref Html h) =>
    {
        h.Open(Tag.Div); h.Set(Attr.Data("field"), name); if (!shown) h.Flag(Attr.Hidden);
        field.Write(ref h);
        h.Close(Tag.Div);
    });

    public IComponent What(bool tiles) => Field("what", true, tiles
        ? new ChoiceTiles("what", "start.own.f.what", State, [.. Sources.Select(s => new Tile(s.What, "start.own.what." + s.What) { Icon = s.Icon, Cat = s.Colour })], pick.What)
        : new FormSelect("what", "start.own.f.what", State, [.. Sources.Select(s => new Choice(s.What, "start.own.what." + s.What, s.Icon))], pick.What) { Dropdown = true, Search = false });

    // only what goes with the source is offered
    public IComponent How() => Field("how", true, new FormSegmented("how", "start.own.f.how", State, [.. OwnCard.Goes.First(g => g.What == pick.What).How.Select(w => new Choice(w, "start.own.how." + w, Ways[w]))], shape.Card.How));

    public IComponent Which() => new Piece((ref Html h) =>
    {
        var rows = new List<PickRow>();
        var on = new List<string>();
        foreach (var p in data.Parts.Where(p => p.Group is null))
        {
            var under = data.Parts.Where(x => x.Group == p.Id).ToList();
            rows.Add(Row(h, p) with { Choosable = under.Count == 0 });
            foreach (var x in under) rows.Add(Row(h, x) with { ParentId = p.Id });
            if (shape.Checked.Contains(p.Id)) on.AddRange(under.Count == 0 ? [p.Id] : under.Select(x => x.Id));
        }
        on.AddRange(shape.Checked);
        Field("ids", shape.Which, new CheckTree("ids", "start.own.f.which", rows) { State = State, Selected = on }).Write(ref h);
    });

    private PickRow Row(Html h, OwnPart p) => new(p.Id, p.Name ?? h.Plain(p.NameKey!)) { Icon = IconSprite.Has(p.Icon) ? p.Icon : "tag", Colour = p.Colour, End = p.Value is { } v ? amounts.Whole(h, v, currency) : null };

    public IComponent Course() => new Piece((ref Html h) =>
    {
        Field("months", shape.Course, new FormSegmented("months", "start.own.f.months", State, [.. OwnCard.Spans.Select(m => new Choice(m.ToString(CultureInfo.InvariantCulture), "", null, m.ToString(CultureInfo.InvariantCulture)))], pick.Months.ToString(CultureInfo.InvariantCulture))).Write(ref h);
        Field("compare", shape.Compare, new FormSegmented("compare", "start.own.f.compare", State, [.. OwnCard.Comparisons.Select(c => new Choice(c, "start.own.compare." + c))], pick.Compare)).Write(ref h);
        Field("split", shape.Split, new FormSegmented("split", "start.own.f.split", State, [new("together", "start.own.together"), new("apart", "start.own.apart")], pick.Apart ? "apart" : "together")).Write(ref h);
        Field("target", shape.Course, new FormControl("target", "start.own.f.target", State, maxLength: 12, start: pick.Target).Placeholder("start.own.no_target")).Write(ref h);
    });

    public IComponent Name() => new Piece((ref Html h) =>
    {
        var part = shape.Checked.Count == 1 ? data.Parts.FirstOrDefault(p => p.Id == shape.Checked[0]) : null;
        var usual = part is not null && data.Parts.Count > 1 ? part.Name ?? h.Plain(part.NameKey!) : h.Plain("start.own.what." + pick.What);
        Field("title", true, new FormControl("title", "start.own.f.name", State, maxLength: OwnCard.MaxName, start: pick.Title).Placeholder("form.placeholder_value", ("value", usual))).Write(ref h);
        Field("colour", shape.Colour, new Piece(Dots)).Write(ref h);
    });

    private void Dots(ref Html h)
    {
        h.Open(Tag.Div); h.Class("field"u8);
        h.Open(Tag.Span); h.Class("field-label"u8); h.T("start.own.f.colour"); h.Close(Tag.Span);
        h.Open(Tag.Div); h.Class("sp-colours"u8); h.Set(Attr.Role, "radiogroup"); h.AttrT(Attr.AriaLabel, "start.own.f.colour");
        Dot(ref h, null);
        foreach (var c in Colours) Dot(ref h, c);
        h.Close(Tag.Div);
        h.Close(Tag.Div);
    }

    private void Dot(ref Html h, int? colour)
    {
        h.Open(Tag.Label); h.Class("sp-dot"u8); if (colour is { } c) h.Class("cat-" + c.ToString(CultureInfo.InvariantCulture));
        h.Open(Tag.Input); h.Set(Attr.Type, "radio"); h.Set(Attr.NameOf, "colour"); h.Set(Attr.Value, colour?.ToString(CultureInfo.InvariantCulture) ?? ""); if (pick.Colour == colour) h.Flag(Attr.Checked);
        if (colour is { } n) h.Set(Attr.AriaLabel, h.Plain("start.own.colour_n").Replace("{n}", n.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal));
        h.Close(Tag.Input);
        h.Open(Tag.Span); if (colour is null) h.T("start.own.colour_auto"); h.Close(Tag.Span);
        h.Close(Tag.Label);
    }
}

/// <summary>The same window for a card that is not put together: the card itself (<paramref name="card"/>), its title and the choices of its kind. The script and the key "Vorschau" of <see cref="StartWindow"/> serve it too.</summary>
internal sealed class StartSetWindow(BoardItem item, IComponent card, string action, string back, char look) : IComponent
{
    // the name of a choice in the post
    public const string Setting = "s.";

    public void Write(ref Html h)
    {
        var kind = BoardLayout.Find(item.Kind)!;
        var state = FormState.New();
        var fields = new List<IComponent>();
        foreach (var s in kind.Settings)
        {
            var (name, key) = (Setting + s.Key, "start.set." + s.Key);
            // a number needs no more words: the heading says of what
            var few = s.Values.All(v => int.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out _));
            fields.Add(new FormSegmented(name, key, state, [.. s.Values.Select(v => new Choice(v, key + "." + v, null, few ? v : null))], BoardLayout.Setting(item, s.Key)));
        }
        if (kind.Titled) fields.Add(new FormControl("title", "start.f.title", state, maxLength: BoardLayout.MaxTitle, start: item.Title ?? "").Placeholder("form.placeholder_value", ("value", h.Plain("start.w." + item.Kind))));
        var body = new Piece((ref Html w) => StartWindow.Columns(ref w, look == 'b' ? "sp-tabs" : "sp-short", [new CardPicture(card)], [.. fields]));
        new DialogCard("start.settings", back, [StartWindow.Frame(action, body)], [],
            [new LinkButton(back, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("common.save", ButtonKind.Primary) { FormId = StartWindow.FormId, IconName = Ic.Check, Name = "do", Value = "own-apply" }], 'l') { Over = true }.Write(ref h);
    }
}
