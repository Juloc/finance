using Base.Core;
using Base.Data;
using Base.Service;
using Finance.Merges;
using Base.Accounts;
using Finance.Secrets;
using Finance.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Finance.Tests;

/// <summary>What a second reading found wrong in the merge and its way back. Every name and figure is invented.</summary>
public partial class MergeTests
{
    private Task LinkAsync(string source, Guid a, Guid b) =>
        app.Db.ExecAsync("update bookings set transfer_id = $1, is_transfer = true, transfer_source = $2 where id in ($3, $4)", None, Guid.CreateVersion7(), source, a, b);

    private Task<string> TransferOfAsync(Guid booking) => app.Db.ScalarAsync<string>(
        "select concat_ws('|', coalesce((select string_agg(o.id::text, ',') from bookings o where o.transfer_id = b.transfer_id and o.id <> b.id), '-'), coalesce(b.transfer_source, '-'), b.is_transfer::text) from bookings b where b.id = $1", None, booking)!;

    private async Task<Guid> OtherAsync(Person p, decimal amount, int ago)
    {
        var account = await p.AccountAsync("Tagesgeld " + Guid.NewGuid().ToString("N")[..6]);
        return await SeedAsync(p, account, Ago(ago), amount, "Eigenes Konto", bank: false);
    }

    private async Task<Merged> MergedAsync(Person p, Guid account)
    {
        var done = await MergeAsync(p, await PairsAsync(p, account));
        Assert.True(done.Ok, done.Error?.Code);
        return done.Value;
    }

    private async Task UndoneAsync(Person p, Guid merge)
    {
        var back = await UndoAsync(p, merge);
        Assert.True(back.Ok, back.Error?.Code);
    }

    private async Task<(Person Person, Guid Account, Guid File, Guid Bank)> OnePairAsync(decimal amount = -40m)
    {
        var p = await PersonAsync();
        var account = await p.AccountAsync("Girokonto");
        return (p, account, await SeedAsync(p, account, Ago(6), amount, "Laden Beispiel", bank: false), await SeedAsync(p, account, Ago(6), amount, "Laden Beispiel", bank: true));
    }

    // F1
    [Fact]
    public async Task The_way_back_restores_what_the_merge_set_to_nothing()
    {
        FinanceApp.SkipIfMissing();
        var (p, account, file, bank) = await OnePairAsync();
        var (one, two) = (await OtherAsync(p, 40m, 6), await OtherAsync(p, 40m, 6));
        await LinkAsync("auto", file, one);
        await LinkAsync("auto", bank, two);
        var before = await DumpAsync(p);
        var done = await MergedAsync(p, account);
        await UndoneAsync(p, done.Id);
        Assert.Equal(before, await DumpAsync(p));
    }

    [Fact]
    public async Task The_way_back_of_two_accounts_takes_the_group_and_what_counted_as_off_again()
    {
        FinanceApp.SkipIfMissing();
        var (link, file) = await TwoAccountsAsync();
        var (p, bank) = (link.Person, link.AccountId);
        var group = Guid.CreateVersion7();
        await app.Db.ExecAsync("insert into account_groups (id, user_id, name, sort) values ($1, $2, 'Alltag', 0)", None, group, p.Id);
        await app.Db.ExecAsync("update accounts set group_id = $2 where id = $1", None, bank, group);
        await app.Db.ExecAsync("update accounts set counts_as_id = $2 where id = $1", None, bank, file);
        Task<string?> FiguresAsync() => app.Db.ScalarAsync<string?>("select string_agg(concat_ws('|', id, group_id, counts_as_id), ';' order by id) from accounts where user_id = $1", None, p.Id);
        var before = await FiguresAsync();
        var view = Assert.Single((await DoublesAsync(p)).Accounts);
        var done = await RunAsync<MergeDoubleAccounts, MergeAccountsInput, Merged>(p, new(file, bank, view.Fingerprint));
        Assert.True(done.Ok, done.Error?.Code);
        await UndoneAsync(p, done.Value.Id);
        Assert.Equal(before, await FiguresAsync());
    }

