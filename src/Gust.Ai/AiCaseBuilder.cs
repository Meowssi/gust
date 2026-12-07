using Gust.Core.Cases;

namespace Gust.Ai;

/// <summary>One question to the model. The tests fake this; <see cref="ClaudeCaseClient"/> is the real one.</summary>
public interface ICaseModelClient
{
    /// <summary>
    /// The reply's text. Throws <see cref="CaseModelException"/> with words safe to show (never holding the key), or
    /// <see cref="OperationCanceledException"/> when <paramref name="cancel"/> is cancelled.
    /// </summary>
    Task<string> AskAsync(string system, string user, CancellationToken cancel);
}

/// <summary>The call failed. <see cref="Exception.Message"/> is for the window; <see cref="LogText"/> is for the log.</summary>
public sealed class CaseModelException(string message, string logText) : Exception(message)
{
    public string LogText { get; } = logText;
}

/// <summary>A built model with what Gust changed in it, or why there is none.</summary>
public sealed record AiCaseResult(CaseDesign? Design, IReadOnlyList<string> Notes, string? Error, string? LogText = null);

/// <summary>Parts list in, checked case model out. The only thing sent is the cleaned list and the fixed instructions.</summary>
public static class AiCaseBuilder
{
    public static async Task<AiCaseResult> BuildAsync(ICaseModelClient client, string? pasted, CancellationToken cancel)
    {
        ArgumentNullException.ThrowIfNull(client);
        if (AiParts.Prepare(pasted, out var list) is { } bad) return new(null, [], bad);
        string reply;
        try
        {
            reply = await client.AskAsync(CasePrompt.System, UserMessage(list), cancel).ConfigureAwait(false);
        }
        catch (CaseModelException ex)
        {
            return new(null, [], ex.Message, ex.LogText);
        }
        var design = CaseDesignRules.Parse(reply, out var notes, out var why);
        return design is null
            ? new(null, [], $"Claude's answer could not be used: {why}. Press the button to try again.", "reply refused: " + why)
            : new(design, notes, null);
    }

    internal static string UserMessage(string list) =>
        "<parts_list>\n" + list.Replace("</parts_list>", "", StringComparison.OrdinalIgnoreCase) + "\n</parts_list>";
}
