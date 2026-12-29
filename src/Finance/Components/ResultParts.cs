using Base.Ui;

namespace Finance.Pages;

/// <summary>A figure of a <see cref="ResultHead"/>: what it is, the value large, and a few words under it.</summary>
public sealed record ResultFigure(string LabelKey, IComponent Value, IComponent? Under = null);

/// <summary>
/// The large head of the page of one thing (a goal, a loan), as the page of a contract has it: its sign and name, a line about it, and its two or three figures. What is read stands first; the form is behind "Bearbeiten".
/// </summary>
public sealed class ResultHead(Avatar sign, string name, IComponent? sub, params ResultFigure[] figures) : IComponent
{
    public void Write(ref Html h)
    {
        h.Use(ContractWords.Css);
        h.Open(Tag.Section); h.Class("card"u8); h.Class("pad"u8); h.Class("vc-head"u8);
        h.Open(Tag.Div); h.Class("vc-who"u8);
        sign.Write(ref h);
        h.Open(Tag.Div);
        h.Open(Tag.H2); h.Text(name); h.Close(Tag.H2);
        if (sub is not null) { h.Open(Tag.Span); h.Class("vt-rm"u8); sub.Write(ref h); h.Close(Tag.Span); }
        h.Close(Tag.Div);
        h.Close(Tag.Div);
        foreach (var f in figures)
        {
            h.Open(Tag.Div); h.Class("vc-z"u8);
            h.Open(Tag.Span); h.T(f.LabelKey); h.Close(Tag.Span);
            h.Open(Tag.B); f.Value.Write(ref h); h.Close(Tag.B);
            if (f.Under is not null) { h.Open(Tag.Span); f.Under.Write(ref h); h.Close(Tag.Span); }
            h.Close(Tag.Div);
        }
        h.Close(Tag.Section);
    }
}

/// <summary>The page of one thing: its head over its columns (one below the other on a phone). An empty column is left out.</summary>
public sealed class ResultScreen(IComponent head, params IComponent[][] columns) : IComponent
{
    public void Write(ref Html h)
    {
        h.Use(ContractWords.Css);
        var shown = columns.Where(c => c.Length > 0).ToList();
        h.Open(Tag.Div); h.Class("vc"u8);
        head.Write(ref h);
        h.Open(Tag.Div); h.Class("vc-cols"u8); if (shown.Count is 1 or 2) h.Class(shown.Count == 1 ? "vc-n1"u8 : "vc-n2"u8);
        foreach (var column in shown)
        {
            h.Open(Tag.Div); h.Class("vc-col"u8);
            foreach (var part in column) part.Write(ref h);
            h.Close(Tag.Div);
        }
        h.Close(Tag.Div);
        h.Close(Tag.Div);
    }
}

/// <summary>A part of the page of one thing: its title over a card.</summary>
public sealed class ResultPart(string titleKey, params IComponent[] body) : IComponent
{
    /// <summary>The body brings its own box (the rows of a list); without it, it stands in a card.</summary>
    public bool Bare { get; init; }

    /// <summary>What stands small at the right of the title: the time the figures of the rows are of.</summary>
    public IComponent? Right { get; init; }

    public const string Css = "p/ResultParts.css";

    public void Write(ref Html h)
    {
        h.Use(Css);
        h.Open(Tag.Div); h.Class("vc-part"u8);
        h.Open(Tag.H2); h.Class("vc-title"u8);
        h.Open(Tag.Span); h.T(titleKey); h.Close(Tag.Span);
        if (Right is not null) { h.Open(Tag.Small); Right.Write(ref h); h.Close(Tag.Small); }
        h.Close(Tag.H2);
        if (!Bare) { h.Open(Tag.Section); h.Class("card"u8); h.Class("pad"u8); h.Class("vc-price"u8); }
        foreach (var part in body) part.Write(ref h);
        if (!Bare) h.Close(Tag.Section);
        h.Close(Tag.Div);
    }
}

/// <summary>What was entered about a thing, a line each: the word and its value. A fact without a value is left out.</summary>
public sealed class ResultFacts(IEnumerable<(string Key, IComponent? Value)> facts) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Dl); h.Class("vc-facts"u8);
        foreach (var (key, value) in facts)
        {
            if (value is null) continue;
            h.Open(Tag.Dt); h.T(key); h.Close(Tag.Dt);
            h.Open(Tag.Dd); value.Write(ref h); h.Close(Tag.Dd);
        }
        h.Close(Tag.Dl);
    }
}

/// <summary>A row of <see cref="ResultRows"/>: its sign, two lines, a figure at its end; with an address a tap opens it.</summary>
public sealed record ResultRow(IComponent? Sign, IComponent Title, IComponent? Sub, IComponent? End, string? Href = null)
{
    /// <summary>A key at the end of a row that leads nowhere itself.</summary>
    public IComponent? Key { get; init; }
}

/// <summary>Rows in the tray of the contract pages, the look of the payments of a contract.</summary>
public sealed class ResultRows(IEnumerable<ResultRow> rows) : IComponent
{
    public void Write(ref Html h)
    {
        h.Use(ContractWords.Css);
        h.Open(Tag.Ul); h.Class("vt-tray"u8); h.Class("vc-payments"u8);
        foreach (var r in rows)
        {
            h.Open(Tag.Li);
            h.Open(r.Href is null ? Tag.Div : Tag.A); h.Class("vt-row"u8); h.Class("vc-pay"u8); if (r.Sign is null) h.Class("vc-plain"u8); if (r.Href is not null) h.Set(Attr.Href, r.Href);
            r.Sign?.Write(ref h);
            h.Open(Tag.Span); h.Class("vt-g"u8);
            h.Open(Tag.Span); h.Class("vt-rn"u8); r.Title.Write(ref h); h.Close(Tag.Span);
            if (r.Sub is not null) { h.Open(Tag.Span); h.Class("vt-rm"u8); r.Sub.Write(ref h); h.Close(Tag.Span); }
            h.Close(Tag.Span);
            if (r.End is not null) { h.Open(Tag.Span); h.Class("vt-num"u8); h.Open(Tag.B); r.End.Write(ref h); h.Close(Tag.B); h.Close(Tag.Span); }
            r.Key?.Write(ref h);
            h.Close(r.Href is null ? Tag.Div : Tag.A);
            h.Close(Tag.Li);
        }
        h.Close(Tag.Ul);
    }
}
