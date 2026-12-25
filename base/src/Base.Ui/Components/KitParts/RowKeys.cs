using System.Globalization;
using System.Text;

namespace Base.Ui;

/// <summary>
/// The actions at the end of a <see cref="ListRow"/>: as many as keys as the ROW has room for, the rest in one "⋯" (decision 1071). The first is the main key and always a key; the others follow in order, each only once the row is wide enough that
/// the name keeps at least about 14rem. The server writes every action both as a key and as a line of the menu; the row's width (a container query, no script) shows exactly one of the two, so nothing is read twice and the first picture is right.
/// When every action stands as a key there is no "⋯"; one action alone is always a key. A dangerous action stays in the "⋯" at every width when there is more than one other action (<see cref="DangerInMenu"/>). On a phone: the main key round
/// (with an icon), the rest in the "⋯", a sheet with the row's name. Give it as the row's one end. Actions are <see cref="MenuItem.Link"/> or <see cref="MenuItem.Post"/> with a text key.
/// </summary>
public sealed class RowKeys : IComponent
{
    // the widths of a row (rem) at which one more key may show (RowFit.css has a rule for each)
    private static readonly int[] Steps = [24, 28, 32, 36, 40, 44, 48, 56, 64, 72, 80];

    // what stands in a row beside the keys: the name's least width, the tile and the row's padding and gaps; the "⋯"
    private const double Name = 14, Frame = 4.5, More = 3, Gap = 0.25;

    private readonly string? _rowName;
    private readonly MenuItem[] _actions;

    /// <summary><paramref name="rowName"/> is the name of the row (words of data): the first line of the sheet on a phone; null when the name is a text of the app (<see cref="NameKey"/>).</summary>
    public RowKeys(string? rowName, MenuItem main, params MenuItem[] more)
    {
        _rowName = rowName;
        _actions = [main, .. more];
        foreach (var a in _actions)
            if (a.Kind is not (MenuKind.Link or MenuKind.Post) || a.TextKey is null || a.Disabled)
                throw new ArgumentException("An action of a row is a link or a post with a text key, one that can be used.", nameof(more));
    }

    /// <summary>The name of the row as a text key, where it is not data.</summary>
    public string? NameKey { get; init; }

    /// <summary>The look of the main key; the default is the outline key. A dangerous action is a quiet red key wherever it stands.</summary>
    public ButtonKind Kind { get; init; } = ButtonKind.Outline;

    /// <summary>A dangerous action stays in the "⋯" at every width. null (the default): when there is more than one other action.</summary>
    public bool? DangerInMenu { get; init; }

    public void Write(ref Html h)
    {
        h.Use("c/RowFit.css");
        var at = Widths(h.Texts);
        h.Open(Tag.Span); h.Class("rks"u8);
        Key(ref h, _actions[0], _actions[0].Danger ? ButtonKind.QuietDanger : Kind);
        for (var i = 1; i < _actions.Length; i++)
        {
            if (at[i] is not { } step) continue;
            h.Open(Tag.Span); h.Class("rks-k"u8); h.Class("rks-k" + step.ToString(CultureInfo.InvariantCulture));
            Key(ref h, _actions[i], _actions[i].Danger ? ButtonKind.QuietDanger : ButtonKind.Quiet);
            h.Close(Tag.Span);
        }
        if (_actions.Length > 1)
        {
            var rest = _actions[1..];
            var classes = new string?[rest.Length];
            var all = true;
            var last = 0;
            for (var i = 0; i < rest.Length; i++)
            {
                if (at[i + 1] is not { } step) { all = false; continue; }
                classes[i] = "rks-m" + step.ToString(CultureInfo.InvariantCulture);
                last = step;
            }
            h.Open(Tag.Span); h.Class("rks-more"u8); h.Class("row-more"u8); if (all) h.Class("rks-m" + last.ToString(CultureInfo.InvariantCulture));
            new Menu("table.row_menu", rest) { RowName = _rowName ?? (NameKey is not null && h.Texts.TryGet(NameKey, out var name) ? Encoding.UTF8.GetString(name) : null), KeyClasses = "sm", LineClasses = classes }.Write(ref h);
            h.Close(Tag.Span);
        }
        h.Close(Tag.Span);
    }

    // per action the least width of the row (rem) from which it stands as a key; null: it stays in the "⋯" (the main key has none)
    private int?[] Widths(TextSet texts)
    {
        var at = new int?[_actions.Length];
        var dangerStays = DangerInMenu ?? _actions.Count(a => !a.Danger) > 1;
        var keys = Width(texts, _actions[0]);
        var left = _actions.Length - 1;
        for (var i = 1; i < _actions.Length; i++)
        {
            if (_actions[i].Danger && dangerStays) continue;
            keys += Gap + Width(texts, _actions[i]);
            left--;
            var need = Frame + Name + keys + (left > 0 ? More : 0);
            var step = Array.Find(Steps, s => s >= need);
            if (step == 0) break;      // no row is that wide: it and what follows stay in the menu
            at[i] = step;
        }
        return at;
    }

    // the width of a small key, estimated from the length of its words in the person's language
    private static double Width(TextSet texts, in MenuItem a)
    {
        var chars = texts.TryGet(a.TextKey!, out var words) ? Encoding.UTF8.GetCharCount(words) : a.TextKey!.Length;
        return (a.IconName is null ? 1.75 : 3) + chars * 0.43;
    }

    private static void Key(ref Html h, in MenuItem a, ButtonKind kind)
    {
        var round = a.IconName is not null;
        if (a.Kind == MenuKind.Link)
            new LinkButton(a.Target!, a.TextKey!, kind) { IconName = a.IconName, NewTab = a.NewTab, InDesk = a.InDesk, Dialog = a.Dialog, Mini = true, PhoneRound = round }.Write(ref h);
        else
            new PostButton(a.Target!, a.TextKey!) { Kind = kind, IconName = a.IconName, Fields = a.Fields ?? [], Mini = true, PhoneRound = round, Form = PartForm.A }.Write(ref h);
    }
}
