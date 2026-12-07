using System.Text.Json.Nodes;
using Gust.Core.Install;

namespace Gust.Core.Tests.Install;

public sealed class InstallRulesTests
{
    private const string A = @"HID\VID_264A&PID_2260\7&AAA&0&0000";
    private const string B = @"HID\VID_264A&PID_2135\7&BBB&0&0000";

    [Fact]
    public void KeysToSave_NoFile_SavesEveryKey()
    {
        var state = InstallState.Parse(null);
        Assert.True(state.IsReadable);
        Assert.Equal([A, B], state.KeysToSave([A, B]));
    }

    [Fact]
    public void KeysToSave_SkipsKeyAlreadySaved()
    {
        var state = InstallState.Parse($$"""{ "controllers": { "{{Escape(A)}}": { "saved100": true } } }""");
        Assert.Equal([B], state.KeysToSave([A, B]));
        Assert.True(state.IsSaved(A));
        Assert.False(state.IsSaved(B));
    }

    [Fact]
    public void KeysToSave_MatchesSavedKeyIgnoringCase()
    {
        var state = InstallState.Parse($$"""{ "controllers": { "{{Escape(A.ToLowerInvariant())}}": { "saved100": true } } }""");
        Assert.Empty(state.KeysToSave([A]));
    }

    [Fact]
    public void KeysToSave_Saved100False_KeyIsSaved()
    {
        var state = InstallState.Parse($$"""{ "controllers": { "{{Escape(A)}}": { "saved100": false } } }""");
        Assert.Equal([A], state.KeysToSave([A]));
    }

    [Fact]
    public void KeysToSave_SameKeyTwice_SavedOnce()
    {
        var state = InstallState.Parse(null);
        Assert.Equal([A], state.KeysToSave([A, A.ToLowerInvariant()]));
    }

    [Fact]
    public void Parse_InvalidJson_Unreadable_SavesNothing()
    {
        var state = InstallState.Parse("{ \"controllers\": ");
        Assert.False(state.IsReadable);
        Assert.NotNull(state.Error);
        Assert.Empty(state.KeysToSave([A, B]));
    }

    [Fact]
    public void Parse_EmptyFile_Unreadable_SavesNothing()
    {
        var state = InstallState.Parse("");
        Assert.False(state.IsReadable);
        Assert.Empty(state.KeysToSave([A]));
    }

    [Fact]
    public void Parse_WrongShape_Unreadable_SavesNothing()
    {
        string[] wrong =
        [
            "[]",
            """{ "controllers": [] }""",
            $$"""{ "controllers": { "{{Escape(A)}}": true } }""",
            $$"""{ "controllers": { "{{Escape(A)}}": { "saved100": "yes" } } }""",
            $$"""{ "controllers": { "{{Escape(A)}}": { "saved100": null } } }""",
        ];
        foreach (var text in wrong)
        {
            var state = InstallState.Parse(text);
            Assert.False(state.IsReadable, text);
            Assert.Empty(state.KeysToSave([A, B]));
        }
    }

    [Fact]
    public void MarkSaved_RoundTrip_KeyNotSavedAgain_GuardFlagKept()
    {
        var state = InstallState.Parse("""{ "ttTaskDisabledByGust": true }""");
        state.MarkSaved(A);

        var again = InstallState.Parse(state.ToJson());
        Assert.True(again.IsReadable);
        Assert.Equal([B], again.KeysToSave([A, B]));
        Assert.True(again.TtTaskDisabledByGust);
        var root = (JsonObject)JsonNode.Parse(state.ToJson())!;
        Assert.True(root["controllers"]![A]!["saved100"]!.GetValue<bool>());
    }

    [Fact]
    public void MarkSaved_ExistingKeyOtherCase_UpdatesThatEntry()
    {
        var state = InstallState.Parse($$"""{ "controllers": { "{{Escape(A.ToLowerInvariant())}}": { "saved100": false } } }""");
        state.MarkSaved(A);
        var root = (JsonObject)JsonNode.Parse(state.ToJson())!;
        var controllers = (JsonObject)root["controllers"]!;
        Assert.Single(controllers);
        Assert.Empty(InstallState.Parse(state.ToJson()).KeysToSave([A]));
    }

