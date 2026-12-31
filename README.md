# Hotspot Switch 1.1

Open **Hotspot Switch.exe** on Windows 11 x64. The app runs as your Windows user and needs no installation. You can pin it to the taskbar. Opening it only reads status.

1. Connect your PC to Wi-Fi. For the VPN option, connect the VPN on the PC first.
2. Choose **Regular Wi-Fi** or **VPN**. If several profiles are available, choose the specific adapter.
3. Press **Start hotspot** or **Switch**. Switching disconnects devices while Windows restarts the hotspot. The hotspot keeps its Windows name and password.
4. Reconnect the other device. Check its public IP and network provider before relying on the selected route.

The refresh button, **F5** and refocusing the window read the adapters and clear the selection. While the window is active, the status updates once a minute without resetting a pending choice unless something changes in the available connections or hotspot state. **Turn off** asks before disconnecting devices. Closing the app leaves the hotspot as it is.

## Read the sharing status

- **Sharing via** shows the adapter with recent Windows sharing activity, including for hotspots started outside this app. The timestamp is local. Windows reports can lag by about a minute, especially if you just switched in Settings.
- **Started with** shows the source successfully requested by this app while it waits for a newer Windows report. Nothing is saved to disk.
- **Sharing source unavailable** means there is no unambiguous recent report for a recognized connected source. This can occur if Windows restricts usage history. Refresh after a minute. The app never assumes the PC's default adapter is also the hotspot source.

Selecting a row changes only the proposed source. The status above the rows describes the active hotspot. Selecting the same reported source lets you restart it.

## The Windows shortcut

**Mobile hotspot settings.lnk** goes straight to the Windows page. You can also press **Win+R**, enter `ms-settings:network-mobilehotspot`, and press **Enter**. Look for **Share my internet connection from**. Windows determines which connections appear in its dropdown.

## What the choice means

The app gives the selected Windows connection profile to [Microsoft's hotspot API](https://learn.microsoft.com/en-us/uwp/api/windows.networking.networkoperators.networkoperatortetheringmanager.createfromconnectionprofile). It leaves the PC's VPN client, firewall, routes and saved hotspot credentials alone. It runs no service, saves no selection and sends no test traffic. The normal Windows hotspot toggle continues to work independently.

**The sharing indicator describes Windows' network state. It cannot certify a connected device's network path.** The app reads recent [Windows connectivity intervals](https://learn.microsoft.com/en-us/uwp/api/windows.networking.connectivity.connectionprofile.getconnectivityintervalsasync) filtered by [sharing state](https://learn.microsoft.com/en-us/uwp/api/windows.networking.connectivity.networkusagestates.shared). A VPN's routing rules, split tunneling or kill switch can affect forwarded traffic. This tool does not enforce a VPN-only connection or monitor for VPN drops.

To compare, use the same public IP check on a device connected directly to the regular Wi-Fi, the PC with the VPN on, and the device connected to the hotspot. Turn off mobile data and any separate VPN on the test device if appropriate. Check IPv4 and IPv6 where available. If results are inconclusive, treat routing as unverified. A single IP check cannot establish how every destination or DNS query is handled.

## If a source is unavailable

- Connect the VPN, wait for Windows to report internet access and refresh. The app looks for a connected Windows profile on a recognized tunnel driver. Browser extensions, proxies and some VPN drivers have no such profile. It excludes Windows virtual hotspot adapters.
- For NordVPN, [NordVPN recommends OpenVPN TCP or UDP for hotspot sharing](https://support.nordvpn.com/hc/en-us/articles/32448689404433-How-to-share-a-wireless-NordVPN-connection-on-Windows). NordLynx is disabled in this app.
- If Windows blocks tethering or a connection changes, check **Open hotspot settings**. A failed restart can leave the hotspot off. A timeout can leave the outcome uncertain. Check Windows before trying again. The app never retries using a different adapter.

## Build and test

The standalone app uses the .NET Framework included on Windows 11. Rebuilding requires the Windows 10 or 11 SDK for Windows.winmd and the .NET Framework 4.x C# compiler. No NuGet packages are used.

From this folder in PowerShell, use the following commands.

```powershell
.\source\Build.ps1 -Test
.\source\Build.ps1 -Inspect
.\source\Build.ps1
```

Tests use simulated radios for all start, switch and stop operations. The optional inspection also reports local adapter names, readiness, hotspot state and device count without making changes. Neither mode changes live sharing. The final command builds the executable.

For future additions, `App.cs` and `Panel.xaml` contain the UI, `Hotspot.cs` handles switching and validation, and `WindowsNetwork.cs` wraps Windows networking APIs.
