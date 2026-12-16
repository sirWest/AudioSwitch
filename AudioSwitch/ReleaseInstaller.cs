using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Win32;

namespace AudioSwitch;

internal sealed record ReleaseInstaller(Uri Url, byte[] Digest, long Size)
{
    internal static bool IsInstalled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Uninstall\AudioSwitch_is1"
            );
            return key?.GetValue("InstallLocation") is string location
                && string.Equals(
                    Path.Combine(location, "AudioSwitch.exe"),
                    Environment.ProcessPath,
                    StringComparison.OrdinalIgnoreCase
                );
        }
        catch (Exception ex)
            when (ex
                    is System.Security.SecurityException
                        or UnauthorizedAccessException
                        or IOException
            )
        {
            return false;
        }
    }

    internal static ReleaseInstaller? Find(JsonElement release, string tag)
    {
        var version = tag.TrimStart('v', 'V');
        if (
            !Version.TryParse(version, out var parsed)
            || parsed.ToString() != version
            || (tag != version && tag != "v" + version && tag != "V" + version)
            || !release.TryGetProperty("assets", out var assets)
            || assets.ValueKind != JsonValueKind.Array
        )
            return null;

        var name = $"AudioSwitchSetup-{version}-win-x64.exe";
        var url = $"https://github.com/sirWest/AudioSwitch/releases/download/{tag}/{name}";
        foreach (var asset in assets.EnumerateArray())
        {
            if (
                asset.GetProperty("name").GetString() == name
                && asset.GetProperty("browser_download_url").GetString() == url
                && asset.TryGetProperty("digest", out var digest)
                && digest.GetString() is { Length: 71 } hash
                && hash.StartsWith("sha256:", StringComparison.Ordinal)
                && hash[7..].All(Uri.IsHexDigit)
                && asset.GetProperty("size").TryGetInt64(out long size)
                && size is > 0 and <= 128 * 1024 * 1024
            )
                return new(new Uri(url), Convert.FromHexString(hash[7..]), size);
        }
        return null;
    }

    internal async Task DownloadAsync(
        HttpClient client,
        Stream destination,
        CancellationToken token
    )
    {
        using var response = await client
            .GetAsync(Url, HttpCompletionOption.ResponseHeadersRead, token)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var source = await response
            .Content.ReadAsStreamAsync(token)
            .ConfigureAwait(false);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[81920];
        long total = 0;
        int count;
        while ((count = await source.ReadAsync(buffer, token).ConfigureAwait(false)) != 0)
        {
            total += count;
            if (total > Size)
                throw new InvalidDataException("Installer exceeds the release size.");
            hash.AppendData(buffer, 0, count);
            await destination.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
        }
        if (total != Size || !hash.GetHashAndReset().SequenceEqual(Digest))
            throw new InvalidDataException("Installer does not match the release digest or size.");
    }

    internal static string TempPath(Guid id) =>
        Path.Combine(Path.GetTempPath(), $"AudioSwitch-{id:N}", "AudioSwitchSetup.exe");

    internal static void CleanUp(Guid id)
    {
        var path = TempPath(id);
        File.Delete(path);
        Directory.Delete(Path.GetDirectoryName(path)!);
    }

    internal static ProcessStartInfo Setup(Guid id) =>
        new(TempPath(id))
        {
            UseShellExecute = false,
            WorkingDirectory = AppContext.BaseDirectory,
            ArgumentList =
            {
                "/SP-",
                "/VERYSILENT",
                "/SUPPRESSMSGBOXES",
                "/NORESTART",
                "/NORESTARTAPPLICATIONS",
                "/DIR=" + Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory),
                $"/AUTOUPDATE={id:N}",
            },
        };
}
