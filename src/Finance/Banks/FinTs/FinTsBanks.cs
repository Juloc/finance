namespace Finance.Banks.FinTs;

/// <summary>
/// The one bank Finanzen speaks FinTS to (ARCHITECTURE 6.9). Its bank code, its BIC and its published FinTS address are public facts of the bank, as
/// they were in FullWorth; nothing of a person is in here. The id is part of the identity of the person's accounts (<see cref="FinTsRows.Identity"/>),
/// so it is never changed.
/// </summary>
public static class FinTsBanks
{
    public static readonly FinTsBankProfile Default = new(
        "fints-bank",
        "FinTS-Bank",
        "50010517",
        "INGDDEFFXXX",
        new Uri("https://fints.ing.de/fints/"),
        new HashSet<FinTsCapability>
        {
            FinTsCapability.Accounts,
            FinTsCapability.Balances,
            FinTsCapability.Transactions,
            FinTsCapability.Portfolio,
            FinTsCapability.Tan,
            FinTsCapability.DecoupledTan
        });
}
