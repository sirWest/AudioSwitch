# Contributing to AudioSwitch

## Getting Started

Install the .NET 11 SDK on Windows, open `AudioSwitch.sln`, and build the solution.
Use an isolated profile while developing the UI:

```powershell
dotnet run --project AudioSwitch -- --settings --config ./artifacts/development.json --exit-with-settings
```

This leaves the normal profile and sign-in registration alone. Audio commands
still operate on the current Windows audio session.

## Code Organization

- `AudioSwitch/App.cs` owns startup, shutdown and error handling. `App.Commands.cs` connects tray and hotkey actions; `App.Settings.cs` owns settings reloads and saves.
- `AudioSwitch/Flyout` contains the device window, volume thumb and VU meter. XAML defines layout and styles; the window's partial files separate input and audio subscriptions from its show/hide lifecycle.
- `AudioSwitch/Settings` contains the settings window, device controls, hotkey editor and modifier picker. XAML defines their controls and bindings; the settings window's partial files group device editing, hotkeys and OSD previews. All tabs edit one draft; Apply commits it through the app.
- `AudioSwitch/Osd` contains the OSD window, rendering and skin lookup.
- `AudioSwitch/Input` contains global shortcuts and their display converter.
- `AudioSwitch/Shell` contains the tray icon, sign-in registration and native window integration. Native declarations, backdrops, positioning and animation are grouped in separate partial files.
- `AudioSwitch/Imaging` contains shared image loading and tray icon rendering.
- `AudioSwitch.Core/Audio` exposes device operations, endpoint monitoring and audio models.
- `AudioSwitch.Core/Settings` contains settings models, validation, atomic persistence and legacy XML migration.
- `AudioSwitch.Core/CoreAudio` owns native COM interfaces and their lifetime wrappers, including default-device policy. Keep vtable order, marshaling and license notices intact.
- `AudioSwitch.Core/Placement` contains display-independent window geometry.
- `AudioSwitch.Cli/Program.cs` loads the profile and translates errors to exit codes. Its partial files group command dispatch, argument parsing and legacy aliases.
- `AudioSwitch.Tests` groups core tests, GUI tests, Windows integration tests and test attributes into corresponding folders.

UI work belongs in the WPF project; shared audio and persistence code belongs in
Core. Keep COM ownership explicit, unsubscribe callbacks before releasing native
objects, and marshal UI changes back to the WPF dispatcher. Avoid adding work to
the low-level mouse hook; defer it to the dispatcher as the existing code does.

## Style and Validation

Follow `.editorconfig`: four-space C# indentation, braces around control-flow
bodies, one statement per line, and conventional C# names. Keep simple properties
compact. Use comments for lifetime rules, Windows quirks and non-obvious intent.
Keep changes focused and add regression tests when behavior changes. Use short methods
to name meaningful steps, not to wrap single expressions without adding clarity.
Partial files group responsibilities of one window or entry point; they are not separate services.

CSharpier is pinned in `.config/dotnet-tools.json`. Rider's CSharpier plugin uses
that local tool, so format-on-save and command-line formatting agree. Restore it
once after cloning, then format or check the source:

```powershell
dotnet tool restore
dotnet csharpier format .
dotnet csharpier check .
dotnet build AudioSwitch.sln -c Release
dotnet test AudioSwitch.sln -c Release
```

The default tests cover settings persistence and recovery, audio failure handling,
hotkey actions, window placement, tray images, interop and CLI help. OSD rendering
covers only the Default skin, including light/dark themes, volume, mute and device
labels. The additional checks below are opt-in:

```powershell
# Endpoint enumeration, volume reads, monitor disposal, tray registry, hotkeys and CLI JSON.
$env:AUDIOSWITCH_TEST_SYSTEM = '1'

# Separate temporary WPF profile; exercise settings, flyout and Default OSD previews.
$env:AUDIOSWITCH_TEST_UI = '1'

# Render every additional OSD skin; also exercise them in the UI when UI tests are enabled.
$env:AUDIOSWITCH_TEST_SKINS = '1'

dotnet test AudioSwitch.sln -c Release
```

UI automation requires an interactive Windows desktop. Tests that change audio
require `AUDIOSWITCH_TEST_MUTATIONS=1`; default-device switching additionally uses
`AUDIOSWITCH_TEST_SWITCHING=1` and requires a local session with two playback
endpoints. Restoration happens in `finally` blocks, but cannot be guaranteed if
hardware disappears or the test process is terminated. Enable only the flags you
intend to use and remove them from your shell afterwards.

To run the interactive suite in a Windows session, including audio mutations,
use the checked-in run settings instead of setting environment variables manually:

```powershell
dotnet test AudioSwitch.sln -c Release --settings AudioSwitch.Tests/Interactive.runsettings
```

`Interactive.runsettings` leaves additional skins disabled. Set
`AUDIOSWITCH_TEST_SKINS=1` explicitly to include them, or run just their rendering checks:

```powershell
$env:AUDIOSWITCH_TEST_SKINS = '1'
dotnet test AudioSwitch.Tests -c Release --filter Category=AdditionalSkins
Remove-Item Env:AUDIOSWITCH_TEST_SKINS
```

Rendering tests assert layout and draw each state in memory; they do not generate
screenshot galleries during test runs.

The default-device switching test reports a skip when fewer than two playback
endpoints are connected; it cannot exercise switching with only one endpoint.

`tools/Capture-Window.ps1` captures a selected application window for visual
inspection. Build output, screenshots and local profiles belong in `artifacts`.

## Pull Requests

Documentation describes the latest available release without naming an app version.
Keep release history and user-visible change lists on the
[releases page](https://github.com/sirWest/AudioSwitch/releases).

Describe the problem, resulting behavior and tests performed. For UI changes,
include screenshots of the affected states. For audio or shell integration,
include the Windows version and relevant device, session or monitor details.
Keep generated output and personal IDE settings out of commits.

## Releases

Replace [CHANGELOG.txt](CHANGELOG.txt) with the latest release's
plain-text notes (UTF-8, no version heading). The build embeds them in About.
Update `<Version>` in `Directory.Build.props`. Assembly, file,
informational, manifest, and installer versions follow it automatically.
For local verification, publish the main project with the `Installer` profile (or run
`tools/Publish.ps1 -BuildInstaller`). Smoke-test setup, upgrading,
startup toggling and uninstall on a separate Windows test profile or machine.
Do not change the JSON schema version unless the settings format changes.

Commit the release changes before tagging. Push a tag matching the version
(for example, `git tag 3.4.1` followed by `git push origin 3.4.1`). A leading
`v` is optional. Pushing the tag **publishes the release automatically**.

The [release workflow](.github/workflows/release.yml) runs selected tests on
Windows without interacting with the desktop or audio hardware. It builds the
unsigned installer and ZIP from the same files, attaches both and
`SHA256SUMS.txt` to the release, and uses `CHANGELOG.txt` for the release notes.
