using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Accounts;
using Finance.Bookings;
using Finance.Services;

namespace Finance.Pages;

/// <summary>
/// The whole IBAN and the BIC of an account, to be copied one by one or together with the bank's name (<see cref="AccountNumbers"/>). Three looks (<see cref="Looks.AccountNumber"/>): A as rows of the details,
/// B printed on the card of the account with one key that copies all, C in a window behind a key of the account.
/// </summary>
internal static class AccountNumberPart
{
    /// <summary>The kinds of account that have a number one pays to.</summary>
    public static bool Fits(string kind) => kind is not ("cash" or "depot");

    public static string Address(Guid id) => "/accounts/" + id.ToString() + "/number";

    public static bool Known(AccountPlace p) => p.Number is { Iban: not null } or { Bic: not null };

    /// <summary>Everything in one line, as it is sent to somebody who wants to pay.</summary>
    private static string All(AccountPlace p) =>
        string.Join(", ", new[] { p.Account.Institution is { Length: > 0 } bank ? bank : null, p.Number.Iban is { } iban ? "IBAN " + iban : null, p.Number.Bic is { } bic ? "BIC " + bic : null }.OfType<string>());

    /// <summary>What can be copied, each as a row with its name: the IBAN, the BIC, and all of it when there is more than one.</summary>
    public static IEnumerable<PlaceFact> Rows(AccountPlace p, PartForm form = PartForm.App)
    {
        if (p.Number.Iban is { } iban) yield return Row("place.iban", new CopyText(iban, "place.copy_iban") { Form = form });
        if (p.Number.Bic is { } bic) yield return Row("place.bic", new CopyText(bic, "place.copy_bic") { Form = form });
        if (p.Number.Iban is not null) yield return Row("place.number_all", Whole(p, form));
    }

    private static PlaceFact Row(string labelKey, CopyText text) => new(new Piece((ref Html h) =>
    {
        h.Open(Tag.Div); h.Class("ak-copy"u8);
        h.Open(Tag.Span); h.T(labelKey); h.Close(Tag.Span);
        text.Write(ref h);
        h.Close(Tag.Div);
    }));

    public static CopyText Whole(AccountPlace p, PartForm form) => new(All(p), "place.copy_all") { Form = form };
}

/// <summary>The window of look C: the number of one account with a large key under each part.</summary>
[Page("/accounts/{id:guid}/number", FinanzenHost.Perm.Read)]
public sealed class AccountNumberPage(ReadAccountPlace read) : Page
{
    private AccountPlace _place = null!;

    public override async ValueTask Load(PageContext c)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var r = await c.Run(read, new ById(id));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _place = r.Value;
        if (!AccountNumberPart.Known(_place)) c.Redirect(AccountLinks.Page(id) + "?part=details");
    }

    public override void Define(PageBody page)
    {
        var back = AccountLinks.Page(_place.Account.Id);
        page.TitleOf(_place.Account.Name).AddDialog(new DialogCard("place.number_of", back, [new FactRows([.. AccountNumberPart.Rows(_place, PartForm.B)])], [],
            [new LinkButton(back, "common.close", ButtonKind.Quiet) { IconName = Ic.X }], 'm') { TitleValues = [("name", _place.Account.Name)] });
    }
}
