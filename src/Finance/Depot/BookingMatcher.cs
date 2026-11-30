using System.Text.RegularExpressions;

namespace Finance.Depot;

public sealed record BookingCandidate(Guid Id, DateOnly Day, decimal Amount, string Currency, string Text);
public sealed record SecurityCandidate(Guid Id, string? Isin, string? Wkn);
public sealed record Proposal(Guid BookingId, Guid SecurityId, DateOnly Day, decimal Gross, string Currency, decimal? Quantity, bool Confident);

/// <summary>
/// Finds securities purchases in the bookings of the person's accounts (ARCHITECTURE 15.4, ported from FullWorth's <c>SecuritiesBookingMatcher</c>), pure. MT535 gives only today's holdings, so a purchase is
/// reconstructed from the booking that paid for it. A booking that is a debit and carries an ISIN (shape and check digit; a <c>?NN</c> field break inside it is joined first) or <c>WKN: xxxxxx</c> is a proposal;
/// the gross value is the booking's amount and the quantity the gross over the security's price on that day (null without a price: the proposal is valid and needs the quantity typed). The proposals of a
/// security are <b>confident together</b> when their quantity and their value are within 1 % of the holding's. Proposals are computed when asked and never stored; nothing happens by itself.
/// </summary>
public static class BookingMatcher
{
    public const decimal ConfidenceTolerance = 0.01m;
    private static readonly Regex Marker = new(@"\?\d{2}", RegexOptions.Compiled | RegexOptions.CultureInvariant), Spaces = new(@"\s+", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex IsinRegex = new(@"\b[A-Z]{2}[A-Z0-9]{9}[0-9]\b", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex WknRegex = new(@"\bWKN\b\s*[:\-]?\s*(?<value>[A-Z0-9]{6})\b", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static IReadOnlyList<Proposal> Match(IReadOnlyList<BookingCandidate> bookings, IReadOnlyList<SecurityCandidate> securities,
        Func<Guid, DateOnly, decimal?> priceOn, IReadOnlyDictionary<Guid, (decimal Quantity, decimal? CostPrice)> holdings)
    {
        var byIsin = securities.Where(s => s.Isin is not null).GroupBy(s => s.Isin!).ToDictionary(g => g.Key, g => g.First().Id);
        var byWkn = securities.Where(s => s.Wkn is not null).GroupBy(s => s.Wkn!).ToDictionary(g => g.Key, g => g.First().Id);
        var found = new List<(BookingCandidate Booking, Guid Security, decimal? Quantity)>();
        foreach (var b in bookings.Where(b => b.Amount < 0m))
        {
            if (Find(b.Text, byIsin, byWkn) is not { } security) continue;
            var gross = Math.Abs(b.Amount);
            found.Add((b, security, priceOn(security, b.Day) is { } price and > 0m ? gross / price : null));
        }
        var result = new List<Proposal>();
        foreach (var group in found.GroupBy(f => f.Security))
        {
            var items = group.ToList();
            var has = holdings.TryGetValue(group.Key, out var holding);
            var (q, p) = has ? (holding.Quantity, holding.CostPrice) : (0m, null);
            var allQuantities = items.All(i => i.Quantity is not null);
            var sumQuantity = allQuantities ? items.Sum(i => i.Quantity!.Value) : (decimal?)null;
            var sumGross = items.Sum(i => Math.Abs(i.Booking.Amount));
            var confident = has && q > 0m && p is not null && sumQuantity is not null
                && Math.Abs(sumQuantity.Value - q) <= ConfidenceTolerance * q && Math.Abs(sumGross - q * p.Value) <= ConfidenceTolerance * Math.Abs(q * p.Value);
            if (confident)
            {
                // the estimated pieces are exact only by chance, the holding's quantity is exact: scale to it and put the rest on the largest one, so the position does not drift with every accepted proposal
                var scaled = items.Select(i => Math.Round(i.Quantity!.Value * (q / sumQuantity!.Value), 8, MidpointRounding.AwayFromZero)).ToList();
                var largest = scaled.IndexOf(scaled.Max());
                scaled[largest] += q - scaled.Sum();
                for (var i = 0; i < items.Count; i++) result.Add(new(items[i].Booking.Id, group.Key, items[i].Booking.Day, Math.Abs(items[i].Booking.Amount), items[i].Booking.Currency, scaled[i], true));
            }
            else
                foreach (var (b, s, quantity) in items) result.Add(new(b.Id, s, b.Day, Math.Abs(b.Amount), b.Currency, quantity, false));
        }
        return [.. result.OrderBy(m => m.Day).ThenBy(m => m.BookingId)];
    }

    private static Guid? Find(string text, Dictionary<string, Guid> byIsin, Dictionary<string, Guid> byWkn)
    {
        var cleaned = Spaces.Replace(Marker.Replace(text ?? "", ""), " ").Trim();
        if (cleaned.Length == 0) return null;
        foreach (Match m in IsinRegex.Matches(cleaned.ToUpperInvariant()))
            if (Isin.IsValid(m.Value) && byIsin.TryGetValue(m.Value, out var id)) return id;
        return WknRegex.Match(cleaned) is { Success: true } wkn && byWkn.TryGetValue(wkn.Groups["value"].Value.ToUpperInvariant(), out var byWknId) ? byWknId : null;
    }
}
