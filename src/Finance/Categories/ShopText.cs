using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Finance.Bookings;

namespace Finance.Categories;

/// <summary>
/// A counterparty as the shop recognition reads it (pure): upper case, umlauts and accents written out (<c>Ä</c> and <c>AE</c> are the same), tokens. Also the
/// guards that keep a person from being taken for a shop.
/// </summary>
public static partial class ShopText
{
    public static string Fold(string text)
    {
        var s = new StringBuilder(text.Length);
        foreach (var c in text.ToUpperInvariant())
            s.Append(c switch { 'Ä' => "AE", 'Ö' => "OE", 'Ü' => "UE", 'ẞ' or 'ß' => "SS", 'É' or 'È' or 'Ê' => "E", 'Á' or 'À' => "A", _ => null } ?? c.ToString());
        return s.ToString();
    }

    public static string[] Tokens(string text) => Counterparty.Normalise(Fold(text)).Split(' ', StringSplitOptions.RemoveEmptyEntries);

    // a payment service in front of the shop: what stands behind the star is the shop ("PayPal Europe" has none and stays)
    [GeneratedRegex(@"^\s*(?:(?:SUMUP|IZETTLE|ZETTLE|PAYPAL|SQ)\s*\*|LS\s)\s*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex Service();

    /// <summary>The tokens of the shop's name in a counterparty as the bank wrote it: without the payment service in front and without the town behind the <c>//</c> of a card string.</summary>
    public static string[] Shop(string counterparty)
    {
        var name = Service().Replace(counterparty, "");
        var card = name.IndexOf("//", StringComparison.Ordinal);
        if (card > 0) name = name[..card];
        return Tokens(name);
    }

    private static readonly HashSet<string> LegalForms = new(StringComparer.Ordinal) { "AG", "GMBH", "MBH", "KG", "OHG", "GBR", "SE", "UG", "EK", "EV", "EG", "KGAA", "SA", "SARL", "BV", "NV", "INC", "LTD", "LLC", "PLC", "AB" };

    // common German first names: a first name beside a surname is a person, not a shop
    private static readonly HashSet<string> FirstNames = [.. Tokens(
        """
        Alexander Andrea Andreas Angela Angelika Anja Anke Anna Anne Annette Antje Barbara Bastian Beate Benjamin Bernd Bettina Birgit Brigitte Carina Carmen Carola Carsten Christa Christian Christiane Christina Christine
        Christoph Claudia Clemens Cornelia Daniel Daniela David Dennis Dieter Dirk Dominik Doris Elisabeth Elke Emil Emma Erik Erika Ernst Eva Fabian Felix Florian Frank Franz Friedrich Gabriele Georg Gerd Gerhard Gisela Günter
        Günther Hannah Hans Harald Heike Heinz Helga Helmut Herbert Holger Horst Ingrid Jan Jana Janina Jennifer Jens Jessica Joachim Johanna Johannes Jonas Jörg Josef Julia Julian Juliane Jürgen Karin Karl Katharina Kathrin Katja
        Katrin Kerstin Klaus Kristin Lara Lars Laura Lea Lena Leon Leonie Lisa Lukas Manfred Manuel Manuela Marc Marcel Marco Maria Marie Marina Mario Marion Markus Martin Martina Mathias Matthias Max Maximilian Melanie Michael
        Michaela Monika Moritz Nadine Nicole Niklas Nina Olaf Oliver Patrick Paul Peter Petra Philipp Rainer Ralf Rebecca Regina Reinhard Renate Rene Robert Roland Rolf Sabine Sabrina Sandra Sara Sarah Sascha Sebastian Silke Simon
        Simone Sonja Sophie Stefan Stefanie Steffen Stephan Susanne Sven Tanja Thomas Thorsten Tim Timo Tobias Tom Torsten Ulrich Ulrike Ursula Ute Uwe Vanessa Volker Walter Werner Wilhelm Wolfgang Yvonne Ahmet Ali Ayse Fatma Mehmet Mustafa Hakan Murat Agnieszka Piotr Krzysztof Anton Ben Elias Finn Henry Louis Noah Ella Mia Lina Herr Frau
        """.Replace('\n', ' ').Replace('\r', ' '))];

    public static bool IsLegalForm(string token) => LegalForms.Contains(token);

    /// <summary>A token beside <paramref name="name"/> (a run of the tokens at <paramref name="start"/>) reads as a person: a first name or a form of address, and no legal form says it is a company.</summary>
    public static bool ReadsAsPerson(string[] tokens, int start, int length)
    {
        var first = false;
        for (var i = 0; i < tokens.Length; i++)
        {
            if (LegalForms.Contains(tokens[i])) return false;
            if (i < start || i >= start + length) first |= FirstNames.Contains(tokens[i]);
        }
        return first;
    }

    [GeneratedRegex(@"KARTE|GIROCARD|\bELV\b|DEBITK|\bVISA\b|MASTERCARD|MAESTRO|\bPOS\b|\bEC\b|KAUFUMSATZ|SUMUP|ZETTLE", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex CardWords();

    /// <summary>A booking from an account (the other side has an IBAN) and nothing says a card paid it: it may be a person's.</summary>
    public static bool FromAnAccount(bool hasIban, string counterparty, string purpose, string? mcc) => hasIban && string.IsNullOrWhiteSpace(mcc) && !CardWords().IsMatch(purpose) && !CardWords().IsMatch(counterparty);
}
