using System.Text.RegularExpressions;

namespace Finance.Banks.EnableBanking;

/// <summary>How a sign-in field of a bank is shown: the text keys that replace the provider's own words (null: the provider's title and description stay) and the kind of input.</summary>
public sealed record EbFieldLook(string? LabelKey, string? HintKey, string InputType);

/// <summary>
/// The provider's titles of a bank's sign-in fields are short or in English, so a small table gives the fields of particular banks words of their own (FullWorth's
/// way). It is matched on the bank's name, then on the field's name and title together; without a match the provider's text stays. A field whose name looks like a
/// password or a PIN is a password input either way; a phone field is a <c>tel</c> input.
/// </summary>
public static class EbFieldTexts
{
    private static readonly Regex Secret = new("pin|passw|kennw|secret|pwd", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private static readonly Regex Phone = new("phone|mobile|msisdn|telefon|handy|mobil", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    /// <summary>The look of one field. Phone before PIN, as a title such as "Mobile PIN" is more a PIN than a number: the order is the one of the table, a PIN wins when both match.</summary>
    public static EbFieldLook Of(string bank, EbCredentialField field)
    {
        var probe = field.Name + " " + field.Title;
        var secret = Secret.IsMatch(probe);
        var phone = !secret && Phone.IsMatch(probe);
        if (bank.Contains("C24", StringComparison.OrdinalIgnoreCase))
        {
            if (secret) return new("banks.cred.c24.pin", "banks.cred.c24.pin_hint", "password");
            // C24 signs in with the mobile number and the PIN; its login field is named "Login Name" by the provider, so every field that is not the PIN is the number
            return new("banks.cred.c24.mobile", "banks.cred.c24.mobile_hint", "tel");
        }
        return new(null, null, secret ? "password" : phone ? "tel" : "text");
    }
}
