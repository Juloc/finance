using Finance.Imports;
using static Finance.Tests.Rows;

namespace Finance.Tests;

/// <summary>The reader of a credit card statement (ARCHITECTURE 5.2): text lines with positions in, one card account out, right to the cent or refused as a whole. Every name, amount and number is invented.</summary>
public class CardStatementTests
{
    private static CardRead Read(string text) => CardStatementReader.Read(CardSample.Lines(text), Tokens);
    private static SourceRows Good(string text) => Read(text) is { Source: { } s } ? s : throw new Xunit.Sdk.XunitException(Read(text).Error!.Code + " " + Read(text).Problem);
    private static DateOnly D(int month, int day) => new(2031, month, day);
    private static string With(string old, string now) => CardSample.Full.Contains(old) ? CardSample.Full.Replace(old, now) : throw new ArgumentException(old);

    [Fact]
    public void The_bookings_are_the_purchases_on_their_day_the_refund_and_the_payment()
    {
        var s = Good(CardSample.Full);
        Assert.Equal(
        [
            (D(3, 30), D(4, 1), 20m, "WWW.BUCHLADEN.EXAMPLE", "LUXEMBOURG LU", false),
            (D(4, 1), null, 50m, "Ikano Bank", "Lastschrifteinzug", true),
            (D(4, 19), D(4, 21), -240m, "MOEBELHAUS BEISPIEL", "MUSTERSTADT DE", false),
            (D(4, 20), D(4, 21), -21m, "Lampenladen", "über Klarna · Berlin DE", false),
        ], s.Candidates.Select(c => (c.BookingDay!.Value, c.ValueDay, c.Money.Amount, c.Counterparty, c.Purpose, c.IsTransfer)));
        Assert.All(s.Candidates, c => Assert.Equal(("EUR", Candidate.Booked), (c.Money.Currency, c.Status)));
        Assert.Empty(s.Refused);
    }

    [Fact]
    public void The_account_is_a_credit_card_found_by_its_contract_which_is_kept_as_a_token_and_four_digits()
    {
        var s = Good(CardSample.Full);
        Assert.Equal((Tokens.Of(CardSample.Contract), "0001", "EUR", "credit_card", "Ikano Bank"), (s.Key, s.IbanLast4, s.Currency, s.MadeKind, s.MadeInstitution));
        Assert.DoesNotContain(CardSample.Contract, System.Text.Json.JsonSerializer.Serialize(s, Ingest.Json));
        Assert.DoesNotContain(CardSample.Iban, System.Text.Json.JsonSerializer.Serialize(s, Ingest.Json));
    }

    [Fact]
    public void The_total_before_opens_the_account_and_the_total_after_is_its_balance_on_the_last_day()
    {
        var s = Good(CardSample.Full);
        Assert.Equal((-1200m, -1391m), (s.Opening!.Money.Amount, s.Candidates[^1].Balance!.Money.Amount));
        Assert.Equal(D(4, 23), s.Candidates[^1].Balance!.AsOf);
        var plan = Ingest.Plan(Guid.CreateVersion7(), ImportFile.Pdf, s, new([], []), D(4, 24));
        Assert.Equal(new PlanBalance(3, Ingest.New, null), plan.Balance);
        Assert.All(plan.Rows, r => Assert.Equal(Ingest.New, r.Outcome));
    }

    [Fact]
    public void Totals_whose_letters_stand_apart_and_a_dash_or_comma_beside_its_place_are_read_as_the_plain_ones()
    {
        // the text layer of a real statement: bold words fall into pieces, and a dash or a comma of a row comes back only near where it stood
        var s = Good(With("Gesamtsaldo alt:", "Gesamtsaldo a l t :").Replace("Saldo gesamt:", "Saldo gesa m t :").Replace("Saldo neu:", "Saldo n eu :")
            .Replace("UMBUCHUNG IN RATENKAUF - ", "UMBUCHUNG - IN RATENKAUF ").Replace("RATENKAUF, 003 MONATE - ", "RATENKAUF, - 003 MONATE ").Replace("Berlin DE  21,00  -", "Berlin DE  21,00  ,  -"));
        var plain = Good(CardSample.Full);
        Assert.Equal(plain.Candidates.Select(c => (c.BookingDay, c.Money, c.Counterparty, c.Purpose)), s.Candidates.Select(c => (c.BookingDay, c.Money, c.Counterparty, c.Purpose)));
        Assert.Equal((plain.Card!.Before, plain.Card.After), (s.Card!.Before, s.Card.After));
        Assert.Equal(plain.Card.Rates, s.Card.Rates);
        Assert.Equal(plain.Card.Starts, s.Card.Starts);
    }

