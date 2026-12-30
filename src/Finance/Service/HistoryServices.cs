using Base.Core;
using Base.Data;
using Base.Service;
using Finance.Hints;
using Finance.Logic;
using Finance.Merchants;

namespace Finance.Services;

/// <summary>What a person did that can be undone: bookings got a category or became transfers, bank texts became one merchant, a proposed merchant stays apart, two bookings are one payment or two.</summary>
public enum HistoryKind { Category, Transfer, Merchant, Apart, OnePayment, TwoPayments, MergedPayments, MergedAccounts }

/// <summary>
/// One entry. <see cref="Undo"/> is what takes it back: the id of a step or the key of an answer. <see cref="Name"/> is whom it was about (empty when it was several: then <see cref="Many"/> says how many),
/// <see cref="Count"/> how many bookings, or how many of the bank's texts for a merchant.
/// </summary>
public sealed record HistoryEntry(HistoryKind Kind, string Undo, DateTimeOffset At, string Name, int Many, int Count)
{
    public Guid? CategoryId { get; init; }
    /// <summary>When it was taken back; it stays in the list and says so.</summary>
    public DateTimeOffset? UndoneAt { get; init; }
}

public sealed record HistoryView(IReadOnlyList<HistoryEntry> Entries, IReadOnlyList<ChoiceCategory> Categories);

/// <summary>"Verlauf": the last steps of the person that can be undone, the newest first, those already undone among them. Two trips.</summary>
[NoTool("feeds the page; the person undoes their own steps there")]
public sealed class ReadHistory : Service<None, HistoryView>
{
    public const int Most = 100;

    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read);

    protected override async ValueTask<Result<HistoryView>> Run(Call<None> c)
    {
        var batch = c.Sql.Batch();
        // what was taken with one press is one entry; it has a category only when all of its steps have the same
        var steps = batch.Add(
            """
            select x.id, x.at, x.name, x.payees, (select count(*) from tidy_step_bookings t join tidy_steps s on s.user_id = $1 and s.id = t.step_id where t.user_id = $1 and coalesce(s.batch_id, s.id) = x.id), x.category, x.moves, x.undone
            from (select coalesce(batch_id, id) as id, max(created_at) as at, min(name) as name, count(*) as payees, bool_and(transfer is not null) as moves,
                    max(undone_at) as undone, case when count(distinct category_id) = 1 and bool_and(transfer is null) then (array_agg(category_id))[1] end as category
                  from tidy_steps where user_id = $1 group by 1 order by at desc, 1 limit $2) x
            """,
            r => new HistoryEntry(r.GetBoolean(6) ? HistoryKind.Transfer : HistoryKind.Category, r.GetGuid(0).ToString("D"), r.GetFieldValue<DateTimeOffset>(1), r.GetInt64(3) == 1 ? r.GetString(2) : "", (int)r.GetInt64(3), (int)r.GetInt64(4))
            { CategoryId = r.IsDBNull(5) ? null : r.GetGuid(5), UndoneAt = r.IsDBNull(7) ? null : r.GetFieldValue<DateTimeOffset>(7) }, c.UserId, Most);
        var merchants = batch.Add(
            "select batch_id, max(created_at) as at, min(name), count(*), array_agg(texts), max(undone_at) from tidy_name_steps where user_id = $1 group by 1 order by at desc, 1 limit $2",
            r => new HistoryEntry(HistoryKind.Merchant, r.GetGuid(0).ToString("D"), r.GetFieldValue<DateTimeOffset>(1), r.GetInt64(3) == 1 ? r.GetString(2) : "", (int)r.GetInt64(3), r.GetFieldValue<int[]>(4).Sum())
            { UndoneAt = r.IsDBNull(5) ? null : r.GetFieldValue<DateTimeOffset>(5) }, c.UserId, Most);
        var pairs = batch.Add(
            $"""
             select h.key, h.answered_at, h.answer, coalesce(nullif(o.counterparty, ''), nullif(y.counterparty, ''), o.purpose)
             from hint_answers h join bookings o on o.user_id = $1 and replace(o.id::text, '-', '') = split_part(h.key, ':', 2) join bookings y on y.user_id = $1 and replace(y.id::text, '-', '') = split_part(h.key, ':', 3)
             where h.user_id = $1 and h.key like '{SamePayment.Prefix}%' order by h.answered_at desc, h.key limit $2
             """,
            r => new HistoryEntry(r.GetString(2) == HintStore.Done ? HistoryKind.OnePayment : HistoryKind.TwoPayments, r.GetString(0), r.GetFieldValue<DateTimeOffset>(1), r.GetString(3), 1, 2), c.UserId, Most);
        // a merge can be taken back for 30 days; after that it goes (the daily job)
        var merged = batch.Add($"select id, kind, name, pairs, created_at, undone_at from merges where user_id = $1 and created_at > now() - interval '{Finance.Merges.MergeStore.KeptDays} days' order by created_at desc, id limit $2",
            r => new HistoryEntry(r.GetString(1) == "accounts" ? HistoryKind.MergedAccounts : HistoryKind.MergedPayments, r.GetGuid(0).ToString("D"), r.GetFieldValue<DateTimeOffset>(4), r.GetString(2), 1, r.GetInt32(3))
            { UndoneAt = r.IsDBNull(5) ? null : r.GetFieldValue<DateTimeOffset>(5) }, c.UserId, Most);
        var apart = batch.Add($"select key, answered_at from hint_answers where user_id = $1 and key like '{MerchantGroups.ApartPrefix}%' order by answered_at desc, key limit $2",
            r => (Key: r.GetString(0)[MerchantGroups.ApartPrefix.Length..], At: r.GetFieldValue<DateTimeOffset>(1)), c.UserId, Most);
        var categories = batch.Add("select id, parent_id, name, color, icon, archived_at is not null from categories where user_id = $1 order by sort, name, id",
            r => new ChoiceCategory(r.GetGuid(0), r.IsDBNull(1) ? null : r.GetGuid(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetInt16(3), r.IsDBNull(4) ? null : r.GetString(4), r.GetBoolean(5)), c.UserId);
        await batch.RunAsync(c.Ct);

        IEnumerable<HistoryEntry> all = [.. steps.Items, .. merchants.Items, .. pairs.Items, .. merged.Items];
        if (apart.Items.Count > 0)
        {
            // an answer keeps only the key of its group: the group is found again as if it had not been answered
            var next = c.Sql.Batch();
            var names = next.Add(MerchantGroups.NamesSql(false), MerchantGroups.ReadName, c.UserId);
            var known = next.Add(MerchantGroups.MerchantsSql, MerchantGroups.ReadMerchant, c.UserId);
            var offers = next.Add(MerchantGroups.OffersSql, MerchantGroups.ReadOffer, c.UserId);
            await next.RunAsync(c.Ct);
            var groups = MerchantGroups.Build(names.Items, known.Items, offers.Items, new HashSet<string>()).ToDictionary(g => g.Key, StringComparer.Ordinal);
            all = all.Concat(apart.Items.Where(a => groups.ContainsKey(a.Key)).Select(a => new HistoryEntry(HistoryKind.Apart, a.Key, a.At, groups[a.Key].Name, 1, groups[a.Key].Names.Count)));
        }
        return new HistoryView([.. all.OrderByDescending(e => e.At).ThenBy(e => e.Undo, StringComparer.Ordinal).Take(Most)], categories.Items);
    }
}
