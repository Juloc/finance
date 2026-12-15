namespace Finance.Imports;

/// <summary>What the person decided about one row that is probably there already.</summary>
public enum DupState { Open = 0, Same = 1, New = 2 }

/// <summary>
/// The decisions of the step Doppelte, pure: one state per row of the probably-same list (in the list's fixed order), carried in the address from step to step (<c>dec=</c>) so that they need no storage and a reload comes back to
/// them. Three states fit in one character (base 36), the first six characters of the dry run's digest in front say which plan they belong to: after another plan (a new mapping) every row is open again, never decided by a stale list.
/// </summary>
public static class DupDecisions
{
    private const string Digits = "0123456789abcdefghijklmnopqrstuvwxyz";

    private static string Stamp(string digest) => digest.Length >= 6 ? digest[..6] : digest;

    /// <summary>The address value of the states of this plan.</summary>
    public static string Encode(string digest, IReadOnlyList<DupState> states)
    {
        var text = new System.Text.StringBuilder(Stamp(digest)).Append('-');
        for (var i = 0; i < states.Count; i += 3)
        {
            var value = (int)states[i] + (i + 1 < states.Count ? (int)states[i + 1] * 3 : 0) + (i + 2 < states.Count ? (int)states[i + 2] * 9 : 0);
            text.Append(Digits[value]);
        }
        return text.ToString();
    }

    /// <summary>The <paramref name="count"/> states of the value; all open when there is none, when it is another plan's or when it does not fit.</summary>
    public static DupState[] Decode(string? value, string digest, int count)
    {
        var states = new DupState[count];
        var stamp = Stamp(digest);
        if (value is null || count == 0 || !value.StartsWith(stamp + "-", StringComparison.Ordinal) || value.Length != stamp.Length + 1 + (count + 2) / 3) return states;
        for (var i = 0; i < count; i++)
        {
            var digit = Digits.IndexOf(value[stamp.Length + 1 + i / 3]);
            if (digit is < 0 or > 26) return new DupState[count];
            states[i] = (DupState)(digit / (i % 3 == 0 ? 1 : i % 3 == 1 ? 3 : 9) % 3);
        }
        return states;
    }

    /// <summary>The number of rows still open.</summary>
    public static int Open(IReadOnlyList<DupState> states) => states.Count(s => s == DupState.Open);
}
