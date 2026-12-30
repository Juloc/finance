using Base.Ui;
using Finance.Accounts;
using Finance.Banks;
using Finance.Services;

namespace Finance.Pages;

/// <summary>
/// The one way an account says which bank it is, by the bank's own sign: its picture, else the bank's short name or first letter in its colour (<see cref="BankLook"/>), and for an account without a bank the sign of its kind.
/// <see cref="AccountMark(AccountFace, BankPictures?)"/> is the sign of a row that is about the account; with <see cref="Named"/> it is the sign in the line and the name, where the account is one fact of a row. The bank and the last
/// digits are written only where two accounts would look alike, and always said in the tooltip and to a screen reader.
/// </summary>
public sealed class AccountMark(AccountFace face, BankPictures? pictures) : IComponent
{
    /// <summary>The sign in a line of text before the name (<see cref="SignName"/>): where the account is one fact beside others.</summary>
    public bool Named { get; init; }

    /// <summary>The small sign without the name, where several stand side by side (a choice of the filter).</summary>
    public bool Small { get; init; }

    /// <summary>The sign without the name, as high as the line it stands in.</summary>
    public bool Inline { get; init; }

    /// <summary>The sign, then the name as plain text of the line: in a line that is cut at its end the name ends in an ellipsis (a sign with its name as one piece is cut without one).</summary>
    public bool Flat { get; init; }

    /// <summary>The same mark as <see cref="Flat"/>.</summary>
    public AccountMark InLine() => new(face, pictures) { Flat = true };

    /// <summary>A bank by itself, for the head of its group.</summary>
    public static AccountMark Bank(string bank, BankPictures? pictures) => new(new AccountFace("", bank, "", null), pictures);

    /// <summary>The sign and name of an account of a list of names (its name carries what tells it apart already).</summary>
    public static AccountMark Of(ChoiceName account, BankPictures? pictures) => new(new AccountFace(account.Name, account.Bank ?? "", account.Kind ?? "", account.Digits), pictures) { Named = true };

    /// <summary>The sign and name of the account a fact of a row names, where its face is known; else the name alone.</summary>
    public static void Line(ref Html h, AccountFace? face, string name, BankPictures? pictures)
    {
        if (face is null) h.Text(name); else new AccountMark(face, pictures) { Named = true }.Write(ref h);
    }

    /// <summary>The bank and the last digits, "Sparkasse …9012"; empty when there is neither.</summary>
    public static string Which(AccountFace face) => string.Join(' ', new[] { face.Bank, face.Digits is { Length: > 0 } last ? "…" + last : "" }.Where(x => x.Length > 0));

    /// <summary>The name a row writes beside the sign: the account's, with the bank and the last digits only where another account would look alike.</summary>
    public static string NameOf(AccountFace face) => face.Twin && Which(face).Length > 0 ? face.Name + " · " + Which(face) : face.Name;

    public void Write(ref Html h)
    {
        var which = Which(face);
        var full = string.Join(" · ", new[] { face.Name, which }.Where(x => x.Length > 0));
        if (Named)
        {
            new SignName(Sign(ref h, AvatarSize.Inline, null, null), NameOf(face)) { Title = face.Twin || which.Length == 0 ? null : which }.Write(ref h);
            return;
        }
        if (Flat) { Sign(ref h, AvatarSize.Inline, face.Twin || which.Length == 0 ? null : which, which.Length == 0 ? null : which).Write(ref h); h.Text(" " + NameOf(face)); return; }
        if (Inline) { Sign(ref h, AvatarSize.Inline, full, full).Write(ref h); return; }
        if (Small) { Sign(ref h, AvatarSize.Small, full, null).Write(ref h); return; }
        h.Open(Tag.Span); h.Set(Attr.Title, full);
        // the sign says the account to a screen reader, the name stands beside it
        Sign(ref h, AvatarSize.Row, which.Length > 0 ? which : null, null).Write(ref h);
        h.Close(Tag.Span);
    }

    /// <summary>The sign as the tile of a fact, the name stands beside it.</summary>
    public Avatar Tile(ref Html h) => Sign(ref h, AvatarSize.Tray, null, null);

    // a bank without a picture: its short name where it has up to three letters, else its first one, in its own colour where the app knows the bank
    private Avatar Sign(ref Html h, AvatarSize size, string? label, string? title)
    {
        var bank = face.Bank.Length > 0;
        var picture = bank ? pictures?.AddressOf(face.Bank) : null;
        var (own, letters) = bank && picture is null ? BankLook.Short(face.Bank) : default;
        if (own is not null) h.Use(AccountCards.Css);
        return new Avatar(face.Bank)
        {
            Image = picture, IconName = bank ? null : AccountRows.KindIcon(face.Kind), Cat = BankLook.Tone(bank ? face.Bank : face.Kind), Own = own, Letters = letters, Square = true,
            Size = size, Label = label, Title = title,
        };
    }
}

/// <summary>The small signs of several accounts side by side (a budget over them), at most four and then how many more there are.</summary>
public sealed class AccountMarks(IEnumerable<Guid> accounts, IReadOnlyDictionary<Guid, AccountFace> faces, BankPictures? pictures) : IComponent
{
    public const int Most = 4;

    /// <summary>One account alone is said by its name too, after a dot: where the line has room for it.</summary>
    public bool NameOne { get; init; }

    public void Write(ref Html h)
    {
        var known = accounts.Where(faces.ContainsKey).Select(id => faces[id]).ToList();
        if (known.Count == 0) return;
        if (NameOne && known.Count == 1) { h.Text(" · "); new AccountMark(known[0], pictures) { Named = true }.Write(ref h); return; }
        foreach (var face in known.Take(Most)) { h.Text(" "); new AccountMark(face, pictures) { Inline = true }.Write(ref h); }
        if (known.Count > Most) { h.Open(Tag.Span); h.Class("muted"u8); h.Text(" +" + (known.Count - Most).ToString(System.Globalization.CultureInfo.InvariantCulture)); h.Close(Tag.Span); }
    }
}
