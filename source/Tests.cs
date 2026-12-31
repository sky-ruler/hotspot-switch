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
    // Network writes go to in-memory radios. Startup writes use a disposable folder.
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
            public uint ClientCount = 1;
            public SharingReport Report { get; set; }
            public readonly Source Wifi, Vpn;
            public readonly List<Source> Items;
            public readonly Controller Control;
            public Sim(Power state)
            {
                State = state;
                Wifi = Make(Kind.Wifi, "Wi-Fi");
                Vpn = Make(Kind.Vpn, "CloudflareWARP");
                Wifi.Detail = "Wireless adapter";
                Vpn.Detail = "Cloudflare WARP";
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
                var s = new Snapshot { State = State, Radio = Wifi.Radio, Clients = ClientCount, Sharing = Report };
                s.Sources.AddRange(Items);
                return s;
            }

            sealed class FakeRadio : IRadio
            {
                readonly Sim sim;
                readonly string name;
                public FakeRadio(Sim sim, string name) { this.sim = sim; this.name = name; }
                public Power State { get { return sim.State; } }
                public uint? Clients { get { return sim.ClientCount; } }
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
            // A prior render can leave ScrollViewer with its previous viewport size.
            root.InvalidateMeasure();
            root.UpdateLayout();
            root.Measure(new Size(width, 700));
            var size = new Size(width, Math.Ceiling(root.DesiredSize.Height));
            root.Arrange(new Rect(size));
            root.UpdateLayout();
            if (((ScrollViewer)root).ScrollableHeight > 0 && size.Height < 700)
            {
                size.Height = Math.Min(700, Math.Ceiling(((ScrollViewer)root).ExtentHeight));
                root.Arrange(new Rect(size));
                root.UpdateLayout();
            }
            Check(size.Height > 200 && size.Height <= 700, "layout " + name);
            Check(((ScrollViewer)root).ScrollableHeight < 1 || size.Height == 700, "complete viewport " + name);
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
            Check(apply.IsEnabled && ((RadioButton)opts[1]).IsChecked == true, "refresh preserves target");
            s.State = Power.Off;
            s.Items.Remove(s.Vpn);
            panel.Show(s.Read());
            Check(!opts[1].IsEnabled && panel.Find<Button>("Stop").Visibility == Visibility.Collapsed, "no VPN");
            Check(!apply.IsEnabled && ((RadioButton)opts[0]).IsChecked == false, "no fallback when VPN disappears");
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
            var wifiRow = (RadioButton)options[0];
            Check(wifiRow.IsChecked == true && (string)wifiRow.DataContext == "Active", "select external active source");
            Check(panel.Find<Button>("Apply").IsEnabled, "active source action available");
            Capture(panel, "confirmed", 432);
            Check(((StackPanel)wifiRow.Template.FindName("marker", wifiRow)).Visibility == Visibility.Visible,
                "active marker rendered");
            ((RadioButton)options[1]).IsChecked = true;
            Check(title.Text.Contains("via Wi-Fi") && (string)panel.Find<Button>("Apply").Content == "Switch to VPN",
                "choice leaves current source intact");
            Capture(panel, "active-wifi", 432);
            Check((string)wifiRow.DataContext == "Active" && wifiRow.IsChecked == false, "keep marker on actual source");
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
                    Check(apply.IsEnabled && panel.Find<TextBlock>("Status").Text.StartsWith("On"), "enabled after start");
                    Check(((RadioButton)choices[1]).IsChecked == true && (string)apply.Content == "Restart with VPN",
                        "reselect successfully started VPN");
                    Check(choices[0].IsEnabled && choices[1].IsEnabled, "both available after start");
                    var sharing = panel.Find<TextBlock>("Sharing");
                    Check(sharing.Text.StartsWith("Started with VPN"), "old Wi-Fi sample suppressed after start");
                    Capture(panel, "pending", 432);
                    var pending = (RadioButton)choices[1];
                    Check((string)pending.DataContext == "Pending" &&
                        ((StackPanel)pending.Template.FindName("marker", pending)).Visibility == Visibility.Visible,
                        "pending marker rendered");
                    await panel.Refresh();
                    Check(sharing.Text.StartsWith("Started with VPN"), "pending source survives refocus");
                    Check(pending.IsChecked == true && apply.IsEnabled, "refocus keeps checked source");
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
                    Check(((RadioButton)choices[0]).IsChecked == true && apply.IsEnabled, "Wi-Fi selected after switch");
                    sim.ClientCount = 0;
                    await panel.CheckChanges();
                    Capture(panel, "pending-wifi", 432);
                    Check(panel.Find<TextBlock>("Status").Text.Contains("0 devices"), "refresh after switch");
                    sim.ClientCount = 1;
                    await panel.CheckChanges();
                    Check(panel.Find<TextBlock>("Status").Text.Contains("1 device"), "automatic client count update");
                    await Task.Delay(20);
                    sim.Report = new SharingReport { Source = sim.Wifi, SharedUntil = DateTimeOffset.UtcNow };
                    await panel.Refresh();
                    Check(sharing.Text.StartsWith("Sharing via Wi-Fi"), "Wi-Fi status confirmed");
                    Check((string)((RadioButton)choices[0]).DataContext == "Active" && ((RadioButton)choices[0]).IsChecked == true,
                        "checked dot follows Windows confirmation");
                    Check((string)apply.Content == "Restart with Wi-Fi", "same adapter says restart");
                    await panel.Change(true);
                    Check(sim.State == Power.Off && apply.IsEnabled && (string)apply.Content == "Start hotspot with Wi-Fi",
                        "ready to restart after turn off");
                    Check(((RadioButton)choices[0]).IsChecked == true && (string)((RadioButton)choices[0]).DataContext == "",
                        "retain Wi-Fi without claiming it is active while off");
                    Capture(panel, "off-after-use", 432);
                    sim.FailStart = true;
                    ((RadioButton)choices[1]).IsChecked = true;
                    await panel.Change(false);
                    Check(!panel.Changing && apply.IsEnabled && panel.Find<TextBlock>("Info").Text == "Start denied.", "denied start and retry");
                    Capture(panel, "failure", 432);
                    await ExternalChanges();
                    await RefreshDuringSwitch();
                    await TrayActions();
                    await StartupActions();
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

        static async Task StartupActions()
        {
            Check(App.TrayOnly(new[] { "--TRAY" }) && !App.TrayOnly(new string[0]) &&
                !App.TrayOnly(new[] { "--tray-extra" }), "only the exact tray switch launches silently");
            string dir = Path.Combine(Path.GetTempPath(), "Hotspot tests " + Guid.NewGuid().ToString("N"));
            string exe = Path.Combine(dir, "Café Switch.exe");
            string path = Path.Combine(dir, StartupShortcut.FileName);
            bool disabled = false;
            var gate = new ManualResetEventSlim(true);
            var link = new StartupShortcut(dir, exe, delegate { gate.Wait(); return disabled; });
            var sim = new Sim(Power.On);
            var panel = new Panel(sim.Read, sim.Read, link);
            var box = panel.Find<CheckBox>("StartWithWindows");
            var option = panel.Startup;
            Directory.CreateDirectory(dir);
            try
            {
                File.WriteAllText(exe, "test target");
                panel.Show(sim.Read());
                await option.Refresh();
                Check(box.IsEnabled && box.IsChecked == false && !File.Exists(path), "opt-in, read never registers");
                using (var item = option.MenuItem(false))
                {
                    Check(item.Enabled && !item.Checked && item.Text == "Start with Windows", "tray mirrors off");
                    item.PerformClick();
                    await option.Refresh();
                }
                Check(link.Read() == StartupState.On && box.IsChecked == true, "tray click checks window");
                Check(link.Set(true) == StartupState.On && Directory.GetFiles(dir, "*.lnk").Length == 1,
                    "repeat enable keeps one verified shortcut");
                Capture(panel, "startup", 432);
                using (var item = option.MenuItem(false))
                    Check(item.Checked && item.Enabled, "tray shows registration");
                using (var item = option.MenuItem(true))
                    Check(!item.Enabled, "no changes during menu load");

                var other = new StartupShortcut(dir, Path.Combine(dir, "Other.exe"), () => false);
                Check(other.Read() == StartupState.Conflict, "shortcut for a different executable");
                Reject(() => Task.FromResult(other.Set(false)), "different copy cannot remove shortcut");
                Reject(() => Task.FromResult(other.Set(true)), "different copy cannot replace shortcut");
                Check(link.Read() == StartupState.On, "original preserved");
                disabled = true;
                await option.Refresh();
                using (var item = option.MenuItem(false))
                    Check(item.Checked && item.Text.Contains("disabled") && item.ToolTipText.Contains("Settings"),
                        "Windows disablement reported separately");
                Capture(panel, "startup-disabled", 352);
                box.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
                await option.Refresh();
                Check(box.IsChecked == false && !File.Exists(path) && link.Set(false) == StartupState.Off,
                    "window removes only the shortcut, repeat disable harmless");
                disabled = false;
                gate.Reset();
                Task first;
                using (var item = option.MenuItem(true))
                {
                    try
                    {
                        first = option.Toggle();
                        Check(option.Toggle() == first && option.Refresh() == first, "share the in-flight save");
                        option.Render(item);
                        Check(option.Saving && !item.Enabled && !box.IsEnabled, "no edits while saving");
                    }
                    finally { gate.Set(); }
                    await first;
                    option.Render(item);
                    Check(item.Enabled && item.Checked && !option.Saving, "late startup result enables menu");
                }
                Check(box.IsChecked == true && link.Read() == StartupState.On, "coalesce repeated clicks during a save");
                File.Delete(path);
                await option.Refresh();
                Check(box.IsChecked == false, "refresh notices external removal");
                File.WriteAllText(path, "unrelated file");
                await option.Refresh();
                using (var item = option.MenuItem(false))
                    Check(!item.Enabled && !box.IsEnabled, "unexpected file disables both controls");
                Reject(() => Task.FromResult(link.Set(false)), "malformed shortcut protected");
                Check(File.ReadAllText(path) == "unrelated file", "preserve unexpected contents");
                Check(new StartupShortcut("", exe, () => false).Read() == StartupState.Unavailable,
                    "no fallback to working directory");
                Check(sim.Calls == "" && sim.State == Power.On, "startup actions never touch the hotspot");
            }
            finally
            {
                gate.Dispose();
                File.Delete(path);
                File.Delete(exe);
                Directory.Delete(dir);
            }
        }

        static async Task ExternalChanges()
        {
            var sim = new Sim(Power.On);
            var panel = new Panel(sim.Read);
            var rows = panel.Find<StackPanel>("Options").Children;
            var apply = panel.Find<Button>("Apply");
            sim.Report = new SharingReport { Source = sim.Wifi, SharedUntil = DateTimeOffset.UtcNow.AddSeconds(-5) };
            await panel.Refresh();
            sim.State = Power.Changing;
            await panel.CheckChanges();
            Check(!apply.IsEnabled && !rows[0].IsEnabled, "disable only during transition");
            sim.State = Power.Off;
            await panel.CheckChanges();
            Check(apply.IsEnabled && rows[0].IsEnabled && rows[1].IsEnabled, "external stop recovers controls");
            Check(((RadioButton)rows[0]).IsChecked == true, "external stop keeps last source");
            sim.State = Power.On;
            await Task.Delay(20);
            sim.Report = new SharingReport { Source = sim.Vpn, SharedUntil = DateTimeOffset.UtcNow };
            await panel.CheckChanges();
            Check((string)((RadioButton)rows[1]).DataContext == "Active" && ((RadioButton)rows[1]).IsChecked == true,
                "follow external source change");
            ((RadioButton)rows[0]).IsChecked = true;
            sim.Items.Insert(0, sim.Make(Kind.Wifi, "Alpha"));
            panel.NetworkChanged(null, EventArgs.Empty);
            await panel.CheckChanges();
            Check(((RadioButton)rows[1]).IsChecked == true && (string)((RadioButton)rows[2]).DataContext == "Active",
                "adapter ordering does not transfer selection");
            await panel.Refresh();
            Check(((RadioButton)rows[1]).IsChecked == true && (string)apply.Content == "Switch to Wi-Fi",
                "keep explicit choice through F5");
            sim.Items.Remove(sim.Wifi);
            sim.Items.Add(sim.Make(Kind.Wifi, sim.Wifi.Name));
            await panel.Refresh();
            Check(((RadioButton)rows[1]).IsChecked == false, "replacement with same name is not selected");
            foreach (var adapter in sim.Items) adapter.Problem = "Waiting for internet";
            panel.NetworkChanged(null, EventArgs.Empty);
            await panel.CheckChanges();
            Check(!apply.IsEnabled && rows.Cast<RadioButton>().All(r => !r.IsEnabled), "unready adapters blocked");
            foreach (var adapter in sim.Items) adapter.Problem = null;
            await panel.CheckChanges();
            Check(apply.IsEnabled && rows.Cast<RadioButton>().All(r => r.IsEnabled), "recover after transient outage");
            Check(sim.Calls == "", "all refresh paths are read only");
        }

        static async Task RefreshDuringSwitch()
        {
            var sim = new Sim(Power.On);
            sim.Report = new SharingReport { Source = sim.Wifi, SharedUntil = DateTimeOffset.UtcNow.AddSeconds(-5) };
            var old = sim.Read();
            var gate = new TaskCompletionSource<bool>();
            int count = 0;
            var panel = new Panel(delegate
            {
                if (Interlocked.Increment(ref count) != 1) return sim.Read();
                if (!gate.Task.Wait(3000)) throw new TimeoutException();
                return old;
            }, sim.Read);
            panel.Show(old);
            var options = panel.Find<StackPanel>("Options").Children;
            var refresh = panel.Refresh();
            try
            {
                Check(Object.ReferenceEquals(refresh, panel.Refresh()), "overlapping menu and panel reads share one scan");
                Check(options[0].IsEnabled && options[1].IsEnabled, "background read leaves rows enabled");
                ((RadioButton)options[1]).IsChecked = true;
                await panel.Change(false);
            }
            finally { gate.TrySetResult(true); }
            await refresh;
            Check((string)((RadioButton)options[1]).DataContext == "Pending" &&
                ((RadioButton)options[1]).IsChecked == true && panel.Find<Button>("Apply").IsEnabled,
                "old scan cannot override a successful switch");
            Check(sim.Calls == "stop[CloudflareWARP]", "no extra action from delayed refresh");
        }

        static async Task TrayActions()
        {
            var sim = new Sim(Power.Off);
            var panel = new Panel(sim.Read);
            await panel.Refresh();
            Func<string, bool> noDialog = text => { throw new Exception("Unexpected prompt: " + text); };
            var commands = TrayCommand.List(panel).ToArray();
            Check(commands.Length == 2 && commands.All(c => c.Enabled && !c.Stop && !c.Current), "tray off choices");
            Check(commands[0].Text == "Start with Wi-Fi" && commands[1].Text.Contains("Start with VPN"), "tray start labels");
            Check(await commands[1].Run(panel, noDialog) == null && sim.Calls == "[CloudflareWARP]", "tray starts VPN");
            Check(await commands[0].Run(panel, noDialog) != null && sim.Calls == "[CloudflareWARP]", "stale start blocked");
            commands = TrayCommand.List(panel).ToArray();
            Check(commands.Length == 3 && commands[2].Stop && commands[2].Enabled, "tray turn off available");
            Check(commands[1].Current && !commands[1].Enabled && commands[1].Text.Contains("Pending"), "pending VPN marked");
            Check(commands[0].Text == "Switch to Wi-Fi" && commands[0].Enabled, "tray switch choice");
            int prompts = 0;
            Func<string, bool> decline = text => { prompts++; return false; };
            await commands[0].Run(panel, decline);
            await commands[2].Run(panel, decline);
            Check(prompts == 2 && sim.Calls == "[CloudflareWARP]", "tray cancels both disruptive actions");
            await commands[0].Run(panel, text => true);
            Check(sim.Calls == "[CloudflareWARP]stop[Wi-Fi]", "tray switches to Wi-Fi");
            Check(panel.Active == sim.Wifi && panel.Find<Button>("Apply").Content.ToString() == "Restart with Wi-Fi",
                "tray updates main panel");
            await Task.Delay(20);
            sim.Report = new SharingReport { Source = sim.Wifi, SharedUntil = DateTimeOffset.UtcNow };
            sim.ClientCount = 0;
            await panel.Refresh();
            commands = TrayCommand.List(panel).ToArray();
            Check(commands[0].Current && commands[0].Text.Contains("Active") && !commands[0].Enabled,
                "current source cannot be accidentally restarted");
            sim.ClientCount = 1;
            await commands[2].Run(panel, decline);
            Check(prompts == 3 && sim.State == Power.On, "newly connected device triggers warning");
            sim.ClientCount = 0;
            await commands[2].Run(panel, noDialog);
            Check(sim.State == Power.Off && sim.Calls.EndsWith("stop"), "tray stops empty hotspot directly");
            string before = sim.Calls;
            Check(await commands[2].Run(panel, noDialog) != null && sim.Calls == before, "stale stop blocked");
            var second = sim.Make(Kind.Vpn, "Second VPN");
            sim.Items.Add(second);
            await panel.Refresh();
            commands = TrayCommand.List(panel).ToArray();
            Check(commands.Length == 3 && commands[2].Text.Contains(second.Name), "tray distinguishes multiple VPNs");
            sim.Items.Remove(second);
            Check(await commands[2].Run(panel, noDialog) != null && sim.Calls == before, "removed adapter is never replaced");
            sim.Items.Remove(sim.Vpn);
            await panel.Refresh();
            commands = TrayCommand.List(panel).ToArray();
            Check(!commands[1].Enabled && commands[1].Text == "VPN unavailable", "absent VPN unavailable");
            sim.FailStart = true;
            Check(await commands[0].Run(panel, noDialog) == "Start denied." && !panel.Busy, "tray receives actionable failure");
            sim.FailStart = false;
            sim.Gate = new TaskCompletionSource<bool>();
            var pending = commands[0].Run(panel, noDialog);
            Check(!TrayCommand.List(panel).Any(c => c.Enabled), "all tray changes disabled while busy");
            Check(await commands[0].Run(panel, noDialog) != null, "tray rejects duplicate click");
            sim.Gate.SetResult(true);
            await pending;
            Check(sim.State == Power.On && panel.Active == sim.Wifi, "tray can start Wi-Fi");
            panel.Show(new Snapshot { State = Power.Changing });
            Check(TrayCommand.List(panel).All(c => !c.Enabled), "changing state disables tray commands");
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
