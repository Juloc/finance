using Base.Data;
using Base.Accounts;
using Base.Core;
using Base.Service;
using Base.Web.Settings;
using Finance.Accounts;
using Finance.Balances;
using Finance.Audit;
using Finance.Bookings;
using Finance.Shares;
using Finance.Transfers;

namespace Finance.Services;

/// <summary>An id of a thing of the person's own: another person's id is "not found", never "forbidden" (DATA-03).</summary>
public sealed record ById(Guid Id);

public sealed record GroupRename(Guid Id, string? Name);
public sealed record AccountChange(Guid Id, AccountRequest Fields);
public sealed record AccountActive(Guid Id, bool Active);
public sealed record AccountInSum(Guid Id, bool InSum);
public sealed record BalanceEntry(Guid Id, BalanceRequest Balance);

/// <summary>Konten, one page of it (LIST-01): the groups, the accounts after a cursor with their balances per currency, what the accounts that count hold together, and the accounts shared with the person. One trip.</summary>
[GuestMay(SharedAction.Read)]
[Tool(Main = true)]
public sealed class ReadAccounts(ToolReach reach, SettingRules rules) : Service<AccountsQuery, AccountsView>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read) { ForeignText = true };

    protected override async ValueTask<Result<AccountsView>> Run(Call<AccountsQuery> c)
    {
        var view = await AccountsRead.LoadAsync(c.Sql, c.UserId, c.In, c.Ct, await reach.HiddenOwnersAsync(c.Caller, c.Ct));
        var stored = await c.Sql.PersonAsync(rules, c.UserId, c.Ct);
        return view with { AsList = stored.GetValueOrDefault(AccountsLayout.Key) == "\"" + AccountsLayout.List + "\"" };
    }
}

/// <summary>One account of the person for its form (edit, balance, delete), looked up by its id and not in a page of the list, with the groups to choose from; none for the form of a new one. One trip.</summary>
[NoTool("only feeds the form of a page")]
public sealed class ReadAccountForm : Service<AccountLookup, AccountFormView>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read);

    protected override async ValueTask<Result<AccountFormView>> Run(Call<AccountLookup> c) => await AccountsRead.FormAsync(c.Sql, c.UserId, c.In.Id, c.Ct);
}

/// <summary>What the page of an account shows: where it stands, its latest bookings, its bank and the last file. One trip.</summary>
[NoTool("only feeds a page; read_accounts and read_bookings have the same figures")]
public sealed class ReadAccountPlace(SettingRules rules, TimeProvider time, SecretBox box) : Service<ById, AccountPlace>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read);

    protected override async ValueTask<Result<AccountPlace>> Run(Call<ById> c) => await PlacesRead.AccountAsync(c.Sql, rules, box, c.UserId, c.In.Id, DateOnly.FromDateTime(time.GetLocalNow().DateTime), c.Ct);
}

[Tool]
public sealed class CreateGroup : Service<GroupRequest, AccountGroup>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override Error? Validate(GroupRequest input) => input.Check(out _);

    protected override async ValueTask<Result<AccountGroup>> Run(Call<GroupRequest> c)
    {
        c.In.Check(out var name);
        return await AccountsWrite.CreateGroupAsync(c.Tx, c.UserId, name, c.Ct);
    }
}

[Tool]
public sealed class RenameGroup : Service<GroupRename, AccountGroup>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override Error? Validate(GroupRename input) => new GroupRequest(input.Name).Check(out _);

    protected override async ValueTask<Result<AccountGroup>> Run(Call<GroupRename> c)
    {
        new GroupRequest(c.In.Name).Check(out var name);
        return await AccountsWrite.RenameGroupAsync(c.Tx, c.UserId, c.In.Id, name, c.Ct) is { } group ? group : Error.NotFound();
    }
}

/// <summary>Deletes a group that is not the default one; its accounts move to the default group in the same transaction.</summary>
[Tool]
public sealed class DeleteGroup : Service<ById, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { Danger = Danger.Dangerous, GoesOut = false };

    protected override async ValueTask<Result<None>> Run(Call<ById> c)
    {
        var done = await AccountsWrite.DeleteGroupAsync(c.Tx, c.UserId, c.In.Id, c.Ct);
        return done.Ok ? new None() : done.Error!;
    }
}

