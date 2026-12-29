using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Ocr;
using Base.Service;
using Base.Ui;
using Base.Web.Settings;
using Base.Web;
using Finance.Accounts;
using Finance.Analysis;
using Finance.Audit;
using Finance.Balances;
using Finance.Banks.EnableBanking;
using Finance.Banks.FinTs;
using Finance.Banks;
using Finance.Bookings;
using Finance.Budgets;
using Finance.Categories;
using Finance.Collections;
using Finance.Contracts;
using Finance.Depot;
using Finance.Expected;
using Finance.Export;
using Finance.Forecast;
using Finance.Hints;
using Finance.Imports;
using Finance.Jobs;
using Finance.Logic;
using Finance.Loans;
using Finance.Pages;
using Finance.Services;
using Finance.Merchants;
using Finance.Rates;
using Finance.Shares;
using Finance.Start;
using Finance.Tax;
using Finance.Transfers;
using Finance.Wealth;
using Finance;

namespace Finance;

/// <summary>
/// The app's definition (what it is, its menu, its roles with their permissions, its settings and migrations) and the four calls of the base, on 1.0 (docs/MOVE-1.0.md, docs/DESIGN-1.0.md of the base).
/// The stores and background services are registered as before; the endpoints of 0.x stay mapped as JSON for now (<see cref="Legacy"/>) and become services area by area (M1 to M7).
/// </summary>
public static class FinanzenHost
{
    public const string AppIdValue = "finance";

    /// <summary>The migration set's name stays "app": the checksums of the applied scripts belong to it (DATA-02, DATA-04).</summary>
    public static MigrationSet Migrations => MigrationSet.FromAssembly(typeof(FinanzenHost).Assembly, "app");

    /// <summary>The permissions of the app (SEC-03): reading what is one's own, changing it, and the installation's own settings.</summary>
    public static class Perm
    {
        /// <summary>Every page and read of a person's own data (and of what was shared with them: the share narrows it further, DATA-03).</summary>
        public const string Read = "finance.read";
        /// <summary>Every change of a person's own data (bookings, imports, categories, planning, wealth, sharing, export and restore).</summary>
        public const string Write = "finance.write";
        /// <summary>What belongs to the installation and not to a person: the feeds and limits that every person of this installation shares (bank intervals, rates, prices, logos, sharing limits).</summary>
        public const string Admin = "finance.admin";
    }

