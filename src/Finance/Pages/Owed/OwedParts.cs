using System.Globalization;
using Base.Ui;
using Finance.Owed;

namespace Finance.Pages;

/// <summary>The words and links of "Raten und später bezahlen" on Start and on its page.</summary>
internal static class OwedWords
{
    public const string Css = "p/OwedPage.css", Href = "/owed";

    /// <summary>"640 €", with "rund" when a part of it is known only roughly.</summary>
    public static string Sum(in Html h, OwedMoney o, Amounts amounts) => (o.About ? h.Plain("owed.about") + " " : "") + amounts.Whole(h, o.Total, o.Currency);

    /// <summary>What goes off next: the debit of a card, or the first purchase that is due.</summary>
    public static string? Next(in Html h, OwedMoney o, Amounts amounts)
    {
        var later = o.Items.FirstOrDefault(i => i.Plan is null);
        if (o.NextDebit is { } d && (later is null || d.Day <= later.Next))
            return h.Plain("owed.next").Replace("{day}", ContractWords.Near(h, d.Day, o.Today), StringComparison.Ordinal).Replace("{amount}", amounts.Money(h, -d.Amount, d.Currency), StringComparison.Ordinal);
        return later is null ? null : h.Plain("owed.next_about").Replace("{day}", ContractWords.Near(h, later.Next, o.Today), StringComparison.Ordinal).Replace("{amount}", amounts.Money(h, later.Amount, later.Currency), StringComparison.Ordinal);
    }

    public static string Short(in Html h, OwedMoney o, ShortAccount s, Amounts amounts) => h.Plain("owed.short").Replace("{day}", ContractWords.Near(h, s.Day, o.Today), StringComparison.Ordinal)
        .Replace("{amount}", amounts.Money(h, s.Missing, s.Currency), StringComparison.Ordinal).Replace("{name}", s.Name, StringComparison.Ordinal);

    /// <summary>What goes off month by month.</summary>
    public static Chart Months(in Html h, OwedMoney o, string id, int height)
    {
        var (language, currency) = (h.Texts.Language, o.Currency);
        var points = new Base.Ui.ChartPoint[o.Months.Count];
        for (var i = 0; i < points.Length; i++) points[i] = new(BudgetPieces.ShortMonth(h, o.Months[i].Month), [(double)o.Months[i].Amount], BudgetPieces.Month(h, o.Months[i].Month));
        return new Chart(id, [ChartSeries.Keyed("owed.month") with { Cat = 4 }], points) { Kind = ChartKind.Bars, Form = PartForm.B, Height = height, Format = v => PlanText.Whole(language, (decimal)v, currency) };
    }
}

/// <summary>
/// What is bought and not paid yet, on Start under "Frei bis zum Gehalt", in one of two versions, the whole card the link to its page: 1 is a row with the sum, 2 the sum with what goes off month by month. The switch between them
/// is for an administrator only. To give up a version, delete its method and take the other one in <see cref="Write"/>.
/// </summary>
internal sealed class StartOwed(OwedMoney o, Amounts amounts, int version, bool switchable) : IComponent
{
    public const string VersionField = "owed-version";

    public void Write(ref Html h)
    {
        h.Use(OwedWords.Css);
        h.Open(Tag.Section); h.Class("ow-start"u8);
        h.Open(Tag.A); h.Class("ow-link"u8); h.Set(Attr.Href, OwedWords.Href);
        if (version == 2) Two(ref h); else One(ref h);
        h.Close(Tag.A);
        if (switchable)
            new Form("/", new HiddenField("do", VersionField), new El(Tag.Div, [.. new[] { "1", "2" }.Select(n => new Button("planned.version", version.ToString(CultureInfo.InvariantCulture) == n ? ButtonKind.Tonal : ButtonKind.Quiet)
                { Words = [("n", n)], Name = VersionField, Value = n, Size = ButtonSize.Small })]).Class("cluster")) { Layout = "" }.Write(ref h);
        h.Close(Tag.Section);
    }

    private void One(ref Html h)
    {
        h.Open(Tag.Div); h.Class("card"u8); h.Class("pad"u8); h.Class("ow-one"u8);
        new Lead("card", "cat-4 cat-soft").Write(ref h);
        h.Open(Tag.Div); h.Class("ow-say"u8);
        h.Open(Tag.H2); h.T("owed.title"); h.Close(Tag.H2);
        if (OwedWords.Next(h, o, amounts) is { } next) { h.Open(Tag.Span); h.Text(next); h.Close(Tag.Span); }
        h.Close(Tag.Div);
        h.Open(Tag.B); h.Class("ow-sum"u8); h.Text(OwedWords.Sum(h, o, amounts)); h.Close(Tag.B);
        Note(ref h);
        h.Close(Tag.Div);
    }

    private void Two(ref Html h)
    {
        h.Open(Tag.Div); h.Class("card"u8); h.Class("pad"u8); h.Class("ow-two"u8);
        h.Open(Tag.Div); h.Class("ow-say"u8);
        h.Open(Tag.H2); h.T("owed.title"); h.Close(Tag.H2);
        h.Open(Tag.B); h.Class("ow-sum"u8); h.Text(OwedWords.Sum(h, o, amounts)); h.Close(Tag.B);
        h.Open(Tag.Span); h.T("owed.still"); h.Close(Tag.Span);
        if (OwedWords.Next(h, o, amounts) is { } next) { h.Open(Tag.Span); h.Text(next); h.Close(Tag.Span); }
        Note(ref h);
        h.Close(Tag.Div);
        // hidden amounts: the columns would tell them
        if (!amounts.Hidden) { h.Open(Tag.Div); h.Class("ow-chart"u8); OwedWords.Months(h, o, "start-owed", 130).Write(ref h); h.Close(Tag.Div); }
        h.Close(Tag.Div);
    }

    private void Note(ref Html h)
    {
        if (o.Short is not { } s) return;
        h.Open(Tag.Span); h.Class("ow-note"u8); Icon.WriteSmall(ref h, Ic.Alert); h.Open(Tag.Span); h.Text(OwedWords.Short(h, o, s, amounts)); h.Close(Tag.Span); h.Close(Tag.Span);
    }
}
