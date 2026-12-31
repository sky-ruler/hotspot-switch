using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Windows.Networking.Connectivity;
using Windows.Networking.NetworkOperators;

namespace HotspotSwitch
{
    // Every write in this suite goes to an in-memory radio, including UI tests.
    static class Tests
    {
        static int passed;
        static void Check(bool ok, string label)
        {
            if (!ok) throw new Exception("FAIL: " + label);
            passed++;
        }
        static void Reject(Func<Task> action, string label)
        {
            try { action().GetAwaiter().GetResult(); }
            catch (InvalidOperationException) { passed++; return; }
            throw new Exception("Expected rejection: " + label);
        }

        sealed class Sim
        {
            public Power State;
            public string Calls = "";
            public Action AfterStop, AfterStart;
            public TaskCompletionSource<bool> Gate;
            public bool FailStop, FailStart;
            public SharingReport Report { get; set; }
            public readonly Source Wifi, Vpn;
            public readonly List<Source> Items;
            public readonly Controller Control;
            public Sim(Power state)
            {
                State = state;
                Wifi = Make(Kind.Wifi, "Wi-Fi");
                Vpn = Make(Kind.Vpn, "CloudflareWARP");
                Items = new List<Source> { Wifi, Vpn };
                Control = new Controller(Read);
            }
            public Source Make(Kind kind, string name)
            {
                return new Source { Id = Guid.NewGuid(), Kind = kind, Name = name, Profile = "test",
                    Radio = new FakeRadio(this, name) };
            }
            public Snapshot Read()
            {
                var s = new Snapshot { State = State, Radio = Wifi.Radio, Clients = 1, Sharing = Report };
                s.Sources.AddRange(Items);
                return s;
            }

            sealed class FakeRadio : IRadio
            {
                readonly Sim sim;
                readonly string name;
                public FakeRadio(Sim sim, string name) { this.sim = sim; this.name = name; }
                public Power State { get { return sim.State; } }
                public uint? Clients { get { return 1; } }
                public async Task Start()
                {
                    sim.Calls += "[" + name + "]";
                    if (sim.Gate != null) await sim.Gate.Task;
                    if (sim.FailStart) throw new InvalidOperationException("Start denied.");
                    sim.State = Power.On;
                    if (sim.AfterStart != null) sim.AfterStart();
                }
                public Task Stop()
                {
                    sim.Calls += "stop";
                    if (sim.FailStop) throw new InvalidOperationException("Stop denied.");
                    sim.State = Power.Off;
                    if (sim.AfterStop != null) sim.AfterStop();
                    return Task.FromResult(true);
                }
            }
        }

        static void Logic()
        {
            foreach (Power actual in Enum.GetValues(typeof(Power)))
            foreach (Power shown in Enum.GetValues(typeof(Power)))
            foreach (Kind kind in new[] { Kind.Wifi, Kind.Vpn })
            {
                var s = new Sim(actual);
                var target = kind == Kind.Wifi ? s.Wifi : s.Vpn;
                if (actual == shown && (actual == Power.On || actual == Power.Off))
                {
                    s.Control.Apply(target, shown).GetAwaiter().GetResult();
                    Check(s.Calls == (shown == Power.On ? "stop" : "") + "[" + target.Name + "]", "exact source and order");
                }
                else
                {
                    Reject(() => s.Control.Apply(target, shown), "stale/unstable");
                    Check(s.Calls == "", "no change on conflicts");
                }
            }
            var q = new Sim(Power.On);
            Reject(() => q.Control.Apply(null, Power.On), "missing selection");
            q.Vpn.Problem = "Policy";
            Reject(() => q.Control.Apply(q.Vpn, Power.On), "disabled");
            q.Vpn.Problem = null;
            q.Items.Remove(q.Vpn);
            Reject(() => q.Control.Apply(q.Vpn, Power.On), "disappeared");
            var other = q.Make(Kind.Vpn, q.Vpn.Name);
            q.Items.Add(other);
            Reject(() => q.Control.Apply(q.Vpn, Power.On), "same name, different adapter");
            other.Id = q.Vpn.Id;
            other.Profile = "another network";
            Reject(() => q.Control.Apply(q.Vpn, Power.On), "changed profile");
            q.Items.Add(q.Vpn);
            Reject(() => q.Control.Apply(q.Vpn, Power.On), "ambiguous adapter");
            Check(q.Calls == "", "bad selections do not stop hotspot");
            q = new Sim(Power.On);
            q.AfterStop = () => q.Items.Remove(q.Vpn);
            Reject(() => q.Control.Apply(q.Vpn, Power.On), "lost VPN during restart");
            Check(q.Calls == "stop" && q.State == Power.Off, "no fallback");
            q = new Sim(Power.On);
            q.AfterStop = () => q.State = Power.Off;
            q.FailStop = true;
            Reject(() => q.Control.Apply(q.Vpn, Power.On), "stop rejected");
            Check(q.Calls == "stop" && q.State == Power.On, "failed stop never starts");
            q = new Sim(Power.On);
            q.FailStart = true;
            Reject(() => q.Control.Apply(q.Vpn, Power.On), "start rejected");
            Check(q.Calls == "stop[CloudflareWARP]" && q.State == Power.Off, "failed start never retries on Wi-Fi");
            q = new Sim(Power.Off);
            q.AfterStart = () => q.Items.Clear();
            Reject(() => q.Control.Apply(q.Vpn, Power.Off), "lost profile after start");
            q = new Sim(Power.Off);
            q.Gate = new TaskCompletionSource<bool>();
            var pending = q.Control.Apply(q.Vpn, Power.Off);
            Reject(() => q.Control.Apply(q.Wifi, Power.Off), "simultaneous request");
            Reject(q.Control.TurnOff, "concurrent stop");
            q.Gate.SetResult(true);
            pending.GetAwaiter().GetResult();
            q.Control.TurnOff().GetAwaiter().GetResult();
            Check(q.Calls == "[CloudflareWARP]stop" && q.State == Power.Off, "stop after start");
            Reject(q.Control.TurnOff, "already off");
            q = new Sim(Power.On);
            var vpn2 = q.Make(Kind.Vpn, "OpenVPN");
            q.Items.Add(vpn2);
            q.Control.Apply(vpn2, Power.On).GetAwaiter().GetResult();
            Check(q.Calls == "stop[OpenVPN]", "second VPN selected");
        }