    [Fact]
    public void MarkSaved_Unreadable_Throws()
    {
        var state = InstallState.Parse("not json");
        Assert.Throws<InvalidOperationException>(() => state.MarkSaved(A));
        Assert.Throws<InvalidOperationException>(() => state.ToJson());
    }

    [Fact]
    public void TtTaskDisabledByGust_ReadsGuardFlag_ClearRemovesIt()
    {
        Assert.False(InstallState.Parse(null).TtTaskDisabledByGust);
        Assert.False(InstallState.Parse("""{ "ttTaskDisabledByGust": false }""").TtTaskDisabledByGust);
        Assert.False(InstallState.Parse("garbage").TtTaskDisabledByGust);

        var state = InstallState.Parse($$"""{ "ttTaskDisabledByGust": true, "controllers": { "{{Escape(A)}}": { "saved100": true } } }""");
        Assert.True(state.TtTaskDisabledByGust);
        state.ClearTtTaskDisabled();
        var again = InstallState.Parse(state.ToJson());
        Assert.False(again.TtTaskDisabledByGust);
        Assert.True(again.IsSaved(A)); // the saves are kept
    }

    [Fact]
    public void TrayProcess_OnlyGustInUserSessionsOtherThanSelfAndParent()
    {
        const int self = 100, parent = 200;
        Assert.True(TrayProcessRule.IsTray("Gust", sessionId: 1, processId: 300, self, parent));
        Assert.True(TrayProcessRule.IsTray("gust", sessionId: 2, processId: 300, self, parentId: null));
        Assert.True(TrayProcessRule.IsTray("Gust-AI", sessionId: 1, processId: 300, self, parent));
        Assert.False(TrayProcessRule.IsTray("Gust", sessionId: 0, processId: 300, self, parent)); // the service
        Assert.False(TrayProcessRule.IsTray("Gust", sessionId: 1, processId: self, self, parent));
        Assert.False(TrayProcessRule.IsTray("Gust", sessionId: 1, processId: parent, self, parent));
        Assert.False(TrayProcessRule.IsTray("Gust.Probe", sessionId: 1, processId: 300, self, parent));
    }

    [Fact]
    public void MarkTtTaskDisabled_KeepsSaves_UnreadableRefuses()
    {
        var state = InstallState.Parse($$"""{ "controllers": { "{{Escape(A)}}": { "saved100": true } }, "other": 1 }""");
        state.MarkTtTaskDisabled();
        var again = InstallState.Parse(state.ToJson());
        Assert.True(again.TtTaskDisabledByGust);
        Assert.True(again.IsSaved(A));
        Assert.Equal(1, JsonNode.Parse(state.ToJson())!["other"]!.GetValue<int>());
        Assert.Throws<InvalidOperationException>(() => InstallState.Parse("{ not json").MarkTtTaskDisabled());
    }

