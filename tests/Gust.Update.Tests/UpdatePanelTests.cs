namespace Gust.Update.Tests;

public class UpdatePanelTests
{
    private static AppVersion V(string text) => AppVersion.Parse(text)!;

    private static CheckResult Found(string notes = "What changed.") => new(CheckOutcome.Available,
        new UpdateManifest(V("2.0.0-beta.7"), notes, []));

    private static UpdateResult Result(string state, string from = "2.0.0-beta.6", string to = "2.0.0-beta.7", string id = "a") =>
        new(id, state, from, to, null);

    [Theory]
    [InlineData(ApplyExit.OtherAccount, "Sign in as an administrator to update.")]
    [InlineData(ApplyExit.Refused, "That download did not pass the check. Nothing was changed. See the log.")]
    [InlineData(ApplyExit.Busy, "An update is already running.")]
    [InlineData(ApplyExit.Failed, "The update could not start. Nothing was changed. See the log.")]
    [InlineData((ApplyExit)42, "The update could not start. Nothing was changed. See the log.")]
    public void Each_way_of_not_starting_has_its_line(ApplyExit exit, string line) => Assert.Equal(line, UpdateText.ForExit(exit));

    [Fact]
    public void Handed_over_says_nothing_of_its_own() => Assert.Null(UpdateText.ForExit(ApplyExit.HandedOver));

    [Theory]
    [InlineData(CheckOutcome.UpToDate, "You have the newest version.")]
    [InlineData(CheckOutcome.Unreachable, "Could not reach GitHub. Try again later.")]
    [InlineData(CheckOutcome.NotSigned, "That release is not signed by Gust. Nothing was changed.")]
    [InlineData(CheckOutcome.Unusable, "The newest release cannot be used by this version. Nothing was changed.")]
    [InlineData(CheckOutcome.NoKeys, "This build cannot check for updates.")]
    public void A_check_that_found_nothing_to_take_says_why_and_offers_no_update(CheckOutcome outcome, string line)
    {
        var view = PanelView.After(new CheckResult(outcome), UpdateStanding.Ready);
        Assert.Equal(line, view.Line);
        Assert.True(view.CanCheck);
        Assert.False(view.UpdateNow || view.Continue || view.Cancel);
        Assert.Null(view.Notes);
    }

    [Fact]
    public void An_available_release_shows_its_number_notes_and_Update_now()
    {
        var view = PanelView.After(Found(), UpdateStanding.Ready);
        Assert.Equal("2.0.0-beta.7 is available", view.Line);
        Assert.Equal("What changed.", view.Notes);
        Assert.True(view.UpdateNow && view.CanCheck);
    }

    [Theory]
    [InlineData(UpdateStanding.NotInstalled, "2.0.0-beta.7 is available. To use Update now, install Gust once: run this file with --install.")]
    [InlineData(UpdateStanding.StaleTray, "2.0.0-beta.7 is available. Quit Gust and start it again before updating.")]
    public void A_copy_that_cannot_update_itself_gets_no_button(UpdateStanding standing, string line)
    {
        var view = PanelView.After(Found(), standing);
        Assert.Equal(line, view.Line);
        Assert.False(view.UpdateNow);
    }

    [Fact]
    public void Asking_first_explains_and_offers_Continue_or_Cancel()
    {
        var view = PanelView.Ask(Found());
        Assert.Equal("Windows will ask permission. Gust closes for a few seconds and fans run at full speed meanwhile.", view.Line);
        Assert.Equal("What changed.", view.Notes);
        Assert.True(view.Continue && view.Cancel);
        Assert.False(view.CanCheck || view.UpdateNow);
    }

    [Fact]
    public void A_download_shows_how_far_and_can_be_cancelled()
    {
        var view = PanelView.Downloading(42);
        Assert.Equal("Downloading... 42%", view.Line);
        Assert.True(view.Cancel);
        Assert.False(view.CanCheck || view.UpdateNow || view.Continue);
    }