        static void Drivers()
        {
            Check(WindowsNetwork.Classify(false, 53, "Cloudflare WARP Interface Tunnel") == Kind.Vpn, "WARP");
            Check(WindowsNetwork.Classify(false, 53, "OpenVPN Data Channel Offload") == Kind.Vpn, "DCO");
            Check(WindowsNetwork.Classify(false, 53, "TAP-NordVPN Windows Adapter V9") == Kind.Vpn, "TAP");
            Check(WindowsNetwork.Classify(false, 53, "WireGuard Tunnel") == Kind.Vpn, "WireGuard");
            Check(WindowsNetwork.Classify(true, 71, "Wireless network adapter") == Kind.Wifi, "wireless");
            Check(WindowsNetwork.Classify(true, 71, "Microsoft Wi-Fi Direct Virtual Adapter #4") == Kind.Other, "no self sharing");
            Check(WindowsNetwork.Classify(false, 6, "Hyper-V Virtual Ethernet Adapter") == Kind.Other, "no WSL");
            Check(WindowsNetwork.Classify(false, 53, "unidentified adapter") == Kind.Other, "unknown tunnel");
            Check(WindowsNetwork.Classify(false, 6, "Ethernet") == Kind.Other, "ignore physical Ethernet");
            var online = NetworkConnectivityLevel.InternetAccess;
            var enabled = TetheringCapability.Enabled;
            Check(WindowsNetwork.Problem("NordLynx Tunnel", online, enabled).Contains("OpenVPN"), "NordLynx guidance");
            Check(WindowsNetwork.Problem("Wi-Fi", online, enabled) == null, "enabled");
            Check(WindowsNetwork.Problem("Wi-Fi", NetworkConnectivityLevel.LocalAccess, enabled) != null, "no internet");
            Check(WindowsNetwork.Problem("Wi-Fi", online, TetheringCapability.DisabledByGroupPolicy) != null, "policy");
            Check(WindowsRadio.Explain("WiFiDeviceOff").Contains("Turn on"), "radio off");
            Check(WindowsRadio.Explain("Other").Contains("Other"), "unknown error");
        }

