using Base.Data;

namespace Finance.Tests;

/// <summary>050_merchant_code_names.sql: a merchant the import named whose name is a reference code gets the name of the bank's texts; the person's merchants stay. Invented rows.</summary>
public class MerchantCodeNameMigrationTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;

    private async Task<Guid> MerchantOfAsync(Person p, Guid account, string name, string bankText, string source)
    {
        var merchant = Guid.NewGuid();
        await app.Db.ExecAsync("insert into merchants (id, user_id, name, name_norm, created_at, updated_at) values ($1, $2, $3, upper($3), now(), now())", None, merchant, p.Id, name);
        await app.Db.ExecAsync("insert into merchant_spellings (id, user_id, merchant_id, spelling_norm, created_at) values (gen_random_uuid(), $1, $2, upper($3), now())", None, p.Id, merchant, name);
        var booking = await p.BookingAsync(account, "2026-10-01", -5m, bankText);
        await app.Db.ExecAsync("update bookings set merchant_id = $2, merchant_source = $3 where id = $1", None, booking, merchant, source);
        return merchant;
    }

    [Fact]
    public async Task A_code_name_of_an_imported_merchant_becomes_the_name_before_the_star_and_the_bookings_stay()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("mg" + Guid.NewGuid().ToString("N")[..8]);
        var account = await p.AccountAsync("Girokonto");
        var coded = await MerchantOfAsync(p, account, "A-1a2b3c4d5e6f", "BEISPIELGRAB* A-1a2b3c4d5e6f", "import");
        var byPerson = await MerchantOfAsync(p, account, "B-9k2m4x7q", "ANDERER LADEN* B-9k2m4x7q", "manual");
        var real = await MerchantOfAsync(p, account, "Echter Laden", "ECHTER LADEN* B-1111zzzz", "import");
        var noStar = await MerchantOfAsync(p, account, "99887766", "99887766", "import");
        var sql = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "Finance", "Migrations", "050_merchant_code_names.sql"), None);

        await app.Db.ExecAsync(sql, None);
        await app.Db.ExecAsync(sql, None);                                  // again: nothing more changes

        async Task<string?> NameAsync(Guid id) => await app.Db.ScalarAsync<string>("select name from merchants where id = $1", None, id);
        Assert.Equal("Beispielgrab", await NameAsync(coded));
        Assert.Equal("B-9k2m4x7q", await NameAsync(byPerson));              // the person's own merchant is not touched
        Assert.Equal("Echter Laden", await NameAsync(real));
        Assert.Equal("99887766", await NameAsync(noStar));                  // no text to take a name from
        Assert.Equal(1L, await app.Db.ScalarAsync<long>("select count(*) from bookings where user_id = $1 and merchant_id = $2", None, p.Id, coded));
        Assert.Equal("BEISPIELGRAB", await app.Db.ScalarAsync<string>("select name_norm from merchants where id = $1", None, coded));
        Assert.Equal(2L, await app.Db.ScalarAsync<long>("select count(*) from merchant_spellings where user_id = $1 and merchant_id = $2", None, p.Id, coded));
    }
}