[Tool]
public sealed class CreateAccount(AppAuditStore audit, TimeProvider time, IbanToken tokens, SecretBox box) : Service<AccountRequest, AccountDto>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override Error? Validate(AccountRequest input)
    {
        var v = new Validator();
        MoneyJson.Currency(v, input.Currency);
        input.Fields(v, Guid.Empty);
        return v.Error;
    }

    protected override async ValueTask<Result<AccountDto>> Run(Call<AccountRequest> c)
    {
        var v = new Validator();
        var currency = MoneyJson.Currency(v, c.In.Currency);
        var fields = c.In.Fields(v, (await AccountsWrite.DefaultGroupAsync(c.Tx, c.UserId, c.Ct)).Id)!;
        var made = await AccountsWrite.CreateManualAsync(c.Tx, audit, time, tokens, c.UserId, fields, currency, c.Ct);
        if (!made.Ok) return made.Error!;
        return await NumberAsync(c.Tx, box, time, tokens, c.UserId, made.Value, fields, c.Ct) ?? (Result<AccountDto>)AccountDto.Of(made.Value, new(null, []));
    }

    /// <summary>The whole number and the BIC of the account, as the fields say it.</summary>
    internal static async ValueTask<Error?> NumberAsync(SqlTx tx, SecretBox box, TimeProvider time, IbanToken tokens, Guid userId, Account account, AccountFields f, CancellationToken ct)
    {
        var db = new Finance.Logic.TxDb(tx);
        if (f.KeepIban is { } keep) await AccountNumbers.KeepAsync(db, userId, account.Id, keep, time.GetUtcNow(), ct);
        return await AccountNumbers.TypedAsync(db, box, tokens, userId, account, f.Iban, f.Bic, ct);
    }
}

/// <summary>Changes an account. Whoever gave it a reference runs <see cref="LookForAccountTransfers"/> afterwards: the pairs it makes possible are looked for after the commit.</summary>
[Tool]
public sealed class UpdateAccount(TimeProvider time, IbanToken tokens, SecretBox box) : Service<AccountChange, AccountDto>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false, ForeignText = true };

    protected override Error? Validate(AccountChange input)
    {
        var v = new Validator();
        if (input.Fields.CountsAsId == input.Id) v.Fail("countsAsId", Validator.NotValid);
        input.Fields.Fields(v, Guid.Empty);
        return v.Error;
    }

    protected override async ValueTask<Result<AccountDto>> Run(Call<AccountChange> c)
    {
        var fields = c.In.Fields.Fields(new Validator(), (await AccountsWrite.DefaultGroupAsync(c.Tx, c.UserId, c.Ct)).Id)!;
        var updated = await AccountsWrite.UpdateAsync(c.Tx, time, tokens, c.UserId, c.In.Id, fields, c.Ct);
        if (!updated.Ok) return updated.Error!;
        if (await CreateAccount.NumberAsync(c.Tx, box, time, tokens, c.UserId, updated.Value.Account, fields, c.Ct) is { } refused) return refused;
        return AccountDto.Of(updated.Value.Account, CurrentBalance.Choose(updated.Value.Latest, updated.Value.Account.Currency));
    }
}

/// <summary>An account that got its reference can now be found as the other leg of a transfer: links the pairs that link by themselves. Best effort, a failure of it never fails the change before it.</summary>
// Op.Execute: it links in transactions of its own, after the commit of the change
[NoTool("the page's step after a change; the tool for it is detect_transfers")]
public sealed class LookForAccountTransfers(TransferService transfers) : Service<ById, None>
{
    public override ServiceInfo Info => new(Op.Execute, FinanzenHost.Perm.Write);

    protected override async ValueTask<Result<None>> Run(Call<ById> c)
    {
        await transfers.DetectAfterAsync(c.UserId, [c.In.Id]);
        c.Wrote();
        return new None();
    }
}

