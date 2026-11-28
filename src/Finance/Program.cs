using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Web;
using Finance.Accounts;
using Finance.Audit;
using Finance.Balances;
using Finance.Bookings;
using Finance.Imports;

// The health check of the container: dotnet Finance.dll health
if (await BaseApp.RunCommandAsync(args) is { } exitCode) return exitCode;

var builder = WebApplication.CreateSlimBuilder(args);
// The one place where the app says what it is (read by /api/about, the sign-in pages and the people management).
builder.AddBase(new BaseAppOptions("finance", "Finanzen", typeof(Program).Assembly)
{
    Description = new Localized("Accounts, balances and bookings, exact to the cent.", "Konten, Kontostände und Buchungen, genau auf den Cent."),
    Icon = "wallet",
    AccentHue = 150,                                  // the same number as --accent-hue in wwwroot/app.css
    Start = "/",
    // No read-only role: every person reads and changes only their own rows, and reading somebody else's comes only through a share (DATA-03,
    // milestone 8). A role the app does not honour would promise a restriction that nothing enforces.
    Roles =
    [
        new AppRole("admin", new Localized("Administrator", "Administration")),
        new AppRole("member", new Localized("Member", "Mitglied")),
    ],
    Migrations = [MigrationSet.FromAssembly(typeof(Program).Assembly, "app")],
});
builder.Services.AddSingleton<AppAuditStore>();
builder.Services.AddSingleton<AccountGroupStore>();
builder.Services.AddSingleton<AccountStore>();
builder.Services.AddSingleton<BalanceStore>();
builder.Services.AddSingleton<BookingStore>();
builder.Services.AddSingleton<ImportStore>();

var app = builder.Build();
await app.StartBaseAsync();
app.UseBase();
app.MapBase();
app.MapAccounts();
app.MapBookings();
app.MapImports();
app.Run();
return 0;

public partial class Program;
