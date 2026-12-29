using Base.Ui;
using Finance.Accounts;
using Finance.Banks;

namespace Finance.Pages;

/// <summary>
/// The one way an account says which bank it is, by the bank's own sign: its picture, else the first letter of the bank in its colour (<see cref="BankLook"/>), and for an account without a bank the sign of its kind.
/// <see cref="AccountMark(AccountFace, BankPictures?)"/> is the sign of a row that is about the account; with <see cref="Named"/> it is the small sign and the name, where the account is one fact of a row. The bank and the last
/// digits are written only where two accounts would look alike, and always said in the tooltip and to a screen reader.
/// </summary>
public sealed class AccountMark(AccountFace face, BankPictures? pictures) : IComponent
{
    public bool Named { get; init; }

    /// <summary>The small sign without the name, where several stand side by side.</summary>
    public bool Small { get; init; }

    /// <summary>A bank by itself, for the head of its group.</summary>
    public static AccountMark Bank(string bank, BankPictures? pictures) => new(new AccountFace("", bank, "", null), pictures);

    /// <summary>The bank and the last digits, "Sparkasse …9012"; empty when there is neither.</summary>
    public static string Which(AccountFace face) => string.Join(' ', new[] { face.Bank, face.Digits is { Length: > 0 } last ? "…" + last : "" }.Where(x => x.Length > 0));

    /// <summary>The name a row writes beside the sign: the account's, with the bank and the last digits only where another account would look alike.</summary>
    public static string NameOf(AccountFace face) => face.Twin && Which(face).Length > 0 ? face.Name + " · " + Which(face) : face.Name;

    public void Write(ref Html h)
    {
        var which = Which(face);
        var full = string.Join(" · ", new[] { face.Name, which }.Where(x => x.Length > 0));
        h.Open(Tag.Span); if (Named) h.Class("cluster"u8); h.Set(Attr.Title, full);
        var bank = face.Bank.Length > 0;
        var picture = bank ? pictures?.AddressOf(face.Bank) : null;
        new Avatar(face.Bank)
        {
            Image = picture, IconName = bank ? null : AccountRows.KindIcon(face.Kind), Cat = BankLook.Tone(bank ? face.Bank : face.Kind), Square = true,
            Size = Named || Small ? AvatarSize.Small : AvatarSize.Row, // without the name beside it the sign says the account to a screen reader too
            Label = Small && !Named ? full : which.Length > 0 ? which : null,
        }.Write(ref h);
        if (Named)
        {
            h.Open(Tag.Span); h.Text(NameOf(face)); h.Close(Tag.Span);
        }
        h.Close(Tag.Span);
    }
}

/// <summary>The small signs of several accounts side by side (a budget over them), at most four and then how many more there are.</summary>
public sealed class AccountMarks(IEnumerable<Guid> accounts, IReadOnlyDictionary<Guid, AccountFace> faces, BankPictures? pictures) : IComponent
{
    public const int Most = 4;

    public void Write(ref Html h)
    {
        var known = accounts.Where(faces.ContainsKey).Select(id => faces[id]).ToList();
        if (known.Count == 0) return;
        h.Open(Tag.Span); h.Class("cluster"u8);
        foreach (var face in known.Take(Most)) new AccountMark(face, pictures) { Small = true }.Write(ref h);
        if (known.Count > Most) { h.Open(Tag.Span); h.Class("muted"u8); h.Text("+" + (known.Count - Most).ToString(System.Globalization.CultureInfo.InvariantCulture)); h.Close(Tag.Span); }
        h.Close(Tag.Span);
    }
}
