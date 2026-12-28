using Base.Core;
using Base.Service;
using Base.Ui;

namespace Finance.Pages;

/// <summary>What the pages of the bank connections have in common: the proof a step needs (AUTH-15) and the way back a page may be given.</summary>
internal static class BankPageParts
{
    /// <summary>The words for an error that belongs to no field of a page that has no form of its own to show it (a list of banks whose rows are buttons).</summary>
    public static IComponent? Problem(Error? problem) => problem is null ? null : new Notice("danger", new ProblemText(problem));

    /// <summary>The page a person is led back to: a path of this server, else Konten, where the banks stand.</summary>
    public static string Back(PageContext c, string fallback = BankLinks.All) => c.Query("back") is { } back && RequestChecks.IsLocalPath(back) ? back : fallback;
}
