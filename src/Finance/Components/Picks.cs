using Base.Ui;
using Base.Web;
using Finance.Accounts;
using Finance.Banks;
using Finance.Categories;
using Finance.Services;

namespace Finance.Pages;

/// <summary>A window whose only question is which category: a press on one sends the form, so there is no key for it. "New category" is always in reach at the foot.</summary>
internal static class PickWindow
{
    /// <param name="fields">What travels with the choice.</param>
    /// <param name="top">What stands over the list: a sentence, or the box "do so from now on" (<see cref="Always"/>).</param>
    public static DialogCard Category(string titleKey, string action, string back, string name, IReadOnlyList<ChoiceCategory> all, IEnumerable<(string Name, string Value)> fields, string? chosen = null, IReadOnlyList<Guid>? recent = null,
        string? noneKey = null, bool canAdd = true, IComponent? top = null) => new(titleKey, back,
        [new Form(action, [.. fields.Select(f => (IComponent)new HiddenField(f.Name, f.Value)), .. top is null ? Array.Empty<IComponent>() : [top],
            new PickList(name, Picks.Categories(all, chosen))
            {
                Value = chosen, TitleKey = titleKey, NoneKey = noneKey, NoneIcon = Sym.Tag, Recent = [.. (recent ?? []).Select(x => x.ToString())], Source = Picks.CategorySource,
                NewHref = canAdd ? "/categories/new" : null, NewKey = "category.new",
            }]) { Layout = "" }],
        [],
        canAdd ? [] : [new LinkButton(back, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }], 'l');

    /// <summary>The box over the list, posted as <c>always</c>.</summary>
    public static IComponent Always(string key) => new Piece((ref Html h) =>
    {
        h.Use(Picks.Css);
        h.Open(Tag.Label); h.Class("check"u8); h.Class("pk-always"u8);
        h.Open(Tag.Input); h.Set(Attr.Type, "checkbox"); h.Set(Attr.NameOf, "always");
        h.Open(Tag.Span); h.T(key); h.Close(Tag.Span);
        h.Close(Tag.Label);
    });
}

/// <summary>The rows of a <see cref="PickField"/> for what the app offers to choose.</summary>
internal static class Picks
{
    public const string CategorySource = "/categories/pick", CategoriesSource = CategorySource + "?many=1", Css = "p/Picks.css";

    /// <summary>The field for a category: the same in every form, with a new one in reach.</summary>
    public static PickField Category(string name, string labelKey, FormState state, IReadOnlyList<ChoiceCategory> all, Guid? chosen, string? noneKey = "contract.no_category", IReadOnlyList<Guid>? recent = null, string? hintKey = null) =>
        new(name, labelKey, state, Categories(all, chosen?.ToString()))
        { Start = chosen?.ToString() ?? "", NoneKey = noneKey, NoneIcon = Sym.Tag, Recent = [.. (recent ?? []).Select(x => x.ToString())], NewHref = "/categories/new", NewKey = "category.new", Source = CategorySource, HintKey = hintKey };

    /// <summary>The field for an account. A form that knows one account only has nothing to choose: it stands there and is sent.</summary>
    public static IComponent Account(string name, string labelKey, FormState state, IReadOnlyList<ChoiceName> accounts, Guid? chosen, string? noneKey = null, string? hintKey = null, BankPictures? pictures = null) => new Piece((ref Html h) =>
    {
        var rows = Accounts(in h, accounts, chosen is { } kept ? new HashSet<Guid> { kept } : null, pictures: pictures);
        if (noneKey is null && rows is [{ Choosable: true } one] && state.Error(name) is null) new OnlyRow(name, labelKey, one, hintKey).Write(ref h);
        else new PickField(name, labelKey, state, rows) { Start = chosen?.ToString() ?? "", NoneKey = noneKey, NoneIcon = "bank", HintKey = hintKey }.Write(ref h);
    });

    public static List<PickRow> Categories(IReadOnlyList<ChoiceCategory> all, string? kept = null)
    {
        var byId = all.ToDictionary(x => x.Id);
        int Depth(ChoiceCategory x) { var n = 1; for (var at = x; n <= CategoryStore.MaxDepth && at.ParentId is { } p && byId.TryGetValue(p, out var up); n++) at = up; return n; }
        return [.. all.Where(x => !x.Archived || x.Id.ToString() == kept).Select(x =>
        {
            var parent = x.ParentId is { } p && byId.TryGetValue(p, out var found) ? found : null;
            var icon = x.Icon ?? parent?.Icon;
            return new PickRow(x.Id.ToString(), x.Name, x.ParentId?.ToString())
            {
                Icon = icon is not null && IconSprite.Has(icon) ? icon : null, Colour = (x.Color ?? parent?.Color ?? 9) % 10,
                EditHref = "/categories/" + x.Id.ToString("D") + "/edit", AddHref = Depth(x) < CategoryStore.MaxDepth ? "/categories/new?parent=" + x.Id.ToString("D") : null,
            };
        })];
    }

