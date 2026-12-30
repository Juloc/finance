using Base.Core;
using Base.Data;
using Finance.Accounts;
using Npgsql;

namespace Finance.Hints;

/// <summary>
/// What a person did with a hint (ARCHITECTURE 16.4): the dismissals (a key and the day it stops being hidden, at most <see cref="MaxDismissals"/> per person), and the answers, which stand until they are taken back.
/// Both are written under the person's lock.
/// </summary>
public sealed class HintStore(NpgsqlDataSource db, TimeProvider time)
{
    public const int MaxDismissals = 500, HiddenDays = 30;

    /// <summary>The answers "Erledigt" and "Ignorieren"; <see cref="Hidden"/> is what a dismissal of some days reads as beside them.</summary>
    public const string Done = "done", Ignored = "ignored", Hidden = "hidden";
    public static readonly string[] Answers = [Done, Ignored];

    /// <summary>At most this many answers per person: the oldest goes when there is one more. An answered reason is long over by then (a deadline of years ago).</summary>
    public const int MaxAnswers = 2000;

    private const string AnswersSql =
        """
        select key, answer, answered_at from hint_answers where user_id = $1
        union all
        select key, 'hidden', null from hint_dismissals d where user_id = $1 and until > $2 and not exists (select 1 from hint_answers a where a.user_id = $1 and a.key = d.key)
        """;

    /// <summary>What the person answered, by the key of the hint.</summary>
    public sealed class Answered(Func<IReadOnlyList<(string Key, string Answer, DateTimeOffset? At)>> rows)
    {
        /// <summary>The keys the person answered "done" or "ignored" (a hidden one is not answered).</summary>
        public IReadOnlySet<string> Keys() => rows().Where(r => r.Answer != Hidden).Select(r => r.Key).ToHashSet(StringComparer.Ordinal);

        /// <summary>The hints with the answer of each (none: still open).</summary>
        public IEnumerable<Hint> Apply(IEnumerable<Hint> hints)
        {
            var by = rows().ToDictionary(r => r.Key, StringComparer.Ordinal);
            return hints.Select(h => by.TryGetValue(h.Key, out var a) ? h with { Answer = a.Answer, AnsweredAt = a.At } : h);
        }
    }

    private static (string, string, DateTimeOffset?) Read(NpgsqlDataReader r) => (r.GetString(0), r.GetString(1), r.IsDBNull(2) ? null : r.Time(2));

    /// <summary>The answers as a statement of a batch of the caller's (call <see cref="Answered.Apply"/> after it ran).</summary>
    public static Answered AddAnswers(SqlBatch batch, Guid userId, DateOnly today)
    {
        var rows = batch.Add(AnswersSql, Read, userId, today);
        return new(() => rows.Items);
    }

    public async Task<Answered> AnsweredAsync(Guid userId, DateOnly today, CancellationToken ct)
    {
        var rows = await db.QueryAsync(AnswersSql, Read, ct, userId, today);
        return new(() => rows);
    }

    /// <summary>The job `hints` (ARCHITECTURE 16.5): the dismissals whose day has passed, and the ways back of merges that are too old (16.16), for everybody, and nothing else.</summary>
    public async Task<int> PurgeAsync(CancellationToken ct) =>
        await db.ExecAsync("delete from hint_dismissals where until <= $1", ct, DateOnly.FromDateTime(time.GetLocalNow().DateTime))
        + await db.ExecAsync("delete from merges where created_at < $1", ct, time.GetUtcNow().AddDays(-Finance.Merges.MergeStore.KeptDays));
}