    [Fact]
    public void While_checking_or_updating_nothing_can_be_pressed()
    {
        foreach (var view in new[] { PanelView.Checking, PanelView.Applying })
            Assert.False(view.CanCheck || view.UpdateNow || view.Continue || view.Cancel);
        Assert.Equal("Checking...", PanelView.Checking.Line);
        Assert.Equal("Updating. Gust closes and comes back by itself.", PanelView.Applying.Line);
    }

    [Fact]
    public void A_good_update_is_announced_once()
    {
        Assert.Equal("Updated to 2.0.0-beta.7", ResultNotice.For(Result(UpdateResult.Ok), null, "2.0.0-beta.7"));
        Assert.Null(ResultNotice.For(Result(UpdateResult.Ok), "a", "2.0.0-beta.7"));
    }

    [Fact]
    public void A_failed_update_names_the_version_really_installed()
    {
        Assert.Equal("The update failed; you are still on 2.0.0-beta.6. See the log.",
            ResultNotice.For(Result(UpdateResult.Failed), null, "2.0.0-beta.6"));
        // a rollback that gave up leaves the new version there
        Assert.Equal("The update to 2.0.0-beta.7 did not finish cleanly. 2.0.0-beta.7 is installed. See the log.",
            ResultNotice.For(Result(UpdateResult.Failed), null, "2.0.0-beta.7"));
        Assert.Equal("The update failed; you are still on 2.0.0-beta.6. See the log.",
            ResultNotice.For(Result(UpdateResult.Failed, to: ""), null, "2.0.0-beta.6"));
    }

    [Fact]
    public void Nothing_is_said_while_running_without_a_file_or_about_another_install()
    {
        Assert.Null(ResultNotice.For(Result(UpdateResult.Running), null, "2.0.0-beta.6"));
        Assert.Null(ResultNotice.For(null, null, "2.0.0-beta.6"));
        // an old result, from before a manual install of something else
        Assert.Null(ResultNotice.For(Result(UpdateResult.Ok), null, "2.0.0-beta.9"));
        Assert.Null(ResultNotice.For(Result(UpdateResult.Failed), null, "2.0.0-beta.9"));
    }

    [Fact]
    public void A_window_opened_while_an_update_runs_is_told_how_it_ended()
    {
        var state = new ApplyingState();
        List<PanelView> first = [], second = [];
        Assert.Equal(PanelView.Idle, state.Watch(first.Add));
        state.Began();
        state.Leave(first.Add);
        Assert.Equal(PanelView.Applying, state.Watch(second.Add));

        state.Ended(PanelView.Said(UpdateText.Refused));

        Assert.False(state.Applying);
        Assert.Equal([PanelView.Said(UpdateText.Refused)], second);
        Assert.Empty(first);
    }

    [Fact]
    public void A_window_that_closed_is_let_go_but_closing_an_older_one_does_not_drop_the_newer()
    {
        var state = new ApplyingState();
        List<PanelView> older = [], newer = [];
        state.Watch(older.Add);
        state.Watch(newer.Add);
        state.Leave(older.Add);
        state.Began();
        state.Ended(PanelView.Idle);
        Assert.Single(newer);

        state.Leave(newer.Add);
        state.Began();
        state.Ended(PanelView.Idle);
        Assert.Single(newer);
        Assert.Empty(older);
    }

    [Fact]
    public void The_tray_keeps_looking_while_an_update_runs_or_is_awaited()
    {
        Assert.True(ResultNotice.KeepLooking(Result(UpdateResult.Running), null, awaiting: false));
        Assert.False(ResultNotice.KeepLooking(Result(UpdateResult.Ok), null, awaiting: false));
        Assert.False(ResultNotice.KeepLooking(null, null, awaiting: false));
        // just handed over: the supervisor may not have written yet, or the file still holds the last one
        Assert.True(ResultNotice.KeepLooking(null, null, awaiting: true));
        Assert.True(ResultNotice.KeepLooking(Result(UpdateResult.Ok), "a", awaiting: true));
        Assert.False(ResultNotice.KeepLooking(Result(UpdateResult.Failed, id: "b"), "a", awaiting: true));
    }
}
