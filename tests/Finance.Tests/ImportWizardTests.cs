using Finance.Imports;

namespace Finance.Tests;

/// <summary>The rules of the import wizard that need no page: which accounts of a file are asked about, and which step comes next. All names and ids are invented.</summary>
public class ImportWizardTests
{
    private static readonly ImportCounts None = new(0, 0, 0, 0, 0, 0, new Dictionary<string, int>());

    private static DryAccountDto Account(Guid? target, string? matchedBy, string? currency = "EUR", Guid? bank = null) =>
        new(Guid.NewGuid(), new string('a', 64), "key", "Konto Beispiel", currency, null, target, None, null, matchedBy, null, null, bank);

    private static DryRunDto Dry(int probablySame, params DryAccountDto[] accounts) =>
        new("dry_run", Guid.NewGuid(), Ingest.Finanzguru, new ImportCounts(0, 0, 0, probablySame, 0, 0, new Dictionary<string, int>()), accounts, new([], null), new([], null), new([], null));

    [Theory]
    [InlineData("iban")]
    [InlineData("email")]
    [InlineData("acct")]
    [InlineData("depot")]
    [InlineData("account")]
    [InlineData("other")]
    [InlineData("provider")]
    [InlineData(null)]
    public void An_account_found_by_an_id_a_provider_or_an_earlier_choice_is_sure_with_the_same_currency(string? by) =>
        Assert.True(ImportWizard.IsSure(Account(Guid.NewGuid(), by), "EUR"));

    [Fact]
    public void An_account_found_by_name_is_sure_only_when_both_name_the_same_currency()
    {
        Assert.True(ImportWizard.IsSure(Account(Guid.NewGuid(), "name"), "EUR"));
        Assert.True(ImportWizard.IsSure(Account(Guid.NewGuid(), "name"), "eur"));
        Assert.False(ImportWizard.IsSure(Account(Guid.NewGuid(), "name"), null));                 // nothing to check the name against
        Assert.False(ImportWizard.IsSure(Account(Guid.NewGuid(), "name", currency: null), "EUR"));
    }

    [Theory]
    [InlineData("iban")]
    [InlineData("email")]
    [InlineData("name")]
    [InlineData("provider")]
    [InlineData(null)]
    public void An_account_in_another_currency_is_never_matched_without_asking(string? by) =>
        Assert.False(ImportWizard.IsSure(Account(Guid.NewGuid(), by, "EUR"), "IDR"));

    [Fact]
    public void An_account_that_would_be_made_from_the_file_is_asked()
    {
        Assert.False(ImportWizard.IsSure(Account(null, null), null));
        Assert.True(ImportWizard.IsSure(Account(null, "provider", bank: Guid.NewGuid()), null));        // a bank account that the apply turns on is found, not proposed
        Assert.True(ImportWizard.CurrencyDiffers("EUR", "IDR"));
        Assert.False(ImportWizard.CurrencyDiffers("EUR", null));
        Assert.False(ImportWizard.CurrencyDiffers("EUR", "eur"));
    }

    [Fact]
    public void Only_the_accounts_that_are_not_sure_are_asked()
    {
        var (sure, wrongCurrency, made) = (Guid.NewGuid(), Guid.NewGuid(), Account(null, null));
        var d = Dry(0, Account(sure, "iban"), Account(wrongCurrency, "iban"), made);
        var currencies = new Dictionary<Guid, string> { [sure] = "EUR", [wrongCurrency] = "IDR" };
        var asked = ImportWizard.Asked(d, id => currencies.GetValueOrDefault(id));
        Assert.Equal(2, asked.Count);
        Assert.DoesNotContain(d.Accounts[0], asked);
    }

    [Fact]
    public void Zuordnen_comes_first_when_something_is_asked_then_Doppelte_when_rows_are_probably_there_else_Prueffen()
    {
        Assert.Equal("accounts", ImportWizard.Next(Dry(5), 1, csv: false));
        Assert.Equal("dups", ImportWizard.Next(Dry(5), 0, csv: false));
        Assert.Equal("dry", ImportWizard.Next(Dry(0), 0, csv: false));
        Assert.Equal("dups", ImportWizard.Next(Dry(2), 3, csv: true));                      // a CSV chose its account with its columns
        Assert.Equal("dry", ImportWizard.Next(Dry(0), 3, csv: true));
    }

    [Fact]
    public void The_rows_of_a_file_are_every_row_the_reader_read() =>
        Assert.Equal(10 + 2 + 3 + 4 + 5 + 6, ImportWizard.Rows(new ImportCounts(10, 2, 3, 4, 0, 0, new Dictionary<string, int> { ["a"] = 5, ["b"] = 6 })));

    [Fact]
    public void Decisions_round_trip_through_the_address_for_any_number_of_rows()
    {
        const string digest = "0123456789abcdef";
        foreach (var count in new[] { 1, 2, 3, 4, 7, 100 })
        {
            var states = Enumerable.Range(0, count).Select(i => (DupState)(i % 3)).ToArray();
            var text = DupDecisions.Encode(digest, states);
            Assert.Equal(states, DupDecisions.Decode(text, digest, count));
            Assert.Matches("^[0-9a-z-]+$", text);
        }
        Assert.Equal(2, DupDecisions.Open([DupState.Open, DupState.New, DupState.Open, DupState.Same]));
    }

    [Fact]
    public void Decisions_of_another_plan_or_of_another_length_leave_every_row_open()
    {
        var states = new[] { DupState.New, DupState.Same, DupState.New, DupState.Same };
        var text = DupDecisions.Encode("aaaaaaaa", states);
        Assert.All(DupDecisions.Decode(text, "bbbbbbbb", 4), s => Assert.Equal(DupState.Open, s));         // another plan: a new mapping changed the list
        Assert.All(DupDecisions.Decode(text, "aaaaaaaa", 9), s => Assert.Equal(DupState.Open, s));         // another list
        Assert.All(DupDecisions.Decode("aaaaaa-zz", "aaaaaaaa", 4), s => Assert.Equal(DupState.Open, s));   // not a decision
        Assert.All(DupDecisions.Decode(null, "aaaaaaaa", 4), s => Assert.Equal(DupState.Open, s));
    }
}