    [Fact]
    public async Task The_way_back_restores_a_category_and_a_contract_that_became_nothing()
    {
        FinanceApp.SkipIfMissing();
        var (p, account, file, bank) = await OnePairAsync();
        var (category, contract) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await app.Db.ExecAsync("insert into categories (id, user_id, key, name, sort, is_default, created_at, updated_at) values ($1, $2, 'testkat', 'Test', 0, false, now(), now())", None, category, p.Id);
        await app.Db.ExecAsync("insert into contracts (id, user_id, name, provider_key, amount, currency, cycle, anchor_on, created_at, updated_at) values ($1, $2, 'Verein', 'VEREIN', 40, 'EUR', 'monthly', current_date, now(), now())", None, contract, p.Id);
        await app.Db.ExecAsync("update bookings set category_id = $2, category_source = 'learned', contract_id = $3, contract_source = 'auto' where id = $1", None, file, category, contract);
        await app.Db.ExecAsync("update bookings set contract_source = 'none' where id = $1", None, bank);
        await app.Db.ExecAsync("update bookings set note = 'n' where id = $1", None, file);
        var before = await DumpAsync(p);
        var done = await MergedAsync(p, account);
        // the person's "not a payment of a contract" wins over the app's link: the link is nothing now
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from bookings where user_id = $1 and contract_id is not null", None, p.Id));
        // and a category the merge (or a key) sets to nothing comes back the same way
        await app.Db.ExecAsync(
            """
            with s as (select set_config('finance.merge', $1::text, true)) update bookings set category_id = null, category_source = null from s where id = $2
            """, None, done.Id.ToString(), file);
        await UndoneAsync(p, done.Id);
        Assert.Equal(before, await DumpAsync(p));
    }

    // F2
    [Fact]
    public async Task A_transfer_linked_by_hand_wins_over_the_apps_and_only_the_losing_partner_is_unlinked()
    {
        FinanceApp.SkipIfMissing();
        var (p, account, file, bank) = await OnePairAsync();
        var (auto, hand) = (await OtherAsync(p, 40m, 6), await OtherAsync(p, 40m, 6));
        await LinkAsync("auto", file, auto);
        await LinkAsync("manual", bank, hand);
        // the row with the note and nothing by hand on the transfer stays
        await app.Db.ExecAsync("update bookings set note = 'Notiz', shown_purpose = 'x' where id = $1", None, file);
        var before = await DumpAsync(p);
        var done = await MergedAsync(p, account);
        Assert.Equal($"{hand}|manual|true", await TransferOfAsync(file));
        Assert.Equal($"{file}|manual|true", await TransferOfAsync(hand));
        Assert.Equal("-|-|false", await TransferOfAsync(auto));
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from (select transfer_id from bookings where user_id = $1 and transfer_id is not null group by 1 having count(*) <> 2) x", None, p.Id));
        await UndoneAsync(p, done.Id);
        Assert.Equal(before, await DumpAsync(p));
    }

