using Base.Core;
using Base.Web;
using Finance.Services;

namespace Finance.Setup;

/// <summary>The keys of the steps of the guided setup, in their order (docs/PAGES.md, Einrichtung). The frame itself (step bar, navigation, resume, banner, end card) is the base's (<c>/setup/steps</c>).</summary>
public static class SetupSteps
{
    public const string Hi = "hi", Way = "way", Legal = "legal", Eb = "eb", Fints = "fints", Bank = "bank", Accounts = "accounts", Import = "import";

    public static readonly IReadOnlyList<string> Ways = ["eb", "fints", "both"];
}

/// <summary>What exists, read live: each fact is the check of one step (nothing here is stored).</summary>
public sealed record SetupFacts(bool LegalDone, bool EbSaved, bool EbActive, bool FintsConnection, bool BankConnected, bool ImportApplied);

/// <summary>The steps Finanzen declares to the base's guided setup (<c>BaseAppOptions.Setup</c>), and the key file rule of the Enable Banking step.</summary>
public static class FinanceSetup
{
    /// <summary>Whether a way shows the Enable Banking steps (Datenschutz, Enable Banking): every way but FinTS alone. No way chosen yet is the suggestion (Enable Banking).</summary>
    public static bool UsesEb(string? way) => way is not "fints";

    public static bool UsesFints(string? way) => way is "fints" or "both";

    private static Func<SetupCall, ValueTask<bool>> Asks(Func<SetupView, bool> question) => async call =>
        await call.Run(call.Service<ReadSetup>(), false) is { Ok: true } r && question(r.Value);

    private static SetupStep Step(string key, string en, string de, string textEn, string textDe, string link, bool maySkip, Func<SetupCall, ValueTask<bool>>? done, Func<SetupCall, ValueTask<bool>>? applies = null) =>
        new(key, new Localized(en, de), new Localized(textEn, textDe), link, maySkip, done) { Scope = SetupScope.Person, Permission = FinanzenHost.Perm.Write, Applies = applies };

    /// <summary>
    /// The steps in their old order. All are Person steps (each person has their own Enable Banking application, legal texts, connections and way); the only installation-wide datum, the FinTS product id, is entered inside the FinTS step by an administrator
    /// but the step itself is done by the person's own FinTS connection.
    /// </summary>
    public static IReadOnlyList<SetupStep> Declared { get; } =
    [
        Step(SetupSteps.Hi, "Before we start", "Bevor es losgeht", "What you need, and what this installation already has.", "Was du brauchst und was diese Installation schon hat.", "/einrichtung/hi", false, null),
        // HasForm = true once base 2.0.1-dev.51 is synced
        Step(SetupSteps.Way, "How Finanzen fetches your bank", "Wie Finanzen deine Bank abruft", "Choose Enable Banking, FinTS or both.", "Wähle Enable Banking, FinTS oder beides.", "/einrichtung/way", false, Asks(v => v.Way is not null)),
        // HasForm = true once base 2.0.1-dev.51 is synced
        Step(SetupSteps.Legal, "Privacy and terms", "Datenschutz und Bedingungen", "Enable Banking wants a privacy policy and terms of service for your application.", "Enable Banking will für deine Anwendung Datenschutz und Nutzungsbedingungen sehen.", "/settings/legal", false, Asks(v => v.Facts.LegalDone), Asks(v => UsesEb(v.Way))),
        // HasForm = true once base 2.0.1-dev.51 is synced
        Step(SetupSteps.Eb, "Set up Enable Banking", "Enable Banking einrichten", "Create your own application there and store its key file here.", "Lege dort eine eigene Anwendung an und lege ihre Schlüsseldatei hier ab.", "/einrichtung/eb", false, Asks(v => v.Facts.EbSaved && v.Facts.EbActive), Asks(v => UsesEb(v.Way))),
        // HasForm = true once base 2.0.1-dev.51 is synced
        Step(SetupSteps.Fints, "Set up FinTS", "FinTS einrichten", "The product number and the connection to your bank.", "Die Produktnummer und die Verbindung zu deiner Bank.", "/einrichtung/fints", false, Asks(v => v.Facts.FintsConnection), Asks(v => UsesFints(v.Way))),
        // HasForm = true once base 2.0.1-dev.51 is synced
        Step(SetupSteps.Bank, "Connect your bank", "Bank verbinden", "Sign in at your bank and choose which accounts Finanzen fetches.", "Melde dich bei deiner Bank an und wähle die Konten, die Finanzen abruft.", "/einrichtung/bank", false, Asks(v => v.Facts.BankConnected)),
        Step(SetupSteps.Accounts, "Check your accounts", "Konten prüfen", "Look at the names of your accounts and change them if you like.", "Sieh dir die Namen deiner Konten an und ändere sie, wenn du magst.", "/accounts", false, null),
        Step(SetupSteps.Import, "Older bookings", "Ältere Buchungen", "Your bank often delivers only the last months. Older bookings come from a file (optional).", "Deine Bank liefert oft nur die letzten Monate. Ältere Buchungen kommen aus einer Datei (freiwillig).", "/settings/import", true, Asks(v => v.Facts.ImportApplied)),
    ];

    /// <summary>The application id is the file's name without ".pem", a UUID.</summary>
    public static string? AppIdOfFile(string? fileName)
    {
        if (fileName is null) return null;
        var name = Path.GetFileName(fileName.Replace('\\', '/'));
        if (!name.EndsWith(".pem", StringComparison.OrdinalIgnoreCase)) return null;
        var stem = name[..^4];
        return Guid.TryParseExact(stem, "D", out var id) ? id.ToString("D") : null;
    }
}
