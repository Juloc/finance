using Base.Ui;

namespace Finance.Pages;

/// <summary>
/// A line of a dialog that says one thing about the thing and leads to the page where it is changed (a booking's category, its collections, its transfer): the label, what it is now (words from data, or a text key, or "none"), and a
/// chevron: a <see cref="ListRow"/> whose whole row is the link. A line without a place to go (<paramref name="href"/> null) is only the fact. Every change is a page of its own address (DIALOG-01).
/// </summary>
public sealed class LinkRow(string labelKey, string? text, string? href, string? valueKey = null) : IComponent
{
    /// <summary>What it is now as a part of its own (an account with its sign); wins over the words.</summary>
    public IComponent? Value { get; init; }

    public void Write(ref Html h)
    {
        IComponent value = Value ?? (!string.IsNullOrEmpty(text) ? new Text(text) : valueKey is not null ? new T(valueKey) : new T("common.none"));
        IComponent[] end = href is null ? [] : [new Piece((ref Html w) => Icon.Write(ref w, Ic.Right, "chev"))];
        new RowList(new ListRow(null, new T(labelKey), value, end) { Href = href }).Write(ref h);
    }
}
