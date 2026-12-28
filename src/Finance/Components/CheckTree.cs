using Base.Ui;
using Base.Web;

namespace Finance.Pages;

/// <summary>
/// One group of a <see cref="CheckTree"/>: its own box (<paramref name="Value"/>, null: the head only turns its rows), its name as a key or a text, and the rows under it. A head is a dash while only some of its rows are ticked.
/// </summary>
internal sealed record CheckGroup(string? Value, string? TextKey, string? Text, bool On, IReadOnlyList<CheckRow> Rows)
{
    public string? Icon { get; init; }
    public int Cat { get; init; }
    /// <summary>The group stands open at first.</summary>
    public bool Open { get; init; }
    /// <summary>What stands at the end of the head: its sum.</summary>
    public string? End { get; init; }
}

/// <summary>
/// Check boxes in groups that fold open: the box stands first and close to its name, the head turns all of its rows, a head with some of them shows a dash (<c>CheckTree.js</c>). Real check boxes in a form: without script each box
/// says what it says. With <see cref="Limited"/> the list has a height of its own and scrolls by itself, so what follows it stays in reach however many rows there are.
/// </summary>
internal sealed class CheckTree(string groupName, string rowName, string labelKey, FormState state, IReadOnlyList<CheckGroup> groups) : IComponent
{
    public bool Limited { get; init; }

    public void Write(ref Html h)
    {
        h.Use("p/CheckTree.css");
        h.Use("p/CheckTree.js");
        var error = state.Error(rowName);
        h.Open(Tag.Div); h.Class("ck"u8);
        h.Open(Tag.Span); h.Class("field-label"u8); h.T(labelKey); h.Close(Tag.Span);
        h.Open(Tag.Div); h.Class("ck-list"u8); if (Limited) { h.Class("ck-limited"u8); h.Set(Attr.Tabindex, "0"); } h.Set(Attr.Role, "group"); h.AttrT(Attr.AriaLabel, labelKey);
        foreach (var g in groups)
        {
            // a group without a head of its own: its rows stand in the list
            if (g.TextKey is null && g.Text is null) { foreach (var r in g.Rows) Row(ref h, rowName, r, r.On, false); continue; }
            var on = g.Rows.Count(r => r.On);
            var partly = g.On && on < g.Rows.Count && on > 0;
            var head = new CheckRow(g.Value ?? "", g.TextKey, Text: g.Text, End: g.End, Icon: g.Icon) { Cat = g.Cat };
            if (g.Rows.Count == 0) { Row(ref h, groupName, head, g.On, false, head: true); continue; }
            h.Open(Tag.Details); h.Class("ck-group"u8); if (g.Open) h.Flag(Attr.Open);
            h.Open(Tag.Summary);
            Row(ref h, g.Value is null ? "" : groupName, head, g.On && on > 0, partly, head: true);
            Base.Ui.Icon.WriteSmall(ref h, Ic.Down, "ck-fold");
            h.Close(Tag.Summary);
            h.Open(Tag.Div); h.Class("ck-rows"u8);
            foreach (var r in g.Rows) Row(ref h, rowName, r, r.On, false);
            h.Close(Tag.Div);
            h.Close(Tag.Details);
        }
        h.Close(Tag.Div);
        if (error is not null) { h.Open(Tag.P); h.Class("field-error"u8); Base.Ui.Icon.WriteSmall(ref h, Ic.Alert); h.Open(Tag.Span); h.T("form.error." + error); h.Close(Tag.Span); h.Close(Tag.P); }
        h.Close(Tag.Div);
    }

    private static void Row(ref Html h, string name, in CheckRow r, bool on, bool partly, bool head = false)
    {
        h.Open(Tag.Label); h.Class("check"u8); h.Class("ck-row"u8); if (head) h.Class("ck-head"u8);
        h.Open(Tag.Input); h.Set(Attr.Type, "checkbox"); if (partly) h.Class("ck-part"u8); if (name.Length > 0) { h.Set(Attr.NameOf, name); h.Set(Attr.Value, r.Value); } if (on) h.Flag(Attr.Checked);
        if (r.Icon is not null) new Avatar(r.Text ?? h.Plain(r.TextKey!)) { IconName = r.Icon, Cat = r.Cat ?? 0, Square = true }.Write(ref h);
        h.Open(Tag.Span); h.Class("ck-name"u8);
        h.Open(Tag.Span); if (r.TextKey is not null) h.T(r.TextKey); else h.Text(r.Text ?? ""); h.Close(Tag.Span);
        if (r.Sub is not null) { h.Open(Tag.Span); h.Class("ck-sub"u8); h.Text(r.Sub); h.Close(Tag.Span); }
        h.Close(Tag.Span);
        if (r.End is not null) { h.Open(Tag.Span); h.Class("ck-end"u8); h.Text(r.End); h.Close(Tag.Span); }
        h.Close(Tag.Label);
    }
}
