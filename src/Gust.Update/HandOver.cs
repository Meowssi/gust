namespace Gust.Update;

/// <summary>Whether <c>--apply-update</c> may say the update is under way.</summary>
public static class HandOver
{
    /// <summary>A supervisor still running will go on to update, however slow: saying "failed, nothing changed" then would be false.</summary>
    public static ApplyExit Judge(bool markerWritten, bool supervisorRunning) =>
        markerWritten || supervisorRunning ? ApplyExit.HandedOver : ApplyExit.Failed;
}