    /// <summary>
    /// The app's definition. There is no read-only role: every person reads and changes only their own rows, and somebody else's only through a share (DATA-03), whose own mode (Lesen or Schreiben) narrows a guest.
    /// A role the app does not honour would promise a restriction that nothing enforces. <c>admin</c> holds every permission, so it names none; <c>member</c> reads and writes its own data and nothing of the installation.
    /// </summary>
    public static BaseAppOptions Options(bool development = false) => new(AppIdValue, "Finanzen", typeof(FinanzenHost).Assembly)
    {
        Description = new Localized("Accounts, balances and bookings, exact to the cent.", "Konten, Kontostände und Buchungen, genau auf den Cent."),
        Icon = "wallet",
        AppIcon = "finance",                              // the FullWorth icon (bars and W) for the installed app, the tab and JulOS (base decision 801); the sprite icon stays the fallback
        AccentColor = "#1f1f1f",                          // the same colour as --accent-color in Assets/app.css (COLOR-01): the app is black and white
        AccentHue = 150,
        Start = "/",
        SettingsBeside = true,                            // the settings areas stand beside the section, the frame writes the one way back (UI-12, UI-13)
        Embeddable = true,                                // JulOS shows Finanzen as a window of its desktop (SHELL-04): frame-ancestors is only the linked hub, nobody else
        AiToolsOffByDefault = true,                       // the AI tools are off until the person turns them on (setting ai.tools, page /settings/ai-tools)
        AiTab = new AiAppTab(TidyAiPage.Address, "tidyai.tab", Ic.Spark),      // what the AI may see when it proposes categories, beside the base's own pages of the AI
        Migrations = [Migrations],
        // the guided setup of the base frame (/setup/steps): the steps are Finanzen's, one list per person (Finance.Setup.FinanceSetup)
        Setup = [.. Finance.Setup.FinanceSetup.Declared],
        // which groups of accounts the person folded (Konten remembers it on every device), and the settings of the installation of every part
        Settings =
        [
            SettingRule.TextList("accounts.folded", SettingScope.Person, maxItems: 100, maxLength: 40),
            SettingRule.TextList("categories.folded", SettingScope.Person, maxItems: 100, maxLength: 40),
            // the widgets of Start and their order (ARCHITECTURE 16.11): the same check for a form, the service and a restore
            new(StartLayout.Key, SettingScope.Person, StartLayout.Normalize),
            // the board that takes its place (start.board); the old one stays as it was, for the way back
            new(BoardLayout.Key, SettingScope.Person, BoardLayout.Normalize),
            // the person's own charts of Analyse
            new(Finance.Analysis.OwnCharts.Key, SettingScope.Person, Finance.Analysis.OwnCharts.Normalize),
            // the tips of /tips the person said are fine
            new(Finance.Tips.TipsHidden.Key, SettingScope.Person, Finance.Tips.TipsHidden.Normalize),
            new(Finance.Notices.NoticeChoice.Key, SettingScope.Person, Finance.Notices.NoticeChoice.Normalize),
            new(Finance.Free.FreeChoice.Key, SettingScope.Person, Finance.Free.FreeChoice.Normalize),
            new(Finance.Goals.ReserveChoice.Key, SettingScope.Person, Finance.Goals.ReserveChoice.Normalize),
            // the questions of Fragen with the plans they were understood as, never a figure
            new(Finance.Ask.AskHistory.Key, SettingScope.Person, Finance.Ask.AskHistory.Normalize),
            SettingRule.Bool(TidyAiWeekly.Key, SettingScope.Person),
            MerchantSettings.Rule, Finance.Loans.LoanSettings.Rule, Finance.Depot.IndexFunds.Rule, .. BankSettings.Rules(development), .. RateSettings.Rules(development), .. PriceSettings.Rules(development), .. ShareSettings.Rules,
        ],
        // the menu: Planung and Analyse are one place each (their parts are tabs of the page, M4 to M6: "Also" keeps the place current on every address of the group)
        Places =
        [
            new("/", "nav.start", "home", Perm.Read, Also: ["/free", "/owed"]),
            new("/accounts", "nav.accounts", "bank", Perm.Read),
            new("/bookings", "nav.bookings", "list", Perm.Read, Also: ["/tidy", "/history", "/categories", "/rules", "/merchants"]),
            new("/contracts", "nav.plan", "clock", Perm.Read, Also: ["/budgets", "/forecast", "/goals", "/planned", "/transfers"]),
            new("/wealth", "nav.wealth", "coins", Perm.Read),
            new("/analysis", "nav.analysis", "chart", Perm.Read, Also: ["/collections", "/tax", "/ask"]),
            new("/analysis", "nav.analysis", "chart", Perm.Read, Also: ["/collections", "/tax", "/tips"]),
            new("/analysis", "nav.analysis", "chart", Perm.Read, Also: ["/collections", "/tax", "/worth"]),
            new Place("/settings", "settings.title", "sliders", Permissions.Session, Foot: true) { NotInSettingsMenu = true },
            // the settings areas (decision 422): on a wide screen the side menu under /settings lists them, a phone gets them as the list on /settings; the sub pages of each stand under its address
            new("/settings/banks", "settings.banks", "bank", Perm.Read, SettingsGroup: "settings.group.finance", SubKey: "settings.banks_sub"),
            new("/setup/steps", "settings.setup", "check-circle", Perm.Write, SettingsGroup: "settings.group.finance", SubKey: "settings.setup_sub"),
            new("/settings/import", "settings.import", "archive", Perm.Write, SettingsGroup: "settings.group.finance", SubKey: "settings.import_sub"),
            new("/settings/sharing", "settings.sharing", "share", Perm.Read, SettingsGroup: "settings.group.finance", SubKey: "settings.sharing_sub"),
            new("/settings/tax", "settings.tax", "coin", Perm.Read, SettingsGroup: "settings.group.finance", SubKey: "settings.tax_sub"),
            new("/settings/notices", "settings.notices", "bell", Perm.Read, SettingsGroup: "settings.group.finance", SubKey: "settings.notices_sub"),
            new("/settings/figures", "settings.figures", "chart", Perm.Read, SettingsGroup: "settings.group.finance", SubKey: "settings.figures_sub"),
            new("/settings/data", "settings.data", "disk", Perm.Write, SettingsGroup: "settings.group.finance", SubKey: "settings.data_sub"),
            new("/settings/legal", "settings.legal", "shield", Permissions.Session, SettingsGroup: "settings.group.finance", SubKey: "settings.legal_sub"),
        ],
        // what a hosting platform reads and may change (CONTRACT-05): installation numbers, two links, the bank and rate settings
        Platform = Finance.Platform.FinancePlatform.Options,
        Roles =
        [
            new(Roles.Admin, new Localized("Administrator", "Administration")),
            new("member", new Localized("Member", "Mitglied"), [Perm.Read, Perm.Write]),
        ],
    };

