using AudioSwitch.Core.CoreAudio;
using AudioSwitch.Core.Settings;

namespace AudioSwitch.Core.Audio;

public sealed class AudioService : IDisposable
{
    private MMDeviceEnumerator enumerator;
    private readonly EndpointNotifications notifications;
    private bool notificationsRegistered;
    public bool NotificationsAvailable => notificationsRegistered;
    public event Action<AudioChange>? Changed;

    public AudioService()
        : this(new MMDeviceEnumerator()) { }

    internal AudioService(MMDeviceEnumerator enumerator)
    {
        this.enumerator = enumerator;
        notifications = new(change =>
        {
            if (change.RefreshCapabilities)
                this.enumerator.Invalidate(change.Id);
            Changed?.Invoke(change);
        });
        EnsureNotifications();
    }

    private void EnsureNotifications()
    {
        if (notificationsRegistered)
        {
            return;
        }

        try
        {
            enumerator.RegisterEndpointNotificationCallback(notifications);
            notificationsRegistered = true;
        }
        catch (Exception ex) when (AudioOperationException.IsDeviceFailure(ex))
        {
            AudioDiagnostics.Log.Failure("register audio notifications", ex);
            enumerator.Dispose();
            enumerator = new();
        }
    }

    private static DataFlow Flow(Direction direction) =>
        direction == Direction.Playback ? DataFlow.Render : DataFlow.Capture;

    public string? DefaultId(Direction direction, AudioRole role = AudioRole.Multimedia)
    {
        try
        {
            using var device = enumerator.GetDefaultAudioEndpoint(Flow(direction), (Role)role);
            return device.ID;
        }
        catch (Exception ex) when (AudioOperationException.IsDeviceFailure(ex))
        {
            if (!AudioUnavailableException.IsUnavailable(ex))
            {
                AudioDiagnostics.Log.Failure($"read default {direction}/{role}", ex);
            }
            return null;
        }
    }

    public IReadOnlyList<AudioDevice> List(Direction direction)
    {
        EnsureNotifications();
        var multimedia = DefaultId(direction);
        var communications = DefaultId(direction, AudioRole.Communications);
        var console = DefaultId(direction, AudioRole.Console);
        var result = new List<AudioDevice>();
        try
        {
            foreach (
                var device in enumerator.EnumerateAudioEndPoints(
                    Flow(direction),
                    DeviceState.Active
                )
            )
            {
                using (device)
                {
                    try
                    {
                        if (device.State != DeviceState.Active)
                        {
                            continue;
                        }

                        var id = device.ID;
                        if (string.IsNullOrWhiteSpace(id))
                        {
                            continue;
                        }
                        var entry = new AudioDevice(
                            id,
                            device.FriendlyName,
                            device.DeviceFriendlyName,
                            device.IconPath,
                            direction,
                            id == multimedia,
                            id == communications,
                            id == console
                        );
                        device.Session.Note("name", entry.Name);
                        device.Session.Note("description", entry.Description);
                        device.Session.Note("icon", entry.IconPath);
                        device.Session.Note(
                            "defaults",
                            $"multimedia={entry.Multimedia}; communications={entry.Communications}; console={entry.Console}"
                        );
                        result.Add(entry);
                    }
                    catch (Exception ex) when (AudioOperationException.IsDeviceFailure(ex))
                    {
                        // A collection snapshot can outlive one of its endpoints.
                        AudioDiagnostics.Log.Failure(
                            "enumerate endpoint",
                            ex,
                            device.Session.Id,
                            device.Session.Snapshot
                        );
                    }
                }
            }
        }
        catch (Exception ex) when (AudioOperationException.IsDeviceFailure(ex))
        {
            // A disconnected audio service can leave the enumerator's COM proxy stale.
            AudioDiagnostics.Log.Failure($"enumerate {direction}", ex);
            enumerator.Dispose();
            enumerator = new();
            notificationsRegistered = false;
            throw;
        }

        return result
            .OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(d => d.Id, StringComparer.Ordinal)
            .ToArray();
    }

    public IReadOnlyList<AudioDevice> List(Direction direction, AppSettings settings) =>
        AudioDevice.SortByDisplayName(List(direction), settings);

