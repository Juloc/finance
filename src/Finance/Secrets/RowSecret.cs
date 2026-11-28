using System.Security.Cryptography;
using System.Text;
using Base.Accounts;

namespace Finance;

/// <summary>
/// An encrypted column bound to its row (ARCHITECTURE 1.3): <c>import_runs.plan</c>, <c>bookings.raw</c>, later the secrets of a bank connection.
/// The base's <see cref="SecretBox"/> binds a ciphertext to one id as associated data; here that id is made from the table, the column and the
/// row's id (the first 16 bytes of their SHA-256), so a ciphertext copied into another row, another column or another table does not open.
/// </summary>
public static class RowSecret
{
    public static byte[] Seal(this SecretBox box, string table, string column, Guid rowId, string plain) => box.Encrypt(plain, Binding(table, column, rowId));

    /// <returns>The plain text, or null when it does not belong to this row (or the key changed, or it is damaged).</returns>
    public static string? Open(this SecretBox box, string table, string column, Guid rowId, byte[] sealedValue) => box.Decrypt(sealedValue, Binding(table, column, rowId));

    private static Guid Binding(string table, string column, Guid rowId) =>
        new(SHA256.HashData(Encoding.UTF8.GetBytes($"{table}.{column}:{rowId:N}")).AsSpan(0, 16));
}
