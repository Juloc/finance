namespace Finance.Bookings;

/// <summary>A refund (a positive booking) as scoring sees it.</summary>
public sealed record RefundFacts(Guid Id, DateOnly Day, decimal Amount, string Currency, string CounterpartyNorm, Guid? MerchantId, string Purpose);

/// <summary>An outgoing booking that a refund might belong to.</summary>
public sealed record OriginalFacts(Guid Id, DateOnly Day, decimal Amount, string Currency, string Counterparty, string CounterpartyNorm, Guid? MerchantId, Guid? CategoryId);

/// <summary>An original that may belong to a refund, and why: reasons are codes the page turns into words.</summary>
public sealed record RefundCandidate(Guid Id, DateOnly Day, string Counterparty, string Amount, string Currency, Guid? CategoryId, int Score, string Strength, IReadOnlyList<string> Reasons);

/// <summary>
/// How well an outgoing booking fits a refund (ARCHITECTURE 13.2, ported from FullWorth's <c>RefundCandidateScoring</c> with its tests): the exact amount (to
/// 0.01) 45, else a refund not larger than the original 15 (possibly partial); the same merchant, else the same normalised counterparty, 30; days apart at most
/// 7 gives 15, at most 30 gives 10, at most 90 gives 5; a refund word in the text 5. Under 20 it is not offered. <c>strong</c> from 75, <c>good</c> from 45, else
/// <c>possible</c>. The 50 points for the same purchase wait for Belege. It only suggests: the person links.
/// </summary>
public static class RefundScoring
{
    public const int Minimum = 20;
    private static readonly string[] Signals = ["REFUND", "ERSTATT", "RÜCKERSTATT", "RUECKERSTATT", "RETOURE", "RETURN"];

    public static IReadOnlyList<RefundCandidate> Rank(RefundFacts refund, IReadOnlyList<OriginalFacts> originals)
    {
        var text = refund.Purpose.ToUpperInvariant();
        var hasSignal = Signals.Any(text.Contains);
        var result = new List<RefundCandidate>();
        foreach (var o in originals)
        {
            var (score, reasons) = (0, new List<string>());
            if (Math.Abs(Math.Abs(o.Amount) - refund.Amount) <= 0.01m) { score += 45; reasons.Add("exact_amount"); }
            else if (refund.Amount <= Math.Abs(o.Amount)) { score += 15; reasons.Add("partial"); }
            var sameMerchant = refund.MerchantId is { } m && m == o.MerchantId || refund.MerchantId is null && o.MerchantId is null && refund.CounterpartyNorm.Length > 0 && refund.CounterpartyNorm == o.CounterpartyNorm;
            if (sameMerchant) { score += 30; reasons.Add("same_merchant"); }
            var days = Math.Abs(refund.Day.DayNumber - o.Day.DayNumber);
            var points = days switch { <= 7 => 15, <= 30 => 10, <= 90 => 5, _ => 0 };
            if (points > 0) { score += points; reasons.Add("days:" + days); }
            if (hasSignal) { score += 5; reasons.Add("refund_text"); }
            if (score < Minimum) continue;
            result.Add(new(o.Id, o.Day, o.Counterparty, MoneyJson.Text(o.Amount), o.Currency, o.CategoryId, Math.Min(100, score), score >= 75 ? "strong" : score >= 45 ? "good" : "possible", reasons));
        }
        return [.. result.OrderByDescending(c => c.Score).ThenByDescending(c => c.Day)];
    }
}
