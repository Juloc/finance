using Base.Core;
using Microsoft.Extensions.Logging;

namespace Finance.Banks.FinTs;

/// <summary>
/// A failed dialog with the bank, reduced to what may leave: our code (a code with a text, I18N-02), the kind that decides what happens to the
/// connection, and the bank's own four-digit code (never its text, which is only logged). ARCHITECTURE 6.9: a wrong PIN or a locked access is
/// never tried again by itself, because three wrong PINs lock the access at the bank.
/// </summary>
public sealed record FinTsFailure(string Kind, string Code, string? BankCode)
{
    public const string PinWrong = "bank.fints_pin_wrong", AccessLocked = "bank.fints_access_locked", RenewAtBank = "bank.fints_renew_at_bank", BankError = "bank.fints_bank_error", Failed = "bank.fints_sync_failed",
        Off = "bank.fints_off", Exists = "bank.fints_exists", SecretMissing = "bank.fints_secret_missing", TanNeeded = "bank.tan_needed", TanPending = "bank.tan_pending",
        NoTanPending = "bank.no_tan_pending", TanRefused = "bank.tan_refused";

    /// <summary>Every code of the FinTS flows, for the test that each has its text in both languages.</summary>
    public static readonly IReadOnlyList<string> Codes = [PinWrong, AccessLocked, RenewAtBank, BankError, Failed, Off, Exists, SecretMissing, TanNeeded, TanPending, NoTanPending, TanRefused];

    /// <summary>A wrong PIN, a locked access, a secret that does not open: the connection waits for a person and nothing asks the bank again.</summary>
    public bool NeedsPerson => Kind is "pin_wrong" or "access_locked" or "renew_at_bank" or "secret_missing";

    public static FinTsFailure From(FinTsException e) => e.Code switch
    {
        "pin_wrong" => new("pin_wrong", PinWrong, Cut(e.BankCode)),
        "access_locked" => new("access_locked", AccessLocked, Cut(e.BankCode)),
        "renew_at_bank" => new("renew_at_bank", RenewAtBank, Cut(e.BankCode)),
        "bank_error" => new("bank_error", BankError, Cut(e.BankCode)),
        { } c when c.StartsWith("transport_", StringComparison.Ordinal) => new("transport", "bank.provider_unavailable", null),
        _ => new("other", Failed, null),
    };

    /// <summary>
    /// What an exception of a dialog comes to, written to the log without a secret: every code the bank sent (its umbrella <c>9800</c> hides the real
    /// reason in the codes behind it), the segment it points at and the shape of what was sent, never a value. The bank's text is logged with the login
    /// and the PIN taken out, in case it quotes them. The caller leaves an exception that is its own cancellation alone.
    /// </summary>
    public static FinTsFailure Of(Exception e, ILogger log, string operation, params string[] secrets)
    {
        switch (e)
        {
            case FinTsException f:
                var failure = From(f);
                log.LogWarning("FinTS {Operation} failed. ErrorCode={ErrorCode}, BankCode={BankCode}, SegmentReference={SegmentReference}, BankMessage={BankMessage}, AllCodes={AllCodes}, SentShape={SentShape}",
                    operation, f.Code ?? "bank_error", f.BankCode ?? "-", f.SegmentReference ?? "-", Plain(f.BankMessage ?? f.Message, secrets), Plain(f.BankCodeSummary, secrets), f.SentShapeSummary);
                return failure;
            case HttpRequestException or OperationCanceledException:
                log.LogWarning("FinTS {Operation}: the bank did not answer", operation);
                return new("transport", "bank.provider_unavailable", null);
            default:
                // the exception's own text can hold what the code was working on: only its type is logged
                log.LogError("FinTS {Operation} failed unexpectedly: {Type}", operation, e.GetType().Name);
                return new("other", Failed, null);
        }
    }

    private static string Plain(string? text, string[] secrets)
    {
        if (string.IsNullOrWhiteSpace(text)) return "-";
        var plain = text.Replace('\r', ' ').Replace('\n', ' ').Trim();
        foreach (var secret in secrets.Where(s => s.Length > 0)) plain = plain.Replace(secret, "***", StringComparison.Ordinal);
        return plain.Length > 500 ? plain[..500] : plain;
    }

    private static string? Cut(string? code) => code is null ? null : new string(code.Where(char.IsAsciiLetterOrDigit).Take(80).ToArray()) is { Length: > 0 } cut ? cut : null;

    public Error ToError() => Kind switch
    {
        "pin_wrong" or "access_locked" or "renew_at_bank" => Error.Conflict(Code, "The bank refused the login."),
        _ => new Error(ErrorKind.Failed, Code, "The bank could not be asked."),
    };
}
