using System.Globalization;
using Base.Ui;
using Finance.Start;

namespace Finance.Pages;

/// <summary>
/// "Karte zusammenstellen" (the draft's window): the choices, beside them (on a phone over them) the card as they make it, drawn by the card's own component from the person's figures.
/// It is one form. "Vorschau" (only without script) shows the choice as a page; with script <c>StartPage.js</c> posts the same after every choice and takes over only the picture, the list "Welche" and what is locked or hidden.
/// </summary>
internal sealed class StartWindow(OwnPick pick, OwnLook look, Amounts amounts, string action, string back) : IComponent
{
    public const string FormId = "sp-make";

    // the colours the window offers, in the draft's order
    private static readonly int[] Colours = [0, 2, 4, 7, 1, 5, 8, 3, 6];

    private static readonly (string What, string Icon)[] Sources =
    [
        (OwnCard.Accounts, "bank"), (OwnCard.Worth, "coins"), (OwnCard.InOut, "arrows"), (OwnCard.Spending, "cart"), (OwnCard.Income, "arrow-down"),
        (OwnCard.Budgets, "gauge"), (OwnCard.Contracts, "clock"), (OwnCard.Goals, "target"), (OwnCard.Depot, "chart"),
    ];

    private static readonly (string How, string Icon)[] Ways = [(OwnCard.Number, "percent"), (OwnCard.Line, "trend-up"), (OwnCard.Bars, "chart"), (OwnCard.Pie, "contrast"), (OwnCard.Meters, "list")];

    private OwnData Data => look.Data ?? OwnData.None(pick.What);

