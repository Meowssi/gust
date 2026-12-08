using System.Net;
using System.Text;

namespace Gust.Update.Tests;

public sealed class UpdateSourceTests : IDisposable
{
    private static readonly Uri Asset = new("https://github.com/Meowssi/gust/releases/download/v2.0.0/a.zip");
    private readonly string _folder = Directory.CreateTempSubdirectory("gust-source-test-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_folder, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    [Fact]
    public async Task The_list_request_has_user_agent_Gust_no_query_and_nothing_else()
    {
        var web = new FakeWeb(_ => FakeWeb.Ok("[]"));
        using var source = new HttpUpdateSource(web);
        await source.ListAsync(CancellationToken.None);

        var request = Assert.Single(web.Requests);
        Assert.Equal("https://api.github.com/repos/Meowssi/gust/releases", request.RequestUri!.AbsoluteUri);
        Assert.Equal("", request.RequestUri.Query);
        var header = Assert.Single(request.Headers);
        Assert.Equal("User-Agent", header.Key);
        Assert.Equal("Gust", Assert.Single(header.Value));
        Assert.Equal(HttpMethod.Get, request.Method);
    }

    [Theory]
    [InlineData("https://objects.githubusercontent.com/file")]
    [InlineData("https://release-assets.githubusercontent.com/file?token=abc")]
    [InlineData("https://github.com/other/place")]
    public async Task A_redirect_inside_GitHub_is_followed(string to)
    {
        var web = new FakeWeb(r => r.RequestUri == Asset ? FakeWeb.Redirect(to) : FakeWeb.Ok("body"));
        using var source = new HttpUpdateSource(web);
        Assert.Equal("body", Encoding.UTF8.GetString(await source.GetAsync(Asset, 100, CancellationToken.None)));
        Assert.Equal(to, web.Requests[1].RequestUri!.AbsoluteUri);
        Assert.Equal("Gust", Assert.Single(Assert.Single(web.Requests[1].Headers).Value));
    }

    [Theory]
    [InlineData("http://objects.githubusercontent.com/file")]
    [InlineData("https://evilgithubusercontent.com/file")]
    [InlineData("https://github.com.example.net/file")]
    [InlineData("https://example.net/file")]
    [InlineData("https://user@github.com/file")]
    [InlineData("https://github.com:8443/file")]
    public async Task A_redirect_to_http_or_another_host_is_refused(string to)
    {
        var web = new FakeWeb(r => r.RequestUri == Asset ? FakeWeb.Redirect(to) : FakeWeb.Ok("stolen"));
        using var source = new HttpUpdateSource(web);
        await Assert.ThrowsAsync<HttpRequestException>(() => source.GetAsync(Asset, 100, CancellationToken.None));
        Assert.Single(web.Requests);
    }

    [Fact]
    public async Task More_than_five_redirects_is_refused()
    {
        var web = new FakeWeb(_ => FakeWeb.Redirect(Asset.AbsoluteUri));
        using var source = new HttpUpdateSource(web);
        await Assert.ThrowsAsync<HttpRequestException>(() => source.GetAsync(Asset, 100, CancellationToken.None));
        Assert.Equal(6, web.Requests.Count);
    }

    [Theory]
    [InlineData("https://example.net/a.zip")]
    [InlineData("http://github.com/a.zip")]
    [InlineData("file:///C:/Windows/win.ini")]
    public async Task An_address_outside_GitHub_is_never_asked(string address)
    {
        var web = new FakeWeb(_ => FakeWeb.Ok("x"));
        using var source = new HttpUpdateSource(web);
        await Assert.ThrowsAsync<HttpRequestException>(() => source.GetAsync(new Uri(address), 100, CancellationToken.None));
        Assert.Empty(web.Requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task A_refusal_from_the_server_throws(HttpStatusCode status)
    {
        using var source = new HttpUpdateSource(new FakeWeb(_ => new HttpResponseMessage(status)));
        await Assert.ThrowsAsync<HttpRequestException>(() => source.ListAsync(CancellationToken.None));
    }

    [Fact]
    public async Task A_body_over_the_limit_stops_reading_even_when_the_length_lies()
    {
        var endless = new Endless();
        var web = new FakeWeb(_ =>
        {
            var content = new StreamContent(endless);
            content.Headers.ContentLength = 10;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        });
        using var source = new HttpUpdateSource(web);
        await Assert.ThrowsAsync<InvalidDataException>(() => source.GetAsync(Asset, 100_000, CancellationToken.None));
        Assert.True(endless.Given < 400_000, $"read {endless.Given} bytes");
    }

    [Fact]
    public async Task A_declared_length_over_the_limit_is_refused_unread()
    {
        var endless = new Endless();
        var web = new FakeWeb(_ =>
        {
            var content = new StreamContent(endless);
            content.Headers.ContentLength = 101;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        });
        using var source = new HttpUpdateSource(web);
        await Assert.ThrowsAsync<InvalidDataException>(() => source.GetAsync(Asset, 100, CancellationToken.None));
        Assert.Equal(0, endless.Given);
    }

    [Fact]
    public async Task Saving_writes_the_body_and_reports_how_far_it_is()
    {
        var path = Path.Combine(_folder, "a.zip");
        var seen = new List<long>();
        using var source = new HttpUpdateSource(new FakeWeb(_ => FakeWeb.Ok(new byte[200_000])));
        await source.SaveAsync(Asset, path, 300_000, new Collect(seen), CancellationToken.None);
        Assert.Equal(200_000, new FileInfo(path).Length);
        Assert.Equal(200_000, seen[^1]);
    }

    [Fact]
    public async Task A_save_over_the_limit_leaves_no_file()
    {
        var path = Path.Combine(_folder, "a.zip");
        using var source = new HttpUpdateSource(new FakeWeb(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new Endless()) }));
        await Assert.ThrowsAsync<InvalidDataException>(() => source.SaveAsync(Asset, path, 1000, null, CancellationToken.None));
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task A_server_that_never_answers_times_out_as_a_request_error()
    {
        var web = new FakeWeb(async (_, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return new HttpResponseMessage();
        });
        using var source = new HttpUpdateSource(web, perRequest: TimeSpan.FromMilliseconds(50));
        await Assert.ThrowsAsync<HttpRequestException>(() => source.ListAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Cancelling_is_cancelling_not_an_error()
    {
        using var cancel = new CancellationTokenSource();
        var web = new FakeWeb(async (_, ct) =>
        {
            await cancel.CancelAsync();
            ct.ThrowIfCancellationRequested();
            return new HttpResponseMessage();
        });
        using var source = new HttpUpdateSource(web);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => source.ListAsync(cancel.Token));
    }

    private sealed class Collect(List<long> into) : IProgress<long>
    {
        public void Report(long value) => into.Add(value);
    }

    /// <summary>A body that never ends, counting what was taken.</summary>
    private sealed class Endless : Stream
    {
        public long Given { get; private set; }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            Given += count;
            return count;
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
