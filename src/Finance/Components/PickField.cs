using Base.Ui;
using Base.Web;
using Finance.Categories;
using Finance.Services;

namespace Finance.Pages;

/// <summary>One thing to choose in a <see cref="PickField"/>: a category, an account, a contract. <paramref name="ParentId"/> is the entry it stands under.</summary>
internal sealed record PickEntry(string Id, string Name, IComponent Mark, string? ParentId = null, string? Sub = null)
{
    /// <summary>The name as a text of the app instead (a currency).</summary>
    public string? NameKey { get; init; }
    /// <summary>False: only the heading of what stands under it (a bank over its accounts).</summary>
    public bool Choosable { get; init; } = true;
    /// <summary>Where the entry is changed: the pen at its row.</summary>
    public string? EditHref { get; init; }
    /// <summary>Where one under it is made: the last row of what it holds, or a key at its row while it holds nothing.</summary>
    public string? AddHref { get; init; }
}

/// <summary>
/// Everything one can choose, with a search and what was used last: the inside of the window of a <see cref="PickField"/>, and of a window whose only question is the choice (<see cref="PickWindow"/>). The rows are real radio buttons
/// of the form around them, what holds others folds open as the browser's own <c>details</c>; <c>PickField.js</c> narrows them.
/// </summary>
internal sealed class PickList(string name, IReadOnlyList<PickEntry> entries, string chosen, string labelledBy) : IComponent
{
    /// <summary>From so many on there is a search, as in the lists of the base.</summary>
    private const int SearchFrom = 8;
    private static readonly Attr DataId = Attr.Data("id"), DataTake = Attr.Data("pf-take"), DataFind = Attr.Data("pf-find"), DataSource = Attr.Data("pf-source");

    /// <summary>The words for "none of them", the first row; null: one must be chosen.</summary>
    public string? NoneKey { get; init; }
    public string NoneIcon { get; init; } = Ic.X;
    /// <summary>What was used last, newest first.</summary>
    public IReadOnlyList<string> Recent { get; init; } = [];
    /// <summary>The page that writes the rows anew after one was added or changed over this window.</summary>
    public string? Source { get; init; }

    public void Write(ref Html h)
    {
        h.Use("p/PickField.css"); h.Use("p/PickField.js"); h.Use("p/AccountCards.css");
        if (entries.Count(e => e.Choosable) >= SearchFrom)
        {
            h.Open(Tag.Div); h.Class("search"u8); h.Class("pf-search"u8);
            Icon.Write(ref h, Ic.Search);
            h.Open(Tag.Input); h.Class("input"u8); h.Set(Attr.Type, "search"); h.Flag(DataFind); h.AttrT(Attr.Placeholder, "choose.search"); h.AttrT(Attr.AriaLabel, "choose.search"); h.Set(Attr.Autocomplete, "off");
            h.Close(Tag.Div);
        }
        var recent = Recent.Select(id => entries.FirstOrDefault(e => e.Id == id && e.Choosable)).OfType<PickEntry>().Take(6).ToList();
        if (recent.Count > 0)
        {
            h.Open(Tag.Div); h.Class("pf-recent"u8);
            h.Open(Tag.Span); h.Class("pf-label"u8); h.T("choose.recent"); h.Close(Tag.Span);
            h.Open(Tag.Div); h.Class("pf-chips"u8);
            foreach (var e in recent) { h.Open(Tag.Button); h.Class("pf-chip"u8); h.Set(Attr.Type, "button"); h.Set(DataTake, e.Id); e.Mark.Write(ref h); h.Open(Tag.Span); h.Text(e.Name); h.Close(Tag.Span); h.Close(Tag.Button); }
            h.Close(Tag.Div);
            h.Close(Tag.Div);
        }
        h.Open(Tag.Div); h.Class("pf-list"u8); if (entries.Count(e => e.ParentId is null) > 11) h.Class("long"u8); h.Set(Attr.Role, "radiogroup"); h.Set(Attr.AriaLabelledBy, labelledBy); if (Source is not null) h.Set(DataSource, Source);
        if (NoneKey is not null)
        {
            h.Open(Tag.Div); h.Class("pf-item"u8); h.Class("pf-none"u8);
            h.Open(Tag.Label); h.Class("pf-row"u8); Radio(ref h, "", chosen.Length == 0); Faces.None(ref h, NoneKey, NoneIcon); h.Close(Tag.Label);
            h.Close(Tag.Div);
        }
        var known = entries.Select(e => e.Id).ToHashSet(StringComparer.Ordinal);
        var under = entries.Where(e => e.ParentId is not null).ToLookup(e => e.ParentId, StringComparer.Ordinal);
        foreach (var root in entries.Where(e => e.ParentId is null || !known.Contains(e.ParentId))) Item(ref h, root, under);
        h.Close(Tag.Div);
        h.Open(Tag.P); h.Class("pf-nothing"u8); h.Flag(Attr.Hidden); h.T("choose.nothing"); h.Close(Tag.P);
    }

