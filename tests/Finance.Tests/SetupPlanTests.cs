using Finance.Setup;

namespace Finance.Tests;

/// <summary>The pure part of the guided setup: which steps a way shows, when a step is done (by what exists, never by a press), where Weiter, Später and "Weitermachen" lead, and what a key file's name says.</summary>
public sealed class SetupPlanTests
{
    private static readonly SetupFacts Nothing = new(false, false, false, false, false, false);

    private static SetupMarks Marks(string? way = null, params (string Step, string Mark)[] marks) =>
        new(way, marks.ToDictionary(m => m.Step, m => m.Mark), false, true);

    [Theory]
    [InlineData(null, "hi,way,legal,eb,bank,accounts,import,end")]
    [InlineData("eb", "hi,way,legal,eb,bank,accounts,import,end")]
    [InlineData("fints", "hi,way,fints,bank,accounts,import,end")]
    [InlineData("both", "hi,way,legal,eb,fints,bank,accounts,import,end")]
    public void The_way_decides_which_steps_are_shown(string? way, string expected) =>
        Assert.Equal(expected, string.Join(',', SetupPlan.Visible(way)));

    [Fact]
    public void A_step_is_done_by_what_exists_and_a_press_alone_changes_only_the_steps_without_a_check()
    {
        // the checks come from facts: a mark cannot make them done
        var marked = Marks("both", (SetupSteps.Eb, "confirmed"), (SetupSteps.Bank, "confirmed"));
        Assert.Equal(StepState.Open, SetupPlan.State(SetupSteps.Eb, marked, Nothing));
        Assert.Equal(StepState.Open, SetupPlan.State(SetupSteps.Bank, marked, Nothing));
        Assert.Equal(StepState.Done, SetupPlan.State(SetupSteps.Eb, Marks("both"), Nothing with { EbSaved = true, EbActive = true }));
        Assert.Equal(StepState.Open, SetupPlan.State(SetupSteps.Eb, Marks("both"), Nothing with { EbSaved = true }));          // saved but not active yet
        Assert.Equal(StepState.Done, SetupPlan.State(SetupSteps.Fints, Marks("both"), Nothing with { FintsConnection = true }));
        Assert.Equal(StepState.Done, SetupPlan.State(SetupSteps.Bank, Marks("eb"), Nothing with { BankConnected = true }));
        Assert.Equal(StepState.Done, SetupPlan.State(SetupSteps.Legal, Marks("eb"), Nothing with { LegalDone = true }));
        Assert.Equal(StepState.Done, SetupPlan.State(SetupSteps.Import, Marks("eb"), Nothing with { ImportApplied = true }));
        // the steps without a check of their own are done when the person confirmed them
        Assert.Equal(StepState.Open, SetupPlan.State(SetupSteps.Accounts, Marks("eb"), Nothing));
        Assert.Equal(StepState.Done, SetupPlan.State(SetupSteps.Accounts, Marks("eb", (SetupSteps.Accounts, "confirmed")), Nothing));
        Assert.Equal(StepState.Done, SetupPlan.State(SetupSteps.Way, Marks("fints"), Nothing));
        Assert.Equal(StepState.Open, SetupPlan.State(SetupSteps.Way, Marks(), Nothing));
    }

    [Fact]
    public void A_skipped_step_stays_skipped_until_its_check_is_ok_and_then_is_done()
    {
        var skipped = Marks("eb", (SetupSteps.Legal, "skipped"));
        Assert.Equal(StepState.Skipped, SetupPlan.State(SetupSteps.Legal, skipped, Nothing));
        Assert.Equal(StepState.Done, SetupPlan.State(SetupSteps.Legal, skipped, Nothing with { LegalDone = true }));
    }

    [Fact]
    public void Weiter_and_Spaeter_lead_to_the_next_step_that_is_not_done_and_the_last_step_when_none_is_left()
    {
        var marks = Marks("eb", (SetupSteps.Hi, "confirmed"), (SetupSteps.Legal, "skipped"));
        Assert.Equal(SetupSteps.Legal, SetupPlan.Next(SetupSteps.Way, marks, Nothing));
        Assert.Equal(SetupSteps.Eb, SetupPlan.Next(SetupSteps.Legal, marks, Nothing));
        // a step that is done is passed over
        Assert.Equal(SetupSteps.Bank, SetupPlan.Next(SetupSteps.Legal, marks, Nothing with { EbSaved = true, EbActive = true }));
        Assert.Equal(SetupSteps.End, SetupPlan.Next(SetupSteps.Import, marks, Nothing));
        Assert.Equal(SetupSteps.End, SetupPlan.Next(SetupSteps.End, marks, Nothing));
        Assert.Equal(SetupSteps.Hi, SetupPlan.Previous(SetupSteps.Hi, "eb"));
        Assert.Equal(SetupSteps.Way, SetupPlan.Previous(SetupSteps.Legal, "eb"));
        Assert.Equal(SetupSteps.Way, SetupPlan.Previous(SetupSteps.Fints, "fints"));   // the steps of the other way are not in between
    }

    [Fact]
    public void Resume_is_the_first_open_step_then_the_first_skipped_one_then_the_last_step()
    {
        var marks = Marks("eb", (SetupSteps.Hi, "confirmed"), (SetupSteps.Legal, "skipped"));
        Assert.Equal(SetupSteps.Eb, SetupPlan.Resume(marks, Nothing));
        var all = Nothing with { EbSaved = true, EbActive = true, BankConnected = true, ImportApplied = true };
        var late = Marks("eb", (SetupSteps.Hi, "confirmed"), (SetupSteps.Legal, "skipped"), (SetupSteps.Accounts, "confirmed"));
        Assert.Equal(SetupSteps.Legal, SetupPlan.Resume(late, all));
        Assert.Equal(SetupSteps.End, SetupPlan.Resume(late, all with { LegalDone = true }));
    }

    [Fact]
    public void The_count_leaves_out_the_last_step_and_finished_ignores_the_optional_import()
    {
        var facts = Nothing with { LegalDone = true, EbSaved = true, EbActive = true, BankConnected = true };
        var marks = Marks("eb", (SetupSteps.Hi, "confirmed"), (SetupSteps.Accounts, "confirmed"));
        Assert.Equal(7, SetupPlan.Counted("eb").Count);
        Assert.Equal(6, SetupPlan.DoneCount(marks, facts));          // everything but Ältere Buchungen
        Assert.True(SetupPlan.Finished(marks, facts));
        Assert.False(SetupPlan.Finished(marks, facts with { BankConnected = false }));
        Assert.False(SetupPlan.Finished(SetupMarks.None, Nothing));
    }

    [Theory]
    [InlineData("1a2b3c4d-1111-4222-8333-444455556666.pem", "1a2b3c4d-1111-4222-8333-444455556666")]
    [InlineData("1A2B3C4D-1111-4222-8333-444455556666.PEM", "1a2b3c4d-1111-4222-8333-444455556666")]
    [InlineData("C:\\Downloads\\1a2b3c4d-1111-4222-8333-444455556666.pem", "1a2b3c4d-1111-4222-8333-444455556666")]
    [InlineData("1a2b3c4d-1111-4222-8333-444455556666.txt", null)]
    [InlineData("1a2b3c4d-1111-4222-8333-444455556666 (1).pem", null)]
    [InlineData("key.pem", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void The_application_id_is_the_file_name_of_the_key(string? name, string? expected) => Assert.Equal(expected, SetupPlan.AppIdOfFile(name));
}
