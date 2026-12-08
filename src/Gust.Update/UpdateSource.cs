namespace Gust.Update;

/// <summary>Where releases come from. Used by the tray alone, and only when the user clicks.</summary>
public interface IUpdateSource
{
    Task<byte[]> ListAsync(CancellationToken ct);

    /// <summary>A small file, whole. <see cref="InvalidDataException"/> when it is larger than <paramref name="maxBytes"/>.</summary>
    Task<byte[]> GetAsync(Uri uri, long maxBytes, CancellationToken ct);

    /// <summary>A large file, to disk; reports the bytes so far. Leaves no file when it fails.</summary>
    Task SaveAsync(Uri uri, string path, long maxBytes, IProgress<long>? progress, CancellationToken ct);
}

/// <summary>
/// GitHub over HTTPS (update design §6.4). The request carries <c>User-Agent: Gust</c> and nothing about the PC, the user or
/// the installed version; no cookies; Windows' own proxy. Redirects are followed by hand and only inside GitHub. Every
/// network failure, a server's refusal and a timeout come out as <see cref="HttpRequestException"/>.
/// </summary>
public sealed class HttpUpdateSource : IUpdateSource, IDisposable
{
    private static readonly Uri Releases = new("https://api.github.com/repos/Meowssi/gust/releases");
    private const int MaxRedirects = 5;

    private readonly HttpClient _client;
    private readonly TimeSpan _perRequest;
    private readonly TimeSpan _build;

    public HttpUpdateSource(HttpMessageHandler handler, TimeSpan? perRequest = null, TimeSpan? build = null)
    {
        _client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan }; // each call times itself
        _perRequest = perRequest ?? UpdateLimits.PerRequest;
        _build = build ?? UpdateLimits.BuildDownload;
    }

    /// <summary>The real thing.</summary>
    public static HttpUpdateSource Create() => new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        ActivityHeadersPropagator = null,
        ConnectTimeout = UpdateLimits.PerRequest,
    });

    public async Task<byte[]> ListAsync(CancellationToken ct)
    {
        using var body = new MemoryStream();
        await TransferAsync(Releases, body, UpdateLimits.ReleaseListBytes, null, _perRequest, ct).ConfigureAwait(false);
        return body.ToArray();
    }

    public async Task<byte[]> GetAsync(Uri uri, long maxBytes, CancellationToken ct)
    {
        Require(uri);
        using var body = new MemoryStream();
        await TransferAsync(uri, body, maxBytes, null, _perRequest, ct).ConfigureAwait(false);
        return body.ToArray();
    }

    public async Task SaveAsync(Uri uri, string path, long maxBytes, IProgress<long>? progress, CancellationToken ct)
    {
        Require(uri);
        var done = false;
        try
        {
            var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
            await using (file.ConfigureAwait(false))
                await TransferAsync(uri, file, maxBytes, progress, _build, ct).ConfigureAwait(false);
            done = true;
        }
        finally
        {
            if (!done && File.Exists(path)) File.Delete(path);
        }
    }

    public void Dispose() => _client.Dispose();

    private static bool IsGitHub(Uri uri) =>
        uri.IsAbsoluteUri && uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && uri.UserInfo.Length == 0
        && (uri.IdnHost.Equals("github.com", StringComparison.OrdinalIgnoreCase)
            || uri.IdnHost.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase));

    private static void Require(Uri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);
        if (!IsGitHub(uri)) throw new HttpRequestException($"{uri} is not a GitHub address");
    }

    private async Task TransferAsync(Uri uri, Stream into, long maxBytes, IProgress<long>? progress, TimeSpan limit, CancellationToken ct)
    {
        using var time = CancellationTokenSource.CreateLinkedTokenSource(ct);
        time.CancelAfter(limit);
        try
        {
            var address = uri;
            for (var redirects = 0; ; redirects++)
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, address);
                request.Headers.UserAgent.ParseAdd("Gust");
                using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, time.Token).ConfigureAwait(false);
                if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308)
                {
                    if (redirects == MaxRedirects || response.Headers.Location is not { } to) throw new HttpRequestException("too many redirects");
                    address = to.IsAbsoluteUri ? to : new Uri(address, to);
                    Require(address); // a hotel's sign-in page, or anything else outside GitHub
                    continue;
                }
                if (!response.IsSuccessStatusCode)
                    throw new HttpRequestException($"GitHub answered {(int)response.StatusCode}", null, response.StatusCode);
                if (response.Content.Headers.ContentLength > maxBytes) throw TooLarge(maxBytes);

                var body = await response.Content.ReadAsStreamAsync(time.Token).ConfigureAwait(false);
                await using (body.ConfigureAwait(false))
                {
                    var buffer = new byte[81920];
                    long total = 0;
                    int read;
                    while ((read = await body.ReadAsync(buffer, time.Token).ConfigureAwait(false)) > 0)
                    {
                        total += read; // counted as it arrives: the declared length may lie
                        if (total > maxBytes) throw TooLarge(maxBytes);
                        await into.WriteAsync(buffer.AsMemory(0, read), time.Token).ConfigureAwait(false);
                        progress?.Report(total);
                    }
                }
                return;
            }
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new HttpRequestException("GitHub did not answer in time", ex);
        }
    }

    private static InvalidDataException TooLarge(long maxBytes) => new($"more than {maxBytes} bytes");
}

#if DEBUG
/// <summary>Debug builds only: a folder holding a test package stands in for GitHub, so an update can be tried with nothing published.</summary>
public sealed class FolderUpdateSource(string folder) : IUpdateSource
{
    public Task<byte[]> ListAsync(CancellationToken ct)
    {
        var manifest = UpdateManifest.Parse(File.ReadAllBytes(Path.Combine(folder, UpdateManifest.FileName)), out var error)
            ?? throw new FormatException(error);
        var release = new
        {
            tag_name = "v" + manifest.Version,
            assets = Directory.GetFiles(folder)
                .Select(f => new { name = Path.GetFileName(f), browser_download_url = new Uri(Path.GetFullPath(f)).AbsoluteUri })
                .ToArray(),
        };
        return Task.FromResult(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new[] { release }));
    }

    public Task<byte[]> GetAsync(Uri uri, long maxBytes, CancellationToken ct) => Task.FromResult(Read(uri, maxBytes));

    public Task SaveAsync(Uri uri, string path, long maxBytes, IProgress<long>? progress, CancellationToken ct)
    {
        var bytes = Read(uri, maxBytes);
        File.WriteAllBytes(path, bytes);
        progress?.Report(bytes.Length);
        return Task.CompletedTask;
    }

    private static byte[] Read(Uri uri, long maxBytes) =>
        new FileInfo(uri.LocalPath).Length <= maxBytes ? File.ReadAllBytes(uri.LocalPath) : throw new InvalidDataException("too large");
}
#endif
