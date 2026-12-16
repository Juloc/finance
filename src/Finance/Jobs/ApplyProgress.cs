namespace Finance.Jobs;

/// <summary>What the apply of an import shows while it runs, decoded from the job's numbers: "Konto <see cref="Account"/> von <see cref="Accounts"/> · <see cref="Rows"/> Buchungen" and a bar at <see cref="Value"/> of <see cref="Max"/>.</summary>
public sealed record ApplyShown(int Account, int Accounts, long Rows, long Value, long Max);

/// <summary>
/// The one source of what the apply of an import reports (pure but for the job it tells): the accounts one after the other, the rows written in all of them so far, and a bar over the accounts whose value only ever grows,
/// so a row count of one account (which starts again at 0 with the next) never makes a number or the bar jump back. The job's step is <see cref="Step"/>, its done/total the bar in <see cref="Unit"/>ths of an account,
/// its extra the rows; <see cref="Decode"/> reads them again for the panel.
/// </summary>
public sealed class ApplyProgress(JobProgress job, int accounts)
{
    public const string Step = "apply";
    public const long Unit = 1000;

    private int _account;
    private long _rows, _rowsBefore, _value;

    /// <summary>The account (0-based) the apply starts on.</summary>
    public void StartAccount(int index)
    {
        _account = Math.Clamp(index, 0, Math.Max(accounts - 1, 0));
        _rowsBefore = _rows;
        Tell(0, 0);
    }

    /// <summary>Rows written in the account so far, of <paramref name="total"/> it writes.</summary>
    public void Rows(long written, long total) => Tell(written, total);

    /// <summary>The account is written: its rows are counted for good and its share of the bar is full.</summary>
    public void EndAccount(long written)
    {
        _rows = Math.Max(_rows, _rowsBefore + written);
        _value = Math.Max(_value, (_account + 1) * Unit);
        job.Step(Step, _value, accounts * Unit, _rows);
    }

    private void Tell(long written, long total)
    {
        _rows = Math.Max(_rows, _rowsBefore + Math.Max(written, 0));
        var inside = total > 0 ? Math.Clamp(written, 0, total) * (Unit - 1) / total : 0;
        _value = Math.Max(_value, _account * Unit + inside);
        job.Step(Step, _value, accounts * Unit, _rows);
    }

    /// <summary>What the panel shows of a running apply step; the account is never beyond the accounts.</summary>
    public static ApplyShown Decode(long done, long total, long rows)
    {
        var accounts = (int)Math.Max(total / Unit, 1);
        var account = (int)Math.Clamp(done / Unit + 1, 1, accounts);
        return new(account, accounts, Math.Max(rows, 0), Math.Clamp(done, 0, total), total);
    }
}
