using Base.Core;
using Base.Data;
using Base.Service;
using Finance.Services;
using Finance.Logic;
using Finance.Bookings;
using Npgsql;

namespace Finance.Contracts;

// Merging contracts (ARCHITECTURE 14.2). Every statement names the person; a write takes the person's lock and then their accounts'.
public sealed partial class ContractStore
{
    /// <summary>One of the rows that become one: a contract, or a proposal (no <see cref="Id"/>; <see cref="Found"/> are its payments that are no payment of a merged contract yet).</summary>
    private sealed record Member(Guid? Id, ContractFields Fields, string Key, DateOnly? FirstPaid, DateOnly? LastPaid, long Bookings, Guid[] Found);

    /// <summary>
    /// Contracts (and proposals) that are one become one, whichever stays. Amount, rhythm, pay day, account, provider and the end come from the one with the newest payment; the providers of the others become aliases, so their
    /// next payments find it. Term, notice, customer number, contact and note are the survivor's, and what it has not got it takes from the others. All payments move to it as the person's own (<c>manual</c>).
    /// With <paramref name="preview"/> nothing is written.
    /// </summary>
    public async Task<Result<MergePreview>> MergeAsync(IWriteDb db, Guid userId, Guid survivorId, Guid[] absorbedIds, bool preview, CancellationToken ct = default,
        IReadOnlyList<ProposalRequest>? proposals = null, string? name = null, Guid? categoryId = null)
    {
        if (!preview) await LockAllAsync(db, userId, ct);
        var ids = absorbedIds.Distinct().Where(i => i != survivorId).ToArray();
        var asked = (proposals ?? []).Distinct().ToArray();
        if (ids.Length + asked.Length == 0) return Error.Invalid("contract.merge_self", "Choose at least one other contract.");
        var all = ids.Prepend(survivorId).ToArray();
        var raws = await db.QueryAsync($"select {Columns} from contracts c where c.user_id = $1 and c.id = any($2) for update", ReadRaw, ct, userId, all);
        if (raws.Count != all.Length) return Error.NotFound();
        var stored = (await db.QueryAsync("select c.id, c.provider_key, (select count(*) from bookings b where b.user_id = c.user_id and b.contract_id = c.id) from contracts c where c.user_id = $1 and c.id = any($2)",
            r => (Id: r.GetGuid(0), Key: r.GetString(1), Bookings: r.GetInt64(2)), ct, userId, all)).ToDictionary(r => r.Id);
        var members = all.Select(id => raws.Single(r => r.Id == id)).Select(r => new Member(r.Id, r.Fields, stored[r.Id].Key, r.FirstPaid, r.LastPaid, stored[r.Id].Bookings, [])).ToList();
        var keep = members[0].Fields;
        var taken = new HashSet<Guid>();
        foreach (var a in asked)
        {
            var p = await FindOneAsync(db, userId, a.ProviderKey!, a.Currency!, a.Direction!, a.Cycle!, a.Interval!.Value, a.Amount!.Value, ct);
            if (p is null) return Error.Conflict("contract.proposal_gone", "This proposal is not there any more.");
            var found = (await ProposalBookingsAsync(db, userId, p, ct)).Where(b => (b.Contract is not { } of || !all.Contains(of)) && taken.Add(b.Id)).Select(b => b.Id).ToArray();
            members.Add(new(null, FieldsOf(p, p.AnchorOn ?? p.LastDay, null), p.ProviderKey, p.FirstDay, p.LastDay, found.Length, found));
        }
        if (members.Any(m => m.Fields.Currency != keep.Currency || m.Fields.Direction != keep.Direction)) return Error.Conflict("contract.merge_mismatch", "Contracts of another currency or direction cannot be merged.");

        // the newest payment decides; with none anywhere the survivor stays as it is (the order is stable and the survivor comes first)
        var newest = members.OrderByDescending(m => m.LastPaid ?? DateOnly.MinValue).First();
        var others = members.Skip(1).OrderByDescending(m => m.LastPaid ?? DateOnly.MinValue).Select(m => m.Fields).ToList();
        static bool HasTerm(ContractFields f) => f.NoticeValue is not null || f.MinTermEndsOn is not null || f.RenewMonths is not null;
        string Filled(Func<ContractFields, string> of) => of(keep).Length > 0 ? of(keep) : others.Select(of).FirstOrDefault(t => t.Length > 0) ?? "";
        var notice = keep.NoticeValue is not null ? keep : others.FirstOrDefault(o => o.NoticeValue is not null) ?? keep;
        var w = newest.Fields;
        var merged = keep with
        {
            Name = name is { Length: > 0 } chosen ? chosen : keep.Name,
            Amount = w.Amount, Cycle = w.Cycle, Interval = w.Interval, AnchorOn = w.AnchorOn, AccountId = w.AccountId, EndsOn = w.EndsOn, IsActive = w.IsActive,
            CancelState = w.CancelState, CancelSentOn = w.CancelSentOn, CancelConfirmedOn = w.CancelConfirmedOn, MatchText = MatchTextOf(w),
            CategoryId = categoryId ?? keep.CategoryId ?? others.Select(o => o.CategoryId).FirstOrDefault(c => c is not null),
            MinTermEndsOn = keep.MinTermEndsOn ?? others.Select(o => o.MinTermEndsOn).FirstOrDefault(d => d is not null),
            NoticeValue = notice.NoticeValue, NoticeUnit = notice.NoticeUnit,
            AutoRenews = HasTerm(keep) ? keep.AutoRenews : others.FirstOrDefault(HasTerm)?.AutoRenews ?? keep.AutoRenews,
            RenewMonths = keep.RenewMonths ?? others.Select(o => o.RenewMonths).FirstOrDefault(m => m is not null),
            CustomerNumber = Filled(f => f.CustomerNumber), Contact = Filled(f => f.Contact), Note = Filled(f => f.Note),
        };
        // the amount before the newest one: of the payments that ended before it began, else of any row with another amount
        var before = members.Where(m => m != newest && m.LastPaid < newest.FirstPaid).OrderByDescending(m => m.LastPaid).FirstOrDefault();
        var absorbed = members.Skip(1).Select(m => new MergeAbsorbed(m.Id ?? Guid.Empty, m.Fields.Name, m.Bookings)).ToList();
        var result = new MergePreview(keep.Name, absorbed, absorbed.Sum(a => a.Bookings))
        {
            Names = [.. members.Select(m => m.Fields.Name).Distinct(StringComparer.CurrentCultureIgnoreCase)], CategoryId = merged.CategoryId, Currency = merged.Currency, Amount = MoneyJson.Text(merged.Amount),
            OldAmount = before is null ? null : MoneyJson.Text(before.Fields.Amount), OldUntil = before?.LastPaid, NewFrom = before is null ? null : newest.FirstPaid,
            Provider = CounterpartyName.Display(merged.MatchText), Total = members.Sum(m => m.Bookings),
        };
        if (preview) return result;

        var (now, moved) = (time.GetUtcNow(), members.SelectMany(m => m.Found).ToArray());
        var aliases = await db.QueryAsync("select provider_key from contract_aliases where user_id = $1 and contract_id = any($2)", r => r.GetString(0), ct, userId, all);
        await db.ExecAsync("update bookings set contract_id = $3, contract_source = 'manual' where user_id = $1 and (contract_id = any($2) or id = any($4))", ct, userId, all, survivorId, moved);
        try
        {
            await db.ExecAsync(
                """
                update contracts set name = $3, amount = $4, cycle = $5, interval = $6, anchor_on = $7, account_id = $8, ends_on = $9, is_active = $10, cancel_state = $11, cancel_sent_on = $12, cancel_confirmed_on = $13,
                  match_text = $14, provider_key = $15, category_id = $16, min_term_ends_on = $17, notice_value = $18, notice_unit = $19, auto_renews = $20, renew_months = $21, customer_number = $22, contact = $23, note = $24, updated_at = $25
                where user_id = $1 and id = $2
                """, ct, userId, survivorId, merged.Name, merged.Amount, merged.Cycle, merged.Interval, merged.AnchorOn, merged.AccountId, merged.EndsOn, merged.IsActive, merged.CancelState, merged.CancelSentOn, merged.CancelConfirmedOn,
                merged.MatchText, newest.Key, merged.CategoryId, merged.MinTermEndsOn, merged.NoticeValue, merged.NoticeUnit, merged.AutoRenews, merged.RenewMonths, merged.CustomerNumber, merged.Contact, merged.Note, now);
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.ForeignKeyViolation) { return Error.NotFound(); }      // a category of somebody else
        foreach (var key in members.Select(m => m.Key).Concat(aliases).Where(k => k.Length > 0 && !Counterparty.SameKey(newest.Key, k)).Distinct(StringComparer.Ordinal))
            await db.ExecAsync("insert into contract_aliases (user_id, contract_id, provider_key, created_at) values ($1, $2, $3, $4) on conflict (user_id, contract_id, provider_key) do nothing", ct, userId, survivorId, key, now);
        await db.ExecAsync(
            """
            update loans set contract_id = $3, updated_at = $4
            where user_id = $1 and id = (select id from loans where user_id = $1 and contract_id = any($2) order by created_at, id limit 1) and not exists (select 1 from loans where user_id = $1 and contract_id = $3)
            """, ct, userId, ids, survivorId, now);
        await db.ExecAsync("delete from contracts where user_id = $1 and id = any($2)", ct, userId, ids);
        await db.ExecAsync("delete from contract_price_changes where user_id = $1 and contract_id = $2 and status = 'pending'", ct, userId, survivorId);
        var other = before ?? members.FirstOrDefault(m => m != newest && m.Fields.Amount != merged.Amount);
        if (other is not null && other.Fields.Amount != merged.Amount) await SetPriceAsync(db, userId, survivorId, other.Fields.Amount, merged.Amount, newest.FirstPaid ?? Today, ct);
        await RelinkAsync(db, userId, ct);
        await audit.AddAsync(db, userId, "contract.merged", survivorId, new Dictionary<string, string> { ["absorbed"] = (members.Count - 1).ToString(), ["bookings"] = result.Bookings.ToString() }, ct);
        return result;
    }
}
