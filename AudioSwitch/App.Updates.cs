using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Windows.Threading;
using AudioSwitch.Core.Audio;

namespace AudioSwitch;

public sealed partial class App
{
    private static readonly HttpClient UpdateClient = new() { Timeout = TimeSpan.FromSeconds(15) };
    private DispatcherTimer? updateTimer;
    private CancellationTokenSource? updateCancellation;
    private string? updateUrl;
    private bool updateNotified;
    private bool automatic;
    private bool deferredUpdate;
    private bool installed;

    private void ConfigureUpdateChecks(bool skipInitial = false)
    {
        var enableInstall =
            Settings.CheckForUpdates
            && Settings.UpdateAutomatically
            && installed
            && IsDefaultProfile;
        if (
            !Settings.CheckForUpdates
            || automatic != enableInstall
            || (deferredUpdate && settingsWindow is null)
        )
        {
            automatic = enableInstall;
            deferredUpdate = false;
            updateTimer?.Stop();
            updateTimer = null;
            updateCancellation?.Cancel();
            updateCancellation?.Dispose();
            updateCancellation = null;
            updateUrl = null;
            if (!Settings.CheckForUpdates)
                return;
        }
        if (updateTimer is not null)
            return;
        updateCancellation = new CancellationTokenSource();
        var cancellationToken = updateCancellation.Token;
        updateTimer = new DispatcherTimer { Interval = TimeSpan.FromHours(24) };
        updateTimer.Tick += (_, _) => _ = CheckUpdatesAsync(cancellationToken);
        updateTimer.Start();
        if (!skipInitial)
            _ = CheckUpdatesAsync(cancellationToken);
    }

    private async Task CheckUpdatesAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var request = new HttpRequestMessage(
                HttpMethod.Get,
                "https://api.github.com/repos/sirWest/AudioSwitch/releases/latest"
            );
            request.Headers.UserAgent.ParseAdd("AudioSwitch-update-check");
            using var response = await UpdateClient.SendAsync(request, cancellationToken);
            response.EnsureSuccessStatusCode();
            using var json = JsonDocument.Parse(
                await response.Content.ReadAsStringAsync(cancellationToken)
            );
            var tag = json.RootElement.GetProperty("tag_name").GetString();
            var url = json.RootElement.GetProperty("html_url").GetString();
            var current = Assembly.GetExecutingAssembly().GetName().Version;
            if (cancellationToken.IsCancellationRequested || !Settings.CheckForUpdates)
                return;
            if (
                tag is null
                || !Version.TryParse(tag.TrimStart('v', 'V'), out var available)
                || current is null
                || !Uri.TryCreate(url, UriKind.Absolute, out var uri)
                || uri.Scheme != Uri.UriSchemeHttps
                || !string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase)
                || !uri.AbsolutePath.StartsWith(
                    "/sirWest/AudioSwitch/releases/",
                    StringComparison.OrdinalIgnoreCase
                )
            )
                return;
            var normalized = new Version(
                available.Major,
                available.Minor,
                Math.Max(0, available.Build),
                Math.Max(0, available.Revision)
            );
            if (normalized <= current)
            {
                updateUrl = null;
                return;
            }
            updateUrl = uri.AbsoluteUri;
            if (automatic)
            {
                if (settingsWindow is not null)
                {
                    deferredUpdate = true;
                    return;
                }
                try
                {
                    if (ReleaseInstaller.Find(json.RootElement, tag) is { } installer)
                    {
                        await InstallAsync(installer, cancellationToken);
                        return;
                    }
                }
                catch (Exception ex)
                    when (ex
                            is IOException
                                or InvalidDataException
                                or HttpRequestException
                                or System.ComponentModel.Win32Exception
                                or UnauthorizedAccessException
                                or OperationCanceledException
                                or InvalidOperationException
                                or KeyNotFoundException
                    )
                {
                    if (cancellationToken.IsCancellationRequested)
                        return;
                    AudioDiagnostics.Log.Failure("automatic update", ex);
                }
            }
            if (!updateNotified)
            {
                updateNotified = true;
                tray.Notify(
                    $"AudioSwitch {tag} is available. Click to view the release.",
                    OpenUpdate
                );
            }
        }
        catch (Exception ex)
            when (ex
                    is HttpRequestException
                        or OperationCanceledException
                        or JsonException
                        or InvalidOperationException
                        or KeyNotFoundException
            )
        {
            // Update checks are optional; retry at the next scheduled interval.
        }
    }

    private async Task InstallAsync(ReleaseInstaller installer, CancellationToken token)
    {
        var id = Guid.NewGuid();
        var path = ReleaseInstaller.TempPath(id);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        try
        {
            await using (
                var file = new FileStream(
                    path,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None,
                    81920,
                    true
                )
            )
                await installer.DownloadAsync(UpdateClient, file, timeout.Token);
            timeout.Token.ThrowIfCancellationRequested();
            if (settingsWindow is not null)
            {
                deferredUpdate = true;
                return;
            }
            using var setup =
                Process.Start(ReleaseInstaller.Setup(id)) ?? throw new InvalidOperationException();
            // A successful setup asks all installed profiles to exit before replacing files.
            await setup.WaitForExitAsync();
            throw new InvalidOperationException(
                $"Setup exited before shutdown ({setup.ExitCode})."
            );
        }
        finally
        {
            ReleaseInstaller.CleanUp(id);
        }
    }

    private async Task AfterSetupAsync(string[] args)
    {
        if (
            args is not ["--updated" or "--update-failed", var version, var key]
            || !Guid.TryParseExact(key, "N", out var id)
        )
            return;
        if (args[0] == "--updated" && version == typeof(App).Assembly.GetName().Version?.ToString())
        {
            tray.Notify(
                $"AudioSwitch updated to {version}. Click to see what’s new.",
                () =>
                {
                    OpenSettings();
                    settingsWindow?.ShowAbout();
                }
            );
        }
        else
            tray.Notify("AudioSwitch could not finish updating. Try the release page in About.");

        // The Inno loader may still be exiting when the new process starts.
        for (var attempt = 0; attempt < 15; attempt++)
        {
            await Task.Delay(1000);
            try
            {
                ReleaseInstaller.CleanUp(id);
                break;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private void OpenUpdate()
    {
        if (Settings.CheckForUpdates && updateUrl is not null)
            Process.Start(new ProcessStartInfo(updateUrl) { UseShellExecute = true });
    }
}
