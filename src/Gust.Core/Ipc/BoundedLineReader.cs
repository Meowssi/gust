using System.Text;

namespace Gust.Core.Ipc;

/// <summary>A line longer than the reader's limit: the caller disconnects instead of buffering more.</summary>
public sealed class LineTooLongException(string message) : Exception(message);

/// <summary>
/// Reads "\n"-terminated UTF-8 lines from a stream (a trailing "\r" is dropped). A line longer than
/// <paramref name="maxLineBytes"/> throws <see cref="LineTooLongException"/> as soon as it is known to be
/// too long, so nothing is ever buffered without limit. The tray's pipe client reads the service with it.
/// Not thread-safe: one reader per stream.
/// </summary>
public sealed class BoundedLineReader(Stream stream, int maxLineBytes)
{
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);
    private readonly byte[] _buffer = new byte[4096];
    private readonly MemoryStream _line = new();
    private int _start;
    private int _end;

    /// <summary>The next line, or null when the other end closed the stream (a partial last line is dropped).</summary>
    public async Task<string?> ReadLineAsync(CancellationToken ct)
    {
        while (true)
        {
            var newline = Array.IndexOf(_buffer, (byte)'\n', _start, _end - _start);
            var take = (newline < 0 ? _end : newline) - _start;
            if (_line.Length + take > maxLineBytes + 1) // + 1: room for a "\r" that is dropped
                throw new LineTooLongException($"a line over {maxLineBytes} bytes");
            _line.Write(_buffer, _start, take);
            if (newline >= 0)
            {
                _start = newline + 1;
                var bytes = _line.GetBuffer().AsSpan(0, (int)_line.Length);
                if (bytes.Length > 0 && bytes[^1] == (byte)'\r') bytes = bytes[..^1];
                if (bytes.Length > maxLineBytes) throw new LineTooLongException($"a line over {maxLineBytes} bytes");
                var text = Utf8.GetString(bytes);
                _line.SetLength(0);
                return text;
            }
            _start = 0;
            _end = await stream.ReadAsync(_buffer, ct).ConfigureAwait(false);
            if (_end == 0) return null;
        }
    }
}
