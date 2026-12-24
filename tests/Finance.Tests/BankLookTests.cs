using Finance.Pages;

namespace Finance.Tests;

/// <summary>One colour per bank: the banks the app knows by their name, any other by a colour made from its name.</summary>
public sealed class BankLookTests
{
    [Theory]
    [InlineData("ING", "bank-ing")]
    [InlineData("ING-DiBa AG", "bank-ing")]
    [InlineData("Kreissparkasse Musterstadt", "bank-sparkasse")]
    [InlineData("DKB", "bank-dkb")]
    [InlineData("Deutsche Kreditbank Berlin", "bank-dkb")]
    [InlineData("Deutsche Bank", "bank-deutsche")]
    [InlineData("VR Bank Musterland", "bank-vr")]
    [InlineData("Wise", "bank-wise")]
    public void A_known_bank_has_its_own_colour(string name, string look) => Assert.Equal(look, BankLook.Class(name));

    [Fact]
    public void An_unknown_bank_has_one_colour_for_all_its_accounts_and_an_account_without_a_bank_that_of_its_kind()
    {
        Assert.StartsWith("cat-", BankLook.Class("Nordbank Muster"));
        Assert.Equal(BankLook.Class("Nordbank Muster", "current"), BankLook.Class(" nordbank muster ", "savings"));
        Assert.StartsWith("cat-", BankLook.Class("Likewise Bank"));       // "Wise" only as a word of its own
        Assert.Equal(BankLook.Class("", "cash"), BankLook.Class(" ", "cash"));
        Assert.Equal("Nordbank Muster", BankLook.Sign("Nordbank Muster"));
    }

    [Theory]
    [InlineData(4, 4)]
    [InlineData(8, 4)]
    [InlineData(9, 5)]
    [InlineData(12, 6)]
    [InlineData(19, 5)]
    [InlineData(24, 6)]
    public void Many_accounts_stand_five_or_six_beside_each_other_and_none_alone(int accounts, int columns) => Assert.Equal(columns, AccountCards.ColumnsBig(accounts));
}
