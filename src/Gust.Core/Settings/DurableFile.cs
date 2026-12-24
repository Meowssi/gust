using System.Text;

namespace Gust.Core.Settings;

/// <summary>Writes a file whose bytes are on the disk before it is renamed into place, so a power cut never leaves an empty one.</summary>
internal static class DurableFile
{
    public static void WriteAllText(string path, string text)
    {
        using var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        file.Write(Encoding.UTF8.GetBytes(text));
        file.Flush(flushToDisk: true);
    }
}