    /// <summary>
    /// The rows of the accounts, the same in every choice of accounts: under their banks (one account of a bank has no heading over it: its sign says the bank), the name, under it the last four digits, at the end
    /// what stands on it. One that is not in use is left out, unless it is among <paramref name="kept"/> (chosen already).
    /// </summary>
    /// <param name="noBalance">What stands at the end of a row without a figure (a text key); null: nothing.</param>
    public static List<PickRow> Accounts(in Html h, IReadOnlyList<ChoiceName> accounts, IReadOnlySet<Guid>? kept = null, string? noBalance = null, BankPictures? pictures = null)
    {
        List<PickRow> list = [];
        var open = accounts.Where(a => kept?.Contains(a.Id) == true || !(a.Extra ?? "").EndsWith(":hidden", StringComparison.Ordinal)).ToList();
        foreach (var bank in open.GroupBy(a => (a.Bank ?? "").Trim(), StringComparer.OrdinalIgnoreCase).OrderBy(g => g.Key.Length == 0).ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
        {
            var head = bank.Key.Length > 0 && bank.Count() > 1 ? "bank-" + bank.Key : null;
            if (head is not null) list.Add(new PickRow(head, bank.Key) { Sign = AccountMark.Bank(bank.Key, pictures), Choosable = false });
            foreach (var a in bank)
            {
                // a name that carries the digits already (two of one name) does not say them twice
                var digits = a.Digits is { } last && !a.Name.EndsWith("…" + last, StringComparison.Ordinal) ? "…" + last : "";
                var second = string.Join(" ", new[] { digits, a.Balance is null && a.Currency is not (null or "EUR") ? a.Currency : "" }.Where(x => x.Length > 0));
                list.Add(new PickRow(a.Id.ToString(), a.Name, head)
                {
                    Sign = head is null && bank.Key.Length > 0 ? new AccountMark(new(AccountFaces.Bare(a.Name, a.Digits), bank.Key, a.Kind ?? "", a.Digits), pictures) : null, Icon = AccountRows.KindIcon(a.Kind ?? ""), Colour = head is null ? AccountRows.Colour(a.Id) : BankLook.Tone(bank.Key),
                    Sub = second.Length > 0 ? second : null,
                    End = a.Balance is { } balance ? PlanText.Money(h, balance, a.BalanceCurrency ?? a.Currency ?? "EUR") : noBalance is null ? null : h.Plain(noBalance),
                });
            }
        }
        return list;
    }

    public static List<PickRow> Contracts(IReadOnlyList<ChoiceName> contracts, IReadOnlyList<ChoiceCategory> categories)
    {
        var looks = Categories(categories).ToDictionary(x => x.Id, x => x);
        return [.. contracts.Select(x => (Row: x, Look: x.Category is { } c ? looks.GetValueOrDefault(c.ToString()) : null)).Select(x =>
            new PickRow(x.Row.Id.ToString(), x.Row.Name) { Icon = x.Look is null ? Ic.Clock : x.Look.Icon, Colour = x.Look?.Colour ?? AccountRows.Colour(x.Row.Id) })];
    }
}

/// <summary>What stands in the place of a choice with one thing in it: its sign and name, and its value in the form.</summary>
internal sealed class OnlyRow(string name, string labelKey, PickRow row, string? hintKey) : IComponent
{
    public void Write(ref Html h)
    {
        h.Use(Picks.Css);
        h.Open(Tag.Div); h.Class("field"u8);
        h.Open(Tag.Span); h.Class("field-label"u8); h.T(labelKey); h.Close(Tag.Span);
        h.Open(Tag.Div); h.Class("pk-one"u8);
        if (row.Sign is { } sign) sign.Write(ref h); else new Avatar(row.Name) { IconName = row.Icon, Cat = row.Colour, Square = true }.Write(ref h);
        h.Open(Tag.B); h.Text(row.Name); h.Close(Tag.B);
        h.Close(Tag.Div);
        new HiddenField(name, row.Id).Write(ref h);
        if (hintKey is not null) { h.Open(Tag.P); h.Class("field-hint"u8); h.T(hintKey); h.Close(Tag.P); }
        h.Close(Tag.Div);
    }
}
