using Base.Service;
using Base.Ui;
using Finance.Accounts;
using Finance.Services;

namespace Finance.Pages;

/// <summary>
/// An address that is the same for everybody and leads to a thing of the person who opens it: <c>/first/account</c> (a current account that a bank fills before the others), <c>/first/goal</c>, <c>/first/loan</c>, <c>/first/depot</c>. Without such a thing it leads to the list it would stand in.
/// </summary>
[Page("/first/{what}", FinanzenHost.Perm.Read)]
public sealed class FirstPage(ReadAccounts accounts, ReadSavingsGoals goals, ReadLoans loans, ReadDepots depots) : Page
{
    public override async ValueTask Load(PageContext c)
    {
        switch (c.Route("what"))
        {
            case "account":
                var all = await c.Run(accounts, new AccountsQuery());
                c.Redirect(all.Ok && all.Value.Accounts.OrderBy(a => a.Kind != "current").ThenBy(a => a.Bank is null).FirstOrDefault(a => AccountNumberPart.Fits(a.Kind)) is { } account ? AccountLinks.Page(account.Id) : "/accounts");
                return;
            case "goal":
                var saved = await c.Run(goals, new None());
                c.Redirect(saved.Ok && saved.Value.Goals.Count > 0 ? "/goals/" + saved.Value.Goals[0].Id.ToString() : "/goals");
                return;
            case "loan":
                var owed = await c.Run(loans, new None());
                c.Redirect(owed.Ok && owed.Value.Count > 0 ? "/wealth/loans/" + owed.Value[0].Id.ToString() : "/wealth");
                return;
            case "depot":
                var held = await c.Run(depots, new DepotsQuery());
                c.Redirect(held.Ok && held.Value.Count > 0 ? DepotPage.Address(held.Value[0].AccountId) : "/wealth");
                return;
            default: c.Fail(Base.Core.Error.NotFound()); return;
        }
    }

    public override void Define(PageBody page) { }
}