    public void Write(ref Html h)
    {
        var shape = pick.Shape(Data);
        var apply = new Button("start.own.apply", ButtonKind.Primary) { FormId = FormId, IconName = Ic.Check, Name = "do", Value = "own-apply", Disabled = shape.Nothing || shape.TooMany };
        var body = new Piece((ref Html w) => new Form(action, new Piece(Fields)) { Id = FormId, Layout = "" }.Write(ref w));
        new DialogCard("start.own.title", back, [body], [], [new LinkButton(back, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, apply], 'l') { Over = true }.Write(ref h);
    }

    private void Fields(ref Html h)
    {
        var data = Data;
        var shape = pick.Shape(data);
        var goes = OwnCard.Goes.First(g => g.What == pick.What).How;
        Hidden(ref h, "for", pick.What);
        h.Open(Tag.Div); h.Class("sp-make"u8);

        h.Open(Tag.Div); h.Class("sp-make-choices"u8);
        Group(ref h, "what", "start.own.f.what", true);
        foreach (var (what, icon) in Sources) Pick(ref h, "radio", "what", what, icon, h.Plain("start.own.what." + what), pick.What == what);
        EndGroup(ref h);
        Group(ref h, "how", "start.own.f.how", true);
        foreach (var (how, icon) in Ways) Pick(ref h, "radio", "how", how, icon, h.Plain("start.own.how." + how), shape.Card.How == how, !goes.Contains(how));
        EndGroup(ref h);
        Group(ref h, "split", "start.own.f.split", shape.Split);
        Pick(ref h, "radio", "split", "together", "layers", h.Plain("start.own.together"), !pick.Apart);
        Pick(ref h, "radio", "split", "apart", "grid", h.Plain("start.own.apart"), pick.Apart);
        EndGroup(ref h);
        Which(ref h, data, shape);
        Group(ref h, "months", "start.own.f.months", shape.Course);
        foreach (var months in OwnCard.Spans) Pick(ref h, "radio", "months", months.ToString(CultureInfo.InvariantCulture), "calendar", h.Plain("start.own.months").Replace("{n}", months.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal), pick.Months == months);
        EndGroup(ref h);
        Group(ref h, "compare", "start.own.f.compare", shape.Compare);
        Pick(ref h, "radio", "compare", "none", "x", h.Plain("start.own.compare.none"), pick.Compare == "none");
        Pick(ref h, "radio", "compare", "month", "arrows", h.Plain("start.own.compare.month"), pick.Compare == "month");
        Pick(ref h, "radio", "compare", "year", "calendar", h.Plain("start.own.compare.year"), pick.Compare == "year");
        EndGroup(ref h);

        h.Open(Tag.Div); h.Class("sp-make-two"u8);
        var state = FormState.New();
        var part = shape.Checked.Count == 1 ? data.Parts.FirstOrDefault(p => p.Id == shape.Checked[0]) : null;
        var usual = part is not null && data.Parts.Count > 1 ? part.Name ?? h.Plain(part.NameKey!) : h.Plain("start.own.what." + pick.What);
        h.Open(Tag.Div); h.Set(Data_("field"), "title");
        new FormControl("title", "start.own.f.name", state, maxLength: OwnCard.MaxName, start: pick.Title).Placeholder("form.placeholder_value", ("value", usual)).Write(ref h);
        h.Close(Tag.Div);
        h.Open(Tag.Div); h.Set(Data_("field"), "target"); if (!shape.Course) h.Flag(Attr.Hidden);
        new FormControl("target", "start.own.f.target", state, maxLength: 12, start: pick.Target).Placeholder("start.own.no_target").Write(ref h);
        h.Close(Tag.Div);
        OpenField(ref h, "colour", "start.own.f.colour", shape.Colour, "radiogroup");
        h.Open(Tag.Div); h.Class("sp-colours"u8);
        Colour(ref h, null);
        foreach (var c in Colours) Colour(ref h, c);
        h.Close(Tag.Div);
        h.Close(Tag.Div);
        h.Close(Tag.Div);
        h.Close(Tag.Div);

        h.Open(Tag.Div); h.Class("sp-make-view"u8);
        h.Open(Tag.Span); h.Class("field-label"u8); h.T("start.own.preview"); h.Close(Tag.Span);
        h.Open(Tag.Div); h.Class("sp-make-card"u8); h.Set(Data_("part"), "picture"); h.Set(Attr.Of("aria-live"), "polite");
        Picture(ref h, data, shape);
        h.Close(Tag.Div);
        h.Open(Tag.Div); h.Class("sp-make-again"u8);
        new Button("start.own.again", ButtonKind.Tonal) { Name = "do", Value = "own", IconName = Ic.Refresh }.Write(ref h);
        h.Close(Tag.Div);
        h.Close(Tag.Div);
        h.Close(Tag.Div);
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
        h.Open(Tag.Div); h.Flag(Attr.Of("inert"));
        new StartOwn(item, board, amounts, "start-own-preview").Write(ref h);
        h.Close(Tag.Div);
    }

    private void Which(ref Html h, OwnData data, OwnShape shape)
    {
        // the net worth has its groups as quick choices and every thing by itself under them; the search looks through the things
        var things = data.Parts.Count(p => p.Group is not null);
        Group(ref h, "ids", "start.own.f.which", shape.Which, (things > 0 ? things : data.Parts.Count) >= 8);
        h.Set(Data_("for"), pick.What);
        var broken = false;
        foreach (var p in data.Parts)
        {
            if (p.Group is not null && !broken) { h.Open(Tag.Span); h.Class("sp-break"u8); h.Close(Tag.Span); broken = true; }
            Pick(ref h, "checkbox", "ids", p.Id, IconSprite.Has(p.Icon) ? p.Icon : "tag", p.Name ?? h.Plain(p.NameKey!), shape.Checked.Contains(p.Id), of: p.Group, quick: things > 0 && p.Group is null);
        }
        EndGroup(ref h);
    }

    internal static Attr Data_(string name) => Attr.Data(name);

    // a field of choices: a named group, so a screen reader says what its keys choose
    private static void OpenField(ref Html h, string name, string key, bool shown, string role)
    {
        h.Open(Tag.Div); h.Class("sp-field"u8); h.Set(Data_("field"), name); h.Set(Attr.Role, role); h.AttrT(Attr.AriaLabel, key); if (!shown) h.Flag(Attr.Hidden);
        h.Open(Tag.Span); h.Class("field-label"u8); h.Set(Attr.AriaHidden, "true"); h.T(key); h.Close(Tag.Span);
    }

    // a list of 8 or more has a search (with script)
    internal static void Group(ref Html h, string name, string key, bool shown, bool search = false)
    {
        OpenField(ref h, name, key, shown, name == "ids" ? "group" : "radiogroup");
        if (name == "ids")
        {
            h.Open(Tag.Input); h.Class("input"u8); h.Class("sp-find"u8); h.Set(Attr.Type, "search"); h.AttrT(Attr.Placeholder, "start.own.find"); h.AttrT(Attr.AriaLabel, "start.own.find"); if (!search) h.Flag(Attr.Hidden);
        }
        h.Open(Tag.Div); h.Class("sp-picks"u8);
    }

    internal static void EndGroup(ref Html h)
    {
        h.Close(Tag.Div);
        h.Close(Tag.Div);
    }

    internal static void Pick(ref Html h, string type, string name, string value, string icon, string text, bool on, bool locked = false, string? of = null, bool quick = false)
    {
        h.Open(Tag.Label); h.Class("sp-pick"u8); if (quick) h.Flag(Attr.Data("quick"));
        h.Open(Tag.Input); h.Set(Attr.Type, type); h.Set(Attr.NameOf, name); h.Set(Attr.Value, value); if (on) h.Flag(Attr.Checked); if (locked) h.Flag(Attr.Disabled); if (of is not null) h.Set(Data_("of"), of); h.Close(Tag.Input);
        h.Open(Tag.Span); Icon.Write(ref h, icon); h.Text(text); h.Close(Tag.Span);
        h.Close(Tag.Label);
    }

    private void Colour(ref Html h, int? colour)
    {
        h.Open(Tag.Label); h.Class("sp-dot"u8); if (colour is { } c) h.Class("cat-" + c.ToString(CultureInfo.InvariantCulture));
        h.Open(Tag.Input); h.Set(Attr.Type, "radio"); h.Set(Attr.NameOf, "colour"); h.Set(Attr.Value, colour?.ToString(CultureInfo.InvariantCulture) ?? ""); if (pick.Colour == colour) h.Flag(Attr.Checked);
        if (colour is { } n) h.Set(Attr.AriaLabel, h.Plain("start.own.colour_n").Replace("{n}", n.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal));
        h.Close(Tag.Input);
        h.Open(Tag.Span); if (colour is null) h.T("start.own.colour_auto"); h.Close(Tag.Span);
        h.Close(Tag.Label);
    }

    private static void Hidden(ref Html h, string name, string value)
    {
        h.Open(Tag.Input); h.Set(Attr.Type, "hidden"); h.Set(Attr.NameOf, name); h.Set(Attr.Value, value); h.Close(Tag.Input);
    }
}

/// <summary>The same window for a card that is not put together: its title, the choices of its kind and beside them the card itself (<paramref name="card"/>). The script and the key "Vorschau" of <see cref="StartWindow"/> serve it too.</summary>
internal sealed class StartSetWindow(BoardItem item, IComponent card, string action, string back) : IComponent
{
    // the name of a choice in the post
    public const string Setting = "s.";

