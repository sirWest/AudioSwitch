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
    [UiFact]
    public void ResetIconRestoresDeviceColors()
    {
        var temp = Directory.CreateTempSubdirectory("AudioSwitch.ResetColors");
        var config = Path.Combine(temp.FullName, "settings.json");
        new SettingsStore(config).Save(new AppSettings { CheckForUpdates = false });
        using var process = StartSettingsEditor(config);
        try
        {
            AutomationElement? window = null;
            Wait(
                () => (window = Window(process.Id, nameof(SettingsWindow))) is not null,
                "Settings did not open."
            );
            var tested = 0;
            foreach (
                var (tab, list) in new[]
                {
                    (nameof(SettingsWindow.playbackTab), nameof(SettingsWindow.playbackDevices)),
                    (nameof(SettingsWindow.recordingTab), nameof(SettingsWindow.recordingDevices)),
                }
            )
            {
                Select(Named(window!, tab));
                var row = Named(window!, list)
                    .FindFirst(
                        TreeScope.Children,
                        new PropertyCondition(
                            AutomationElement.ControlTypeProperty,
                            ControlType.ListItem
                        )
                    );
                if (row is null)
                    continue;
                Select(row);
                tested++;
                var sliders = ColorSliders(window!);
                var reset = Named(window!, nameof(DeviceEditor.resetIcon));
                var ranges = sliders
                    .Select(slider =>
                        (RangeValuePattern)slider.GetCurrentPattern(RangeValuePattern.Pattern)
                    )
                    .ToArray();
                Assert.False(reset.Current.IsEnabled);
                foreach (var range in ranges)
                {
                    range.SetValue(42);
                    Wait(() => reset.Current.IsEnabled, "Color change did not enable Reset icon.");
                    range.SetValue(0);
                    Wait(
                        () => !reset.Current.IsEnabled,
                        "Default colors should disable Reset icon."
                    );
                }
                foreach (var range in ranges)
                    range.SetValue(30);
                Invoke(reset);
                Wait(
                    () => !reset.Current.IsEnabled && ranges.All(range => range.Current.Value == 0),
                    "Reset icon did not restore all three colors."
                );
                ranges[0].SetValue(120);
                Wait(() => reset.Current.IsEnabled, "Slider binding lost after reset.");
                Invoke(reset);
                Wait(() => !reset.Current.IsEnabled, "Reset did not clear the new hue.");
            }
            Assert.True(tested > 0, "At least one audio endpoint is needed.");
            Select(Named(window!, nameof(SettingsWindow.generalTab)));
            Invoke(Named(window!, nameof(SettingsWindow.saveCloseButton)));
            Assert.True(process.WaitForExit(5000));
            Assert.All(
                new SettingsStore(config).Load().Devices,
                device =>
                    Assert.Equal((0, 0, 0), (device.Hue, device.Saturation, device.Brightness))
            );
        }
        finally
        {
            if (!process.HasExited)
                process.Kill();
            temp.Delete(true);
        }
    }

    [UiFact]
    public void DeviceIconsCanBeImportedResetAndSelectedForBothDirections()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "AudioSwitch.sln")))
            root = root.Parent;
        Assert.NotNull(root);
        var exe = Path.Combine(AppContext.BaseDirectory, "AudioSwitch.exe");
        if (!File.Exists(exe))
            exe = Path.Combine(
                root.FullName,
                "AudioSwitch",
                "bin",
                new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name,
                new DirectoryInfo(AppContext.BaseDirectory).Name,
                "AudioSwitch.exe"
            );
        var temp = Path.Combine(
            Path.GetTempPath(),
            "AudioSwitch.UiTests",
            Guid.NewGuid().ToString("N")
        );
        Directory.CreateDirectory(temp);
        var config = Path.Combine(temp, "settings.json");
        var iconDirectory = Path.Combine(temp, "DeviceIcons");
        var source = Path.Combine(root.FullName, "AudioSwitch", "Assets", "ThumbNormal.png");
        var start = new ProcessStartInfo(exe) { UseShellExecute = false };
        start.Environment["AUDIOSWITCH_TEST_ICON_PATH"] = source;
        foreach (var argument in new[] { "--settings", "--exit-with-settings", "--config", config })
            start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        try
        {
            AutomationElement? window = null;
            Wait(
                () => (window = Window(process.Id, nameof(SettingsWindow))) is not null,
                "Settings did not open."
            );
            var imported = 0;
            var lastTab = nameof(SettingsWindow.playbackTab);
            var lastDirection = Direction.Playback;
            foreach (
                var (direction, tab, list) in new[]
                {
                    (
                        Direction.Playback,
                        nameof(SettingsWindow.playbackTab),
                        nameof(SettingsWindow.playbackDevices)
                    ),
                    (
                        Direction.Recording,
                        nameof(SettingsWindow.recordingTab),
                        nameof(SettingsWindow.recordingDevices)
                    ),
                }
            )
            {
                Select(Named(window!, tab));
                var rows = Named(window!, list)
                    .FindAll(
                        TreeScope.Children,
                        new PropertyCondition(
                            AutomationElement.ControlTypeProperty,
                            ControlType.ListItem
                        )
                    );
                if (rows.Count == 0)
                    continue;
                lastTab = tab;
                lastDirection = direction;
                Select(rows[0]);
                Assert.Equal(
                    $"Default {direction.ToString().ToLowerInvariant()} device at sign-in",
                    Named(window!, nameof(DeviceEditor.startupDefault)).Current.Name
                );
                if (direction == Direction.Recording)
                    Assert.NotNull(Named(window!, nameof(DeviceEditor.startupCommunications)));
                var tray = Named(window!, nameof(DeviceEditor.tray));
                var toggle = (TogglePattern)tray.GetCurrentPattern(TogglePattern.Pattern);
                var sliders = ColorSliders(window!);
                Assert.All(sliders, slider => Assert.True(slider.Current.IsEnabled));
                Assert.All(
                    sliders,
                    slider =>
                    {
                        Assert.False(slider.Current.IsOffscreen);
                        Assert.True(
                            window!.Current.BoundingRectangle.Contains(
                                slider.Current.BoundingRectangle
                            )
                        );
                    }
                );
                toggle.Toggle();
                Wait(
                    () => sliders.All(s => !s.Current.IsEnabled),
                    "System icon mode did not disable colors."
                );
                var preview = Named(window!, nameof(DeviceEditor.preview));
                Assert.StartsWith("Tray icon ", preview.Current.Name);
                Assert.True(preview.Current.IsEnabled);
                toggle.Toggle();
                Wait(
                    () => sliders.All(s => s.Current.IsEnabled),
                    "Volume mode did not restore colors."
                );
                if (direction == Direction.Recording)
                    toggle.Toggle();
                var trayStateBeforeImport = toggle.Current.ToggleState;
                Invoke(Named(window!, nameof(DeviceEditor.browseIcon)));
                Wait(
                    () => Named(window!, nameof(DeviceEditor.resetIcon)).Current.IsEnabled,
                    "Custom icon was not imported."
                );
                Assert.True(tray.Current.IsEnabled);
                Assert.Equal(trayStateBeforeImport, toggle.Current.ToggleState);
                Assert.All(
                    sliders,
                    slider =>
                        Assert.Equal(
                            trayStateBeforeImport == ToggleState.Off,
                            slider.Current.IsEnabled
                        )
                );
                if (trayStateBeforeImport == ToggleState.Off)
                    toggle.Toggle();
                if (imported == 0)
                    Assert.False(Directory.Exists(iconDirectory));

                var capture = new ProcessStartInfo("powershell.exe")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                };
                foreach (
                    var argument in new[]
                    {
                        "-NoProfile",
                        "-ExecutionPolicy",
                        "Bypass",
                        "-File",
                        Path.Combine(root.FullName, "tools", "Capture-Window.ps1"),
                        "-ProcessId",
                        process.Id.ToString(),
                        "-Output",
                        Path.Combine(
                            root.FullName,
                            "artifacts",
                            "device-icon-" + direction.ToString().ToLowerInvariant() + ".png"
                        ),
                    }
                )
                    capture.ArgumentList.Add(argument);
                using (var screenshot = Process.Start(capture)!)
                {
                    Assert.True(screenshot.WaitForExit(10000));
                    Assert.Equal(0, screenshot.ExitCode);
                }
                Invoke(Named(window!, nameof(SettingsWindow.applyButton)));
                imported++;
                Wait(
                    () =>
                        File.Exists(config)
                        && new SettingsStore(config)
                            .Load()
                            .Devices.Count(d => d.CustomIcon.Length > 0) == imported,
                    "Custom icon was not saved."
                );
                Assert.Single(Directory.GetFiles(iconDirectory, "*.png"));
            }
            Assert.True(imported > 0, "At least one audio endpoint is needed for this UI test.");
            Select(Named(window!, lastTab));
            Invoke(Named(window!, nameof(DeviceEditor.resetIcon)));
            Invoke(Named(window!, nameof(SettingsWindow.applyButton)));
            Wait(
                () =>
                    new SettingsStore(config).Load().Devices.Count(d => d.CustomIcon.Length > 0)
                    == imported - 1,
                "Reset icon was not saved."
            );
            var beforeCancel = File.ReadAllText(config);
            var restoredTray = Named(window!, nameof(DeviceEditor.tray));
            Assert.True(restoredTray.Current.IsEnabled);
            ((TogglePattern)restoredTray.GetCurrentPattern(TogglePattern.Pattern)).Toggle();
            var enabledSliders = ColorSliders(window!);
            Assert.All(enabledSliders, slider => Assert.True(slider.Current.IsEnabled));
            Invoke(Named(window!, nameof(DeviceEditor.resetDevice)));
            Invoke(Named(window!, nameof(SettingsWindow.cancelButton)));
            Assert.True(process.WaitForExit(5000));
            Assert.Equal(beforeCancel, File.ReadAllText(config));

            using var reopened = Process.Start(start)!;
            try
            {
                Wait(
                    () => (window = Window(reopened.Id, nameof(SettingsWindow))) is not null,
                    "Settings did not reopen."
                );
                Select(Named(window!, lastTab));
                var saved = new SettingsStore(config).Load();
                var device = Assert.Single(saved.Devices, d => d.Direction == lastDirection);
                Assert.True(device.UseDeviceIconInTray);
                Invoke(Named(window!, nameof(DeviceEditor.resetDevice)));
                Assert.Equal(beforeCancel, File.ReadAllText(config));
                Invoke(Named(window!, nameof(SettingsWindow.applyButton)));
                Wait(
                    () => new SettingsStore(config).Load().ForDevice(device.Id) is null,
                    "Apply did not remove the reset device preferences."
                );
                var customName = Named(window!, nameof(DeviceEditor.customName));
                ((TogglePattern)customName.GetCurrentPattern(TogglePattern.Pattern)).Toggle();
                (
                    (ValuePattern)
                        Named(window!, nameof(DeviceEditor.customNameInput))
                            .GetCurrentPattern(ValuePattern.Pattern)
                ).SetValue("Saved with main buttons");
                Invoke(Named(window!, nameof(SettingsWindow.saveCloseButton)));
                Assert.True(reopened.WaitForExit(5000));
                Assert.Equal(
                    "Saved with main buttons",
                    new SettingsStore(config).Load().ForDevice(device.Id)?.CustomName
                );
            }
            finally
            {
                if (!reopened.HasExited)
                {
                    reopened.Kill();
                    reopened.WaitForExit(5000);
                }
            }
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill();
                process.WaitForExit(5000);
            }
            Directory.Delete(temp, true);
        }
    }
}
