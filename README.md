# Hotspot Switch

**Choose whether your Windows 11 hotspot shares Wi-Fi or a connected VPN, right from the system tray.**

[**Download for Windows 11 x64**](../../releases/latest/download/Hotspot-Switch-win-x64.zip) · [Release notes](../../releases/latest) · [Troubleshooting](docs/guide.md) · [Build from source](#build-from-source)

<img align="right" src="docs/images/tray.png" alt="Tray menu showing Wi-Fi active, one device connected, and an option to switch to a VPN" width="231">

Your laptop is on a VPN. What about the phone using its hotspot? Hotspot Switch lets you pick the connection Windows shares, see which source Windows reports, and switch without changing the VPN on your PC.

One portable executable. No installer, background service, or account required.

## Share a connection

1. **Extract the ZIP** into a folder you plan to keep. Run **Hotspot Switch.exe**. The current build is unsigned.
2. **Connect your PC to Wi-Fi.** To share a VPN, connect it on the PC first.
3. **Right-click the tray icon** near the clock. Choose **Start with Wi-Fi** or **Start with VPN**. If the hotspot is already on, choose **Switch to** the other source.

Switching briefly disconnects every device. Your hotspot keeps its Windows name and password. After reconnecting, [check the connection on the device itself](docs/guide.md#check-the-route-from-your-phone).

> **Want the icon there after a restart?** Check **Start with Windows**. At sign-in the app opens quietly in the tray and leaves the hotspot as it was.

## Which connection is live?

The blue selection shows what you want to share **next**. The dot shows what’s happening **now**.

| Indicator | What it means |
| --- | --- |
| Green · **Active** | Windows recently reported this source as shared. |
| Amber · **Pending** | The app started this source and is waiting for Windows to confirm it. |
| **Sharing source unavailable** | Windows hasn’t supplied a clear, recent report. The app leaves the dot off. |

<details>
<summary>See an example with Wi-Fi active and VPN selected</summary>

![Hotspot Switch with the green Active dot on Wi-Fi and the blue selection on VPN](docs/images/switch.png)

One device is still on Wi-Fi. Selecting the VPN row has no effect until you press **Switch to VPN**. Both screenshots use simulated connections.

</details>

**Active describes the Windows sharing profile.** VPN rules can still affect traffic from a connected device. Hotspot Switch never retries a failed action with a different adapter, and it cannot block traffic if a VPN disconnects.

## Keep it in the tray

- **Left-click** the icon to open the window. **Esc**, minimize, and close all hide it again.
- **Right-click** to refresh sources, switch connections, or turn the hotspot off.
- **Exit** quits the utility. An active hotspot keeps running.

See the [practical guide](docs/guide.md) for missing VPNs, startup issues, IPv6 checks, updates, and removal.

## Build from source

Use Windows 11 x64 with the .NET Framework 4.x compiler and a Windows 10 or 11 SDK. From the repository root in PowerShell, run

```powershell
.\source\Build.ps1 -Test
.\source\Build.ps1
```

The first command tests simulated connections. The second builds **Hotspot Switch.exe** in the repository root. No NuGet restore is needed.

[How the code works](docs/development.md) · [Report an issue](../../issues/new)

## License and commercial use

Hotspot Switch is available under the [GNU General Public License, version 3 only](LICENSE) (`GPL-3.0-only`). Commercial use is allowed. If you distribute a version covered by the GPL, follow its terms, including providing the corresponding source. The software comes without warranty.

**Planning to ship a proprietary version?** [Request separate terms](../../issues/new?title=Proprietary%20licensing%20inquiry) before distribution. A short description of the intended use is enough. Issues are public, so leave out contact details and confidential information. Separate terms require a written agreement.

Copyright © 2026 Hotspot Switch contributors.