        static string folder;
        static void Capture(Panel panel, string name, int width)
        {
            var root = panel.Root;
            root.Measure(new Size(width, 700));
            var size = new Size(width, Math.Ceiling(root.DesiredSize.Height));
            root.Arrange(new Rect(size));
            root.UpdateLayout();
            Check(size.Height > 200 && size.Height <= 700, "layout " + name);
            if (folder == null) return;
            var bmp = new RenderTargetBitmap(width, (int)size.Height, 96, 96, PixelFormats.Pbgra32);
            bmp.Render(root);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bmp));
            using (var file = File.Create(Path.Combine(folder, name + ".png"))) png.Save(file);
        }

        static void Interface()
        {
            var s = new Sim(Power.On);
            var panel = new Panel(s.Read);
            var apply = panel.Find<Button>("Apply");
            var opts = panel.Find<StackPanel>("Options").Children;
            panel.Show(s.Read());
            Capture(panel, "on", 432);
            Check(!apply.IsEnabled && opts.Count == 2, "no default");
            ((RadioButton)opts[1]).IsChecked = true;
            Check(apply.IsEnabled && (string)apply.Content == "Switch to VPN" && s.Calls == "", "selection is read-only");
            Capture(panel, "vpn", 432);
            panel.Show(s.Read());
            Check(!apply.IsEnabled, "reset choice");
            s.State = Power.Off;
            s.Items.Remove(s.Vpn);
            panel.Show(s.Read());
            Check(!opts[1].IsEnabled && panel.Find<Button>("Stop").Visibility == Visibility.Collapsed, "no VPN");
            ((RadioButton)opts[0]).IsChecked = true;
            Check((string)apply.Content == "Start hotspot with Wi-Fi", "start prompt");
            Capture(panel, "wifi", 432);
            s.Items.Add(s.Make(Kind.Vpn, "OpenVPN Data Channel Offload for NordVPN"));
            s.Items.Add(s.Make(Kind.Vpn, new string('M', 80)));
            panel.Show(s.Read());
            Capture(panel, "long", 352);
            panel.Show(new Snapshot { Notice = "Connect to the internet and refresh, or open Windows hotspot settings." });
            Check(!opts[0].IsEnabled && !opts[1].IsEnabled && !apply.IsEnabled, "offline");
            Capture(panel, "offline", 432);
        }

        static void Sharing()
        {
            var sim = new Sim(Power.On);
            var now = DateTimeOffset.UtcNow;
            var vpn = new SharingReport { Source = sim.Vpn, SharedUntil = now.AddSeconds(-45) };
            var wifi = new SharingReport { Source = sim.Wifi, UnsharedUntil = now.AddSeconds(-45) };
            var rows = new[] { wifi, vpn };
            Check(SharingReport.Latest(rows, now) == vpn, "WARP reported as shared even while Wi-Fi is online");
            Check(SharingReport.Latest(rows.Reverse(), now) == vpn, "order independent");
            Check(SharingReport.Latest(rows, now.AddMinutes(1)) == null, "expired records");
            Check(SharingReport.Latest(rows, now.AddMinutes(-1)) == null, "future record");
            Check(SharingReport.Latest(new SharingReport[0], now) == null, "no history");
            wifi.UnsharedUntil = now.AddSeconds(-15);
            Check(SharingReport.Latest(rows, now) == null, "previous batch suppressed");
            wifi.SharedUntil = now.AddSeconds(-5);
            Check(SharingReport.Latest(rows, now) == null, "conflicting data");
            vpn.UnsharedUntil = now.AddSeconds(-5);
            Check(SharingReport.Latest(rows, now) == wifi, "recent Wi-Fi wins after VPN stopped sharing");
            var panel = new Panel(sim.Read);
            sim.Report = wifi;
            panel.Show(sim.Read());
            var title = panel.Find<TextBlock>("Sharing");
            Check(title.Text.Contains("via Wi-Fi"), "active Wi-Fi shown");
            var options = panel.Find<StackPanel>("Options").Children;
            ((RadioButton)options[1]).IsChecked = true;
            Check(title.Text.Contains("via Wi-Fi") && (string)panel.Find<Button>("Apply").Content == "Switch to VPN",
                "choice leaves current source intact");
            Capture(panel, "active-wifi", 432);
            sim.Items.Remove(sim.Wifi);
            panel.Show(sim.Read());
            Check(title.Text.Contains("unavailable"), "no source for removed adapter");
            sim.State = Power.Off;
            panel.Show(sim.Read());
            Check(title.Text == "" && panel.Find<Border>("SourcePanel").Visibility == Visibility.Collapsed, "off clears source");
        }

        // Exercise the async button handlers on the WPF dispatcher with no native window.
        static void Buttons()
        {
            var sim = new Sim(Power.Off);
            var panel = new Panel(sim.Read);
            var frame = new DispatcherFrame();
            var dispatcher = Dispatcher.CurrentDispatcher;
            Exception failure = null;
            dispatcher.BeginInvoke(new Action(async delegate
            {
                try
                {
                    await panel.Refresh();
                    var apply = panel.Find<Button>("Apply");
                    var choices = panel.Find<StackPanel>("Options").Children;
                    sim.Report = new SharingReport { Source = sim.Wifi, SharedUntil = DateTimeOffset.UtcNow.AddSeconds(-30) };
                    ((RadioButton)choices[1]).IsChecked = true;
                    apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Check(!apply.IsEnabled && panel.Changing, "locked during operation");
                    for (int i = 0; i < 100 && panel.Changing; ++i) await Task.Delay(10);
                    Check(sim.Calls == "[CloudflareWARP]" && !panel.Changing, "button starts VPN hotspot");
                    Check(!apply.IsEnabled && panel.Find<TextBlock>("Status").Text.StartsWith("On"), "no stored choice");
                    var sharing = panel.Find<TextBlock>("Sharing");
                    Check(sharing.Text.StartsWith("Started with VPN"), "old Wi-Fi sample suppressed after start");
                    Capture(panel, "pending", 432);
                    await panel.Refresh();
                    Check(sharing.Text.StartsWith("Started with VPN"), "pending source survives refocus");
                    ((RadioButton)choices[0]).IsChecked = true;
                    await Task.Delay(20);
                    sim.Report = new SharingReport { Source = sim.Vpn, SharedUntil = DateTimeOffset.UtcNow };
                    await panel.UpdateStatus();
                    Check(sharing.Text.StartsWith("Sharing via VPN") && ((RadioButton)choices[0]).IsChecked == true,
                        "confirmed source and preserved selection");
                    Check(apply.IsEnabled && (string)apply.Content == "Switch to Wi-Fi", "confirmation action preserved");
                    await panel.Change(false);
                    Check(sim.Calls == "[CloudflareWARP]stop[Wi-Fi]", "button restarts with wireless");
                    Check(sharing.Text.StartsWith("Started with Wi-Fi"), "stale VPN suppressed after switch");
                    await Task.Delay(20);
                    sim.Report = new SharingReport { Source = sim.Wifi, SharedUntil = DateTimeOffset.UtcNow };
                    await panel.Refresh();
                    Check(sharing.Text.StartsWith("Sharing via Wi-Fi"), "Wi-Fi status confirmed");
                    ((RadioButton)choices[0]).IsChecked = true;
                    Check((string)apply.Content == "Restart with Wi-Fi", "same adapter says restart");
                    await panel.Change(true);
                    Check(sim.State == Power.Off && !apply.IsEnabled, "turn off and reset");
                    sim.FailStart = true;
                    ((RadioButton)choices[1]).IsChecked = true;
                    await panel.Change(false);
                    Check(!panel.Changing && !apply.IsEnabled && panel.Find<TextBlock>("Info").Text == "Start denied.", "denied start and reset");
                    Capture(panel, "failure", 432);
                    var broken = new Panel(delegate { throw new UnauthorizedAccessException(); });
                    await broken.Refresh();
                    Check(broken.Find<TextBlock>("Info").Text.Contains("denied") && broken.Find<Button>("Refresh").IsEnabled, "recoverable read error");
                }
                catch (Exception e) { failure = e; }
                finally { frame.Continue = false; }
            }));
            Dispatcher.PushFrame(frame);
            if (failure != null) throw failure;
        }

        [STAThread]
        public static int Main(string[] args)
        {
            try
            {
                int at = Array.IndexOf(args, "--capture");
                if (at >= 0) folder = Directory.CreateDirectory(args[at + 1]).FullName;
                Logic();
                Drivers();
                Interface();
                Sharing();
                Buttons();
                if (args.Contains("--inspect"))
                {
                    var timer = System.Diagnostics.Stopwatch.StartNew();
                    var snapshot = WindowsNetwork.Scan();
                    Console.WriteLine("Read only: {0}, clients={1}, {2} ms. {3}", snapshot.State, snapshot.Clients, timer.ElapsedMilliseconds, snapshot.Notice);
                    foreach (var s in snapshot.Sources)
                        Console.WriteLine("{0}: {1}, ready={2} {3}", s.Kind, s.Name, s.Ready, s.Problem);
                    var panel = new Panel(WindowsNetwork.Scan);
                    panel.Show(snapshot);
                    Console.WriteLine(panel.Find<TextBlock>("Sharing").Text);
                    Capture(panel, "current", 432);
                    var options = panel.Find<StackPanel>("Options").Children.Cast<RadioButton>();
                    var vpn = options.FirstOrDefault(b => (string)b.Content == "VPN" && b.IsEnabled);
                    if (vpn != null)
                    {
                        vpn.IsChecked = true;
                        Capture(panel, "choice", 432);
                    }
                }
                Console.WriteLine("PASS: {0} checks.", passed);
                return 0;
            }
            catch (Exception e) { Console.Error.WriteLine(e); return 1; }
        }
    }
}
