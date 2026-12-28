using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Accounts;
using Finance.Bookings;
using Finance.Services;

namespace Finance.Pages;

/// <summary>
/// The whole IBAN and the BIC of an account as rows of its details, to be copied one by one or together with the bank's name (<see cref="AccountNumbers"/>).
/// </summary>
internal static class AccountNumberPart
{
    /// <summary>The kinds of account that have a number one pays to.</summary>
    public static bool Fits(string kind) => kind is not ("cash" or "depot");

    public static bool Known(AccountPlace p) => p.Number is { Iban: not null } or { Bic: not null };

    /// <summary>Everything in one line, as it is sent to somebody who wants to pay.</summary>
    private static string All(AccountPlace p) =>
        string.Join(", ", new[] { p.Account.Institution is { Length: > 0 } bank ? bank : null, p.Number.Iban is { } iban ? "IBAN " + iban : null, p.Number.Bic is { } bic ? "BIC " + bic : null }.OfType<string>());

    /// <summary>What can be copied, each as a row with its name: the IBAN, the BIC, and all of it when there is more than one.</summary>
    public static IEnumerable<PlaceFact> Rows(AccountPlace p)
    {
        if (p.Number.Iban is { } iban) yield return Row("place.iban", new CopyText(iban, "place.copy_iban"));
        if (p.Number.Bic is { } bic) yield return Row("place.bic", new CopyText(bic, "place.copy_bic"));
        if (p.Number.Iban is not null) yield return Row("place.number_all", new CopyText(All(p), "place.copy_all"));
    }

    /// <summary>The IBAN on the account's card: covered but for its ends, the eye uncovers it, a tap copies it (<c>AccountIban.js</c>). Not kept yet: a key that asks for it, from the bank or typed in.</summary>
    public static void OnCard(ref Html h, AccountPlace p, string here, string? edit)
    {
        if (p.Number.Iban is not { } iban)
        {
            if (edit is null || !Fits(p.Account.Kind)) return;
            h.Open(Tag.Div); h.Class("ak-iban-ask"u8);
            if (p.Account.Bank is null) new LinkButton(edit, "place.iban_add", ButtonKind.Neutral) { IconName = Ic.Plus, Dialog = true }.Write(ref h);
            else if (p.Number.Keep) h.T("place.iban_next_card");
            else new Form(here, new HiddenField("what", "iban"), new HiddenField("keepIban", "1"), new Button("account.keep_iban", ButtonKind.Neutral) { IconName = Ic.Plus }) { Layout = "" }.Write(ref h);
            h.Close(Tag.Div);
            return;
        }
        h.Use("p/AccountIban.js");
        h.Open(Tag.Div); h.Class("ak-iban"u8);
        h.Open(Tag.Button); h.Class("ak-iban-key"u8); h.Set(Attr.Type, "button"); h.Set(Whole, iban); h.AttrT(Done, "copy.done"); h.AttrT(Attr.AriaLabel, "place.copy_iban"); h.AttrT(Attr.Title, "place.copy_iban");
        h.Open(Tag.Span); h.Class("ak-iban-hid"u8); h.Text(iban[..4] + " •••• •••• " + iban[^4..]); h.Close(Tag.Span);
        h.Open(Tag.Span); h.Class("ak-iban-all"u8); h.Text(AccountNumber.Grouped(iban)); h.Close(Tag.Span);
        h.Open(Tag.Span); h.Class("ak-iban-done"u8); Icon.WriteSmall(ref h, Ic.Check); h.T("copy.done"); h.Close(Tag.Span);
        Icon.WriteSmall(ref h, Ic.Copy);
        h.Close(Tag.Button);
        h.Open(Tag.Label); h.Class("ak-eye"u8); h.AttrT(Attr.Title, "place.iban_show");
        h.Open(Tag.Input); h.Set(Attr.Type, "checkbox"); h.AttrT(Attr.AriaLabel, "place.iban_show"); h.Close(Tag.Input);
        Icon.Write(ref h, "eye"); Icon.Write(ref h, Sym.EyeOff);
        h.Close(Tag.Label);
        h.Close(Tag.Div);
    }

    private static readonly Attr Whole = Attr.Data("iban"), Done = Attr.Data("done");

    private static PlaceFact Row(string labelKey, CopyText text) => new(new Piece((ref Html h) =>
    {
        h.Open(Tag.Div); h.Class("ak-copy"u8);
        h.Open(Tag.Span); h.T(labelKey); h.Close(Tag.Span);
        text.Write(ref h);
        h.Close(Tag.Div);
    }));
}