    private void Radio(ref Html h, string value, bool on)
    {
        h.Open(Tag.Input); h.Class("sr-only"u8); h.Set(Attr.Type, "radio"); h.Set(Attr.NameOf, name); h.Set(Attr.Value, value); if (on) h.Flag(Attr.Checked);
    }

    private bool Holds(PickEntry e, ILookup<string?, PickEntry> under) => under[e.Id].Any(k => k.Id == chosen || Holds(k, under));

    // one entry with its keys and, folded under it, what it holds, however deep
    private void Item(ref Html h, PickEntry e, ILookup<string?, PickEntry> under)
    {
        var kids = under[e.Id].ToList();
        h.Open(Tag.Div); h.Class("pf-item"u8); if (kids.Count > 0) h.Class("pf-group"u8);
        h.Open(Tag.Div); h.Class("pf-head"u8);
        h.Open(e.Choosable ? Tag.Label : Tag.Div); h.Class("pf-row"u8); if (!e.Choosable) h.Class("pf-title"u8); h.Set(DataId, e.Id);
        if (e.Choosable) Radio(ref h, e.Id, e.Id == chosen);
        Faces.Of(ref h, e, e.Sub);
        h.Close(e.Choosable ? Tag.Label : Tag.Div);
        if (kids.Count == 0 && e.AddHref is not null) new PickKey("pf-card", e.AddHref, "category.add_child", Ic.Plus, "ghost") { Only = true }.Write(ref h);
        if (e.EditHref is not null) new PickKey("pf-card", e.EditHref, "common.edit", Ic.Edit, "ghost") { Only = true }.Write(ref h);
        h.Close(Tag.Div);
        if (kids.Count > 0)
        {
            h.Open(Tag.Details); h.Class("pf-fold"u8); if (Holds(e, under)) h.Flag(Attr.Open);
            h.Open(Tag.Summary); h.AttrT(Attr.AriaLabel, "choose.fold", ("name", e.Name));
            h.Open(Tag.Span); h.Text(kids.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)); h.Close(Tag.Span); Icon.WriteSmall(ref h, Ic.Down);
            h.Close(Tag.Summary);
            h.Open(Tag.Div); h.Class("pf-kids"u8);
            foreach (var k in kids) Item(ref h, k, under);
            if (e.AddHref is not null) new PickKey("pf-card", e.AddHref, "choose.new_in", Ic.Plus, "ghost") { Name = e.Name }.Write(ref h);
            h.Close(Tag.Div);
            h.Close(Tag.Details);
        }
        h.Close(Tag.Div);
    }
}

/// <summary>What stands for one entry: its sign, its name and a quiet second line.</summary>
internal static class Faces
{
    public static void Of(ref Html h, PickEntry e, string? sub)
    {
        e.Mark.Write(ref h);
        h.Open(Tag.Span); h.Class("pf-name"u8);
        h.Open(Tag.Span); if (e.NameKey is { } key) h.T(key); else h.Text(e.Name.Length > 0 ? e.Name : e.Id); h.Close(Tag.Span);
        if (!string.IsNullOrEmpty(sub)) { h.Open(Tag.Span); h.Class("pf-sub"u8); h.Text(sub); h.Close(Tag.Span); }
        h.Close(Tag.Span);
    }

