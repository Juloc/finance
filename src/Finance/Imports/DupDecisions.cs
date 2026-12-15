namespace Finance.Imports;

/// <summary>What the person decided about one row that is probably there already.</summary>
public enum DupState { Open = 0, Same = 1, New = 2 }

/// <summary>Which text of a pair the page shows for the purpose: the one that is not empty (the bank's when both are), or the file's, or the bank's.</summary>
public enum PurposePick { Auto = 0, File = 1, Bank = 2 }

/// <summary>
/// The answer for one pair: its state and, for "Dieselbe", what Finanzen shows (who and day: the file's or the bank's text; the purpose: <see cref="PurposePick"/>) and whether the bank's text is remembered as another spelling
/// of the file's name (<see cref="Alias"/>). The bank's data stay as they are whatever is picked. The defaults are the ones of the page: who from the file, the day from the bank, the purpose the one that is not empty, the alias on.
/// </summary>
public readonly record struct DupPick(DupState State, bool WerFile = true, bool DatumFile = false, PurposePick Zweck = PurposePick.Auto, bool Alias = true)
{
    public static DupPick Open => new(DupState.Open);
    public static DupPick New => new(DupState.New);
    public static DupPick Same => new(DupState.Same);
}

/// <summary>
/// The decisions of the step Doppelte, pure: one answer per row of the probably-same list (in the list's fixed order), carried in the address from step to step (<c>dec=</c>) so that they need no storage and a reload comes back to them.
/// One character (base 36) per row: 0 open, 1 new, and for the same 2 + who (1 = file) + 2 * day (1 = file) + 4 * purpose (0 auto, 1 file, 2 bank) + 12 * alias. The first six characters of the dry run's digest in front say which plan
/// they belong to: after another plan (a new mapping) every row is open again, never decided by a stale list.
/// </summary>
public static class DupDecisions
{
    private const string Digits = "0123456789abcdefghijklmnopqrstuvwxyz";
    private const int Highest = 25;

    private static string Stamp(string digest) => digest.Length >= 6 ? digest[..6] : digest;

    private static char Digit(DupPick p) => p.State switch
    {
        DupState.Open => Digits[0],
        DupState.New => Digits[1],
        _ => Digits[2 + (p.WerFile ? 1 : 0) + (p.DatumFile ? 2 : 0) + (int)p.Zweck * 4 + (p.Alias ? 12 : 0)],
    };

    private static DupPick Pick(int digit)
    {
        if (digit < 2) return digit == 0 ? DupPick.Open : DupPick.New;
        var bits = digit - 2;
        return new DupPick(DupState.Same, (bits & 1) != 0, (bits & 2) != 0, (PurposePick)(bits / 4 % 3), bits >= 12);
    }

    /// <summary>The address value of the answers of this plan.</summary>
    public static string Encode(string digest, IReadOnlyList<DupPick> picks)
    {
        var text = new System.Text.StringBuilder(Stamp(digest)).Append('-');
        foreach (var p in picks) text.Append(Digit(p));
        return text.ToString();
    }

    /// <summary>The <paramref name="count"/> answers of the value; all open when there is none, when it is another plan's or when it does not fit.</summary>
    public static DupPick[] Decode(string? value, string digest, int count)
    {
        var picks = new DupPick[count];
        var stamp = Stamp(digest);
        if (value is null || count == 0 || !value.StartsWith(stamp + "-", StringComparison.Ordinal) || value.Length != stamp.Length + 1 + count) return picks;
        for (var i = 0; i < count; i++)
        {
            var digit = Digits.IndexOf(value[stamp.Length + 1 + i]);
            if (digit is < 0 or > Highest) return new DupPick[count];
            picks[i] = Pick(digit);
        }
        return picks;
    }

    /// <summary>The number of rows still open.</summary>
    public static int Open(IReadOnlyList<DupPick> picks) => picks.Count(p => p.State == DupState.Open);
}
