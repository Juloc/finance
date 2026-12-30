using System.Text.RegularExpressions;

namespace Finance.Tests;

/// <summary>No day comes from the server's clock: the server runs in UTC, the person does not. "Today" is <see cref="Finance.PersonDay"/>'s (IMP-11).</summary>
public partial class PersonDayGuardTests
{
    // the helper itself, and the bank's own message header, which is a time stamp and no day
    private static readonly string[] Excepted = ["PersonDay.cs", "FinTsClient.cs"];

    [GeneratedRegex(@"GetLocalNow|LocalTimeZone|LocalDateTime|DateTime\.(Now|Today|UtcNow)|current_date|now\(\)::date", RegexOptions.IgnoreCase)]
    private static partial Regex ServerDay();

    [Fact]
    public void Nothing_but_PersonDay_reads_the_day_of_the_server()
    {
        var source = Path.Combine(Repository.Root, "src", "Finance");
        var found = Directory.EnumerateFiles(source, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar) && !Excepted.Contains(Path.GetFileName(f)))
            .SelectMany(f => File.ReadLines(f).Where(l => ServerDay().IsMatch(l)).Select(l => Path.GetFileName(f) + ": " + l.Trim()));
        Assert.Empty(found);
    }
}
