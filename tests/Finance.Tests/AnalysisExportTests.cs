using System.Net;
using System.Text;
using Finance.Analysis;
using Finance.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Finance.Tests;

/// <summary>The file of the period of Auswertung: what the analysis counts, a text cell never a formula, another person's rows never in it.</summary>
public class AnalysisExportTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static string Text(byte[] bytes) => Encoding.UTF8.GetString(bytes).TrimStart('﻿');

    [Fact]
    public void A_cell_that_looks_like_a_formula_is_disarmed_and_an_amount_has_a_comma()
    {
        var food = Guid.NewGuid();
        var file = Text(AnalysisExport.Csv(
            [new CountedRow(new DateOnly(2026, 11, 5), "=1+1", "@cmd; x", food, -12.5m, "EUR", "+Konto", false)],
            new Dictionary<Guid, string> { [food] = "-Essen" }, new HashSet<Guid>()));
        Assert.Contains("2026-11-05;'=1+1;\"'@cmd; x\";'-Essen;Ausgabe;-12,5;EUR;'+Konto\r\n", file);
    }

    [Fact]
    public async Task The_file_holds_what_is_counted_and_only_the_persons_own_rows()
    {
        var anna = await app.NewPersonAsync("x" + Guid.NewGuid().ToString("N")[..8]);
        var ben = await app.NewPersonAsync("y" + Guid.NewGuid().ToString("N")[..8]);
        var (account, other, his) = (await anna.AccountAsync("Giro"), await anna.AccountAsync("Zweitkonto"), await ben.AccountAsync("Fremd"));
        await anna.BookingAsync(account, "2026-11-03", -50m, "Markt Beispiel");
        await anna.BookingAsync(account, "2026-11-15", 1000m, "Gehalt Beispiel");
        await anna.BookingAsync(account, "2026-12-01", -7m, "Spaeter Beispiel");
        var transfer = await anna.BookingAsync(account, "2026-11-17", -300m, "Umbuchung Beispiel");
        await anna.DoneAsync(anna.Put($"/api/bookings/{transfer}/transfer", new { mark = true, targetAccountId = other }));
        var ignored = await anna.BookingAsync(account, "2026-11-14", -999m, "Ignoriert Beispiel");
        await anna.OkAsync(anna.Put($"/api/bookings/{ignored}", new { note = "", isIgnored = true }));
        await ben.BookingAsync(his, "2026-11-04", -1m, "Anderer Beispiel");

        var service = app.Services.GetRequiredService<AnalysisService>();
        var done = await service.ExportAsync(anna.Id, new AnalysisQuery("custom", null, new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 30), null, null, false, null), CancellationToken.None);
        var file = Text(done!.Value.Bytes);
        Assert.Equal(2, done.Value.Rows);
        Assert.Contains("Markt Beispiel", file);
        Assert.Contains("Gehalt Beispiel", file);
        foreach (var not in new[] { "Spaeter", "Umbuchung Beispiel", "Ignoriert", "Anderer", "Fremd" }) Assert.DoesNotContain(not, file);
    }
}
