using System.Text.Json;
using Finance.Start;

namespace Finance.Tests;

/// <summary>The stored form <c>start.board</c>: its one check, the derivation from <c>start.layout</c> and the changes of a board. No database.</summary>
public class StartBoardLayoutTests
{
    private static string[] Cards(IReadOnlyList<BoardItem> c) => [.. c.Select(x => x.Kind + ":" + x.Width)];

    private static (bool Ok, string Field) Check(string json) { using var doc = JsonDocument.Parse(json); return (BoardLayout.Check(doc.RootElement, out _, out var field), field); }

    [Theory]
    [InlineData(null, 4)]
    [InlineData(5, 4)]
    [InlineData(12, 6)]
    [InlineData(20, 11)]
    public void A_list_has_more_rows_on_a_high_card_and_never_fewer_than_chosen(int? cells, int rows) =>
        Assert.Equal(rows, Finance.Pages.StartPage.Rows(BoardLayout.Fresh("budgets", "budgets") with { Height = cells }));

    [Fact]
    public void Nothing_stored_is_the_draft()
    {
        var b = BoardLayout.Read(null, null);
        Assert.Equal(["free:4", "owed:4", "worth:1", "income:1", "spending:1", "left:1", "important:2", "flow:2", "budgets:1", "categories:1", "wealth:2"], Cards(b.Pc));
        Assert.Equal(["free:2", "owed:2", "worth:2", "income:1", "spending:1", "important:2", "budgets:2", "wealth:2"], Cards(b.Phone));
    }

    [Fact]
    public void The_old_default_stored_is_the_figures_then_the_cards_with_doubled_widths()
    {
        var b = BoardLayout.Read(null, StartLayout.Write(StartLayout.Default()));
        Assert.Equal(["free:4", "owed:4", "worth:1", "income:1", "spending:1", "left:1", "important:2", "flow:2", "budgets:1", "categories:1", "wealth:2"], Cards(b.Pc));
        Assert.Equal(["free:2", "owed:2", "worth:2", "income:1", "spending:1", "important:2", "flow:2", "budgets:2", "categories:2", "wealth:2"], Cards(b.Phone));
    }

    [Fact]
    public void Every_old_kind_keeps_its_place_title_and_settings()
    {
        var old = StartLayout.Catalogue.Select((k, i) => StartLayout.Make(k, "w" + i) with { Title = "T" + i }).ToList();
        old.Add(StartLayout.Make(StartLayout.Find("recent")!, "w90") with { Width = 1, Settings = new Dictionary<string, string> { ["rows"] = "15" } });
        var b = BoardLayout.From(old);
        // "tiles" is four cards, every other old kind is one of the new, and the two that stood over the page come before them
        Assert.Equal(old.Count + 5, b.Pc.Count);
        Assert.Equal(old.Count + 4, b.Phone.Count);
        foreach (var w in old.Where(w => w.Kind != "tiles"))
        {
            var card = b.Pc.First(c => c.Kind == w.Kind && c.Title == w.Title);
            // "categories" right after "budgets", one column each, shared one half: a quarter each
            var i = old.IndexOf(w);
            var half = w is { Kind: "budgets", Width: 1 } && old[i + 1] is { Kind: "categories", Width: 1 } || w is { Kind: "categories", Width: 1 } && old[i - 1] is { Kind: "budgets", Width: 1 };
            Assert.Equal(half ? 1 : w.Width * 2, card.Width);
            Assert.Equal(w.Settings, card.Settings);
        }
        Assert.Equal("15", b.Pc.Single(c => c.Id == "recent-2").Settings["rows"]);
        Assert.All(b.Pc, c => Assert.Null(BoardLayout.Why(c, false)));
        Assert.All(b.Phone, c => Assert.Null(BoardLayout.Why(c, true)));
        Assert.True(Check(b.Write()).Ok);
    }

    [Fact]
    public void An_empty_or_broken_stored_text_is_read_as_what_it_is()
    {
        Assert.Equal(["free:4", "owed:4"], Cards(BoardLayout.Read(null, "[]").Pc));
        Assert.Equal(11, BoardLayout.Read(null, "nonsense").Pc.Count);
        Assert.Equal(11, BoardLayout.Read("{\"pc\":1}", null).Pc.Count);
    }

    [Theory]
    [InlineData("[]", "board")]
    [InlineData("""{"pc":[]}""", "phone")]
    [InlineData("""{"pc":[],"phone":[],"x":1}""", "x")]
    [InlineData("""{"pc":[{"id":"a","kind":"tiles","width":1}],"phone":[]}""", "pc[0].kind")]
    [InlineData("""{"pc":[{"id":"a","kind":"worth","width":5}],"phone":[]}""", "pc[0].width")]
    [InlineData("""{"pc":[],"phone":[{"id":"a","kind":"worth","width":3}]}""", "phone[0].width")]
    [InlineData("""{"pc":[{"id":"a b","kind":"worth","width":1}],"phone":[]}""", "pc[0].id")]
    [InlineData("""{"pc":[{"id":"a","kind":"worth","width":1},{"id":"a","kind":"left","width":1}],"phone":[]}""", "pc[1].id")]
    [InlineData("""{"pc":[{"id":"a","kind":"worth","width":1}],"phone":[{"id":"a","kind":"left","width":1}]}""", "phone[0].id")]
    [InlineData("""{"pc":[{"id":"a","kind":"important","width":1,"settings":{"rows":"6"}}],"phone":[]}""", "pc[0].settings.rows")]
    public void The_check_names_the_first_wrong_place(string json, string field) => Assert.Equal((false, field), Check(json));

    [Fact]
    public void A_device_holds_at_most_24_cards()
    {
        var b = new BoardLayout([], []);
        for (var i = 0; i < 24; i++) b = b.Add(false, "hints")!;
        Assert.Null(b.Add(false, "hints"));
        Assert.True(Check(b.Write()).Ok);
        var many = string.Join(',', Enumerable.Range(0, 25).Select(i => $$"""{"id":"a{{i}}","kind":"worth","width":1}"""));
        Assert.Equal((false, "pc"), Check($$"""{"pc":[{{many}}],"phone":[]}"""));
    }

    [Fact]
    public void A_change_touches_one_device_and_a_reset_can_be_taken_back()
    {
        var start = BoardLayout.Default();
        var b = start.Order(true, ["wealth", "worth", "nobody"]).Width(true, "income", 2).Remove(true, "budgets").Width(true, "spending", 3);
        Assert.Equal(["wealth:2", "worth:2", "free:2", "owed:2", "income:2", "spending:1", "important:2"], Cards(b.Phone));
        Assert.Equal(Cards(start.Pc), Cards(b.Pc));
        var back = b.Reset(true);
        Assert.Equal(Cards(start.Phone), Cards(back.Phone));
        Assert.Equal(Cards(b.Phone), Cards(back.Undo().Phone));
        Assert.Null(back.Width(true, "worth", 1).Before);
        // the other device's card of a kind is taken over with what it was given
        var titled = start.Set("left", "Rest", new Dictionary<string, string>()).Add(true, "left")!;
        Assert.Equal(("left", "Rest", 1), (titled.Phone[^1].Id, titled.Phone[^1].Title, titled.Phone[^1].Width));
        Assert.Equal("left-2", titled.Add(true, "left")!.Phone[^1].Id);
    }
}
