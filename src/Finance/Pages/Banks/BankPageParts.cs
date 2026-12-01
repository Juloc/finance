using Base.Core;
using Base.Service;
using Base.Ui;

namespace Finance.Pages;

/// <summary>What the pages of the bank connections have in common: the proof a step needs (AUTH-15) and the way back a page may be given.</summary>
internal static class BankPageParts
{
    /// <summary>
    /// What a step with a step-up says before the form is filled in: "confirm it is you first" with the way there and back, as the base's own pages do, while the session's proof is older than five minutes. The service decides in the end (a
    /// post without a fresh proof leads to the same page); this only saves the person from typing a key twice.
    /// </summary>
    public static IComponent? ConfirmFirst(PageContext c, TimeProvider time, string purpose) =>
        StepUpRule.IsFresh(c.Caller?.ConfirmedAt, time.GetUtcNow())
            ? null
            : new Notice("warn", new T("banks.confirm_first"), new Text(" "), new QuietLink(StepUpRule.ConfirmPath + "?purpose=" + purpose + "&next=" + Uri.EscapeDataString(c.Here), "stepup.confirm"));

    /// <summary>The words for an error that belongs to no field of a page that has no form of its own to show it (a list of banks whose rows are buttons).</summary>
    public static IComponent? Problem(Error? problem) => problem is null ? null : new Notice("danger", new ProblemText(problem));

    /// <summary>The page a person is led back to: a path of this server, else the list of banks.</summary>
    public static string Back(PageContext c, string fallback = "/settings/banks") => c.Query("back") is { } back && RequestChecks.IsLocalPath(back) ? back : fallback;
}