    public static void None(ref Html h, string key, string icon)
    {
        new Avatar(h.Plain(key)) { IconName = icon, Square = true }.Write(ref h);
        h.Open(Tag.Span); h.Class("pf-name"u8); h.Open(Tag.Span); h.T(key); h.Close(Tag.Span); h.Close(Tag.Span);
    }
}

/// <summary>A key that only the script of the window listens to (<paramref name="does"/>): the form it stands in is not sent by it.</summary>
internal sealed class PickKey(string does, string value, string textKey, string icon, string kind) : IComponent
{
    /// <summary>Only the icon; the word is for a screen reader.</summary>
    public bool Only { get; init; }
    /// <summary>The name the word of the key says (<c>{name}</c>).</summary>
    public string? Name { get; init; }

    public void Write(ref Html h)
    {
        h.Open(Tag.Button); h.Class("btn"u8); h.Class(kind); if (Only) h.Class("icon-only"u8); h.Set(Attr.Type, "button"); h.Set(Attr.Data(does), value); if (Only) h.AttrT(Attr.AriaLabel, textKey);
        Icon.WriteSmall(ref h, icon);
        if (!Only) { h.Open(Tag.Span); if (Name is null) h.T(textKey); else h.T(textKey, ("name", Name)); h.Close(Tag.Span); }
        h.Close(Tag.Button);
    }
}

/// <summary>
/// The field that chooses one of many things (PAGES.md), the same for a category, an account and a contract: it shows the chosen one with its sign, and a press opens a window with the <see cref="PickList"/>. The window stands in the form,
/// so what is chosen is sent like any other field.
/// </summary>
internal sealed class PickField(string name, string labelKey, FormState state, IReadOnlyList<PickEntry> entries, string start = "") : IComponent
{
    public string? NoneKey { get; init; }
    public string NoneIcon { get; init; } = Ic.X;
    public IReadOnlyList<string> Recent { get; init; } = [];
    /// <summary>The page that makes a new one, as a window over this one, and its words.</summary>
    public string? NewHref { get; init; }
    public string NewKey { get; init; } = "choose.new";
    public string? Source { get; init; }
    public string? HintKey { get; init; }

