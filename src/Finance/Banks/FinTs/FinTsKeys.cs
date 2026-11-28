using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Finance.Imports;

namespace Finance.Banks.FinTs;

/// <summary>
/// The key of a booking of an MT940 (ARCHITECTURE 6.9): <c>fints:&lt;sha256 hex, lower case&gt;</c> over the text of <see cref="Material"/>. A bank
/// that reports through FinTS gives no reference of its own, so the key is the row's own content, and <b>whoever changes the material after the
/// first real read makes the whole history appear twice</b> (FullWorth inventory, quirk 15). <c>FinTsKeysTests</c> pins one key that was computed
/// outside .NET; if it goes red, the key is what is wrong, not the test.
/// </summary>
public static class FinTsKeys
{
    /// <summary>
    /// <c>booking day|value day|amount|currency|the part of :61: after the amount|:86: with every line break as one space, trimmed</c>. The days are
    /// <c>yyyyMMdd</c> (empty when there is none), the amount is signed, with the invariant mark and without trailing zeros (<see cref="Ingest.Plain"/>).
    /// No status is in it: a pending row that books with the same text keeps its key and is updated in place. The line break becomes a space because
    /// that is how the text has always been read; the structured reading works on the raw text and does not need it.
    /// </summary>
    public static string Material(DateOnly? booking, DateOnly? value, decimal amount, string currency, string rest, string description) =>
        string.Join('|', booking?.ToString("yyyyMMdd", CultureInfo.InvariantCulture) ?? "", value?.ToString("yyyyMMdd", CultureInfo.InvariantCulture) ?? "",
            Ingest.Plain(amount), currency, rest, description.Replace("\n", " ").Trim());

    public static string Key(DateOnly? booking, DateOnly? value, decimal amount, string currency, string rest, string description) =>
        "fints:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Material(booking, value, amount, currency, rest, description))));
}
