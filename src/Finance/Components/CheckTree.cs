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
/// Check boxes as raised rows in a tray, in groups that fold open (PAGES.md): the box stands first and close to its sign and name, the head's box turns all of its rows, a head with some of them shows a dash (<c>CheckTree.js</c>). The
/// whole head opens the group, the browser's own <c>details</c>. Nothing in the list scrolls by itself: that is for the place it stands in.
/// </summary>
internal sealed class CheckTree(string groupName, string rowName, string labelKey, FormState state, IReadOnlyList<TickGroup> groups) : IComponent
{
    /// <summary>The heading over the list; false: the card it stands in has the same one.</summary>
    public bool Titled { get; init; } = true;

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
            if (g.Mark is null) { foreach (var r in g.Rows) Row(ref h, rowName, r); h.Close(Tag.Div); continue; }
            var name = g.Value is null ? "" : groupName;
            if (g.Rows.Count == 0) { Row(ref h, name, new Tick(g.Value ?? "", g.Text, g.On, g.Mark)); h.Close(Tag.Div); continue; }
            var on = g.Rows.Count(r => r.On);
            h.Open(Tag.Label); h.Class("check"u8); h.Class("ck-all"u8); Box(ref h, name, g.Value ?? "", g.On && on > 0, g.On && on > 0 && on < g.Rows.Count, g.Text); h.Close(Tag.Label);
            h.Open(Tag.Details); h.Class("ck-fold"u8);
            h.Open(Tag.Summary); h.Class("ck-row"u8);
            g.Mark.Write(ref h);
            h.Open(Tag.Span); h.Class("ck-name"u8); h.Text(g.Text); h.Close(Tag.Span);
            h.Open(Tag.Span); h.Class("ck-end"u8); h.Text(g.Rows.Count.ToString(CultureInfo.InvariantCulture)); h.Close(Tag.Span); Icon.WriteSmall(ref h, Ic.Down);
            h.Close(Tag.Summary);
            h.Open(Tag.Div); h.Class("ck-rows"u8); foreach (var r in g.Rows) Row(ref h, rowName, r); h.Close(Tag.Div);
            h.Close(Tag.Details);
            h.Close(Tag.Div);
        }
        h.Close(Tag.Div);
        h.Close(Tag.Section);
    }

    private static void Box(ref Html h, string name, string value, bool on, bool partly = false, string? label = null)
    {
        h.Open(Tag.Input); if (partly) h.Class("ck-part"u8); h.Set(Attr.Type, "checkbox"); if (name.Length > 0) { h.Set(Attr.NameOf, name); h.Set(Attr.Value, value); } if (label is not null) h.Set(Attr.AriaLabel, label); if (on) h.Flag(Attr.Checked);
    }

    private static void Row(ref Html h, string name, Tick r)
    {
        h.Open(Tag.Label); h.Class("check"u8); h.Class("ck-row"u8);
        Box(ref h, name, r.Value, r.On);
        r.Mark.Write(ref h);
        h.Open(Tag.Span); h.Class("ck-name"u8);
        h.Open(Tag.Span); h.Text(r.Text); h.Close(Tag.Span);
        if (r.Sub is not null) { h.Open(Tag.Span); h.Class("ck-sub"u8); h.Text(r.Sub); h.Close(Tag.Span); }
        h.Close(Tag.Span);
        if (r.End is not null) { h.Open(Tag.Span); h.Class("ck-end"u8); h.Text(r.End); h.Close(Tag.Span); }
        h.Close(Tag.Label);
    }
}
