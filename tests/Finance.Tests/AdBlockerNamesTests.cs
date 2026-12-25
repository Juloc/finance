using System.Text.RegularExpressions;

namespace Finance.Tests;

/// <summary>An ad blocker hides elements by their class or id. No name of ours may look like an advertisement (the base has the same test for its own, KitCssTests).</summary>
public partial class AdBlockerNamesTests
{
    [GeneratedRegex(@"^(ads?|adbox|advert\w*|sponsor\w*|promo\w*|banner|affiliate|popunder)(-[a-z0-9-]+)?$")]
    private static partial Regex Advertisement();

    [GeneratedRegex(@"/\*[\s\S]*?\*/")]
    private static partial Regex Comment();

    [GeneratedRegex(@"[.#]([a-zA-Z][\w-]*)")]
    private static partial Regex CssName();

    /// <summary>A class or an id written by the server: <c>Class("x"u8)</c>, <c>Attr.Id, "x"</c>, <c>Id = "x"</c>.</summary>
    [GeneratedRegex(@"(?:Class\(|Attr\.Id, |\bId = )""([\w -]+)""")]
    private static partial Regex CodeName();

    private static IEnumerable<string> Names(string file)
    {
        var text = File.ReadAllText(file);
        return file.EndsWith(".css", StringComparison.Ordinal) ? CssName().Matches(Comment().Replace(text, "")).Select(m => m.Groups[1].Value) : CodeName().Matches(text).SelectMany(m => m.Groups[1].Value.Split(' '));
    }

    [Fact]
    public void No_class_or_id_looks_like_an_advertisement()
    {
        var sep = Path.DirectorySeparatorChar;
        var files = Directory.EnumerateFiles(Path.Combine(Repository.Root, "src", "Finance"), "*.*", SearchOption.AllDirectories).Where(f => (f.EndsWith(".css", StringComparison.Ordinal) || f.EndsWith(".cs", StringComparison.Ordinal)) && !f.Contains($"{sep}obj{sep}") && !f.Contains($"{sep}bin{sep}")).ToList();
        var names = files.SelectMany(f => Names(f).Select(n => (Name: n, File: Path.GetFileName(f)))).ToList();
        Assert.True(names.Count > 500, "the names were not found");
        var hits = names.Where(n => Advertisement().IsMatch(n.Name)).Select(n => n.File + ": " + n.Name).Distinct().ToList();
        Assert.True(hits.Count == 0, "an ad blocker would hide these: " + string.Join(", ", hits));
    }

    [Theory]
    [InlineData("ad-label", true)]
    [InlineData("ads", true)]
    [InlineData("banner", true)]
    [InlineData("sponsored-row", true)]
    [InlineData("add", false)]
    [InlineData("address", false)]
    [InlineData("fill-line", false)]
    public void The_names_that_are_meant(string name, bool hidden) => Assert.Equal(hidden, Advertisement().IsMatch(name));
}
