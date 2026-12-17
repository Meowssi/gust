using Gust.Core.Install;

namespace Gust.Core.Tests.Install;

public sealed class ShellShortcutTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "gust-shortcut-" + Guid.NewGuid().ToString("N"));

    public ShellShortcutTests() => Directory.CreateDirectory(_folder);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void StartMenuPath_is_Gust_lnk_directly_in_the_programs_folder()
    {
        Assert.Equal(@"C:\ProgramData\Microsoft\Windows\Start Menu\Programs\Gust.lnk",
            ShellShortcut.StartMenuPath(@"C:\ProgramData\Microsoft\Windows\Start Menu\Programs"));
    }

    [Fact]
    public void Write_makes_a_shortcut_that_points_at_the_target()
    {
        var target = Path.Combine(_folder, "Gust.exe");
        File.WriteAllBytes(target, []);
        var lnk = Path.Combine(_folder, ShellShortcut.StartMenuFileName);

        ShellShortcut.Write(lnk, target, _folder, "test");

        Assert.True(File.Exists(lnk));
        Assert.Equal(target, ShellShortcut.ReadTarget(lnk), ignoreCase: true);
    }

    [Fact]
    public void Write_over_an_existing_shortcut_points_it_at_the_new_target()
    {
        var oldTarget = Path.Combine(_folder, "Old.exe");
        var newTarget = Path.Combine(_folder, "Gust.exe");
        File.WriteAllBytes(oldTarget, []);
        File.WriteAllBytes(newTarget, []);
        var lnk = Path.Combine(_folder, ShellShortcut.StartMenuFileName);

        ShellShortcut.Write(lnk, oldTarget, _folder, "test");
        ShellShortcut.Write(lnk, newTarget, _folder, "test");

        Assert.Equal(newTarget, ShellShortcut.ReadTarget(lnk), ignoreCase: true);
    }
}
