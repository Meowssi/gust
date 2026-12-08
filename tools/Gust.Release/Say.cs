using System.Diagnostics;
using System.Text;

namespace Gust.Release;

/// <summary>A refusal: why, in one line. Nothing was published.</summary>
internal sealed class Refused(string why) : Exception(why);

/// <summary>Talking to the person at the keyboard, and running git, gh and dotnet.</summary>
internal static class Say
{
    public static int Refuse(string why)
    {
        Console.WriteLine(why + " Nothing was written or published.");
        return 1;
    }

    /// <summary>A passphrase is typed by a person: never read from a pipe, a file or an argument, and never shown.</summary>
    public static char[] Secret(string question)
    {
        if (Console.IsInputRedirected) throw new Refused("Run this yourself in a PowerShell window: the passphrase is typed by hand.");
        Console.Write(question);
        var typed = new List<char>();
        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter) break;
            if (key.Key == ConsoleKey.Backspace)
            {
                if (typed.Count > 0) typed.RemoveAt(typed.Count - 1);
            }
            else if (!char.IsControl(key.KeyChar)) typed.Add(key.KeyChar);
        }
        Console.WriteLine();
        return [.. typed];
    }

    /// <summary>Runs a command with its output on screen. A failure is a refusal.</summary>
    public static void Run(string folder, string file, params string[] args)
    {
        using var process = Process.Start(Command(folder, file, args)) ?? throw new Refused($"Could not start {file}.");
        process.WaitForExit();
        if (process.ExitCode != 0) throw new Refused($"{file} {string.Join(' ', args)} failed.");
    }

    /// <summary>Runs a command and returns what it printed, trimmed.</summary>
    public static string Read(string folder, string file, params string[] args)
    {
        var start = Command(folder, file, args);
        start.RedirectStandardOutput = true;
        start.StandardOutputEncoding = Encoding.UTF8;
        using var process = Process.Start(start) ?? throw new Refused($"Could not start {file}.");
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return process.ExitCode == 0 ? output.Trim() : throw new Refused($"{file} {string.Join(' ', args)} failed.");
    }

    private static ProcessStartInfo Command(string folder, string file, string[] args)
    {
        var start = new ProcessStartInfo(file) { WorkingDirectory = folder, UseShellExecute = false };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        return start;
    }
}
