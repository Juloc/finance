using Base.Accounts;
using Base.Data;
using Finance.Audit;
using Finance.Banks;
using Finance.Banks.FinTs;
using Finance.Depot;
using Finance.Imports;
using Finance.Jobs;
using Finance.Legal;
using Finance.Logic;

namespace Finance;

/// <summary>
/// What only Finanzen knows of a person whose access ends (the hub's "access ended", a block, a delete; AUTH-14). It runs inside the base's transaction, which has ended the sessions and keys already (and so the live streams, at their next
/// heartbeat). Nothing returns when the person comes back: a bank is connected anew, a share is given anew; accounts, bookings and settings are there. It may run again for the same person.
/// </summary>
public sealed class AccessEnd(PersonStop stop, JobRegistry jobs, BankReads reads, ApprovalWaits waits, FinTsOnce once, ImportPending uploads, DepotImportPending depotUploads, AppAuditStore audit) : IAccessEnding
{
    public async Task EndAsync(SqlTx tx, Guid person, CancellationToken ct)
    {
        // first what runs and waits in memory: a job that holds a row would otherwise make the statements below wait for it. Stopped work does not come back if the transaction fails, the person starts it again.
        stop.Stop(person);
        jobs.EndFor(person);
        reads.EndFor(person);
        waits.EndFor(person);
        once.Forget(person);
        uploads.ForgetAll(person);
        depotUploads.ForgetAll(person);

        var db = new TxDb(tx);
        // shares and invitations, both ways, with the lines in both histories
        var given = await tx.QueryAsync("select s.account_id, s.person_id from account_shares s join accounts a on a.id = s.account_id where a.user_id = $1", r => (Account: r.GetGuid(0), Other: r.GetGuid(1)), ct, person);
        foreach (var (account, other) in given) await SharesLogic.RevokeAsync(db, audit, person, account, other, ct);
        foreach (var account in await tx.QueryAsync("select account_id from account_shares where person_id = $1", r => r.GetGuid(0), ct, person))
            await SharesLogic.LeaveAsync(db, audit, person, account, ct);

        // bank connections with their sealed secrets (with them the bank's accounts, connect attempts and runs), and the person's application key. The accounts and bookings stay.
        foreach (var (id, provider) in await tx.QueryAsync("delete from bank_connections where user_id = $1 returning id, provider", r => (r.GetGuid(0), r.GetString(1)), ct, person))
            await audit.AddAsync(tx, person, "bank.removed", id, new Dictionary<string, string> { ["provider"] = provider }, ct);
        if (await tx.ExecAsync("delete from bank_profiles where user_id = $1", ct, person) > 0) await audit.AddAsync(tx, person, "bank.profile_removed", null, null, ct);

        // drafts of uploads: a dry run that waits for its apply
        await tx.ExecAsync("update import_runs set state = 'expired', plan = null, plan_digest = null where user_id = $1 and state = 'previewed'", ct, person);
        // the public legal texts stay, the address anybody could open them at does not
        await tx.ExecAsync("update legal_texts set slug = $2 where user_id = $1", ct, person, LegalStore.NewSlug());
        // no runner job until the person signs in anew (migration 087)
        await tx.ExecAsync("insert into access_ended (user_id) values ($1) on conflict (user_id) do update set ended_at = now()", ct, person);
    }
}
