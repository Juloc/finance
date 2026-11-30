using Finance.Tax;

namespace Finance.Tests;

/// <summary>The pure rules of the tax sorter (ARCHITECTURE 20.2, 20.8): no database, no clock.</summary>
public class TaxRulesTests
{
    private static TaxRow Row(string counterparty = "Muster GmbH", string purpose = "", string? categoryKey = null, decimal amount = -50m, string merchant = "", bool contract = false, Guid? merchantId = null, Guid? categoryId = null) =>
        new(Guid.NewGuid(), null, new DateOnly(2026, 3, 4), amount, "EUR", categoryId, categoryKey, merchantId, merchant, counterparty, Finance.Bookings.Counterparty.Normalise(counterparty), purpose, contract);

    private static TaxMatch? Eval(TaxRow row, params TaxMapping[] mappings) => TaxRules.Evaluate(row, new TaxMappings(mappings));

    [Theory]
    [InlineData("Spende an Hilfswerk", "spenden", 0.78, "donation_keyword")]
    [InlineData("Udemy Online Kurs", "werbungskosten.fortbildung", 0.72, "education_keyword")]
    [InlineData("JetBrains s.r.o.", "werbungskosten.software", 0.62, "software_keyword")]
    [InlineData("Elektriker Meier", "haushalt.handwerker", 0.58, "handyman_keyword")]
    [InlineData("Gartenpflege Grün", "haushalt.nahe_dienstleistungen", 0.55, "household_service_keyword")]
    [InlineData("Haftpflichtversicherung Beitrag", "sonderausgaben.versicherungen", 0.50, "insurance_keyword")]
    [InlineData("Drucker Patronen", "werbungskosten.arbeitsmittel", 0.48, "work_equipment_keyword")]
    public void Each_keyword_family_has_its_code_its_score_and_its_reason(string text, string code, double score, string reason)
    {
        var match = Eval(Row(text));

        Assert.NotNull(match);
        Assert.Equal((code, (decimal)score, "keyword", reason), (match.Code, match.Confidence, match.Source, match.Reason));
        Assert.Equal(100m, match.EligiblePercent);
    }

    [Fact]
    public void A_text_without_a_keyword_gives_nothing_and_every_score_is_over_the_floor()
    {
        Assert.Null(Eval(Row("Bäckerei Schmidt", "Brötchen")));
        Assert.Null(Eval(Row("", "")));
        // the lowest family is above the floor, so what surfaces is only what a rule named; below it nothing is ever stored
        Assert.True(0.48m > TaxRules.Floor);
    }

    [Theory]
    [InlineData("Dock 7 Hafen", false)]
    [InlineData("Docking Station Hub", true)]
    [InlineData("Office Depot", false)]
    [InlineData("Microsoft Office Abo", true)]
    [InlineData("Reinigungsmittel Markt", false)]
    [InlineData("Büroklammern", false)]
    [InlineData("Büro Bedarf", true)]
    [InlineData("Versicherungsmakler Müller", false)]
    public void Keywords_are_whole_words_and_the_two_ambiguous_ones_only_as_phrases(string text, bool matches) =>
        Assert.Equal(matches, Eval(Row(text)) is not null);

    [Theory]
    [InlineData("Katastrophenspende Fluthilfe", true)]
    [InlineData("Gebäudereinigung Nord", true)]
    [InlineData("Spendenquittung Verein", false)]
    public void A_compound_word_matches_by_its_last_part_only_where_the_list_says_so(string text, bool matches) =>
        Assert.Equal(matches, Eval(Row(text)) is not null);

