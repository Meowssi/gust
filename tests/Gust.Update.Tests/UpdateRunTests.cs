namespace Gust.Update.Tests;

public class UpdateRunTests
{
    private static readonly UpdateMarker Marker = new("id1", "2.0.0-beta.4", "2.0.0-beta.5", SupervisorPid: 42, SettingsExisted: true, WantTray: true);

    private readonly FakeHost _host = new();

    private UpdateResult Apply() => UpdateRun.Apply(_host, Marker);

    private int At(string call) => _host.Calls.IndexOf(call);

    [Fact]
    public void A_healthy_update_reports_ok_and_cleans_up()
    {
        var result = Apply();

        Assert.Equal(UpdateResult.Ok, result.State);
        Assert.Null(result.Reason);
        Assert.Equal(["Report:running", "KeepPrevious", "WriteMarker", "RegisterFinisher", "RunInstall", "CheckHealth:2.0.0-beta.5:tray:30",
            "Report:ok", "Cleanup"], _host.Calls);
    }

    [Theory]
    [InlineData("exit")]
    [InlineData("throws")]
    [InlineData("unhealthy")]
    public void A_failed_or_unhealthy_install_rolls_back(string how)
    {
        if (how == "exit") _host.InstallExit = 1;
        if (how == "throws") _host.Throwing.Add("RunInstall");
        if (how == "unhealthy") _host.Health = "the service restarted";

        var result = Apply();

        Assert.Equal(UpdateResult.Failed, result.State);
        Assert.NotNull(result.Reason);
        if (how == "unhealthy") Assert.Contains("the service restarted", result.Reason);
        Assert.Equal(["CloseTrays", "WriteMarker:rollingBack", "RestorePreviousExe", "StopService:45", "RestoreSettings", "StartService", "StartTray",
            "Report:failed", "Cleanup"], _host.Calls.SkipWhile(c => c != "CloseTrays"));
    }

    [Theory]
    [InlineData("KeepPrevious")]
    [InlineData("WriteMarker")]
    [InlineData("RegisterFinisher")]
    public void Failing_before_the_install_runs_nothing_and_stops_nothing(string member)
    {
        _host.Throwing.Add(member);

        var result = Apply();

        Assert.Equal(UpdateResult.Failed, result.State);
        Assert.DoesNotContain("RunInstall", _host.Calls);
        Assert.DoesNotContain(_host.Calls, c => c.StartsWith("StopService", StringComparison.Ordinal));
        Assert.Contains("Cleanup", _host.Calls);
    }

    [Theory]
    [InlineData("CloseTrays")]
    [InlineData("WriteMarker:rollingBack")]
    [InlineData("RestorePreviousExe")]
    [InlineData("StopService")]
    [InlineData("RestoreSettings")]
    [InlineData("KillService")]
    [InlineData("StartTray")]
    [InlineData("Report")]
    [InlineData("Cleanup")]
    public void A_throw_in_any_step_still_ends_with_the_service_started(string member)
    {
        _host.InstallExit = 1;
        _host.Stops = member != "KillService";
        _host.Throwing.Add(member);

        var error = Record.Exception(() => Apply());

        Assert.Null(error);
        Assert.Contains("StartService", _host.Calls);
    }

    [Fact]
    public void The_old_exe_is_back_before_the_service_is_stopped()
    {
        _host.InstallExit = 1;
        Apply();
        Assert.True(At("RestorePreviousExe") < At("StopService:45"));
    }

    [Fact]
    public void A_service_that_will_not_stop_has_its_settings_restored_before_it_is_killed()
    {
        _host.InstallExit = 1;
        _host.Stops = false;
        Apply();
        Assert.True(At("RestoreSettings") < At("KillService"));
        Assert.True(At("KillService") < At("StartService"));
    }

    [Fact]
    public void A_service_that_will_not_start_is_tried_three_times_and_keeps_the_finisher()
    {
        _host.InstallExit = 1;
        _host.Starts = false;

        var result = Apply();

        Assert.Equal(3, _host.Calls.Count(c => c == "StartService"));
        Assert.Contains("could not be restarted", result.Reason);
        Assert.DoesNotContain("Cleanup", _host.Calls);
    }

