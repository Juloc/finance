using System.Globalization;
using Base.Ui;
using Base.Service;
using Finance.Start;

namespace Finance.Pages;

/// <summary>One card of a <see cref="CardGrid"/>: its name, what it shows and where it stands on each device (null: not there).</summary>
internal sealed record GridCard(string Id, string Name, IComponent? Body, BoardItem? Pc, BoardItem? Phone)
{
    /// <summary>The window with what the card shows; null: nothing to choose.</summary>
    public string? EditHref { get; init; }
}

/// <summary>
/// The cards of Start, each at the place it was put (<see cref="BoardGrid"/>): four columns on a computer, two on a phone, one markup for both, the places by classes. With less room than four columns need, the cards follow each other in two.
/// </summary>
internal sealed class CardGrid(IReadOnlyList<GridCard> cards) : IComponent
{
    public const string Css = "p/CardGrid.css";

    private static string Of(string name, int n) => "gr-" + name + n.ToString(CultureInfo.InvariantCulture);

    public static void Place(ref Html h, BoardItem at, string device)
    {
        h.Class(Of(device + "r", at.Row!.Value + 1)); h.Class(Of(device + "c", at.Col!.Value + 1)); h.Class(Of(device + "w", at.Width));
        if (at.Height is { } height) { h.Class("gr-" + device + "high"); h.Class(Of(device + "h", height)); }
    }

    public void Write(ref Html h)
    {
        h.Use(Css);
        h.Open(Tag.Div); h.Class("gr-room"u8);
        h.Open(Tag.Div); h.Class("gr"u8); h.Class("gr-view"u8);
        var phone = cards.Where(c => c.Phone is not null).OrderBy(c => c.Phone!.Row).ThenBy(c => c.Phone!.Col).ToList();
        foreach (var c in cards.OrderBy(c => c.Pc is null).ThenBy(c => c.Pc?.Row).ThenBy(c => c.Pc?.Col))
        {
            h.Open(Tag.Div); h.Class("gr-card"u8);
            if (c.Pc is { } pc) Place(ref h, pc, ""); else h.Class("gr-nowide"u8);
            if (c.Phone is { } small) { Place(ref h, small, "p"); h.Class(Of("o", phone.IndexOf(c) + 1)); } else h.Class("gr-nophone"u8);
            c.Body?.Write(ref h);
            h.Close(Tag.Div);
        }
        h.Close(Tag.Div);
        h.Close(Tag.Div);
    }
}

/// <summary>One card of the store: its kind, its name, how wide it comes, the card itself with the person's figures, and whether one is on the board already.</summary>
internal sealed record StoreCard(string Kind, string Name, int Width, IComponent Body, bool There);

/// <summary>
/// Arranging the cards on the page itself: a card is dragged (a finger holds it first) and the others make room at once, its edges and its corner make it wider, narrower, higher or lower (a finger has keys for the width too), it goes away with a key and its content opens in a window. The store beside
/// the board holds every card as it will look, with a search; one is dragged in or added with its key. Every change is one post of <c>do</c> and is kept at once (<c>CardGrid.js</c>); without script the same forms and four keys that move a
/// card do it. The store is a drawer, on a phone a sheet from the bottom.
/// </summary>
internal sealed class CardGridEdit(IReadOnlyList<GridCard> cards, IReadOnlyList<StoreCard> store, bool phone, string ownHref) : IComponent
{
    private static readonly Attr Id = Attr.Data("id"), Name = Attr.Data("name"), Row = Attr.Data("row"), Col = Attr.Data("col"), Width = Attr.Data("w"), Height = Attr.Data("h"), Pull = Attr.Data("pull"), Kind = Attr.Data("kind"), Device = Attr.Data("device"), Close = Attr.Data("ge-close"),
        Find = Attr.Data("ge-find"), Token = Attr.Data("token"), Moved = Attr.Data("moved"), Sized = Attr.Data("sized"), Inert = Attr.Of("inert");

    private string Wire => phone ? "phone" : "pc";

