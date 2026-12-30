using Base.Core;
using Base.Data;
using Base.Service;
using System.Text.Json.Nodes;
using Base.Accounts;
using Finance.Secrets;
using Microsoft.Extensions.DependencyInjection;
using Finance.Services;
using static Finance.Tests.BankKit;

namespace Finance.Tests;

/// <summary>The numbers asked about are the numbers that come out; a sync, an import and a merge at once; and everything merged and taken back is as before. Every name and figure is invented.</summary>
public partial class MergeTests
{
    private Task<decimal> SpentOnAsync(Person p, params Guid[] accounts) =>
        app.Db.ScalarAsync<decimal>("select coalesce(-sum(amount), 0) from counted_rows where user_id = $1 and account_id = any($2) and amount < 0", None, p.Id, accounts);

    // O3
    [Fact]
    public async Task What_the_list_says_stops_counting_is_what_stops_counting()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync("Girokonto");
        async Task<(Guid File, Guid Bank)> PairAsync(int ago, decimal amount) =>
            (await SeedAsync(p, account, Ago(ago), amount, "Laden " + ago, bank: false), await SeedAsync(p, account, Ago(ago), amount, "Laden " + ago, bank: true));
        var takenOver = await PairAsync(3, -100m);
        var relinked = await PairAsync(6, -50m);
        var split = await PairAsync(9, -30m);
        var refunded = await PairAsync(12, -20m);
        await PairAsync(15, -10m);
        await LinkAsync("auto", takenOver.Bank, await OtherAsync(p, 100m, 3));
        var (auto, hand) = (await OtherAsync(p, 50m, 6), await OtherAsync(p, 50m, 6));
        await LinkAsync("auto", relinked.File, auto);
        await LinkAsync("manual", relinked.Bank, hand);
        await app.Db.ExecAsync("update bookings set shown_purpose = 'x', note = 'n' where id = $1", None, relinked.File);
        await app.Db.ExecAsync("insert into booking_lines (id, user_id, booking_id, amount, note, sort) values (gen_random_uuid(), $1, $2, -25, '', 0), (gen_random_uuid(), $1, $2, -5, '', 1)", None, p.Id, split.Bank);
        await app.Db.ExecAsync("update bookings set note = 'n' where id = $1", None, split.File);
        await app.Db.ExecAsync("update bookings set refund_of_id = $2 where id = $1", None, await SeedAsync(p, account, Ago(1), 20m, "Laden 12", bank: false), refunded.Bank);

