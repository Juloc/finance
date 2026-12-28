using Base.Ui;

namespace Finance.Pages;

/// <summary>
/// An amount and its currency as one field, the same in every form: the label above, the figure, and at its end the sign of the currency, or beside it the choice of one where the person has several (<see cref="Currencies"/>).
/// Only figures and marks can be typed (<c>AmountField.js</c>; the server reads what comes in either way, <see cref="FormAmount"/>). Not the large field of the base: a form has more than one amount.
/// </summary>
internal sealed class AmountField(string name, string labelKey, FormState state, string currency, string start = "") : IComponent
{
    /// <summary>The currencies to choose from, the first ones first; with fewer than two the sign only stands there.</summary>
    public IReadOnlyList<string> Currencies { get; init; } = [];
    public string CurrencyName { get; init; } = "currency";
    public string? HintKey { get; init; }
    public bool Required { get; init; }
    public bool Autofocus { get; init; }
    /// <summary>The label is only for a screen reader: the field stands in a row that names it.</summary>
    public bool HideLabel { get; init; }
    /// <summary>A minus may be typed too.</summary>
    public bool Signed { get; init; }

    // the currencies the ECB gives a rate for: what is left to choose after the person's own
    private static readonly string[] Usual = ["EUR", "USD", "GBP", "CHF", "AUD", "BRL", "CAD", "CNY", "CZK", "DKK", "HKD", "HUF", "IDR", "ILS", "INR", "ISK", "JPY", "KRW", "MXN", "MYR", "NOK", "NZD", "PHP", "PLN", "RON", "SEK", "SGD", "THB", "TRY", "ZAR"];

    /// <summary>What a form offers: the currencies of the person's accounts, the one it has now, then the usual others.</summary>
    public static IReadOnlyList<string> Offer(IEnumerable<string?> own, string now) => [.. own.OfType<string>().Append(now).Concat(Usual).Where(c => c.Length == 3).Distinct(StringComparer.Ordinal)];

    /// <summary>The currency alone, for a form with more than one amount in it.</summary>
    public static IComponent Currency(string name, string labelKey, FormState state, IEnumerable<string?> own, string now) => Picker(name, labelKey, state, Offer(own, now), now);

    // the first two letters of a currency are its country, or eu; the code stands in the name because the search looks there
    private static Piece Picker(string name, string labelKey, FormState state, IEnumerable<string> currencies, string now) => new((ref Html h) =>
    {
        List<PickRow> rows = [];
        foreach (var c in currencies) rows.Add(new PickRow(c, Usual.Contains(c) ? c + " · " + h.Plain("currency." + c.ToLowerInvariant()) : c) { Sign = new Flag(c[..2]) { Label = "", Width = 28 } });
        new PickField(name, labelKey, state, rows) { Start = now }.Write(ref h);
    });

    public void Write(ref Html h)
    {
        h.Use("p/AmountField.css"); h.Use("p/AmountField.js");
        var field = new FormControl(name, labelKey, state, ControlKind.Text, 30, start).LabelHidden("amount.empty").Hints("off", Signed ? "text" : "decimal").InputClass(Signed ? "am-in signed" : "am-in");
        if (HintKey is not null) field.Hint(HintKey);
        if (Required) field.Required();
        if (Autofocus) field.Autofocus();
        var choose = Currencies.Count > 1;
        if (choose) { h.Open(Tag.Div); h.Class("am-two"u8); }
        h.Open(Tag.Div); h.Class("am"u8);
        if (!HideLabel) { h.Open(Tag.Span); h.Class("field-label"u8); h.Set(Attr.AriaHidden, "true"); h.T(labelKey); h.Close(Tag.Span); }
        h.Open(Tag.Div); h.Class("am-one"u8); if (!choose && currency.Length > 0) h.Class("sign"u8);
        field.Write(ref h);
        if (!choose && currency.Length > 0) { h.Open(Tag.Span); h.Class("am-sign"u8); h.Text(MoneyText.Sign(currency)); h.Close(Tag.Span); }
        h.Close(Tag.Div);
        h.Close(Tag.Div);
        if (choose) { Picker(CurrencyName, "contract.currency", state, Currencies, currency).Write(ref h); h.Close(Tag.Div); }
    }
}
