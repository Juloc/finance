using Base.Accounts;
using Base.Data;
using Base.Service;
using Base.Ui;
using Base.Web.Notifications;
using Finance.Cards;
using Finance.Forecast;
using Finance.Hints;
using Finance.Owed;
using Finance.Transfers;

namespace Finance.Notices;

/// <summary>
/// The hourly look for what a person should know (ARCHITECTURE 19.5): works out what there is, remembers it, and tells what is new through the base's <see cref="Notifier"/> (the bell, and the phones that switched push on; it keeps the
/// quiet hours). What was remembered is committed before anything is sent, so a failure can lose a notice and never repeats one. A notice holds no name and no figure: a locked phone shows it to anybody.
/// </summary>
public sealed class NoticeService(DataSources data, HintService hints, ForecastService forecast, Notifier notifier, PersonTexts texts, TimeProvider time, PersonDay days)
{
    // what is remembered goes when nobody has seen it for longer than any of its reasons lives
    private const int KeepDays = 400;

    private const string DebitsSql =
        """
        select b.id, b.amount, b.currency from bookings b
        where b.user_id = $1 and b.status = 'booked' and not b.is_ignored and not b.is_transfer and b.transfer_id is null and b.amount < 0 and b.day between $2 and $3
          and exists (select 1 from booking_origins o where o.user_id = b.user_id and o.booking_id = b.id and o.kind = 'bank' and o.effect = 'created')
        """;

    public Task<List<Guid>> PeopleAsync(CancellationToken ct) => data.Read.QueryAsync("select distinct user_id from accounts where not access_halted(user_id) order by user_id", r => r.GetGuid(0), ct);

    /// <summary>Looks at one person; how many notifications were sent.</summary>
    public async Task<int> RunAsync(Guid userId, CancellationToken ct)
    {
        // the days of this work are those of the person it is for
        using var zone = days.As(await days.ZoneOfAsync(userId, ct));
        var (now, today) = (time.GetUtcNow(), days.Today);
        ForecastPlan plan;
        SqlBatch.Rows<string> stored;
        SqlBatch.Rows<Told> told;
        SqlBatch.Rows<BankDebit> debits;
        CardStore.OutlookRead cards;
        OpenPurchases.Read later;
        await using (var sql = new SqlScope(data.Read))
        {
            var batch = sql.Batch();
            stored = batch.Add("select value::text from user_settings where user_id = $1 and key = $2", r => r.GetString(0), userId, NoticeChoice.Key);
            told = batch.Add("select key, seen_at from notices_told where user_id = $1", r => new Told(r.GetString(0), r.Time(1)), userId);
            debits = batch.Add(DebitsSql, r => new BankDebit(r.GetGuid(0), r.GetDecimal(1), r.GetString(2)), userId, today.AddDays(-NoticeRules.DebitDays), today);
            cards = CardStore.AddOutlook(batch, userId, today);
            later = OpenPurchases.Add(batch, userId, today);
            await batch.RunAsync(ct);
            plan = await forecast.PlanAsync(sql, userId, new(today.AddDays(HintRules.ForecastDays), null, null, null, "day", null), ct);
        }
        var choice = NoticeChoice.Read(stored.Items.FirstOrDefault());
        var open = await hints.AllAsync(userId, ct, plan: plan);
        var owed = OwedMoney.Of(cards.Cards(), cards.Rows(today, plan.To), later.Items(today), [], plan.Book, plan.Currency, today);
        var list = NoticeRules.Of(open.Items, owed, debits.Items, plan.Book, plan.Currency, today, ShortAccounts.End(plan), choice, RarePayments.Of(plan));
        var turn = NoticeRules.Turn(list, told.Items);

        await using (var tx = await SqlTx.BeginAsync(data.Write, ct))
        {
            // a switched-off kind is remembered too: switching it on tells what is new then, not everything there is. After a look with a gap the run does not count, so what was missing in it is not told a second time
            string[] keys = [.. list.Select(n => n.Key).Distinct(StringComparer.Ordinal), .. open.Incomplete ? Array.Empty<string>() : [NoticeRules.Run]];
            await tx.ExecAsync("insert into notices_told (user_id, key, seen_at) select $1, k, $3 from unnest($2::text[]) k on conflict (user_id, key) do update set seen_at = excluded.seen_at", ct, userId, keys, now);
            await tx.ExecAsync("delete from notices_told where user_id = $1 and seen_at < $2", ct, userId, now.AddDays(-KeepDays));
            await tx.CommitAsync(ct);
        }

        if (!open.Incomplete) foreach (var key in turn.Over) if (KindOf(key) is { } kind) await notifier.ResolveAsync(userId, "finance." + kind, NotificationKey(key), ct);
        var sent = 0;
        TextSet? words = null;
        // several of a sort at once are one notification: without names they would read the same
        foreach (var group in turn.New.Where(n => choice.Wants(n.Kind)).GroupBy(n => n.Group))
        {
            words ??= await texts.ForAsync(userId, ct);
            var (first, n) = (group.First(), group.Count());
            await notifier.SendAsync(userId, new NotificationDraft("finance." + first.Kind,
                n == 1 ? PersonTexts.Plain(words, "notice." + first.Group) : PersonTexts.Plain(words, "notice." + first.Group + "_n", ("n", n.ToString(System.Globalization.CultureInfo.InvariantCulture))),
                PersonTexts.Plain(words, "notice." + first.Group + "_sub"), n == 1 ? first.Link : Place(first), first.Group is "short" or "over" ? "danger" : first.Group is "debit" or "owed" or "owed_early" or "rare" or "rare_early" ? "info" : "warn", NotificationKey(first.Key)), ct);
            sent++;
        }
        return sent;
    }

    private static string NotificationKey(string key) => key.Length <= NotificationRules.MaxKey ? key : key[..NotificationRules.MaxKey];

    // the kind of what is over, from its key; a large debit is an event and is never over
    private static string? KindOf(string key) => key.Split(':')[0] switch { "short" => NoticeChoice.Short, "budget" => NoticeChoice.Budget, "owed" => NoticeChoice.Owed, "rare" => NoticeChoice.Rare, "contract" => NoticeChoice.Contract, "price" => NoticeChoice.Price, "bank" => NoticeChoice.Bank, _ => null };

    // where several of a sort are seen together
    private static string Place(Notice n) => n.Kind switch
    {
        NoticeChoice.Short => "/accounts", NoticeChoice.Debit => "/bookings", NoticeChoice.Budget => "/budgets", NoticeChoice.Contract or NoticeChoice.Price or NoticeChoice.Rare => "/contracts", _ => n.Link,
    };
}