/// <summary>Hides an account or shows it again (an owner field): a hidden one keeps everything and can still be given a balance.</summary>
[Tool]
public sealed class SetAccountActive(TimeProvider time) : Service<AccountActive, AccountDto>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false, ForeignText = true };

    protected override async ValueTask<Result<AccountDto>> Run(Call<AccountActive> c) =>
        await AccountsWrite.SetActiveAsync(c.Tx, time, c.UserId, c.In.Id, c.In.Active, c.Ct) is { } account ? AccountDto.Of(account, new(null, [])) : Error.NotFound();
}

/// <summary>Counts an account in the sum on top of Konten or leaves it out (an owner field, the check mark of its card); the net worth has its own field and does not move.</summary>
[Tool]
public sealed class SetAccountInSum(TimeProvider time) : Service<AccountInSum, AccountDto>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false, ForeignText = true };

    protected override async ValueTask<Result<AccountDto>> Run(Call<AccountInSum> c) =>
        await AccountsWrite.SetInSumAsync(c.Tx, time, c.UserId, c.In.Id, c.In.InSum, c.Ct) is { } account ? AccountDto.Of(account, new(null, [])) : Error.NotFound();
}

public sealed record AccountKeepsIban(Guid Id, bool Keep);

/// <summary>Whether the whole IBAN of an account is kept, sealed, to be copied (<see cref="AccountNumbers"/>). Off deletes it.</summary>
[NoTool("the owner alone decides on the page what is kept of an account number")]
public sealed class SetAccountKeepsIban(TimeProvider time) : Service<AccountKeepsIban, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override async ValueTask<Result<None>> Run(Call<AccountKeepsIban> c) =>
        await AccountNumbers.KeepAsync(new Finance.Logic.TxDb(c.Tx), c.UserId, c.In.Id, c.In.Keep, time.GetUtcNow(), c.Ct) ? new None() : Error.NotFound();
}

/// <summary>A thing of value or a loan as "Was zählt wo" shows it: its name, its kind and whether it counts for the wealth. A loan on a loan account counts as that account (<see cref="Account"/> names it).</summary>
public sealed record CountingThing(Guid Id, string Name, string Kind, bool Counts, string? Account = null);

/// <summary>Everything "Was zählt wo" has a row for.</summary>
public sealed record CountingView(IReadOnlyList<Account> Accounts, IReadOnlyList<CountingThing> Assets, IReadOnlyList<CountingThing> Loans);

/// <summary>Every account of the person that is not hidden, every thing of value and every running loan, for "Was zählt wo".</summary>
[NoTool("only feeds a page; read_accounts, read_assets and read_loans have them")]
public sealed class ReadCounting : Service<None, CountingView>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read);

    protected override async ValueTask<Result<CountingView>> Run(Call<None> c)
    {
        var batch = c.Sql.Batch();
        var accounts = batch.Add($"select {AccountStore.Columns} from accounts where user_id = $1 and is_active order by array_position($2, kind), name, id limit {AccountsRead.MaxRows}", AccountStore.Read, c.UserId, AccountStore.Kinds);
        var assets = batch.Add("select id, name, kind, in_net_worth from assets where user_id = $1 order by name, id limit 500",
            r => new CountingThing(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetBoolean(3)), c.UserId);
        var loans = batch.Add("select l.id, l.name, l.kind, l.in_net_worth, a.name from loans l left join accounts a on a.id = l.account_id and a.user_id = l.user_id where l.user_id = $1 and l.is_active order by l.name, l.id",
            r => new CountingThing(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetBoolean(3), r.IsDBNull(4) ? null : r.GetString(4)), c.UserId);
        await batch.RunAsync(c.Ct);
        return new CountingView(accounts.Items, assets.Items, loans.Items);
    }
}

/// <summary>Whether one thing of value (<c>asset</c>) or one loan (<c>loan</c>) counts for the wealth.</summary>
public sealed record ThingCount(string Kind, Guid Id, bool On);

/// <summary>Counts a thing of value or a loan in the wealth or leaves it out. A loan on a loan account counts as that account, so its switch is the account's. Another person's is "not found".</summary>
[NoTool("the person sets on the page what their own figures count")]
public sealed class SetThingCounts(TimeProvider time) : Service<ThingCount, None>
{
    public const string Asset = "asset", Loan = "loan";

    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override Error? Validate(ThingCount input)
    {
        var v = new Validator();
        if (input.Kind is not (Asset or Loan)) v.Fail("kind", Validator.NotValid);
        return v.Error;
    }

