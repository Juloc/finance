using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Web;
using Base.Web.Settings;
using Finance;
using Finance.Accounts;
using Finance.Analysis;
using Finance.Forecast;
using Finance.Hints;
using Finance.Start;
using Finance.Audit;
using Finance.Balances;
using Finance.Banks;
using Finance.Banks.EnableBanking;
using Finance.Banks.FinTs;
using Finance.Bookings;
using Finance.Categories;
using Finance.Budgets;
using Finance.Collections;
using Finance.Expected;
using Finance.Contracts;
using Finance.Depot;
using Finance.Transfers;
using Finance.Imports;
using Finance.Merchants;
using Finance.Loans;
using Finance.Rates;
using Finance.Wealth;
using Finance.Shares;
using Finance.Export;
using Finance.Jobs;
using Finance.Tax;

// The health check of the container: dotnet Finance.dll health
if (await BaseApp.RunCommandAsync(args) is { } exitCode) return exitCode;

var builder = WebApplication.CreateSlimBuilder(args);
// The one place where the app says what it is (read by /api/about, the sign-in pages and the people management).
builder.AddBase(new BaseAppOptions("finance", "Finanzen", typeof(Program).Assembly)
{
    Description = new Localized("Accounts, balances and bookings, exact to the cent.", "Konten, Kontostände und Buchungen, genau auf den Cent."),
    Icon = "wallet",
    AccentColor = "#272727",                          // the same colour as --accent-color in wwwroot/app.css (CLAUDE.md 4): FullWorth is black and white
    AccentHue = 150,
    Start = "/",
    // No read-only role: every person reads and changes only their own rows, and reading somebody else's comes only through a share (DATA-03,
    // milestone 8). A role the app does not honour would promise a restriction that nothing enforces.
    Roles =
    [
        new AppRole("admin", new Localized("Administrator", "Administration")),
        new AppRole("member", new Localized("Member", "Mitglied")),
    ],
    // which groups of accounts the person folded (Konten remembers it on every device)
    Settings = [SettingRule.TextList("accounts.folded", SettingScope.Person, maxItems: 100, maxLength: 40), SettingRule.TextList("categories.folded", SettingScope.Person, maxItems: 100, maxLength: 40), MerchantSettings.Rule, .. BankSettings.Rules(builder.Environment.IsDevelopment()), .. RateSettings.Rules(builder.Environment.IsDevelopment()), .. PriceSettings.Rules(builder.Environment.IsDevelopment()), .. ShareSettings.Rules],
    Migrations = [MigrationSet.FromAssembly(typeof(Program).Assembly, "app")],
});
builder.Services.AddSingleton<JobRegistry>();
builder.Services.AddSingleton<AppAuditStore>();
builder.Services.AddSingleton<AccountGroupStore>();
builder.Services.AddSingleton<AccountStore>();
builder.Services.AddSingleton<BalanceStore>();
builder.Services.AddSingleton<BookingStore>();
// what a booking is assigned (ARCHITECTURE 13): the one writer, the categories and rules, the one place that decides again
builder.Services.AddSingleton<BookingWriter>();
builder.Services.AddSingleton<Assigner>();
builder.Services.AddSingleton<CategoryStore>();
builder.Services.AddSingleton<RuleStore>();
builder.Services.AddSingleton<BookingCategories>();
builder.Services.AddSingleton<MerchantStore>();
builder.Services.AddSingleton<CollectionStore>();
builder.Services.AddSingleton<TransferRuleStore>();
builder.Services.AddSingleton<TransferService>();
builder.Services.AddSingleton<RefundStore>();
builder.Services.AddSingleton<SplitStore>();
builder.Services.AddSingleton<PictureStore>();
// contracts and budgets (ARCHITECTURE 14): read the bookings, write only the link
builder.Services.AddSingleton<ContractStore>();
builder.Services.AddSingleton<BudgetStore>();
builder.Services.AddSingleton<ExpectedStore>();
// the logo fetch (ARCHITECTURE 13.7): the name is resolved and checked where the connection is made, so only public addresses are ever connected to
builder.Services.AddSingleton<IAddressResolver, DnsAddressResolver>();
builder.Services.AddSingleton<PublicHttp>();
builder.Services.AddSingleton<PictureFetcher>();
builder.Services.AddSingleton<BalanceHistory>();
builder.Services.AddSingleton<ImportStore>();
builder.Services.AddSingleton<DryRunLists>();
// the background runner and its jobs (ARCHITECTURE 6.3)
builder.Services.AddSingleton<JobStateStore>();
builder.Services.AddSingleton<RunnerWake>();
// exchange rates (ARCHITECTURE 15.2): the table, the fetch through the same guarded handler as the logos, the job (first in the order: everything later converts), the report currency
builder.Services.AddSingleton(sp => new RatesConfig(sp.GetRequiredService<SettingsStore>(), builder.Environment.IsDevelopment()));
builder.Services.AddSingleton(new RatePace(TimeSpan.FromSeconds(1)));
builder.Services.AddSingleton<RateStore>();
builder.Services.AddSingleton<RateFetcher>();
builder.Services.AddSingleton<RateService>();
builder.Services.AddSingleton<ReportCurrency>();
builder.Services.AddSingleton<LoanStore>();
builder.Services.AddSingleton<LoanService>();
builder.Services.AddSingleton<AssetStore>();
builder.Services.AddSingleton<AssetService>();
// the depot (ARCHITECTURE 15.4): securities and prices, the ledger, the snapshots from the bank's reports, the free price source (same guarded handler as the logos and the rates)
builder.Services.AddSingleton(sp => new PriceConfig(sp.GetRequiredService<SettingsStore>(), builder.Environment.IsDevelopment()));
builder.Services.AddSingleton(new PricePace(TimeSpan.FromSeconds(1)));
builder.Services.AddSingleton<SecurityStore>();
builder.Services.AddSingleton<DepotStore>();
builder.Services.AddSingleton<DepotService>();
builder.Services.AddSingleton<PriceFeed>();
builder.Services.AddSingleton<PriceService>();
builder.Services.AddSingleton<WealthSources>();
builder.Services.AddSingleton<WealthStore>();
builder.Services.AddSingleton<WealthService>();
builder.Services.AddSingleton<AccountTotals>();
// the analysis (ARCHITECTURE 16.1): sums over counted_rows, computed when asked
builder.Services.AddSingleton<AnalysisStore>();
builder.Services.AddSingleton<AnalysisService>();
builder.Services.AddSingleton<ForecastService>();
// sharing a single account with another person (ARCHITECTURE 17): the shares, their limits, the reading through the shared views
builder.Services.AddSingleton<ShareConfig>();
builder.Services.AddSingleton<InviteLimiter>();
builder.Services.AddSingleton<ShareStore>();
builder.Services.AddSingleton<SharedReadStore>();
builder.Services.AddSingleton<SharedWrites>();
builder.Services.AddSingleton<SharedPlanning>();
builder.Services.AddSingleton<SharedAnswers>();
// the export of all data and its restore (ARCHITECTURE 18): written as a stream, read in through the one insert of bookings
builder.Services.AddSingleton<ExportLimits>();
builder.Services.AddSingleton<ExportLimiter>();
builder.Services.AddSingleton<ExportWriter>();
builder.Services.AddSingleton<ExportRestore>();
// taxes (ARCHITECTURE 20): what a person decided, the rules, the exports; Belege's receipts are not asked yet (a stopgap until the capabilities of phase I)
builder.Services.AddSingleton<TaxStore>();
builder.Services.AddSingleton<IReceiptLookup, NoReceipts>();
builder.Services.AddSingleton<TaxService>();
builder.Services.AddSingleton<HintStore>();
builder.Services.AddSingleton<HintService>();
builder.Services.AddSingleton<StartService>();
builder.Services.AddSingleton(sp => RunnerJobs.Rates(sp.GetRequiredService<RateService>()));
builder.Services.AddSingleton(sp => RunnerJobs.ImportPlans(sp.GetRequiredService<ImportStore>()));
builder.Services.AddSingleton(sp => RunnerJobs.BankCallbacks(sp.GetRequiredService<BankStore>()));
builder.Services.AddSingleton(sp => RunnerJobs.BankRemovals(sp.GetRequiredService<BankService>()));
builder.Services.AddSingleton(sp => RunnerJobs.BankSync(sp.GetRequiredService<BankSyncService>(), sp.GetRequiredService<BankSyncStore>(), sp.GetRequiredService<BankConfig>(), sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<ILogger<BankSyncService>>()));
builder.Services.AddSingleton(sp => RunnerJobs.Contracts(sp.GetRequiredService<ContractStore>()));
builder.Services.AddSingleton(sp => RunnerJobs.BankHealth(sp.GetRequiredService<BankStore>(), sp.GetRequiredService<HealthState>()));
builder.Services.AddSingleton(sp => RunnerJobs.DepotSnapshots(sp.GetRequiredService<DepotService>()));
builder.Services.AddSingleton(sp => RunnerJobs.Prices(sp.GetRequiredService<PriceService>()));
// last in the order: it measures after everything of the same tick (ARCHITECTURE 15.6)
builder.Services.AddSingleton(sp => RunnerJobs.NetWorth(sp.GetRequiredService<WealthService>(), sp.GetRequiredService<WealthStore>(), sp.GetRequiredService<ILogger<WealthService>>()));
builder.Services.AddSingleton(sp => RunnerJobs.TaxCandidates(sp.GetRequiredService<TaxService>()));
builder.Services.AddSingleton(sp => RunnerJobs.Hints(sp.GetRequiredService<HintStore>()));
builder.Services.AddSingleton(sp => RunnerJobs.ShareInvites(sp.GetRequiredService<ShareStore>()));
builder.Services.AddHostedService<BankRunner>();
// bank connections (ARCHITECTURE 6): the settings reader, the client of the provider (redirects are never followed, 90 seconds; an answer is read through BoundedBody), the store and the flows
builder.Services.AddSingleton(sp => new BankConfig(sp.GetRequiredService<SettingsStore>(), builder.Environment.IsDevelopment()));
builder.Services.AddSingleton<EbPace>();
builder.Services.AddHttpClient<EbClient>(c => { c.Timeout = TimeSpan.FromSeconds(90); })
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });
// the log of the HTTP client would write every address it calls, and the address of closing a session holds the session
builder.Logging.AddFilter("System.Net.Http.HttpClient", LogLevel.Warning);
// FinTS (ARCHITECTURE 6.9): the one HTTP client of the bank (five minutes, no redirects), a client per dialog (it remembers the shape of its last message for the log), the flows and the read
builder.Services.AddHttpClient("fints", c => { c.Timeout = TimeSpan.FromMinutes(5); })
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });
builder.Services.AddSingleton<IFinTsTransport>(sp => new FinTsHttpTransport(sp.GetRequiredService<IHttpClientFactory>().CreateClient("fints")));
builder.Services.AddTransient<FinTsClient>();
builder.Services.AddSingleton<Func<FinTsClient>>(sp => () => sp.GetRequiredService<FinTsClient>());
builder.Services.AddSingleton<FinTsStore>();
builder.Services.AddSingleton<FinTsService>();
builder.Services.AddSingleton<FinTsSyncService>();
builder.Services.AddSingleton<BankStore>();
builder.Services.AddSingleton<BankService>();
builder.Services.AddSingleton<BankSyncStore>();
builder.Services.AddSingleton<BankSyncService>();
// the key for the tokens of accounts in files: derived from the server key, which is the same one the base resolves for its own secrets
var serverKey = SecretBox.ResolveKey(builder.Configuration["BASE_SECRET_KEY"], builder.Configuration["BASE_DATA"] ?? "data");
builder.Services.AddSingleton(new IbanToken(serverKey));
builder.Services.AddSingleton(new ContentMac(serverKey));

var app = builder.Build();
await app.StartBaseAsync();
app.UseBase();
app.MapBase();
app.MapAccounts();
app.MapBalances();
app.MapBookings();
app.MapCategories();
app.MapMerchants();
app.MapCollections();
app.MapContracts();
app.MapBudgets();
app.MapExpected();
app.MapAnalysis();
app.MapForecast();
app.MapHints();
app.MapStart();
app.MapTransfers();
app.MapImports();
app.MapBank();
app.MapRates();
app.MapLoans();
app.MapAssets();
app.MapWealth();
app.MapDepots();
app.MapShares();
app.MapExport();
app.MapJobs();
app.MapTax();
app.Run();
return 0;

public partial class Program;
