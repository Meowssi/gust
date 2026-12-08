using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Gust.Update.Tests;

/// <summary>A web that answers from a function and remembers what it was asked.</summary>
internal sealed class FakeWeb(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> answer) : HttpMessageHandler
{
    public FakeWeb(Func<HttpRequestMessage, HttpResponseMessage> answer) : this((request, _) => Task.FromResult(answer(request))) { }

    public List<HttpRequestMessage> Requests { get; } = [];

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Add(request);
        return answer(request, cancellationToken);
    }

    public static HttpResponseMessage Ok(byte[] body) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(body) };

    public static HttpResponseMessage Ok(string body) => Ok(Encoding.UTF8.GetBytes(body));

    public static HttpResponseMessage Redirect(string to)
    {
        var response = new HttpResponseMessage(HttpStatusCode.Found);
        response.Headers.Location = new Uri(to, UriKind.RelativeOrAbsolute);
        return response;
    }
}

/// <summary>A release on a made-up GitHub: the real package files in a temp folder, served by name.</summary>
internal sealed class FakeRelease : IUpdateSource, IDisposable
{
    private const string Download = "https://github.com/Meowssi/gust/releases/download/";

    public FakeRelease(string version = "2.0.0-beta.6", string flavor = Flavors.Standard)
    {
        Version = AppVersion.Parse(version)!;
        Flavor = flavor;
        Root = Directory.CreateTempSubdirectory("gust-check-test-").FullName;
        Files = Path.Combine(Root, "release");
        var exe = Path.Combine(Root, "built.exe");
        File.WriteAllBytes(exe, Encoding.UTF8.GetBytes("the new exe"));
        PackageWriter.Write(Files, Version, "What changed.", [(flavor, exe)], [], Key);
    }

    public AppVersion Version { get; }
    public string Flavor { get; }
    public string Root { get; }
    public string Files { get; }
    public ECDsa Key { get; } = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    public IReadOnlyList<string> Keys => [Convert.ToBase64String(Key.ExportSubjectPublicKeyInfo())];
    public string Zip => Flavors.ZipName(Flavor, Version);
    public byte[]? ListOverride { get; set; }
    public int Requests { get; private set; }
    public Action<string>? BeforeSave { get; set; }

    public string[] AssetNames => Directory.GetFiles(Files).Select(f => Path.GetFileName(f)!).ToArray();

    public static byte[] ListOf(params object[] releases) => JsonSerializer.SerializeToUtf8Bytes(releases);

    public static object Release(string tag, IEnumerable<string> assets, bool draft = false) => new
    {
        tag_name = tag,
        draft,
        assets = assets.Select(a => new { name = a, browser_download_url = Download + tag + "/" + a }).ToArray(),
    };

    public Task<byte[]> ListAsync(CancellationToken ct)
    {
        Requests++;
        return Task.FromResult(ListOverride ?? ListOf(Release("v" + Version, AssetNames)));
    }

    public Task<byte[]> GetAsync(Uri uri, long maxBytes, CancellationToken ct)
    {
        Requests++;
        return Task.FromResult(File.ReadAllBytes(Path.Combine(Files, uri.Segments[^1])));
    }

    public Task SaveAsync(Uri uri, string path, long maxBytes, IProgress<long>? progress, CancellationToken ct)
    {
        Requests++;
        BeforeSave?.Invoke(path);
        ct.ThrowIfCancellationRequested();
        var bytes = File.ReadAllBytes(Path.Combine(Files, uri.Segments[^1]));
        File.WriteAllBytes(path, bytes);
        progress?.Report(bytes.Length);
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        Key.Dispose();
        try { Directory.Delete(Root, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
