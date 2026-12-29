using Base.Core;
using Base.Data;
using Base.Service;
using Finance.Accounts;
using Finance.Balances;
using Finance.Shares;

namespace Finance.Services;

public sealed record ChoiceCategory(Guid Id, Guid? ParentId, string Name, int? Color, string? Icon, bool Archived);
public sealed record ChoiceName(Guid Id, string Name, string? Extra = null, string? Currency = null)
{
    /// <summary>Of an account: its bank and its kind, for the sign it is shown with.</summary>
    public string? Bank { get; init; }
    public string? Kind { get; init; }
    /// <summary>Of an account: the last four digits of its number, and what stands on it (the figure the accounts page shows), for the second line and the end of its row.</summary>
    public string? Digits { get; init; }
    public decimal? Balance { get; init; }
    public string? BalanceCurrency { get; init; }
    /// <summary>Of a contract: its category, for the same reason.</summary>
    public Guid? Category { get; init; }
}

/// <summary>
/// The accounts of the person as every choice of accounts draws them (<c>Picks.Accounts</c>): two statements in a batch of the caller's, the accounts and the latest balances. <see cref="ChoiceName.Extra"/> says how one is
/// booked on and ends on <c>:hidden</c> for one that is not in use.
/// </summary>
internal static class AccountChoices
{
    public sealed class Read(SqlBatch.Rows<ChoiceName> accounts, SqlBatch.Rows<Balance> balances)
    {
        public List<ChoiceName> Items
        {
            get
            {
                var by = balances.Items.ToLookup(b => b.AccountId);
                return [.. accounts.Items.Select(a => CurrentBalance.Choose(by[a.Id], a.Currency!).Headline is { } h ? a with { Balance = h.Amount, BalanceCurrency = h.Currency } : a)];
            }
        }
    }

    /// <param name="only">A condition on <c>accounts</c> of this code's own, never a text of a person.</param>
    public static Read Add(SqlBatch batch, Guid userId, int most = 300, string only = "true") => new(
        // accounts that share a name (three "Extra-Konto" of one bank) carry their last digits, so a field that shows names alone can tell them apart
        batch.Add(
            $"select id, name || case when iban_last4 is not null and count(*) over (partition by lower(name)) > 1 then ' …' || iban_last4 else '' end, case when {AccountStore.ByHand} then 'manual' else source end, is_active, currency, institution, kind, iban_last4 from accounts where user_id = $1 and ({only}) order by id limit $2",
            r => new ChoiceName(r.GetGuid(0), r.GetString(1), r.GetString(2) + (r.GetBoolean(3) ? "" : ":hidden"), r.GetString(4)) { Bank = r.IsDBNull(5) ? null : r.GetString(5), Kind = r.GetString(6), Digits = r.IsDBNull(7) ? null : r.GetString(7) }, userId, most),
        batch.Add($"select {BalanceStore.Columns} from balances b where b.user_id = $1 and (b.account_id, b.currency, b.as_of) in (select account_id, currency, max(as_of) from balances where user_id = $1 group by account_id, currency)", BalanceStore.Read, userId));
}

/// <summary>
/// What the pages of Buchungen offer to choose from: the categories (the tree the picker shows), the accounts, the collections and the contracts. Names only; the person's own, in the order a list shows them.
/// <see cref="Shared"/> holds the accounts somebody shared with the person (their names, for a page that says which account a booking is on), never offered as a target.
/// </summary>
public sealed record BookingChoices(IReadOnlyList<ChoiceCategory> Categories, IReadOnlyList<ChoiceName> Accounts, IReadOnlyList<ChoiceName> Collections, IReadOnlyList<ChoiceName> Contracts, IReadOnlyList<ChoiceName>? Shared = null)
{
    /// <summary>The categories the person chose last, newest first, at most six; none for a booking of somebody else's account.</summary>
    public IReadOnlyList<Guid> Recent { get; init; } = [];
}

