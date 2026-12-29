using Base.Core;
using Base.Data;
using Base.Service;
using Finance.Services;
using Finance.Logic;
using Finance.Bookings;
using Npgsql;

namespace Finance.Contracts;

// Merging contracts and taking a merge back (ARCHITECTURE 14.2). Every statement names the person, both writes take the person's lock and then their accounts'.
public sealed partial class ContractStore
{
    /// <summary>One of the rows that become one: a contract, or a proposal (no <see cref="Id"/>; <see cref="Found"/> are its payments that are no payment of a merged contract yet).</summary>
    private sealed record Member(Guid? Id, ContractFields Fields, string Key, DateOnly? FirstPaid, DateOnly? LastPaid, long Bookings, Guid[] Found);

    /// <summary>
    /// Contracts (and proposals) that are one become one, whichever stays. Amount, rhythm, pay day, account, provider and the end come from the one with the newest payment; the providers of the others become aliases, so their
    /// next payments find it. Term, notice, customer number, contact and note are the survivor's, and what it has not got it takes from the others. All payments move to it as the person's own (<c>manual</c>).
    /// With <paramref name="preview"/> nothing is written. What was there is kept, so that <see cref="UndoChangeAsync"/> can bring it back.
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
        var snapshot = (await db.QueryAsync(SnapshotSql, r => r.GetString(0), ct, userId, all, moved, survivorId))[0];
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
        // what was planned for them goes on: the single payments with the one that stays (14.13), and like the amount the changes ahead are those of the one with the newest payment (14.14)
        await db.ExecAsync("update planned_payments set contract_id = $3 where user_id = $1 and contract_id = any($2)", ct, userId, ids, survivorId);
        // a property's contracts go on with the one that stays (15.13)
        await db.ExecAsync("insert into asset_contracts (user_id, asset_id, contract_id, created_at) select user_id, asset_id, $3, min(created_at) from asset_contracts where user_id = $1 and contract_id = any($2) group by user_id, asset_id on conflict do nothing", ct, userId, ids, survivorId);
        await db.ExecAsync("delete from contract_changes_ahead where user_id = $1 and contract_id = any($2) and contract_id is distinct from $3", ct, userId, all, newest.Id);
        await db.ExecAsync("update contract_changes_ahead set contract_id = $3 where user_id = $1 and contract_id = $2", ct, userId, newest.Id, survivorId);
        await db.ExecAsync("delete from contracts where user_id = $1 and id = any($2)", ct, userId, ids);
        await db.ExecAsync("delete from contract_price_changes where user_id = $1 and contract_id = $2 and status = 'pending'", ct, userId, survivorId);
        var other = before ?? members.FirstOrDefault(m => m != newest && m.Fields.Amount != merged.Amount);
        if (other is not null && other.Fields.Amount != merged.Amount) await SetPriceAsync(db, userId, survivorId, other.Fields.Amount, merged.Amount, newest.FirstPaid ?? Today, ct);
        await RelinkAsync(db, userId, ct);
        var id = Ids.New();
        await db.ExecAsync("insert into contract_merges (id, user_id, contract_id, snapshot, created_at) values ($1, $2, $3, $4::text::jsonb, $5)", ct, id, userId, survivorId, snapshot, now);
        await audit.AddAsync(db, userId, "contract.merged", survivorId, new Dictionary<string, string> { ["absorbed"] = (members.Count - 1).ToString(), ["bookings"] = result.Bookings.ToString() }, ct);
        return result with { MergeId = id };
    }

    /// <summary>The rows as they are before a merge; $1 person, $2 the contracts, $3 the payments of proposals, $4 the survivor.</summary>
    private const string SnapshotSql =
        """
        select jsonb_build_object(
          'contracts', (select jsonb_agg(to_jsonb(c)) from contracts c where c.user_id = $1 and c.id = any($2)),
          'aliases', (select coalesce(jsonb_agg(to_jsonb(a)), '[]') from contract_aliases a where a.user_id = $1 and a.contract_id = any($2)),
          'prices', (select coalesce(jsonb_agg(to_jsonb(p)), '[]') from contract_price_changes p where p.user_id = $1 and p.contract_id = any($2)),
          'changes', (select coalesce(jsonb_agg(to_jsonb(h)), '[]') from contract_changes h where h.user_id = $1 and h.contract_id = any($2)),
          'merges', (select coalesce(jsonb_agg(to_jsonb(m)), '[]') from contract_merges m where m.user_id = $1 and m.contract_id = any($2) and m.contract_id <> $4),
          'properties', (select coalesce(jsonb_agg(to_jsonb(x)), '[]') from asset_contracts x where x.user_id = $1 and x.contract_id = any($2)),
          'planned', (select coalesce(jsonb_agg(jsonb_build_object('id', p.id, 'contract_id', p.contract_id)), '[]') from planned_payments p where p.user_id = $1 and p.contract_id = any($2)),
          'ahead', (select coalesce(jsonb_agg(to_jsonb(h)), '[]') from contract_changes_ahead h where h.user_id = $1 and h.contract_id = any($2)),
          'loans', (select coalesce(jsonb_agg(jsonb_build_object('id', l.id, 'contract_id', l.contract_id)), '[]') from loans l where l.user_id = $1 and l.contract_id = any($2)),
          'bookings', (select coalesce(jsonb_agg(jsonb_build_object('id', b.id, 'contract_id', b.contract_id, 'contract_source', b.contract_source)), '[]') from bookings b where b.user_id = $1 and (b.contract_id = any($2) or b.id = any($3)))
        )::text
        """;

    // a contract of the snapshot; an account or a category that is gone since is left empty
    private const string SnapshotContracts =
        """
        select (jsonb_populate_record(null::contracts, e || jsonb_build_object(
          'account_id', (select a.id from accounts a where a.user_id = $1 and a.id = (e->>'account_id')::uuid),
          'category_id', (select k.id from categories k where k.user_id = $1 and k.id = (e->>'category_id')::uuid)))).*
        from jsonb_array_elements(($2::text::jsonb)->'contracts') e
        """;

    /// <summary>
    /// Brings back what a merge took: the contracts with their aliases, prices and changes, the loan, and the link of every payment that still is as the merge left it. Only while nothing else changed the contract that
    /// stayed (its fields, a change, a later merge, an answer to a price).
    /// </summary>
    private async Task<Result> UndoMergeAsync(IWriteDb db, Guid userId, Guid mergeId, CancellationToken ct)
    {
        var found = await db.QueryAsync("select contract_id, snapshot::text, undone_at is not null from contract_merges where user_id = $1 and id = $2 for update",
            r => (Contract: r.GetGuid(0), Snapshot: r.GetString(1), Undone: r.GetBoolean(2)), ct, userId, mergeId);
        if (found.Count == 0) return Error.NotFound();
        var m = found[0];
        if (m.Undone) return Error.Conflict("contract.undo_done", "This change is already taken back.");
        var later = await db.QueryAsync(
            """
            select count(*) from contract_merges g join contracts k on k.user_id = g.user_id and k.id = g.contract_id
            where g.user_id = $1 and g.id = $2 and (k.updated_at <> g.created_at
              or exists (select 1 from contract_changes h where h.user_id = $1 and h.contract_id = g.contract_id and h.created_at > g.created_at)
              or exists (select 1 from contract_changes_ahead h where h.user_id = $1 and h.contract_id = g.contract_id and h.updated_at > g.created_at)
              or exists (select 1 from contract_merges n where n.user_id = $1 and n.contract_id = g.contract_id and n.created_at > g.created_at and n.undone_at is null)
              or exists (select 1 from app_audit t where t.user_id = $1 and t.subject = g.contract_id and t.action in ('contract.price_confirmed', 'contract.price_ignored') and t.at > g.created_at))
            """, r => r.GetInt64(0), ct, userId, mergeId);
        if (later[0] > 0) return Error.Conflict("contract.undo_not_latest", "Only the newest change can be taken back.");

        var (s, survivor, now) = (m.Snapshot, m.Contract, time.GetUtcNow());
        var all = await db.QueryAsync("select (e->>'id')::uuid from jsonb_array_elements(($1::text::jsonb)->'contracts') e", r => r.GetGuid(0), ct, s);
        var ids = all.ToArray();
        await db.ExecAsync($"insert into contracts select r.* from ({SnapshotContracts}) r where r.user_id = $1 and r.id <> $3", ct, userId, s, survivor);
        await db.ExecAsync(
            $"""
            update contracts c set (direction, name, provider_key, amount, currency, cycle, interval, anchor_on, ends_on, account_id, category_id, is_active, counts_as_fixed_cost, auto_detected, min_term_ends_on,
                notice_value, notice_unit, auto_renews, cancel_state, cancel_sent_on, cancel_confirmed_on, customer_number, contact, note, match_text, renew_months, updated_at)
              = (r.direction, r.name, r.provider_key, r.amount, r.currency, r.cycle, r.interval, r.anchor_on, r.ends_on, r.account_id, r.category_id, r.is_active, r.counts_as_fixed_cost, r.auto_detected, r.min_term_ends_on,
                r.notice_value, r.notice_unit, r.auto_renews, r.cancel_state, r.cancel_sent_on, r.cancel_confirmed_on, r.customer_number, r.contact, r.note, r.match_text, r.renew_months, r.updated_at)
            from ({SnapshotContracts}) r where c.user_id = $1 and c.id = $3 and r.id = c.id
            """, ct, userId, s, survivor);
        await db.ExecAsync(
            """
            update bookings b set contract_id = (e->>'contract_id')::uuid, contract_source = e->>'contract_source'
            from jsonb_array_elements(($2::text::jsonb)->'bookings') e where b.user_id = $1 and b.id = (e->>'id')::uuid and b.contract_id = $3 and b.contract_source = 'manual'
            """, ct, userId, s, survivor);
        foreach (var table in new[] { "contract_aliases", "contract_price_changes", "contract_changes", "contract_changes_ahead" })
            await db.ExecAsync($"delete from {table} where user_id = $1 and contract_id = any($2)", ct, userId, ids);
        await db.ExecAsync("insert into contract_aliases select r.* from jsonb_populate_recordset(null::contract_aliases, ($2::text::jsonb)->'aliases') r where r.user_id = $1", ct, userId, s);
        await db.ExecAsync(
            """
            insert into contract_price_changes select (jsonb_populate_record(null::contract_price_changes, e || jsonb_build_object('evidence_id', (select b.id from bookings b where b.user_id = $1 and b.id = (e->>'evidence_id')::uuid)))).*
            from jsonb_array_elements(($2::text::jsonb)->'prices') e where (e->>'user_id')::uuid = $1
            """, ct, userId, s);
        await db.ExecAsync("insert into contract_changes select r.* from jsonb_populate_recordset(null::contract_changes, ($2::text::jsonb)->'changes') r where r.user_id = $1", ct, userId, s);
        await db.ExecAsync("insert into contract_merges select r.* from jsonb_populate_recordset(null::contract_merges, ($2::text::jsonb)->'merges') r where r.user_id = $1", ct, userId, s);
        await db.ExecAsync(
            """
            update loans l set contract_id = (e->>'contract_id')::uuid, updated_at = $4
            from jsonb_array_elements(($2::text::jsonb)->'loans') e where l.user_id = $1 and l.id = (e->>'id')::uuid and l.contract_id = $3
            """, ct, userId, s, survivor, now);
        // the properties: what the merge gave the one that stayed goes, then every link is back as it was
        await db.ExecAsync(
            """
            delete from asset_contracts c where c.user_id = $1 and c.contract_id = $3
              and exists (select 1 from jsonb_array_elements(coalesce(($2::text::jsonb)->'properties', '[]')) e where (e->>'asset_id')::uuid = c.asset_id and (e->>'contract_id')::uuid <> $3)
              and not exists (select 1 from jsonb_array_elements(coalesce(($2::text::jsonb)->'properties', '[]')) e where (e->>'asset_id')::uuid = c.asset_id and (e->>'contract_id')::uuid = $3)
            """, ct, userId, s, survivor);
        await db.ExecAsync(
            """
            insert into asset_contracts select r.* from jsonb_populate_recordset(null::asset_contracts, coalesce(($2::text::jsonb)->'properties', '[]')) r
            where r.user_id = $1 and exists (select 1 from assets a where a.user_id = $1 and a.id = r.asset_id) on conflict do nothing
            """, ct, userId, s);
        await db.ExecAsync(
            """
            update planned_payments p set contract_id = (e->>'contract_id')::uuid
            from jsonb_array_elements(coalesce(($2::text::jsonb)->'planned', '[]')) e where p.user_id = $1 and p.id = (e->>'id')::uuid and p.contract_id = $3
            """, ct, userId, s, survivor);
        await db.ExecAsync(
            """
            insert into contract_changes_ahead select (jsonb_populate_record(null::contract_changes_ahead, e || jsonb_build_object('account_id', (select a.id from accounts a where a.user_id = $1 and a.id = (e->>'account_id')::uuid)))).*
            from jsonb_array_elements(coalesce(($2::text::jsonb)->'ahead', '[]')) e where (e->>'user_id')::uuid = $1
            """, ct, userId, s);
        await db.ExecAsync("update contract_merges set undone_at = $3 where user_id = $1 and id = $2", ct, userId, mergeId, now);
        await RelinkAsync(db, userId, ct);
        await audit.AddAsync(db, userId, "contract.merge_undone", survivor, new Dictionary<string, string> { ["restored"] = (ids.Length - 1).ToString() }, ct);
        return Result.Success;
    }
}
