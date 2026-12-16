using System.Text.Json;
using Base.Web.Settings;
using Finance.Platform;

namespace Finance.Tests;

/// <summary>What Finanzen tells a hosting platform (CONTRACT-05): its numbers, links and settings are in <c>GET /api</c>, and every setting it offers is one of its own installation settings.</summary>
public class PlatformTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    [Fact]
    public void Every_setting_the_platform_may_change_is_an_installation_setting_of_finanzen()
    {
        var rules = FinanzenHost.Options().Settings.Where(r => r.Scope == SettingScope.Instance).Select(r => r.Key).ToHashSet();
        Assert.NotEmpty(FinancePlatform.Options.Configure);
        Assert.All(FinancePlatform.Options.Configure, f => Assert.Contains(f.Key, rules));
    }

    [Fact]
    public async Task The_description_names_the_numbers_the_links_and_the_settings_and_no_value()
    {
        FinanceApp.SkipIfMissing();
        var r = await app.Anna.RawGetAsync("/api", false);
        var body = JsonDocument.Parse(await r.Content.ReadAsStringAsync()).RootElement;

        Assert.Equal(System.Net.HttpStatusCode.OK, r.StatusCode);
        var state = body.GetProperty("state").EnumerateArray().Select(s => s.GetProperty("key").GetString()).ToArray();
        Assert.Equal(["accounts", "bookings", "connections_attention", "last_bank_read"], state);
        Assert.Contains("setup", body.GetProperty("actions").EnumerateArray().Select(a => a.GetProperty("id").GetString()));
        Assert.Contains("bank.redirect_url", body.GetProperty("configure").EnumerateArray().Select(a => a.GetProperty("key").GetString()));
        Assert.DoesNotContain("\"value\"", body.GetProperty("state").GetRawText());
    }
}
