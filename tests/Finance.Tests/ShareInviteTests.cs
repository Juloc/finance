using System.Net;
using Base.Data;
using Finance.Shares;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Finance.Tests;

/// <summary>ARCHITECTURE 17.3, 17.5: a share is made in two steps and nothing is readable before the second; the owner and the guest each have their side of it, and every step is in the history.</summary>
public class ShareInviteTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;

    private async Task<long> AccessAsync(Guid account, Guid person) =>
        await app.Db.ScalarAsync<long>("select count(*) from account_access where account_id = $1 and person_id = $2", None, account, person);

    private Task<List<string>> AuditAsync(Guid user, string like) =>
        app.Db.QueryAsync("select action from app_audit where user_id = $1 and action like $2 order by at, id", r => r.GetString(0), None, user, like);

    private static string Unique(string name) => name + "-" + Guid.NewGuid().ToString("N")[..6];

    [Fact]
    public async Task An_invitation_gives_nothing_until_it_is_accepted_and_the_guest_sees_only_who_asks_which_account_and_the_mode()
    {
        FinanceApp.SkipIfMissing();
        var (anna, ben) = (await app.NewPersonAsync("anna-first"), await app.NewPersonAsync(Unique("ben-first")));
        var account = await anna.AccountAsync("Gemeinsam");
        await app.ConfirmAsync(anna);
        var invited = await anna.OkAsync(anna.Post($"/api/accounts/{account}/shares", new { person = await app.NameOfAsync(ben), mode = "editor" }));
        Assert.Equal("invited", invited.GetProperty("state").GetString());
        Assert.Equal(0, await AccessAsync(account, ben.Id));                                  // the view that says who may reach what does not show it yet

        var incoming = (await ben.OkAsync(ben.Get("/api/shares/incoming"))).GetProperty("items").EnumerateArray().Single();
        Assert.Equal(["account", "accountId", "invitedAt", "kind", "mode", "owner"], incoming.EnumerateObject().Select(p => p.Name).Order());
        Assert.Equal(("Gemeinsam", "current", "anna-first", "editor"), (incoming.GetProperty("account").GetString(), incoming.GetProperty("kind").GetString(), incoming.GetProperty("owner").GetString(), incoming.GetProperty("mode").GetString()));
        Assert.Empty((await ben.OkAsync(ben.Get("/api/shares"))).GetProperty("received").EnumerateArray());   // nothing yet in "mit mir geteilt"

        await ben.DoneAsync(ben.Post($"/api/shares/{account}/accept", new { mode = "editor" }));
        Assert.Equal(1, await AccessAsync(account, ben.Id));
        Assert.Empty((await ben.OkAsync(ben.Get("/api/shares/incoming"))).GetProperty("items").EnumerateArray());
        Assert.Equal("anna-first", (await ben.OkAsync(ben.Get("/api/shares"))).GetProperty("received")[0].GetProperty("owner").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await ben.Post($"/api/shares/{account}/accept", new { mode = "editor" })).Status);   // a second yes finds nothing to answer
        Assert.Contains("share.invited", await AuditAsync(anna.Id, "share.%"));
        Assert.Contains("share.accepted", await AuditAsync(anna.Id, "share.%"));
        Assert.Equal(["share.accepted"], await AuditAsync(ben.Id, "share.%"));
    }

    [Fact]
    public async Task Only_the_owner_gives_access_and_the_step_up_is_asked_for_a_new_share_and_for_the_right_to_change_not_for_taking_back()
    {
        FinanceApp.SkipIfMissing();
        var (anna, ben, carla) = (await app.NewPersonAsync(Unique("anna-step")), await app.NewPersonAsync(Unique("ben-step")), await app.NewPersonAsync(Unique("carla-step")));
        var account = await anna.AccountAsync("Konto mit Schritt");
        await app.Db.ExecAsync("update sessions set confirmed_at = null where user_id = $1", None, anna.Id);
        var body = new { person = await app.NameOfAsync(ben), mode = "viewer" };
        Assert.Equal((HttpStatusCode.Forbidden, "stepup.needed"), await anna.Post($"/api/accounts/{account}/shares", body).CodeAsync());
        await app.ConfirmAsync(anna);
        await anna.OkAsync(anna.Post($"/api/accounts/{account}/shares", body));
        await ben.DoneAsync(ben.Post($"/api/shares/{account}/accept", new { mode = "viewer" }));

        await app.Db.ExecAsync("update sessions set confirmed_at = null where user_id = $1", None, anna.Id);
        Assert.Equal((HttpStatusCode.Forbidden, "stepup.needed"), await anna.Put($"/api/accounts/{account}/shares/{ben.Id}", new { mode = "editor" }).CodeAsync());
        await anna.DoneAsync(anna.Put($"/api/accounts/{account}/shares/{ben.Id}", new { mode = "viewer" }));    // no change, and nothing asked for lowering
        await app.ConfirmAsync(anna);
        await anna.DoneAsync(anna.Put($"/api/accounts/{account}/shares/{ben.Id}", new { mode = "editor" }));
        await app.Db.ExecAsync("update sessions set confirmed_at = null where user_id = $1", None, anna.Id);
        await anna.DoneAsync(anna.Put($"/api/accounts/{account}/shares/{ben.Id}", new { mode = "viewer" }));
        Assert.Equal("viewer", await app.Db.ScalarAsync<string>("select mode from account_shares where account_id = $1 and person_id = $2", None, account, ben.Id));
        Assert.Equal(["share.invited", "share.accepted", "share.mode_changed", "share.mode_changed"], await AuditAsync(anna.Id, "share.%"));

        // a guest, and somebody else, cannot see who has the account, change a share, take one back or share onward
        foreach (var other in new[] { ben, carla })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await other.Get($"/api/accounts/{account}/shares")).Status);
            Assert.Equal(HttpStatusCode.NotFound, (await other.Put($"/api/accounts/{account}/shares/{ben.Id}", new { mode = "viewer" })).Status);
            Assert.Equal(HttpStatusCode.NotFound, (await other.Delete($"/api/accounts/{account}/shares/{ben.Id}")).Status);
            await app.ConfirmAsync(other);
            Assert.Equal(HttpStatusCode.NotFound, (await other.Post($"/api/accounts/{account}/shares", new { person = await app.NameOfAsync(anna), mode = "viewer" })).Status);
        }
        Assert.Equal(1, await app.Db.ScalarAsync<long>("select count(*) from account_shares where account_id = $1", None, account));
        Assert.Equal(HttpStatusCode.NotFound, (await anna.Delete($"/api/accounts/{account}/shares/{carla.Id}")).Status);   // there is no share to take back
    }

    [Fact]
    public async Task An_unknown_name_a_blocked_person_one_who_never_signed_in_and_the_owners_own_name_all_get_the_same_answer()
    {
        FinanceApp.SkipIfMissing();
        var anna = await app.NewPersonAsync("anna-names");
        var account = await anna.AccountAsync("Konto fuer Namen");
        await app.ConfirmAsync(anna);
        var users = app.Services.GetRequiredService<Base.Accounts.UserStore>();
        var blockedName = Unique("erika-blocked");
        var blocked = await app.NewPersonAsync(blockedName);
        await users.SetStateAsync(blocked.Id, "blocked");
        var invited = await users.CreateInvitedAsync(Unique("frank-invited"), "member");              // a row without a first sign-in
        var answers = new List<(HttpStatusCode, string, string)>();
        foreach (var name in new[] { "nobody-by-this-name", blockedName, invited.Name, "anna-names", "ANNA-NAMES" })
        {
            var (status, body) = await anna.Post($"/api/accounts/{account}/shares", new { person = name, mode = "viewer" });
            answers.Add((status, body.GetProperty("error").GetString()!, body.GetProperty("message").GetString()!));
        }
        Assert.Single(answers.Distinct());
        Assert.Equal((HttpStatusCode.BadRequest, "share.person_unknown"), (answers[0].Item1, answers[0].Item2));
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from account_shares where account_id = $1", None, account));
        // a name that exists is found whatever its case
        var carla = await app.NewPersonAsync(Unique("Carla-Case"));
        await anna.OkAsync(anna.Post($"/api/accounts/{account}/shares", new { person = (await app.NameOfAsync(carla)).ToLowerInvariant(), mode = "viewer" }));
        Assert.Equal((HttpStatusCode.Conflict, "share.exists"), await anna.Post($"/api/accounts/{account}/shares", new { person = await app.NameOfAsync(carla), mode = "editor" }).CodeAsync());
        Assert.Equal(HttpStatusCode.NotFound, (await anna.Post($"/api/accounts/{Guid.NewGuid()}/shares", new { person = await app.NameOfAsync(carla), mode = "viewer" })).Status);
        Assert.Equal(carla.Id, await app.Db.ScalarAsync<Guid>("select person_id from account_shares where account_id = $1", None, account));
    }

    [Fact]
    public async Task The_database_itself_refuses_a_share_with_the_owner_and_a_state_that_does_not_fit_its_day()
    {
        FinanceApp.SkipIfMissing();
        var account = await app.Anna.AccountAsync("Konto fuer den Trigger");
        var refused = await Assert.ThrowsAsync<PostgresException>(() => app.Db.ExecAsync("insert into account_shares (account_id, person_id, mode, state, invited_at) values ($1, $2, 'viewer', 'invited', now())", None, account, app.Anna.Id));
        Assert.Contains("share.self", refused.MessageText);
        await Assert.ThrowsAsync<PostgresException>(() => app.Db.ExecAsync("insert into account_shares (account_id, person_id, mode, state, invited_at) values ($1, $2, 'viewer', 'active', now())", None, account, app.Ben.Id));
    }

    [Fact]
    public async Task The_limits_are_settings_the_people_per_account_the_open_invitations_and_the_tries_per_hour()
    {
        FinanceApp.SkipIfMissing();
        var anna = await app.NewPersonAsync(Unique("anna-limits"));
        var (a, b) = (await anna.AccountAsync("Grenze eins"), await anna.AccountAsync("Grenze zwei"));
        var people = new List<string>();
        for (var i = 0; i < 4; i++) people.Add(await app.NameOfAsync(await app.NewPersonAsync(Unique("grenze-" + i))));
        await app.ConfirmAsync(anna);
        try
        {
            await app.Anna.DoneAsync(app.Anna.Put("/api/instance-settings/shares.max_people", new { value = 2 }));
            await app.Anna.DoneAsync(app.Anna.Put("/api/instance-settings/shares.max_open_invites", new { value = 3 }));
            await anna.OkAsync(anna.Post($"/api/accounts/{a}/shares", new { person = people[0], mode = "viewer" }));
            await anna.OkAsync(anna.Post($"/api/accounts/{a}/shares", new { person = people[1], mode = "viewer" }));
            Assert.Equal((HttpStatusCode.Conflict, "share.too_many"), await anna.Post($"/api/accounts/{a}/shares", new { person = people[2], mode = "viewer" }).CodeAsync());
            await anna.OkAsync(anna.Post($"/api/accounts/{b}/shares", new { person = people[2], mode = "viewer" }));       // three open now
            Assert.Equal((HttpStatusCode.Conflict, "share.too_many_invites"), await anna.Post($"/api/accounts/{b}/shares", new { person = people[3], mode = "viewer" }).CodeAsync());
            // the settings refuse a value outside their rule
            Assert.Equal(HttpStatusCode.BadRequest, (await app.Anna.Put("/api/instance-settings/shares.max_people", new { value = 0 })).Status);
            Assert.Equal(HttpStatusCode.BadRequest, (await app.Anna.Put("/api/instance-settings/shares.invite_days", new { value = 400 })).Status);
        }
        finally { await app.Db.ExecAsync("delete from instance_settings where key like 'shares.%'", None); }

        // every try counts, a name that exists or not, and the hour passes
        var clock = new Base.Core.ManualTime(DateTimeOffset.Parse("2026-11-30T10:00:00Z"));
        var limiter = new InviteLimiter(clock);
        Assert.Equal([0, 0, 0], [limiter.Try(anna.Id, 3), limiter.Try(anna.Id, 3), limiter.Try(anna.Id, 3)]);
        Assert.True(limiter.Try(anna.Id, 3) > 0);
        Assert.Equal(0, limiter.Try(app.Ben.Id, 3));                                                                   // another owner has his own count
        clock.Advance(TimeSpan.FromMinutes(61));
        Assert.Equal(0, limiter.Try(anna.Id, 3));
    }

    [Fact]
    public async Task The_tries_of_an_owner_are_limited_per_hour_through_the_route_too()
    {
        FinanceApp.SkipIfMissing();
        var anna = await app.NewPersonAsync(Unique("anna-rate"));
        var account = await anna.AccountAsync("Konto fuer die Rate");
        await app.ConfirmAsync(anna);
        try
        {
            await app.Db.ExecAsync("insert into instance_settings (key, value) values ('shares.invites_per_hour', '2'::jsonb)", None);
            Assert.Equal(HttpStatusCode.BadRequest, (await anna.Post($"/api/accounts/{account}/shares", new { person = "nobody-1", mode = "viewer" })).Status);
            Assert.Equal(HttpStatusCode.BadRequest, (await anna.Post($"/api/accounts/{account}/shares", new { person = "nobody-2", mode = "viewer" })).Status);
            var third = await anna.Post($"/api/accounts/{account}/shares", new { person = "nobody-3", mode = "viewer" });
            Assert.Equal((HttpStatusCode.TooManyRequests, "too_many"), (third.Status, third.Body.GetProperty("error").GetString()!));
        }
        finally { await app.Db.ExecAsync("delete from instance_settings where key = 'shares.invites_per_hour'", None); }
    }

    [Fact]
    public async Task An_invitation_nobody_answers_ends_after_its_days_and_can_no_longer_be_accepted()
    {
        FinanceApp.SkipIfMissing();
        var (anna, ben) = (await app.NewPersonAsync(Unique("anna-late")), await app.NewPersonAsync(Unique("ben-late")));
        var account = await anna.AccountAsync("Einladung die ablaeuft");
        await app.ConfirmAsync(anna);
        await anna.OkAsync(anna.Post($"/api/accounts/{account}/shares", new { person = await app.NameOfAsync(ben), mode = "viewer" }));
        await app.Db.ExecAsync("update account_shares set invited_at = now() - interval '15 days' where account_id = $1", None, account);
        Assert.Empty((await ben.OkAsync(ben.Get("/api/shares/incoming"))).GetProperty("items").EnumerateArray());      // not offered any more, whether the job has run or not
        Assert.Equal(HttpStatusCode.NotFound, (await ben.Post($"/api/shares/{account}/accept", new { mode = "viewer" })).Status);
        await app.Services.GetRequiredService<ShareStore>().ExpireInvitesAsync(None);
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from account_shares where account_id = $1", None, account));
        Assert.Contains("share.expired", await AuditAsync(anna.Id, "share.%"));
    }

    [Fact]
    public async Task The_guest_can_say_no_or_leave_and_the_owner_can_take_back_and_each_is_in_the_histories()
    {
        FinanceApp.SkipIfMissing();
        var (anna, ben, carla) = (await app.NewPersonAsync(Unique("anna-leave")), await app.NewPersonAsync(Unique("ben-leave")), await app.NewPersonAsync(Unique("carla-leave")));
        var account = await anna.AccountAsync("Konto zum Gehen");
        await app.ConfirmAsync(anna);
        await anna.OkAsync(anna.Post($"/api/accounts/{account}/shares", new { person = await app.NameOfAsync(ben), mode = "viewer" }));
        await anna.OkAsync(anna.Post($"/api/accounts/{account}/shares", new { person = await app.NameOfAsync(carla), mode = "editor" }));
        await ben.DoneAsync(ben.Delete($"/api/shares/{account}/mine"));                         // no
        await carla.DoneAsync(carla.Post($"/api/shares/{account}/accept", new { mode = "editor" }));
        Assert.Equal(1, await AccessAsync(account, carla.Id));
        await carla.DoneAsync(carla.Delete($"/api/shares/{account}/mine"));                     // leaving
        Assert.Equal(0, await AccessAsync(account, carla.Id));
        await anna.OkAsync(anna.Post($"/api/accounts/{account}/shares", new { person = await app.NameOfAsync(ben), mode = "viewer" }));
        await ben.DoneAsync(ben.Post($"/api/shares/{account}/accept", new { mode = "viewer" }));
        await anna.DoneAsync(anna.Delete($"/api/accounts/{account}/shares/{ben.Id}"));            // taking back
        Assert.Equal(0, await AccessAsync(account, ben.Id));
        Assert.Equal(["share.invited", "share.invited", "share.declined", "share.accepted", "share.left", "share.invited", "share.accepted", "share.revoked"], await AuditAsync(anna.Id, "share.%"));
        Assert.Equal(["share.accepted", "share.left"], await AuditAsync(carla.Id, "share.%"));
        Assert.Equal(["share.declined", "share.accepted", "share.revoked"], await AuditAsync(ben.Id, "share.%"));
        // the audit detail names people and the mode, never a text of the account
        var detail = await app.Db.QueryAsync("select detail::text from app_audit where user_id = $1 and action like 'share.%'", r => r.GetString(0), None, anna.Id);
        Assert.DoesNotContain(detail, d => d.Contains("Konto zum Gehen"));
    }

    [Fact]
    public async Task Deleting_an_account_or_a_person_takes_their_shares_with_them()
    {
        FinanceApp.SkipIfMissing();
        var (anna, ben) = (await app.NewPersonAsync(Unique("anna-gone")), await app.NewPersonAsync(Unique("ben-gone")));
        var (a, b) = (await anna.AccountAsync("Weg eins"), await anna.AccountAsync("Weg zwei"));
        await app.ShareAsync(anna, a, ben, "viewer");
        await app.ShareAsync(anna, b, ben, "viewer");
        await anna.DoneAsync(anna.Delete($"/api/accounts/{a}"));
        Assert.Equal([b], await app.Db.QueryAsync("select account_id from account_shares where person_id = $1", r => r.GetGuid(0), None, ben.Id));
        await app.Db.ExecAsync("delete from users where id = $1", None, ben.Id);
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from account_shares where account_id = $1", None, b));
    }

    [Fact]
    public async Task Both_caps_answer_before_the_name_is_looked_up_so_a_name_is_no_oracle_for_the_people_of_the_installation()
    {
        FinanceApp.SkipIfMissing();
        var anna = await app.NewPersonAsync(Unique("anna-oracle"));
        var (a, b) = (await anna.AccountAsync("Orakel eins"), await anna.AccountAsync("Orakel zwei"));
        var (first, second) = (await app.NameOfAsync(await app.NewPersonAsync(Unique("orakel-1"))), await app.NameOfAsync(await app.NewPersonAsync(Unique("orakel-2"))));
        await app.ConfirmAsync(anna);
        try
        {
            await app.Anna.DoneAsync(app.Anna.Put("/api/instance-settings/shares.max_people", new { value = 1 }));
            await app.Anna.DoneAsync(app.Anna.Put("/api/instance-settings/shares.max_open_invites", new { value = 1 }));
            await anna.OkAsync(anna.Post($"/api/accounts/{a}/shares", new { person = first, mode = "viewer" }));
            // the account is full: a person who exists and one who does not get the same answer
            Assert.Equal((HttpStatusCode.Conflict, "share.too_many"), await anna.Post($"/api/accounts/{a}/shares", new { person = second, mode = "viewer" }).CodeAsync());
            Assert.Equal((HttpStatusCode.Conflict, "share.too_many"), await anna.Post($"/api/accounts/{a}/shares", new { person = "niemand-" + Guid.NewGuid().ToString("N")[..6], mode = "viewer" }).CodeAsync());
            // the open invitations are used up: the same on another account
            Assert.Equal((HttpStatusCode.Conflict, "share.too_many_invites"), await anna.Post($"/api/accounts/{b}/shares", new { person = second, mode = "viewer" }).CodeAsync());
            Assert.Equal((HttpStatusCode.Conflict, "share.too_many_invites"), await anna.Post($"/api/accounts/{b}/shares", new { person = "niemand-" + Guid.NewGuid().ToString("N")[..6], mode = "viewer" }).CodeAsync());
        }
        finally { await app.Db.ExecAsync("delete from instance_settings where key like 'shares.%'", None); }
    }

    [Fact]
    public async Task An_invitation_that_ran_out_does_not_block_a_new_one_before_the_job_has_taken_it_and_is_in_both_histories()
    {
        FinanceApp.SkipIfMissing();
        var (anna, ben, carla) = (await app.NewPersonAsync(Unique("anna-stale")), await app.NewPersonAsync(Unique("ben-stale")), await app.NewPersonAsync(Unique("carla-stale")));
        var account = await anna.AccountAsync("Alte Einladung");
        await app.ConfirmAsync(anna);
        try
        {
            await app.Anna.DoneAsync(app.Anna.Put("/api/instance-settings/shares.max_open_invites", new { value = 1 }));
            await app.Anna.DoneAsync(app.Anna.Put("/api/instance-settings/shares.max_people", new { value = 1 }));
            await anna.OkAsync(anna.Post($"/api/accounts/{account}/shares", new { person = await app.NameOfAsync(ben), mode = "viewer" }));
            await app.Db.ExecAsync("update account_shares set invited_at = now() - interval '15 days' where account_id = $1", None, account);
            // the old one counts neither against the open invitations nor the people, and does not make "exists"
            await anna.OkAsync(anna.Post($"/api/accounts/{account}/shares", new { person = await app.NameOfAsync(ben), mode = "editor" }));
            Assert.Equal("editor", await app.Db.ScalarAsync<string>("select mode from account_shares where account_id = $1 and person_id = $2", None, account, ben.Id));
            Assert.Equal(["share.expired"], (await AuditAsync(ben.Id, "share.expired")));
            Assert.Equal(["share.expired"], (await AuditAsync(anna.Id, "share.expired")));
            // the new one counts
            Assert.Equal((HttpStatusCode.Conflict, "share.too_many"), await anna.Post($"/api/accounts/{account}/shares", new { person = await app.NameOfAsync(carla), mode = "viewer" }).CodeAsync());
            // the daily job writes the person's side, too
            await app.Db.ExecAsync("update account_shares set invited_at = now() - interval '15 days' where account_id = $1", None, account);
            await app.Services.GetRequiredService<ShareStore>().ExpireInvitesAsync(None);
            Assert.Equal(["share.expired", "share.expired"], await AuditAsync(ben.Id, "share.expired"));
        }
        finally { await app.Db.ExecAsync("delete from instance_settings where key like 'shares.%'", None); }
    }

    [Fact]
    public async Task Deleting_an_account_takes_its_shares_back_in_both_histories()
    {
        FinanceApp.SkipIfMissing();
        var (anna, ben, carla) = (await app.NewPersonAsync(Unique("anna-del")), await app.NewPersonAsync(Unique("ben-del")), await app.NewPersonAsync(Unique("carla-del")));
        var account = await anna.AccountAsync("Zum Loeschen");
        await app.ShareAsync(anna, account, ben, "viewer");
        await app.ConfirmAsync(anna);
        await anna.OkAsync(anna.Post($"/api/accounts/{account}/shares", new { person = await app.NameOfAsync(carla), mode = "viewer" }));         // still only invited
        await anna.DoneAsync(anna.Delete($"/api/accounts/{account}"));
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from account_shares where account_id = $1", None, account));
        Assert.Equal(["share.invited", "share.accepted", "share.invited", "share.revoked", "share.revoked"], await AuditAsync(anna.Id, "share.%"));
        Assert.Equal(["share.accepted", "share.revoked"], await AuditAsync(ben.Id, "share.%"));
        Assert.Equal(["share.revoked"], await AuditAsync(carla.Id, "share.%"));
        var owner = await app.Db.QueryAsync("select detail::text from app_audit where user_id = $1 and action = 'share.revoked'", r => r.GetString(0), None, ben.Id);
        Assert.Contains(anna.Id.ToString(), owner.Single());
    }

    [Fact]
    public async Task The_yes_carries_the_mode_the_person_saw_and_an_owner_who_changed_it_meanwhile_makes_it_a_conflict()
    {
        FinanceApp.SkipIfMissing();
        var (anna, ben) = (await app.NewPersonAsync(Unique("anna-mode")), await app.NewPersonAsync(Unique("ben-mode")));
        var account = await anna.AccountAsync("Rechte aendern sich");
        await app.ConfirmAsync(anna);
        await anna.OkAsync(anna.Post($"/api/accounts/{account}/shares", new { person = await app.NameOfAsync(ben), mode = "viewer" }));
        Assert.Equal(HttpStatusCode.BadRequest, (await ben.Post($"/api/shares/{account}/accept")).Status);                                       // no mode: not a yes
        Assert.Equal(HttpStatusCode.BadRequest, (await ben.Post($"/api/shares/{account}/accept", new { mode = "owner" })).Status);
        Assert.Equal((HttpStatusCode.Conflict, "share.changed"), await ben.Post($"/api/shares/{account}/accept", new { mode = "editor" }).CodeAsync());   // he saw another
        await anna.DoneAsync(anna.Put($"/api/accounts/{account}/shares/{ben.Id}", new { mode = "editor" }));
        Assert.Equal((HttpStatusCode.Conflict, "share.changed"), await ben.Post($"/api/shares/{account}/accept", new { mode = "viewer" }).CodeAsync());   // the owner raised it after he read
        Assert.Equal("invited", await app.Db.ScalarAsync<string>("select state from account_shares where account_id = $1", None, account));
        Assert.Equal("editor", (await ben.OkAsync(ben.Get("/api/shares/incoming"))).GetProperty("items")[0].GetProperty("mode").GetString());       // the page reads it again
        await ben.DoneAsync(ben.Post($"/api/shares/{account}/accept", new { mode = "editor" }));
        Assert.Equal("active", await app.Db.ScalarAsync<string>("select state from account_shares where account_id = $1", None, account));
    }
}
