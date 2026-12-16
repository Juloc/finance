using System.Net;
using Base.Service;
using Base.Ui;
using Microsoft.Extensions.DependencyInjection;

namespace Finance.Tests;

/// <summary>The definition of the app on base 1.0 (FinanzenHost): the menu, the roles with their permissions, and that every address of the menu answers in the app's frame.</summary>
public class FinanzenHostTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly string[] Known = [FinanzenHost.Perm.Read, FinanzenHost.Perm.Write, FinanzenHost.Perm.Admin];

    [Fact]
    public void The_menu_and_the_pages_name_only_permissions_the_roles_know()
    {
        var options = FinanzenHost.Options();
        Assert.All(options.Places, p => Assert.True(p.Permission == Permissions.Session || Known.Contains(p.Permission), $"{p.Path} names {p.Permission}"));
        var pages = typeof(FinanzenHost).Assembly.GetTypes().Select(t => t.GetCustomAttributes(typeof(PageAttribute), false).Cast<PageAttribute>().FirstOrDefault()).Where(a => a is not null).Select(a => a!);
        Assert.All(pages, a => Assert.True(a.IsPublic || a.Permission == Permissions.Session || Known.Contains(a.Permission), $"{a.Route} names {a.Permission}"));
    }

    [Fact]
    public void A_member_reads_and_writes_its_own_data_and_has_nothing_of_the_installation()
    {
        var table = new Permissions(FinanzenHost.Options().Roles.Where(r => r.Permissions is { Count: > 0 }).ToDictionary(r => r.Key, r => r.Permissions!.ToArray()));
        Assert.True(table.Has("member", FinanzenHost.Perm.Read) && table.Has("member", FinanzenHost.Perm.Write));
        Assert.False(table.Has("member", FinanzenHost.Perm.Admin));
        Assert.True(Known.All(p => table.Has("admin", p)));
        Assert.False(table.Has("stranger", FinanzenHost.Perm.Read));
    }

    [Fact]
    public async Task Every_address_of_the_menu_answers_in_the_frame_of_the_app_and_without_a_session_leads_to_the_door()
    {
        FinanceApp.SkipIfMissing();
        foreach (var place in FinanzenHost.Options().Places)
        {
            var page = await app.Ben.RawGetAsync(place.Path, withCookie: true);
            // the guided setup leads straight to the open step's page (base decision 803): that page answers in the frame
            if (place.Path == Base.Web.SetupFrame.Address && page.StatusCode == HttpStatusCode.SeeOther && page.Headers.Location?.OriginalString is { } step && step.StartsWith('/'))
                page = await app.Ben.RawGetAsync(step, withCookie: true);
            Assert.True(page.StatusCode == HttpStatusCode.OK, $"{place.Path}: {(int)page.StatusCode}");
            Assert.Contains("<nav", await page.Content.ReadAsStringAsync());
            var door = await app.Ben.RawGetAsync(place.Path, withCookie: false);
            Assert.True(door.StatusCode is HttpStatusCode.Redirect or HttpStatusCode.SeeOther or HttpStatusCode.Found or HttpStatusCode.Unauthorized, $"{place.Path} without a session: {(int)door.StatusCode}");
        }
    }
}
