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

    private static PlaceFact Row(string labelKey, CopyText text) => new(new Piece((ref Html h) =>
    {
        h.Open(Tag.Div); h.Class("ak-copy"u8);
        h.Open(Tag.Span); h.T(labelKey); h.Close(Tag.Span);
        text.Write(ref h);
        h.Close(Tag.Div);
    }));
}
