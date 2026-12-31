# Hotspot Switch 1.4

Choose which connection your Windows 11 PC shares over its Wi-Fi hotspot. The app runs as your Windows user and needs no installation. [Build from source](#build-and-test) or open **Hotspot Switch.exe** on Windows 11 x64. Opening it only reads status.

1. Connect your PC to Wi-Fi. For the VPN option, connect the VPN on the PC first.
2. Choose **Regular Wi-Fi** or **VPN**. If several profiles are available, choose the specific adapter.
3. Press **Start hotspot** or **Switch**. If that adapter is already in use, the button says **Restart**. Switching or restarting disconnects devices temporarily. The hotspot keeps its Windows name and password.
4. Reconnect the other device. Check its public IP and network provider before relying on the selected route.

**Turn off** asks before disconnecting devices. The last available source stays selected in this window so you can start it again.

## System tray

Launch the app once. Closing the window, pressing **Esc** or minimizing hides it in the system tray. Look for the blue broadcast icon by the clock or under **Show hidden icons**.

**Right-click the icon** to refresh the list and control the hotspot directly.

- When the hotspot is off, choose **Start with Wi-Fi** or **Start with VPN**.
- When it is on, choose **Switch to** a different adapter or **Turn off hotspot**. A check mark identifies the active or pending source. If devices are connected or Windows cannot provide a count, the app asks before disconnecting them.
- **Start with Windows** controls whether the icon appears automatically at sign-in.
- **Exit** removes the icon and quits the utility for this session. The hotspot and your startup preference stay unchanged.

**Left-click** the icon or launch the executable again to reopen the window. To launch directly in the tray once, run `& '.\Hotspot Switch.exe' --tray` in PowerShell. Repeating a tray launch leaves the existing instance and its window alone.

## Start with Windows

Check **Start with Windows** in the tray menu or at the bottom of the window. The option is off by default. At your next sign-in the icon appears without opening the window, starting the hotspot or changing the VPN. Network checks wait until you open the menu or window.

The app creates `Hotspot Switch.lnk` in [your account’s Startup folder](https://support.microsoft.com/en-us/windows/experience/startup-boot/configure-startup-applications-in-windows). The shortcut launches this executable with `--tray`. It runs in your desktop session without a service or administrator access.

- **To disable startup**, clear the check mark. Do this before moving or deleting the executable. Replacing it at the same path keeps the shortcut working.
- **Startup disabled by Windows** means the shortcut exists but Windows has blocked it. To allow it, go to **Settings → Apps → Startup** and enable Hotspot Switch. The app never changes Windows’ approval settings.
- **Startup shortcut conflict** means another entry uses the same name. Press **Win+R**, enter `shell:startup`, and inspect the shortcut’s target. The app leaves unrecognized entries alone. Reopen the menu after resolving a conflict.

## Read the sharing status

- The **blue radio button** selects the target for the next action. Selecting a row never changes your network by itself.
- A **green Active dot** marks the source Windows most recently reported as shared. It stays on that row while you choose another source. The report can lag by about a minute after a change in Windows Settings.
- An **amber Pending dot** marks the source the app just started while it waits for a newer Windows report.
- **Sharing source unavailable** means Windows supplied no clear recent record. The app leaves off the status marker until it knows which adapter is sharing. A selected radio button alone does not confirm a connection.

The app refreshes after each action. While the window is active, it checks for changes to the hotspot and device count every two seconds, listens for network changes and checks for fresh sharing reports each minute. The polling timer stops when the window is hidden. **F5**, the refresh button and refocusing the window keep a valid choice. A disconnected adapter or a changed network profile may require a new selection. Controls pause during a switch and recover automatically when Windows is ready.

## The Windows shortcut

Select **Hotspot settings** or press **Win+R**, enter `ms-settings:network-mobilehotspot`, and press **Enter**. Look for **Share my internet connection from**. Windows determines which connections appear in its dropdown.

## What the choice means

The app gives the selected Windows connection profile to [Microsoft's hotspot API](https://learn.microsoft.com/en-us/uwp/api/windows.networking.networkoperators.networkoperatortetheringmanager.createfromconnectionprofile). It leaves the PC's VPN client, firewall, routes and saved hotspot credentials alone. It runs no service, saves no selection to disk and sends no test traffic. The normal Windows hotspot toggle continues to work independently.

**The sharing indicator describes Windows' network state. It cannot certify a connected device's network path.** The app reads recent [Windows connectivity intervals](https://learn.microsoft.com/en-us/uwp/api/windows.networking.connectivity.connectionprofile.getconnectivityintervalsasync) filtered by [sharing state](https://learn.microsoft.com/en-us/uwp/api/windows.networking.connectivity.networkusagestates.shared). A VPN's routing rules, split tunneling or kill switch can affect forwarded traffic. This tool does not enforce a VPN-only connection or monitor for VPN drops.

To compare, use the same public IP check on a device connected directly to the regular Wi-Fi, the PC with the VPN on, and the device connected to the hotspot. Turn off mobile data and any separate VPN on the test device if appropriate. Check IPv4 and IPv6 where available. If results are inconclusive, treat routing as unverified. A single IP check cannot establish how every destination or DNS query is handled.

## If a source is unavailable

- Connect the VPN, wait for Windows to report internet access and refresh. The app looks for a connected Windows profile on a recognized tunnel driver. Browser extensions, proxies and some VPN drivers have no such profile. It excludes Windows virtual hotspot adapters.
- For NordVPN, [NordVPN recommends OpenVPN TCP or UDP for hotspot sharing](https://support.nordvpn.com/hc/en-us/articles/32448689404433-How-to-share-a-wireless-NordVPN-connection-on-Windows). NordLynx is disabled in this app.
- If Windows blocks tethering or a connection changes, check **Hotspot settings**. A failed restart can leave the hotspot off. A timeout can leave the outcome uncertain. Check Windows before trying again. The app never retries using a different adapter.

## Build and test

The standalone app uses the .NET Framework included on Windows 11. Rebuilding requires the Windows 10 or 11 SDK for Windows.winmd and the .NET Framework 4.x C# compiler. No NuGet packages are used.

From this folder in PowerShell, use the following commands.

```powershell
.\source\Build.ps1 -Test
.\source\Build.ps1 -Inspect
.\source\Build.ps1
```

Tests use simulated radios for all start, switch and stop operations. Startup tests create real Windows shortcuts in a temporary directory using the Windows Script Host shell object. They leave your Startup folder untouched. The optional inspection also reports local adapter names, readiness, hotspot state and device count without making changes. The final command builds the executable. Use **Exit** in the tray menu before rebuilding.

Use `.\source\Build.ps1 -Test -Capture .\captures` to render the test cases. Keep inspection output and local screenshots private unless you have reviewed them for identifying information.

For future additions, `App.cs` and `Panel.xaml` contain the window, `Tray.cs` manages the notification icon and menu, `Startup.cs` manages the per-user shortcut and both startup controls, `Hotspot.cs` handles switching and validation, and `WindowsNetwork.cs` wraps Windows networking APIs.