/// <summary>
/// Which choices: <paramref name="Booking"/> names the booking the page is about. When it is on an account somebody shared with the person, the categories are the OWNER's, as far as the share lets the person see them
/// (<c>shared_categories</c>), not the person's own: a person who may change a shared account chooses among the categories of the booking they change.
/// </summary>
public sealed record ChoiceQuery(Guid? Booking = null);

/// <summary>
/// The choices of the filter, of the picker of a category and of the forms of a booking: names of what the person made, bounded, in ONE trip, and nothing else. It reads: it counts nothing, sums nothing and seeds nothing (a
/// seed is a write and belongs to a path that writes).
/// </summary>
[NoTool("only feeds the form of a page")]
public sealed class ReadBookingChoices : Service<ChoiceQuery, BookingChoices>
{
    private const int Most = 300;

    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read);

    protected override async ValueTask<Result<BookingChoices>> Run(Call<ChoiceQuery> c)
    {
        var batch = c.Sql.Batch();
        var cats = batch.Add("select id, parent_id, name, color, icon, archived_at is not null from categories where user_id = $1 order by sort, name, id limit $2",
            r => new ChoiceCategory(r.GetGuid(0), r.IsDBNull(1) ? null : r.GetGuid(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetInt16(3), r.IsDBNull(4) ? null : r.GetString(4), r.GetBoolean(5)), c.UserId, Most);
        var accounts = AccountChoices.Add(batch, c.UserId, Most);
        var collections = batch.Add(
            "select id, name from collections where user_id = $1 order by case status when 'active' then 0 when 'completed' then 1 else 2 end, coalesce(starts_on, created_at::date) desc, id limit $2",
            r => new ChoiceName(r.GetGuid(0), r.GetString(1)), c.UserId, Most);
        var contracts = batch.Add("select id, name, category_id from contracts where user_id = $1 order by lower(name), id limit $2", r => new ChoiceName(r.GetGuid(0), r.GetString(1)) { Category = r.IsDBNull(2) ? null : r.GetGuid(2) }, c.UserId, Most);
        var shared = batch.Add(
            $"select x.id, u.name || ' · ' || x.name, x.access || ':' || case when {Finance.Accounts.AccountStore.ByHand} then 'manual' else x.source end || case when x.is_active then '' else ':hidden' end, x.currency from shared_accounts x join users u on u.id = x.owner_id where x.person_id = $1 order by x.name, x.id limit $2",
            r => new ChoiceName(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3)), c.UserId, Most);
        var recent = batch.Add("select category_id from bookings where user_id = $1 and category_source = 'manual' and category_id is not null group by category_id order by max(updated_at) desc, category_id limit 6", r => r.GetGuid(0), c.UserId);
        // the owner's categories of the booking's shared account, only when the booking is not the person's own
        var guest = c.In.Booking is { } booking
            ? batch.Add(
                """
                select k.id, k.parent_id, k.name, k.color, k.icon, k.archived from shared_categories k
                where k.person_id = $1 and not exists (select 1 from bookings b where b.user_id = $1 and b.id = $2)
                  and k.owner_id = (select a.owner_id from shared_accounts a where a.person_id = $1 and a.id = (select s.account_id from shared_bookings s where s.person_id = $1 and s.id = $2))
                order by k.sort, k.name, k.id limit $3
                """, r => new ChoiceCategory(r.GetGuid(0), r.IsDBNull(1) ? null : r.GetGuid(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetInt16(3), r.IsDBNull(4) ? null : r.GetString(4), r.GetBoolean(5)), c.UserId, booking, Most)
            : null;
        await batch.RunAsync(c.Ct);
        return new BookingChoices(guest is { Items.Count: > 0 } ? guest.Items : cats.Items, accounts.Items, collections.Items, contracts.Items, shared.Items) { Recent = guest is { Items.Count: > 0 } ? [] : recent.Items };
    }
}