    [Fact]
    public void The_instalments_and_the_next_debit_are_read_beside_the_bookings()
    {
        var card = Good(CardSample.Full).Card!;
        Assert.Equal((D(3, 24), D(4, 23), -1200m, -1391m), (card.From, card.To, card.Before, card.After));
        Assert.Equal([new CardRate("KUECHENSTUDIO BEISPIEL", 50m, 15, 48, 0m), new CardRate("MOEBELHAUS BEISPIEL M", 80m, 1, 3, 0m)], card.Rates);
        Assert.Equal([new CardPlanStart("MOEBELHAUS BEISPI", 240m, 3, D(4, 22), 0m)], card.Starts);
        Assert.Equal(new CardDebit(D(5, 2), 151m, Tokens.Of(CardSample.Iban), "3000"), card.Debit);
        // the payment the bank collected names that account, so the debit there is found as its other half
        Assert.Equal((Tokens.Of(CardSample.Iban), "3000"), (Good(CardSample.Full).Candidates[1].CounterToken, Good(CardSample.Full).Candidates[1].CounterLast4));
    }

    [Fact]
    public void Without_purchases_there_are_only_the_payments()
    {
        var s = Good(CardSample.Of(D(3, 24), D(4, 23), -500m, -430m, [CardSample.Paid(D(4, 1), 50m), CardSample.Paid(D(4, 9), 20m, "Zahlungseingang")], null, [CardSample.Row(D(4, 23), "RATE BEISPIEL (002/010)", 50m, false)]));
        Assert.Equal([(50m, true, true), (20m, true, false)], s.Candidates.Select(c => (c.Money.Amount, c.IsTransfer, c.CounterToken is not null || s.Card!.Debit is null && c.Purpose == "Lastschrifteinzug")));
        Assert.Null(s.Card!.Debit);
    }

    [Fact]
    public void The_instalments_may_go_on_over_a_page_and_have_an_interest_rate()
    {
        var s = Good(With("Buchungen 0,00%", "Buchungen 9,99%").Replace("23.04.31  23.04.31  RATE MOEBELHAUS", "Seite 2 von 3\n#\nIkano Bank\nAbrechnung vom 24.03.2031 bis 23.04.2031\nBelegdatum Buchungsdatum Buchungsdetails  Betrag in EUR\n23.04.31  23.04.31  RATE MOEBELHAUS"));
        Assert.Equal([(15, 9.99m), (1, 9.99m)], s.Card!.Rates.Select(r => (r.Paid, r.Interest!.Value)));
    }

    [Fact]
    public void Two_blocks_of_instalments_keep_their_own_interest_rate()
    {
        var s = Good(With("23.04.31  23.04.31  RATE MOEBELHAUS", "Saldo neu:  0,00\nBuchungen 14,95% Finanzierung\nSaldo alt:  0,00\n23.04.31  23.04.31  RATE MOEBELHAUS"));
        Assert.Equal([0m, 14.95m], s.Card!.Rates.Select(r => r.Interest!.Value));
    }

    [Fact]
    public void Purchases_of_several_cards_are_all_of_the_one_account()
    {
        var s = Good(With("20.04.31  21.04.31  Klarna", "Visa 4000 00XX XXXX 0010\n20.04.31  21.04.31  Klarna"));
        Assert.Equal(4, s.Candidates.Count);
    }

    [Fact]
    public void More_refunds_than_purchases_leave_money_on_the_card()
    {
        var s = Good(CardSample.Of(D(3, 24), D(4, 23), -10m, 35.5m, null, [CardSample.Row(D(4, 2), "BEISPIELHAUS MUSTERSTADT DE", 60m), CardSample.Row(D(4, 3), "BEISPIELHAUS MUSTERSTADT DE", -14.5m)]));
        Assert.Equal(35.5m, s.Card!.After);
        Assert.Equal([60m, -14.5m], s.Candidates.Select(c => c.Money.Amount));
    }

