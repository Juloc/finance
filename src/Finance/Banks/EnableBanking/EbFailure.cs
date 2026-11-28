using System.Text;
using System.Text.Json;
using Base.Core;

namespace Finance.Banks.EnableBanking;

/// <summary>What kind of failure the provider answered with: what the caller does about it depends on the class, not on the words (ARCHITECTURE 6.8).</summary>
public enum EbClass
{
    /// <summary>429 or <c>ASPSP_RATE_LIMIT_EXCEEDED</c>: the connection rests; never retried.</summary>
    RateLimit,
    /// <summary>The consent or the session is gone (expired, revoked, closed) or must be given again: the person has to connect again.</summary>
    Consent,
    /// <summary>401 or 403: the person's application was refused. A bare 401 is <b>not</b> an expired consent (FullWorth quirk 9): somebody must look.</summary>
    Application,
    /// <summary><c>PSU_HEADER_NOT_PROVIDED</c>: the bank wanted the person's browser and a background read cannot send it.</summary>
    Psu,
    /// <summary><c>WRONG_TRANSACTIONS_PERIOD</c>: the window asked for is not allowed (the sync narrows it once).</summary>
    Period,
    /// <summary>408, 500, 502, 503, 504 after the retries, or no answer at all.</summary>
    Transient,
    /// <summary>400, 404, 422: the provider did not accept the request.</summary>
    Invalid,
    Unknown,
}

/// <summary>
/// A failed call to the provider, reduced to what may leave the client: its class, <i>our</i> code (a code with a text, I18N-02), the provider's own
/// code cut to <c>A-Z</c>, <c>0-9</c>, <c>_</c> and 80 characters, the status, and when to ask again. The body is never kept, logged or returned.
/// </summary>
public sealed record EbFailure(EbClass Class, string Code, string? ProviderCode, int Status, DateTimeOffset? RetryAt)
{
    /// <summary>Every code a failure can carry, for the test that every one has its text in both languages.</summary>
    public static readonly IReadOnlyList<string> Codes =
        ["bank.rate_limited", "bank.consent_ended", "bank.app_auth_failed", "bank.psu_context", "bank.history_period", "bank.provider_unavailable", "bank.request_rejected", "bank.sync_failed", "bank.provider_unreadable"];

    /// <summary>The failure of an answer: <paramref name="body"/> is read for the provider's code only.</summary>
    public static EbFailure From(int status, string body, DateTimeOffset? retryAt)
    {
        var provider = CodeOf(body);
        var (cls, code) = Classify(status, provider);
        return new(cls, code, provider, status, retryAt);
    }

    /// <summary>The call never got an answer (the network, the timeout): the provider is unavailable, with nothing to read.</summary>
    public static EbFailure NoAnswer() => new(EbClass.Transient, "bank.provider_unavailable", null, 0, null);

    private static (EbClass, string) Classify(int status, string? provider)
    {
        var p = provider ?? "";
        if (status == 429 || p == "ASPSP_RATE_LIMIT_EXCEEDED") return (EbClass.RateLimit, "bank.rate_limited");
        // the words the provider and the banks use for a consent or a session that is over, or has to be given again
        if (new[] { "CONSENT", "SESSION", "ACCESS_EXPIRED", "TOKEN_EXPIRED", "EXPIRED", "REVOK", "CLOSED", "AUTHORIZATION_FAILED", "AUTHORIZATION_REQUIRED", "REAUTHORIZE" }.Any(p.Contains))
            return (EbClass.Consent, "bank.consent_ended");
        if (status is 401 or 403 || p is "UNAUTHORIZED" or "FORBIDDEN") return (EbClass.Application, "bank.app_auth_failed");
        if (p == "PSU_HEADER_NOT_PROVIDED") return (EbClass.Psu, "bank.psu_context");
        if (p == "WRONG_TRANSACTIONS_PERIOD") return (EbClass.Period, "bank.history_period");
        if (status is 408 or 500 or 502 or 503 or 504) return (EbClass.Transient, "bank.provider_unavailable");
        if (status is 400 or 404 or 422) return (EbClass.Invalid, "bank.request_rejected");
        return (EbClass.Unknown, "bank.sync_failed");
    }

    /// <summary>The provider's code: <c>error_code</c>, else <c>code</c>, else <c>error</c>; upper case, only <c>A-Z</c>, <c>0-9</c> and <c>_</c>, at most 80 characters. Null when there is none.</summary>
    public static string? CodeOf(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
            foreach (var name in new[] { "error_code", "code", "error" })
            {
                if (!doc.RootElement.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String) continue;
                var cut = new StringBuilder();
                foreach (var c in value.GetString()!.ToUpperInvariant()) if (c is (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '_' && cut.Length < 80) cut.Append(c);
                return cut.Length == 0 ? null : cut.ToString();
            }
        }
        catch (JsonException) { /* not JSON: no code */ }
        return null;
    }

    /// <summary>The failure as an answer of this app: our code, the status the person's call gets, and for a rest the time to ask again.</summary>
    public Error ToError(DateTimeOffset now) => Class switch
    {
        EbClass.RateLimit => new Error(ErrorKind.TooMany, Code, "The bank asked to be left alone for a while.", RetryAfter: RetryAt is { } at ? (int)Math.Max(1, (at - now).TotalSeconds) : 0),
        EbClass.Consent or EbClass.Application or EbClass.Psu or EbClass.Period => Error.Conflict(Code, "The provider refused the request."),
        _ => new Error(ErrorKind.Failed, Code, "The provider could not be asked."),
    };
}