    public void Write(ref Html h)
    {
        h.Use("p/PickField.css"); h.Use("p/PickField.js"); h.Use("c/DialogSheet.css"); h.Use("c/DialogFoot.css");
        var chosen = state.Value(name, start);
        var now = entries.FirstOrDefault(e => e.Id == chosen);
        if (now is null) chosen = "";
        var error = state.Error(name);
        var label = "pf-" + name;
        h.Open(Tag.Div); h.Class("pf"u8);
        h.Open(Tag.Span); h.Class("pf-label"u8); h.Set(Attr.Id, label); h.T(labelKey); h.Close(Tag.Span);
        if (entries is [{ Choosable: true } only] && NoneKey is null && NewHref is null && error is null)
        {
            // nothing to choose: it stands there and is sent
            h.Open(Tag.Div); h.Class("pf-key"u8); h.Class("one"u8); h.Open(Tag.Span); h.Class("pf-now"u8); Faces.Of(ref h, only, only.Sub); h.Close(Tag.Span); h.Close(Tag.Div);
            new HiddenField(name, only.Id).Write(ref h);
            if (HintKey is not null) { h.Open(Tag.P); h.Class("field-hint"u8); h.T(HintKey); h.Close(Tag.P); }
            h.Close(Tag.Div);
            return;
        }
        h.Open(Tag.Button); h.Class("pf-key"u8); h.Set(Attr.Type, "button"); h.Flag(Attr.Data("pf-open")); h.Set(Attr.AriaHasPopup, "dialog"); h.Set(Attr.AriaLabelledBy, label + " " + label + "-now"); if (error is not null) h.Set(Attr.AriaInvalid, "true");
        h.Open(Tag.Span); h.Class("pf-now"u8); h.Set(Attr.Id, label + "-now");
        if (now is not null) Faces.Of(ref h, now, now.ParentId is { } p && entries.FirstOrDefault(x => x.Id == p) is { Choosable: true } parent ? parent.Name : now.Sub);
        else if (NoneKey is not null) Faces.None(ref h, NoneKey, NoneIcon);
        else { h.Open(Tag.Span); h.Class("pf-name"u8); h.Class("empty"u8); h.T("choose.choose"); h.Close(Tag.Span); }
        h.Close(Tag.Span);
        Icon.WriteSmall(ref h, Ic.Down);
        h.Close(Tag.Button);
        if (error is not null) { h.Open(Tag.P); h.Class("field-error"u8); Icon.WriteSmall(ref h, Ic.Alert); h.Open(Tag.Span); h.T("form.error." + error); h.Close(Tag.Span); h.Close(Tag.P); }
        else if (HintKey is not null) { h.Open(Tag.P); h.Class("field-hint"u8); h.T(HintKey); h.Close(Tag.P); }

        h.Open(Tag.Dialog); h.Class("sheet"u8); h.Class("blocking"u8); h.Class("size-l"u8); h.Class("pf-win"u8); h.Set(Attr.AriaLabelledBy, label + "-title");
        h.Open(Tag.Div); h.Class("sheet-head"u8);
        h.Open(Tag.H2); h.Class("sheet-title"u8); h.Set(Attr.Id, label + "-title"); h.T(labelKey); h.Close(Tag.H2);
        new PickKey("pf-close", "", "common.close", Ic.X, "ghost") { Only = true }.Write(ref h);
        h.Close(Tag.Div);
        h.Open(Tag.Div); h.Class("sheet-body"u8); h.Class("pf-body"u8);
        new PickList(name, entries, chosen, label + "-title") { NoneKey = NoneKey, NoneIcon = NoneIcon, Recent = Recent, Source = Source }.Write(ref h);
        h.Close(Tag.Div);
        if (NewHref is not null)
        {
            h.Open(Tag.Div); h.Class("sheet-foot"u8);
            h.Open(Tag.Div); h.Class("sheet-foot-end"u8); new PickKey("pf-card", NewHref, NewKey, Ic.Plus, "go").Write(ref h); h.Close(Tag.Div);
            h.Close(Tag.Div);
        }
        h.Close(Tag.Dialog);
        h.Close(Tag.Div);
    }
}

/// <summary>A window whose only question is which category: a press on one sends the form, so there is no key for it. "New category" is always in reach at the foot.</summary>
internal static class PickWindow
{
    /// <param name="fields">What travels with the choice.</param>
    /// <param name="top">What stands over the list: a sentence, or the box "do so from now on" (<see cref="Always"/>).</param>
    public static DialogCard Category(string titleKey, string action, string back, string name, IReadOnlyList<ChoiceCategory> all, IEnumerable<(string Name, string Value)> fields, string? chosen = null, IReadOnlyList<Guid>? recent = null,
        string? noneKey = null, bool canAdd = true, IComponent? top = null) => new(titleKey, back,
        [new Form(action, [.. fields.Select(f => (IComponent)new HiddenField(f.Name, f.Value)), .. top is null ? Array.Empty<IComponent>() : [top],
            new PickList(name, Picks.Categories(all, chosen), chosen ?? "", "sheet-title") { NoneKey = noneKey, NoneIcon = Sym.Tag, Recent = [.. (recent ?? []).Select(x => x.ToString())], Source = Picks.CategorySource }]) { Layout = "pf-form" }],
        [],
        [.. canAdd ? [new PickKey("pf-card", "/categories/new", "category.new", Ic.Plus, "go")] : new IComponent[] { new LinkButton(back, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X } }], 'l');

    /// <summary>The box over the list, posted as <c>always</c>.</summary>
    public static IComponent Always(string key) => new Piece((ref Html h) =>
    {
        h.Open(Tag.Label); h.Class("check"u8); h.Class("pf-always"u8);
        h.Open(Tag.Input); h.Set(Attr.Type, "checkbox"); h.Set(Attr.NameOf, "always");
        h.Open(Tag.Span); h.T(key); h.Close(Tag.Span);
        h.Close(Tag.Label);
    });
}

/// <summary>The entries of a <see cref="PickField"/> for what the app offers to choose.</summary>
internal static class Picks
{
    public const string CategorySource = "/categories/pick";

