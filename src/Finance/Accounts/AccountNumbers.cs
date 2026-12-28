using System.Text.RegularExpressions;
using Base.Accounts;
using Base.Core;
using Finance.Logic;
using Npgsql;

namespace Finance.Accounts;

/// <summary>The whole IBAN and the BIC of an account as its owner sees them: whether they are kept at all, and what is known of them so far.</summary>
public sealed record AccountNumber(bool Keep, string? Iban, string? Bic)
{
    public static readonly AccountNumber None = new(false, null, null);

    /// <summary>The IBAN in groups of four, as it is printed on a card.</summary>
    public static string Grouped(string iban) => string.Join(' ', iban.Chunk(4).Select(x => new string(x)));
}

/// <summary>
/// The whole IBAN and the BIC, kept only for an account whose owner asked for it (<c>accounts.keep_iban</c>, migration 078), to be copied. The IBAN is sealed for its row and is opened only for the page of the
/// account: it is in no list, no tool, no share, no export and no log. Turning it off deletes both.
/// </summary>
public static partial class AccountNumbers
{
    public const string WrongIban = "account.iban_wrong", OtherIban = "account.iban_other", WrongBic = "account.bic_wrong";

    /// <summary>The columns <see cref="Read"/> expects, in this order.</summary>
    public const string Columns = "keep_iban, iban_sealed, bic";

    [GeneratedRegex("^[A-Z]{6}[A-Z0-9]{2}([A-Z0-9]{3})?$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex BicShape();

    /// <summary>The BIC as it is kept, or null when the text is none.</summary>
    public static string? Bic(string? typed) => typed is not null && IbanToken.Normalise(typed) is var bic && BicShape().IsMatch(bic) ? bic : null;

    public static AccountNumber Read(NpgsqlDataReader r, SecretBox box, Guid id) =>
        new(r.GetBoolean(0), r.IsDBNull(1) ? null : box.Open("accounts", "iban", id, r.GetFieldValue<byte[]>(1)), r.IsDBNull(2) ? null : r.GetString(2));

    /// <summary>Asks for the whole number to be kept, or no longer. On: a bank that fills the account is asked for it at its next read. Off: what was kept is deleted.</summary>
    public static async ValueTask<bool> KeepAsync(IWriteDb db, Guid userId, Guid id, bool on, DateTimeOffset now, CancellationToken ct)
    {
        var changed = await db.ExecAsync(on ? "update accounts set keep_iban = true, updated_at = $3 where user_id = $1 and id = $2" : "update accounts set keep_iban = false, iban_sealed = null, bic = null, updated_at = $3 where user_id = $1 and id = $2",
            ct, userId, id, now);
        if (changed > 0 && on) await db.ExecAsync("update bank_accounts set ids_read_at = null where user_id = $1 and account_id = $2 and (select iban_sealed is null from accounts where user_id = $1 and id = $2)", ct, userId, id);
        return changed > 0;
    }

    /// <summary>
    /// What the owner typed for an account that keeps its number: an IBAN is kept whole, any other reference (or none) leaves no old number behind. The number of an account a bank fills is the bank's, so another
    /// one is refused (<see cref="OtherIban"/>). The BIC stands beside it: null leaves it, empty clears it.
    /// </summary>
    public static async ValueTask<Error?> TypedAsync(IWriteDb db, SecretBox box, IbanToken tokens, Guid userId, Account account, string? iban, string? bic, CancellationToken ct)
    {
        var whole = iban is { Length: > 0 } && AccountIds.IsIban(iban) ? iban : null;
        var byBank = account.Source is not ("manual" or "file");
        if (whole is not null && byBank && (await db.QueryAsync("select iban_token from accounts where user_id = $1 and id = $2 and iban_token is not null", r => r.GetFieldValue<byte[]>(0), ct, userId, account.Id)) is [var token]
            && !token.AsSpan().SequenceEqual(Convert.FromHexString(tokens.Of(whole)))) { var v = new Validator(); v.Fail("iban", OtherIban); return v.Error; }
        if (iban is not null && (whole is not null || !byBank))
            await db.ExecAsync("update accounts set iban_sealed = $3 where user_id = $1 and id = $2 and keep_iban", ct, userId, account.Id, whole is null ? null : box.Seal("accounts", "iban", account.Id, whole));
        if (bic is not null) await db.ExecAsync("update accounts set bic = $3 where user_id = $1 and id = $2", ct, userId, account.Id, bic.Length > 0 ? bic : null);
        return null;
    }

    /// <summary>The number a file names, for the account that has this IBAN: kept when the person says so with the import (<paramref name="keep"/>), or when the account keeps its number and has none yet.</summary>
    public static async ValueTask FromFileAsync(IWriteDb db, SecretBox box, Guid userId, Guid id, string iban, byte[] token, bool keep, DateTimeOffset now, CancellationToken ct)
    {
        if ((await db.QueryAsync("select iban_sealed is null from accounts where user_id = $1 and id = $2 and iban_token = $3 and (keep_iban or $4)", r => r.GetBoolean(0), ct, userId, id, token, keep)) is not [true]) return;
        if (keep) await KeepAsync(db, userId, id, true, now, ct);
        await WriteAsync(db, box, userId, id, iban, null, ct);
    }

    /// <summary>Writes what is known of the number for an account that keeps it; what is null stays as it is, and an account that keeps none is not touched.</summary>
    public static async ValueTask WriteAsync(IWriteDb db, SecretBox box, Guid userId, Guid id, string? iban, string? bic, CancellationToken ct)
    {
        if (iban is null && bic is null) return;
        await db.ExecAsync("update accounts set iban_sealed = coalesce($3, iban_sealed), bic = coalesce($4, bic) where user_id = $1 and id = $2 and keep_iban", ct,
            userId, id, iban is null ? null : box.Seal("accounts", "iban", id, iban), bic);
    }
}
