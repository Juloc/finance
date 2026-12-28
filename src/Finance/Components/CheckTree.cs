using System.Globalization;
using Base.Ui;
using Base.Web;

namespace Finance.Pages;

/// <summary>One box of a <see cref="CheckTree"/> with its sign: what it stands for, a quiet second line and a figure at the end.</summary>
internal sealed record Tick(string Value, string Text, bool On, IComponent Mark, string? Sub = null, string? End = null);

/// <summary>
/// One group of a <see cref="CheckTree"/>: its own box (<paramref name="Value"/>, null: the head only turns its rows), its name and the rows under it. A head is a dash while only some of its rows are ticked. It has no sum: what is folded
/// says how many it holds.
/// </summary>
internal sealed record TickGroup(string? Value, string Text, bool On, IComponent? Mark, IReadOnlyList<Tick> Rows)
{
    /// <summary>A group that is no more than its rows: they stand in the list by themselves.</summary>
    public static TickGroup Plain(Tick row) => new(null, "", true, null, [row]);
}

/// <summary>
/// Check boxes as raised rows in a tray, in groups that fold open (PAGES.md): the box stands first and close to its sign and name, the head turns all of its rows, a head with some of them shows a dash (<c>CheckTree.js</c>). A group that
/// is open scrolls by itself, so what follows it stays in reach however many rows there are. Real check boxes in a form: without script each box says what it says and every group is open.
/// </summary>
internal sealed class CheckTree(string groupName, string rowName, string labelKey, FormState state, IReadOnlyList<TickGroup> groups) : IComponent
{
    /// <summary>The heading over the list; false: the card it stands in has the same one.</summary>
    public bool Titled { get; init; } = true;

    private static readonly Attr Expanded = Attr.Of("aria-expanded"), DataFold = Attr.Data("ck-fold");

    public void Write(ref Html h)
    {
        h.Use("p/CheckTree.css"); h.Use("p/CheckTree.js"); h.Use(AccountCards.Css);
        var error = state.Error(rowName);
        h.Open(Tag.Section); h.Class("ck"u8);
        if (Titled) { h.Open(Tag.H3); h.T(labelKey); h.Close(Tag.H3); }
        if (error is not null) { h.Open(Tag.P); h.Class("field-error"u8); Icon.WriteSmall(ref h, Ic.Alert); h.Open(Tag.Span); h.T("form.error." + error); h.Close(Tag.Span); h.Close(Tag.P); }
        h.Open(Tag.Div); h.Class("ck-list"u8); h.Set(Attr.Role, "group"); h.AttrT(Attr.AriaLabel, labelKey);
        foreach (var g in groups)
        {
            h.Open(Tag.Div); h.Class("ck-group"u8);
            h.Open(Tag.Div); h.Class("ck-head"u8);
            if (g.Mark is null) { foreach (var r in g.Rows) Row(ref h, rowName, r, r.On, false); h.Close(Tag.Div); h.Close(Tag.Div); continue; }
            var on = g.Rows.Count(r => r.On);
            var partly = g.On && on < g.Rows.Count && on > 0;
            Row(ref h, g.Value is null ? "" : groupName, new Tick(g.Value ?? "", g.Text, g.On, g.Mark), g.On && (on > 0 || g.Rows.Count == 0), partly);
            if (g.Rows.Count > 0)
            {
                h.Open(Tag.Button); h.Class("ck-fold"u8); h.Set(Attr.Type, "button"); h.Flag(DataFold); h.AttrT(Attr.AriaLabel, "choose.fold", ("name", g.Text)); h.Set(Expanded, "false");
                h.Open(Tag.Span); h.Text(g.Rows.Count.ToString(CultureInfo.InvariantCulture)); h.Close(Tag.Span); Icon.WriteSmall(ref h, Ic.Down);
                h.Close(Tag.Button);
            }
            h.Close(Tag.Div);
            if (g.Rows.Count > 0) { h.Open(Tag.Div); h.Class("ck-rows"u8); h.Set(Attr.Tabindex, "0"); h.Set(Attr.Role, "group"); h.Set(Attr.AriaLabel, g.Text); foreach (var r in g.Rows) Row(ref h, rowName, r, r.On, false); h.Close(Tag.Div); }
            h.Close(Tag.Div);
        }
        h.Close(Tag.Div);
        h.Close(Tag.Section);
    }

    private static void Row(ref Html h, string name, Tick r, bool on, bool partly)
    {
        h.Open(Tag.Label); h.Class("check"u8); h.Class("ck-row"u8);
        h.Open(Tag.Input); if (partly) h.Class("ck-part"u8); h.Set(Attr.Type, "checkbox"); if (name.Length > 0) { h.Set(Attr.NameOf, name); h.Set(Attr.Value, r.Value); } if (on) h.Flag(Attr.Checked);
        r.Mark.Write(ref h);
        h.Open(Tag.Span); h.Class("ck-name"u8);
        h.Open(Tag.Span); h.Text(r.Text); h.Close(Tag.Span);
        if (r.Sub is not null) { h.Open(Tag.Span); h.Class("ck-sub"u8); h.Text(r.Sub); h.Close(Tag.Span); }
        h.Close(Tag.Span);
        if (r.End is not null) { h.Open(Tag.Span); h.Class("ck-end"u8); h.Text(r.End); h.Close(Tag.Span); }
        h.Close(Tag.Label);
    }
}