    /// <summary>Makes the app: the four calls of the base and what is Finanzen's own. <paramref name="configure"/> lets a test change the host, <paramref name="replace"/> put its fakes in place of the real services (what is added last wins).</summary>
    public static WebApplication Build(string[] args, Action<WebApplicationBuilder>? configure = null, Func<BaseAppOptions, BaseAppOptions>? options = null, Action<IServiceCollection>? replace = null)
    {
        var builder = WebApplication.CreateSlimBuilder(args);
        configure?.Invoke(builder);
        // no JIT in PostgreSQL for this app's own connections: the queries are short and the compiler's start costs more than the query (a start page read 20 ms of it a time, ARCHITECTURE 16.10). It was the Compose
        // file's `command: postgres -c jit=off`; here it is a setting of the connection, so the Compose file stays minimal (OPS-02) and the database may be any PostgreSQL.
        var connection = builder.Configuration["BASE_DB"] is { Length: > 0 } given ? given : BaseApp.DefaultConnection;
        if (!connection.Contains("Options=", StringComparison.OrdinalIgnoreCase)) builder.Configuration["BASE_DB"] = connection.TrimEnd(';') + ";Options=-c jit=off";
        var own = Options(builder.Environment.IsDevelopment());
        builder.AddBase(options is null ? own : options(own));
        AddFinance(builder);
        replace?.Invoke(builder.Services);
        var app = builder.Build();
        app.UseBase();
        app.MapBase();
        app.MapLegacy();      // the JSON of 0.x, still mapped for the tests and the stores (stopgap of the move)
        // the live progress of the jobs of a person (an import's dry run and apply, an export, a restore: docs/MOVE-1.0.md decision 6) and the one answer that is a file
        app.MapLiveStream(JobAddress.Stream, Perm.Read, caller => JobRegistry.Topic(caller.UserId));
        // the streams the pages of the banks follow: a read a person started and the wait for an approval (the topic holds the person, so nobody can listen to another's)
        app.MapLiveStream("/api/live/bank/read/{job}", Perm.Read, call => BankReads.Topic(call.Caller.UserId, Guid.ParseExact(call["job"], "D")), [LiveValue.Id("job", optional: false)]);
        app.MapLiveStream("/api/live/bank/tan/{id}", Perm.Read, call => ApprovalWaits.Topic(call.Caller.UserId, Guid.ParseExact(call["id"], "D")), [LiveValue.Id("id", optional: false)]);
        return app;
    }

    /// <summary>Brings the schema up to date, writes the setup code to the log while there is no account, then starts.</summary>
    public static async Task StartAsync(WebApplication app)
    {
        ExportDownload.SweepOld(app.Services.GetRequiredService<TimeProvider>());
        await app.StartBaseAsync();
        await app.Services.GetRequiredService<BankPictures>().LoadAsync(CancellationToken.None);
        await app.StartAsync();
    }

