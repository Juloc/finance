using System.Net;
using System.Text.Json;
using Base.Web.Settings;
using Finance.Banks;

namespace Finance.Tests;

/// <summary>ARCHITECTURE 6.4, OPS-03: the clamps FullWorth hid in its code are the rules of the settings, so a value the code would ignore cannot be stored.</summary>
public class BankSettingsTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static string? Normalize(string key, string json, bool development = true) => BankSettings.Rules(development).Single(r => r.Key == key).Normalize(JsonDocument.Parse(json).RootElement);

    [Theory]
    [InlineData(BankSettings.MinIntervalMinutes, 360, 10080)]
    [InlineData(BankSettings.RateLimitRestMinutes, 360, 10080)]
    [InlineData(BankSettings.OverlapDays, 0, 90)]
    [InlineData(BankSettings.FintsHistoryDays, 1, 90)]
    public void A_number_is_stored_only_within_its_bounds(string key, int min, int max)
    {
        Assert.Equal(min.ToString(), Normalize(key, min.ToString()));
        Assert.Equal(max.ToString(), Normalize(key, max.ToString()));
        Assert.Null(Normalize(key, (min - 1).ToString()));
        Assert.Null(Normalize(key, (max + 1).ToString()));
        Assert.Null(Normalize(key, "\"" + min + "\""));      // a text is not a number
        Assert.Null(Normalize(key, (min + 0.5).ToString(System.Globalization.CultureInfo.InvariantCulture)));
        Assert.Null(Normalize(key, "null"));
    }

    [Fact]
    public void The_switch_and_the_product_id_take_only_what_they_are()
    {
        Assert.Equal("false", Normalize(BankSettings.AutoSync, "false"));
        Assert.Null(Normalize(BankSettings.AutoSync, "\"false\""));
        Assert.Null(Normalize(BankSettings.AutoSync, "0"));
        Assert.Equal("\"\"", Normalize(BankSettings.FintsProductId, "\"\""));
        Assert.Equal("\"ABC123\"", Normalize(BankSettings.FintsProductId, "\" ABC123 \""));
        Assert.Null(Normalize(BankSettings.FintsProductId, "\"" + new string('x', 65) + "\""));
        Assert.Null(Normalize(BankSettings.FintsProductId, "\"a\\nb\""));
    }

    [Theory]
    [InlineData("https://finance.example/bank/callback", "https://finance.example/bank/callback")]
    [InlineData("http://localhost:8080/bank/callback", "http://localhost:8080/bank/callback")]
    [InlineData("http://127.0.0.1:8100/bank/callback", "http://127.0.0.1:8100/bank/callback")]
    [InlineData("http://[::1]:8100/bank/callback", "http://[::1]:8100/bank/callback")]
    [InlineData("", "")]                                            // empty: not set, and "connect" refuses (bank.redirect_missing)
    [InlineData("http://finance.example/bank/callback", null)]      // plain http only to this machine
    [InlineData("http://fake-bank/bank/callback", null)]            // a single-label host is for the API's address, not for where the browser comes back to
    [InlineData("https://finance.example/bank/callback?x=1", null)]
    [InlineData("https://finance.example/bank/callback#x", null)]
    [InlineData("https://finance.example/bank/callback?", null)]
    [InlineData("https://finance.example/bank/other", null)]
    [InlineData("https://finance.example/", null)]
    [InlineData("https://user:pw@finance.example/bank/callback", null)]
    [InlineData("finance.example/bank/callback", null)]
    [InlineData("ftp://finance.example/bank/callback", null)]
    public void The_redirect_address_is_https_or_this_machine_and_exactly_the_callback_page(string value, string? stored) =>
        Assert.Equal(stored is null ? null : JsonSerializer.Serialize(stored), Normalize(BankSettings.RedirectUrl, JsonSerializer.Serialize(value)));

    [Fact]
    public void The_redirect_address_has_at_most_200_characters()
    {
        string Address(int last) => "https://" + new string('a', 60) + "." + new string('a', 60) + "." + new string('a', last) + BankUrls.CallbackPath;
        Assert.Equal(200, Address(56).Length);
        Assert.NotNull(Normalize(BankSettings.RedirectUrl, JsonSerializer.Serialize(Address(56))));
        Assert.Null(Normalize(BankSettings.RedirectUrl, JsonSerializer.Serialize(Address(57))));
    }

    // production: the provider's own address and nothing else, whatever the host looks like (review of phase B, finding 2)
    [Theory]
    [InlineData("https://api.enablebanking.com", "https://api.enablebanking.com")]
    [InlineData("https://api.enablebanking.com/", "https://api.enablebanking.com")]
    [InlineData("", "")]                                            // empty: the default
    [InlineData("http://fake-bank:8090", null)]                     // a single-label host is no reason to trust it
    [InlineData("http://localhost:8090", null)]
    [InlineData("https://example.org", null)]                       // another host, even over https, would be handed the signed token
    [InlineData("https://api.enablebanking.com:8443", null)]
    [InlineData("http://api.enablebanking.com", null)]
    [InlineData("http://192.0.2.10:8090", null)]
    [InlineData("https://api.enablebanking.com/v1", null)]          // no path beyond /
    [InlineData("https://api.enablebanking.com/?a=b", null)]
    [InlineData("https://a@api.enablebanking.com", null)]
    [InlineData("file:///etc/passwd", null)]
    public void In_production_the_base_address_is_the_providers_own(string value, string? stored) =>
        Assert.Equal(stored is null ? null : JsonSerializer.Serialize(stored), Normalize(BankSettings.BaseUrl, JsonSerializer.Serialize(value), development: false));

    // development: any host, so the fake of the dev stack works; still no path, no user information, no other scheme
    [Theory]
    [InlineData("http://fake-bank:8090", "http://fake-bank:8090")]  // the dev stack's Compose service name
    [InlineData("http://localhost:8090", "http://localhost:8090")]
    [InlineData("https://api.enablebanking.com", "https://api.enablebanking.com")]
    [InlineData("http://192.0.2.10:8090", "http://192.0.2.10:8090")]
    [InlineData("https://api.enablebanking.com/v1", null)]
    [InlineData("https://a@api.enablebanking.com", null)]
    [InlineData("file:///etc/passwd", null)]
    public void In_development_another_host_is_allowed_for_the_fake(string value, string? stored) =>
        Assert.Equal(stored is null ? null : JsonSerializer.Serialize(stored), Normalize(BankSettings.BaseUrl, JsonSerializer.Serialize(value)));

    [Fact]
    public void Every_setting_of_the_table_has_a_rule_and_there_are_no_others()
    {
        Assert.Equal(
            ["bank.auto_sync", "bank.base_url", "bank.fints_history_days", "bank.fints_product_id", "bank.min_interval_minutes", "bank.overlap_days", "bank.rate_limit_rest_minutes", "bank.redirect_url"],
            BankSettings.Rules(false).Select(r => r.Key).Order());
        Assert.Equal(SettingScope.Person, BankSettings.Rules(false).Single(r => r.Key == BankSettings.AutoSync).Scope);
        Assert.All(BankSettings.Rules(false).Where(r => r.Key != BankSettings.AutoSync), r => Assert.Equal(SettingScope.Instance, r.Scope));
    }

    [Fact]
    public async Task The_settings_api_refuses_a_value_outside_its_rule_and_keeps_the_old_one()
    {
        FinanceApp.SkipIfMissing();
        var anna = app.Anna;      // the first person is the administrator
        Assert.Equal(HttpStatusCode.NoContent, (await anna.Put("/api/instance-settings/bank.min_interval_minutes", new { value = 720 })).Status);
        foreach (var bad in new object[] { 359, 10081, "360", 0, -1 })
        {
            var (status, body) = await anna.Put("/api/instance-settings/bank.min_interval_minutes", new { value = bad });
            Assert.Equal((HttpStatusCode.BadRequest, "invalid"), (status, body.GetProperty("error").GetString()));   // the base's service says "invalid" with the key as the field (0.x said setting.invalid)
        }
        Assert.Equal(720, (await anna.OkAsync(anna.Get("/api/instance-settings"))).GetProperty("settings").GetProperty("bank.min_interval_minutes").GetInt32());
        // an address that is not allowed is not stored either, and a person cannot reach an installation's setting at all
        Assert.Equal(HttpStatusCode.BadRequest, (await anna.Put("/api/instance-settings/bank.base_url", new { value = "file:///etc/passwd" })).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await anna.Put("/api/settings/bank.base_url", new { value = "https://api.enablebanking.com" })).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await app.Ben.Put("/api/instance-settings/bank.min_interval_minutes", new { value = 360 })).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await app.Ben.Put("/api/settings/bank.auto_sync", new { value = false })).Status);
    }
}
