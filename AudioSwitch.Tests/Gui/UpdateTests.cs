using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using AudioSwitch.Core.Settings;
using Xunit;

namespace AudioSwitch.Tests;

public sealed class UpdateTests
{
    [Fact]
    public void ExistingProfilesRequireExplicitOptIn()
    {
        var settings = JsonSerializer.Deserialize<AppSettings>("{}")!;
        Assert.True(settings.CheckForUpdates);
        Assert.False(settings.UpdateAutomatically);
        settings.UpdateAutomatically = true;
        Assert.True(
            JsonSerializer
                .Deserialize<AppSettings>(JsonSerializer.Serialize(settings.Clone()))!
                .UpdateAutomatically
        );
    }

    [Fact]
    public void ReleaseNotesAreEmbedded()
    {
        using var notes = new StreamReader(
            typeof(App).Assembly.GetManifestResourceStream("AudioSwitch.CHANGELOG.txt")!
        );
        Assert.False(string.IsNullOrWhiteSpace(notes.ReadToEnd()));
    }

    private const string Name = "AudioSwitchSetup-4.1.0-win-x64.exe";
    private const string Url =
        "https://github.com/sirWest/AudioSwitch/releases/download/v4.1.0/" + Name;
    private static readonly byte[] Payload = [1, 2, 3];
    private static readonly string Digest =
        "sha256:" + Convert.ToHexString(SHA256.HashData(Payload));

    private static ReleaseInstaller? Find(string url, string? digest) =>
        ReleaseInstaller.Find(
            JsonSerializer.SerializeToElement(
                new
                {
                    assets = new[]
                    {
                        new
                        {
                            name = Name,
                            browser_download_url = url,
                            digest,
                            size = Payload.Length,
                        },
                    },
                }
            ),
            "v4.1.0"
        );

    [Fact]
    public void RequiresExactRepositoryTagAssetAndSha256()
    {
        Assert.NotNull(Find(Url, Digest));
        Assert.Null(Find(Url.Replace("sirWest", "other"), Digest));
        Assert.Null(Find(Url.Replace("v4.", "v3."), Digest));
        Assert.Null(Find(Url + ".zip", Digest));
        Assert.Null(Find(Url, null));
        Assert.Null(Find(Url, Digest[..^1] + "z"));
    }

    private sealed class Download(byte[] content) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken token
        ) =>
            Task.FromResult(
                new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(content),
                }
            );
    }

    [Fact]
    public async Task OnlyCompleteMatchingDownloadsPass()
    {
        var installer = Find(Url, Digest)!;
        using var destination = new MemoryStream();
        using var client = new HttpClient(new Download(Payload));
        await installer.DownloadAsync(client, destination, TestContext.Current.CancellationToken);
        Assert.Equal(Payload, destination.ToArray());
        foreach (byte[] bytes in new byte[][] { [1, 2], [1, 2, 4], [1, 2, 3, 4] })
        {
            using var broken = new HttpClient(new Download(bytes));
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                installer.DownloadAsync(broken, Stream.Null, TestContext.Current.CancellationToken)
            );
        }
    }

    [Fact]
    public void SetupIsSilentAndCannotRebootWindows()
    {
        var id = Guid.NewGuid();
        var setup = ReleaseInstaller.Setup(id);
        Assert.False(setup.UseShellExecute);
        Assert.StartsWith(Path.GetTempPath(), setup.FileName);
        Assert.Contains("/VERYSILENT", setup.ArgumentList);
        Assert.Contains("/SUPPRESSMSGBOXES", setup.ArgumentList);
        Assert.Contains("/NORESTART", setup.ArgumentList);
        Assert.Contains($"/AUTOUPDATE={id:N}", setup.ArgumentList);
    }
}
