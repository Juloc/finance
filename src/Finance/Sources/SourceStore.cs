using Base.Accounts;
using Base.Core;
using Base.Data;
using Npgsql;

namespace Finance.Sources;

/// <summary>What <c>source_dumps.kind</c> says an original is.</summary>
public static class SourceKinds
{
    public const string ImportFile = "import_file", EbTransactions = "eb_transactions", EbBalances = "eb_balances", FinTsStatement = "fints_statement";
}

/// <summary>A kept import file as the history page lists it: no body, only what a person reads.</summary>
public sealed record KeptFile(Guid Id, string Name, string Format, DateTimeOffset ReceivedAt, int Size, int RunsApplied);

/// <summary>One kept answer of a bank, opened: what a replay feeds through the row pipeline again.</summary>
public sealed record KeptAnswer(Guid Id, string Kind, DateTimeOffset ReceivedAt, string Body);

/// <summary>
/// The one keeper of originals (ARCHITECTURE 1.3: sealed like <c>bank_raw_reports</c>, <see cref="RowSecret"/>): an import file as it was uploaded and every answer of a bank as it arrived, once per content and
/// scope (<see cref="ContentMac"/>), until the person deletes it or the account or the person goes. A body is never logged and never shown; it is opened only to be read again by the reader of its kind.
/// </summary>
public sealed class SourceStore(NpgsqlDataSource db, SecretBox box, ContentMac mac, TimeProvider time)
{
    /// <summary>
    /// Keeps <paramref name="body"/> (an import file is given as Base64) and gives the id of the row: the one that was there when the same content was kept before in the same scope (the bank account, or none).
    /// </summary>
    public async Task<Guid> KeepAsync(Guid userId, string kind, string format, string name, string body, Guid? accountId, Guid? connectionId, Guid? bankAccountId, CancellationToken ct)
    {
        var (id, hash) = (Ids.New(), mac.Of(body));
        var scope = bankAccountId ?? Guid.Empty;
        await db.ExecAsync(
            """
            insert into source_dumps (id, user_id, kind, account_id, connection_id, bank_account_id, scope, format, name, received_at, body, body_mac, size)
            values ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13) on conflict (user_id, kind, scope, body_mac) do nothing
            """, ct, id, userId, kind, accountId, connectionId, bankAccountId, scope, format, name, time.GetUtcNow(), box.Seal("source_dumps", "body", id, body), hash, body.Length);
        return await db.ScalarAsync<Guid>("select id from source_dumps where user_id = $1 and kind = $2 and scope = $3 and body_mac = $4", ct, userId, kind, scope, hash);
    }

    /// <summary>The body of a kept original, opened; null when it is not the person's or does not open (the key changed).</summary>
    public async Task<string?> OpenAsync(Guid userId, Guid id, CancellationToken ct)
    {
        var rows = await db.QueryAsync("select body from source_dumps where user_id = $1 and id = $2", r => r.GetFieldValue<byte[]>(0), ct, userId, id);
        return rows.Count == 0 ? null : box.Open("source_dumps", "body", id, rows[0]);
    }

    /// <summary>The name of a kept import file, for a new dry run; null when it is not the person's.</summary>
    public async Task<string?> FileNameAsync(Guid userId, Guid id, CancellationToken ct)
    {
        var rows = await db.QueryAsync("select name from source_dumps where user_id = $1 and id = $2 and kind = 'import_file'", r => r.GetString(0), ct, userId, id);
        return rows.Count == 0 ? null : rows[0];
    }

    /// <summary>The kept original an import run was planned from (null for a run from before files were kept, or one whose file the person deleted).</summary>
    public async Task<Guid?> SourceOfRunAsync(Guid userId, Guid runId, CancellationToken ct) =>
        (await db.QueryAsync("select source_id from import_runs where user_id = $1 and id = $2 and source_id is not null", r => r.GetGuid(0), ct, userId, runId)) is { Count: > 0 } found ? found[0] : null;

    /// <summary>The kept import files, newest first, with how many runs of them are applied.</summary>
    public Task<List<KeptFile>> FilesAsync(Guid userId, CancellationToken ct) =>
        db.QueryAsync(
            """
            select d.id, d.name, d.format, d.received_at, d.size, (select count(*) from import_runs r where r.user_id = d.user_id and r.source_id = d.id and r.state = 'applied')
            from source_dumps d where d.user_id = $1 and d.kind = 'import_file' order by d.received_at desc, d.id limit 100
            """, r => new KeptFile(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetFieldValue<DateTimeOffset>(3), r.GetInt32(4), (int)r.GetInt64(5)), ct, userId);

    /// <summary>The answers kept for one bank account, oldest first (the order they arrived in), opened; one that does not open is left out.</summary>
    public async Task<List<KeptAnswer>> AnswersAsync(Guid userId, Guid bankAccountId, string[] kinds, CancellationToken ct)
    {
        var rows = await db.QueryAsync("select id, kind, received_at, body from source_dumps where user_id = $1 and bank_account_id = $2 and kind = any($3) order by received_at, id",
            r => (Id: r.GetGuid(0), Kind: r.GetString(1), At: r.GetFieldValue<DateTimeOffset>(2), Body: r.GetFieldValue<byte[]>(3)), ct, userId, bankAccountId, kinds);
        return [.. rows.Select(r => (r.Id, r.Kind, r.At, Body: box.Open("source_dumps", "body", r.Id, r.Body))).Where(r => r.Body is not null).Select(r => new KeptAnswer(r.Id, r.Kind, r.At, r.Body!))];
    }

    /// <summary>How many answers are kept for a bank account (what the page says before a replay).</summary>
    public async Task<int> CountAnswersAsync(Guid userId, Guid bankAccountId, CancellationToken ct) =>
        (int)await db.ScalarAsync<long>("select count(*) from source_dumps where user_id = $1 and bank_account_id = $2", ct, userId, bankAccountId);
}
