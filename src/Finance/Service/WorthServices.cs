using Finance.Accounts;
using Finance.Categories;
using Base.Core;
using Base.Service;
using Finance.Bookings;
using Finance.Rates;
using Finance.Worth;

namespace Finance.Services;

/// <summary>One booking as the page shows it: who was paid, the day, what it cost in the report currency and its category, and what helps to remember it.</summary>
public sealed record WorthItem(Guid Id, DateOnly Day, string Payee, decimal Amount, string Currency, string? Category, string? Icon, int Color)
{
    /// <summary>The answer; null: it waits.</summary>
    public string? Rating { get; init; }

    /// <summary>The account as it is named alone (with its bank where the name does not say which); null when the person has only one.</summary>
    public string? Account { get; init; }

    /// <summary>The account's bank and kind, for its sign before the name.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public AccountFace? Face { get; init; }

    public string Note { get; init; } = "";

    /// <summary>The first of its collections.</summary>
    public string? Collection { get; init; }
}

/// <summary>What the bookings with one answer cost, and how many they are.</summary>
public sealed record WorthSum(decimal Amount, int Count);

/// <summary>
/// "Hat es sich gelohnt?": the bookings that wait (newest first, at most <see cref="WorthRules.Most"/> of <see cref="Open"/>), the answered ones (of the year so far, and of the last <see cref="WorthRules.Days"/> days), and the sums of
/// this year's answers. All amounts in <see cref="Currency"/>; an answered booking of another currency is converted at its day's rate and left out without one.
/// </summary>
public sealed record WorthView(IReadOnlyList<WorthItem> Waiting, int Open, IReadOnlyList<WorthItem> Answered, int Year, string Currency, WorthSum Yes, WorthSum So, WorthSum No)
{
    /// <summary>The day the answer is of.</summary>
    public DateOnly Today { get; init; }
}

/// <summary>An answer of a person about one booking: <c>yes</c>, <c>so</c>, <c>no</c>, or null to take it away.</summary>
public sealed record WorthAnswer(Guid Id, string? Rating);

/// <summary>What the booking had before the answer: what "Rückgängig" sends back.</summary>
public sealed record WorthDone(string? Before);