    [Fact]
    public void The_text_looked_at_is_the_merchant_the_counterparty_and_the_purpose()
    {
        // a foundation alone is only worth a look ("prüfen"), never a strong donation
        var foundation = Eval(Row("ZXY", merchant: "Stiftung Warentest"))!;
        Assert.Equal(("spenden", "check"), (foundation.Code, TaxRules.Strength(foundation.Confidence)));
        Assert.Equal("strong", TaxRules.Strength(Eval(Row("Stiftung Beispiel", purpose: "Spende"))!.Confidence));
        Assert.Equal("spenden", Eval(Row("ZXY", purpose: "Spende Dezember"))!.Code);
        Assert.Equal("spenden", Eval(Row("Hilfswerk e.V."))!.Code);
    }

    [Theory]
    [InlineData("insurance", "sonderausgaben.versicherungen", 0.50, "category_insurance")]
    [InlineData("insurance.health", "sonderausgaben.versicherungen", 0.50, "category_insurance")]
    [InlineData("donations", "spenden", 0.78, "category_donations")]
    [InlineData("education", "werbungskosten.fortbildung", 0.72, "category_education")]
    [InlineData("subscriptions.software", "werbungskosten.software", 0.62, "category_software")]
    public void A_category_counts_by_its_stable_key_and_its_children_too(string key, string code, double score, string reason)
    {
        var match = Eval(Row("Neutral AG", categoryKey: key));

        Assert.Equal((code, (decimal)score, "category", reason), (match!.Code, match.Confidence, match.Source, match.Reason));
    }

    [Theory]
    [InlineData("subscriptions.streaming")]
    [InlineData("insurancex")]
    [InlineData("food.groceries")]
    public void A_category_that_is_not_in_the_table_decides_nothing(string key) => Assert.Null(Eval(Row("Neutral AG", categoryKey: key)));

    [Fact]
    public void A_category_and_a_keyword_that_name_the_same_code_add_eight_hundredths()
    {
        var match = Eval(Row("Allianz Versicherung", categoryKey: "insurance"));

        Assert.Equal(("sonderausgaben.versicherungen", 0.58m, "combined"), (match!.Code, match.Confidence, match.Reason));
        // another code: no agreement, the higher one stands alone
        var apart = Eval(Row("Spende Verein", categoryKey: "insurance"))!;
        Assert.Equal(("spenden", 0.78m, "keyword"), (apart.Code, apart.Confidence, apart.Source));
    }

    [Fact]
    public void A_contracts_payment_adds_a_tenth_and_the_score_never_passes_ninety_five_hundredths()
    {
        Assert.Equal(0.60m, Eval(Row("Allianz Versicherung", contract: true))!.Confidence);
        Assert.Equal(0.95m, Eval(Row("Spende", categoryKey: "donations", contract: true))!.Confidence);          // 0.78 + 0.08 + 0.10 = 0.96, capped
        Assert.Equal(0.95m, Eval(Row("Spende", categoryKey: "donations", contract: true))!.Confidence);
        Assert.Null(Eval(Row("Bäckerei", contract: true)));                                                         // a bonus never makes a match out of nothing
    }

    [Fact]
    public void The_order_is_a_mapping_then_the_category_then_a_keyword_and_an_exclude_gives_nothing()
    {
        var merchant = Guid.NewGuid();
        var include = new TaxMapping(Guid.NewGuid(), TaxMapping.Merchant, merchant, null, null, TaxMapping.Include, "werbungskosten.fachliteratur", 60m);
        var row = Row("Spende Verein", categoryKey: "insurance", merchantId: merchant);

        var match = Eval(row, include)!;
        Assert.Equal(("werbungskosten.fachliteratur", 0.95m, "mapping", "user_mapping", 60m), (match.Code, match.Confidence, match.Source, match.Reason, match.EligiblePercent));
        Assert.Null(Eval(row, include with { Action = TaxMapping.Exclude, TaxCode = null }));
        // a mapping gets no bonus: it is already the person's word
        Assert.Equal(0.95m, Eval(Row("x", merchantId: merchant, contract: true), include)!.Confidence);
    }