    [Fact]
    public void A_purchase_in_another_currency_counts_in_euro_and_says_what_it_was()
    {
        var s = Good(With("20.04.31  21.04.31  Klarna*Lampenladen Berlin DE  21,00  -", "20.04.31  21.04.31  LAMPS EXAMPLE LONDON GB  GBP 18,00  0,857142  21,00  -"));
        var c = Assert.Single(s.Candidates, c => c.Money.Amount == -21m);
        Assert.Equal(("LAMPS EXAMPLE", "LONDON GB · 18,00 GBP, Kurs 0,857142"), (c.Counterparty, c.Purpose));
    }

    [Fact]
    public void Interest_and_fees_of_the_bank_are_bookings_too()
    {
        var s = Good(With("Visa 4000 00XX XXXX 0002\n", "23.04.31  23.04.31  Sollzinsen  1,50  -\nVisa 4000 00XX XXXX 0002\n").Replace("Saldo gesamt:  1.391,00", "Saldo gesamt:  1.392,50"));
        var c = Assert.Single(s.Candidates, c => c.Money.Amount == -1.5m);
        Assert.Equal(("Ikano Bank", "Sollzinsen"), (c.Counterparty, c.Purpose));
    }

    /// <summary>A PDF can hold a row as one piece without its dash, and the dash as a small piece of its own that stands inside it (seen with a page printed by a browser).</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_dash_inside_a_row_is_no_sign_of_its_amount(bool bothInOne)
    {
        var lines = CardSample.Lines(CardSample.Full).GroupBy(l => (l.Page, Row: (int)(l.Y0 - 40) / 16)).SelectMany(g =>
        {
            var pieces = g.Where(l => l.Text.Length > 1).OrderBy(l => l.X0).ToList();
            var text = string.Join(' ', pieces.Select(l => l.Text));
            if (!text.Contains(" - ")) return g.AsEnumerable();
            var (first, x) = (pieces[0], pieces[0].X0 + text.IndexOf(" - ", StringComparison.Ordinal) * 5 + 5);
            var end = first.X0 + text.Length * 5 + 9;
            var sign = g.Single(l => l.Text.Length == 1);
            if (bothInOne && sign.Text == "-") return [first with { Text = text.Replace(" - ", " "), X1 = end - 9 }, sign with { Text = "- -", X0 = x, X1 = end + 4 }];
            return [first with { Text = text.Replace(" - ", " "), X1 = first.X0 + text.Length * 5 }, new("-", x, first.Y0 + 5, x + 4, first.Y0 + 6.5f, 1f, first.Page),
                sign with { X0 = end, X1 = end + 4 }];
        });
        var s = CardStatementReader.Read(lines, Tokens).Source!;
        Assert.Equal(Good(CardSample.Full).Candidates.Select(c => (c.BookingDay, c.Money.Amount)), s.Candidates.Select(c => (c.BookingDay, c.Money.Amount)));
        Assert.Equal(("MOEBELHAUS BEISPI", 240m, 3), (s.Card!.Starts[0].Merchant, s.Card.Starts[0].Amount, s.Card.Starts[0].Months));
    }

    [Fact]
    public void A_total_that_is_off_by_a_cent_refuses_the_file_and_says_which()
    {
        var read = Read(With("Saldo gesamt:  1.391,00", "Saldo gesamt:  1.391,01"));
        Assert.Null(read.Source);
        Assert.Equal("import.card_sum", read.Error!.Code);
        Assert.Equal(new CardProblem(-1391m, -1391.01m), read.Problem);
    }

    [Theory]
    [InlineData("Visa 4000 00XX XXXX 0002\n", "22.04.31  22.04.31  Etwas Unbekanntes  5,00  -\nVisa 4000 00XX XXXX 0002\n", "22.04.31 22.04.31 Etwas Unbekanntes 5,00 -")]    // a row of the purchases that stands under no card
    [InlineData("20.04.31  21.04.31  Klarna*Lampenladen Berlin DE  21,00  -", "20.04.31  21.04.31  Klarna*Lampenladen Berlin DE  21,00", "20.04.31 21.04.31 Klarna*Lampenladen Berlin DE 21,00")]    // no sign
    [InlineData("20.04.31  21.04.31  Klarna*Lampenladen", "20.04.31  Klarna*Lampenladen", "20.04.31 Klarna*Lampenladen Berlin DE 21,00 -")]    // one day only
    [InlineData("20.04.31  21.04.31  Klarna", "32.04.31  21.04.31  Klarna", "32.04.31 21.04.31 Klarna*Lampenladen Berlin DE 21,00 -")]
    [InlineData("(015/048)", "(049/048)", "23.04.31 23.04.31 RATE KUECHENSTUDIO BEISPIEL (049/048) 50,00")]
    [InlineData("01.04.31  Lastschrifteinzug  50,00", "01.04.31  Irgendwas  50,00", "01.04.31 Irgendwas 50,00 +")]
    [InlineData("Saldo gesamt:  1.391,00  -", "Saldo gesamt:  1.391,00", "Saldo gesamt: 1.391,00")]
    public void A_row_that_is_not_understood_refuses_the_file_and_is_named(string old, string now, string row)
    {
        var read = Read(With(old, now));
        Assert.Null(read.Source);
        Assert.Equal("import.card_row", read.Error!.Code);
        Assert.Equal(row, read.Problem!.Row);
    }

