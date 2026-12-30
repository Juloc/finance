using Finance.Bookings;

namespace Finance.Merges;

/// <summary>A contract as the question "may it go?" reads it: <see cref="Entered"/> is what the database can tell, the name and the category need the other one.</summary>
public sealed record MergeContract(Guid Id, Guid AccountId, string Same, string ProviderKey, string Name, string MatchText, Guid? CategoryId, bool Entered);

/// <summary>
/// The one rule for a contract that two accounts both have (ARCHITECTURE 16.16): it may only go when it holds nothing a person can enter. Whether the app found it says nothing about that: editing a found contract leaves it "found".
/// </summary>
public static class ContractContent
{
    /// <summary>
    /// Every column a person can enter and every table that hangs on a contract. A column counts when it is not what "Anlegen" of a proposal leaves; <c>updated_at</c> catches what has no such value (the pay day, the text it is
    /// found by). A link of a booking does not count: it moves with the booking.
    /// </summary>
    public const string Sql =
        """
        select c.id, c.account_id, concat_ws('|', c.provider_key, c.currency, c.direction, c.cycle, c.interval, c.amount), c.provider_key, c.name, c.match_text, c.category_id,
          not c.auto_detected or c.updated_at <> c.created_at or c.note <> '' or c.customer_number <> '' or c.contact <> '' or c.cancel_state <> 'none' or c.cancel_sent_on is not null or c.cancel_confirmed_on is not null
          or c.notice_value is not null or c.min_term_ends_on is not null or c.auto_renews or c.renew_months is not null or c.ends_on is not null or not c.is_active or not c.counts_as_fixed_cost
          or exists (select 1 from contract_changes x where x.user_id = $1 and x.contract_id = c.id)
          or exists (select 1 from contract_changes_ahead x where x.user_id = $1 and x.contract_id = c.id)
          or exists (select 1 from contract_aliases x where x.user_id = $1 and x.contract_id = c.id)
          or exists (select 1 from contract_price_changes x where x.user_id = $1 and x.contract_id = c.id)
          or exists (select 1 from contract_merges x where x.user_id = $1 and x.contract_id = c.id)
          or exists (select 1 from asset_contracts x where x.user_id = $1 and x.contract_id = c.id)
          or exists (select 1 from planned_payments x where x.user_id = $1 and x.contract_id = c.id)
          or exists (select 1 from loans x where x.user_id = $1 and x.contract_id = c.id)
          or exists (select 1 from transfer_plans x where x.user_id = $1 and x.income_contract_id = c.id)
          or exists (select 1 from hint_answers x where x.user_id = $1 and (strpos(x.key, replace(c.id::text, '-', '')) > 0 or strpos(x.key, c.id::text) > 0))
        from contracts c where c.user_id = $1 and c.account_id in ($2, $3) order by c.id
        """;

    private static bool Named(MergeContract c) =>
        c.MatchText.Length == 0 ? Counterparty.ProviderKey(c.Name) != c.ProviderKey
            : !string.Equals(c.Name, c.MatchText, StringComparison.CurrentCultureIgnoreCase) && !string.Equals(c.Name, CounterpartyName.Display(c.MatchText), StringComparison.CurrentCultureIgnoreCase);

    /// <summary>Whether <paramref name="c"/> holds something <paramref name="other"/> would not keep: an entry, a name of its own, or a category the other has not.</summary>
    public static bool Holds(MergeContract c, MergeContract other) => c.Entered || Named(c) || c.CategoryId is not null && c.CategoryId != other.CategoryId;

    /// <summary>The contracts that go and the one each gives its bookings to: the one that holds something stays, of two bare ones the bank's; two that both hold something both stay.</summary>
    public static IReadOnlyList<(Guid Goes, Guid Stays)> Joined(IReadOnlyList<MergeContract> all, Guid file, Guid bank)
    {
        var found = new List<(Guid Goes, Guid Stays)>();
        var free = all.Where(c => c.AccountId == bank).ToList();
        foreach (var f in all.Where(c => c.AccountId == file))
        {
            var at = free.FindIndex(b => b.Same == f.Same && !(Holds(f, b) && Holds(b, f)));
            if (at < 0) continue;
            var b = free[at];
            found.Add(Holds(f, b) ? (b.Id, f.Id) : (f.Id, b.Id));
            free.RemoveAt(at);
        }
        return found;
    }
}