        var before = await SpendingAsync(p);
        var view = await PairsAsync(p, account);
        var card = Assert.Single((await DoublesAsync(p)).Clear);
        var done = await MergeAsync(p, view);
        Assert.True(done.Ok, done.Error?.Code);
        var gone = before - await SpendingAsync(p);
        Assert.Equal((gone, gone), (view.TooMuch.Single().Amount, card.TooMuch.Single().Amount));
    }

    [Fact]
    public async Task What_the_question_about_two_accounts_says_is_after_is_after()
    {
        FinanceApp.SkipIfMissing();
        var (link, file) = await TwoAccountsAsync();
        var (p, bank) = (link.Person, link.AccountId);
        async Task<Guid> RowAsync(Guid account, decimal amount) => await app.Db.ScalarAsync<Guid>("select id from bookings where account_id = $1 and amount = $2", None, account, amount);
        // taken over from the bank's row, lost to a link by hand, between the two halves, a split
        await LinkAsync("auto", await RowAsync(bank, -1m), await OtherAsync(p, 1m, 1));
        await LinkAsync("auto", await RowAsync(file, -2m), await OtherAsync(p, 2m, 2));
        await LinkAsync("manual", await RowAsync(bank, -2m), await OtherAsync(p, 2m, 2));
        await app.Db.ExecAsync("update bookings set note = 'n' where id = $1", None, await RowAsync(file, -2m));
        await LinkAsync("auto", await RowAsync(file, -45m), await SeedAsync(p, bank, Ago(45), 45m, "Eigenes Konto", bank: true));
        await app.Db.ExecAsync("insert into booking_lines (id, user_id, booking_id, amount, note, sort) values (gen_random_uuid(), $1, $2, -3, '', 0)", None, p.Id, await RowAsync(bank, -3m));
        await app.Db.ExecAsync("insert into balances (id, user_id, account_id, amount, currency, type, source, as_of, captured_at) values (gen_random_uuid(), $1, $2, 900, 'EUR', 'CLBD', 'file', current_date, now())", None, p.Id, file);

        var before = await SpentOnAsync(p, file, bank);
        var view = Assert.Single((await DoublesAsync(p)).Accounts);
        Assert.Equal(before, view.SpendingNow);
        var done = await RunAsync<MergeDoubleAccounts, MergeAccountsInput, Merged>(p, new(file, bank, view.Fingerprint));
        Assert.True(done.Ok, done.Error?.Code);
        Assert.Equal(view.SpendingAfter, await SpentOnAsync(p, bank));
        var worth = (await p.OkAsync(p.Get("/api/accounts"))).ToString();
        Assert.True(view.WorthAfter is not null, worth);
        var balance = await app.Db.QueryAsync("select id, account_id, amount, trim(currency), type, source, as_of, captured_at from balances where account_id = $1",
            r => new Finance.Balances.Balance(r.GetGuid(0), r.GetGuid(1), r.GetDecimal(2), r.GetString(3), r.GetString(4), r.GetString(5), r.GetFieldValue<DateOnly>(6), r.Time(7)), None, bank);
        Assert.Equal(view.WorthAfter, Finance.Balances.CurrentBalance.Choose(balance, "EUR").Headline?.Amount);
    }

    // O4
    [Fact]
    public async Task A_sync_an_import_and_a_merge_of_one_account_at_once_end_right()
    {
        FinanceApp.SkipIfMissing();
        var (link, file) = await TwoAccountsAsync();
        var (p, bank) = (link.Person, link.AccountId);
        var view = Assert.Single((await DoublesAsync(p)).Accounts);
        var camt = "<?xml version=\"1.0\" encoding=\"UTF-8\"?><Document xmlns=\"urn:iso:std:iso:20022:tech:xsd:camt.053.001.02\"><BkToCstmrStmt><GrpHdr><MsgId>M</MsgId></GrpHdr><Stmt><Id>S</Id><Acct><Id><Othr><Id>1</Id></Othr></Id><Ccy>EUR</Ccy></Acct>"
            + $"<Ntry><Amt Ccy=\"EUR\">99.00</Amt><CdtDbtInd>DBIT</CdtDbtInd><Sts>BOOK</Sts><BookgDt><Dt>{Ago(70):yyyy-MM-dd}</Dt></BookgDt><NtryDtls><TxDtls><RltdPties><Cdtr><Nm>Aus Datei Neu</Nm></Cdtr></RltdPties></TxDtls></NtryDtls></Ntry></Stmt></BkToCstmrStmt></Document>";
        var dry = await p.OkAsync(p.UploadAsync("b.xml", System.Text.Encoding.UTF8.GetBytes(camt), ("accountId", bank.ToString())));
        var run = dry.GetProperty("accounts")[0];
        Rows(app, [.. Enumerable.Range(1, 40).Select(i => Tx("ER-" + i, Ago(i).ToString("yyyy-MM-dd"), -(decimal)i, "Laden " + i)), Tx("ER-NEW", Ago(0).ToString("yyyy-MM-dd"), -7m, "Neuer Laden")]);

        var sync = SyncAsync(app, link);
        var import = p.OkAsync(p.Post($"/api/imports/{run.GetProperty("runId").GetGuid()}/apply", new { digest = run.GetProperty("digest").GetString() }));
        var merge = RunAsync<MergeDoubleAccounts, MergeAccountsInput, Merged>(p, new(file, bank, view.Fingerprint));
        await Task.WhenAll(sync, import, merge).WaitAsync(TimeSpan.FromSeconds(60));
        var done = await merge;
        if (!done.Ok)
        {
            // the sync or the import came first: the numbers changed, and the person is asked again
            Assert.Equal("merge.changed", done.Error!.Code);
            var again = Assert.Single((await DoublesAsync(p)).Accounts);
            done = await RunAsync<MergeDoubleAccounts, MergeAccountsInput, Merged>(p, new(file, bank, again.Fingerprint));
        }
        Assert.True(done.Ok, done.Error?.Code);
        Assert.Equal((47L, 1035m + 7m + 99m), (await CountAsync(bank), await SpendingAsync(p)));
    }

    private async Task<SortedDictionary<string, string[]>> SnapshotAsync(Person p, IReadOnlyDictionary<string, string> exceptions)
    {
        var tables = await app.Db.QueryAsync(
            """
            select c.table_name from information_schema.columns c join information_schema.tables t using (table_schema, table_name)
            where c.table_schema = current_schema() and c.column_name = 'user_id' and t.table_type = 'BASE TABLE'
            """, r => r.GetString(0), None);
        var found = new SortedDictionary<string, string[]>(StringComparer.Ordinal);
        foreach (var table in tables.Where(t => !exceptions.ContainsKey(t)))
            found[table] = [.. await app.Db.QueryAsync($"select (to_jsonb(t) - 'updated_at')::text from {table} t where user_id = $1 order by 1", r => r.GetString(0), None, p.Id)];
        // the one field compared by what it holds: the bank's raw answer is sealed anew (another nonce) for a row the way back writes what the bank says to
        var box = app.Services.GetRequiredService<SecretBox>();
        found["bookings"] = [.. found["bookings"].Select(line =>
        {
            var row = (JsonObject)JsonNode.Parse(line)!;
            if (row["raw"]?.GetValue<string>() is { } hex && box.Open("bookings", "raw", row["id"]!.GetValue<Guid>(), Convert.FromHexString(hex[2..])) is { } plain) row["raw"] = plain;
            return row.ToJsonString();
        }).Order(StringComparer.Ordinal)];
        // a share has no owner of its own: the account's
        found["account_shares"] = [.. await app.Db.QueryAsync("select to_jsonb(s)::text from account_shares s join accounts a on a.id = s.account_id where a.user_id = $1 order by 1", r => r.GetString(0), None, p.Id)];
        return found;
    }

    /// <summary>A person with something in every corner of the app, everything on it stored twice: by a file and by the bank.</summary>
    private async Task<Person> RichPersonAsync()
    {
        var (link, file) = await TwoAccountsAsync();
        var (p, bank) = (link.Person, link.AccountId);
        var tag = " " + Guid.NewGuid().ToString("N")[..6];
        // the world brings a bank profile of its own
        await app.Db.ExecAsync("delete from bank_profiles where user_id = $1", None, p.Id);
        var giro = await app.WorldAsync(p, tag);
        var guest = await PersonAsync();
        await app.ShareAsync(p, file, guest, "editor");
        await app.ShareAsync(p, bank, guest, "viewer");
        Task Sql(string sql) => app.Db.ExecAsync(sql, None, p.Id, file, bank, giro);
        // what the world keeps by hand on its accounts, and the bank's copy of every booking it made
        await Sql("update bookings set key = 'file:' || id where user_id = $1 and key like 'manual:%' and $2::uuid <> $3 and $4::uuid is not null");
        await Sql("""
            insert into bookings (id, user_id, account_id, key, status, booking_day, value_day, amount, currency, counterparty, counterparty_norm, purpose, first_seen_at, updated_at)
            select gen_random_uuid(), user_id, account_id, 'er:' || id, status, booking_day, value_day, amount, currency, counterparty, counterparty_norm, purpose, first_seen_at, updated_at
            from bookings where user_id = $1 and key like 'file:%' and account_id not in ($2, $3) and $4::uuid is not null
            """);
        // the two accounts that are one: what names them
        await Sql("update bookings set note = 'Notiz ' || amount where user_id = $1 and account_id = $2 and amount in (-4, -5) and $3::uuid <> $4");
        await Sql("insert into booking_ratings (user_id, booking_id, rating, created_at, updated_at) select $1, id, 'yes', now(), now() from bookings where user_id = $1 and account_id = $3 and amount = -6 and $2::uuid <> $4");
        await Sql("insert into booking_collections (user_id, booking_id, collection_id, added_at) select $1, b.id, c.id, now() from bookings b, collections c where b.user_id = $1 and c.user_id = $1 and b.account_id = $3 and b.amount = -7 and $2::uuid <> $4");
        await Sql("insert into booking_lines (id, user_id, booking_id, amount, note, sort) select gen_random_uuid(), $1, id, amount, 'Teil', 0 from bookings where user_id = $1 and account_id = $3 and amount = -8 and $2::uuid <> $4");
        await Sql("insert into refund_dismissals (user_id, refund_id, original_id) select $1, a.id, b.id from bookings a, bookings b where a.user_id = $1 and b.user_id = $1 and a.account_id = $3 and a.amount = -9 and b.account_id = $3 and b.amount = -10 and $2::uuid <> $4");
        await Sql("insert into budget_accounts (user_id, budget_id, account_id) select $1, id, $2 from budgets where user_id = $1 and $3::uuid <> $4");
        await Sql("update planned_payments set account_id = $2 where user_id = $1 and $3::uuid <> $4");
        await Sql("update loans set account_id = $2 where user_id = $1 and $3::uuid <> $4");
        await Sql("update card_statements set account_id = $2 where user_id = $1 and account_id = $4 and $3::uuid is not null");
        await Sql("insert into card_plans (id, user_id, account_id, booking_id, merchant, currency, rate, paid, months, first_seen, last_statement, is_open, sort) select gen_random_uuid(), $1, $2, id, 'MOEBELHAUS BEISPIEL', 'EUR', 10, 3, 12, current_date, current_date, true, 0 from bookings where user_id = $1 and account_id = $2 and amount = -11 and $3::uuid <> $4");
        await Sql("update net_worth_parts set account_id = $2 where user_id = $1 and $3::uuid <> $4");
        await Sql("insert into balances (id, user_id, account_id, amount, currency, type, source, as_of, captured_at) values (gen_random_uuid(), $1, $2, 500, 'EUR', 'CLBD', 'file', current_date - 60, now()), (gen_random_uuid(), $1, $2, 510, 'EUR', 'CLBD', 'file', current_date, now() - interval '1 day' * (($3::uuid <> $4)::int))");
        await Sql("insert into user_settings (user_id, key, value) values ($1, 'reserve.choice', jsonb_build_object('off', jsonb_build_array($2::text, $3::text, $4::text))) on conflict (user_id, key) do update set value = excluded.value");
        await Sql("update accounts set counts_as_id = $2 where user_id = $1 and id = $3 and $4::uuid is not null");
        await Sql("insert into transfer_rules (id, user_id, account_id, counterparty_norm, direction, target_account_id, updated_at) values (gen_random_uuid(), $1, $2, 'EIGENES KONTO', 'out', $4, now()), (gen_random_uuid(), $1, $3, 'EIGENES KONTO', 'out', $4, now())");
        // a contract and a planned transfer of each of the two
        foreach (var account in new[] { file, bank })
        {
            var (contract, plan) = (Guid.CreateVersion7(), Guid.CreateVersion7());
            await app.Db.ExecAsync("insert into contracts (id, user_id, name, provider_key, amount, currency, cycle, anchor_on, account_id, auto_detected, created_at, updated_at) values ($1, $2, 'Verein', 'VEREIN', 12, 'EUR', 'monthly', current_date, $3, true, now(), now())", None, contract, p.Id, account);
            await app.Db.ExecAsync("insert into contract_aliases (user_id, contract_id, provider_key, created_at) values ($1, $2, 'VEREIN ALT', now())", None, p.Id, contract);
            await app.Db.ExecAsync("update bookings set contract_id = $2, contract_source = 'auto' where account_id = $1 and amount = -12", None, account, contract);
            await app.Db.ExecAsync("insert into contract_price_changes (id, user_id, contract_id, old_amount, new_amount, percent, detected_on, evidence_id, created_at) select gen_random_uuid(), $1, $2, 11, 12, 9, current_date, id, now() from bookings where account_id = $3 and amount = -12", None, p.Id, contract, account);
            await app.Db.ExecAsync("insert into transfer_plans (id, user_id, name, from_account_id, currency, kind, day_of_month, income_contract_id, starts_on, created_at, updated_at) values ($1, $2, 'Sparen', $3, 'EUR', 'day', 1, null, current_date, now(), now())", None, plan, p.Id, account);
            await app.Db.ExecAsync("insert into transfer_plan_parts (user_id, plan_id, sort, to_account_id, currency, kind, amount) values ($1, $2, 0, $3, 'EUR', 'fixed', 100)", None, p.Id, plan, giro);
        }
        // transfers: taken over, lost to one by hand, between the halves, and between two accounts that both have everything twice
        async Task<Guid> RowAsync(Guid account, decimal amount) => await app.Db.ScalarAsync<Guid>("select id from bookings where account_id = $1 and amount = $2", None, account, amount);
        await LinkAsync("auto", await RowAsync(bank, -13m), await OtherAsync(p, 13m, 13));
        await LinkAsync("auto", await RowAsync(file, -14m), await OtherAsync(p, 14m, 14));
        await LinkAsync("manual", await RowAsync(bank, -14m), await OtherAsync(p, 14m, 14));
        await LinkAsync("auto", await RowAsync(file, -45m), await SeedAsync(p, bank, Ago(45), 45m, "Eigenes Konto", bank: true));
        await app.Db.ExecAsync(
            "with t as (select id, amount from bookings where user_id = $1 and key like 'er:%' and counterparty like 'Umbuchung%') update bookings b set transfer_id = $2, is_transfer = true, transfer_source = 'auto' from t where b.id = t.id",
            None, p.Id, Guid.CreateVersion7());
        return p;
    }

    [Fact]
    public async Task Everything_merged_and_taken_back_is_as_it_was_to_the_last_field()
    {
        FinanceApp.SkipIfMissing();
        var p = await RichPersonAsync();
        // what may differ, and why
        var exceptions = new Dictionary<string, string>
        {
            ["merges"] = "the record of what was merged and taken back",
            ["merge_journal"] = "what the way back reads, emptied by it",
            ["app_audit"] = "the history says what was done",
        };
        var before = await SnapshotAsync(p, exceptions);
        Assert.True(before.Count(t => t.Value.Length > 0) > 35, "filled: " + string.Join(' ', before.Where(t => t.Value.Length > 0).Select(t => t.Key)));
        var merges = new List<Guid>();
        for (var round = 0; round < 3; round++)
        {
            var found = await DoublesAsync(p);
            foreach (var two in found.Accounts)
            {
                var done = await RunAsync<MergeDoubleAccounts, MergeAccountsInput, Merged>(p, new(two.File, two.Bank, two.Fingerprint));
                Assert.True(done.Ok, done.Error?.Code);
                merges.Add(done.Value.Id);
            }
            foreach (var card in (await DoublesAsync(p)).Clear) merges.Add((await MergedAsync(p, card.Account)).Id);
            foreach (var one in (await DoublesAsync(p)).Single.Where(s => s.Pair.Merges))
            {
                var done = await RunAsync<AnswerSamePayment, SamePaymentAnswer, SamePaymentDone>(p, new(one.Pair.Key, Finance.Hints.HintStore.Done, true));
                if (done.Ok && done.Value.Merge is { } made) merges.Add(made);
            }
        }
        Assert.True(merges.Count >= 3, "merges: " + merges.Count);
        Assert.Empty((await DoublesAsync(p)).Clear);
        foreach (var merge in Enumerable.Reverse(merges)) await UndoneAsync(p, merge);
        var after = await SnapshotAsync(p, exceptions);
        var differences = before.Keys.Union(after.Keys).Where(t => !before.GetValueOrDefault(t, []).SequenceEqual(after.GetValueOrDefault(t, [])))
            .Select(t => $"{t}: gone {string.Join(' ', before.GetValueOrDefault(t, []).Except(after.GetValueOrDefault(t, [])).Take(3))} new {string.Join(' ', after.GetValueOrDefault(t, []).Except(before.GetValueOrDefault(t, [])).Take(3))}").ToArray();
        Assert.True(differences.Length == 0, string.Join('\n', differences));
    }
}
