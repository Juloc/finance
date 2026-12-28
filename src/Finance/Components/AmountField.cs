using Base.Ui;

namespace Finance.Pages;

/// <summary>
/// An amount and its currency as one field, the same in every form: the label above, the figure, and at its end the sign of the currency; where another one can be chosen (<see cref="Currencies"/>) the sign is a small key beside it.
/// Where an account of the form says the currency, the sign follows the account that is chosen (<see cref="Of"/>).
/// Only figures and marks can be typed (<c>AmountField.js</c>; the server reads what comes in either way, <see cref="FormAmount"/>). Not the large field of the base: a form has more than one amount.
/// </summary>
internal sealed class AmountField(string name, string labelKey, FormState state, string currency, string start = "") : IComponent
{
    /// <summary>The currencies to choose from, the first ones first; with fewer than two the sign only stands there.</summary>
    public IReadOnlyList<string> Currencies { get; init; } = [];
    public string CurrencyName { get; init; } = "currency";
    public string? HintKey { get; init; }
    /// <summary>What the empty field says.</summary>
    public string EmptyKey { get; init; } = "amount.empty";
    public bool Required { get; init; }
    public bool Autofocus { get; init; }
    /// <summary>The label is only for a screen reader: the field stands in a row that names it.</summary>
    public bool HideLabel { get; init; }
    /// <summary>The fields of the form that choose an account, the one that is shown counts: the sign is that account's currency (<see cref="Accounts"/>), and nothing can be chosen here.</summary>
    public IReadOnlyList<string> Of { get; init; } = [];
    /// <summary>For <see cref="Of"/>: the currency of each account, by its id.</summary>
    public IReadOnlyDictionary<string, string> Accounts { get; init; } = new Dictionary<string, string>();
    /// <summary>The field that chooses another account: this amount is only asked for when the two have different currencies.</summary>
    public string? Unlike { get; init; }
    /// <summary>A minus may be typed too.</summary>
    public bool Signed { get; init; }

    // the currencies the ECB gives a rate for: what is left to choose after the person's own
    private static readonly string[] Usual = ["EUR", "USD", "GBP", "CHF", "AUD", "BRL", "CAD", "CNY", "CZK", "DKK", "HKD", "HUF", "IDR", "ILS", "INR", "ISK", "JPY", "KRW", "MXN", "MYR", "NOK", "NZD", "PHP", "PLN", "RON", "SEK", "SGD", "THB", "TRY", "ZAR"];

    /// <summary>What a form offers: the currencies of the person's accounts, the one it has now, then the usual others.</summary>
    public static IReadOnlyList<string> Offer(IEnumerable<string?> own, string now) => [.. own.OfType<string>().Append(now).Concat(Usual).Where(c => c.Length == 3).Distinct(StringComparer.Ordinal)];

    /// <summary>The currency alone, for a form with more than one amount in it.</summary>
    public static IComponent Currency(string name, string labelKey, FormState state, IEnumerable<string?> own, string now) => Picker(name, labelKey, state, Offer(own, now), now, small: false);

    // the currencies of more than one country, their own first
    private static readonly Dictionary<string, string[]> In = new(StringComparer.Ordinal)
    {
        ["EUR"] = ["de", "at", "be", "bg", "hr", "cy", "ee", "fi", "fr", "gr", "ie", "it", "lv", "lt", "lu", "mt", "nl", "pt", "sk", "si", "es", "ad", "va", "xk", "mc", "me", "sm"],
        ["USD"] = ["us", "ec", "sv", "pa", "pr"], ["CHF"] = ["ch", "li"], ["DKK"] = ["dk", "fo", "gl"], ["ILS"] = ["il", "ps"], ["INR"] = ["in", "bt"], ["ZAR"] = ["za", "ls", "na", "sz"],
    };

    private static readonly Attr DataOf = Attr.Data("am-of"), DataAccounts = Attr.Data("am-accounts"), DataUnlike = Attr.Data("am-unlike");

