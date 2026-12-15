using System.Text.Json;
using Base.Data;
using Finance.Accounts;
using Finance.Banks.FinTs;
using Finance.Imports;
using Microsoft.Extensions.DependencyInjection;

namespace Finance.Tests;

/// <summary>The ids an account is found by besides its IBAN, and how a file's reference finds them (migration 041). All values are invented; the only IBAN is the sample one.</summary>
public class AccountIdTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly IbanToken Tokens = new(Convert.ToBase64String(Enumerable.Repeat((byte)9, 32).ToArray()));
    private const string Iban = "DE89370400440532013000", Blz = "37040044", Number = "532013000", Digits18 = "370400440532013000";

    private static string Hex(AccountIdValue id) => Convert.ToHexStringLower(id.Token);
    private static string Hex(string text) => Tokens.Of(text);
    private static readonly Guid A = Guid.NewGuid(), B = Guid.NewGuid();

    private static SourceRows Source(string reference, string name = "Konto Beispiel") =>
        new(Tokens.Of(reference), name, "EUR", null, [], null, [], AccountIds.Candidates(Tokens, reference));

    private static (string, Guid, string) Found(AccountIdValue id, Guid account) => (Hex(id), account, id.Kind);

    [Fact]
    public void An_IBAN_finds_its_account_and_a_German_IBAN_also_by_bank_code_and_number()
    {
        var ids = new List<AccountIdValue>();
        AccountIds.AddIban(ids, Tokens, Iban);
        Assert.Equal(["iban", "acct"], ids.Select(i => i.Kind));
        var found = ids.Select(i => Found(i, A)).ToList();
        Assert.Equal((A, "iban"), Pick(Iban, found));
        Assert.Equal(A, Pick(Digits18, found)?.Item1);                  // the 18 digits of bank code and number: found as its IBAN and as number with bank code (the same account)
        Assert.Equal("3000", ids[0].Last4);
    }

    [Fact]
    public void An_email_finds_its_account_whatever_the_case()
    {
        var ids = new List<AccountIdValue>();
        AccountIds.AddEmail(ids, Tokens, "Erika.Beispiel@Example.com");
        Assert.Equal((A, "email"), Pick("erika.beispiel@example.com", [Found(ids[0], A)]));
    }

    [Fact]
    public void Eighteen_digits_are_read_as_bank_code_and_number_without_leading_zeros()
    {
        var ids = AccountIds.FromFinTs(new FinTsAccount("", "", "0" + Number, null, null, "Konto", "EUR", BankCode: Blz), Tokens);
        Assert.Equal((A, "acct"), Pick(Digits18, [.. ids.Select(i => Found(i, A))]));
    }

    [Fact]
    public void A_depot_is_found_by_the_last_ten_digits_of_a_longer_number()
    {
        var depot = AccountIds.FromFinTs(new FinTsAccount("", "", "7654321", "00", null, "Depot", "EUR", IsDepot: true), Tokens);
        Assert.Equal(["depot"], depot.Select(i => i.Kind));              // no bank code known: only the number
        Assert.Equal((A, "depot"), Pick("500105170007654321", [Found(depot[0], A)]));
        Assert.Equal((A, "depot"), Pick("0007654321", [Found(depot[0], A)]));
        Assert.Null(Pick("500105170007654322", [Found(depot[0], A)]));
    }

    [Fact]
    public void Another_id_finds_an_account_by_an_exact_match_only()
    {
        var id = AccountIds.FromEnableBanking(Json("""{ "account_id": { "other": { "identification": "d3b0a1c2-0000-4000-8000-000000000001", "scheme_name": "OTHER" } } }"""), Tokens);
        Assert.Equal(["other"], id.Select(i => i.Kind));
        var found = id.Select(i => Found(i, A)).ToList();
        Assert.Equal((A, "other"), Pick("D3B0A1C2-0000-4000-8000-000000000001", found));
        Assert.Null(Pick("d3b0a1c2-0000-4000-8000-000000000002", found));
    }

    [Fact]
    public void Two_accounts_with_the_same_reference_leave_the_choice_open()
    {
        var ids = new List<AccountIdValue>();
        AccountIds.AddEmail(ids, Tokens, "erika.beispiel@example.com");
        Assert.Null(Pick("erika.beispiel@example.com", [Found(ids[0], A), Found(ids[0], B)]));
    }

    [Fact]
    public void A_name_that_fits_one_account_is_suggested_and_never_two_for_one_and_never_a_taken_one()
    {
        IReadOnlyList<NamedAccount> accounts = [new(A, "PayPal", "PayPal"), new(B, "Girokonto", "Beispielbank")];
        Assert.Equal(A, AccountMatching.ByNameOf("paypal", accounts, new HashSet<Guid>()));
        Assert.Equal(B, AccountMatching.ByNameOf("Beispielbank Girokonto privat", accounts, new HashSet<Guid>()));
        Assert.Null(AccountMatching.ByNameOf("PayPal", accounts, new HashSet<Guid> { A }));
        Assert.Null(AccountMatching.ByNameOf("Sparkonto Anders", accounts, new HashSet<Guid>()));
        Assert.Null(AccountMatching.ByNameOf("…3000", accounts, new HashSet<Guid>()));
        Assert.Null(AccountMatching.ByNameOf("Girokonto", [.. accounts, new NamedAccount(Guid.NewGuid(), "Girokonto", "Andere Bank")], new HashSet<Guid>()));
    }

    [Fact]
    public void An_Enable_Banking_PayPal_account_carries_an_email_from_its_other_id_and_a_card_only_its_masked_number()
    {
        var paypal = AccountIds.FromEnableBanking(Json("""{ "uid": "u1", "name": "PayPal", "details": "Konto von erika.beispiel@example.com", "account_id": { "other": { "identification": "Erika.Beispiel@example.com", "scheme_name": "EMAIL" } } }"""), Tokens);
        Assert.Equal(["email"], paypal.Select(i => i.Kind));              // the same address twice is one id
        var iban = AccountIds.FromEnableBanking(Json("""{ "account_id": { "iban": "DE89 3704 0044 0532 0130 00" }, "all_account_ids": [ { "identification": "DE89370400440532013000", "scheme_name": "IBAN" } ] }"""), Tokens);
        Assert.Equal(["iban", "acct"], iban.Select(i => i.Kind));
        var card = AccountIds.FromEnableBanking(Json("""{ "account_id": { "other": { "identification": "123456******7890", "scheme_name": "MASKED_PAN" } } }"""), Tokens);
        Assert.Equal(["pan"], card.Select(i => i.Kind));
        var withIban = AccountIds.FromEnableBanking(Json("""{ "account_id": { "iban": "DE89370400440532013000", "other": { "identification": "123456******7890", "scheme_name": "MASKED_PAN" } } }"""), Tokens);
        Assert.DoesNotContain(withIban, i => i.Kind == "pan");
        Assert.Empty(AccountIds.FromEnableBanking(Json("""{ "uid": "u1", "product": "Konto" }"""), Tokens));
    }

    [Fact]
    public void A_FinTS_account_list_becomes_ids_with_bank_code_and_depot_number()
    {
        static FinTsGroup G(params string[] values) => FinTsGroup.Of([.. values.Select(v => v.Length == 0 ? FinTsValue.E() : FinTsValue.T(v))]);
        static FinTsGroup Head(string type, int version) => FinTsGroup.Of(FinTsValue.T(type), FinTsValue.T("5"), FinTsValue.T(version.ToString()));
        var parameters = FinTs.HitansFixture.Merge(
            new FinTsSegment([Head("HIUPD", 6), G("1234567", "", "280", "12345678"), G(Iban), G("kunde1"), G("1"), G("EUR"), G("Erika Musterfrau"), G(""), G("Girokonto Beispiel")]),
            new FinTsSegment([Head("HIUPD", 5), G("7654321", "", "280", "12345678"), G("kunde1"), G("33"), G("EUR"), G("Erika Musterfrau"), G(""), G("Depot Beispiel")]));
        var (cash, depot) = (parameters.Accounts[0], parameters.Accounts[1]);

        var cashIds = AccountIds.FromFinTs(cash, Tokens);
        Assert.Equal(["iban", "acct", "acct", "account"], cashIds.Select(i => i.Kind));       // the IBAN, bank code + number (of the IBAN, and as the bank says it), the number alone
        var depotIds = AccountIds.FromFinTs(depot, Tokens);
        Assert.Equal(["acct", "depot"], depotIds.Select(i => i.Kind));
        Assert.Equal((A, "acct"), Pick("123456780007654321", [.. depotIds.Select(i => Found(i, A))]));
        Assert.Equal((A, "depot"), Pick("0007654321", [.. depotIds.Select(i => Found(i, A))]));
    }

    [Fact]
    public async Task Ids_are_kept_once_and_a_unique_account_is_found_in_the_database_while_a_shared_one_is_not()
    {
        FinanceApp.SkipIfMissing();
        var person = await app.NewPersonAsync("p" + Guid.NewGuid().ToString("N")[..8]);
        var (one, two) = (await person.AccountAsync("Eins"), await person.AccountAsync("Zwei"));
        var store = app.Services.GetRequiredService<AccountIdStore>();
        var mail = new List<AccountIdValue>();
        AccountIds.AddEmail(mail, app.Services.GetRequiredService<IbanToken>(), "erika.beispiel@example.com");

        Assert.Equal(1, await store.AddAsync(person.Id, one, null, mail));
        Assert.Equal(0, await store.AddAsync(person.Id, one, null, mail));                 // idempotent
        var asked = new[] { Hex(mail[0]) };
        Assert.Equal([one], (await store.FindAsync(person.Id, asked)).Select(f => f.AccountId));
        Assert.Empty(await store.FindAsync(Guid.NewGuid(), asked));                         // another person's ids are not seen

        await store.AddAsync(person.Id, two, null, mail);
        var both = await store.FindAsync(person.Id, asked);
        Assert.Equal(2, both.Count);
        Assert.Empty(AccountMatching.ByIds([new SourceRows(Hex(mail[0]), "x", null, null, [], null, [], [new MatchKey("email", Hex(mail[0]))])], both));
        Assert.Equal(2, await app.Db.ScalarAsync<long>("select count(*) from account_ids where user_id = $1", CancellationToken.None, person.Id));
    }

    private static (Guid, string)? Pick(string reference, List<(string, Guid, string)> found) =>
        AccountMatching.ByIds([Source(reference)], found).Values.Select(m => ((Guid, string)?)(m.AccountId, m.Via)).SingleOrDefault();

    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();
}
