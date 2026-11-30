using System.Text.RegularExpressions;

namespace Finance.Tests;

/// <summary>
/// The owner's rule of 2026-11-30, as far as it can be read from the files (there is no browser test): every action ends visibly and every wait shows something. What a source test can hold
/// reliably is held here; what it cannot (that a page shows a skeleton before it draws a list) is looked at on a throwaway stack and written in PAGES.md, not guessed at by a weak pattern.
/// </summary>
public class FeedbackGuardTests
{
    private static readonly string Root = Path.Combine(Repository.Root, "src", "Finance", "wwwroot");

    private static IEnumerable<(string File, string Text)> Modules() =>
        Directory.EnumerateFiles(Root, "*.js", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}i18n{Path.DirectorySeparatorChar}") && Path.GetFileName(f) != "feedback.js")
            // TEMPORARY: the tax page is worked in after the taxes fixer's change is on dev; this line goes with it
            .Where(f => Path.GetFileName(f) != "tax.js")
            .Select(f => (Path.GetRelativePath(Root, f), File.ReadAllText(f)));

    [Fact]
    public void A_menu_is_opened_through_openActions_so_its_actions_are_awaited_and_a_failure_is_said()
    {
        var direct = Modules().Where(m => Regex.IsMatch(m.Text, @"\bopenMenu\b")).Select(m => m.File).ToArray();
        Assert.True(direct.Length == 0, "these use the base's openMenu, whose actions are not awaited (use openActions of /feedback.js): " + string.Join(", ", direct));
    }

    [Fact]
    public void A_button_that_changes_something_shows_that_it_works()
    {
        // one line of a handler: an onclick that sends POST, PUT or DELETE must say how it shows busy (a handler that spans lines is looked at by hand, see PAGES.md)
        var shows = new[] { "busy(", "attempt(", "guard(", "act(", "working(" };
        var bare = Modules().SelectMany(m => m.Text.Split('\n').Select((line, i) => (m.File, Line: i + 1, line)))
            .Where(x => Regex.IsMatch(x.line, @"onclick:\s*(async\s*)?\(") && Regex.IsMatch(x.line, @"api\('(POST|PUT|DELETE)'") && !shows.Any(x.line.Contains))
            .Select(x => $"{x.File}:{x.Line}").ToArray();
        Assert.True(bare.Length == 0, "a button sends a change without showing busy: " + string.Join(", ", bare));
    }

    [Fact]
    public void Nothing_waits_behind_the_plain_word_loading()
    {
        var plain = Modules().Where(m => Regex.IsMatch(m.Text, @"text:\s*t\('common\.loading'\)")).Select(m => m.File).ToArray();
        Assert.True(plain.Length == 0, "a part that loads shows a skeleton (loadInto or skeleton()), not the word: " + string.Join(", ", plain));
    }

    [Fact]
    public void Every_job_the_page_polls_has_a_text_for_its_steps()
    {
        var feedback = File.ReadAllText(Path.Combine(Root, "feedback.js"));
        var steps = Directory.EnumerateFiles(Path.Combine(Repository.Root, "src", "Finance"), "*.cs", SearchOption.AllDirectories)
            .SelectMany(f => Regex.Matches(File.ReadAllText(f), @"\.Step\(""([a-z]+)""").Select(m => m.Groups[1].Value)).Distinct().ToArray();
        var de = File.ReadAllText(Path.Combine(Root, "i18n", "de.js"));
        var en = File.ReadAllText(Path.Combine(Root, "i18n", "en.js"));
        Assert.NotEmpty(steps);
        Assert.All(steps, s => { Assert.Contains($"'job.{s}'", de); Assert.Contains($"'job.{s}'", en); });
        Assert.Contains("/api/jobs/", feedback);
    }
}
