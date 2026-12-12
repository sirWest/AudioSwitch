using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using AudioSwitch.Core.Settings;

namespace AudioSwitch.Settings;

internal sealed partial class SettingsWindow
{
    private void PairInfoClick(object sender, RoutedEventArgs e)
    {
        ToolTipService.SetIsEnabled(pairInfo, false);
        pairHelpPopup.PlacementTarget = pairInfo;
        pairHelpPopup.IsOpen = !pairHelpPopup.IsOpen;
    }

    private void PairHelpClosed(object sender, EventArgs e) =>
        ToolTipService.SetIsEnabled(pairInfo, true);

    private void PairInfoKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && pairHelpPopup.IsOpen)
        {
            pairHelpPopup.IsOpen = false;
            e.Handled = true;
        }
    }

    private sealed record PairChoice(
        string Id,
        string Name,
        bool Available = true,
        string? WindowsName = null
    )
    {
        public string Label => Available ? Name : $"{Name} (unavailable)";
        public string? ToolTip => Id.Length == 0 ? null : WindowsName ?? Label;
    }

    private sealed class PairRow(
        AppSettings draft,
        PairChoice playback,
        List<PairChoice> recordings
    ) : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;
        private RecordingPair? Pair => draft.RecordingByPlayback.GetValueOrDefault(playback.Id);
        public bool Excluded =>
            Pair is { } pair && draft.ForDevice(pair.RecordingId)?.ExcludeFromHotkeyMute == true;
        public bool CanMute => Pair is not null && !Excluded;
        public bool ShowMute => !Excluded;
        public bool MuteIfStillDefault
        {
            get => Pair?.MuteIfStillDefault == true;
            set
            {
                if (Pair is { } pair && CanMute)
                    draft.RecordingByPlayback[playback.Id] = pair with
                    {
                        MuteIfStillDefault = value,
                    };
            }
        }

        public PairChoice Playback => playback;
        public List<PairChoice> Choices => recordings;
        public PairChoice? Selected
        {
            get =>
                draft.RecordingByPlayback.TryGetValue(playback.Id, out var pair)
                    ? recordings.First(c => c.Id == pair.RecordingId)
                    : recordings[0];
            set
            {
                // WPF can clear the selection while replacing the list of rows.
                if (value is null || value.Id == Pair?.RecordingId)
                    return;
                if (value.Id.Length == 0)
                    draft.RecordingByPlayback.Remove(playback.Id);
                else
                    draft.RecordingByPlayback[playback.Id] = new(
                        value.Id,
                        playback.Name,
                        value.Name
                    );
                PropertyChanged?.Invoke(this, new(nameof(CanMute)));
                PropertyChanged?.Invoke(this, new(nameof(Excluded)));
                PropertyChanged?.Invoke(this, new(nameof(ShowMute)));
                PropertyChanged?.Invoke(this, new(nameof(MuteIfStillDefault)));
            }
        }
    }

    private void RefreshPairs()
    {
        static List<PairChoice> Choices(ListBox list) =>
            list
                .Items.Cast<DeviceRow>()
                .Select(row =>
                {
                    var fullName = row.Device.Name;
                    var custom = row.Name != row.Device.Description && row.Name != fullName;
                    return new PairChoice(
                        row.Device.Id,
                        row.Name,
                        WindowsName: custom ? $"{row.Name}\n{fullName}" : fullName
                    );
                })
                .ToList();

        var outputs = Choices(playbackDevices);
        var inputs = Choices(recordingDevices);
        inputs.Insert(0, new("", "Leave unchanged"));
        foreach (var (id, pair) in settings.RecordingByPlayback)
            if (!outputs.Any(output => output.Id == id))
                outputs.Add(new(id, pair.PlaybackName ?? id, false));

        var rows = new List<PairRow>();
        foreach (var output in outputs)
        {
            var choices = inputs;
            if (
                settings.RecordingByPlayback.TryGetValue(output.Id, out var pair)
                && !inputs.Any(input => input.Id == pair.RecordingId)
            )
                choices =
                [
                    .. inputs,
                    new(pair.RecordingId, pair.RecordingName ?? pair.RecordingId, false),
                ];
            rows.Add(new(settings, output, choices));
        }
        emptyPairs.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        pairRows.ItemsSource = rows;
    }
}
