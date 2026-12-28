namespace Finance.Start;

/// <summary>
/// Where the cards of a board stand: every card has a row and a first column, and stays there until the person moves it (nothing closes a gap by itself). A row is as high as its highest card, so a card is one row high and as wide as its
/// columns. One place works out what moves when a card is put somewhere (<see cref="Place"/>); <c>CardGrid.js</c> does the same while a card is dragged, so what is seen is what is kept.
/// </summary>
public static class BoardGrid
{
    public static int Columns(bool phone) => phone ? 2 : 4;

    /// <summary>The cards in reading order, each with its place. One without a place takes the first room from the top; a row nothing stands in goes away.</summary>
    public static IReadOnlyList<BoardItem> Lay(IReadOnlyList<BoardItem> cards, int columns)
    {
        var done = cards.Where(c => c.Row is not null && c.Col is not null).ToList();
        foreach (var c in cards.Where(c => c.Row is null || c.Col is null))
        {
            var (row, col) = (0, 0);
            while (!Free(done, row, col, c.Width)) if (++col + c.Width > columns) (row, col) = (row + 1, 0);
            done.Add(c with { Row = row, Col = col });
        }
        return Tidy(done);
    }

    private static bool Free(List<BoardItem> cards, int row, int col, int width) => cards.All(c => c.Row != row || c.Col >= col + width || c.Col + c.Width <= col);

    /// <summary>In reading order, without the rows nothing stands in.</summary>
    public static IReadOnlyList<BoardItem> Tidy(IEnumerable<BoardItem> cards)
    {
        var ordered = cards.OrderBy(c => c.Row).ThenBy(c => c.Col).ToList();
        var rows = ordered.Select(c => c.Row!.Value).Distinct().ToList();
        return [.. ordered.Select(c => c with { Row = rows.IndexOf(c.Row!.Value) })];
    }

    /// <summary>
    /// Puts <paramref name="card"/> (new, or one of <paramref name="cards"/>, perhaps with another width) at a row and column; with <paramref name="insert"/> in a new row before that one. The cards of the row make room beside it while all of them
    /// fit; else those it lies on go where it came from, or into a row of their own under it. Every other card stays.
    /// </summary>
    public static IReadOnlyList<BoardItem> Place(IReadOnlyList<BoardItem> cards, BoardItem card, int row, int col, bool insert, int columns)
    {
        var from = cards.FirstOrDefault(c => c.Id == card.Id);
        var others = cards.Where(c => c.Id != card.Id).ToList();
        var last = cards.Count == 0 ? 0 : cards.Max(c => c.Row!.Value) + 1;
        row = Math.Clamp(row, 0, last);
        card = card with { Row = row, Col = Math.Clamp(col, 0, columns - card.Width) };
        if (insert) return Tidy([.. others.Select(c => c.Row >= row ? c with { Row = c.Row + 1 } : c), card]);

        var line = others.Where(c => c.Row == row).OrderBy(c => c.Col).ToList();
        var rest = others.Where(c => c.Row != row).ToList();
        if (line.Sum(c => c.Width) + card.Width <= columns)
        {
            // the row in its new order: who stands more to the left than the card's middle stays left of it; one moved along its own row passes another as soon as its front edge reaches that one's middle.
            // Each as near to its own column as there is room
            var along = from is not null && from.Row == row && from.Width == card.Width ? Math.Sign(card.Col!.Value - from.Col!.Value) : 0;
            var at = line.Count(c => along switch { > 0 => 2 * c.Col + c.Width <= 2 * (card.Col + card.Width), < 0 => 2 * c.Col + c.Width < 2 * card.Col, _ => 2 * c.Col + c.Width < 2 * card.Col + card.Width });
            line.Insert(at, card);
            var cols = line.Select(c => c.Col!.Value).ToArray();
            for (var i = 1; i < cols.Length; i++) cols[i] = Math.Max(cols[i], cols[i - 1] + line[i - 1].Width);
            for (int i = cols.Length - 1, end = columns; i >= 0; end = cols[i--]) cols[i] = Math.Min(cols[i], end - line[i].Width);
            return Tidy([.. rest, .. line.Select((c, i) => c with { Col = cols[i] })]);
        }
        var under = line.Where(c => c.Col < card.Col + card.Width && c.Col + c.Width > card.Col).ToList();
        var stay = line.Except(under).ToList();
        // where it came from is only free when it does not lie on that place still
        if (from is not null && under.Sum(c => c.Width) <= from.Width && (from.Row != row || from.Col >= card.Col + card.Width || from.Col + from.Width <= card.Col))
        {
            var next = from.Col!.Value;
            foreach (var c in under) { rest.Add(c with { Row = from.Row, Col = next }); next += c.Width; }
            return Tidy([.. rest, .. stay, card]);
        }
        return Tidy([.. rest.Select(c => c.Row > row ? c with { Row = c.Row + 1 } : c), .. stay, card, .. under.Select(c => c with { Row = row + 1 })]);
    }
}