    /// <summary>The field for a category: the same in every form, with a new one in reach.</summary>
    public static PickField Category(string name, string labelKey, FormState state, IReadOnlyList<ChoiceCategory> all, Guid? chosen, string? noneKey = "contract.no_category", IReadOnlyList<Guid>? recent = null, string? hintKey = null) =>
        new(name, labelKey, state, Categories(all, chosen?.ToString()), chosen?.ToString() ?? "")
        { NoneKey = noneKey, NoneIcon = Sym.Tag, Recent = [.. (recent ?? []).Select(x => x.ToString())], NewHref = "/categories/new", NewKey = "category.new", Source = CategorySource, HintKey = hintKey };

    /// <summary>The field for an account.</summary>
    public static PickField Account(string name, string labelKey, FormState state, IReadOnlyList<ChoiceName> accounts, Guid? chosen, string? noneKey = null, string? hintKey = null) =>
        new(name, labelKey, state, Accounts(accounts, chosen?.ToString()), chosen?.ToString() ?? "") { NoneKey = noneKey, NoneIcon = "bank", HintKey = hintKey };

    public static List<PickEntry> Categories(IReadOnlyList<ChoiceCategory> all, string? kept = null)
    {
        var byId = all.ToDictionary(x => x.Id);
        int Depth(ChoiceCategory x) { var n = 1; for (var at = x; n <= CategoryStore.MaxDepth && at.ParentId is { } p && byId.TryGetValue(p, out var up); n++) at = up; return n; }
        return [.. all.Where(x => !x.Archived || x.Id.ToString() == kept).Select(x =>
        {
            var parent = x.ParentId is { } p && byId.TryGetValue(p, out var found) ? found : null;
            var icon = x.Icon ?? parent?.Icon;
            return new PickEntry(x.Id.ToString(), x.Name, new Avatar(x.Name) { IconName = icon is not null && IconSprite.Has(icon) ? icon : null, Cat = (x.Color ?? parent?.Color ?? 9) % 10, Square = true }, x.ParentId?.ToString())
            { EditHref = "/categories/" + x.Id.ToString("D"), AddHref = Depth(x) < CategoryStore.MaxDepth ? "/categories/new?parent=" + x.Id.ToString("D") : null };
        })];
    }

    /// <summary>The person's accounts under their banks; what has no bank (cash, a wallet) stands for itself.</summary>
    public static List<PickEntry> Accounts(IReadOnlyList<ChoiceName> accounts, string? kept = null)
    {
        List<PickEntry> list = [];
        var open = accounts.Where(a => a.Id.ToString() == kept || !(a.Extra ?? "").EndsWith(":hidden", StringComparison.Ordinal)).ToList();
        foreach (var bank in open.GroupBy(a => (a.Bank ?? "").Trim(), StringComparer.OrdinalIgnoreCase).OrderBy(g => g.Key.Length == 0).ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
        {
            // one account of a bank needs no heading over it: the plate says the bank
            var head = bank.Key.Length > 0 && bank.Count() > 1 ? "bank-" + bank.Key : null;
            if (head is not null) list.Add(new PickEntry(head, bank.Key, new BankPlate(bank.Key, true)) { Choosable = false });
            list.AddRange(bank.Select(a => new PickEntry(a.Id.ToString(), a.Name, head is null && bank.Key.Length > 0 ? new BankPlate(bank.Key, true)
                : new Avatar(a.Name) { IconName = AccountRows.KindIcon(a.Kind ?? ""), Cat = head is null ? AccountRows.Colour(a.Id) : BankLook.Tone(bank.Key), Square = true }, head, a.Currency is null or "EUR" ? null : a.Currency)));
        }
        return list;
    }

    public static List<PickEntry> Contracts(IReadOnlyList<ChoiceName> contracts, IReadOnlyList<ChoiceCategory> categories)
    {
        var looks = Categories(categories).ToDictionary(x => x.Id, x => x);
        return [.. contracts.Select(x => new PickEntry(x.Id.ToString(), x.Name, x.Category is { } c && looks.TryGetValue(c.ToString(), out var cat) ? cat.Mark : new Avatar(x.Name) { IconName = Ic.Clock, Cat = AccountRows.Colour(x.Id), Square = true }))];
    }
}
