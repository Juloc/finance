using Finance.Forecast;
using Finance.Imports;

namespace Finance.Accounts;

/// <summary>
/// Which account counts in which figure ("Was zählt wo", ARCHITECTURE 16.13): the figures, the column each is kept in, and what counts until the person says otherwise. One place for the page and for everything that adds up.
/// </summary>
public static class AccountCounting
{
    public const string Free = "free", Forecast = "forecast", Spending = "spending", Worth = "worth", Sum = "sum";

    /// <summary>The figures in the order the page has them.</summary>
    public static readonly string[] Figures = [Free, Forecast, Spending, Worth, Sum];

    /// <summary>The column of a figure; null for a figure that does not exist. Never made of what a request sent.</summary>
    public static string? Column(string figure) => figure switch
    {
        Free => "in_free", Forecast => "in_forecast", Spending => "in_spending", Worth => "in_net_worth", Sum => "in_sum", _ => null,
    };

    /// <summary>Whether the figure can count this account at all: a depot is no money to spend, and what is left out of the wealth is left out of what is worked out ahead.</summary>
    public static bool Can(Account a, string figure) => figure is not (Free or Forecast) || ForecastService.Liquid(a);

    /// <summary>Whether the figure fits this kind of account, also while the account is left out of the wealth and so counts nowhere: the page then still shows what is chosen.</summary>
    public static bool Fits(Account a, string figure) => Can(a with { InNetWorth = true }, figure);

    /// <summary>What the person chose, whatever the wealth says.</summary>
    public static bool Chosen(Account a, string figure) => figure is Free or Forecast ? Counts(a with { InNetWorth = true }, figure) : Counts(a, figure);

    public static bool Counts(Account a, string figure) => figure switch
    {
        Free => InFree(a), Forecast => InForecast(a), Spending => a.InSpending, Worth => a.InNetWorth, _ => a.InSum,
    };

    /// <summary>The money for every day: the current accounts, but not one whose name says that it is for saving. The person's own word comes first.</summary>
    public static bool InFree(Account a) => ForecastService.Liquid(a) && (a.InFree ?? (a.Kind == "current" && AccountMatching.KindOf(a.Name, false) != "savings"));

    public static bool InForecast(Account a) => ForecastService.Liquid(a) && a.InForecast;
}
