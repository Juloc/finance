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

    public void Write(ref Html h)
    {
        h.Use("p/AmountField.css"); h.Use("p/AmountField.js");
        var field = new FormControl(name, labelKey, state, ControlKind.Text, 30, start).LabelHidden("amount.empty").Hints("off", Signed ? "text" : "decimal").InputClass(Signed ? "am-in signed" : "am-in");
        if (HintKey is not null) field.Hint(HintKey);
        if (Required) field.Required();
        if (Autofocus) field.Autofocus();
        h.Open(Tag.Div); h.Class("am"u8);
        if (!HideLabel) { h.Open(Tag.Span); h.Class("am-label"u8); h.Set(Attr.AriaHidden, "true"); h.T(labelKey); h.Close(Tag.Span); }
        h.Open(Tag.Div); h.Class("am-one"u8); if (Currencies.Count > 1) h.Class("choice"u8);
        field.Write(ref h);
        if (Currencies.Count > 1) new FormSelect(CurrencyName, "contract.currency", state, [.. Currencies.Select(c => new Choice(c, "", Text: MoneyText.Sign(c) is var sign && sign == c ? c : c + " " + sign))], currency) { HideLabel = true, Dropdown = true }.Write(ref h);
        else { h.Open(Tag.Span); h.Class("am-sign"u8); h.Text(MoneyText.Sign(currency)); h.Close(Tag.Span); }
        h.Close(Tag.Div);
        h.Close(Tag.Div);
    }
}