    [Fact]
    public void A_merchants_mapping_beats_the_counterpartys_and_that_beats_the_categorys()
    {
        var (merchant, category) = (Guid.NewGuid(), Guid.NewGuid());
        var byMerchant = new TaxMapping(Guid.NewGuid(), TaxMapping.Merchant, merchant, null, null, TaxMapping.Include, "spenden", 100m);
        var byName = new TaxMapping(Guid.NewGuid(), TaxMapping.Counterparty, null, "ACME SHOP", null, TaxMapping.Include, "sonstige", 100m);
        var byCategory = new TaxMapping(Guid.NewGuid(), TaxMapping.Category, null, null, category, TaxMapping.Include, "haushalt.handwerker", 100m);

        Assert.Equal("spenden", Eval(Row("Acme Shop", merchantId: merchant, categoryId: category), byCategory, byName, byMerchant)!.Code);
        Assert.Equal("sonstige", Eval(Row("Acme Shop", categoryId: category), byCategory, byName, byMerchant)!.Code);
        Assert.Equal("haushalt.handwerker", Eval(Row("Other", categoryId: category), byCategory, byName, byMerchant)!.Code);
        Assert.Null(Eval(Row("Other"), byCategory, byName, byMerchant));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(25.5)]
    public void Income_a_zero_and_a_booking_refunded_in_full_are_never_candidates(double amount) =>
        Assert.Null(Eval(Row("Spende Verein", amount: (decimal)amount)));

    [Fact]
    public void Every_reason_the_rules_can_give_is_one_of_the_listed_ones()
    {
        var seen = new[] { Eval(Row("Spende"))!.Reason, Eval(Row("x", categoryKey: "donations"))!.Reason, Eval(Row("Spende", categoryKey: "donations"))!.Reason };
        Assert.All(seen, r => Assert.Contains(r, TaxRules.Reasons));
        Assert.Equal(TaxRules.Reasons.Count, TaxRules.Reasons.Distinct().Count());
    }

    [Theory]
    [InlineData(0.70, "strong")]
    [InlineData(0.69, "check")]
    [InlineData(0.40, "check")]
    public void The_score_is_a_word_and_a_strong_hint_starts_at_seventy_hundredths(double score, string word) => Assert.Equal(word, TaxRules.Strength((decimal)score));

    [Fact]
    public void The_catalogue_has_fourteen_codes_each_known_and_every_target_of_the_rules_is_in_it()
    {
        Assert.Equal(14, GermanyTax.Catalogue.Count);
        Assert.Equal(GermanyTax.Catalogue.Count, GermanyTax.Catalogue.Select(e => e.Code).Distinct().Count());
        Assert.All(GermanyTax.Catalogue.Where(e => e.Parent is not null), e => Assert.True(GermanyTax.Knows(e.Parent)));
        Assert.Equal("DE-2026-v1", GermanyTax.RuleVersion(2026));
        Assert.False(GermanyTax.Supports(2024));
        Assert.True(GermanyTax.Supports(2025));
        // every code the rules can name is in the catalogue
        foreach (var text in new[] { "Spende", "Udemy", "Jetbrains", "Elektriker", "Gartenpflege", "Versicherung", "Drucker" }) Assert.True(GermanyTax.Knows(Eval(Row(text))!.Code));
        foreach (var key in new[] { "insurance", "donations", "education", "subscriptions.software" }) Assert.True(GermanyTax.Knows(Eval(Row("x", categoryKey: key))!.Code));
    }

