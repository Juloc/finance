using Finance.Accounts;

namespace Finance.Tests;

/// <summary>A warning says which account it is about, and the forecast of that account says what goes off it, with the figures of the warning. Invented data only (SEC-06).</summary>
public class ShortAccountNameTests
{
    private static Account Acc(string name, string bank = "", string? last = null, Guid? id = null) =>
        new(id ?? Guid.NewGuid(), null, "current", name, bank, "EUR", last, "manual", true, true, null, default, default);

    [Theory]
    [InlineData("Alltag Beispiel", "Beispielbank", "9012", "Alltag Beispiel")]
    [InlineData("Girokonto", "Beispielbank", "9012", "Girokonto · Beispielbank …9012")]
    [InlineData("extra-konto", "", "9012", "extra-konto · …9012")]
    [InlineData("Konto", "Beispielbank", null, "Konto · Beispielbank")]
    [InlineData("Konto", "", null, "Konto")]
    public void An_account_carries_its_bank_where_its_name_does_not_say_which_it_is(string name, string bank, string? last, string said)
    {
        var a = Acc(name, bank, last);
        Assert.Equal(said, AccountStore.Alone([a, Acc("Sparen Beispiel")])(a));
    }

    [Fact]
    public void Two_of_one_name_are_told_apart_and_a_long_name_stays_whole()
    {
        var (one, other) = (Acc("Haushalt", "Beispielbank", "1111"), Acc("haushalt ", "Zweitbank", "2222"));
        var alone = AccountStore.Alone([one, other]);
        Assert.Equal("Haushalt · Beispielbank …1111", alone(one));
        Assert.Equal("haushalt  · Zweitbank …2222", alone(other));
        var longName = Acc(new string('a', 120), "Beispielbank", "1111");
        Assert.Equal(longName.Name, AccountStore.Alone([longName])(longName));
    }
}
