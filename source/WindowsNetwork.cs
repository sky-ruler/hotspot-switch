using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.NetworkInformation;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Windows.Networking.Connectivity;
using Windows.Networking.NetworkOperators;
using Manager = Windows.Networking.NetworkOperators.NetworkOperatorTetheringManager;

namespace HotspotSwitch
{
    sealed class WindowsRadio : IRadio
    {
        readonly Manager manager;
        public WindowsRadio(ConnectionProfile profile)
        {
            manager = Manager.CreateFromConnectionProfile(profile);
        }

        public Power State
        {
            get
            {
                switch (manager.TetheringOperationalState)
                {
                    case TetheringOperationalState.On: return Power.On;
                    case TetheringOperationalState.Off: return Power.Off;
                    case TetheringOperationalState.InTransition: return Power.Changing;
                    default: return Power.Unknown;
                }
            }
        }

        public uint? Clients
        {
            get { try { return manager.ClientCount; } catch { return null; } }
        }

        public Task Start() { return Change(true); }
        public Task Stop() { return Change(false); }

        async Task Change(bool start)
        {
            var operation = start ? manager.StartTetheringAsync() : manager.StopTetheringAsync();
            var task = operation.AsTask();
            using (var limit = new CancellationTokenSource())
            {
                if (await Task.WhenAny(task, Task.Delay(25000, limit.Token)) != task)
                {
                    try { operation.Cancel(); } catch { }
                    throw new TimeoutException("Windows is taking too long. Check the hotspot in Settings before retrying.");
                }
                limit.Cancel();
            }
            var result = await task;
            if (result.Status != TetheringOperationStatus.Success)
                throw new InvalidOperationException(Explain(result.Status.ToString()));
        }

        internal static string Explain(string status)
        {
            switch (status)
            {
                case "WiFiDeviceOff": return "Turn on Wi-Fi, then refresh the sources.";
                case "OperationInProgress": case "AlreadyOn": return "Windows is already managing the hotspot. Refresh before retrying.";
                case "NetworkLimitedConnectivity": return "The selected connection has limited internet access.";
                case "RadioRestriction": case "BandInterference": return "Try a different network band in Windows hotspot settings.";
                default: return "Windows could not change the hotspot (" + status + "). Check hotspot settings.";
            }
        }
    }

    static class WindowsNetwork
    {
        // Query only time ranges, never traffic, destinations, or client identifiers.
        static async Task<DateTimeOffset> LatestEnd(ConnectionProfile profile, DateTimeOffset now,
            TriStates shared, CancellationToken token)
        {
            var filter = new NetworkUsageStates { Roaming = TriStates.DoNotCare, Shared = shared };
            var intervals = await profile.GetConnectivityIntervalsAsync(
                now.AddSeconds(-SharingReport.MaxAgeSeconds), now, filter).AsTask(token).ConfigureAwait(false);
            return intervals.Where(i => i.ConnectionDuration > TimeSpan.Zero)
                .Select(i => i.StartTime + i.ConnectionDuration).DefaultIfEmpty().Max();
        }

        static async Task<SharingReport> Sample(Source source, ConnectionProfile profile,
            DateTimeOffset now, CancellationToken token)
        {
            var yes = await LatestEnd(profile, now, TriStates.Yes, token).ConfigureAwait(false);
            var no = await LatestEnd(profile, now, TriStates.No, token).ConfigureAwait(false);
            return new SharingReport { Source = source, SharedUntil = yes, UnsharedUntil = no };
        }

        static SharingReport ReadSharing(Dictionary<Source, ConnectionProfile> profiles)
        {
            var now = DateTimeOffset.UtcNow;
            using (var limit = new CancellationTokenSource())
            {
                try
                {
                    var all = Task.WhenAll(profiles.Select(p => Sample(p.Key, p.Value, now, limit.Token)));
                    if (!all.Wait(1400)) { limit.Cancel(); return null; }
                    return SharingReport.Latest(all.Result, now);
                }
                catch (Exception) { return null; } // Some Windows policies disable usage history.
            }
        }