    [Fact]
    public async Task Transfers_between_doubled_bookings_leave_no_half_link_whichever_rows_stay()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var (one, two) = (await p.AccountAsync("Girokonto"), await p.AccountAsync("Tagesgeld"));
        var (a, b) = (await SeedAsync(p, one, Ago(4), -75m, "Eigenes Konto", bank: false), await SeedAsync(p, one, Ago(4), -75m, "Eigenes Konto", bank: true));
        var (c, d) = (await SeedAsync(p, two, Ago(4), 75m, "Eigenes Konto", bank: false), await SeedAsync(p, two, Ago(4), 75m, "Eigenes Konto", bank: true));
        await LinkAsync("auto", a, c);
        await LinkAsync("auto", b, d);
        await app.Db.ExecAsync("update bookings set note = 'n' where id in ($1, $2)", None, b, c);
        var before = await DumpAsync(p);
        var doubles = await DoublesAsync(p);
        var first = await MergedAsync(p, one);
        var second = await MergedAsync(p, two);
        Assert.Equal(2, doubles.Clear.Count);
        Assert.Equal($"{c}|auto|true", await TransferOfAsync(b));
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from (select transfer_id from bookings where user_id = $1 and transfer_id is not null group by 1 having count(*) <> 2) x", None, p.Id));
        await UndoneAsync(p, second.Id);
        await UndoneAsync(p, first.Id);
        Assert.Equal(before, await DumpAsync(p));
    }

    // F3
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_refund_and_an_ended_pending_row_keep_their_link_to_the_booking_that_stays(bool bankPaymentStays)
    {
        FinanceApp.SkipIfMissing();
        var (p, account, payFile, payBank) = await OnePairAsync();
        var refundFile = await SeedAsync(p, account, Ago(3), 40m, "Laden Beispiel", bank: false);
        var refundBank = await SeedAsync(p, account, Ago(3), 40m, "Laden Beispiel", bank: true);
        var pending = await SeedAsync(p, account, Ago(8), -40m, "Laden Beispiel", bank: true);
        await app.Db.ExecAsync("update bookings set status = 'pending', ended_at = now(), ended_by_id = $2 where id = $1", None, pending, bankPaymentStays ? payFile : payBank);
        await app.Db.ExecAsync("update bookings set refund_of_id = $2 where id = $1", None, refundBank, payBank);
        await app.Db.ExecAsync("update bookings set note = 'n' where id = $1", None, bankPaymentStays ? payBank : payFile);
        await app.Db.ExecAsync("update bookings set note = 'r' where id = $1", None, refundFile);
        var before = await DumpAsync(p);
        var done = await MergedAsync(p, account);
        var payment = bankPaymentStays ? payBank : payFile;
        Assert.Equal((payment, payment), (await app.Db.ScalarAsync<Guid>("select refund_of_id from bookings where user_id = $1 and amount > 0", None, p.Id),
            await app.Db.ScalarAsync<Guid>("select ended_by_id from bookings where id = $1", None, pending)));
        await UndoneAsync(p, done.Id);
        Assert.Equal(before, await DumpAsync(p));
    }

    // F4
    [Fact]
    public async Task A_column_added_while_a_journal_waits_takes_its_default_and_one_that_cannot_be_filled_fails_the_whole_way_back()
    {
        FinanceApp.SkipIfMissing();
        var (p, account, file, bank) = await OnePairAsync();
        var collection = Guid.CreateVersion7();
        await app.Db.ExecAsync("insert into collections (id, user_id, name, name_norm, created_at, updated_at) values ($1, $2, 'Reise', 'REISE', now(), now())", None, collection, p.Id);
        await app.Db.ExecAsync("update bookings set note = 'n' where id = $1", None, file);
        // on both rows: the one that goes loses its membership to the merge, and the way back writes it again
        await app.Db.ExecAsync("insert into booking_collections (user_id, booking_id, collection_id, added_at) values ($1, $2, $4, now()), ($1, $3, $4, now())", None, p.Id, file, bank, collection);
        var done = await MergedAsync(p, account);
        try
        {
            await app.Db.ExecAsync("alter table booking_collections add column probe int not null default 1", None);
            await app.Db.ExecAsync("alter table booking_collections alter column probe drop default", None);
            var refused = await UndoAsync(p, done.Id);
            Assert.Equal("merge.cannot_undo", refused.Error?.Code);
            Assert.Equal((1L, 1L), (await CountAsync(account), await app.Db.ScalarAsync<long>("select count(*) from booking_collections where user_id = $1", None, p.Id)));
            await app.Db.ExecAsync("alter table booking_collections alter column probe set default 7", None);
            await app.Db.ExecAsync("alter table bookings add column probe int not null default 7", None);
            await UndoneAsync(p, done.Id);
            var gone = await app.Db.ScalarAsync<Guid>("select booking_id from booking_collections where user_id = $1 and probe = 7", None, p.Id);
            Assert.Equal((2L, 7), (await CountAsync(account),
                await app.Db.ScalarAsync<int>("select probe from bookings where id = $1", None, gone)));
        }
        finally
        {
            await app.Db.ExecAsync("alter table booking_collections drop column if exists probe", None);
            await app.Db.ExecAsync("alter table bookings drop column if exists probe", None);
        }
    }

    [Fact]
    public async Task What_was_deleted_since_stays_deleted_and_the_rest_comes_back()
    {
        FinanceApp.SkipIfMissing();
        var (p, account, file, bank) = await OnePairAsync();
        var (collection, category) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await app.Db.ExecAsync("insert into collections (id, user_id, name, name_norm, created_at, updated_at) values ($1, $2, 'Reise', 'REISE', now(), now())", None, collection, p.Id);
        await app.Db.ExecAsync("insert into categories (id, user_id, key, name, sort, is_default, created_at, updated_at) values ($1, $2, 'testkat', 'Test', 0, false, now(), now())", None, category, p.Id);
        await app.Db.ExecAsync("update bookings set note = 'n' where id = $1", None, file);
        await app.Db.ExecAsync("update bookings set category_id = $2, category_source = 'manual' where id = $1", None, bank, category);
        // on both rows: the one that goes loses its membership to the merge, and the way back writes it again
        await app.Db.ExecAsync("insert into booking_collections (user_id, booking_id, collection_id, added_at) values ($1, $2, $4, now()), ($1, $3, $4, now())", None, p.Id, file, bank, collection);
        var done = await MergedAsync(p, account);
        await app.Db.ExecAsync("delete from collections where id = $1", None, collection);
        await app.Db.ExecAsync("update bookings set category_id = null, category_source = null where user_id = $1", None, p.Id);
        await app.Db.ExecAsync("delete from categories where id = $1", None, category);
        await UndoneAsync(p, done.Id);
        Assert.Equal((2L, 0L, 0L), (await CountAsync(account), await app.Db.ScalarAsync<long>("select count(*) from booking_collections where user_id = $1", None, p.Id),
            await app.Db.ScalarAsync<long>("select count(*) from bookings where user_id = $1 and category_id is not null", None, p.Id)));
    }

    private async Task<(Guid Merge, Linked Link, Guid File)> JoinedAsync(Func<Linked, Guid, Task>? set = null)
    {
        var (link, file) = await TwoAccountsAsync();
        if (set is not null) await set(link, file);
        var view = Assert.Single((await DoublesAsync(link.Person)).Accounts);
        var done = await RunAsync<MergeDoubleAccounts, MergeAccountsInput, Merged>(link.Person, new(file, link.AccountId, view.Fingerprint));
        Assert.True(done.Ok, done.Error?.Code);
        return (done.Value.Id, link, file);
    }

    // F5
    [Fact]
    public async Task The_whole_account_number_kept_on_the_files_account_moves_to_the_banks()
    {
        FinanceApp.SkipIfMissing();
        var box = app.Services.GetRequiredService<SecretBox>();
        const string Iban = "DE89370400440532013000";
        var (merge, link, file) = await JoinedAsync(async (_, f) => await app.Db.ExecAsync("update accounts set keep_iban = true, iban_sealed = $2 where id = $1", None, f, box.Seal("accounts", "iban", f, Iban)));
        var bank = link.AccountId;
        var kept = await app.Db.ScalarAsync<byte[]>("select iban_sealed from accounts where id = $1 and keep_iban", None, bank);
        Assert.Equal(Iban, box.Open("accounts", "iban", bank, kept!));
        await UndoneAsync(link.Person, merge);
        Assert.Equal((false, true), (await app.Db.ScalarAsync<bool>("select keep_iban from accounts where id = $1", None, bank), await app.Db.ScalarAsync<bool>("select iban_sealed is null from accounts where id = $1", None, bank)));
        Assert.Equal(Iban, box.Open("accounts", "iban", file, (await app.Db.ScalarAsync<byte[]>("select iban_sealed from accounts where id = $1", None, file))!));
    }

    // F6
    [Theory]
    [InlineData("kept", 1)]
    [InlineData("revoked", 0)]
    [InlineData("lowered", 1)]
    public async Task A_share_comes_back_on_the_files_account_only_while_it_stands_on_the_merged_one(string since, int shares)
    {
        FinanceApp.SkipIfMissing();
        var guest = await PersonAsync();
        var (merge, link, file) = await JoinedAsync(async (l, f) => await app.ShareAsync(l.Person, f, guest, "editor"));
        if (since == "revoked") await app.Db.ExecAsync("delete from account_shares where account_id = $1", None, link.AccountId);
        if (since == "lowered") await app.Db.ExecAsync("update account_shares set mode = 'viewer' where account_id = $1", None, link.AccountId);
        await UndoneAsync(link.Person, merge);
        Assert.Equal(shares, await app.Db.ScalarAsync<long>("select count(*) from account_shares where account_id = $1", None, file));
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from account_shares where account_id = $1", None, link.AccountId));
        if (shares > 0) Assert.Equal(since == "lowered" ? "viewer" : "editor", await app.Db.ScalarAsync<string>("select mode from account_shares where account_id = $1", None, file));
    }

    // F7
    [Fact]
    public async Task Days_more_than_two_apart_are_a_single_question_and_a_day_apart_the_list_says_both()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync("Girokonto");
        await SeedAsync(p, account, Ago(20), -11m, "Kiosk Beispiel", bank: false);
        await SeedAsync(p, account, Ago(17), -11m, "Kiosk Beispiel", bank: true);
        var found = await DoublesAsync(p);
        Assert.Empty(found.Clear);
        Assert.Single(found.Single);
        var (file, bank) = (Ago(9), Ago(8));
        await SeedAsync(p, account, file, -13m, "Markt Beispiel", bank: false);
        await SeedAsync(p, account, bank, -13m, "Markt Beispiel", bank: true);
        Assert.Equal(1, (await PairsAsync(p, account)).Count);
        var html = await HtmlAsync(p, "/tidy/double/pairs/" + account);
        Assert.Matches($@"{file.Day}\. [^ ,<]+ Datei, {bank.Day}\. [^ ,<]+ Bank", html);
        // a month is named large with how many under it, the pairs are the base's rows with a tick
        Assert.Matches("<details[^>]*>", html);
        Assert.Contains("1 Zahlung<", html);
        // a merge in a window over Aufräumen puts its content anew, the page is not loaded again
        Assert.Contains("data-swap=\"doubles\"", await HtmlAsync(p, "/tidy/double"));
        Assert.Contains("class=\"check pick\"", html);
    }

    // F9
    [Fact]
    public async Task Who_the_accounts_are_shared_with_is_part_of_what_was_agreed_to()
    {
        FinanceApp.SkipIfMissing();
        var (link, file) = await TwoAccountsAsync();
        var (guest, other) = (await PersonAsync(), await PersonAsync());
        await app.ShareAsync(link.Person, file, guest, "viewer");
        var view = Assert.Single((await DoublesAsync(link.Person)).Accounts);
        await app.Db.ExecAsync("update account_shares set person_id = $2 where account_id = $1", None, file, other.Id);
        Assert.Equal("merge.changed", (await RunAsync<MergeDoubleAccounts, MergeAccountsInput, Merged>(link.Person, new(file, link.AccountId, view.Fingerprint))).Error?.Code);
    }

    [Fact]
    public async Task What_is_left_out_of_the_list_is_part_of_what_was_agreed_to()
    {
        FinanceApp.SkipIfMissing();
        var (p, account, files, banks) = await EightAsync();
        var leave = files[0];
        var view = (await RunAsync<ReadDoublePairs, PairsAsk, PairsView>(p, new(account, [leave]))).Value;
        await app.Db.ExecAsync("update bookings set counterparty = 'Laden Neu' where id = $1", None, banks[0]);
        Assert.Equal("merge.changed", (await MergeAsync(p, view, [leave])).Error?.Code);
    }

    // F8
    [Fact]
    public async Task The_list_posts_what_was_unticked_in_one_field_and_the_form_limit_is_the_usual_one()
    {
        FinanceApp.SkipIfMissing();
        var (p, account, files, _) = await EightAsync();
        Assert.Equal(1024, app.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<Microsoft.AspNetCore.Http.Features.FormOptions>>().Value.ValueCountLimit);
        var asked = await PostAsync(p, "/tidy/double/pairs/" + account, ("do", "check"), ("joined", "1"), ("leave", files[0].ToString("N")));
        Assert.Contains("<dt>Werden eine Buchung</dt><dd>2</dd>", asked.Body);
    }

    // O1
    [Fact]
    public async Task Taking_the_merge_back_after_the_import_was_taken_back_brings_no_row_of_that_run()
    {
        FinanceApp.SkipIfMissing();
        var p = app.Anna;
        var account = await p.AccountAsync("Girokonto " + Guid.NewGuid().ToString("N")[..6]);
        var run = await ImportAsync(p, account, (9, "10.00", "Kiosk Beispiel"), (8, "20.00", "Markt Beispiel"));
        await SeedAsync(p, account, Ago(9), -10m, "Kiosk Beispiel", bank: true);
        await SeedAsync(p, account, Ago(8), -20m, "Markt Beispiel", bank: true);
        var done = await MergedAsync(p, account);
        await p.OkAsync(p.Post($"/api/imports/{run}/rollback"));
        await UndoneAsync(p, done.Id);
        var keys = await app.Db.QueryAsync("select key from bookings where account_id = $1", r => r.GetString(0), None, account);
        Assert.Equal(2, keys.Count);
        Assert.All(keys, k => Assert.StartsWith("er:", k));
    }

    private async Task<Guid> ImportAsync(Person p, Guid account, params (int Ago, string Amount, string Name)[] rows)
    {
        var camt = "<?xml version=\"1.0\" encoding=\"UTF-8\"?><Document xmlns=\"urn:iso:std:iso:20022:tech:xsd:camt.053.001.02\"><BkToCstmrStmt><GrpHdr><MsgId>M</MsgId></GrpHdr><Stmt><Id>S</Id><Acct><Id><Othr><Id>1</Id></Othr></Id><Ccy>EUR</Ccy></Acct>"
            + string.Concat(rows.Select(r => $"<Ntry><Amt Ccy=\"EUR\">{r.Amount}</Amt><CdtDbtInd>DBIT</CdtDbtInd><Sts>BOOK</Sts><BookgDt><Dt>{Ago(r.Ago):yyyy-MM-dd}</Dt></BookgDt><NtryDtls><TxDtls><RltdPties><Cdtr><Nm>{r.Name}</Nm></Cdtr></RltdPties></TxDtls></NtryDtls></Ntry>"))
            + "</Stmt></BkToCstmrStmt></Document>";
        var dry = await p.OkAsync(p.UploadAsync("a.xml", System.Text.Encoding.UTF8.GetBytes(camt), ("accountId", account.ToString())));
        var run = dry.GetProperty("accounts")[0];
        await p.OkAsync(p.Post($"/api/imports/{run.GetProperty("runId").GetGuid()}/apply", new { digest = run.GetProperty("digest").GetString() }));
        return run.GetProperty("runId").GetGuid();
    }

    // O2
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_contract_and_a_planned_transfer_that_both_accounts_had_are_there_once_and_twice_again_after_the_way_back(bool filesIsOwn)
    {
        FinanceApp.SkipIfMissing();
        var (link, file) = await TwoAccountsAsync();
        var (p, bank) = (link.Person, link.AccountId);
        var other = await p.AccountAsync("Tagesgeld");
        var due = Ago(-5);
        var contracts = new Dictionary<Guid, Guid>();
        foreach (var account in new[] { file, bank })
        {
            var contract = contracts[account] = Guid.CreateVersion7();
            await app.Db.ExecAsync("insert into contracts (id, user_id, name, provider_key, amount, currency, cycle, anchor_on, account_id, auto_detected, created_at, updated_at) values ($1, $2, 'Miete Beispiel', 'MIETE BEISPIEL', 500, 'EUR', 'monthly', $3, $4, $5, now(), now())",
                None, contract, p.Id, due, account, !(filesIsOwn && account == file));
            var paid = await SeedAsync(p, account, Ago(account == file ? 56 : 57), -500m, "Miete Beispiel", bank: account == bank);
            await app.Db.ExecAsync("update bookings set contract_id = $2, contract_source = 'auto' where id = $1", None, paid, contract);
            var plan = Guid.CreateVersion7();
            await app.Db.ExecAsync("insert into transfer_plans (id, user_id, name, from_account_id, currency, kind, day_of_month, starts_on, created_at, updated_at) values ($1, $2, 'Sparen', $3, 'EUR', 'day', 1, current_date, now(), now())", None, plan, p.Id, account);
            await app.Db.ExecAsync("insert into transfer_plan_parts (user_id, plan_id, sort, to_account_id, currency, kind, amount) values ($1, $2, 0, $3, 'EUR', 'fixed', 100)", None, p.Id, plan, other);
        }
        async Task<int> DueAsync() => (await p.OkAsync(p.Get($"/api/forecast/day?day={due:yyyy-MM-dd}"))).GetProperty("items").EnumerateArray().Count(i => i.ToString().Contains("Miete Beispiel"));
        Task<string?> StoredAsync() => app.Db.ScalarAsync<string?>(
            "select concat((select string_agg(id::text || account_id::text, ',' order by id) from contracts where user_id = $1), (select string_agg(id::text || from_account_id::text || coalesce(deleted_at::text, ''), ',' order by id) from transfer_plans where user_id = $1))", None, p.Id);
        var before = await StoredAsync();
        Assert.Equal(2, await DueAsync());
        var view = Assert.Single((await DoublesAsync(p)).Accounts);
        var done = await RunAsync<MergeDoubleAccounts, MergeAccountsInput, Merged>(p, new(file, bank, view.Fingerprint));
        Assert.True(done.Ok, done.Error?.Code);
        Assert.Equal(1, await DueAsync());
        Assert.Equal(contracts[filesIsOwn ? file : bank], await app.Db.ScalarAsync<Guid>("select id from contracts where user_id = $1", None, p.Id));
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from bookings where user_id = $1 and amount = -500 and contract_id is null", None, p.Id));
        Assert.Equal(1, await app.Db.ScalarAsync<long>("select count(*) from transfer_plans where user_id = $1 and deleted_at is null", None, p.Id));
        await UndoneAsync(p, done.Value.Id);
        Assert.Equal(before, await StoredAsync());
        Assert.Equal(2, await DueAsync());
    }

    [Theory]
    [InlineData(7, "Kiosk Beispiel", true)]
    [InlineData(10, "Kiosk Beispiel", true)]
    [InlineData(7, "Laden Ganzanders", false)]
    [InlineData(11, "Kiosk Beispiel", false)]
    [InlineData(-4, "Kiosk Beispiel", true)]
    [InlineData(-5, "Kiosk Beispiel", false)]
    public async Task A_files_and_the_banks_booking_that_are_alike_are_asked_about_as_far_as_the_pairing_rule(int later, string bankName, bool asked)
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync("Girokonto");
        await SeedAsync(p, account, Ago(30), -11m, "Kiosk Beispiel", bank: false);
        await SeedAsync(p, account, Ago(30 - later), -11m, bankName, bank: true);
        var found = await DoublesAsync(p);
        Assert.Empty(found.Clear);
        Assert.Equal(asked ? 1 : 0, found.Single.Count);
    }
}
