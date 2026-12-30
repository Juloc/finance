using Base.Core;
using Base.Data;
using Base.Service;
using Finance.Services;

namespace Finance.Tests;

/// <summary>Where both accounts have "the same thing", nothing a person entered may go (ARCHITECTURE 16.16). Every name and figure is invented.</summary>
public partial class MergeTests
{
    private async Task<Guid> ContractAsync(Person p, Guid account)
    {
        var id = Guid.CreateVersion7();
        await app.Db.ExecAsync("insert into contracts (id, user_id, name, provider_key, match_text, amount, currency, cycle, anchor_on, account_id, auto_detected, created_at, updated_at) values ($1, $2, 'Verein Beispiel', 'VEREIN BEISPIEL', 'VEREIN BEISPIEL', 12, 'EUR', 'monthly', current_date, $3, true, now(), now())",
            None, id, p.Id, account);
        return id;
    }

    private async Task MergeTwoAsync(Person p, Guid file, Guid bank)
    {
        var view = Assert.Single((await DoublesAsync(p)).Accounts);
        var done = await RunAsync<MergeDoubleAccounts, MergeAccountsInput, Merged>(p, new(file, bank, view.Fingerprint));
        Assert.True(done.Ok, done.Error?.Code);
    }

    /// <summary>What a person can put on a contract: each a statement with $1 the person, $2 the contract.</summary>
    public static TheoryData<string> Entries => new()
    {
        "update contracts set note = 'Notiz' where id = $2 and user_id = $1",
        "update contracts set customer_number = 'K-1' where id = $2 and user_id = $1",
        "update contracts set contact = 'info@example.com' where id = $2 and user_id = $1",
        "update contracts set cancel_state = 'sent', cancel_sent_on = current_date where id = $2 and user_id = $1",
        "update contracts set notice_value = 3, notice_unit = 'months' where id = $2 and user_id = $1",
        "update contracts set min_term_ends_on = current_date where id = $2 and user_id = $1",
        "update contracts set auto_renews = true, renew_months = 12 where id = $2 and user_id = $1",
        "update contracts set ends_on = current_date where id = $2 and user_id = $1",
        "update contracts set is_active = false where id = $2 and user_id = $1",
        "update contracts set counts_as_fixed_cost = false where id = $2 and user_id = $1",
        "update contracts set name = 'Turnen der Kinder' where id = $2 and user_id = $1",
        "update contracts set updated_at = now() + interval '1 minute' where id = $2 and user_id = $1",
        "update contracts set auto_detected = false where id = $2 and user_id = $1",
        "with c as (insert into categories (id, user_id, key, name, sort, is_default, created_at, updated_at) values (gen_random_uuid(), $1, 'testkat', 'Test', 0, false, now(), now()) returning id) update contracts set category_id = c.id from c where contracts.id = $2",
        "insert into contract_aliases (user_id, contract_id, provider_key, created_at) values ($1, $2, 'VEREIN ALT', now())",
        "insert into contract_changes_ahead (id, user_id, contract_id, day, amount, created_at, updated_at) values (gen_random_uuid(), $1, $2, current_date + 30, 14, now(), now())",
        "insert into contract_changes (id, user_id, contract_id, kind, day, old_amount, new_amount, created_at) values (gen_random_uuid(), $1, $2, 'change', current_date, 11, 12, now())",
        "insert into contract_price_changes (id, user_id, contract_id, old_amount, new_amount, percent, detected_on, created_at) values (gen_random_uuid(), $1, $2, 11, 12, 9, current_date, now())",
        "with a as (insert into assets (id, user_id, kind, name, currency, facts, created_at, updated_at) values (gen_random_uuid(), $1, 'vehicle', 'Rad Beispiel', 'EUR', '{}', now(), now()) returning id) insert into asset_contracts (user_id, asset_id, contract_id) select $1, id, $2 from a",
        "insert into planned_payments (id, user_id, direction, amount, currency, is_about, planned_on, name, contract_id, note, created_at, updated_at) values (gen_random_uuid(), $1, 'expense', 5, 'EUR', false, current_date + 9, 'Erinnerung', $2, '', now(), now())",
        "insert into loans (id, user_id, name, kind, currency, interest_rate, payment, cycle, first_payment_on, contract_id, created_at, updated_at) values (gen_random_uuid(), $1, 'Kredit Beispiel', 'installment', 'EUR', 3, 12, 'monthly', current_date, $2, now(), now())",
        "insert into hint_answers (user_id, key, answer, answered_at) values ($1, 'contract:' || replace($2::text, '-', ''), 'ignored', now())",
    };

