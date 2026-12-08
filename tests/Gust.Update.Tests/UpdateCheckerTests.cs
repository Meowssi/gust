using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace Gust.Update.Tests;

public sealed class UpdateCheckerTests : IDisposable
{
    private static readonly AppVersion Installed = AppVersion.Parse("2.0.0-beta.5")!;
    private readonly FakeRelease _release = new();
    private readonly string _folder = Directory.CreateTempSubdirectory("gust-download-test-").FullName;

    public void Dispose()
    {
        _release.Dispose();
        try { Directory.Delete(_folder, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private Task<CheckResult> Check(IUpdateSource? source = null, AppVersion? installed = null, string flavor = Flavors.Standard,
        IReadOnlyList<string>? keys = null) =>
        UpdateChecker.CheckAsync(source ?? _release, installed ?? Installed, flavor, keys ?? _release.Keys, CancellationToken.None);

    private async Task<bool> Download(IProgress<int>? percent = null, CancellationToken ct = default) =>
        await UpdateChecker.DownloadAsync(_release, await Check(), Flavors.Standard, _folder, percent, ct);

    private void Resign(string manifest)
    {
        var bytes = Encoding.UTF8.GetBytes(manifest);
        File.WriteAllBytes(Path.Combine(_release.Files, UpdateManifest.FileName), bytes);
        File.WriteAllBytes(Path.Combine(_release.Files, UpdateManifest.SignatureFileName), ManifestSignature.Sign(bytes, _release.Key));
    }

    [Fact]
    public async Task A_newer_signed_release_is_available_with_its_notes()
    {
        var result = await Check();
        Assert.Equal(CheckOutcome.Available, result.Outcome);
        Assert.Equal("2.0.0-beta.6", result.Manifest!.Version.ToString());
        Assert.Equal("What changed.", result.Manifest.Notes);
    }

    [Fact]
    public async Task The_same_version_is_up_to_date() =>
        Assert.Equal(CheckOutcome.UpToDate, (await Check(installed: _release.Version)).Outcome);

    [Fact]
    public async Task No_keys_is_NoKeys_without_a_request()
    {
        Assert.Equal(CheckOutcome.NoKeys, (await Check(keys: [])).Outcome);
        Assert.Equal(0, _release.Requests);
    }

    [Fact]
    public async Task A_signature_by_another_key_is_NotSigned()
    {
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var result = await Check(keys: [Convert.ToBase64String(other.ExportSubjectPublicKeyInfo())]);
        Assert.Equal(CheckOutcome.NotSigned, result.Outcome);
        Assert.Null(result.Manifest);
    }

    [Fact]
    public async Task A_release_without_the_manifest_is_Unusable_and_no_older_one_is_taken()
    {
        _release.ListOverride = FakeRelease.ListOf(
            FakeRelease.Release("v2.0.0-beta.7", ["Gust-v2.0.0-beta.7.zip"]),
            FakeRelease.Release("v2.0.0-beta.6", _release.AssetNames));
        Assert.Equal(CheckOutcome.Unusable, (await Check()).Outcome);
    }

    [Fact]
    public async Task A_manifest_version_other_than_the_tag_is_Unusable()
    {
        _release.ListOverride = FakeRelease.ListOf(FakeRelease.Release("v2.0.0-beta.8", _release.AssetNames));
        Assert.Equal(CheckOutcome.Unusable, (await Check()).Outcome);
    }

    [Fact]
    public async Task A_release_without_this_install_s_build_is_Unusable() =>
        Assert.Equal(CheckOutcome.Unusable, (await Check(flavor: Flavors.Ai)).Outcome);

    [Fact]
    public async Task A_release_missing_the_zip_asset_is_Unusable()
    {
        _release.ListOverride = FakeRelease.ListOf(FakeRelease.Release("v2.0.0-beta.6",
            [UpdateManifest.FileName, UpdateManifest.SignatureFileName]));
        Assert.Equal(CheckOutcome.Unusable, (await Check()).Outcome);
    }

    [Fact]
    public async Task A_signed_manifest_of_another_format_is_Unusable()
    {
        Resign("""{"app":"gust","format":2,"version":"2.0.0-beta.6","notes":"","builds":[]}""");
        Assert.Equal(CheckOutcome.Unusable, (await Check()).Outcome);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, "")]
    [InlineData(HttpStatusCode.TooManyRequests, "")]
    [InlineData(HttpStatusCode.OK, "<html>sign in to the hotel network</html>")]
    [InlineData(HttpStatusCode.OK, "{\"message\":\"nope\"}")]
    public async Task A_server_that_does_not_give_the_list_is_Unreachable(HttpStatusCode status, string body)
    {
        using var source = new HttpUpdateSource(new FakeWeb(_ => new HttpResponseMessage(status) { Content = new StringContent(body) }));
        Assert.Equal(CheckOutcome.Unreachable, (await Check(source)).Outcome);
    }

    [Fact]
    public async Task Offline_and_a_timeout_are_Unreachable()
    {
        using var offline = new HttpUpdateSource(new FakeWeb(_ => throw new HttpRequestException("no network")));
        Assert.Equal(CheckOutcome.Unreachable, (await Check(offline)).Outcome);

        using var silent = new HttpUpdateSource(new FakeWeb(async (_, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return new HttpResponseMessage();
        }), perRequest: TimeSpan.FromMilliseconds(50));
        Assert.Equal(CheckOutcome.Unreachable, (await Check(silent)).Outcome);
    }

    [Fact]
    public async Task A_download_writes_the_three_files_and_empties_what_was_there()
    {
        File.WriteAllText(Path.Combine(_folder, "Gust-v1.0.0.zip"), "old");
        var seen = new List<int>();

        Assert.True(await Download(new Percent(seen)));

        Assert.Equal(new[] { "Gust-v2.0.0-beta.6.zip", "gust-update.json", "gust-update.json.sig" },
            Directory.GetFiles(_folder).Select(f => Path.GetFileName(f)).Order(StringComparer.Ordinal));
        Assert.Equal(100, seen[^1]);
        var staged = Staging.Prepare(_folder, Path.Combine(_release.Root, "staged"), _release.Keys, Flavors.Standard, Installed, _ => "2.0.0-beta.6");
        Assert.Equal(Refusal.None, staged.Refusal);
    }

    [Fact]
    public async Task A_changed_zip_fails_the_download_and_leaves_nothing()
    {
        var found = await Check();
        var zip = Path.Combine(_release.Files, _release.Zip);
        var bytes = File.ReadAllBytes(zip);
        bytes[^1] ^= 1;
        File.WriteAllBytes(zip, bytes);

        Assert.False(await UpdateChecker.DownloadAsync(_release, found, Flavors.Standard, _folder, null, CancellationToken.None));
        Assert.Empty(Directory.GetFiles(_folder));
    }

    [Fact]
    public async Task A_connection_lost_mid_download_leaves_nothing()
    {
        var found = await Check();
        _release.BeforeSave = path =>
        {
            File.WriteAllText(path, "half");
            throw new HttpRequestException("reset");
        };
        Assert.False(await UpdateChecker.DownloadAsync(_release, found, Flavors.Standard, _folder, null, CancellationToken.None));
        Assert.Empty(Directory.GetFiles(_folder));
    }

    [Fact]
    public async Task A_cancelled_download_leaves_nothing()
    {
        var found = await Check();
        using var cancel = new CancellationTokenSource();
        _release.BeforeSave = path =>
        {
            File.WriteAllText(path, "half");
            cancel.Cancel();
        };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => UpdateChecker.DownloadAsync(_release, found, Flavors.Standard, _folder, null, cancel.Token));
        Assert.Empty(Directory.GetFiles(_folder));
    }

#if DEBUG
    [Fact]
    public async Task A_test_folder_stands_in_for_GitHub_in_a_Debug_build()
    {
        var source = new FolderUpdateSource(_release.Files);
        var found = await Check(source);
        Assert.Equal(CheckOutcome.Available, found.Outcome);
        Assert.True(await UpdateChecker.DownloadAsync(source, found, Flavors.Standard, _folder, null, CancellationToken.None));
        Assert.Equal(3, Directory.GetFiles(_folder).Length);
    }

    [Fact]
    public async Task An_empty_test_folder_is_Unreachable() =>
        Assert.Equal(CheckOutcome.Unreachable, (await Check(new FolderUpdateSource(_folder))).Outcome);
#endif

    private sealed class Percent(List<int> into) : IProgress<int>
    {
        public void Report(int value) => into.Add(value);
    }
}
