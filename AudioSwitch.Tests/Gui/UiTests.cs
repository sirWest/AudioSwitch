using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using AudioSwitch.Core.Audio;
using AudioSwitch.Core.Settings;
using AudioSwitch.Flyout;
using AudioSwitch.Osd;
using AudioSwitch.Settings;
using Xunit;

namespace AudioSwitch.Tests;

public sealed partial class UiTests
{
    private static Process StartSettingsEditor(string config)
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
    public void TrayDesignMenuAppliesAndCancels()
    {
        var temp = Directory.CreateTempSubdirectory("AudioSwitch.TrayDesign");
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
            var design = Named(window!, nameof(SettingsWindow.trayDesign));
            Assert.False(design.Current.IsOffscreen);
            var selection = (SelectionPattern)design.GetCurrentPattern(SelectionPattern.Pattern);
            Assert.Equal("Classic", selection.Current.GetSelection().Single().Current.Name);
            Choose(design, "Cone");
            Choose(design, "Two-way");
            Choose(design, "Bold cone");
            Assert.Equal(TrayDesign.Classic, new SettingsStore(config).Load().TrayDesign);
            Invoke(Named(window!, nameof(SettingsWindow.applyButton)));
            Wait(
                () => new SettingsStore(config).Load().TrayDesign == TrayDesign.BoldCone,
                "Tray design was not applied."
            );
            Choose(design, "Classic");
            Invoke(Named(window!, nameof(SettingsWindow.cancelButton)));
            Assert.True(process.WaitForExit(5000));
            Assert.Equal(TrayDesign.BoldCone, new SettingsStore(config).Load().TrayDesign);
        }
        finally
        {
            if (!process.HasExited)
                process.Kill();
            temp.Delete(true);
        }
    }

    [UiFact]
    public void AutomaticUpdatesRequireChecksAndAboutShowsEmbeddedNotes()
    {
        var temp = Directory.CreateTempSubdirectory("AudioSwitch.Updates");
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
            var checks = (TogglePattern)
                Named(window!, nameof(SettingsWindow.checkForUpdates))
                    .GetCurrentPattern(TogglePattern.Pattern);
            var automatic = Find(window!, ControlType.CheckBox, "Update automatically");
            var toggle = (TogglePattern)automatic.GetCurrentPattern(TogglePattern.Pattern);
            Assert.False(automatic.Current.IsEnabled);
            Assert.Equal(ToggleState.Off, toggle.Current.ToggleState);
            checks.Toggle();
            Wait(() => automatic.Current.IsEnabled, "Update automatically stayed disabled.");
            toggle.Toggle();
            checks.Toggle();
            Wait(() => !automatic.Current.IsEnabled, "Update automatically stayed enabled.");
            Select(Named(window!, nameof(SettingsWindow.aboutTab)));
            using var notes = new StreamReader(
                typeof(App).Assembly.GetManifestResourceStream("AudioSwitch.CHANGELOG.txt")!
            );
            Assert.Equal(
                notes.ReadToEnd().Trim(),
                Named(window!, nameof(SettingsWindow.releaseNotes)).Current.Name
            );
            Invoke(Named(window!, nameof(SettingsWindow.saveCloseButton)));
            Assert.True(process.WaitForExit(5000));
            var saved = new SettingsStore(config).Load();
            Assert.False(saved.CheckForUpdates);
            Assert.True(saved.UpdateAutomatically);
        }
        finally
        {
            if (!process.HasExited)
                process.Kill();
            temp.Delete(true);
        }
    }

    [LibraryImport("user32.dll")]
    private static partial nint GetForegroundWindow();

    [LibraryImport(
        "user32.dll",
        EntryPoint = "FindWindowExW",
        StringMarshalling = StringMarshalling.Utf16
    )]
    private static partial nint FindWindowEx(
        nint parent,
        nint after,
        string? className,
        string title
    );

    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(nint window, out uint process);

    [LibraryImport("user32.dll", EntryPoint = "PostMessageA")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PostMessage(nint window, uint message, nint wParam, nint lParam);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowPos(
        nint window,
        nint after,
        int x,
        int y,
        int width,
        int height,
        uint flags
    );

    [StructLayout(LayoutKind.Sequential)]
    private struct ScreenBounds
    {
        public int Left,
            Top,
            Right,
            Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public ScreenBounds Monitor,
            Work;
        public uint Flags;
    }

    [LibraryImport("user32.dll")]
    private static partial nint MonitorFromWindow(nint window, uint flags);

    [LibraryImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetMonitorInfo(nint monitor, ref MonitorInfo info);

    private static AutomationElement? Window(int process, string id) =>
        AutomationElement.RootElement.FindFirst(
            TreeScope.Children,
            new AndCondition(
                new PropertyCondition(AutomationElement.ProcessIdProperty, process),
                new PropertyCondition(AutomationElement.AutomationIdProperty, id)
            )
        );

    // These tests drive a separate process. WPF exposes x:Name as the automation ID.
    private static AutomationElement Named(AutomationElement parent, string id) =>
        WaitForControl(
            parent,
            new PropertyCondition(AutomationElement.AutomationIdProperty, id),
            id
        );

    // Context menus and popups have their own windows outside the owner's automation tree.
    private static AutomationElement PopupControl(int process, string id) =>
        WaitForControl(
            AutomationElement.RootElement,
            new AndCondition(
                new PropertyCondition(AutomationElement.ProcessIdProperty, process),
                new PropertyCondition(AutomationElement.AutomationIdProperty, id)
            ),
            id
        );

    private static AutomationElement WaitForControl(
        AutomationElement parent,
        Condition condition,
        string description
    )
    {
        AutomationElement? element = null;
        Wait(
            () => (element = parent.FindFirst(TreeScope.Descendants, condition)) is not null,
            $"Missing control: {description}"
        );
        return element!;
    }

    private static AutomationElement[] ColorSliders(AutomationElement window) =>
        [
            Named(window, nameof(DeviceEditor.hue)),
            Named(window, nameof(DeviceEditor.saturation)),
            Named(window, nameof(DeviceEditor.brightness)),
        ];

    private static AutomationElement Find(
        AutomationElement parent,
        ControlType type,
        string? name = null
    )
    {
        Condition condition = new PropertyCondition(AutomationElement.ControlTypeProperty, type);
        if (name is not null)
        {
            condition = new AndCondition(
                condition,
                new PropertyCondition(AutomationElement.NameProperty, name)
            );
        }

        return WaitForControl(parent, condition, $"{type.ProgrammaticName}: {name}");
    }

    private static void Select(AutomationElement element) =>
        ((SelectionItemPattern)element.GetCurrentPattern(SelectionItemPattern.Pattern)).Select();

    private static void Invoke(AutomationElement element) =>
        ((InvokePattern)element.GetCurrentPattern(InvokePattern.Pattern)).Invoke();

    private static void Choose(AutomationElement combo, string name)
    {
        ((ExpandCollapsePattern)combo.GetCurrentPattern(ExpandCollapsePattern.Pattern)).Expand();
        Select(Find(combo, ControlType.ListItem, name));
        ((ExpandCollapsePattern)combo.GetCurrentPattern(ExpandCollapsePattern.Pattern)).Collapse();
    }

    private static void Wait(Func<bool> condition, string message)
    {
        var stopwatch = Stopwatch.StartNew();
        while (stopwatch.Elapsed < TimeSpan.FromSeconds(10))
        {
            if (condition())
            {
                return;
            }

            Thread.Sleep(100);
        }

        throw new TimeoutException(message);
    }

    [UiFact]
    public void FlyoutReceivesFocusWithoutSelectingADeviceOnOpenAndReopen()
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
        new SettingsStore(Path.Combine(temp, "settings.json")).Save(
            new AppSettings { DefaultDeviceGroup = DeviceGroup.Both }
        );
        var start = new ProcessStartInfo(exe) { UseShellExecute = false };
        start.ArgumentList.Add("--show");
        start.ArgumentList.Add("--config");
        start.ArgumentList.Add(Path.Combine(temp, "settings.json"));
        using var process = Process.Start(start)!;
        try
        {
            AutomationElement? flyout = null;
            Wait(
                () => (flyout = Window(process.Id, nameof(FlyoutWindow))) is not null,
                "Flyout did not appear."
            );
            void AssertFocus()
            {
                Wait(
                    () => GetForegroundWindow() == flyout!.Current.NativeWindowHandle,
                    "Flyout did not become the foreground window without device selection."
                );
                Wait(
                    () => AutomationElement.FocusedElement?.Current.ProcessId == process.Id,
                    "Flyout did not receive keyboard focus without device selection."
                );
            }

            AssertFocus();
            void AssertBothGroups()
            {
                var playbackBounds = System.Windows.Rect.Empty;
                var recordingBounds = System.Windows.Rect.Empty;
                // Focus arrives before the opening animation finishes moving/clipping the window.
                Wait(
                    () =>
                    {
                        var playback = Find(
                            flyout!,
                            ControlType.ListItem,
                            "Playback"
                        ).Current.BoundingRectangle;
                        var recording = Find(
                            flyout!,
                            ControlType.ListItem,
                            "Recording"
                        ).Current.BoundingRectangle;
                        var stable =
                            playback.Width > 0
                            && playback.Height > 0
                            && recording.Width > 0
                            && recording.Height > 0
                            && playback == playbackBounds
                            && recording == recordingBounds;
                        playbackBounds = playback;
                        recordingBounds = recording;
                        return stable;
                    },
                    "Flyout group headings did not finish layout and animation."
                );
                Assert.True(
                    playbackBounds.Top < recordingBounds.Top,
                    $"Playback bounds: {playbackBounds}; recording bounds: {recordingBounds}"
                );
            }
            AssertBothGroups();
            nint tray = 0;
            while ((tray = FindWindowEx(0, tray, null, "AudioSwitch messages")) != 0)
            {
                GetWindowThreadProcessId(tray, out var owner);
                if (owner == process.Id)
                {
                    break;
                }
            }

            Assert.NotEqual(0, tray);
            for (var attempt = 0; attempt < 2; attempt++)
            {
                // Exercise the tray callback without switching the default audio device.
                Assert.True(PostMessage(tray, 0x8001, 0, 0x400));
                Wait(
                    () => Window(process.Id, nameof(FlyoutWindow)) is null,
                    "Tray toggle did not hide the flyout."
                );
                Assert.True(PostMessage(tray, 0x8001, 0, 0x400));
                Wait(
                    () => (flyout = Window(process.Id, nameof(FlyoutWindow))) is not null,
                    "Tray toggle did not reopen the flyout."
                );
                AssertFocus();
                AssertBothGroups();
            }

            Assert.True(PostMessage(tray, 0x8001, 0, 0x400));
            Wait(
                () => Window(process.Id, nameof(FlyoutWindow)) is null,
                "Flyout did not hide before opening the tray menu."
            );
            Assert.True(PostMessage(tray, 0x8001, 0, 0x7b));
            Invoke(PopupControl(process.Id, nameof(Direction.Playback)));
            Wait(
                () => (flyout = Window(process.Id, nameof(FlyoutWindow))) is not null,
                "Tray menu did not open the flyout."
            );
            AssertFocus();
            Assert.Equal("Playback", Named(flyout!, nameof(FlyoutWindow.title)).Current.Name);
            Assert.Null(
                flyout!.FindFirst(
                    TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.NameProperty, "Recording")
                )
            );
            Assert.True(PostMessage(tray, 0x8001, 0, 0x400));
            Wait(
                () => Window(process.Id, nameof(FlyoutWindow)) is null,
                "Playback flyout did not hide."
            );
            Assert.True(PostMessage(tray, 0x8001, 0, 0x7b));
            Invoke(PopupControl(process.Id, nameof(Direction.Recording)));
            Wait(
                () => (flyout = Window(process.Id, nameof(FlyoutWindow))) is not null,
                "Recording flyout did not appear."
            );
            Assert.Equal("Recording", Named(flyout!, nameof(FlyoutWindow.title)).Current.Name);
            Assert.Null(
                flyout!.FindFirst(
                    TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.NameProperty, "Playback")
                )
            );
            Assert.True(PostMessage(tray, 0x8001, 0, 0x400));
            Wait(
                () => Window(process.Id, nameof(FlyoutWindow)) is null,
                "Recording flyout did not hide."
            );
            Assert.True(PostMessage(tray, 0x8001, 0, 0x400));
            Wait(
                () => (flyout = Window(process.Id, nameof(FlyoutWindow))) is not null,
                "Combined flyout did not reopen."
            );
            AssertBothGroups();

            // Rebuilding either group must retain its heading and an empty-state row,
            // without selecting a device as a side effect of clearing the list.
            var devices = ReadAudioDevices();
            var defaults = devices
                .Where(device => device.Multimedia)
                .ToDictionary(device => device.Direction, device => device.Id);
            var profileStore = new SettingsStore(Path.Combine(temp, "settings.json"));
            var profile = profileStore.Load();
            profile.Devices = devices
                .Select(device => new DeviceSettings
                {
                    Id = device.Id,
                    Direction = device.Direction,
                    Hidden = true,
                })
                .ToList();

            foreach (
                var group in new[] { DeviceGroup.Both, DeviceGroup.Playback, DeviceGroup.Recording }
            )
            {
                profile.DefaultDeviceGroup = group;
                profileStore.Save(profile);
                var emptyMessage =
                    group == DeviceGroup.Both
                        ? "No visible recording devices"
                        : "No visible audio devices";
                Wait(
                    () =>
                        flyout!.FindFirst(
                            TreeScope.Descendants,
                            new PropertyCondition(AutomationElement.NameProperty, emptyMessage)
                        )
                            is not null,
                    "The empty device group did not refresh."
                );
                var heading = group == DeviceGroup.Recording ? "Recording" : "Playback";
                Wait(
                    () =>
                        flyout!.FindFirst(
                            TreeScope.Descendants,
                            new PropertyCondition(AutomationElement.NameProperty, heading)
                        )
                            is not null,
                    "The device group heading did not refresh."
                );
                if (group == DeviceGroup.Both)
                {
                    AssertBothGroups();
                    Assert.NotNull(
                        Find(flyout!, ControlType.ListItem, "No visible playback devices")
                    );
                }
            }

            var refreshedDefaults = ReadAudioDevices()
                .Where(device => device.Multimedia)
                .ToDictionary(device => device.Direction, device => device.Id);
            foreach (var direction in Enum.GetValues<Direction>())
            {
                Assert.Equal(
                    defaults.GetValueOrDefault(direction),
                    refreshedDefaults.GetValueOrDefault(direction)
                );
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

    private static AudioDevice[] ReadAudioDevices()
    {
        AudioDevice[] devices = [];
        Exception? failure = null;
        // Use a fresh COM apartment so UI Automation's error state cannot leak into audio calls.
        var thread = new Thread(() =>
        {
            try
            {
                using var audio = new AudioService();
                devices = Enum.GetValues<Direction>()
                    .SelectMany(direction => audio.List(direction))
                    .ToArray();
            }
            catch (Exception exception)
            {
                failure = exception;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        }

        return devices;
    }

    [UiFact]
    public void SettingsTabsAndOsdPreviewsWorkInActualWpfProcess()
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
        var start = new ProcessStartInfo(exe) { UseShellExecute = false };
        start.ArgumentList.Add("--settings");
        start.ArgumentList.Add("--exit-with-settings");
        start.ArgumentList.Add("--config");
        start.ArgumentList.Add(config);
        using var process = Process.Start(start)!;
        try
        {
            AutomationElement? settings = null;
            Wait(
                () => (settings = Window(process.Id, nameof(SettingsWindow))) is not null,
                "Settings window did not appear."
            );
            var transform = (TransformPattern)settings!.GetCurrentPattern(TransformPattern.Pattern);
            Assert.False(transform.Current.CanResize);
            var lastOption = Named(settings, nameof(SettingsWindow.volumeScroll));
            Assert.False(lastOption.Current.IsOffscreen);
            Assert.True(
                lastOption.Current.BoundingRectangle.Bottom
                    < Named(
                        settings,
                        nameof(SettingsWindow.applyButton)
                    ).Current.BoundingRectangle.Top
            );
            var appearance = Named(settings!, nameof(SettingsWindow.theme));
            var group = Named(settings!, nameof(SettingsWindow.deviceGroup));
            Assert.Equal(
                "Playback",
                ((SelectionPattern)group.GetCurrentPattern(SelectionPattern.Pattern))
                    .Current.GetSelection()
                    .Single()
                    .Current.Name
            );
            Choose(group, "Both");
            Assert.Equal(
                "System",
                ((SelectionPattern)appearance.GetCurrentPattern(SelectionPattern.Pattern))
                    .Current.GetSelection()
                    .Single()
                    .Current.Name
            );
            Choose(appearance, "Dark");
            Choose(appearance, "Light");
            Assert.False(File.Exists(config), "Previewing a theme unexpectedly saved settings.");
            var modifiers = Named(settings!, nameof(SettingsWindow.scrollPicker));
            Invoke(modifiers);

            var ctrl = (TogglePattern)
                PopupControl(process.Id, nameof(ScrollModifierPicker.controlKey))
                    .GetCurrentPattern(TogglePattern.Pattern);
            ctrl.Toggle();
            Assert.Equal(ToggleState.On, ctrl.Current.ToggleState);
            var shift = (TogglePattern)
                PopupControl(process.Id, nameof(ScrollModifierPicker.shiftKey))
                    .GetCurrentPattern(TogglePattern.Pattern);
            shift.Toggle();
            Assert.Equal(ToggleState.On, shift.Current.ToggleState);
            Invoke(modifiers);
            foreach (
                var tab in new[]
                {
                    nameof(SettingsWindow.generalTab),
                    nameof(SettingsWindow.playbackTab),
                    nameof(SettingsWindow.recordingTab),
                    nameof(SettingsWindow.pairsTab),
                    nameof(SettingsWindow.hotkeysTab),
                    nameof(SettingsWindow.osdTab),
                }
            )
            {
                Select(Named(settings!, tab));
                if (
                    tab
                    is nameof(SettingsWindow.playbackTab)
                        or nameof(SettingsWindow.recordingTab)
                        or nameof(SettingsWindow.pairsTab)
                )
                {
                    continue;
                }

                var bars = settings!.FindAll(
                    TreeScope.Descendants,
                    new PropertyCondition(
                        AutomationElement.ControlTypeProperty,
                        ControlType.ScrollBar
                    )
                );
                Assert.All(
                    bars.Cast<AutomationElement>(),
                    bar => Assert.True(bar.Current.IsOffscreen)
                );
            }

            Select(Named(settings!, nameof(SettingsWindow.playbackTab)));
            var deviceList = Named(settings!, nameof(SettingsWindow.playbackDevices));
            var deviceRows = deviceList.FindAll(
                TreeScope.Children,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem)
            );
            if (deviceRows.Count > 0)
            {
                Select(deviceRows[deviceRows.Count - 1]);
                var sliders = ColorSliders(settings!);
                var values = new[] { 210d, 75d, -20d };
                for (var i = 0; i < sliders.Length; i++)
                {
                    var range = (RangeValuePattern)
                        sliders[i].GetCurrentPattern(RangeValuePattern.Pattern);
                    range.SetValue(values[i]);
                    Assert.Equal(values[i], range.Current.Value);
                }

                var iconPreview = Named(settings!, nameof(DeviceEditor.preview));
                Assert.StartsWith("Tray icon ", iconPreview.Current.Name);
                Assert.False(iconPreview.Current.IsOffscreen);
                Assert.True(
                    settings.Current.BoundingRectangle.Contains(
                        iconPreview.Current.BoundingRectangle
                    )
                );
                Assert.True(
                    iconPreview.Current.BoundingRectangle.Bottom
                        <= sliders[0].Current.BoundingRectangle.Top
                );

                Assert.Null(
                    settings!.FindFirst(
                        TreeScope.Descendants,
                        new AndCondition(
                            new PropertyCondition(
                                AutomationElement.ControlTypeProperty,
                                ControlType.Button
                            ),
                            new PropertyCondition(AutomationElement.NameProperty, "Save device")
                        )
                    )
                );
                var resetDevice = Named(settings, nameof(DeviceEditor.resetDevice));
                Assert.False(resetDevice.Current.IsOffscreen);
                Assert.True(
                    resetDevice.Current.BoundingRectangle.Bottom
                        < iconPreview.Current.BoundingRectangle.Top
                );
                (
                    (TogglePattern)
                        Named(settings!, nameof(DeviceEditor.customName))
                            .GetCurrentPattern(TogglePattern.Pattern)
                ).Toggle();
                (
                    (ValuePattern)
                        Named(settings!, nameof(DeviceEditor.customNameInput))
                            .GetCurrentPattern(ValuePattern.Pattern)
                ).SetValue("000 Custom OSD device");
            }

            Select(Named(settings!, nameof(SettingsWindow.osdTab)));
            Invoke(Named(settings!, nameof(SettingsWindow.devicePreview)));
            if (deviceRows.Count > 0)
            {
                var deviceOsd = Window(process.Id, nameof(OsdWindow))!;
                Assert.NotNull(Find(deviceOsd, ControlType.Text, "000 Custom OSD device"));
                Select(Named(settings!, nameof(SettingsWindow.playbackTab)));
                var sortedRows = Named(settings!, nameof(SettingsWindow.playbackDevices))
                    .FindAll(
                        TreeScope.Children,
                        new PropertyCondition(
                            AutomationElement.ControlTypeProperty,
                            ControlType.ListItem
                        )
                    );
                Assert.NotNull(Find(sortedRows[0], ControlType.Text, "000 Custom OSD device"));
                Select(Named(settings!, nameof(SettingsWindow.osdTab)));
            }

            Wait(
                () => Window(process.Id, nameof(OsdWindow)) is not null,
                "Entering the OSD tab did not show a preview."
            );
            var combo = Named(settings!, nameof(SettingsWindow.skins));
            foreach (
                var skin in Environment.GetEnvironmentVariable("AUDIOSWITCH_TEST_SKINS") == "1"
                    ? Directory
                        .GetDirectories(Path.Combine(Path.GetDirectoryName(exe)!, "Skins"))
                        .Select(Path.GetFileName)
                    : ["Default"]
            )
            {
                (
                    (ExpandCollapsePattern)combo.GetCurrentPattern(ExpandCollapsePattern.Pattern)
                ).Expand();
                AutomationElement? item = null;
                Wait(
                    () =>
                    {
                        item = combo.FindFirst(
                            TreeScope.Descendants,
                            new PropertyCondition(AutomationElement.NameProperty, skin)
                        );
                        return item is not null;
                    },
                    "Missing skin " + skin
                );
                Select(item!);
                (
                    (ExpandCollapsePattern)combo.GetCurrentPattern(ExpandCollapsePattern.Pattern)
                ).Collapse();
                Invoke(Named(settings!, nameof(SettingsWindow.volumePreview)));
                Wait(
                    () =>
                        Window(process.Id, nameof(OsdWindow)) is { } osd
                        && osd.Current.BoundingRectangle.Width > 20,
                    "Preview failed for " + skin
                );
                Invoke(Named(settings!, nameof(SettingsWindow.mutePreview)));
                Invoke(Named(settings!, nameof(SettingsWindow.devicePreview)));
            }

            Select(Named(settings!, nameof(SettingsWindow.generalTab)));
            Wait(
                () => Window(process.Id, nameof(OsdWindow)) is null,
                "Leaving the OSD tab did not hide the preview."
            );
            Select(Named(settings!, nameof(SettingsWindow.osdTab)));
            var preview = Window(process.Id, nameof(OsdWindow))!;
            var before = preview.Current.BoundingRectangle;
            Assert.True(
                SetWindowPos(
                    preview.Current.NativeWindowHandle,
                    0,
                    (int)before.Left + 35,
                    (int)before.Top + 30,
                    0,
                    0,
                    0x15
                )
            );
            Wait(
                () => Math.Abs(preview.Current.BoundingRectangle.Left - before.Left) > 5,
                "OSD did not move."
            );
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            Assert.True(
                GetMonitorInfo(MonitorFromWindow(preview.Current.NativeWindowHandle, 2), ref info)
            );
            var bounds = preview.Current.BoundingRectangle;
            var taskbarX = (info.Monitor.Left + info.Monitor.Right - (int)bounds.Width) / 2;
            var taskbarY = info.Monitor.Bottom - (int)bounds.Height;
            if (info.Work.Top > info.Monitor.Top)
            {
                taskbarY = info.Monitor.Top;
            }
            else if (info.Work.Left > info.Monitor.Left)
            {
                taskbarX = info.Monitor.Left;
            }
            else if (info.Work.Right < info.Monitor.Right)
            {
                taskbarX = info.Monitor.Right - (int)bounds.Width;
            }

            Assert.True(
                SetWindowPos(preview.Current.NativeWindowHandle, 0, taskbarX, taskbarY, 0, 0, 0x15)
            );
            Wait(
                () => Math.Abs(preview.Current.BoundingRectangle.Top - taskbarY) <= 2,
                "OSD did not move onto the taskbar area."
            );
            Invoke(Named(settings!, nameof(SettingsWindow.volumePreview)));
            Select(Named(settings!, nameof(SettingsWindow.generalTab)));
            Wait(
                () => Window(process.Id, nameof(OsdWindow)) is null,
                "OSD did not hide before position check."
            );
            Select(Named(settings!, nameof(SettingsWindow.osdTab)));
            Wait(
                () => Window(process.Id, nameof(OsdWindow)) is not null,
                "OSD did not reopen for position check."
            );
            Assert.InRange(Math.Abs(preview.Current.BoundingRectangle.Left - taskbarX), 0, 2);
            Assert.InRange(Math.Abs(preview.Current.BoundingRectangle.Top - taskbarY), 0, 2);
            Invoke(Named(settings!, nameof(SettingsWindow.applyButton)));
            Wait(() => File.Exists(config), "Apply did not persist settings.");
            var saved = new SettingsStore(config).Load();
            if (deviceRows.Count > 0)
            {
                var colored = Assert.Single(
                    saved.Devices,
                    device => device.CustomName == "000 Custom OSD device"
                );
                Assert.Equal(210, colored.Hue);
                Assert.Equal(75, colored.Saturation);
                Assert.Equal(-20, colored.Brightness);
            }
            Assert.Equal(AppTheme.Light, saved.Theme);
            Assert.Equal(DeviceGroup.Both, saved.DefaultDeviceGroup);
            Assert.Equal(ScrollKeys.LWin | ScrollKeys.Control | ScrollKeys.Shift, saved.ScrollKeys);
            Assert.InRange(Math.Abs(saved.Osd.Left - preview.Current.BoundingRectangle.Left), 0, 2);
            Assert.InRange(Math.Abs(saved.Osd.Top - preview.Current.BoundingRectangle.Top), 0, 2);
            var savedText = File.ReadAllText(config);
            Select(Named(settings!, nameof(SettingsWindow.generalTab)));
            Choose(Named(settings!, nameof(SettingsWindow.theme)), "Dark");
            Invoke(Named(settings!, nameof(SettingsWindow.cancelButton)));
            Assert.True(process.WaitForExit(5000), "Tray did not shut down cleanly.");
            Assert.Equal(savedText, File.ReadAllText(config));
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
