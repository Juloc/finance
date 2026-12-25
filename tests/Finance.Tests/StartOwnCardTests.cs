using System.Text.Json;
using Finance.Start;

namespace Finance.Tests;

/// <summary>The settings of a card a person put together (kind <c>own</c>): their one check, and a board that holds such cards. No database.</summary>
public class StartOwnCardTests
{
    private static Dictionary<string, string> S(string what, string how = "number", params (string Key, string Value)[] more)
    {
        var s = new Dictionary<string, string> { ["what"] = what, ["how"] = how };
        foreach (var (key, value) in more) s[key] = value;
        return s;
    }

    [Fact]
    public void Only_what_goes_with_what_is_allowed()
    {
        string[] hows = ["number", "line", "bars", "pie", "meters"];
        var allowed = new Dictionary<string, string>
        {
            ["accounts"] = "number line bars pie meters", ["worth"] = "number line bars pie meters", ["inout"] = "number line bars", ["spending"] = "number line bars pie meters", ["income"] = "number line bars",
            ["budgets"] = "number bars pie meters", ["contracts"] = "number line bars pie meters", ["goals"] = "number line bars pie meters", ["depot"] = "number line bars pie meters",
        };
        Assert.Equal(allowed.Keys, OwnCard.Goes.Select(g => g.What));
        foreach (var (what, list) in allowed)
            foreach (var how in hows)
                Assert.Equal(list.Split(' ').Contains(how) ? null : "how", OwnCard.Why(S(what, how)));
    }

    [Theory]
    [InlineData("months", "3", null)]
    [InlineData("months", "6", null)]
    [InlineData("months", "12", null)]
    [InlineData("months", "4", "months")]
    [InlineData("months", "-3", "months")]
    [InlineData("compare", "year", null)]
    [InlineData("compare", "week", "compare")]
    [InlineData("split", "apart", null)]
    [InlineData("split", "half", "split")]
    [InlineData("target", "0", null)]
    [InlineData("target", "1250.50", null)]
    [InlineData("target", "-1", "target")]
    [InlineData("target", "1,5", "target")]
    [InlineData("target", "1000000000", "target")]
    [InlineData("colour", "9", null)]
    [InlineData("colour", "10", "colour")]
    [InlineData("other", "1", "other")]
    public void Each_setting_has_its_values(string key, string value, string? wrong) => Assert.Equal(wrong, OwnCard.Why(S("accounts", "line", (key, value))));

    [Fact]
    public void Ids_are_of_the_parts_of_what_and_at_most_thirty()
    {
        var id = Guid.NewGuid().ToString("D");
        Assert.Null(OwnCard.Why(S("accounts", "number", ("ids", id))));
        Assert.Equal("ids", OwnCard.Why(S("accounts", "number", ("ids", "x"))));
        Assert.Equal("ids", OwnCard.Why(S("accounts", "number", ("ids", id + "," + id))));
        Assert.Equal("ids", OwnCard.Why(S("accounts", "number", ("ids", "none"))));
        Assert.Null(OwnCard.Why(S("spending", "number", ("ids", "none," + id))));
        Assert.Null(OwnCard.Why(S("worth", "number", ("ids", "accounts,debts"))));
        Assert.Null(OwnCard.Why(S("worth", "number", ("ids", "debts," + id))));      // a group, or one thing by itself
        Assert.Equal("ids", OwnCard.Why(S("worth", "number", ("ids", "x"))));
        Assert.Null(OwnCard.Why(S("inout", "number", ("ids", "income"))));
        string Many(int n) => string.Join(',', Enumerable.Range(0, n).Select(_ => Guid.NewGuid().ToString("D")));
        Assert.Null(OwnCard.Why(S("goals", "number", ("ids", Many(30)))));
        Assert.Equal("ids", OwnCard.Why(S("goals", "number", ("ids", Many(31)))));
        Assert.Equal("what", OwnCard.Why(new Dictionary<string, string>()));
    }

    [Fact]
    public void The_settings_read_back_as_they_were_written()
    {
        var card = new OwnCard("goals", "bars", true, [Guid.NewGuid().ToString("D")], 6, "year", 1200.5m, 4);
        var back = OwnCard.Parse(card.Settings())!;
        Assert.Equal(card with { Ids = back.Ids }, back);
        Assert.Equal(card.Ids, back.Ids);
        Assert.Equal(["what", "how"], new OwnCard("worth", "number", false, [], 12, "none", null, null).Settings().Keys);
    }

    [Fact]
    public void A_board_holds_own_cards_with_a_name_of_at_most_forty_characters()
    {
        var board = BoardLayout.Default().Add(false, "own", "Meine Karte", S("accounts", "pie"))!;
        board = board.Add(false, "own", null, S("goals"))!.Add(true, "own", null, S("depot"))!;
        var own = board.Pc.Where(c => c.Kind == "own").ToList();
        Assert.Equal(["own", "own-2"], own.Select(c => c.Id));
        Assert.All(own, c => Assert.Equal(2, c.Width));
        // a card of the phone is its own: it never takes over one of the computer
        Assert.Equal("own-3", board.Phone.Single(c => c.Kind == "own").Id);
        using var doc = JsonDocument.Parse(board.Write());
        Assert.True(BoardLayout.Check(doc.RootElement, out var read, out _));
        Assert.Equal(board.Write(), read.Write());
        Assert.Null(BoardLayout.Why(own[0] with { Title = new string('a', 40) }, false));
        Assert.Equal("title", BoardLayout.Why(own[0] with { Title = new string('a', 41) }, false));
        Assert.Equal("settings.what", BoardLayout.Why(own[0] with { Settings = new Dictionary<string, string>() }, false));
    }
}
