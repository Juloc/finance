using System.Text.RegularExpressions;

namespace Finance.Tests;

/// <summary>I18N-02: every code the server of this app can answer with has a text in German and in English, in the app's texts or the base's.</summary>
public class ErrorTextTests
{
    /// <summary>The keys of the app's texts and the base's, in one language (the files Texts/de.txt and Texts/en.txt of every module).</summary>
    private static HashSet<string> Keys(string language) =>
    [
        .. Directory.EnumerateFiles(Repository.Root, language + ".txt", SearchOption.AllDirectories)
            .Where(f => f.Contains(Path.Combine("src", "Finance", "Texts")) || f.Contains(Path.Combine("base", "src")) && f.Contains($"{Path.DirectorySeparatorChar}Texts{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .SelectMany(f => Regex.Matches(File.ReadAllText(f), @"^([a-z0-9_.-]+)\s*=", RegexOptions.Multiline))
            .Select(m => m.Groups[1].Value),
    ];

    [Fact]
    public void Every_error_code_of_the_app_has_a_text_in_both_languages()
    {
        var codes = Directory.EnumerateFiles(Path.Combine(Repository.Root, "src", "Finance"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .SelectMany(f => Regex.Matches(File.ReadAllText(f), @"Error\.(?:Invalid|Conflict|Forbidden|NotFound)\(""([a-z_.]+)""|\.Fail\(""\w+"",\s*""([a-z_.]+)""")
                .Select(m => m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value))
            .ToHashSet();
        Assert.Superset(new HashSet<string> { "money.too_many_digits", "account.has_bookings", "booking.not_manual", "group.default", "balance.future", "import.changed", "import.keep_invalid", "import.zip_refused", "import.roles_amount", "import.too_many_accounts", "import.cursor_stale", "money.too_large" }, codes);

        foreach (var language in new[] { "de", "en" })
        {
            var keys = Keys(language);
            var missing = codes.Where(c => !keys.Contains("err." + c)).Order().ToArray();
            Assert.True(missing.Length == 0, $"codes without a text err.<code> in {language} (I18N-02): {string.Join(", ", missing)}");
        }
    }

    /// <summary>A page asks for its texts by name, and one that is missing is an error page: a text taken away with one page may still be needed by another.</summary>
    [Fact]
    public void Every_text_a_page_asks_for_by_name_is_there_in_both_languages()
    {
        var asked = Directory.EnumerateFiles(Path.Combine(Repository.Root, "src", "Finance"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .SelectMany(f => Regex.Matches(File.ReadAllText(f), @"(?:\.(?:T|Plain|AttrT|Plural)\((?:Attr\.\w+, )?|new T\()""([a-z][a-z0-9_]*(?:\.[a-z0-9_]+)+)""\s*[,)]").Select(m => m.Groups[1].Value))
            .ToHashSet();
        Assert.Contains("budget.over", asked);                                                       // the scan sees them
        foreach (var language in new[] { "de", "en" })
        {
            var keys = Keys(language);
            var missing = asked.Where(k => !keys.Contains(k) && !keys.Contains(k + ".other")).Order().ToArray();
            Assert.True(missing.Length == 0, $"texts that are asked for and missing in {language}: {string.Join(", ", missing)}");
        }
    }

    /// <summary>The code of a date outside the window of a contract or a budget is made from a constant, which the scan above does not see.</summary>
    [Fact]
    public void The_code_of_a_date_outside_the_window_has_a_text_in_both_languages()
    {
        foreach (var language in new[] { "de", "en" }) Assert.Contains("err." + PlanDates.DateRange, Keys(language));
    }

    /// <summary>The codes of the picture check and the logo fetch are made from constants, which the scan above does not see.</summary>
    [Fact]
    public void Every_code_of_the_picture_check_and_the_logo_fetch_has_a_text_in_both_languages()
    {
        foreach (var language in new[] { "de", "en" })
        {
            var keys = Keys(language);
            var missing = Finance.Merchants.PictureCheck.Refusals.Concat(Finance.Merchants.PictureFetcher.Codes).Where(c => !keys.Contains("err." + c)).ToArray();
            Assert.True(missing.Length == 0, $"picture codes without a text in {language}: {string.Join(", ", missing)}");
        }
    }

    /// <summary>A dry run shows why a row is refused or only probably already there: every reason code of the ingest and the readers has its text (I18N-01).</summary>
    [Fact]
    public void Every_reason_of_the_ingest_and_the_readers_has_a_text_in_both_languages()
    {
        foreach (var language in new[] { "de", "en" })
        {
            var keys = Keys(language);
            var missing = Finance.Imports.Ingest.Reasons.Concat(Finance.Imports.ImportFile.Reasons).Concat(Finance.Banks.EnableBanking.EbRows.Reasons).Where(r => !keys.Contains("import.reason." + r)).ToArray();
            Assert.True(missing.Length == 0, $"reasons without a text import.reason.<code> in {language}: {string.Join(", ", missing)}");
        }
    }

    /// <summary>The codes a failure of the provider can carry are made in <c>EbFailure</c> and a few places that build an <c>Error</c> by hand, so the scan above does not see them.</summary>
    [Fact]
    public void Every_code_of_the_bank_client_and_flow_has_a_text_in_both_languages()
    {
        string[] codes = [.. Finance.Banks.EnableBanking.EbFailure.Codes, "bank.session_unreadable", "bank.key_unreadable", "bank.empty_list", "bank.profile_inactive", "bank.resting", .. Finance.Banks.FinTs.FinTsFailure.Codes, .. Finance.Banks.SyncCounts.AllFlags.Select(f => "flag." + f)];
        foreach (var language in new[] { "de", "en" })
        {
            var keys = Keys(language);
            // an error code has its text under err.<code>; a flag of a partial read under bank.flag.<flag>
            var missing = codes.Where(c => !keys.Contains(c.StartsWith("flag.") ? "bank." + c : "err." + c)).ToArray();
            Assert.True(missing.Length == 0, $"bank codes without a text in {language}: {string.Join(", ", missing)}");
        }
    }

    /// <summary>Every way an import can find an account (the <c>By…</c> constants of the matching) has its "per …" text in both languages: Prüfen shows it, and a missing text breaks the page.</summary>
    [Fact]
    public void Every_way_an_account_is_found_has_a_text_in_both_languages()
    {
        var ways = Directory.EnumerateFiles(Path.Combine(Repository.Root, "src", "Finance", "Imports"), "*.cs", SearchOption.AllDirectories)
            .SelectMany(f => Regex.Matches(File.ReadAllText(f), @"\bBy[A-Z][a-z]+ = ""([a-z]+)""").Select(m => m.Groups[1].Value)).ToHashSet();
        Assert.Contains("bank", ways);
        foreach (var language in new[] { "de", "en" })
        {
            var keys = Keys(language);
            Assert.Empty(ways.Where(w => !keys.Contains("import.review.by." + w)).Order());
        }
    }
}
