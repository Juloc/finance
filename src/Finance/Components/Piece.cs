using Base.Ui;

namespace Finance.Pages;

/// <summary>Writes into the page's writer.</summary>
public delegate void WriteTo(ref Html h);

/// <summary>A few words or marks written in place, as the line of a <see cref="ListRow"/> needs them (the base's parts take components, and a component is a class).</summary>
public sealed class Piece(WriteTo write) : IComponent
{
    public void Write(ref Html h) => write(ref h);
}

/// <summary>A link around a component.</summary>
public sealed class Link(string href, IComponent inner) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.A); h.Set(Attr.Href, href); inner.Write(ref h); h.Close(Tag.A);
    }
}
