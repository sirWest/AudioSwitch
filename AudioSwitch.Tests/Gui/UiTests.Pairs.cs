using System.Diagnostics;
using System.IO;
using System.Windows.Automation;
using AudioSwitch.Core.Audio;
using AudioSwitch.Core.Settings;
using AudioSwitch.Settings;
using Xunit;

namespace AudioSwitch.Tests;

public sealed partial class UiTests
{
    private static Process StartPairEditor(string config)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "AudioSwitch.sln")))
            root = root.Parent;
        Assert.NotNull(root);
        var output = new DirectoryInfo(AppContext.BaseDirectory);
        var exe = Path.Combine(
            root.FullName,
            "AudioSwitch",
            "bin",
            output.Parent!.Name,
            output.Name,
            "AudioSwitch.exe"
        );
        var start = new ProcessStartInfo(exe) { UseShellExecute = false };
        foreach (var argument in new[] { "--settings", "--exit-with-settings", "--config", config })
            start.ArgumentList.Add(argument);
        return Process.Start(start)!;
    }

    [UiFact]
    public void ActivePairMuteSurvivesSavingAndReopening()
    {
        var devices = ReadAudioDevices();
        var output = devices.FirstOrDefault(d => d.Direction == Direction.Playback && d.Multimedia);
        var input = devices.FirstOrDefault(d => d.Direction == Direction.Recording && d.Multimedia);
        Assert.SkipWhen(
            output is null || input is null,
            "Needs default playback and recording devices."
        );
        var temp = Directory.CreateTempSubdirectory("AudioSwitch.ActivePairs");
        var config = Path.Combine(temp.FullName, "settings.json");
        var seed = new AppSettings { CheckForUpdates = false, ShowHardwareName = false };
        seed.Devices.Add(
            new()
            {
                Id = output.Id,
                Direction = Direction.Playback,
                UseCustomName = true,
                CustomName = "Test output",
            }
        );
        seed.Devices.Add(
            new()
            {
                Id = input.Id,
                Direction = Direction.Recording,
                UseCustomName = true,
                CustomName = "Test input",
            }
        );
        new SettingsStore(config).Save(seed);
        try
        {
            for (var pass = 0; pass < 2; pass++)
            {
                using var process = StartPairEditor(config);
                try
                {
                    AutomationElement? window = null;
                    Wait(
                        () => (window = Window(process.Id, nameof(SettingsWindow))) is not null,
                        "Settings did not open."
                    );
                    Select(Named(window!, nameof(SettingsWindow.pairsTab)));

                    var combo = Named(window!, $"pairInput-{output.Id}");
                    var box = Named(window!, $"pairMute-{output.Id}");
                    var toggle = (TogglePattern)box.GetCurrentPattern(TogglePattern.Pattern);
                    if (pass == 0)
                    {
                        Assert.False(box.Current.IsEnabled);
                        var dropdown = (ExpandCollapsePattern)
                            combo.GetCurrentPattern(ExpandCollapsePattern.Pattern);
                        dropdown.Expand();
                        var choice = Find(combo, ControlType.ListItem, input.DisplayName(seed));
                        Assert.Equal($"Test input\n{input.Name}", choice.Current.HelpText);
                        Select(choice);
                        dropdown.Collapse();
                        Wait(() => box.Current.IsEnabled, "Mute stayed disabled after pairing.");
                        toggle.Toggle();
                        Invoke(Named(window!, nameof(SettingsWindow.applyButton)));
                        Wait(
                            () =>
                                new SettingsStore(config)
                                    .Load()
                                    .RecordingByPlayback.GetValueOrDefault(output.Id)
                                    ?.MuteIfStillDefault == true,
                            "Apply did not persist the enabled mute option."
                        );
                    }
                    Assert.True(box.Current.IsEnabled);
                    Assert.Equal($"Test input\n{input.Name}", combo.Current.HelpText);
                    Assert.Equal(ToggleState.On, toggle.Current.ToggleState);
                    if (pass == 1)
                    {
                        Choose(combo, "Leave unchanged");
                        Wait(
                            () =>
                                !box.Current.IsEnabled
                                && toggle.Current.ToggleState == ToggleState.Off,
                            "Mute stayed enabled after clearing."
                        );
                    }
                    Invoke(Named(window!, nameof(SettingsWindow.saveCloseButton)));
                    Assert.True(process.WaitForExit(10000));
                    var saved = new SettingsStore(config).Load();
                    if (pass == 0)
                    {
                        Assert.Equal(input.Id, saved.RecordingByPlayback[output.Id].RecordingId);
                        Assert.True(saved.RecordingByPlayback[output.Id].MuteIfStillDefault);
                    }
                    else
                        Assert.Empty(saved.RecordingByPlayback);
                }
                finally
                {
                    if (!process.HasExited)
                    {
                        process.Kill();
                        process.WaitForExit(5000);
                    }
                }
            }
        }
        finally
        {
            temp.Delete(true);
        }
    }

    [UiFact]
    public void UnavailablePairsCanBeRemovedIndependently()
    {
        var temp = Directory.CreateTempSubdirectory("AudioSwitch.Pairs");
        var config = Path.Combine(temp.FullName, "settings.json");
        var seed = new AppSettings { CheckForUpdates = false };
        for (var i = 0; i < 30; i++)
            seed.RecordingByPlayback[$"output-{i}"] = new(
                $"input-{i}",
                $"Studio headphones with a very long playback device name {i}",
                $"External microphone with a very long recording device name {i}"
            );
        seed.RecordingByPlayback["test-a"] = new("mic-a", "Test A", "Mic A", true);
        seed.RecordingByPlayback["test-b"] = new("mic-b", "Test B", "Mic B");
        new SettingsStore(config).Save(seed);
        using var process = StartPairEditor(config);
        try
        {
            AutomationElement? window = null;
            Wait(
                () => (window = Window(process.Id, nameof(SettingsWindow))) is not null,
                "Settings did not open."
            );
            Select(Named(window!, nameof(SettingsWindow.pairsTab)));
            var grid = Named(window!, nameof(SettingsWindow.pairRows));
            var scroll = (ScrollPattern)grid.GetCurrentPattern(ScrollPattern.Pattern);
            Assert.True(scroll.Current.VerticallyScrollable);
            Assert.False(scroll.Current.HorizontallyScrollable);
            var info = Named(grid, nameof(SettingsWindow.pairInfo));
            Assert.False(info.Current.IsOffscreen);
            var headerTop = info.Current.BoundingRectangle.Top;
            scroll.SetScrollPercent(ScrollPattern.NoScroll, 100);
            Wait(() => scroll.Current.VerticalScrollPercent > 99, "Pairs did not scroll.");
            Assert.Equal(headerTop, info.Current.BoundingRectangle.Top);
            Invoke(info);
            Assert.NotNull(PopupControl(process.Id, "pairHelpTitle"));
            Invoke(info);
            var combo = Named(window!, "pairInput-test-a");
            var selection = (SelectionPattern)combo.GetCurrentPattern(SelectionPattern.Pattern);
            Assert.Equal(
                "Mic A (unavailable)",
                Assert.Single(selection.Current.GetSelection()).Current.Name
            );
            var first = Named(window!, "pairMute-test-a");
            var toggle = (TogglePattern)first.GetCurrentPattern(TogglePattern.Pattern);
            Assert.True(first.Current.IsEnabled);
            Assert.Equal(ToggleState.On, toggle.Current.ToggleState);
            Choose(combo, "Leave unchanged");
            Wait(
                () => !first.Current.IsEnabled && toggle.Current.ToggleState == ToggleState.Off,
                "Clearing a pair should disable and uncheck its mute option."
            );
            Choose(combo, "Mic A (unavailable)");
            Wait(() => first.Current.IsEnabled, "Selecting a mic should enable its mute option.");
            Assert.Equal(ToggleState.Off, toggle.Current.ToggleState);
            Choose(combo, "Leave unchanged");
            var mute = (TogglePattern)
                Named(window!, "pairMute-test-b").GetCurrentPattern(TogglePattern.Pattern);
            Assert.Equal(ToggleState.Off, mute.Current.ToggleState);
            mute.Toggle();
            Select(Named(window!, nameof(SettingsWindow.playbackTab)));
            Select(Named(window!, nameof(SettingsWindow.pairsTab)));
            Invoke(Named(window!, nameof(SettingsWindow.saveCloseButton)));
            Assert.True(process.WaitForExit(10000));
            var saved = new SettingsStore(config).Load();
            Assert.Equal(seed.RecordingByPlayback.Count - 1, saved.RecordingByPlayback.Count);
            Assert.False(saved.RecordingByPlayback.ContainsKey("test-a"));
            Assert.Equal(
                seed.RecordingByPlayback["output-0"],
                saved.RecordingByPlayback["output-0"]
            );
            Assert.Equal(
                seed.RecordingByPlayback["test-b"] with
                {
                    MuteIfStillDefault = true,
                },
                saved.RecordingByPlayback["test-b"]
            );
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill();
                process.WaitForExit(5000);
            }
            temp.Delete(true);
        }
    }
}
