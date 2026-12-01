using Base.Core;
using Base.Service;
using Base.Web.Settings;
using Finance.Accounts;
using Finance.Balances;
using Finance.Shares;
using Finance.Transfers;

namespace Finance.Services;

/// <summary>An id of a thing of the person's own: another person's id is "not found", never "forbidden" (DATA-03).</summary>
public sealed record ById(Guid Id);

public sealed record GroupRename(Guid Id, string? Name);
public sealed record AccountChange(Guid Id, AccountRequest Fields);
public sealed record AccountActive(Guid Id, bool Active);
public sealed record BalanceEntry(Guid Id, BalanceRequest Balance);

/// <summary>Konten, one page of it (LIST-01): the groups, the accounts after a cursor with their balances per currency, what each group holds, the accounts shared with the person, and the groups the person folded. One trip.</summary>
[GuestMay(SharedAction.Read)]
public sealed class ReadAccounts(SettingRules rules) : Service<AccountsQuery, AccountsView>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read);

    protected override async ValueTask<Result<AccountsView>> Run(Call<AccountsQuery> c) => await AccountsRead.LoadAsync(c.Sql, rules, c.UserId, c.In, c.Ct);
}

/// <summary>One account of the person for its form (edit, balance, delete), looked up by its id and not in a page of the list, with the groups to choose from; none for the form of a new one. One trip.</summary>
public sealed class ReadAccountForm : Service<AccountLookup, AccountFormView>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read);

    protected override async ValueTask<Result<AccountFormView>> Run(Call<AccountLookup> c) => await AccountsRead.FormAsync(c.Sql, c.UserId, c.In.Id, c.Ct);
}

// stopgap (move to base 1.0): replace with Op.Read/Op.Write over the request's connection in M2 (the accounts and their groups become Logic with the import)
public sealed class CreateGroup(AccountGroupStore groups) : StoreWrite<GroupRequest, AccountGroup>
{
    protected override Error? Validate(GroupRequest input) => input.Check(out _);

    protected override async ValueTask<Result<AccountGroup>> Write(Call<GroupRequest> c)
    {
        c.In.Check(out var name);
        return await groups.CreateAsync(c.UserId, name, c.Ct);
    }
}

// stopgap (move to base 1.0): replace with Op.Read/Op.Write over the request's connection in M2 (the accounts and their groups become Logic with the import)
public sealed class RenameGroup(AccountGroupStore groups) : StoreWrite<GroupRename, AccountGroup>
{
    protected override Error? Validate(GroupRename input) => new GroupRequest(input.Name).Check(out _);

    protected override async ValueTask<Result<AccountGroup>> Write(Call<GroupRename> c)
    {
        new GroupRequest(c.In.Name).Check(out var name);
        return await groups.RenameAsync(c.UserId, c.In.Id, name, c.Ct) is { } group ? group : Error.NotFound();
    }
}

/// <summary>Deletes a group that is not the default one; its accounts move to the default group in the same transaction.</summary>
// stopgap (move to base 1.0): replace with Op.Read/Op.Write over the request's connection in M2 (the accounts and their groups become Logic with the import)
public sealed class DeleteGroup(AccountGroupStore groups) : StoreWrite<ById, None>
{
    protected override async ValueTask<Result<None>> Write(Call<ById> c)
    {
        var done = await groups.DeleteAsync(c.UserId, c.In.Id, c.Ct);
        return done.Ok ? new None() : done.Error!;
    }
}

// stopgap (move to base 1.0): replace with Op.Read/Op.Write over the request's connection in M2 (the accounts become Logic with the import)
public sealed class CreateAccount(AccountStore accounts, AccountGroupStore groups) : StoreWrite<AccountRequest, AccountDto>
{
    protected override Error? Validate(AccountRequest input)
    {
        var v = new Validator();
        MoneyJson.Currency(v, input.Currency);
        input.Fields(v, Guid.Empty);
        return v.Error;
    }