    public void Write(ref Html h)
    {
        h.Use(CardGrid.Css); h.Use("p/CardGrid.js");
        h.Open(Tag.Div); h.Class("ge"u8); h.Class(phone ? "ge-phone" : "ge-pc"); h.Set(Device, Wire); h.AttrT(Moved, "start.moved"); h.AttrT(Sized, "start.sized");
        if (h.FormToken is { } token) h.Set(Token, token);
        h.Open(Tag.Div); h.Class("ge-frame"u8);
        h.Open(Tag.Div); h.Class("gr"u8); h.Class("ge-board"u8);
        foreach (var c in cards.OrderBy(c => At(c).Row).ThenBy(c => At(c).Col)) Card(ref h, c, At(c));
        h.Close(Tag.Div);
        h.Close(Tag.Div);
        Store(ref h);
        h.Close(Tag.Div);
    }

    private BoardItem At(GridCard c) => (phone ? c.Phone : c.Pc)!;

    private void Card(ref Html h, GridCard c, BoardItem at)
    {
        h.Open(Tag.Div); h.Class("gr-card"u8); h.Class("ge-card"u8); CardGrid.Place(ref h, at, "");
        h.Set(Id, c.Id); h.Set(Name, c.Name); Number(ref h, Row, at.Row!.Value); Number(ref h, Col, at.Col!.Value); Number(ref h, Width, at.Width); Number(ref h, Height, at.Height ?? 0); h.Set(Attr.Tabindex, "0"); h.Set(Attr.Role, "group"); h.Set(Attr.AriaLabel, c.Name);
        h.Open(Tag.Div); h.Class("ge-tools"u8);
        Form(ref h, "width", c.Id, "ge-sizes");
        foreach (var (key, width) in phone ? new[] { ("s", 1), ("l", 2) } : [("s", 1), ("m", 2), ("l", 4)])
        {
            h.Open(Tag.Button); h.Class("ge-size"u8); h.Set(Attr.Type, "submit"); h.Set(Attr.NameOf, "width"); Number(ref h, Attr.Value, width); h.Set(Attr.AriaPressed, at.Width == width ? "true" : "false");
            h.AttrT(Attr.AriaLabel, "start.size_" + key); h.AttrT(Attr.Title, "start.size_" + key); h.T("start.size_" + key + ".short");
            h.Close(Tag.Button);
        }
        h.Close(Tag.Form);
        Form(ref h, "step", c.Id, "ge-steps");
        Step(ref h, "left", Ic.Left); Step(ref h, "right", Ic.Right); Step(ref h, "up", Ic.Up); Step(ref h, "down", Ic.Down);
        h.Close(Tag.Form);
        if (c.EditHref is { } edit) { h.Open(Tag.A); h.Class("ge-key"u8); h.Set(Attr.Href, edit); h.AttrT(Attr.AriaLabel, "start.card_edit", ("name", c.Name)); h.AttrT(Attr.Title, "start.card_edit", ("name", c.Name)); Icon.Write(ref h, Ic.Edit); h.Close(Tag.A); }
        Form(ref h, "remove", c.Id, null);
        h.Open(Tag.Button); h.Class("ge-key"u8); h.Set(Attr.Type, "submit"); h.AttrT(Attr.AriaLabel, "start.card_remove", ("name", c.Name)); h.AttrT(Attr.Title, "start.card_remove", ("name", c.Name)); Icon.Write(ref h, Ic.X); h.Close(Tag.Button);
        h.Close(Tag.Form);
        h.Close(Tag.Div);
        h.Open(Tag.Div); h.Class("ge-body"u8); h.Flag(Inert); h.Open(Tag.Div); c.Body?.Write(ref h); h.Close(Tag.Div); h.Close(Tag.Div);
        // its edges and its corner change the size
        foreach (var pull in new[] { "w", "h", "wh" }) { h.Open(Tag.Span); h.Class("ge-pull"u8); h.Class("ge-pull-" + pull); h.Set(Pull, pull); h.Set(Attr.AriaHidden, "true"); h.Close(Tag.Span); }
        h.Close(Tag.Div);
    }