/// <summary>
/// The bookings that are asked about and the answered ones, of the person's own bookings only. Nothing is stored here: what a booking cost is what the sums count of it (split lines, refunds).
/// </summary>
[Tool]
public sealed class ReadWorth(ReportCurrency report, RateStore rates, TimeProvider time) : Service<None, WorthView>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read) { ForeignText = true };

    private sealed record Row(Guid Id, string? Rating, string Payee, Guid Account, string Note, string? Collection, WorthBooking Booking);

    protected override async ValueTask<Result<WorthView>> Run(Call<None> c)
    {
        var today = DateOnly.FromDateTime(time.GetLocalNow().DateTime);
        var january = new DateOnly(today.Year, 1, 1);
        var since = today.AddDays(-WorthRules.Days);
        var answeredFrom = since < january ? since : january;
        var currency = await report.ResolveAsync(c.UserId, null, c.Ct);
        // the bookings that can wait and the answered ones
        const string answers = "bookings b left join booking_ratings w on w.user_id = $1 and w.booking_id = b.id";
        const string wanted = """
            b.user_id = $1 and b.amount < 0 and b.status = 'booked'
              and ((w.booking_id is null and b.day between $2 and $4) or (w.booking_id is not null and b.day between $3 and $4))
            """;
        var batch = c.Sql.Batch();
        var rows = batch.Add(
            $"""
             select b.id, w.rating, coalesce(m.name, ''), b.counterparty, b.purpose, b.status, b.amount, b.currency, b.day, b.contract_id is not null, b.is_transfer or b.transfer_id is not null,
                    b.is_ignored, b.refund_of_id is not null, b.category_id, a.in_spending,
                    coalesce((select sum(k.amount) from bookings r join counted_rows k on k.user_id = $1 and k.booking_id = r.id where r.user_id = $1 and r.refund_of_id = b.id and r.currency = b.currency and r.status = 'booked'), 0),
                    b.account_id, b.note,
                    (select c.name from booking_collections m join collections c on c.user_id = $1 and c.id = m.collection_id where m.user_id = $1 and m.booking_id = b.id order by c.name limit 1)
             from {answers}
               join accounts a on a.user_id = $1 and a.id = b.account_id
               left join merchants m on m.user_id = $1 and m.id = b.merchant_id
             where {wanted}
             order by b.day desc, b.id desc
             """,
            r => (Id: r.GetGuid(0), Rating: r.IsDBNull(1) ? null : r.GetString(1), Merchant: r.GetString(2), Counterparty: r.GetString(3), Purpose: r.GetString(4), Status: r.GetString(5), Amount: r.GetDecimal(6), Currency: r.GetString(7),
                Day: r.IsDBNull(8) ? (DateOnly?)null : r.GetFieldValue<DateOnly>(8), Contract: r.GetBoolean(9), Transfer: r.GetBoolean(10), Ignored: r.GetBoolean(11), Refund: r.GetBoolean(12),
                Category: r.IsDBNull(13) ? (Guid?)null : r.GetGuid(13), InSpending: r.GetBoolean(14), Refunded: r.GetDecimal(15),
                Account: r.GetGuid(16), Note: r.IsDBNull(17) ? "" : r.GetString(17), Collection: r.IsDBNull(18) ? null : r.GetString(18)),
            c.UserId, since, answeredFrom, today);
        var lines = batch.Add($"select l.booking_id, l.category_id, l.amount from booking_lines l where l.user_id = $1 and l.booking_id in (select b.id from {answers} where {wanted})",
            r => (Booking: r.GetGuid(0), Part: new WorthPart(r.IsDBNull(1) ? null : r.GetGuid(1), Math.Abs(r.GetDecimal(2)))), c.UserId, since, answeredFrom, today);
        var accounts = batch.Add($"select {AccountStore.Columns} from accounts where user_id = $1", AccountStore.Read, c.UserId);
        var categories = batch.Add("select id, parent_id, key, name, color, icon from categories where user_id = $1",
            r => (Id: r.GetGuid(0), ParentId: r.IsDBNull(1) ? (Guid?)null : r.GetGuid(1), Key: r.IsDBNull(2) ? null : r.GetString(2), Name: r.GetString(3), Color: r.IsDBNull(4) ? (int?)null : r.GetInt16(4), Icon: r.IsDBNull(5) ? null : r.GetString(5)),
            c.UserId);
        await batch.RunAsync(c.Ct);

        var never = WorthRules.Never([.. categories.Items.Select(x => new WorthCategory(x.Id, x.ParentId, CategoryDefaults.KeyOf(x.Key, x.Name)))]);
        var byId = categories.Items.ToDictionary(x => x.Id);
        (string? Name, string? Icon, int Color) Named(Guid? id)
        {
            if (id is not { } g || !byId.TryGetValue(g, out var x)) return (null, null, 0);
            var parent = x.ParentId is { } p && byId.TryGetValue(p, out var up) ? up : default;
            return (x.Name, x.Icon ?? parent.Icon, x.Color ?? parent.Color ?? 0);
        }

        var split = lines.Items.ToLookup(x => x.Booking, x => x.Part);
        var all = rows.Items.Select(x => new Row(x.Id, x.Rating,
            x.Merchant.Length > 0 ? x.Merchant : x.Counterparty.Length > 0 ? CounterpartyName.Shown(null, x.Counterparty) : Banks.EnableBanking.TransactionPurpose.Readable(x.Purpose),
            x.Account, x.Note, x.Collection,
            new WorthBooking(x.Status, x.Amount, x.Currency, x.Day, x.Contract, x.Transfer, x.Ignored, x.Refund, x.Refunded, x.InSpending,
                split[x.Id].Any() ? [.. split[x.Id]] : [new WorthPart(x.Category, Math.Abs(x.Amount))]))).ToList();

        var alone = AccountStore.Alone(accounts.Items);
        var named = accounts.Items.Count > 1 ? accounts.Items.ToDictionary(x => x.Id, alone) : [];
        WorthItem Item(Row x, decimal amount)
        {
            var category = Named(WorthRules.Category(x.Booking, never));
            return new WorthItem(x.Id, x.Booking.Day!.Value, x.Payee, amount, currency, category.Name, category.Icon, category.Color)
            { Rating = x.Rating, Account = named.GetValueOrDefault(x.Account),
              Face = named.TryGetValue(x.Account, out var shown) && accounts.Items.FirstOrDefault(a => a.Id == x.Account) is { } own ? new AccountFace(shown, own.Institution.Trim(), own.Kind, null) : null, Note = x.Note.Trim(), Collection = x.Collection };
        }

        var waiting = all.Where(x => x.Rating is null && WorthRules.Waits(x.Booking, never, currency, today)).ToList();
        var rated = all.Where(x => x.Rating is not null && WorthRules.Counts(x.Booking, never)).ToList();
        var book = await rates.LoadAsync(c.Sql, rated.Select(x => x.Booking.Currency).Append(currency), answeredFrom, today, c.Ct);
        var answered = new List<WorthItem>(rated.Count);
        foreach (var x in rated)
            if (book.Convert(WorthRules.Cost(x.Booking, never), x.Booking.Currency, currency, x.Booking.Day!.Value).Value is { } value)
                answered.Add(Item(x, value.Rounded));
        WorthSum Of(string rating)
        {
            var with = answered.Where(x => x.Rating == rating && x.Day.Year == today.Year).ToList();
            return new(with.Sum(x => x.Amount), with.Count);
        }
        return new WorthView([.. waiting.Take(WorthRules.Most).Select(x => Item(x, WorthRules.Cost(x.Booking, never)))], waiting.Count, answered, today.Year, currency,
            Of(WorthRules.Yes), Of(WorthRules.So), Of(WorthRules.No)) { Today = today };
    }
}

