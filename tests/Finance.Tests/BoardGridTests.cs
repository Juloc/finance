using System.Text.Json;
using Finance.Start;

namespace Finance.Tests;

/// <summary>Where the cards of a board go when one is put somewhere (<see cref="BoardGrid"/>). No database.</summary>
public class BoardGridTests
{
    private static BoardItem Card(string id, int width, int? row = null, int? col = null) => new(id, "worth", width, null, new Dictionary<string, string>()) { Row = row, Col = col };

    private static string Of(IReadOnlyList<BoardItem> cards) => string.Join(' ', cards.Select(c => $"{c.Id}{c.Row}{c.Col}{c.Width}"));

    private static string Put(IReadOnlyList<BoardItem> cards, string id, int row, int col, bool insert = false, int? width = null)
    {
        var card = cards.First(c => c.Id == id);
        return Of(BoardGrid.Place(cards, card with { Width = width ?? card.Width }, row, col, insert, 4));
    }

    // a and b beside each other, a wide one, two halves
    private static readonly IReadOnlyList<BoardItem> Board = [Card("a", 1, 0, 0), Card("b", 1, 0, 3), Card("c", 4, 1, 0), Card("d", 2, 2, 0), Card("e", 2, 2, 2)];

    [Fact]
    public void Cards_without_a_place_take_the_first_room_and_an_empty_row_goes() =>
        Assert.Equal("c002 d104 a201 b231", Of(BoardGrid.Lay([Card("a", 1, 4, 0), Card("b", 1, 4, 3), Card("c", 2), Card("d", 4)], 4)));

    [Theory]
    [InlineData("a", 0, 2, false, null, "a021 b031 c104 d202 e222")]          // a gap stays where the person leaves it
    [InlineData("a", 0, 3, false, null, "b021 a031 c104 d202 e222")]          // the other one makes room
    [InlineData("d", 2, 2, false, null, "a001 b031 c104 e202 d222")]          // two halves change places
    [InlineData("a", 2, 0, false, null, "b031 c104 a201 e222 d302")]          // no room, and no place to go back to: a row under it
    [InlineData("c", 2, 0, false, null, "a001 b031 d102 e122 c204")]          // two rows change places
    [InlineData("b", 0, 0, false, null, "b001 a011 c104 d202 e222")]          // to the front of its row
    [InlineData("e", 0, 1, true, null, "e012 a101 b131 c204 d302")]           // between two rows
    [InlineData("d", 2, 0, false, 4, "a001 b031 c104 d204 e322")]             // wider than its row has room for
    public void The_others_make_room(string id, int row, int col, bool insert, int? width, string then) => Assert.Equal(then, Put(Board, id, row, col, insert, width));

    [Fact]
    public void One_step_along_a_row_always_passes_the_card_beside_it()
    {
        IReadOnlyList<BoardItem> row = [Card("a", 1, 0, 0), Card("b", 2, 0, 1), Card("c", 1, 0, 3)];
        Assert.Equal("b002 a021 c031", Put(row, "a", 0, 1));
        Assert.Equal("a001 c011 b022", Put(row, "c", 0, 2));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Nothing_ever_overlaps_or_gets_lost(bool phone)
    {
        var columns = BoardGrid.Columns(phone);
        var random = new Random(7);
        for (var round = 0; round < 60; round++)
        {
            var cards = BoardGrid.Lay([.. Enumerable.Range(0, random.Next(1, 14)).Select(i => Card("c" + i, random.Next(1, columns + 1)))], columns);
            for (var step = 0; step < 60; step++)
            {
                var card = cards[random.Next(cards.Count)];
                if (random.Next(3) == 0) card = card with { Width = random.Next(1, columns + 1) };
                var next = BoardGrid.Place(cards, card, random.Next(0, 16), random.Next(0, columns + 1), random.Next(4) == 0, columns);
                Assert.Equal(cards.Select(c => c.Id).Order(), next.Select(c => c.Id).Order());
                Assert.Equal(card.Width, next.Single(c => c.Id == card.Id).Width);
                var taken = next.SelectMany(c => Enumerable.Range(c.Col!.Value, c.Width).Select(x => (c.Row, x))).ToList();
                Assert.Equal(taken.Count, taken.Distinct().Count());
                Assert.All(taken, t => Assert.InRange(t.x, 0, columns - 1));
                Assert.Equal(Enumerable.Range(0, next.Max(c => c.Row!.Value) + 1), next.Select(c => c.Row!.Value).Distinct());
                cards = next;
            }
        }
    }

    [Fact]
    public void The_places_are_stored_and_read_again_and_an_old_board_gets_some()
    {
        var moved = BoardLayout.Default().Place(false, "left", 0, 0, true).Place(true, "income", 2, 0);
        Assert.Equal(Of(moved.Pc), Of(BoardLayout.Read(moved.Write(), null).Pc));
        Assert.Equal(Of(moved.Phone), Of(BoardLayout.Read(moved.Write(), null).Phone));
        Assert.Equal("a002 b021 c104", Of(BoardLayout.Read("""{"pc":[{"id":"a","kind":"flow","width":2},{"id":"b","kind":"left","width":1},{"id":"c","kind":"wealth","width":4}],"phone":[]}""", null).Pc));
    }

    [Theory]
    [InlineData("""{"id":"a","kind":"worth","width":1,"row":0}""", "pc[0].col")]
    [InlineData("""{"id":"a","kind":"worth","width":2,"row":0,"col":3}""", "pc[0].col")]
    [InlineData("""{"id":"a","kind":"worth","width":1,"row":-1,"col":0}""", "pc[0].row")]
    [InlineData("""{"id":"a","kind":"worth","width":2,"row":0,"col":0},{"id":"b","kind":"left","width":1,"row":0,"col":1}""", "pc[1].col")]
    public void A_place_that_cannot_be_is_refused(string cards, string field)
    {
        using var doc = JsonDocument.Parse($$"""{"pc":[{{cards}}],"phone":[]}""");
        Assert.False(BoardLayout.Check(doc.RootElement, out _, out var wrong));
        Assert.Equal(field, wrong);
    }
}