    private static void Step(ref Html h, string to, string icon)
    {
        h.Open(Tag.Button); h.Class("ge-key"u8); h.Set(Attr.Type, "submit"); h.Set(Attr.NameOf, "to"); h.Set(Attr.Value, to); h.AttrT(Attr.AriaLabel, "start.step_" + to); Icon.Write(ref h, icon); h.Close(Tag.Button);
    }

    private void Store(ref Html h)
    {
        h.Open(Tag.Section); h.Class("ge-store"u8); h.Set(Attr.Id, "ge-store"); h.AttrT(Attr.AriaLabel, "start.store");
        h.Open(Tag.Div); h.Class("ge-store-head"u8);
        h.Open(Tag.H2); h.T("start.store"); h.Close(Tag.H2);
        h.Open(Tag.Input); h.Class("input"u8); h.Set(Attr.Type, "search"); h.Flag(Find); h.AttrT(Attr.Placeholder, "start.store_find"); h.AttrT(Attr.AriaLabel, "start.store_find"); h.Close(Tag.Input);
        new LinkButton(ownHref, "start.store_own", ButtonKind.Tonal) { IconName = Ic.Plus }.Write(ref h);
        h.Open(Tag.Button); h.Class("btn"u8); h.Class("icon-only"u8); h.Class("ghost"u8); h.Class("ge-close"u8); h.Set(Attr.Type, "button"); h.Flag(Close); h.AttrT(Attr.AriaLabel, "common.close"); Icon.Write(ref h, Ic.X); h.Close(Tag.Button);
        h.Close(Tag.Div);
        h.Open(Tag.Div); h.Class("ge-store-list"u8);
        foreach (var s in store.OrderBy(s => s.There))
        {
            h.Open(Tag.Div); h.Class("ge-offer"u8); h.Set(Kind, s.Kind); h.Set(Name, s.Name); Number(ref h, Width, s.Width);
            h.Open(Tag.Div); h.Class("ge-offer-head"u8);
            h.Open(Tag.Span); h.Open(Tag.B); h.Text(s.Name); h.Close(Tag.B); if (s.There) { h.Open(Tag.Span); h.T("start.store_there"); h.Close(Tag.Span); } h.Close(Tag.Span);
            Form(ref h, "add", null, null);
            Hidden(ref h, "kind", s.Kind);
            h.Open(Tag.Button); h.Class("ge-key"u8); h.Class("ge-add"u8); h.Set(Attr.Type, "submit"); h.AttrT(Attr.AriaLabel, "start.store_add", ("name", s.Name)); h.AttrT(Attr.Title, "start.store_add", ("name", s.Name)); Icon.Write(ref h, Ic.Plus); h.Close(Tag.Button);
            h.Close(Tag.Form);
            h.Close(Tag.Div);
            h.Open(Tag.Div); h.Class("ge-body"u8); h.Flag(Inert); h.Open(Tag.Div); s.Body.Write(ref h); h.Close(Tag.Div); h.Close(Tag.Div);
            h.Close(Tag.Div);
        }
        h.Open(Tag.P); h.Class("ge-none"u8); h.Flag(Attr.Hidden); h.T("picklist.nothing"); h.Close(Tag.P);
        h.Close(Tag.Div);
        h.Close(Tag.Section);
    }

    private static void Number(ref Html h, Attr attr, int n) => h.Set(attr, n.ToString(CultureInfo.InvariantCulture));

    private void Form(ref Html h, string what, string? id, string? css)
    {
        h.Open(Tag.Form); if (css is not null) h.Class(css); h.Set(Attr.Method, "post"); h.Set(Attr.Action, "/");
        if (h.FormToken is { } token) Hidden(ref h, RequestChecks.TokenField, token);
        Hidden(ref h, "do", what); Hidden(ref h, "device", Wire);
        if (id is not null) Hidden(ref h, "id", id);
    }

    private static void Hidden(ref Html h, string name, string value)
    {
        h.Open(Tag.Input); h.Set(Attr.Type, "hidden"); h.Set(Attr.NameOf, name); h.Set(Attr.Value, value); h.Close(Tag.Input);
    }
}