    /// <summary>The stores, the background services and the outside clients of Finanzen, registered as before 1.0.</summary>
    private static void AddFinance(WebApplicationBuilder builder)
    {
        var services = builder.Services;
        // the JSON of the 0.x endpoints (still mapped, Legacy.cs): nothing is written for a null, as the 0.x base set it for every app (the services of 1.0 have their own options)
        services.ConfigureHttpJsonOptions(o => o.SerializerOptions.DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull);
        services.AddSingleton<JobRegistry>();
        // a file of an upload page (an import of up to 20 MB, a restore of up to 256 MB): a bank file stays in memory up to the largest one (ARCHITECTURE 5) and a larger one waits on the disk, the form only counts what it reads
        services.Configure<Microsoft.AspNetCore.Http.Features.FormOptions>(o =>
        {
            o.MemoryBufferThreshold = ImportFlow.MaxFile;
            o.MultipartBodyLengthLimit = 256L * 1024 * 1024 + 64 * 1024;
        });
        services.AddSingleton<AppAuditStore>();
        services.AddSingleton<AccountGroupStore>();
        services.AddSingleton<AccountStore>();
        services.AddSingleton<AccountIdStore>();
        services.AddSingleton<BalanceStore>();
        services.AddSingleton<BookingStore>();
        // what a booking is assigned (ARCHITECTURE 13): the one writer, the categories and rules, the one place that decides again
        services.AddSingleton<BookingWriter>();
        services.AddSingleton<Assigner>();
        services.AddSingleton<CategoryStore>();
        services.AddSingleton<RuleStore>();
        services.AddSingleton<TidyWork>();
        // the questions Finanzen asks an AI: through the base (the hub, or an AI of the installation's own), under a purpose a model can be chosen for
        services.AddAiPurposes(new AiPurpose(TidyAi.Purpose, AiPurposeKind.Text, "Buchungen ordnen", "Sort bookings"), new AiPurpose(MerchantAi.Purpose, AiPurposeKind.Text, "Händler erkennen", "Recognise merchants"),
            new AiPurpose(Finance.Ask.AskPlanner.Purpose, AiPurposeKind.Text, "Fragen verstehen", "Understand questions"));
        services.AddSingleton<AskTidyAi>(sp => { var ai = sp.GetRequiredService<HubAi>(); return (person, system, text, ct) => ai.AskAsync(person, TidyAi.Purpose, system, text, ct, TidyAi.MostTokens); });
        services.AddSingleton<TidyAi>();
        services.AddSingleton<AskMerchantAi>(sp => { var ai = sp.GetRequiredService<HubAi>(); return (person, system, text, ct) => ai.AskAsync(person, MerchantAi.Purpose, system, text, ct, TidyAi.MostTokens); });
        services.AddSingleton<MerchantAi>();
        services.AddSingleton<Finance.Ask.AskQuestionAi>(sp => { var ai = sp.GetRequiredService<HubAi>(); return (person, system, text, ct) => ai.AskAsync(person, Finance.Ask.AskPlanner.Purpose, system, text, ct, TidyAi.MostTokens); });
        services.AddSingleton<Finance.Ask.AskPlanner>();
        services.AddSingleton<Finance.Ask.AskAnswers>();
        services.AddSingleton<BookingCategories>();
        services.AddSingleton<MerchantStore>();
        services.AddSingleton<CollectionExists>();
        services.AddSingleton<TransferService>();
        services.AddSingleton<SplitStore>();
        services.AddSingleton<PictureStore>();
        // contracts and budgets (ARCHITECTURE 14): read the bookings, write only the link
        services.AddSingleton<ContractStore>();
        services.AddSingleton<BudgetStore>();
        services.AddSingleton<ExpectedStore>();
        // the logo fetch (ARCHITECTURE 13.7): the name is resolved and checked where the connection is made, so only public addresses are ever connected to
        services.AddSingleton<IAddressResolver, DnsAddressResolver>();
        services.AddSingleton<PublicHttp>();
        services.AddSingleton<PictureFetcher>();
        // the pictures of the banks, fetched by the runner from the websites of BankLook's table and held in memory as key and version
        services.AddSingleton<BankPictures>();
        services.AddSingleton<BalanceHistory>();
        services.AddSingleton<ImportStore>();
        services.AddSingleton<DryRunLists>();
        services.AddSingleton<ImportPending>();
        services.AddSingleton<ImportFlow>();
        // the background runner and its jobs (ARCHITECTURE 6.3)
        services.AddSingleton<JobStateStore>();
        services.AddSingleton<RunnerWake>();
        // exchange rates (ARCHITECTURE 15.2): the table, the fetch through the same guarded handler as the logos, the job (first in the order: everything later converts), the report currency
        services.AddSingleton(sp => new RatesConfig(sp.GetRequiredService<SettingsStore>(), builder.Environment.IsDevelopment()));
        services.AddSingleton(new RatePace(TimeSpan.FromSeconds(1)));
        services.AddSingleton<RateStore>();
        services.AddSingleton<RateFetcher>();
        services.AddSingleton<RateService>();
        services.AddSingleton<ReportCurrency>();
        services.AddSingleton<LoanStore>();
        services.AddSingleton<LoanService>();
        services.AddSingleton<AssetStore>();
        services.AddSingleton<AssetService>();
        // the depot (ARCHITECTURE 15.4): securities and prices, the ledger, the snapshots from the bank's reports, the free price source (same guarded handler as the logos and the rates)
        services.AddSingleton(sp => new PriceConfig(sp.GetRequiredService<SettingsStore>(), builder.Environment.IsDevelopment()));
        services.AddSingleton(new PricePace(TimeSpan.FromSeconds(1)));
        services.AddSingleton<SecurityStore>();
        services.AddSingleton<DepotStore>();
        services.AddSingleton<DepotImportPending>();
        // a broker's PDF statement: its text from the text layer (PdfPig) or by OCR when a page is a picture (OCR-01); the engine is loaded by the first read and released after two idle minutes
        // a bank prints its advertising as a large picture behind real text, so a page with text is read from its text however large its pictures are
        services.AddBaseOcr(o => { o.MaxPdfPages = 10; o.DigitalMaxImageShare = 1; });
        services.AddSingleton<DepotService>();
        services.AddSingleton<PriceFeed>();
        services.AddSingleton<PriceService>();
        services.AddSingleton<WealthSources>();
        services.AddSingleton<WealthStore>();
        services.AddSingleton<WealthService>();
        services.AddSingleton<AccountTotals>();
        // the analysis (ARCHITECTURE 16.1): sums over counted_rows, computed when asked
        services.AddSingleton<AnalysisStore>();
        services.AddSingleton<AnalysisService>();
        services.AddSingleton<ForecastService>();
        // sharing a single account with another person (ARCHITECTURE 17): the shares, their limits, the reading through the shared views
        services.AddSingleton<ShareConfig>();
        services.AddSingleton<InviteLimiter>();
        services.AddSingleton<ShareStore>();
        services.AddSingleton<SharedReadStore>();
        services.AddSingleton<ToolReach>();
        services.AddSingleton<SharedWrites>();
        services.AddSingleton<SharedPlanning>();
        services.AddSingleton<SharedAnswers>();
        // the export of all data and its restore (ARCHITECTURE 18): written as a stream, read in through the one insert of bookings
        services.AddSingleton<ExportLimits>();
        services.AddSingleton<ExportLimiter>();
        services.AddSingleton<ExportWriter>();
        services.AddSingleton<ExportRestore>();
        // taxes (ARCHITECTURE 20): what a person decided, the rules, the exports; Belege's receipts are not asked yet (a stopgap until the capabilities of phase I)
        services.AddSingleton<TaxStore>();
        services.AddSingleton<IReceiptLookup, NoReceipts>();
        services.AddSingleton<TaxService>();
        // the public legal texts of the person for the setup: none until the pages of the legal-pages branch are joined (Setup/LegalLinks.cs)
        services.AddSingleton<Finance.Setup.ILegalLinks, Finance.Setup.StoreLegalLinks>();
        services.AddSingleton<HintStore>();
        services.AddSingleton<Finance.Legal.LegalStore>();
        services.AddSingleton<HintService>();
        services.AddSingleton<StartService>();
        services.AddSingleton(sp => RunnerJobs.Rates(sp.GetRequiredService<RateService>()));
        services.AddSingleton(sp => RunnerJobs.ImportPlans(sp.GetRequiredService<ImportStore>()));
        services.AddSingleton(sp => RunnerJobs.BankCallbacks(sp.GetRequiredService<BankStore>()));
        services.AddSingleton(sp => RunnerJobs.BankRemovals(sp.GetRequiredService<BankService>()));
        services.AddSingleton(sp => RunnerJobs.BankSync(sp.GetRequiredService<BankSyncService>(), sp.GetRequiredService<BankSyncStore>(), sp.GetRequiredService<BankConfig>(), sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<ILogger<BankSyncService>>()));
        services.AddSingleton(sp => RunnerJobs.Contracts(sp.GetRequiredService<ContractStore>()));
        services.AddSingleton<Finance.Categories.CategoryFillStore>();
        services.AddSingleton(sp => RunnerJobs.CategoryFill(sp.GetRequiredService<Finance.Categories.CategoryFillStore>(), sp.GetRequiredService<ILogger<Finance.Categories.CategoryFillStore>>()));
        services.AddSingleton(sp => RunnerJobs.BudgetRests(sp.GetRequiredService<Finance.Budgets.BudgetStore>(), sp.GetRequiredService<ILogger<Finance.Budgets.BudgetStore>>()));
        services.AddSingleton(sp => RunnerJobs.TidyOffers(sp.GetRequiredService<TidyAi>(), sp.GetRequiredService<MerchantAi>()));
        services.AddSingleton(sp => RunnerJobs.PayLater(sp.GetRequiredService<TransferService>()));
        services.AddSingleton(sp => RunnerJobs.BankHealth(sp.GetRequiredService<BankStore>(), sp.GetRequiredService<HealthState>()));
        services.AddSingleton(sp => RunnerJobs.DepotSnapshots(sp.GetRequiredService<DepotService>()));
        services.AddSingleton(sp => RunnerJobs.Prices(sp.GetRequiredService<PriceService>()));
        // last in the order: it measures after everything of the same tick (ARCHITECTURE 15.6)
        services.AddSingleton(sp => RunnerJobs.NetWorth(sp.GetRequiredService<WealthService>(), sp.GetRequiredService<WealthStore>(), sp.GetRequiredService<ILogger<WealthService>>()));
        services.AddSingleton(sp => RunnerJobs.TaxCandidates(sp.GetRequiredService<TaxService>()));
        services.AddSingleton(sp => RunnerJobs.Hints(sp.GetRequiredService<HintStore>()));
        services.AddSingleton<Finance.Notices.NoticeService>();
        services.AddSingleton(sp => RunnerJobs.Notices(sp.GetRequiredService<Finance.Notices.NoticeService>(), sp.GetRequiredService<ILogger<Finance.Notices.NoticeService>>()));
        services.AddSingleton(sp => RunnerJobs.ShareInvites(sp.GetRequiredService<ShareStore>()));
        services.AddSingleton(sp => RunnerJobs.BankPictures(sp.GetRequiredService<BankPictures>()));
        services.AddHostedService<BankRunner>();
        // bank connections (ARCHITECTURE 6): the settings reader, the client of the provider (redirects are never followed, 90 seconds; an answer is read through BoundedBody), the store and the flows
        services.AddSingleton(sp => new BankConfig(sp.GetRequiredService<SettingsStore>(), builder.Environment.IsDevelopment()));
        services.AddSingleton<EbPace>();
        services.AddHttpClient<EbClient>(c => { c.Timeout = TimeSpan.FromSeconds(90); })
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });
        // the log of the HTTP client would write every address it calls, and the address of closing a session holds the session
        builder.Logging.AddFilter("System.Net.Http.HttpClient", LogLevel.Warning);
        // FinTS (ARCHITECTURE 6.9): the one HTTP client of the bank (five minutes, no redirects), a client per dialog (it remembers the shape of its last message for the log), the flows and the read
        services.AddHttpClient("fints", c => { c.Timeout = TimeSpan.FromMinutes(5); })
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });
        services.AddSingleton<IFinTsTransport>(sp => new FinTsHttpTransport(sp.GetRequiredService<IHttpClientFactory>().CreateClient("fints")));
        services.AddTransient<FinTsClient>();
        services.AddSingleton<Func<FinTsClient>>(sp => () => sp.GetRequiredService<FinTsClient>());
        services.AddSingleton<FinTsStore>();
        services.AddSingleton<Finance.Sources.SourceStore>();
        services.AddSingleton<FinTsOnce>();
        services.AddSingleton<FinTsService>();
        services.AddSingleton<FinTsSyncService>();
        services.AddSingleton<BankStore>();
        services.AddSingleton<BankService>();
        services.AddSingleton<BankSyncStore>();
        services.AddSingleton<BankSyncService>();
        services.AddSingleton<BankReplayService>();
        // a read a person asked for runs beside the request and is followed live (ARCHITECTURE 6.5), and the wait for an approval in the bank's app is kept by the server (6.9)
        services.AddSingleton<BankReads>();
        services.AddSingleton<ApprovalWaits>();
        // the key for the tokens of accounts in files: derived from the server key, which is the same one the base resolves for its own secrets
        var serverKey = SecretBox.ResolveKey(builder.Configuration["BASE_SECRET_KEY"], builder.Configuration["BASE_DATA"] ?? "data");
        services.AddSingleton(new IbanToken(serverKey));
        services.AddSingleton(new ContentMac(serverKey));
    }
}
