using System.Diagnostics;
using System.IO;
using System.Windows.Automation;
using AudioSwitch.Core.Settings;
using AudioSwitch.Settings;
using Xunit;

namespace AudioSwitch.Tests;

public sealed partial class UiTests
{
    [UiFact]
    public void HotkeyEditorShowsRelevantOptionsPreservesUnavailableDevicesAndScrolls()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "AudioSwitch.sln")))
        {
            root = root.Parent;
        }
        Assert.NotNull(root);
        var configuration = new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name;
        var exe = Path.Combine(
            root.FullName,
            "AudioSwitch",
            "bin",
            configuration,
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
        var seed = new AppSettings
        {
            Hotkeys = Enumerable
                .Range(0, 16)
                .Select(i => new HotkeySettings
                {
                    Name = $"Shortcut {i}",
                    VirtualKey = 112 + i,
                    Modifiers = 6,
                })
                .ToList(),
        };
        seed.Hotkeys[0].Function = HotkeyAction.SelectAudioDevices;
        seed.Hotkeys[0].Playback = new()
        {
            DeviceId = "unavailable-test-output",
            DeviceName = "Test headphones",
        };
        seed.Hotkeys[0].Recording = new() { MuteOthers = true };
        new SettingsStore(config).Save(seed);
        var start = new ProcessStartInfo(exe) { UseShellExecute = false };
        foreach (var argument in new[] { "--settings", "--exit-with-settings", "--config", config })
        {
            start.ArgumentList.Add(argument);
        }
        using var process = Process.Start(start)!;
        try
        {
            AutomationElement? settings = null;
            Wait(
                () => (settings = Window(process.Id, nameof(SettingsWindow))) is not null,
                "Settings did not appear."
            );
            Select(Named(settings!, nameof(SettingsWindow.hotkeysTab)));
            var grid = Named(settings!, nameof(SettingsWindow.hotkeyGrid));
            var scroll = (ScrollPattern)grid.GetCurrentPattern(ScrollPattern.Pattern);
            Assert.True(scroll.Current.VerticallyScrollable);
            var row = Find(grid, ControlType.DataItem);
            Select(row);
            Invoke(Named(settings!, nameof(SettingsWindow.editHotkey)));
            AutomationElement? editor = null;
            AutomationElement? Editor() =>
                settings!.FindFirst(
                    TreeScope.Descendants,
                    new AndCondition(
                        new PropertyCondition(
                            AutomationElement.ControlTypeProperty,
                            ControlType.Window
                        ),
                        new PropertyCondition(
                            AutomationElement.AutomationIdProperty,
                            nameof(HotkeyEditorWindow)
                        )
                    )
                ) ?? Window(process.Id, nameof(HotkeyEditorWindow));
            Wait(() => (editor = Editor()) is not null, "Hotkey editor did not appear.");
            Assert.Equal("Edit hotkey", editor!.Current.Name);
            var playback = Named(
                Named(editor!, nameof(HotkeyEditorWindow.playback)),
                nameof(HotkeyDeviceEditor.deviceChoice)
            );
            Assert.Contains(
                "Test headphones (unavailable)",
                ((SelectionPattern)playback.GetCurrentPattern(SelectionPattern.Pattern))
                    .Current.GetSelection()
                    .Single()
                    .Current.Name
            );
            var muteAll = Named(
                Named(editor!, nameof(HotkeyEditorWindow.recording)),
                nameof(HotkeyDeviceEditor.others)
            );
            Assert.Equal(
                ToggleState.On,
                ((TogglePattern)muteAll.GetCurrentPattern(TogglePattern.Pattern))
                    .Current
                    .ToggleState
            );
            var action = Named(editor!, nameof(HotkeyEditorWindow.action));
            Assert.True(
                playback.Current.BoundingRectangle.Left > action.Current.BoundingRectangle.Right
            );
            var pairWidth = editor!.Current.BoundingRectangle.Width;
            Choose(action, "Playback volume up");
            Assert.True(playback.Current.IsOffscreen);
            Wait(
                () => editor.Current.BoundingRectangle.Width < pairWidth,
                "Simple editor did not shrink."
            );
            Choose(action, "Select audio devices");
            playback = Named(
                Named(editor!, nameof(HotkeyEditorWindow.playback)),
                nameof(HotkeyDeviceEditor.deviceChoice)
            );
            Assert.False(playback.Current.IsOffscreen);
            Wait(
                () => editor.Current.BoundingRectangle.Width >= pairWidth,
                "Device editor did not expand."
            );
            Assert.True(
                playback.Current.BoundingRectangle.Left > action.Current.BoundingRectangle.Right
            );
            var monitor = new MonitorInfo
            {
                Size = System.Runtime.InteropServices.Marshal.SizeOf<MonitorInfo>(),
            };
            Assert.True(
                GetMonitorInfo(MonitorFromWindow(editor.Current.NativeWindowHandle, 2), ref monitor)
            );
            var editorBounds = editor.Current.BoundingRectangle;
            Assert.True(
                editorBounds.Left >= monitor.Work.Left && editorBounds.Right <= monitor.Work.Right
            );
            Assert.True(
                editorBounds.Top >= monitor.Work.Top && editorBounds.Bottom <= monitor.Work.Bottom
            );
            Choose(
                Named(
                    Named(editor!, nameof(HotkeyEditorWindow.playback)),
                    nameof(HotkeyDeviceEditor.muteChoice)
                ),
                "Unmute"
            );
            Invoke(Named(editor!, nameof(HotkeyEditorWindow.saveButton)));
            Wait(() => Editor() is null, "Editor did not close.");
            Invoke(Named(settings!, nameof(SettingsWindow.duplicateHotkey)));
            Wait(() => (editor = Editor()) is not null, "Duplicate editor did not appear.");
            Assert.Equal("Add hotkey", editor!.Current.Name);
            Invoke(Named(editor!, nameof(HotkeyEditorWindow.saveButton)));
            Assert.Equal(
                "Choose a shortcut.",
                Named(editor!, nameof(HotkeyEditorWindow.warning)).Current.Name
            );
            Invoke(Named(editor!, nameof(HotkeyEditorWindow.cancelButton)));
            Invoke(Named(settings!, nameof(SettingsWindow.saveCloseButton)));
            Assert.True(process.WaitForExit(10000));
            var saved = new SettingsStore(config).Load();
            Assert.Equal(16, saved.Hotkeys.Count);
            Assert.Equal("unavailable-test-output", saved.Hotkeys[0].Playback.DeviceId);
            Assert.Equal(HotkeyMuteAction.Unmute, saved.Hotkeys[0].Playback.MuteAction);
            Assert.True(saved.Hotkeys[0].Recording.MuteOthers);
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(5000);
            }
            Directory.Delete(temp, recursive: true);
        }
    }
}
