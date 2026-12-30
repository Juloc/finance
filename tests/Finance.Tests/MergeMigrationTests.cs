using Base.Accounts;
using Base.Data;
using Base.Web;
using Npgsql;

namespace Finance.Tests;

/// <summary>086 reaches a database that already has 087 (a development server took that one first): the runner applies what is missing, whatever its number.</summary>
public class MergeMigrationTests
{
    [Fact]
    public async Task The_merges_migration_runs_after_the_one_numbered_above_it()
    {
        FinanceApp.SkipIfMissing();
        var ct = CancellationToken.None;
        var admin = Environment.GetEnvironmentVariable("FINANCE_TEST_DB")!;
        var schema = "t_" + Guid.NewGuid().ToString("N");
        await using var outside = NpgsqlDataSource.Create(admin);
        await outside.ExecAsync($"create schema {schema}", ct);
        try
        {
            await using var db = NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(admin) { SearchPath = schema }.ConnectionString);
            var all = FinanzenHost.Migrations;
            var without = MigrationSet.From(all.Name, [.. all.Scripts.Where(s => !s.Id.EndsWith("/086_merges", StringComparison.Ordinal))]);
            Assert.Contains(without.Scripts, s => s.Id.EndsWith("/087_access_ended", StringComparison.Ordinal));
            await new Migrator(db, [AccountsModule.Migrations, BaseApp.Migrations, without]).RunAsync(ct);
            var after = await new Migrator(db, [AccountsModule.Migrations, BaseApp.Migrations, all]).RunAsync(ct);
            Assert.Equal(["app/086_merges"], after);
            Assert.Equal(0, await db.ScalarAsync<long>("select count(*) from merges", ct));
        }
        finally { await outside.ExecAsync($"drop schema {schema} cascade", ct); }
    }
}
