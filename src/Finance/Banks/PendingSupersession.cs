namespace Finance.Banks;

/// <summary>A pending row as the pairing sees it. <see cref="Counterparty"/> is the normalised one (<c>counterparty_norm</c>).</summary>
public sealed record PendingCandidate(Guid Id, decimal Amount, string Currency, DateOnly Date, string? Counterparty, DateTimeOffset FirstSeenAt);

public sealed record BookedCandidate(Guid Id, decimal Amount, string Currency, DateOnly Date, string? Counterparty, DateTimeOffset FirstSeenAt);

/// <summary>
/// Which pending row a booking replaced (ARCHITECTURE 6.6), a pure decision without a database. Ported from FullWorth's <c>PendingSupersession</c>
/// with its tests: a bank keeps reporting a pending card payment after it booked, under another key, so the booking arrives as a new row beside it.
/// It decides whether a real payment disappears, so it must be checkable without a build-up, and in doubt a duplicate stays: an overlooked pending
/// row is a blemish, one removed wrongly is a missing payment. Everything has to hold:
/// <list type="bullet">
/// <item>the same amount to the cent, in the same currency;</item>
/// <item>the booking lies from one day before to ten days after the pending row's day (a bank's pending day and booking day differ by one across
/// midnight, and card payments are booked a few days late), never further;</item>
/// <item>the same counterparty: the first word of the normalised name, at least three letters; empty means "unclear" and never matches;</item>
/// <item>the booking was <b>not</b> first seen before the pending row: a booking that was there already cannot be the end of a pending row that came
/// later (yesterday's coffee and today's). The rows of one read are written page by page, so a few minutes count as the same moment.</item>
/// </list>
/// A booking replaces at most one pending row. The oldest pending row chooses first and takes the nearest booking, each with the id as the last
/// criterion, so two runs decide the same.
/// </summary>
public static class PendingSupersession
{
    private const int DaysBefore = 1, DaysAfter = 10, MinimumWordLength = 3;
    private static readonly TimeSpan SameRead = TimeSpan.FromMinutes(10);

    public static IReadOnlyList<(Guid PendingId, Guid BookedId)> Pair(IReadOnlyList<PendingCandidate> pending, IReadOnlyList<BookedCandidate> booked)
    {
        var claimed = new HashSet<Guid>();
        var pairs = new List<(Guid, Guid)>();
        foreach (var candidate in pending.OrderBy(x => x.Date).ThenBy(x => x.FirstSeenAt).ThenBy(x => x.Id))
        {
            var match = booked.Where(x => !claimed.Contains(x.Id) && Matches(candidate, x))
                .OrderBy(x => Math.Abs(x.Date.DayNumber - candidate.Date.DayNumber)).ThenBy(x => x.FirstSeenAt).ThenBy(x => x.Id).FirstOrDefault();
            if (match is null) continue;
            claimed.Add(match.Id);
            pairs.Add((candidate.Id, match.Id));
        }
        return pairs;
    }

    private static bool Matches(PendingCandidate pending, BookedCandidate booked)
    {
        if (pending.Amount != booked.Amount || !string.Equals(pending.Currency, booked.Currency, StringComparison.OrdinalIgnoreCase)) return false;
        var distance = booked.Date.DayNumber - pending.Date.DayNumber;
        if (distance < -DaysBefore || distance > DaysAfter || booked.FirstSeenAt < pending.FirstSeenAt - SameRead) return false;
        return FirstWord(pending.Counterparty) is { } word && string.Equals(word, FirstWord(booked.Counterparty), StringComparison.Ordinal);
    }

    private static string? FirstWord(string? normalised)
    {
        if (string.IsNullOrWhiteSpace(normalised)) return null;
        var word = normalised.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries)[0];
        return word.Length >= MinimumWordLength ? word : null;
    }
}