    protected override async ValueTask<Result<AccountDto>> Write(Call<AccountRequest> c)
    {
        var v = new Validator();
        var currency = MoneyJson.Currency(v, c.In.Currency);
        var fields = c.In.Fields(v, (await groups.DefaultAsync(c.UserId, c.Ct)).Id)!;
        var made = await accounts.CreateManualAsync(c.UserId, fields, currency, c.Ct);
        return made.Ok ? AccountDto.Of(made.Value, new(null, [])) : made.Error!;
    }
}

// stopgap (move to base 1.0): replace with Op.Read/Op.Write over the request's connection in M3 (the accounts become Logic with the bank connections; the look for transfers is M4)
public sealed class UpdateAccount(AccountStore accounts, AccountGroupStore groups, TransferService transfers) : StoreWrite<AccountChange, AccountDto>
{
    protected override Error? Validate(AccountChange input)
    {
        var v = new Validator();
        if (input.Fields.CountsAsId == input.Id) v.Fail("countsAsId", Validator.NotValid);
        input.Fields.Fields(v, Guid.Empty);
        return v.Error;
    }

    protected override async ValueTask<Result<AccountDto>> Write(Call<AccountChange> c)
    {
        var fields = c.In.Fields.Fields(new Validator(), (await groups.DefaultAsync(c.UserId, c.Ct)).Id)!;
        // the change and the figures it answers with are one transaction; the look for transfers comes after the commit by design (best effort, a failure of it never undoes the change)
        var updated = await accounts.UpdateAsync(c.UserId, c.In.Id, fields, c.Ct);
        if (!updated.Ok) return updated.Error!;
        // an account that got its reference can now be found as the other leg of a transfer: look for the pairs it makes possible
        if (c.In.Fields.Iban is { Length: > 0 }) await transfers.DetectAfterAsync(c.UserId, [c.In.Id]);
        return AccountDto.Of(updated.Value.Account, CurrentBalance.Choose(updated.Value.Latest, updated.Value.Account.Currency));
    }
}

/// <summary>Hides an account or shows it again (an owner field): a hidden one keeps everything and can still be given a balance.</summary>
// stopgap (move to base 1.0): replace with Op.Read/Op.Write over the request's connection in M2 (the accounts become Logic with the import)
public sealed class SetAccountActive(AccountStore accounts) : StoreWrite<AccountActive, AccountDto>
{
    protected override async ValueTask<Result<AccountDto>> Write(Call<AccountActive> c) =>
        await accounts.SetActiveAsync(c.UserId, c.In.Id, c.In.Active, c.Ct) is { } account ? AccountDto.Of(account, new(null, [])) : Error.NotFound();
}

/// <summary>Deletes a manual account that has no bookings and that no budget's scope names; one that came from a file or a bank is hidden instead.</summary>
// stopgap (move to base 1.0): replace with Op.Read/Op.Write over the request's connection in M2 (the accounts become Logic with the import)
public sealed class DeleteAccount(AccountStore accounts) : StoreWrite<ById, None>
{
    protected override async ValueTask<Result<None>> Write(Call<ById> c)
    {
        var done = await accounts.DeleteManualAsync(c.UserId, c.In.Id, c.Ct);
        return done.Ok ? new None() : done.Error!;
    }
}

/// <summary>A figure the person enters, on any of their accounts: an import that cannot know a balance must never leave the account without one (P0-4).</summary>
// stopgap (move to base 1.0): replace with Op.Read/Op.Write over the request's connection in M2 (the balances become Logic with the import)
public sealed class AddBalance(BalanceStore balances, TimeProvider time) : StoreWrite<BalanceEntry, BalanceDto>
{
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

    protected override async ValueTask<Result<BalanceDto>> Write(Call<BalanceEntry> c)
    {
        Check(c.In.Balance, DateOnly.FromDateTime(time.GetLocalNow().DateTime), out var money, out var note);
        var added = await balances.AddEnteredAsync(c.UserId, c.In.Id, money!, c.In.Balance.AsOf!.Value, note, c.Ct);
        return added.Ok ? BalanceDto.Of(added.Value) : added.Error!;
    }
}