    public void Write(ref Html h)
    {
        var body = new Piece((ref Html w) => new Form(action, new Piece(Fields)) { Id = StartWindow.FormId, Layout = "" }.Write(ref w));
        new DialogCard("start.settings", back, [body], [],
            [new LinkButton(back, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("common.save", ButtonKind.Primary) { FormId = StartWindow.FormId, IconName = Ic.Check, Name = "do", Value = "own-apply" }], 'l') { Over = true }.Write(ref h);
    }

    private void Fields(ref Html h)
    {
        var kind = BoardLayout.Find(item.Kind)!;
        h.Open(Tag.Div); h.Class("sp-make"u8);
        h.Open(Tag.Div); h.Class("sp-make-choices"u8);
        foreach (var s in kind.Settings)
        {
            StartWindow.Group(ref h, Setting + s.Key, "start.set." + s.Key, true);
            foreach (var v in s.Values) StartWindow.Pick(ref h, "radio", Setting + s.Key, v, s.Key == "days" ? "calendar" : "list", h.Plain("start.set." + s.Key + "." + v), BoardLayout.Setting(item, s.Key) == v);
            StartWindow.EndGroup(ref h);
        }
        if (kind.Titled) new FormControl("title", "start.f.title", FormState.New(), maxLength: BoardLayout.MaxTitle, start: item.Title ?? "").Placeholder("form.placeholder_value", ("value", h.Plain("start.w." + item.Kind))).Write(ref h);
        h.Close(Tag.Div);

        h.Open(Tag.Div); h.Class("sp-make-view"u8);
        h.Open(Tag.Span); h.Class("field-label"u8); h.T("start.own.preview"); h.Close(Tag.Span);
        h.Open(Tag.Div); h.Class("sp-make-card"u8); h.Set(StartWindow.Data_("part"), "picture"); h.Set(Attr.Of("aria-live"), "polite");
        h.Open(Tag.Div); h.Flag(Attr.Of("inert")); card.Write(ref h); h.Close(Tag.Div);
        h.Close(Tag.Div);
        h.Open(Tag.Div); h.Class("sp-make-again"u8); new Button("start.own.again", ButtonKind.Tonal) { Name = "do", Value = "own", IconName = Ic.Refresh }.Write(ref h); h.Close(Tag.Div);
        h.Close(Tag.Div);
        h.Close(Tag.Div);
    }
}