        static readonly Regex Tunnel = new Regex(
            @"Cloudflare\s*WARP|WireGuard|Wintun|OpenVPN|NordLynx|\bTAP-Windows|VPN|AnyConnect|GlobalProtect",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        static readonly Regex Virtual = new Regex(
            @"Wi-Fi Direct|Hosted Network|Hyper-V|VMware|VirtualBox|Loopback|vEthernet|Virtual Switch",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        internal static Kind Classify(bool wlan, uint type, string description)
        {
            if (Virtual.IsMatch(description)) return Kind.Other;
            if (wlan && type == 71) return Kind.Wifi;
            // A tunnel type alone can mean many things. Match the driver,
            // never a user-assigned connection name or a Wi-Fi network name.
            if (!wlan && type != 71 && Tunnel.IsMatch(description)) return Kind.Vpn;
            return Kind.Other;
        }

        internal static string Problem(string driver, NetworkConnectivityLevel level, TetheringCapability cap)
        {
            if (driver.IndexOf("NordLynx", StringComparison.OrdinalIgnoreCase) >= 0)
                return "In NordVPN, choose OpenVPN TCP or UDP.";
            if (level != NetworkConnectivityLevel.InternetAccess)
                return "Windows reports limited internet access.";
            if (cap != TetheringCapability.Enabled)
                return "Sharing unavailable (" + cap + ").";
            return null;
        }

        public static Snapshot Scan() { return Read(true); }
        public static Snapshot Controls() { return Read(false); }

        static Snapshot Read(bool includeReport)
        {
            var view = new Snapshot();
            var profiles = new Dictionary<Source, ConnectionProfile>();
            var adapters = new Dictionary<Guid, NetworkInterface>();
            foreach (var a in NetworkInterface.GetAllNetworkInterfaces())
            {
                Guid id;
                if (a.OperationalStatus == OperationalStatus.Up && Guid.TryParse(a.Id, out id))
                    adapters[id] = a;
            }

            var seen = new HashSet<Guid>();
            bool skipped = false;
            foreach (var profile in NetworkInformation.GetConnectionProfiles())
            {
                try
                {
                    var adapter = profile.NetworkAdapter;
                    if (adapter == null) continue;
                    NetworkInterface nic;
                    var id = adapter.NetworkAdapterId;
                    if (!adapters.TryGetValue(id, out nic)) continue;
                    var level = profile.GetNetworkConnectivityLevel();
                    if (level == NetworkConnectivityLevel.None) continue; // Windows includes saved networks.
                    var kind = Classify(profile.IsWlanConnectionProfile, adapter.IanaInterfaceType, nic.Description);
                    if (kind == Kind.Other && (view.Radio != null || level != NetworkConnectivityLevel.InternetAccess))
                        continue;
                    if (!seen.Add(id))
                    {
                        foreach (var duplicate in view.Sources.Where(x => x.Id == id))
                            duplicate.Problem = "Multiple active profiles. Check Windows settings.";
                        continue;
                    }
                    var src = new Source { Id = id, Kind = kind, Name = nic.Name, Profile = profile.ProfileName,
                        Detail = kind == Kind.Wifi ? nic.Description :
                            nic.Name == "CloudflareWARP" ? "Cloudflare WARP" : nic.Name };
                    if (kind != Kind.Other)
                    {
                        view.Sources.Add(src);
                        profiles.Add(src, profile);
                    }
                    src.Problem = Problem(nic.Description, level, Manager.GetTetheringCapabilityFromConnectionProfile(profile));
                    var radio = new WindowsRadio(profile);
                    var state = radio.State;
                    if (state == Power.Unknown) { src.Problem = "Hotspot state unavailable."; continue; }
                    src.Radio = radio;
                    if (view.Radio == null)
                    {
                        view.Radio = radio;
                        view.State = state;
                        if (state == Power.On) view.Clients = radio.Clients;
                    }
                    else if (state != view.State) view.State = Power.Changing;
                }
                catch (Exception) { skipped = true; } // A profile may disappear mid-scan.
            }
            if (includeReport && view.State == Power.On)
                view.Sharing = ReadSharing(profiles);
            if (view.State == Power.Unknown)
                view.Notice = "Connect to the internet and refresh, or open Windows hotspot settings.";
            else if (view.State == Power.Changing)
                view.Notice = "Windows is changing the hotspot. Controls will update automatically.";
            else if (skipped)
                view.Notice = "Windows could not read every connection. Refresh to try again.";
            else if (!view.Sources.Any(x => x.Ready))
                view.Notice = "Connect to Wi-Fi or a supported VPN with internet access, then refresh.";
            return view;
        }
    }
}
