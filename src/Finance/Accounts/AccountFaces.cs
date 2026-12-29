using Base.Data;

namespace Finance.Accounts;

/// <summary>
/// An account as the app marks it (<c>AccountMark</c>): its name without the digits a name carries elsewhere, its bank ("" for none), its kind, the last digits, and whether another account would look the same
/// (the same name at the same bank).
/// </summary>
public sealed record AccountFace(string Name, string Bank, string Kind, string? Digits, bool Twin = false);

/// <summary>The faces of a person's own accounts, by id. Another person's account is never among them.</summary>
public static class AccountFaces
{
    public static readonly IReadOnlyDictionary<Guid, AccountFace> None = new Dictionary<Guid, AccountFace>();

    public sealed class Read(SqlBatch.Rows<(Guid Id, AccountFace Face)> rows)
    {
        public IReadOnlyDictionary<Guid, AccountFace> Faces => Of(rows.Items);
    }

    /// <summary>One statement in a batch of its caller.</summary>
    public static Read Add(SqlBatch batch, Guid userId) => new(batch.Add(
        "select id, name, institution, kind, iban_last4 from accounts where user_id = $1 order by id limit 300",
        r => (Id: r.GetGuid(0), Face: new AccountFace(r.GetString(1), r.IsDBNull(2) ? "" : r.GetString(2), r.GetString(3), r.IsDBNull(4) ? null : r.GetString(4))), userId));

    public static IReadOnlyDictionary<Guid, AccountFace> Of(IEnumerable<(Guid Id, AccountFace Face)> rows)
    {
        var all = rows.Select(r => (r.Id, Face: r.Face with { Name = Bare(r.Face.Name, r.Face.Digits), Bank = r.Face.Bank.Trim() })).ToList();
        var twins = all.GroupBy(a => Key(a.Face)).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        return all.ToDictionary(a => a.Id, a => a.Face with { Twin = twins.Contains(Key(a.Face)) });
    }

    /// <summary>A name without the " …1234" a list of names puts behind it.</summary>
    public static string Bare(string name, string? digits) => digits is { Length: > 0 } && name.EndsWith(" …" + digits, StringComparison.Ordinal) ? name[..^(digits.Length + 2)] : name;

    private static (string, string) Key(AccountFace f) => (f.Name.Trim().ToUpperInvariant(), f.Bank.ToUpperInvariant());
}
