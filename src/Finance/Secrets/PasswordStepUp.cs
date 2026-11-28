using Base.Accounts;
using Base.Core;

namespace Finance;

/// <summary>
/// "Changing the private key or the FinTS PIN needs the current password" (ARCHITECTURE 1.3, AUTH-10): a session alone is not enough to change what lets
/// the app read a bank. The base asks for the current password in its own account endpoints, but keeps the check private to them; this is the same check
/// built from the base's public parts and its limits, so a wrong guess counts against the same account and address as in the account's own page, and
/// the answer has the same shape (<c>password.current</c> at the field <c>current</c>). It never tells a person of the central sign-in anything but
/// "not right": such a person has no password here.
/// </summary>
public sealed class PasswordStepUp(UserStore users, PasswordHasher hasher, LoginLimiter limiter, ILogger<PasswordStepUp> log)
{
    public async Task<Result> CheckAsync(SessionIdentity who, string? current, string ip, CancellationToken ct)
    {
        string[] keys = ["acct:" + who.UserId, "ip:" + ip];
        if (limiter.WaitSeconds(keys) is > 0 and var wait) return Error.TooMany(wait);
        if (current is null || current.Length is 0 or > PasswordPolicy.MaxLength)
            return new Error(ErrorKind.Invalid, "input", "The input is not valid.", new Dictionary<string, string> { ["current"] = "input" });
        // the expensive hash runs once at a time per account, as in the account's own page
        var busy = "acct-busy:" + who.UserId;
        if (!limiter.TryBegin(busy, 1)) return Error.TooMany(5);
        try
        {
            if (await users.FindByIdAsync(who.UserId, ct) is not { } user) return Error.Unauthorized();
            var (ok, _) = await hasher.VerifyAsync(current, user.PasswordHash);
            if (!ok)
            {
                foreach (var k in keys) limiter.Fail(k);
                log.LogWarning("Bank: wrong current password for {User} from {Ip}", user.Name, ip);
                return new Error(ErrorKind.Forbidden, "password.current", "The current password is not right.", new Dictionary<string, string> { ["current"] = "password.current" });
            }
            limiter.Succeed("acct:" + user.Id);
            return Result.Success;
        }
        finally { limiter.End(busy); }
    }
}
