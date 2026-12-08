namespace Gust.Update;

/// <summary>
/// Replaces a file so that it is always whole: the new bytes are written beside it, flushed to disk, then renamed over it.
/// A power cut leaves the old file or the new one, never half of either.
/// </summary>
public static class SafeCopy
{
    /// <param name="attempts">Tries, because a just-stopped process or a virus scanner can hold a file for a moment.</param>
    /// <param name="wait">Called between tries (default: one second).</param>
    public static void Replace(string source, string destination, int attempts = 5, Action? wait = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(source);
        ArgumentException.ThrowIfNullOrEmpty(destination);
        if (!File.Exists(source)) throw new FileNotFoundException($"{source} does not exist; nothing was replaced.", source);
        wait ??= () => Thread.Sleep(TimeSpan.FromSeconds(1));
        var temporary = destination + ".new";
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(destination))!);
                using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var output = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    input.CopyTo(output);
                    output.Flush(flushToDisk: true);
                }
                File.Move(temporary, destination, overwrite: true);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                try { if (File.Exists(temporary)) File.Delete(temporary); }
                catch (Exception inner) when (inner is IOException or UnauthorizedAccessException) { }
                if (attempt >= attempts) throw;
                wait();
            }
        }
    }
}
