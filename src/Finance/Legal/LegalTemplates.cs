namespace Finance.Legal;

/// <summary>
/// The prepared privacy text and terms text (German and English) of a person who uses Finanzen privately, and what is done with them: the placeholders <c>[Name]</c>, <c>[Adresse]</c> and <c>[E-Mail]</c> are filled from the person's entries, and a text is split into
/// blocks for the page. The format of a text is plain: a line <c># Title</c> (the title of the page), <c>## Heading</c>, a block of lines separated from the next by an empty line, and lines that start with <c>- </c> as a list.
/// Pure: no clock, no database. The texts promise nothing beyond what the app does (private use, data from the bank, stored on this server, not passed on); they are no legal advice.
/// </summary>
public static class LegalTemplates
{
    public const string Privacy = "privacy", Terms = "terms", De = "de", En = "en";

    public static bool IsKind(string? kind) => kind is Privacy or Terms;
    public static bool IsLang(string? lang) => lang is De or En;

    /// <summary>The prepared text of a kind in a language, with its placeholders still in it.</summary>
    public static string Default(string kind, string lang) => (kind, lang) switch
    {
        (Privacy, En) => PrivacyEn,
        (Terms, De) => TermsDe,
        (Terms, En) => TermsEn,
        _ => PrivacyDe,
    };

    /// <summary>The text with the person's entries in the place of the placeholders. An entry that is empty leaves its placeholder, so a gap stays visible instead of making a sentence wrong.</summary>
    public static string Fill(string text, string name, string address, string email)
    {
        string Put(string t, string[] holders, string value) => value.Length == 0 ? t : holders.Aggregate(t, (s, h) => s.Replace(h, value, StringComparison.Ordinal));
        text = Put(text, ["[Name]"], name);
        text = Put(text, ["[Adresse]", "[Address]"], address);
        return Put(text, ["[E-Mail]", "[E-mail]"], email);
    }

    /// <summary>Line breaks as one kind, so a text from a browser compares with the prepared one.</summary>
    public static string Normalize(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n').Trim();

    public enum Part { Title, Heading, Paragraph, Item }

    public readonly record struct Block(Part Part, string Text);

    /// <summary>The blocks of a text in order; a paragraph keeps its line breaks.</summary>
    public static IReadOnlyList<Block> Blocks(string text)
    {
        var blocks = new List<Block>();
        var lines = new List<string>();
        void Flush()
        {
            if (lines.Count > 0) blocks.Add(new(Part.Paragraph, string.Join('\n', lines)));
            lines.Clear();
        }
        foreach (var raw in Normalize(text).Split('\n'))
        {
            var line = raw.TrimEnd();
            if (line.Length == 0) Flush();
            else if (line.StartsWith("## ", StringComparison.Ordinal)) { Flush(); blocks.Add(new(Part.Heading, line[3..].Trim())); }
            else if (line.StartsWith("# ", StringComparison.Ordinal)) { Flush(); blocks.Add(new(Part.Title, line[2..].Trim())); }
            else if (line.StartsWith("- ", StringComparison.Ordinal)) { Flush(); blocks.Add(new(Part.Item, line[2..].Trim())); }
            else lines.Add(line);
        }
        Flush();
        return blocks;
    }

    private const string PrivacyDe = """
# Datenschutzerklärung

Diese Erklärung gilt für die Finanz-App „Finanzen“. [Name] betreibt sie für den eigenen, privaten Gebrauch auf einem eigenen Server.

## Wer verantwortlich ist

[Name]
[Adresse]
E-Mail: [E-Mail]

## Wofür die App dient

Die App ist nur für den privaten, nicht gewerblichen Überblick über die eigenen Finanzen von [Name] und dem eigenen Haushalt da. Sie wird niemandem sonst angeboten.

## Welche Daten verarbeitet werden

- Kontodaten, Salden und Buchungen der Konten, die [Name] selbst mit der App verbindet. Sie kommen von der Bank über Enable Banking (die Schnittstelle der Banken nach PSD2) oder über FinTS, oder aus Dateien, die [Name] selbst einliest.
- Angaben, die [Name] selbst einträgt, zum Beispiel Kategorien, Notizen und Budgets.

## Wo die Daten liegen

Die Daten werden nur auf dem Server von [Name] gespeichert. Sie werden nicht an Dritte weitergegeben, nicht verkauft und nicht für Werbung oder Auswertungen benutzt. Der Abruf bei der Bank läuft über Enable Banking; für diese Vermittlung gelten deren Bedingungen.

## Auskunft und Löschung

Auf Anfrage an [E-Mail] gibt [Name] Auskunft über die gespeicherten Daten und löscht sie. Die Verbindung zu einer Bank kann jederzeit getrennt werden; dann wird nichts mehr abgerufen.

## Kontakt

[Name], [Adresse], E-Mail: [E-Mail]
""";

    private const string PrivacyEn = """
# Privacy policy

This policy covers the finance app "Finanzen". [Name] runs it for their own private use on a server of their own.

## Who is responsible

[Name]
[Address]
E-mail: [E-mail]

## What the app is for

The app is only for a private, non-commercial overview of the finances of [Name] and their own household. It is not offered to anyone else.

## What data is processed

- Account data, balances and bookings of the accounts that [Name] connects to the app. They come from the bank through Enable Banking (the interface of the banks under PSD2) or through FinTS, or from files that [Name] reads in.
- Entries that [Name] makes, for example categories, notes and budgets.

## Where the data is kept

The data is stored only on the server of [Name]. It is not passed on to third parties, not sold and not used for advertising or analysis. The bank is reached through Enable Banking; its terms apply to that service.

## Information and deletion

On request to [E-mail], [Name] gives information about the stored data and deletes it. The connection to a bank can be ended at any time; nothing is fetched after that.

## Contact

[Name], [Address], e-mail: [E-mail]
""";

    private const string TermsDe = """
# Nutzungsbedingungen

## Gegenstand

Die App „Finanzen“ wird von [Name] für den eigenen, privaten und nicht gewerblichen Gebrauch betrieben, für [Name] und den eigenen Haushalt.

## Keine weiteren Nutzer

Die App ist kein Angebot an die Öffentlichkeit. Es gibt keine weiteren Nutzer und keine Registrierung für andere; die Seiten dieser Installation sind nur für die Personen da, die [Name] selbst eingerichtet hat.

## Keine Gewähr

Die App wird ohne Gewähr betrieben, so wie sie ist. Sie ersetzt keine Beratung zu Steuern, Geldanlage oder Recht. Soweit das Gesetz es zulässt, wird für Schäden aus der Nutzung nicht gehaftet.

## Kontakt

[Name], [Adresse], E-Mail: [E-Mail]
""";

    private const string TermsEn = """
# Terms of use

## Subject

The app "Finanzen" is run by [Name] for their own private, non-commercial use, for [Name] and their own household.

## No other users

The app is not an offer to the public. There are no other users and no sign-up for others; this installation is only for the people that [Name] has set up.

## No warranty

The app is run as it is, without any warranty. It is not advice on taxes, investments or law. As far as the law allows, no liability is accepted for damage from its use.

## Contact

[Name], [Address], e-mail: [E-mail]
""";
}