    public AudioDevice Resolve(Direction direction, string selector, AppSettings settings)
    {
        var all = List(direction);
        var byId = all.FirstOrDefault(d =>
            d.Id.Equals(selector, StringComparison.OrdinalIgnoreCase)
        );
        if (byId is not null)
        {
            return byId;
        }

        var matches = all.Where(d =>
                d.Name.Equals(selector, StringComparison.OrdinalIgnoreCase)
                || d.DisplayName(settings).Equals(selector, StringComparison.OrdinalIgnoreCase)
            )
            .ToArray();
        return matches.Length switch
        {
            1 => matches[0],
            0 => throw new ArgumentException(
                "No matching active device. Use list to obtain its ID."
            ),
            _ => throw new ArgumentException("Device name is ambiguous. Use its ID."),
        };
    }

    public void SetDefault(string id, params AudioRole[] roles)
    {
        using var device = enumerator.GetDevice(id);
        if (device.State != DeviceState.Active)
        {
            throw new AudioUnavailableException("The selected audio device is no longer active.");
        }

        object? instance = null;
        try
        {
            IPolicyConfig? policy = null;
            if (setDefault is null)
            {
                try
                {
                    policy = (IPolicyConfig)(instance = new PolicyConfigObject());
                }
                catch (Exception ex)
                {
                    throw new AudioOperationException("create default-device policy interface", ex);
                }
            }
            foreach (var role in roles.Distinct())
            {
                device.Session.Note("requestedRole", role.ToString());
                var result = setDefault is not null
                    ? setDefault(id, role)
                    : policy!.SetDefaultEndpoint(id, (Role)role);
                AudioOperationException.Check(result, $"set the {role} default device '{id}'");
                // Do not claim success if Windows did not actually adopt the requested default.
                if (
                    DefaultId(Direction.Playback, role) != id
                    && DefaultId(Direction.Recording, role) != id
                )
                    throw new AudioOperationException(
                        $"verify {role} default '{id}'",
                        new InvalidOperationException(
                            "Windows did not confirm the requested default device."
                        )
                    );
            }
        }
        catch (Exception ex)
        {
            AudioDiagnostics.Log.Failure(
                "select default endpoint",
                ex,
                id,
                device.Session.Snapshot
            );
            throw;
        }
        finally
        {
            MMDevice.Release(instance);
        }
    }

    private readonly Func<string, AudioRole, int>? setDefault;

    internal AudioService(MMDeviceEnumerator enumerator, Func<string, AudioRole, int> setDefault)
        : this(enumerator) => this.setDefault = setDefault;

    public void Select(AudioDevice device, AppSettings settings)
    {
        var previous = DefaultId(device.Direction);
        if (device.Direction != Direction.Playback || settings.RecordingByPlayback.Count == 0)
        {
            SelectEndpoint(device, settings.AlsoCommunications, previous);
            return;
        }

        var next = settings.RecordingByPlayback.GetValueOrDefault(device.Id);
        var leaving =
            previous is not null && previous != device.Id
                ? settings.RecordingByPlayback.GetValueOrDefault(previous)
                : null;
        var micToMute =
            leaving is { MuteIfStillDefault: true }
            && leaving.RecordingId != next?.RecordingId
            && settings.ForDevice(leaving.RecordingId)?.ExcludeFromHotkeyMute != true
            && DefaultId(Direction.Recording) == leaving.RecordingId
                ? leaving.RecordingId
                : null;

        void MuteIfStillDefault()
        {
            if (
                micToMute is not null
                && DefaultId(Direction.Playback) == device.Id
                && DefaultId(Direction.Recording) == micToMute
                && !SetMute(micToMute, true).Muted
            )
                throw new AudioUnavailableException(
                    "Windows did not confirm the previous microphone was muted."
                );
        }

        try
        {
            SelectEndpoint(device, settings.AlsoCommunications, previous);
            if (next is not null)
                SelectPairedRecording(next, settings.AlsoCommunications);
        }
        finally
        {
            // Windows can change multimedia even if the communications write fails.
            MuteIfStillDefault();
        }
    }