    [Fact]
    public void An_old_exe_that_cannot_be_put_back_keeps_the_finisher()
    {
        _host.InstallExit = 1;
        _host.Throwing.Add("RestorePreviousExe");
        Apply();
        Assert.DoesNotContain("Cleanup", _host.Calls);
    }

    [Fact]
    public void Finishing_with_the_old_exe_in_place_swaps_nothing()
    {
        _host.Installed = AppVersion.Parse("2.0.0-beta.4");

        var result = UpdateRun.Finish(_host, Marker);

        Assert.Equal(UpdateResult.Failed, result.State);
        Assert.Equal(["InstalledVersion", "StartService", "Report:failed", "Cleanup"], _host.Calls);
    }

    [Fact]
    public void Finishing_with_a_healthy_new_exe_reports_ok_with_a_longer_wait_and_no_tray()
    {
        _host.Installed = AppVersion.Parse("2.0.0-beta.5");

        var result = UpdateRun.Finish(_host, Marker);

        Assert.Equal(UpdateResult.Ok, result.State);
        Assert.Equal(["InstalledVersion", "CheckHealth:2.0.0-beta.5:no tray:120", "Report:ok", "Cleanup"], _host.Calls);
    }

    [Theory]
    [InlineData("unhealthy")]
    [InlineData("unreadable")]
    [InlineData("other")]
    public void Finishing_anything_else_rolls_back(string how)
    {
        _host.Installed = AppVersion.Parse(how == "other" ? "1.0.0" : "2.0.0-beta.5");
        if (how == "unhealthy") _host.Health = "no answer";
        if (how == "unreadable") _host.Throwing.Add("InstalledVersion");

        var result = UpdateRun.Finish(_host, Marker);

        Assert.Equal(UpdateResult.Failed, result.State);
        Assert.Contains("RestorePreviousExe", _host.Calls);
        Assert.Contains("StartService", _host.Calls);
    }

    /// <summary>A power cut halfway through a rollback must not leave new settings under the old exe.</summary>
    [Fact]
    public void Finishing_an_interrupted_rollback_rolls_back_again_even_with_the_old_exe_in_place()
    {
        _host.Installed = AppVersion.Parse("2.0.0-beta.4");

        UpdateRun.Finish(_host, Marker with { RollingBack = true });

        Assert.Contains("RestoreSettings", _host.Calls);
        Assert.Contains("StartService", _host.Calls);
    }

    private sealed class FakeHost : IUpdateHost
    {
        public List<string> Calls { get; } = [];
        public HashSet<string> Throwing { get; } = [];
        public int InstallExit { get; set; }
        public string? Health { get; set; }
        public bool Stops { get; set; } = true;
        public bool Starts { get; set; } = true;
        public AppVersion? Installed { get; set; }

        private void Call(string name, string? detail = null)
        {
            var call = detail is null ? name : $"{name}:{detail}";
            Calls.Add(call);
            if (Throwing.Contains(name) || Throwing.Contains(call)) throw new IOException(call + " failed");
        }

        public void KeepPrevious(UpdateMarker marker) => Call("KeepPrevious");
        public void WriteMarker(UpdateMarker marker) => Call("WriteMarker", marker.RollingBack ? "rollingBack" : null);
        public void RegisterFinisher() => Call("RegisterFinisher");
        public int RunInstall() { Call("RunInstall"); return InstallExit; }
        public string? CheckHealth(AppVersion expected, bool tray, TimeSpan firstWithin)
        {
            Call("CheckHealth", $"{expected}:{(tray ? "tray" : "no tray")}:{firstWithin.TotalSeconds:0}");
            return Health;
        }
        public void CloseTrays() => Call("CloseTrays");
        public void RestorePreviousExe() => Call("RestorePreviousExe");
        public bool StopService(TimeSpan wait) { Call("StopService", $"{wait.TotalSeconds:0}"); return Stops; }
        public void KillService() => Call("KillService");
        public void RestoreSettings(UpdateMarker marker) => Call("RestoreSettings");
        public bool StartService() { Call("StartService"); return Starts; }
        public void StartTray() => Call("StartTray");
        public AppVersion? InstalledVersion() { Call("InstalledVersion"); return Installed; }
        public void Report(UpdateResult result) => Call("Report", result.State);
        public void Cleanup() => Call("Cleanup");
    }
}
