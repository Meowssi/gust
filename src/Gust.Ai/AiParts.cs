using System.Text;
using System.Text.RegularExpressions;
using Gust.Core.Cases;

namespace Gust.Ai;

/// <summary>The pasted parts list as it is sent: web links removed, plain text only (AI case spec).</summary>
public static class AiParts
{
    public const int MaxChars = 8000, MaxPasted = 40_000;

    private static readonly Regex MarkdownLink = new(@"\[([^\]\r\n]*)\]\([^)\r\n]*\)", RegexOptions.Compiled);
    private static readonly Regex Url = new(@"(?:\b[a-z][a-z0-9+.-]*://|\bwww\.|\b(?:[a-z0-9-]+\.)*pcpartpicker\.com/)[^\s)\]|>]*",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>Null and the text to send in <paramref name="text"/>, or why this paste cannot be used.</summary>
    public static string? Prepare(string? pasted, out string text)
    {
        text = "";
        var raw = pasted?.Trim() ?? "";
        if (raw.Length == 0) return "Paste your PCPartPicker list first.";
        if (raw.Length > MaxPasted) return "That is too long to be a parts list.";
        if (!raw.Contains('\n') && Url.Match(raw) is { Success: true, Index: 0 } link && link.Length == raw.Length)
            return "That is a link. Gust cannot open links: on PCPartPicker, copy the list's text and paste that here.";

        var sb = new StringBuilder();
        foreach (var line in raw.Split('\n'))
        {
            var clean = new string([.. line.Where(c => !char.IsControl(c) || c == '\t')]);
            clean = Url.Replace(MarkdownLink.Replace(clean, "$1"), "").Trim();
            // What is left of "PCPartPicker Part List: <link>" says nothing.
            if (clean.Length == 0 || clean.TrimEnd(':').EndsWith("Part List", StringComparison.OrdinalIgnoreCase)) continue;
            sb.Append(clean).Append('\n');
        }
        var result = sb.ToString().TrimEnd('\n');
        if (result.Length > MaxChars) return $"That is too long for a parts list (over {MaxChars:N0} characters).";
        if (PartListParser.Parse(result).Case is null)
            return "Gust could not find a \"Case\" line. Paste the list's text from PCPartPicker, with the case in it (for example \"Case: Lian Li O11 Vision\").";
        text = result;
        return null;
    }
}