/// <summary>
/// The person's answer to "was it worth it?" for one booking of their own that is money out, asked about or not: set, changed or taken away (no rating). It gives back what was there before, so it can be undone. The booking is not changed.
/// A booking of another person, also of a shared account, is "not found".
/// </summary>
[Tool]
public sealed class RateBooking(TimeProvider time) : Service<WorthAnswer, WorthDone>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override Error? Validate(WorthAnswer input)
    {
        var v = new Validator();
        if (input.Rating is not null) v.OneOf("rating", input.Rating, WorthRules.Ratings);
        return v.Error;
    }

    protected override async ValueTask<Result<WorthDone>> Run(Call<WorthAnswer> c)
    {
        var db = new Finance.Logic.TxDb(c.Tx);
        // the booking is held, so two presses at once cannot read the same "before"
        var booking = await db.QueryAsync("select amount from bookings where user_id = $1 and id = $2 for update", r => r.GetDecimal(0), c.Ct, c.UserId, c.In.Id);
        if (booking.Count == 0) return Error.NotFound();
        if (booking[0] >= 0) return Error.Invalid("worth.not_out", "Only money that went out can be answered.");
        var before = (await db.QueryAsync("select rating from booking_ratings where user_id = $1 and booking_id = $2", r => r.GetString(0), c.Ct, c.UserId, c.In.Id)).FirstOrDefault();
        if (c.In.Rating is null)
            await db.ExecAsync("delete from booking_ratings where user_id = $1 and booking_id = $2", c.Ct, c.UserId, c.In.Id);
        else
            await db.ExecAsync(
                "insert into booking_ratings (user_id, booking_id, rating, created_at, updated_at) values ($1, $2, $3, $4, $4) on conflict (user_id, booking_id) do update set rating = excluded.rating, updated_at = excluded.updated_at",
                c.Ct, c.UserId, c.In.Id, c.In.Rating, time.GetUtcNow());
        return new WorthDone(before);
    }
}
