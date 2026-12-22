using System.Diagnostics;
using System.Reflection;
using System.Text.RegularExpressions;
using Finance.Accounts;
using Finance.Banks.EnableBanking;
using Finance.Banks.FinTs;
using Finance.Bookings;
using Finance.Imports;
using Finance.Secrets;
using static Finance.Tests.Rows;

namespace Finance.Tests;

/// <summary>
/// A match timeout is real time: on a busy machine it ended a harmless match, so a page answered 500 and a bank sync or an import could break.
/// Every pattern of the app is linear (NonBacktracking) where it reads bank data, and no pattern has a timeout; long odd input is read in time.
/// </summary>
public class LinearPatternTests
{
    private static readonly Type[] BankReaders =
        [typeof(CounterpartyName), typeof(IbanMask), typeof(AccountIds), typeof(FinTsRows), typeof(Mt940Reader), typeof(TransactionPurpose), typeof(Mt940Information), typeof(EbFieldTexts)];

    private static IEnumerable<(string Name, Regex Regex)> PatternsOf(Type type)
    {
        const BindingFlags all = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        foreach (var m in type.GetMethods(all).Where(m => m.ReturnType == typeof(Regex) && m.GetParameters().Length == 0 && !m.IsGenericMethod))
            yield return (type.Name + "." + m.Name, (Regex)m.Invoke(null, null)!);
        foreach (var f in type.GetFields(all).Where(f => f.FieldType == typeof(Regex)))
            if (f.GetValue(null) is Regex r) yield return (type.Name + "." + f.Name, r);
    }

    [Fact]
    public void No_pattern_of_the_app_has_a_time_limit()
    {
        var patterns = typeof(CounterpartyName).Assembly.GetTypes().Where(t => !t.ContainsGenericParameters).SelectMany(PatternsOf).ToList();
        Assert.True(patterns.Count >= 20, patterns.Count.ToString());
        Assert.All(patterns, p => Assert.True(p.Regex.MatchTimeout == Regex.InfiniteMatchTimeout, p.Name));
    }

    [Fact]
    public void The_patterns_that_read_bank_data_are_linear()
    {
        var patterns = BankReaders.SelectMany(PatternsOf).ToList();
        Assert.True(patterns.Count >= 20, patterns.Count.ToString());
        Assert.All(patterns, p => Assert.True(p.Regex.Options.HasFlag(RegexOptions.NonBacktracking), p.Name));
    }

    private static void InTime(Action read)
    {
        var watch = Stopwatch.StartNew();
        read();
        Assert.True(watch.ElapsedMilliseconds < 2000, $"took {watch.ElapsedMilliseconds} ms");
    }

    [Fact]
    public void Long_odd_bank_texts_are_read_in_time()
    {
        var digits = string.Concat(Enumerable.Repeat("1 2-3_", 60_000));
        var ibanish = "DE12" + string.Concat(Enumerable.Repeat(" ABCD", 50_000)) + "!";
        var tags = string.Concat(Enumerable.Repeat("EREF+ SVWZ+ KREF ", 30_000));
        InTime(() => Assert.Contains("…", IbanMask.Mask(digits)));
        InTime(() => IbanMask.Mask(ibanish));
        InTime(() => AccountIds.Number(ibanish));
        InTime(() => TransactionPurpose.Normalize(tags + "Miete", null));
        InTime(() => TransactionPurpose.Normalize("SVWZ+" + new string('x', 200_000) + " EREF+1", null));
        InTime(() => Mt940Information.Parse(tags));
        InTime(() => Mt940Reader.Read(":20:X\n:25:1/2\n:28C:1\n:60F:C261128EUR1,00\n:61:" + new string('9', 200_000) + "\n:86:" + tags + "\n-", Today, Tokens));
    }

    [Theory]
    [InlineData("EREF+ABC SVWZ+Miete Dezember EREF+123", "Miete Dezember")]
    [InlineData("SVWZ+Strom 11/2026 | EREF+9", "Strom 11/2026")]
    [InlineData("svwz+Kleiner Text;Rest", "Kleiner Text")]
    [InlineData("KREF+1 SVWZ+Bis zum Ende", "Bis zum Ende")]
    public void The_SEPA_purpose_runs_to_the_next_tag_a_separator_or_the_end(string raw, string purpose) =>
        Assert.Equal(purpose, TransactionPurpose.Normalize(raw, null));
}