    [Theory]
    [InlineData("Eine andere Bank\nAbrechnung vom 24.03.2031 bis 23.04.2031\nVertrags-ID: 123456789", "import.pdf_unknown")]
    [InlineData("Ikano Bank\nEin Brief ohne Zeitraum", "import.pdf_unknown")]
    [InlineData("Ikano Bank\nAbrechnung vom 24.03.2031 bis 23.04.2031", "import.card_head")]
    [InlineData("Ikano Bank\nAbrechnung vom 24.03.2031 bis 23.04.2031\nVertrags-ID: 123456789", "import.card_totals")]
    [InlineData("", "import.pdf_no_text")]
    public void Another_pdf_is_refused_with_what_can_be_read(string text, string code) => Assert.Equal(code, Read(text).Error!.Code);

    [Theory]
    [InlineData("MOEBELHAUS BEISPIEL MUSTERSTADT DE", "MOEBELHAUS BEISPIEL", "MUSTERSTADT DE")]
    [InlineData("LADEN BAD MUSTERSTADT DE", "LADEN", "BAD MUSTERSTADT DE")]
    [InlineData("APPS EXAMPLE.COM/BILL IE", "APPS EXAMPLE.COM/BILL", "IE")]     // no plain word: only the country
    [InlineData("BEISPIEL DE", "BEISPIEL", "DE")]                                // the name is never taken off
    [InlineData("BEISPIEL HANDELS GMBH DE", "BEISPIEL HANDELS GMBH", "DE")]
    [InlineData("BEISPIEL HANDELS KG", "BEISPIEL HANDELS KG", "")]
    [InlineData("Beispiel ohne Ort", "Beispiel ohne Ort", "")]
    public void The_place_is_taken_off_the_name_where_it_can_be_told_apart(string text, string name, string place) => Assert.Equal((name, place, false), CardStatementReader.Merchant(text));

    [Fact]
    public void The_same_statement_has_the_same_keys_and_the_next_one_never_the_same()
    {
        var account = Guid.CreateVersion7();
        var twice = new[] { CardSample.Row(D(4, 23), "BAECKER BEISPIEL MUSTERSTADT DE", -3m), CardSample.Row(D(4, 23), "BAECKER BEISPIEL MUSTERSTADT DE", -3m) };
        var april = Good(CardSample.Of(D(3, 24), D(4, 23), 0m, -6m, null, twice));
        var may = Good(CardSample.Of(D(4, 24), D(5, 23), -6m, -9m, null, twice[..1]));
        string?[] Keys(SourceRows s) => Ingest.Keys(account, ImportFile.Pdf, s.Candidates, s.Card!.To);
        Assert.Equal(Keys(april), Keys(Good(CardSample.Of(D(3, 24), D(4, 23), 0m, -6m, null, twice))));
        Assert.Equal(3, Keys(april).Concat(Keys(may)).Distinct().Count());
        // booked with the April statement, an equal purchase of the same day in May's is a third one
        var stored = april.Candidates.Select((c, i) => new StoredBooking(Guid.CreateVersion7(), Keys(april)[i]!, c.Day, c.Money.Amount, "EUR", Bookings.Counterparty.Normalise(c.Counterparty), false)).ToList();
        Assert.Equal(Ingest.New, Ingest.Plan(account, ImportFile.Pdf, may, new(stored, []), D(5, 24)).Rows.Single().Outcome);
        Assert.All(Ingest.Plan(account, ImportFile.Pdf, april, new(stored, []), D(5, 24)).Rows, r => Assert.Equal(Ingest.Same, r.Outcome));
    }
}
