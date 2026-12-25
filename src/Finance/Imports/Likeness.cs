namespace Finance.Imports;

/// <summary>How alike two payments are by their words: the one rule of the import's pairing and of the question whether two bookings are one payment. Pure.</summary>
public static class Likeness
{
    /// <summary>How well two normalised purposes (<see cref="Ingest.PurposeNorm"/>) agree: 0 equal, 1 one holds the other (the shorter has at least 12 characters), 3 neither.</summary>
    public static int PurposeRank(string a, string b)
    {
        if (a.Length == 0 || b.Length == 0) return 3;
        if (a == b) return 0;
        return Math.Min(a.Length, b.Length) >= 12 && (a.Contains(b, StringComparison.Ordinal) || b.Contains(a, StringComparison.Ordinal)) ? 1 : 3;
    }

    /// <summary>Two normalised counterparties are alike when one contains the other (at least 3 characters) or their first words of at least 3 letters are equal.</summary>
    public static bool Similar(string a, string b)
    {
        if (a.Length == 0 || b.Length == 0) return false;
        if (Math.Min(a.Length, b.Length) >= 3 && (a.Contains(b, StringComparison.Ordinal) || b.Contains(a, StringComparison.Ordinal))) return true;
        var (first, second) = (a.Split(' ')[0], b.Split(' ')[0]);
        return first.Length >= 3 && first.All(char.IsLetter) && first == second;
    }
}