    [Theory]
    [InlineData(0.01, 50, 0.01)]        // 0.005, a half goes away from zero
    [InlineData(-0.01, 50, -0.01)]
    [InlineData(0.03, 50, 0.02)]        // 0.015
    [InlineData(-0.03, 50, -0.02)]
    [InlineData(0.04, 50, 0.02)]        // exactly 0.02
    [InlineData(10.00, 33.3, 3.33)]     // 3.330
    [InlineData(10.01, 33.3, 3.33)]     // 3.33333 is below a half
    [InlineData(10.05, 10, 1.01)]       // 1.005 is a half
    [InlineData(10.04, 10, 1.00)]       // 1.004 is below one
    [InlineData(80.00, 100, 80.00)]
    [InlineData(80.00, 0, 0.00)]
    public void A_share_is_rounded_once_to_the_cent_a_half_away_from_zero(double amount, double percent, double eligible) =>
        Assert.Equal((decimal)eligible, Money.Percent(Money.Of((decimal)amount, "EUR").Value, (decimal)percent).Amount);

    [Theory]
    [InlineData(5, 10, 1)]              // 0.5 yen is a half
    [InlineData(4, 10, 0)]              // 0.4
    [InlineData(-5, 10, -1)]
    public void A_share_follows_the_currencys_own_minor_unit(double amount, double percent, double eligible)
    {
        var share = Money.Percent(Money.Of((decimal)amount, "JPY").Value, (decimal)percent);

        Assert.Equal(((decimal)eligible, "JPY"), (share.Amount, share.Currency));
    }

    [Theory]
    [InlineData(-0.1)]
    [InlineData(100.1)]
    public void A_share_outside_zero_to_a_hundred_is_a_bug_in_the_caller(double percent) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => Money.Percent(Money.Of(1m, "EUR").Value, (decimal)percent));

    [Fact]
    public void A_sum_of_shares_is_the_sum_of_rounded_shares_and_is_not_rounded_again()
    {
        // three bookings of 0.03 at 50 % are 0.02 each, 0.06 together; the share of the sum (0.09 at 50 %) would be 0.05
        var each = Money.Percent(Money.Of(0.03m, "EUR").Value, 50m);
        Assert.Equal(0.06m, each.Amount * 3);
        Assert.NotEqual(Money.Percent(Money.Of(0.09m, "EUR").Value, 50m).Amount, each.Amount * 3);
    }

    private static string Texts(string language) => File.ReadAllText(Path.Combine(Repository.Root, "src", "Finance", "wwwroot", "i18n", language + ".js"));

    [Fact]
    public void Every_code_reason_strength_and_checklist_line_has_a_text_in_both_languages_and_the_german_names_are_the_pages()
    {
        var checks = new[] { "open_suggestions", "share_unchecked", "receipt_missing", "possible_doubles", "price_changed", "year_not_over", "none" };
        foreach (var language in new[] { "de", "en" })
        {
            var texts = Texts(language);
            var wanted = GermanyTax.Catalogue.SelectMany(e => new[] { $"tax.code.{e.Code}", $"tax.code.{e.Code}.sub" })
                .Concat(TaxRules.Reasons.Select(r => "tax.reason." + r)).Concat(["tax.strength.strong", "tax.strength.check"]).Concat(checks.Select(c => "tax.check." + c))
                .Concat(["tax.status.suggested", "tax.status.confirmed", "tax.status.rejected", "hint.tax.year", "data.kind.tax_candidates", "data.kind.tax_mappings"]);
            Assert.All(wanted, key => Assert.Contains($"'{key}':", texts));
        }
        // the file for the tax return speaks German, and says what the page says
        var de = Texts("de");
        Assert.All(GermanyTax.Catalogue, e => Assert.Contains($"'tax.code.{e.Code}': '{e.Name}',", de));
        // and the page's list of codes is the catalogue
        var list = System.Text.RegularExpressions.Regex.Match(File.ReadAllText(Path.Combine(Repository.Root, "src", "Finance", "wwwroot", "pages", "tax.js")), @"const CODES = \[(.*?)\];", System.Text.RegularExpressions.RegexOptions.Singleline).Groups[1].Value;
        Assert.Equal(GermanyTax.Catalogue.Select(e => e.Code), System.Text.RegularExpressions.Regex.Matches(list, "'([a-z_.]+)'").Select(m => m.Groups[1].Value));
    }
}
