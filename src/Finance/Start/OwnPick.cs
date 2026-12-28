namespace Finance.Start;

/// <summary>What the window that puts a card together holds: every choice as it was made, also those that do not apply at the moment. <see cref="Ids"/> null means all.</summary>
public sealed record OwnPick(string What, string How, bool Apart, IReadOnlyList<string>? Ids, int Months, string Compare, string Target, int? Colour, string Title)
{
    /// <summary>The draft's start for a new card: the net worth as a ring.</summary>
    public static OwnPick New => new(OwnCard.Worth, OwnCard.Pie, false, null, 12, "none", "", null, "");

    /// <summary>What a ready card of the board is made of (the draft's FERTIG), so the pencil opens with it; null: a card the window does not change.</summary>
    public static (string What, string How)? Ready(string kind) => kind switch
    {
        "worth" => (OwnCard.Worth, OwnCard.Number), "income" => (OwnCard.Income, OwnCard.Number), "spending" => (OwnCard.Spending, OwnCard.Number), "left" => (OwnCard.InOut, OwnCard.Number),
        "balance" => (OwnCard.Accounts, OwnCard.Number), "budgets" => (OwnCard.Budgets, OwnCard.Meters), "categories" => (OwnCard.Spending, OwnCard.Meters), "wealth" => (OwnCard.Worth, OwnCard.Line),
        "flow" => (OwnCard.InOut, OwnCard.Bars), "accounts" => (OwnCard.Accounts, OwnCard.Meters), "goals" => (OwnCard.Goals, OwnCard.Meters), _ => null,
    };

    /// <summary>The choices of a card of the board: an own card as it is, a ready card as what it is made of; null when the window does not change it.</summary>
    public static OwnPick? Of(BoardItem card)
    {
        if (card.Kind == OwnCard.Kind)
            return OwnCard.Parse(card.Settings) is not { } c ? New : new(c.What, c.How, c.Apart, c.Ids.Count == 0 ? null : c.Ids, c.Months, c.Compare, c.Target?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "", c.Colour, card.Title ?? "");
        return Ready(card.Kind) is { } r ? New with { What = r.What, How = r.How, Title = card.Title is { Length: <= OwnCard.MaxName } t ? t : "" } : null;
    }

    /// <summary>What a tree of check boxes posts, as a card keeps it: a group whose things are all ticked is the group itself, else its ticked things.</summary>
    public static IReadOnlyList<string> Gather(IReadOnlyList<string> ids, OwnData data)
    {
        var whole = data.Parts.Where(p => p.Group is not null).GroupBy(p => p.Group!).Where(g => data.Parts.Any(p => p.Id == g.Key) && g.All(p => ids.Contains(p.Id))).ToDictionary(g => g.Key, g => g.Select(p => p.Id).ToHashSet());
        return [.. whole.Keys, .. ids.Where(id => !whole.ContainsKey(id) && !whole.Values.Any(w => w.Contains(id)))];
    }

    private static string[] Goes(string what) => OwnCard.Goes.First(g => g.What == what).How;

    /// <summary>The choice as it is read for the figures: the source and the parts that are asked for.</summary>
    public OwnCard Look(IReadOnlyList<string> ids) => new(What, Goes(What).Contains(How) ? How : Goes(What)[^1], false, ids, 12, "none", null, null);

    /// <summary>A target as a person types it: whole thousands may be grouped, two places after a comma or a point. Null: none, or not an amount.</summary>
    public static decimal? Amount(string typed)
    {
        var t = typed.Replace(" ", "", StringComparison.Ordinal).Replace("€", "", StringComparison.Ordinal);
        if (System.Text.RegularExpressions.Regex.IsMatch(t, "^[0-9]{1,3}([.,][0-9]{3})+$")) t = t.Replace(".", "", StringComparison.Ordinal).Replace(",", "", StringComparison.Ordinal);
        t = t.Replace(',', '.');
        return System.Text.RegularExpressions.Regex.IsMatch(t, "^[0-9]{1,9}(\\.[0-9]{1,2})?$") ? Finance.ImportNumber.Parse(t, Finance.ImportNumber.ThreeDigitTail.Decimal) : null;
    }

    /// <summary>
    /// The choice against what the source has (the draft's zeig): a way of showing that does not go with the source becomes the last one that does, and what does not apply is left out of the card.
    /// </summary>
    public OwnShape Shape(OwnData data)
    {
        var parts = data.Parts;
        var usual = parts.Where(p => p.InAll).Select(p => p.Id).ToList();
        var checkedIds = parts.Count < 2 || Ids is null ? (parts.Count < 2 ? parts.Select(p => p.Id).ToList() : usual) : parts.Where(p => Ids.Contains(p.Id)).Select(p => p.Id).ToList();
        checkedIds = [.. checkedIds.Where(id => !(parts.First(p => p.Id == id).Group is { } group && checkedIds.Contains(group)))];
        var n = checkedIds.Count;
        var how = Look([]).How;
        var course = how is OwnCard.Line or OwnCard.Bars;
        var split = !(n < 2 || how is OwnCard.Pie or OwnCard.Meters || What == OwnCard.InOut && how != OwnCard.Number);
        var apart = split && Apart;
        var colour = !(how == OwnCard.Pie || apart && n > 1 && how != OwnCard.Meters || What == OwnCard.InOut && n > 1 && how != OwnCard.Number);
        var compare = how != OwnCard.Meters;
        var all = parts.Count < 2 || checkedIds.Count == usual.Count && checkedIds.All(usual.Contains);
        var card = new OwnCard(What, how, apart, all ? [] : checkedIds, course ? Months : 12, compare ? Compare : "none", course ? Amount(Target) : null, colour ? Colour : null);
        return new(card, checkedIds, Nothing: parts.Count > 0 && n == 0, TooMany: !all && n > OwnCard.MaxIds, Which: parts.Count >= 2, Split: split, Course: course, Compare: compare, Colour: colour);
    }
}

/// <summary>A choice made to hold, and what of the window applies to it.</summary>
public sealed record OwnShape(OwnCard Card, IReadOnlyList<string> Checked, bool Nothing, bool TooMany, bool Which, bool Split, bool Course, bool Compare, bool Colour);
