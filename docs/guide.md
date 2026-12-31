# Using Hotspot Switch

[Back to the README](../README.md) · [Check the route](#check-the-route-from-your-phone) · [Fix a missing source](#why-is-a-source-missing) · [Manage startup](#start-in-the-tray) · [Update or remove](#update-or-remove-the-app)

## Switch without guessing

**Picking a row is safe while someone is connected.** The hotspot changes only when you press the action button. Switching or restarting briefly disconnects everyone. If a call is in progress, wait until it ends.

| What you want to do | From the tray | From the window |
| --- | --- | --- |
| Start sharing | Choose **Start with Wi-Fi** or **Start with VPN**. | Select a source and click **Start hotspot**. |
| Change the source | Choose **Switch to** the other connection. | Select the new source and click **Switch**. |
| Restart the same source | Open the window. | Select the active source and click **Restart**. |
| Stop sharing | Choose **Turn off hotspot**. | Click **Turn off** and confirm. |

The tray asks for confirmation before disconnecting devices if the count is positive or unknown. The window warns about the interruption above the action button.

**Changed the hotspot in Windows Settings?** Open the tray menu or press **F5** in the window to refresh. While the window is active, the app checks the hotspot and device count every two seconds. Windows sharing reports can lag by about a minute. If a report is stale or ambiguous, the app leaves the source unconfirmed.

## Check the route from your phone

A PC and a connected phone can reach the internet through different routes. Check from the device you care about.

1. With the phone directly on regular Wi-Fi, note its public IP and network provider. Temporarily turn off mobile data and the phone’s own VPN if appropriate for your test.
2. Connect the PC to the VPN. Repeat the same check on the PC.
3. Share the VPN, connect the phone to the hotspot, and repeat the check on the phone. Compare the network provider and the IPv4 and IPv6 results separately. Restore any phone settings you changed.

**The PC shows IPv6 and the phone doesn’t.** That result means the phone didn’t demonstrate IPv6 connectivity during the test. It cannot tell you by itself whether the VPN carried the phone’s IPv4 traffic. Even a matching public IP cannot verify every application or DNS request.

Hotspot Switch asks Windows to share the selected profile. VPN policies, split tunneling, and forwarding support can affect the result. The app leaves routes and firewall rules alone. It has no kill switch and does not monitor VPN drops.

## Why is a source missing?

| Symptom | What to check |
| --- | --- |
| No Wi-Fi source | Turn Wi-Fi on, connect to an access point, then refresh. The app excludes virtual hotspot adapters. |
| No VPN source | Connect the desktop VPN first. Windows must expose a connected profile on a recognized tunnel adapter. A browser extension alone usually has no such adapter. |
| VPN is listed but unavailable | Read the reason under its name. Windows must report internet access and allow tethering for that profile. |
| NordLynx is unavailable | Select OpenVPN TCP or UDP in NordVPN, reconnect, then refresh. See [NordVPN’s Windows sharing guide](https://support.nordvpn.com/hc/en-us/articles/32448689404433-How-to-share-a-wireless-NordVPN-connection-on-Windows). |
| The source changed during a switch | Refresh and select the connection again. The app cancels the request if the adapter or profile no longer matches. |
| A restart failed or timed out | Check **Hotspot settings** before retrying. Windows may still be working, or the hotspot may have stopped. The app never starts another adapter as a fallback. |

To check Windows directly, press **Win+R** and run `ms-settings:network-mobilehotspot`. Manage the hotspot name, password, band, and Windows sharing options there.

## Start in the tray

Check **Start with Windows** in the menu or window. This creates `Hotspot Switch.lnk` in [your account’s Startup folder](https://support.microsoft.com/en-us/windows/experience/startup-boot/configure-startup-applications-in-windows). It starts the utility with `--tray` at sign-in. Startup is off by default.

- **Icon missing?** Check the hidden icons near the clock. Launching the executable again opens the existing window.
- **Startup disabled by Windows?** Open **Settings → Apps → Startup** and enable Hotspot Switch. The app respects the Windows setting.
- **Startup shortcut conflict?** Run `shell:startup` with **Win+R**. Inspect the target of `Hotspot Switch.lnk`. The app leaves unrecognized shortcuts alone.
- **Just this once?** Run `& '.\Hotspot Switch.exe' --tray` from the app folder in PowerShell. This leaves the startup preference unchanged.

## Update or remove the app

**Update in place.** Right-click the icon, choose **Exit**, then replace the files in the same folder with the new release. Keeping the executable at the same path preserves the startup shortcut.

**Move or uninstall.** Clear **Start with Windows** first. Choose **Exit**, then move or delete the extracted files. If you already moved the executable, inspect the old shortcut in `shell:startup` before removing it. Exiting the app leaves a running hotspot on.