    protected override async ValueTask<Result<None>> Run(Call<ThingCount> c)
    {
        var (id, on, now) = (c.In.Id, c.In.On, time.GetUtcNow());
        var table = c.In.Kind == Asset ? "assets" : "loans";
        if (await c.Tx.ExecAsync($"update {table} set in_net_worth = $3, updated_at = $4 where user_id = $1 and id = $2", c.Ct, c.UserId, id, on, now) == 0) return Error.NotFound();
        if (c.In.Kind == Loan)
            await c.Tx.ExecAsync("update accounts set in_net_worth = $3, updated_at = $4 where user_id = $1 and id = (select account_id from loans where user_id = $1 and id = $2)", c.Ct, c.UserId, id, on, now);
        return new None();
    }
}

/// <summary>Whether these accounts count in these figures; what is not named stays as it is.</summary>
public sealed record AccountCounts(IReadOnlyList<AccountCount> Set);
public readonly record struct AccountCount(Guid Id, string Figure, bool On);

/// <summary>Counts accounts in a figure or leaves them out (<see cref="AccountCounting"/>): all of them or, when one is not the person's, none.</summary>
[NoTool("the person sets on the page what their own figures count")]
public sealed class SetAccountCounts(TimeProvider time) : Service<AccountCounts, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override Error? Validate(AccountCounts input)
    {
        var v = new Validator();
        if (input.Set.Count is 0 or > 5000) v.Fail("account", Validator.Required);
        foreach (var x in input.Set) if (!AccountCounting.Figures.Contains(x.Figure)) { v.Fail("figure", Validator.NotValid); break; }
        return v.Error;
    }

    protected override async ValueTask<Result<None>> Run(Call<AccountCounts> c)
    {
        foreach (var g in c.In.Set.GroupBy(x => (x.Figure, x.On)))
        {
            var ids = g.Select(x => x.Id).Distinct().ToArray();
            if (await AccountsWrite.SetCountsAsync(c.Tx, time, c.UserId, ids, AccountCounting.Column(g.Key.Figure)!, g.Key.On, c.Ct) != ids.Length) return Error.NotFound();
        }
        return new None();
    }
}

/// <summary>Deletes a manual account that has no bookings and that no budget's scope names; one that came from a file or a bank is hidden instead.</summary>
[Tool]
public sealed class DeleteAccount(AppAuditStore audit) : Service<ById, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { Danger = Danger.Dangerous, GoesOut = false };

    protected override async ValueTask<Result<None>> Run(Call<ById> c)
    {
        var done = await AccountsWrite.DeleteManualAsync(c.Tx, audit, c.UserId, c.In.Id, c.Ct);
        return done.Ok ? new None() : done.Error!;
    }
}

/// <summary>A figure the person enters, on any of their accounts: an import that cannot know a balance must never leave the account without one (P0-4).</summary>
[Tool]
public sealed class AddBalance(TimeProvider time) : Service<BalanceEntry, BalanceDto>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override Error? Validate(BalanceEntry input) => Check(input.Balance, DateOnly.FromDateTime(time.GetLocalNow().DateTime), out _, out _);

    internal static Error? Check(BalanceRequest b, DateOnly today, out Money? money, out string note)
    {
        var v = new Validator();
        money = MoneyJson.Read(v, b.Amount, b.Currency);
        if (b.AsOf is not { } asOf) v.Fail("asOf", Validator.Required);
        else if (asOf > today) v.Fail("asOf", "balance.future");
        note = v.OptionalText("note", b.Note, 2000, multiline: true);
        return v.Error;
    }

    protected override async ValueTask<Result<BalanceDto>> Run(Call<BalanceEntry> c)
    {
        Check(c.In.Balance, DateOnly.FromDateTime(time.GetLocalNow().DateTime), out var money, out var note);
        var added = await AccountsWrite.AddBalanceAsync(c.Tx, time, c.UserId, c.In.Id, money!, c.In.Balance.AsOf!.Value, note, c.Ct);
        return added.Ok ? BalanceDto.Of(added.Value) : added.Error!;
    }
}
