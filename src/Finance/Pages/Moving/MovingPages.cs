using Base.Ui;

namespace Finance.Pages;

// STOPGAP of the move to base 1.0 (docs/MOVE-1.0.md): every address of the menu answers with a page that says this part is being moved, in the app's look, so the frame, the menu and the sign-in work
// from the first step. One class per address (a page is one class, one route); each step of the move (M1 to M7) replaces the classes of its area by the real pages and deletes them from here.

/// <summary>The page of an address whose part has not moved yet: the title of its area and <see cref="Moving"/>.</summary>
public abstract class MovingPage(string titleKey) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page)
    {
        page.Title(titleKey).Layout("narrow stack");
        page.Add(new Moving());
    }
}

[Page("/", FinanzenHost.Perm.Read)]
public sealed class StartMovingPage() : MovingPage("nav.start");

[Page("/accounts", FinanzenHost.Perm.Read)]
public sealed class AccountsMovingPage() : MovingPage("nav.accounts");

[Page("/bookings", FinanzenHost.Perm.Read)]
public sealed class BookingsMovingPage() : MovingPage("nav.bookings");

[Page("/bookings/review", FinanzenHost.Perm.Read)]
public sealed class BookingsReviewMovingPage() : MovingPage("nav.bookings");

[Page("/bookings/transfers", FinanzenHost.Perm.Read)]
public sealed class BookingsTransfersMovingPage() : MovingPage("nav.bookings");

[Page("/bookings/f/{filter}", FinanzenHost.Perm.Read)]
public sealed class BookingsFilterMovingPage() : MovingPage("nav.bookings");

[Page("/bookings/{accountId:guid}", FinanzenHost.Perm.Read)]
public sealed class BookingsOfAccountMovingPage() : MovingPage("nav.bookings");

[Page("/categories", FinanzenHost.Perm.Read)]
public sealed class CategoriesMovingPage() : MovingPage("categories.title");

[Page("/rules", FinanzenHost.Perm.Read)]
public sealed class RulesMovingPage() : MovingPage("rules.title");

[Page("/merchants", FinanzenHost.Perm.Read)]
public sealed class MerchantsMovingPage() : MovingPage("merchants.title");

[Page("/collections", FinanzenHost.Perm.Read)]
public sealed class CollectionsMovingPage() : MovingPage("collections.title");

[Page("/collections/{id:guid}", FinanzenHost.Perm.Read)]
public sealed class CollectionMovingPage() : MovingPage("collections.title");

[Page("/contracts", FinanzenHost.Perm.Read)]
public sealed class ContractsMovingPage() : MovingPage("nav.plan");

[Page("/contracts/{id:guid}", FinanzenHost.Perm.Read)]
public sealed class ContractMovingPage() : MovingPage("nav.plan");

[Page("/budgets", FinanzenHost.Perm.Read)]
public sealed class BudgetsMovingPage() : MovingPage("nav.plan");

[Page("/budgets/{id:guid}", FinanzenHost.Perm.Read)]
public sealed class BudgetMovingPage() : MovingPage("nav.plan");

[Page("/forecast", FinanzenHost.Perm.Read)]
public sealed class ForecastMovingPage() : MovingPage("forecast.title");

[Page("/forecast/{q}", FinanzenHost.Perm.Read)]
public sealed class ForecastOfMovingPage() : MovingPage("forecast.title");

[Page("/wealth", FinanzenHost.Perm.Read)]
public sealed class WealthMovingPage() : MovingPage("nav.wealth");

[Page("/tax", FinanzenHost.Perm.Read)]
public sealed class TaxMovingPage() : MovingPage("tax.title");

[Page("/tax/{year:int}", FinanzenHost.Perm.Read)]
public sealed class TaxYearMovingPage() : MovingPage("tax.title");

[Page("/tax/{year:int}/print", FinanzenHost.Perm.Read)]
public sealed class TaxPrintMovingPage() : MovingPage("tax.title");

[Page("/analysis", FinanzenHost.Perm.Read)]
public sealed class AnalysisMovingPage() : MovingPage("nav.analysis");

[Page("/analysis/{q}", FinanzenHost.Perm.Read)]
public sealed class AnalysisOfMovingPage() : MovingPage("nav.analysis");

[Page("/settings", FinanzenHost.Perm.Read)]
public sealed class SettingsMovingPage() : MovingPage("settings.title");

[Page("/settings/sharing", FinanzenHost.Perm.Read)]
public sealed class SettingsSharingMovingPage() : MovingPage("settings.sharing");

[Page("/settings/banks", FinanzenHost.Perm.Read)]
public sealed class SettingsBanksMovingPage() : MovingPage("settings.banks");

[Page("/settings/banks/choose/{chooseId:guid}", FinanzenHost.Perm.Read)]
public sealed class SettingsBanksChooseMovingPage() : MovingPage("settings.banks");

[Page("/settings/data", FinanzenHost.Perm.Read)]
public sealed class SettingsDataMovingPage() : MovingPage("data.title");

[Page("/settings/tax", FinanzenHost.Perm.Read)]
public sealed class SettingsTaxMovingPage() : MovingPage("tax.title");

[Page("/settings/import", FinanzenHost.Perm.Read)]
public sealed class SettingsImportMovingPage() : MovingPage("settings.import");

[Page("/settings/import/{accountId:guid}", FinanzenHost.Perm.Read)]
public sealed class SettingsImportAccountMovingPage() : MovingPage("settings.import");
