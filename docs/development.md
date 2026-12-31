# Building and testing Hotspot Switch

[Back to the README](../README.md) · [User guide](guide.md) · [License](../LICENSE)

## Build a portable executable

Use a Windows 11 x64 machine with the .NET Framework 4.x C# compiler and a Windows 10 or 11 SDK. The [build script](../source/Build.ps1) locates the newest installed `Windows.winmd` under Windows Kits and uses the 64-bit framework compiler. It embeds the XAML and icon in the executable.

Run these commands from the repository root. If a copy built here is running, choose **Exit** in its tray menu before rebuilding.

```powershell
.\source\Build.ps1 -Test
.\source\Build.ps1
```

The test executable runs in a temporary directory and is removed afterward. The release build writes `Hotspot Switch.exe` to the repository root. It excludes the test harness. Compiler warnings fail the build.

## Test without disconnecting anyone

| Command | What it does |
| --- | --- |
| `.\source\Build.ps1 -Test` | Exercises simulated radios, source changes, failed restarts, window state, tray commands, and isolated startup shortcuts. |
| `.\source\Build.ps1 -Test -Capture .\captures` | Also renders the simulated WPF panels to PNG files. |
| `.\source\Build.ps1 -Inspect` | Runs the tests, then reads this PC’s adapters, sharing report, and client count. |

All hotspot changes in the suite use simulated radios. Startup tests use the Windows Script Host shell object to create and remove real shortcuts in a disposable directory. They leave your sign-in settings alone. The [Windows CI job](../.github/workflows/windows.yml) runs the simulated tests and builds the executable.

**Keep local details out of bug reports.** Inspection output and captures made with `-Inspect` can identify adapters. Share the Windows version, expected behavior, actual result, and a short reproduction. Remove personal paths, network names, addresses, and device identifiers.

## Follow a switch through the code

1. [App.cs](../source/App.cs) and [Panel.xaml](../source/Panel.xaml) keep the next selection separate from the most recent sharing report. [Tray.cs](../source/Tray.cs) uses the same state. On a tray-only launch the panel waits for the first interaction and the window waits for a restore request.
2. [Hotspot.cs](../source/Hotspot.cs) checks the expected power state and adapter identity before every change. A switch stops sharing, reads the profiles again, and starts only the requested profile. If it disappears, the operation stops.
3. [WindowsNetwork.cs](../source/WindowsNetwork.cs) uses the [Windows tethering API](https://learn.microsoft.com/en-us/uwp/api/windows.networking.networkoperators.networkoperatortetheringmanager.createfromconnectionprofile) and reads recent [connectivity intervals](https://learn.microsoft.com/en-us/uwp/api/windows.networking.connectivity.connectionprofile.getconnectivityintervalsasync). A report must identify one source in the last 75 seconds. Ambiguous or stale data leaves the source unconfirmed.
4. [Startup.cs](../source/Startup.cs) reads and writes a per-user shortcut independently of network scans. Both controls read the same shortcut. Background work uses the .NET thread pool.

## Proposing a change

For a bug fix, include a regression case in [Tests.cs](../source/Tests.cs). Use fictional adapter names and keep live network changes out of tests. A tray change is worth checking with the window hidden, after a second launch, and while a refresh is pending.

The public project uses [GPLv3 only](../LICENSE). The maintainer also offers separate proprietary terms. Please flag third-party material and its license before submitting a patch. A GPL contribution alone does not grant permission to relicense it under proprietary terms. Any additional permission needs a separate agreement with the relevant rights holders.