    [Theory]
    [MemberData(nameof(Entries))]
    public async Task A_contract_with_something_of_the_persons_on_it_is_never_the_one_that_goes(string entry)
    {
        FinanceApp.SkipIfMissing();
        var (link, file) = await TwoAccountsAsync();
        var (p, bank) = (link.Person, link.AccountId);
        var mine = await ContractAsync(p, file);
        await ContractAsync(p, bank);
        await app.Db.ExecAsync(entry, None, p.Id, mine);
        await MergeTwoAsync(p, file, bank);
        Assert.Equal(mine, await app.Db.ScalarAsync<Guid>("select id from contracts where user_id = $1", None, p.Id));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task The_question_says_which_transfer_rules_stop_applying(int clashing)
    {
        FinanceApp.SkipIfMissing();
        var (link, file) = await TwoAccountsAsync();
        var (p, bank) = (link.Person, link.AccountId);
        var other = await p.AccountAsync("Tagesgeld");
        async Task RuleAsync(Guid account, string payee, Guid? target, int days) => await app.Db.ExecAsync(
            "insert into transfer_rules (id, user_id, account_id, counterparty_norm, direction, target_account_id, updated_at) values (gen_random_uuid(), $1, $2, $3, 'out', $4, now() - make_interval(days => $5))", None, p.Id, account, payee, target, days);
        // the same target, once named as the account of files and once as the bank's: nothing is lost
        await RuleAsync(file, "LADEN 1", file, 0);
        await RuleAsync(bank, "LADEN 1", bank, 1);
        var clean = Assert.Single((await DoublesAsync(p)).Accounts);
        Assert.Empty(clean.LostRules);
        for (var i = 2; i < 2 + clashing; i++)
        {
            await RuleAsync(file, "LADEN " + i, other, 0);
            await RuleAsync(bank, "LADEN " + i, null, 1);
        }
        var view = Assert.Single((await DoublesAsync(p)).Accounts);
        var html = await HtmlAsync(p, $"/tidy/double/accounts/{file}/{bank}");
        if (clashing == 0) { Assert.DoesNotContain("für Umbuchungen", html); return; }
        Assert.Equal("merge.changed", (await RunAsync<MergeDoubleAccounts, MergeAccountsInput, Merged>(p, new(file, bank, clean.Fingerprint))).Error?.Code);
        Assert.Contains(clashing == 1 ? "1 Regel für Umbuchungen gilt danach nicht mehr: Laden 2" : "2 Regeln für Umbuchungen gelten danach nicht mehr", html);
        Assert.Contains("Laden " + (1 + clashing), html);
        Assert.Equal(clashing, view.LostRules.Count);
    }

    [Theory]
    [InlineData("none", "bank")]
    [InlineData("bank", "bank")]
    [InlineData("both", "both")]
    public async Task Of_two_bare_contracts_the_banks_stays_and_two_with_entries_both_stay(string entries, string stays)
    {
        FinanceApp.SkipIfMissing();
        var (link, file) = await TwoAccountsAsync();
        var (p, bank) = (link.Person, link.AccountId);
        var (a, b) = (await ContractAsync(p, file), await ContractAsync(p, bank));
        if (entries is "bank" or "both") await app.Db.ExecAsync("update contracts set note = 'Notiz' where id = $1", None, b);
        if (entries == "both") await app.Db.ExecAsync("update contracts set contact = 'info@example.com' where id = $1", None, a);
        await MergeTwoAsync(p, file, bank);
        var left = await app.Db.QueryAsync("select id from contracts where user_id = $1", r => r.GetGuid(0), None, p.Id);
        Assert.Equal(stays == "both" ? new[] { a, b }.Order() : new[] { b }.Order(), left.Order());
    }

    [Theory]
    [InlineData("", 1)]
    [InlineData("update transfer_plans set name = 'Urlaub' where id = $1", 2)]
    [InlineData("update transfer_plans set starts_on = starts_on + 1 where id = $1", 2)]
    [InlineData("update transfer_plans set ends_on = current_date + 90 where id = $1", 2)]
    [InlineData("update transfer_plans set day_of_month = 2 where id = $1", 2)]
    [InlineData("update transfer_plans set keep_amount = 5 where id = $1", 2)]
    [InlineData("update transfer_plans set keep_contracts = true where id = $1", 2)]
    [InlineData("update transfer_plans set is_active = false where id = $1", 2)]
    [InlineData("update transfer_plan_parts set amount = 101 where plan_id = $1", 2)]
    public async Task Planned_transfers_are_one_only_when_everything_a_person_sees_is_equal(string differs, int after)
    {
        FinanceApp.SkipIfMissing();
        var (link, file) = await TwoAccountsAsync();
        var (p, bank) = (link.Person, link.AccountId);
        var other = await p.AccountAsync("Tagesgeld");
        var plans = new List<Guid>();
        foreach (var account in new[] { file, bank })
        {
            plans.Add(Guid.CreateVersion7());
            await app.Db.ExecAsync("insert into transfer_plans (id, user_id, name, from_account_id, currency, kind, day_of_month, starts_on, created_at, updated_at) values ($1, $2, 'Sparen', $3, 'EUR', 'day', 1, current_date, now(), now())", None, plans[^1], p.Id, account);
            await app.Db.ExecAsync("insert into transfer_plan_parts (user_id, plan_id, sort, to_account_id, currency, kind, amount) values ($1, $2, 0, $3, 'EUR', 'fixed', 100)", None, p.Id, plans[^1], other);
        }
        if (differs.Length > 0) await app.Db.ExecAsync(differs, None, plans[0]);
        await MergeTwoAsync(p, file, bank);
        // gone for good and kept in the journal, not marked as deleted: what is only marked is purged a day later
        Assert.Equal((after, 0), ((int)await app.Db.ScalarAsync<long>("select count(*) from transfer_plans where user_id = $1", None, p.Id),
            (int)await app.Db.ScalarAsync<long>("select count(*) from transfer_plans where user_id = $1 and deleted_at is not null", None, p.Id)));
    }

    [Fact]
    public async Task A_typed_balance_the_newer_rule_the_lesser_share_and_every_answer_stay()
    {
        FinanceApp.SkipIfMissing();
        var (link, file) = await TwoAccountsAsync();
        var (p, bank) = (link.Person, link.AccountId);
        var (guest, other) = (await PersonAsync(), await p.AccountAsync("Tagesgeld"));
        await app.ShareAsync(p, file, guest, "viewer");
        await app.Db.ExecAsync("insert into account_shares (account_id, person_id, mode, state, invited_at) values ($1, $2, 'editor', 'invited', now())", None, bank, guest.Id);
        await app.Db.ExecAsync("insert into balances (id, user_id, account_id, amount, currency, type, source, as_of, captured_at) values (gen_random_uuid(), $1, $2, 77, 'EUR', 'entered', 'manual', current_date, now() - interval '1 day')", None, p.Id, file);
        await app.Db.ExecAsync("insert into transfer_rules (id, user_id, account_id, counterparty_norm, direction, target_account_id, updated_at) values (gen_random_uuid(), $1, $2, 'EIGENES KONTO', 'out', $4, now()), (gen_random_uuid(), $1, $3, 'EIGENES KONTO', 'out', null, now() - interval '1 day')",
            None, p.Id, file, bank, other);
        var (gone, third) = (await app.Db.ScalarAsync<Guid>("select id from bookings where account_id = $1 and amount = -3", None, bank), await SeedAsync(p, other, Ago(3), -3m, "Kiosk Beispiel", bank: false));
        var keep = await app.Db.ScalarAsync<Guid>("select id from bookings where account_id = $1 and amount = -3", None, file);
        await app.Db.ExecAsync("insert into hint_answers (user_id, key, answer, answered_at) values ($1, $2, 'ignored', now()), ($1, $3, 'done', now())",
            None, p.Id, Finance.Hints.SamePayment.Key(third, gone), "balance:" + file.ToString("N"));
        await MergeTwoAsync(p, file, bank);
        Assert.Equal(77m, await app.Db.ScalarAsync<decimal>("select amount from balances where account_id = $1 and source = 'manual'", None, bank));
        Assert.Equal(other, await app.Db.ScalarAsync<Guid>("select target_account_id from transfer_rules where user_id = $1", None, p.Id));
        Assert.Equal("viewer|active", await app.Db.ScalarAsync<string>("select mode || '|' || state from account_shares where account_id = $1", None, bank));
        var keys = await app.Db.QueryAsync("select key from hint_answers where user_id = $1 order by key", r => r.GetString(0), None, p.Id);
        Assert.Equal(2, keys.Count);
        Assert.Contains("balance:" + bank.ToString("N"), keys);
        Assert.Contains(keys, k => k == Finance.Hints.SamePayment.Key(third, keep) || k == Finance.Hints.SamePayment.Key(keep, third));
    }

    [Fact]
    public async Task The_sealed_plan_of_a_dry_run_is_not_in_the_journal()
    {
        FinanceApp.SkipIfMissing();
        var (link, file) = await TwoAccountsAsync();
        var p = link.Person;
        await app.Db.ExecAsync("insert into import_runs (id, user_id, account_id, format, file_name, file_sha256, plan, plan_digest, state, counts, created_at) values (gen_random_uuid(), $1, $2, 'csv', 'beispiel.csv', '\\x01', '\\x02', '\\x03', 'previewed', '{}', now())", None, p.Id, file);
        await MergeTwoAsync(p, file, link.AccountId);
        Assert.Equal((1L, 0L), (await app.Db.ScalarAsync<long>("select count(*) from merge_journal where user_id = $1 and tbl = 'import_runs'", None, p.Id),
            await app.Db.ScalarAsync<long>("select count(*) from merge_journal where user_id = $1 and (jsonb_exists(old, 'plan') or jsonb_exists(new, 'plan'))", None, p.Id)));
    }

    [Fact]
    public async Task A_share_lowered_since_comes_back_no_higher_although_both_accounts_were_shared()
    {
        FinanceApp.SkipIfMissing();
        var (link, file) = await TwoAccountsAsync();
        var (p, bank) = (link.Person, link.AccountId);
        var guest = await PersonAsync();
        await app.ShareAsync(p, file, guest, "editor");
        await app.ShareAsync(p, bank, guest, "editor");
        var view = Assert.Single((await DoublesAsync(p)).Accounts);
        var done = await RunAsync<MergeDoubleAccounts, MergeAccountsInput, Merged>(p, new(file, bank, view.Fingerprint));
        Assert.True(done.Ok, done.Error?.Code);
        await app.Db.ExecAsync("update account_shares set mode = 'viewer' where account_id = $1", None, bank);
        await UndoneAsync(p, done.Value.Id);
        Assert.Equal(["viewer", "viewer"], await app.Db.QueryAsync("select mode from account_shares where person_id = $1", r => r.GetString(0), None, guest.Id));
    }

    [Fact]
    public async Task Answers_about_a_planned_transfer_and_a_contract_that_go_move_to_the_ones_that_stay_and_back()
    {
        FinanceApp.SkipIfMissing();
        var (link, file) = await TwoAccountsAsync();
        var (p, bank) = (link.Person, link.AccountId);
        var other = await p.AccountAsync("Tagesgeld");
        var plans = new List<Guid>();
        foreach (var account in new[] { file, bank })
        {
            plans.Add(Guid.CreateVersion7());
            await app.Db.ExecAsync("insert into transfer_plans (id, user_id, name, from_account_id, currency, kind, day_of_month, starts_on, created_at, updated_at) values ($1, $2, 'Sparen', $3, 'EUR', 'day', 1, current_date, now(), now())", None, plans[^1], p.Id, account);
            await app.Db.ExecAsync("insert into transfer_plan_parts (user_id, plan_id, sort, to_account_id, currency, kind, amount) values ($1, $2, 0, $3, 'EUR', 'fixed', 100)", None, p.Id, plans[^1], other);
        }
        var (goes, stays) = (await ContractAsync(p, file), await ContractAsync(p, bank));
        string Run(Guid plan) => $"transfer:{plan:N}:2026-11-01:{other:N}";
        string Put(Guid contract) => $"contract:{contract:N}:2026-11-01:missing";
        await app.Db.ExecAsync("insert into hint_answers (user_id, key, answer, answered_at) values ($1, $2, 'done', now())", None, p.Id, Run(plans[0]));
        await app.Db.ExecAsync("insert into hint_dismissals (user_id, key, until) values ($1, $2, current_date + 20)", None, p.Id, Put(goes));
        var view = Assert.Single((await DoublesAsync(p)).Accounts);
        var done = await RunAsync<MergeDoubleAccounts, MergeAccountsInput, Merged>(p, new(file, bank, view.Fingerprint));
        Assert.True(done.Ok, done.Error?.Code);
        async Task<string?> KeysAsync() => await app.Db.ScalarAsync<string?>("select (select string_agg(key, ',') from hint_answers where user_id = $1) || ';' || (select string_agg(key, ',') from hint_dismissals where user_id = $1)", None, p.Id);
        Assert.Equal(Run(plans[1]) + ";" + Put(stays), await KeysAsync());
        await UndoneAsync(p, done.Value.Id);
        Assert.Equal(Run(plans[0]) + ";" + Put(goes), await KeysAsync());
    }
}
