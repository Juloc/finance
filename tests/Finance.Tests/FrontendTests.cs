using System.Text.RegularExpressions;
using Finance.Categories;

namespace Finance.Tests;

/// <summary>What the browser's files must agree on with the server and with each other, checked from the files (there is no browser test): the symbols, and the texts.</summary>
public class FrontendTests
{
    private static string Read(params string[] path) => File.ReadAllText(Path.Combine([Repository.Root, .. path]));

    [Fact]
    public void The_symbols_of_the_pickers_are_the_servers_and_every_one_is_in_the_bases_icon_file()
    {
        var list = Regex.Match(Read("src", "Finance", "wwwroot", "assign.js"), @"export const SYMBOLS = \[(.*?)\];", RegexOptions.Singleline).Groups[1].Value;
        var symbols = Regex.Matches(list, "'([a-z-]+)'").Select(m => m.Groups[1].Value).ToArray();
        var icons = Read("base", "ui", "icons.js");

        Assert.Equal(CategoryDefaults.Symbols.Order(), symbols.Order());
        Assert.All(CategoryDefaults.Symbols, s => Assert.Matches($@"(^|\s)'?{Regex.Escape(s)}'?:", icons));
        Assert.All(CategoryDefaults.All.Select(e => e.Icon).OfType<string>(), s => Assert.Contains(s, CategoryDefaults.Symbols));
    }

    private static HashSet<string> Keys(string language) =>
        [.. Regex.Matches(Read("src", "Finance", "wwwroot", "i18n", language + ".js"), @"^\s*'([^']+)':", RegexOptions.Multiline).Select(m => m.Groups[1].Value),
         .. Regex.Matches(Read("base", "ui", "i18n", language + ".js"), @"^\s*'([^']+)':", RegexOptions.Multiline).Select(m => m.Groups[1].Value)];

    [Fact]
    public void Both_languages_have_the_same_texts_and_every_text_a_page_asks_for_exists()
    {
        var (de, en) = (Keys("de"), Keys("en"));
        var used = Directory.EnumerateFiles(Path.Combine(Repository.Root, "src", "Finance", "wwwroot"), "*.js", SearchOption.AllDirectories).Where(f => !f.Contains($"{Path.DirectorySeparatorChar}i18n{Path.DirectorySeparatorChar}"))
            .SelectMany(f => Regex.Matches(File.ReadAllText(f), @"\b(tp?)\(\s*'([^']+)'").Select(m => (Plural: m.Groups[1].Value == "tp", Key: m.Groups[2].Value)))
            // a key that ends in a dot is the start of one made from a variable (rule.field.<name>): those are checked by looking at the page
            .Where(u => !u.Key.EndsWith('.')).SelectMany(u => u.Plural ? new[] { u.Key + ".one", u.Key + ".other" } : [u.Key]).Distinct().ToArray();

        Assert.Empty(de.Except(en));
        Assert.Empty(en.Except(de));
        var missing = used.Where(k => !de.Contains(k)).ToArray();
        Assert.True(missing.Length == 0, "texts a page asks for that do not exist: " + string.Join(", ", missing));
    }
}
