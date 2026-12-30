using System.Security.Cryptography;
using Base.Data;
using Npgsql;

namespace Finance.Legal;

/// <summary>One person's row of <c>legal_texts</c>: what they entered, the public id and whether the page was saved once. A text that is null is the prepared one of <see cref="Lang"/>.</summary>
public sealed record LegalRow(Guid UserId, string Slug, string Lang, string Name, string Address, string Email, string? Privacy, string? Terms, bool Reviewed);

/// <summary>
/// The privacy text and the terms text of each person (<c>legal_texts</c>, one row per person, made at the first look). Every statement that reads or changes a person's row names the owner; the one read by the public id answers with that row alone.
/// What is in the row is published by design, so nothing is sealed.
/// </summary>
public sealed class LegalStore(NpgsqlDataSource db)
{
    private const string Columns = "user_id, slug, lang, name, address, email, privacy, terms, reviewed_at is not null";

    private static LegalRow Map(NpgsqlDataReader r) => new(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5), r.IsDBNull(6) ? null : r.GetString(6), r.IsDBNull(7) ? null : r.GetString(7), r.GetBoolean(8));

    /// <summary>The person's row; it is made with a random public id when it is not there yet (one statement, so a page that reads it stays at one trip).</summary>
    public async Task<LegalRow> GetAsync(Guid userId, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                var sql = $"with made as (insert into legal_texts (user_id, slug) values ($1, $2) on conflict do nothing returning {Columns}) select * from made union all select {Columns} from legal_texts where user_id = $1 limit 1";
                return (await db.FirstAsync(sql, Map, ct, userId, NewSlug()))!;
            }
            catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation && attempt < 3) { }     // a slug that is taken already: another one
        }
    }

    /// <summary>The person's row, or null while there is none: a read that never makes one (the setup's check runs on every page and must not write).</summary>
    public Task<LegalRow?> FindAsync(Guid userId, CancellationToken ct) =>
        db.FirstAsync($"select {Columns} from legal_texts where user_id = $1", Map, ct, userId);

    /// <summary>The row with this public id, or null.</summary>
    public Task<LegalRow?> BySlugAsync(string slug, CancellationToken ct) =>
        db.FirstAsync($"select {Columns} from legal_texts where slug = $1", Map, ct, slug);

    /// <summary>The public id of the only person of this installation, or null when there are none or several.</summary>
    public async Task<string?> SoleSlugAsync(CancellationToken ct)
    {
        var ids = await db.QueryAsync("select id from users order by id limit 2", r => r.GetGuid(0), ct);
        return ids.Count == 1 ? (await GetAsync(ids[0], ct)).Slug : null;
    }

    /// <summary>Saves the entries and the texts (null: the prepared one) and marks the page as looked at.</summary>
    public Task SaveAsync(Guid userId, string lang, string name, string address, string email, string? privacy, string? terms, CancellationToken ct) =>
        db.ExecAsync("update legal_texts set lang = $2, name = $3, address = $4, email = $5, privacy = $6, terms = $7, reviewed_at = coalesce(reviewed_at, now()), updated_at = now() where user_id = $1", ct, userId, lang, name, address, email, privacy, terms);

    /// <summary>Puts one text (<c>privacy</c> or <c>terms</c>) back to the prepared one.</summary>
    public Task ResetAsync(Guid userId, string kind, CancellationToken ct) =>
        db.ExecAsync(kind == LegalTemplates.Privacy ? "update legal_texts set privacy = null, updated_at = now() where user_id = $1" : "update legal_texts set terms = null, updated_at = now() where user_id = $1", ct, userId);

    /// <summary>20 characters of 0-9a-f from the system's random source: 80 bits, not derived from anything of the person.</summary>
    internal static string NewSlug() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(10));
}