    // the first two letters of a currency are its country, or eu; the code stands in the name because the search looks there. A country with a currency of its own stands beside the name, several stand folded under it, so a search for one finds its currency.
    // The field itself is only as wide as the sign: the name is for the list (AmountField.css)
    private static Piece Picker(string name, string labelKey, FormState state, IEnumerable<string> currencies, string now, bool small) => new((ref Html h) =>
    {
        h.Use("p/AmountField.css");
        List<PickRow> rows = [];
        foreach (var c in currencies)
        {
            string[] countries = In.TryGetValue(c, out var several) ? several : [];
            var name = !Usual.Contains(c) ? c : c + " · " + h.Plain("currency." + c.ToLowerInvariant()) + (countries.Length == 0 ? " (" + h.Plain("country." + c[..2].ToLowerInvariant()) + ")" : "");
            rows.Add(new PickRow(c, name) { Sign = new CurrencySign(c, small) });
            foreach (var land in countries) rows.Add(new PickRow(c + "-" + land, h.Plain("country." + land), c) { Choosable = false, Sign = new Flag(land) { Label = "", Width = 28 } });
        }
        if (small) { h.Open(Tag.Div); h.Class("am-pick"u8); }
        new PickField(name, labelKey, state, rows) { Start = now }.Write(ref h);
        if (small) h.Close(Tag.Div);
    });

    /// <summary>A currency in its list by its flag, and in the small key beside an amount by its sign.</summary>
    private sealed class CurrencySign(string currency, bool small) : IComponent
    {
        public void Write(ref Html h)
        {
            h.Open(Tag.Span); h.Class("am-cur"u8);
            h.Open(Tag.Span); h.Class("am-cur-flag"u8); new Flag(currency[..2]) { Label = "", Width = 28 }.Write(ref h); h.Close(Tag.Span);
            if (small) { h.Open(Tag.B); h.Class("am-cur-sign"u8); h.Set(Attr.AriaHidden, "true"); h.Text(MoneyText.Sign(currency)); h.Close(Tag.B); }
            h.Close(Tag.Span);
        }
    }

    // the account that counts now: of the fields that are asked, the first one with a value
    private string Followed(string field) => Accounts.TryGetValue(state.Value(field, Starts.GetValueOrDefault(field, "")), out var c) ? c : "";
    /// <summary>What the fields of <see cref="Of"/> and <see cref="Unlike"/> hold before anything was typed.</summary>
    public IReadOnlyDictionary<string, string> Starts { get; init; } = new Dictionary<string, string>();

    public void Write(ref Html h)
    {
        h.Use("p/AmountField.css"); h.Use("p/AmountField.js");
        var field = new FormControl(name, labelKey, state, ControlKind.Text, 30, start).LabelHidden(EmptyKey).Hints("off", Signed ? "text" : "decimal").InputClass(Signed ? "am-in signed" : "am-in");
        if (HintKey is not null) field.Hint(HintKey);
        if (Required) field.Required();
        if (Autofocus) field.Autofocus();
        var follows = Of.Count > 0;
        var sign = follows ? Of.Select(Followed).FirstOrDefault(c => c.Length > 0) ?? currency : currency;
        var choose = !follows && Currencies.Count > 1;
        if (choose) { h.Open(Tag.Div); h.Class("am-two"u8); }
        h.Open(Tag.Div); h.Class("am"u8);
        if (follows)
        {
            h.Set(DataOf, string.Join(' ', Of)); h.Set(DataAccounts, string.Join(' ', Accounts.Select(a => a.Key + "=" + MoneyText.Sign(a.Value))));
            if (Unlike is not null) { h.Set(DataUnlike, Unlike); if (sign.Length == 0 || sign == Followed(Unlike)) h.Flag(Attr.Hidden); }
        }
        if (!HideLabel) { h.Open(Tag.Span); h.Class("field-label"u8); h.Set(Attr.AriaHidden, "true"); h.T(labelKey); h.Close(Tag.Span); }
        h.Open(Tag.Div); h.Class("am-one"u8); if (!choose && (follows || sign.Length > 0)) h.Class("sign"u8);
        field.Write(ref h);
        if (!choose && (follows || sign.Length > 0)) { h.Open(Tag.Span); h.Class("am-sign"u8); h.Text(MoneyText.Sign(sign)); h.Close(Tag.Span); }
        h.Close(Tag.Div);
        h.Close(Tag.Div);
        if (choose) { Picker(CurrencyName, "contract.currency", state, Currencies, sign, small: true).Write(ref h); h.Close(Tag.Div); }
    }
}