    private void SelectPairedRecording(RecordingPair pair, bool alsoCommunications)
    {
        // Only follow an active capture endpoint. A stale pair must never redirect playback.
        try
        {
            var recording = List(Direction.Recording).FirstOrDefault(d => d.Id == pair.RecordingId);
            if (recording is not null)
                SelectEndpoint(recording, alsoCommunications, DefaultId(Direction.Recording));
        }
        catch (Exception ex) when (AudioOperationException.IsDeviceFailure(ex))
        {
            AudioDiagnostics.Log.Failure("select paired recording device", ex, pair.RecordingId);
        }
    }

    private void SelectEndpoint(AudioDevice device, bool alsoCommunications, string? previous)
    {
        using var endpoint = enumerator.GetDevice(device.Id);
        if (endpoint.State != DeviceState.Active)
        {
            throw new AudioUnavailableException("The selected audio device is no longer active.");
        }

        var roles = new List<AudioRole>();
        if (previous != device.Id)
        {
            roles.Add(AudioRole.Multimedia);
        }

        if (
            alsoCommunications
            && DefaultId(device.Direction, AudioRole.Communications) != device.Id
        )
        {
            roles.Add(AudioRole.Communications);
        }

        if (roles.Count > 0)
        {
            SetDefault(device.Id, roles.ToArray());
        }
    }

    public AudioDevice Cycle(Direction direction, bool previous, AppSettings settings)
    {
        var devices = List(direction, settings)
            .Where(d => settings.ForDevice(d.Id)?.Hidden != true)
            .ToArray();
        if (devices.Length == 0)
        {
            throw new AudioUnavailableException("No visible active audio devices.");
        }

        var currentIndex = Array.FindIndex(devices, d => d.Multimedia);
        int nextIndex;
        if (currentIndex < 0)
        {
            // A hidden or missing default is outside the cycle; start at the requested end.
            nextIndex = previous ? devices.Length - 1 : 0;
        }
        else
        {
            var step = previous ? -1 : 1;
            nextIndex = (currentIndex + step + devices.Length) % devices.Length;
        }

        var nextDevice = devices[nextIndex];
        Select(nextDevice, settings);
        return nextDevice;
    }

    public AudioState State(string id)
    {
        using var device = enumerator.GetDevice(id);
        return device.AudioEndpointVolume.State;
    }

    public AudioState SetVolume(string id, float volume)
    {
        if (!float.IsFinite(volume))
        {
            throw new ArgumentOutOfRangeException(nameof(volume));
        }

        using var device = enumerator.GetDevice(id);
        device.AudioEndpointVolume.MasterVolumeLevelScalar = Math.Clamp(volume, 0, 1);
        return device.AudioEndpointVolume.State;
    }

    public AudioState SetMute(string id, bool? mute = null)
    {
        using var device = enumerator.GetDevice(id);
        device.AudioEndpointVolume.Mute = mute ?? !device.AudioEndpointVolume.Mute;
        return device.AudioEndpointVolume.State;
    }

    public EndpointMonitor Monitor(string id) => new(enumerator.GetDevice(id));

    public void ApplyStartup(AppSettings settings)
    {
        var failures = new List<Exception>();
        foreach (var direction in Enum.GetValues<Direction>())
        {
            foreach (var device in List(direction))
            {
                var pref = settings.ForDevice(device.Id);
                foreach (var role in new[] { AudioRole.Multimedia, AudioRole.Communications })
                {
                    var apply =
                        role == AudioRole.Multimedia
                            ? pref?.StartupMultimedia == true && !device.Multimedia
                            : pref?.StartupCommunications == true && !device.Communications;
                    if (!apply)
                    {
                        continue;
                    }

                    try
                    {
                        SetDefault(device.Id, role);
                    }
                    catch (Exception ex)
                    {
                        failures.Add(
                            new InvalidOperationException(
                                $"{device.Name} ({role}): {ex.Message}",
                                ex
                            )
                        );
                    }
                }
            }
        }

        if (failures.Count > 0)
        {
            throw new AggregateException(
                "Some startup audio preferences could not be applied.",
                failures
            );
        }
    }

    public void Dispose()
    {
        notifications.Stop();
        enumerator.Dispose();
    }
}
