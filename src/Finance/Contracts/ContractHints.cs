using System.Globalization;
using Finance.Hints;

namespace Finance.Contracts;

/// <summary>
/// The hints about contracts (ARCHITECTURE 14.12, 16.4), pure: a deadline to cancel by, a payment that is missing, a price that changed, a contract that was found. <b>The key names the reason</b>: the day of the deadline, the
/// newest payment that was missed (payments that stopped: the first day of the gap), the price change (one row per new amount), the size of the proposal, the two contracts that are probably one. So an answered hint stays away while its reason is the same, and the next term, the next missed payment or another amount is a new hint.
/// </summary>
public static class ContractHints
{
    public const string ProposalPrefix = "proposal:";

    public static IEnumerable<Hint> Of(IEnumerable<ContractRow> contracts, IEnumerable<PriceChangeRow> changes, DateOnly today)
    {
        var all = contracts as IReadOnlyList<ContractRow> ?? [.. contracts];
        // of a contract that gets nothing any more only that is said, of one that is over nothing at all
        var quiet = all.Where(c => c.Ended || c.StoppedSince is not null && !c.InQuestion).Select(c => c.Id).ToHashSet();
        foreach (var pair in ContractRenames.Pairs(all))
            yield return new(pair.Key, HintRules.Deadline, "hint.contract.renamed", HintRules.Args(("old", pair.Old.Name), ("new", pair.New.Name)), $"/contracts/{pair.New.Id}");
        foreach (var c in all)
        {
            if (c.Ended) continue;
            if (!quiet.Contains(c.Id) && c.CancelBy is { } by && HintRules.DeadlineSoon(by, today) && c.CancelState is "none" or "planned")
                yield return new($"contract:{c.Id:N}:{by:yyyy-MM-dd}:deadline", HintRules.Deadline, "hint.contract.deadline", HintRules.Args(("name", c.Name), ("day", by.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))), $"/contracts/{c.Id}");
            // a late payment is named by the newest day missed; payments that stopped are a reason of their own for the whole gap, named by its first day: "Kommt noch" about a late one does not answer it
            if (c.InQuestion) continue;      // the question whether two are one says it
            if (c.StoppedSince is { } since)
                yield return new($"contract:{c.Id:N}:{since:yyyy-MM-dd}:stopped", HintRules.Deadline, "hint.contract.stopped", HintRules.Args(("name", c.Name)), $"/contracts/{c.Id}");
            else if (c.MissingLast is { } missed)
                yield return new($"contract:{c.Id:N}:{missed:yyyy-MM-dd}:missing", HintRules.Deadline, "hint.contract.missing", HintRules.Args(("name", c.Name)), $"/contracts/{c.Id}");
        }
        foreach (var p in changes.Where(p => !quiet.Contains(p.ContractId)))
            yield return new(PriceKey(p.Id), HintRules.Deadline, p.Percent < 0 ? "hint.contract.price_down" : "hint.contract.price",
                HintRules.Args(("name", p.ContractName), ("percent", decimal.Round(Math.Abs(p.Percent), 1).ToString("0.#", CultureInfo.InvariantCulture))), $"/contracts/{p.ContractId}");
    }

    public static string PriceKey(Guid change) => $"price:{change:N}";

    /// <summary>A contract that was found and is waiting for an answer. Its key holds what finds it again, the provider last because its text may hold any character.</summary>
    public static Hint Of(ProposalDto p) => new($"{ProposalPrefix}{p.Currency}:{p.Direction}:{p.Cycle}:{p.Interval.ToString(CultureInfo.InvariantCulture)}:{p.Amount}:{p.ProviderKey}", HintRules.Data, "hint.contract.new",
        HintRules.Args(("name", p.Name)), "/contracts/proposal/view?" + string.Join('&', new[] { ("providerKey", p.ProviderKey), ("currency", p.Currency), ("direction", p.Direction), ("cycle", p.Cycle),
            ("interval", p.Interval.ToString(CultureInfo.InvariantCulture)), ("amount", p.Amount) }.Select(f => f.Item1 + "=" + Uri.EscapeDataString(f.Item2))));

    /// <summary>
    /// Whether "Erledigt" and "Ignorieren" fit a hint: only where the key names the reason, which are the hints about contracts. The others ("the bank wants you", "an old balance") name the thing and come back for a new
    /// reason under the same key, so an answer that stands for good would hide the next one too: they can only be hidden for some days.
    /// </summary>
    public static bool Answerable(string key) =>
        key.StartsWith(ProposalPrefix, StringComparison.Ordinal) ? Proposal(key) is not null : key.StartsWith("contract:", StringComparison.Ordinal) || key.StartsWith("price:", StringComparison.Ordinal) || key.StartsWith("rename:", StringComparison.Ordinal);

    /// <summary>The proposal a key names, or null when it is the key of another hint or no key of a proposal at all.</summary>
    public static ProposalRequest? Proposal(string key)
    {
        if (!key.StartsWith(ProposalPrefix, StringComparison.Ordinal)) return null;
        var parts = key[ProposalPrefix.Length..].Split(':', 6);
        return parts.Length == 6 && int.TryParse(parts[3], NumberStyles.None, CultureInfo.InvariantCulture, out var interval) && ImportNumber.TryParse(parts[4], ImportNumber.ThreeDigitTail.Decimal, out var amount)
            ? new(parts[5], parts[0], parts[1], parts[2], interval, amount) : null;
    }
}