    [Fact]
    public void Load_MissingFileOrFolder_ReadableAndEmpty()
    {
        var dir = NewTempDir();
        try
        {
            var missingFile = InstallState.Load(Path.Combine(dir, "install-state.json"));
            Assert.True(missingFile.IsReadable);
            Assert.Equal([A], missingFile.KeysToSave([A]));

            var missingFolder = InstallState.Load(Path.Combine(dir, "nope", "install-state.json"));
            Assert.True(missingFolder.IsReadable);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Load_FileThatCannotBeRead_Unreadable_SavesNothing()
    {
        var dir = NewTempDir();
        try
        {
            var path = Path.Combine(dir, "install-state.json");
            File.WriteAllText(path, "{}");
            using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None)) // locked: an IO error, not "missing"
            {
                var locked = InstallState.Load(path);
                Assert.False(locked.IsReadable);
                Assert.Empty(locked.KeysToSave([A]));
            }

            var aFolder = Path.Combine(dir, "folder.json");
            Directory.CreateDirectory(aFolder); // a folder where the file should be: access denied, not "missing"
            Assert.False(InstallState.Load(aFolder).IsReadable);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Save_WritesAtomically_LoadRoundTrips_UnreadableRefuses()
    {
        var dir = NewTempDir();
        try
        {
            var path = Path.Combine(dir, "install-state.json");
            File.WriteAllText(path, """{ "ttTaskDisabledByGust": true }""");
            var state = InstallState.Load(path);
            state.MarkSaved(A);
            state.Save(path);

            Assert.False(File.Exists(path + ".tmp"));
            var again = InstallState.Load(path);
            Assert.True(again.IsSaved(A));
            Assert.True(again.TtTaskDisabledByGust);

            Assert.Throws<InvalidOperationException>(() => InstallState.Parse("nope").Save(path));
            Assert.True(InstallState.Load(path).IsSaved(A)); // untouched
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void ThermaltakeApp_ProcessNames_AreTheThree()
    {
        Assert.Equal(["TTRGBPlus", "TTRGBPLUSGUI_V3", "Thermaltake Tool"], ThermaltakeApp.ProcessNames);
    }

    [Fact]
    public void RunValueNeedsRepair_OnlyUntilFirstInstallComplete_NeverWhenUnreadable()
    {
        var fresh = InstallState.Parse(null);
        Assert.False(fresh.FirstInstallComplete);
        Assert.True(fresh.RunValueNeedsRepair); // a first install that never finished

        var partial = InstallState.Parse($$"""{ "ttTaskDisabledByGust": true, "controllers": { "{{Escape(A)}}": { "saved100": true } } }""");
        Assert.True(partial.RunValueNeedsRepair);
        partial.MarkFirstInstallComplete();
        var done = InstallState.Parse(partial.ToJson());
        Assert.True(done.FirstInstallComplete);
        Assert.False(done.RunValueNeedsRepair); // the tray's "Start with Windows" decides from now on
        Assert.True(done.IsSaved(A));
        Assert.True(done.TtTaskDisabledByGust);
        done.ClearFirstInstallComplete(); // a reinstall after uninstall starts over
        var cleared = InstallState.Parse(done.ToJson());
        Assert.True(cleared.RunValueNeedsRepair);
        Assert.True(cleared.IsSaved(A)); // the saves survive the clear
        Assert.True(cleared.TtTaskDisabledByGust); // and so does the guard's mark (uninstall needs it)

        var unreadable = InstallState.Parse("{ broken");
        Assert.False(unreadable.RunValueNeedsRepair); // never touch the Run value on an unreadable file
        Assert.False(unreadable.FirstInstallComplete);
        Assert.Throws<InvalidOperationException>(() => unreadable.MarkFirstInstallComplete());
        Assert.Throws<InvalidOperationException>(() => unreadable.ClearFirstInstallComplete());
    }

    [Fact]
    public void Save_UsesUniqueTempName_TwoSavesInARowBothLand()
    {
        var dir = NewTempDir();
        try
        {
            var path = Path.Combine(dir, "install-state.json");
            Directory.CreateDirectory(path + ".tmp"); // the old fixed temp name is blocked: a fixed name would fail here

            var first = InstallState.Load(path);
            first.MarkTtTaskDisabled();
            first.Save(path);
            var second = InstallState.Load(path);
            second.MarkSaved(A);
            second.Save(path);

            var result = InstallState.Load(path);
            Assert.True(result.TtTaskDisabledByGust);
            Assert.True(result.IsSaved(A));
            Assert.Empty(Directory.GetFiles(dir, "*.tmp")); // no temp file left behind
        }
        finally { Directory.Delete(dir, true); }
    }

    private static string NewTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "gust-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static string Escape(string key) => key.Replace(@"\", @"\\", StringComparison.Ordinal);
}
