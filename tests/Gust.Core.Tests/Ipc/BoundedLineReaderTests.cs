using System.Text;
using Gust.Core.Ipc;

namespace Gust.Core.Tests.Ipc;

public class BoundedLineReaderTests
{
    /// <summary>Hands out at most <c>chunk</c> bytes per read, so lines span reads.</summary>
    private sealed class TrickleStream(byte[] data, int chunk) : Stream
    {
        private int _pos;
        public int BytesRead => _pos;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => data.Length;
        public override long Position { get => _pos; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count)
        {
            var n = Math.Min(Math.Min(chunk, count), data.Length - _pos);
            Array.Copy(data, _pos, buffer, offset, n);
            _pos += n;
            return n;
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact]
    public async Task LineReader_SplitsLinesAcrossReads_DropsCarriageReturn_NullAtEnd()
    {
        var stream = new TrickleStream(Encoding.UTF8.GetBytes("ab\r\ncdé\n\nlast-without-newline"), 3);
        var reader = new BoundedLineReader(stream, 100);
        Assert.Equal("ab", await reader.ReadLineAsync(CancellationToken.None));
        Assert.Equal("cdé", await reader.ReadLineAsync(CancellationToken.None));
        Assert.Equal("", await reader.ReadLineAsync(CancellationToken.None));
        Assert.Null(await reader.ReadLineAsync(CancellationToken.None)); // the pipe closed mid-line: the partial line is dropped
    }

    [Fact]
    public async Task LineReader_LineOverLimit_Throws_BeforeReadingItAll()
    {
        var exact = new BoundedLineReader(new TrickleStream(Encoding.UTF8.GetBytes("0123456789\r\n"), 4), 10);
        Assert.Equal("0123456789", await exact.ReadLineAsync(CancellationToken.None));

        var huge = new byte[1_000_000];
        Array.Fill(huge, (byte)'x');
        var stream = new TrickleStream(huge, 4096);
        var reader = new BoundedLineReader(stream, 10);
        await Assert.ThrowsAsync<LineTooLongException>(() => reader.ReadLineAsync(CancellationToken.None));
        Assert.True(stream.BytesRead <= 4096 * 2, $"read {stream.BytesRead} bytes before refusing");
    }
}
