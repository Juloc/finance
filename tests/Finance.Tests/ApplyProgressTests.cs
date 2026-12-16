using Finance.Jobs;

namespace Finance.Tests;

/// <summary>What the apply of an import shows while it runs (ApplyProgress): the account and the rows only count up, the bar never goes back, a new account's rows starting at 0 change nothing. Pure, no database.</summary>
public class ApplyProgressTests
{
    [Fact]
    public void The_bar_and_the_rows_never_go_back_across_accounts_and_the_line_names_account_and_rows()
    {
        var jobs = new JobRegistry(TimeProvider.System);
        var (person, id) = (Guid.NewGuid(), Guid.NewGuid());
        var job = jobs.Begin(person, id);
        var progress = new ApplyProgress(job, 3);
        var seen = new List<ApplyShown>();
        void Look() { var v = jobs.Find(person, id)!; seen.Add(ApplyProgress.Decode(v.Done, v.Total, v.Extra)); }

        var files = new[] { 297, 42, 10 };
        for (var account = 0; account < files.Length; account++)
        {
            progress.StartAccount(account);
            Look();
            for (var written = 0L; written < files[account]; written += 100) { progress.Rows(written, files[account]); Look(); }
            progress.EndAccount(files[account]);
            Look();
        }

        for (var i = 1; i < seen.Count; i++)
        {
            Assert.True(seen[i].Value >= seen[i - 1].Value, "the bar went back at " + i);
            Assert.True(seen[i].Rows >= seen[i - 1].Rows, "the rows went back at " + i);
            Assert.True(seen[i].Account >= seen[i - 1].Account, "the account went back at " + i);
        }
        Assert.Equal(3, seen[^1].Accounts);
        Assert.Equal(349, seen[^1].Rows);
        Assert.Equal(seen[^1].Max, seen[^1].Value);
    }

    [Fact]
    public void A_report_of_fewer_rows_than_before_changes_nothing_and_the_account_stays_within_the_accounts()
    {
        var jobs = new JobRegistry(TimeProvider.System);
        var (person, id) = (Guid.NewGuid(), Guid.NewGuid());
        var progress = new ApplyProgress(jobs.Begin(person, id), 2);
        progress.StartAccount(0);
        progress.Rows(80, 100);
        var before = jobs.Find(person, id)!;
        progress.Rows(20, 100);
        var after = jobs.Find(person, id)!;
        Assert.Equal((before.Done, before.Extra), (after.Done, after.Extra));
        Assert.Equal(2, ApplyProgress.Decode(5000, 2000, 0).Account);
        Assert.Equal(1, ApplyProgress.Decode(0, 2000, 0).Account);
    }
}
