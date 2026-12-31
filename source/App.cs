using System;
using System.Diagnostics;
using System.Linq;
using System.Net.NetworkInformation;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

[assembly: AssemblyTitle("Hotspot Switch")]
[assembly: AssemblyProduct("Hotspot Switch")]
[assembly: AssemblyVersion("1.4.0.0")]

namespace HotspotSwitch
{
    sealed class Panel
    {
        public readonly FrameworkElement Root;
        internal StartupOption Startup { get; private set; }
        readonly Button refresh, apply, stop, settings;
        readonly StackPanel options;
        readonly TextBlock info, status;
        readonly Controller controller;
        readonly Func<Snapshot> scan;
        Source choice, started, reported;
        bool manualChoice, rendering;
        Task reading = Task.FromResult(0);
        DateTimeOffset nextReport, retryUntil;
        volatile bool networkChanged;
        DateTimeOffset changedAt;
        Snapshot view;
        bool busy;
        internal Snapshot Current { get { return view; } }
        internal Source Active { get { return view != null && view.State == Power.On ? reported ?? started : null; } }
        internal bool Confirmed { get { return reported != null; } }
        internal bool Busy { get { return busy; } }
        internal string StatusText { get { return status.Text; } }
        public bool Changing { get; private set; }
        public T Find<T>(string name) where T : class { return (T)Root.FindName(name); }

        public Panel(Func<Snapshot> scan) : this(scan, scan) { }

        internal Panel(Func<Snapshot> scan, Func<Snapshot> controls, StartupShortcut shortcut = null)
        {
            this.scan = scan;
            controller = new Controller(controls);
            using (var input = Assembly.GetExecutingAssembly().GetManifestResourceStream("Panel.xaml"))
                Root = (FrameworkElement)XamlReader.Load(input);
            refresh = Find<Button>("Refresh");
            apply = Find<Button>("Apply");
            stop = Find<Button>("Stop");
            settings = Find<Button>("Settings");
            options = Find<StackPanel>("Options");
            info = Find<TextBlock>("Info");
            status = Find<TextBlock>("Status");
            Startup = new StartupOption(Find<CheckBox>("StartWithWindows"), shortcut ?? new StartupShortcut());

            refresh.Click += async delegate { await Refresh(); };
            apply.Click += async delegate { await Change(false); };
            stop.Click += async delegate
            {
                if (busy) return;
                busy = true;
                bool ok = MessageBox.Show(Window.GetWindow(Root),
                    "Turn off the hotspot? All connected devices will disconnect.", "Hotspot Switch",
                    MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;
                busy = false;
                if (ok) await Change(true);
            };
            settings.Click += delegate
            {
                try { Process.Start(new ProcessStartInfo("ms-settings:network-mobilehotspot") { UseShellExecute = true }); }
                catch { Message("Open Settings > Network & internet > Mobile hotspot.", true); }
            };
        }

        static Brush Ink(string color) { return (Brush)new BrushConverter().ConvertFromString(color); }

        void Message(string text, bool error)
        {
            info.Text = text;
            info.Foreground = Ink(error ? "#A32726" : "#41566E");
        }

        void Lock(bool value)
        {
            busy = value;
            refresh.IsEnabled = options.IsEnabled = stop.IsEnabled = !value;
            settings.IsEnabled = !Changing;
            apply.IsEnabled = !value && choice != null && choice.Ready && view.Stable;
        }

        void SelectRow(object sender, RoutedEventArgs args)
        {
            if (rendering || busy) return;
            choice = (Source)((RadioButton)sender).CommandParameter;
            manualChoice = true;
            ActionLabel();
            Message(view.State == Power.On ? "Switching restarts the hotspot and disconnects all devices. Check their public IP after reconnecting."
                       : "Your PC keeps its current VPN settings. Check the public IP on a connected device.", false);
        }

        void SetRow(int index, Source item, Source active)
        {
            // Reuse the controls so refreshing the same list preserves keyboard focus.
            if (index == options.Children.Count)
            {
                var row = new RadioButton();
                row.Checked += SelectRow;
                options.Children.Add(row);
            }
            var button = (RadioButton)options.Children[index];
            string marker = !item.Matches(active) ? "" : reported != null ? "Active" : "Pending";
            button.CommandParameter = item;
            button.DataContext = marker;
            button.Content = item.Label;
            button.Tag = item.Problem ?? (item.Ready ? item.Detail ?? item.Name : "Unavailable. Refresh to try again.");
            button.IsEnabled = item.Ready && view.Stable;
            button.ToolTip = item.Name;
            button.IsChecked = item.Matches(choice) && item.Ready;
            AutomationProperties.SetName(button, item.Label + ", " + button.Tag + (marker == "" ? "" : ", " + marker));
        }

        void RenderOptions(Source active)
        {
            int count = 0;
            rendering = true;
            try
            {
                foreach (Kind kind in new[] { Kind.Wifi, Kind.Vpn })
                {
                    var group = view.Sources.Where(s => s.Kind == kind).OrderBy(s => s.Name).ToArray();
                    if (group.Length == 0)
                        SetRow(count++, new Source { Kind = kind, Problem = kind == Kind.Wifi ?
                            "No connected Wi-Fi adapter" : "No supported VPN connected" }, active);
                    else foreach (var src in group) SetRow(count++, src, active);
                }
                while (options.Children.Count > count) options.Children.RemoveAt(count);
            }
            finally { rendering = false; }
        }

        void ActionLabel()
        {
            bool on = view.State == Power.On;
            if (choice == null) apply.Content = on ? "Switch source" : "Start hotspot";
            else apply.Content = (!on ? "Start hotspot with " : choice.Matches(reported ?? started)
                ? "Restart with " : "Switch to ") + (choice.Kind == Kind.Wifi ? "Wi-Fi" : "VPN");
            apply.IsEnabled = !busy && view.Stable && choice != null && choice.Ready;
        }

        void StatusLabel(Snapshot current)
        {
            status.Text = current.State == Power.On ? "On" : current.State == Power.Off ? "Off" :
                current.State == Power.Changing ? "Changing\u2026" : "Status unavailable";
            if (current.State == Power.On && current.Clients.HasValue)
                status.Text += "  \u00b7  " + current.Clients + (current.Clients == 1 ? " device connected" : " devices connected");
        }

        void DisplaySharing(Snapshot current)
        {
            var card = Find<Border>("SourcePanel");
            var title = Find<TextBlock>("Sharing");
            var detail = Find<TextBlock>("Reported");
            reported = null;
            title.Text = detail.Text = "";
            card.Visibility = Visibility.Collapsed;
            if (current.State != Power.On)
            {
                if (current.State == Power.Off || current.State == Power.Changing)
                {
                    started = null;
                    changedAt = DateTimeOffset.UtcNow;
                }
                return;
            }
            var now = DateTimeOffset.UtcNow;
            var report = current.Sharing;
            if (report != null && report.SharedUntil > changedAt && report.SharedUntil <= now
                && report.SharedUntil > now.AddSeconds(-SharingReport.MaxAgeSeconds)
                && current.Sources.Count(x => x.Matches(report.Source)) == 1)
            {
                reported = report.Source;
                started = null;
                title.Text = "Sharing via " + reported.Summary;
                detail.Text = "Windows report at " + report.SharedUntil.ToLocalTime().ToString("HH:mm:ss")
                    + "  \u00b7  May lag by a minute";
            }
            else if (started != null && changedAt > now.AddSeconds(-SharingReport.MaxAgeSeconds)
                     && current.Sources.Any(s => s.Matches(started) && s.Ready))
            {
                title.Text = "Started with " + started.Summary;
                detail.Text = "Waiting for Windows to confirm the sharing source.";
            }
            else
            {
                started = null;
                title.Text = "Sharing source unavailable";
                detail.Text = "Waiting for a recent Windows report. Updates automatically.";
            }
            card.Background = Ink(reported == null ? "#E2EAF3" : "#E0F2ED");
            title.Foreground = Ink(reported == null ? "#254567" : "#005D49");
            card.Visibility = Visibility.Visible;
        }

        internal void Show(Snapshot snapshot, string note = null, bool error = false)
        {
            var previous = view;
            var previousActive = reported ?? started;
            view = snapshot;
            bool on = view.State == Power.On;
            var color = Ink(on ? "#00735B" : "#4D6176");
            Find<Path>("Waves").Stroke = Find<Ellipse>("Center").Fill = status.Foreground = color;
            StatusLabel(view);
            stop.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            DisplaySharing(view);
            var active = on ? reported ?? started : null;
            // A selected target and the adapter actually sharing are separate.
            // Never transfer a choice to an adapter with a reused name or changed profile.
            if (view.Stable)
            {
                if (manualChoice && !view.Sources.Any(s => s.Ready && s.Matches(choice)))
                    manualChoice = false;
                var desired = manualChoice ? choice : active ?? (on ? choice : previousActive ?? choice);
                var matches = view.Sources.Where(s => s.Ready && s.Matches(desired)).ToArray();
                choice = matches.Length == 1 ? matches[0] : null;
                if (choice == null) manualChoice = false;
            }
            RenderOptions(active);
            ActionLabel();
            if (note == null && previous != null && previous.State == view.State &&
                previous.Notice == view.Notice && view.Stable && choice != null) return;
            Message(note ?? view.Notice ?? (on ?
                "Restarting or switching disconnects devices until the hotspot is back on." :
                "Choose a source to start sharing. Your PC keeps its current VPN settings."), error);
        }

        async Task Read(string note, bool error)
        {
            try { Show(await Task.Run(scan), note, error); }
            catch (Exception e) { Show(new Snapshot(), (note == null ? "" : note + " ") + Failure(e), true); }
        }

        public Task Refresh() { return UpdateStatus(); }

        public void NetworkChanged(object sender, EventArgs e) { networkChanged = true; }

        // The timer only runs with the window active. Read cached radio properties
        // between Windows reports instead of enumerating all network profiles.
        internal async Task CheckChanges()
        {
            if (busy || !reading.IsCompleted) return;
            bool refreshNow = networkChanged || view == null || DateTimeOffset.UtcNow >= nextReport;
            if (!refreshNow && view.Radio != null)
            {
                try
                {
                    refreshNow = view.Radio.State != view.State ||
                        (view.State == Power.On && view.Radio.Clients != view.Clients);
                }
                catch { refreshNow = true; }
            }
            if (refreshNow) await UpdateStatus();
        }

        internal Task UpdateStatus()
        {
            // The window and tray can request the same scan at the same time.
            if (busy) { networkChanged = true; return Task.FromResult(0); }
            if (reading.IsCompleted) reading = ScanStatus();
            return reading;
        }

        async Task ScanStatus()
        {
            if (networkChanged || view == null) retryUntil = DateTimeOffset.UtcNow.AddSeconds(10);
            networkChanged = false;
            var previous = view;
            Snapshot next;
            try { next = await Task.Run(scan); }
            catch (Exception e) { next = new Snapshot { Notice = Failure(e) }; }
            // Discard any scan that overlapped a start, stop or switch.
            if (busy || previous != view) return;
            var now = DateTimeOffset.UtcNow;
            if (previous != null && previous.State != next.State) retryUntil = now.AddSeconds(10);
            // Check quickly for a short time if the adapters are still coming up.
            if (now < retryUntil && (!next.Stable || !next.Sources.Any(s => s.Ready)))
                nextReport = now;
            else if (!next.Stable) nextReport = now.AddSeconds(10);
            else nextReport = now.AddSeconds((62 - now.Second) % 60 + 1);
            Show(next);
        }

        static string Failure(Exception e)
        {
            if (e is UnauthorizedAccessException)
                return "Windows denied access. Check Mobile hotspot in Settings.";
            if (e is InvalidOperationException || e is TimeoutException) return e.Message;
            return "Windows could not complete the request (0x" + e.HResult.ToString("X8") + "). Check hotspot settings.";
        }

        internal Task<string> Change(bool turnOff)
        {
            return Change(turnOff, choice, view == null ? Power.Unknown : view.State);
        }

        // Capture the action the user saw. A stale menu must never turn a start
        // into a restart or select a different adapter after a network change.
        internal async Task<string> Change(bool turnOff, Source target, Power expected)
        {
            if (busy) return "A hotspot change is already in progress.";
            if (view == null || !view.Stable || view.State != expected || (turnOff && expected != Power.On))
                return "The hotspot state changed. Check it and try again.";
            if (!turnOff)
            {
                try { target = view.Resolve(target); }
                catch (InvalidOperationException e) { return e.Message; }
            }
            Changing = true;
            Lock(true);
            Find<Border>("SourcePanel").Visibility = Visibility.Collapsed;
            foreach (RadioButton row in options.Children) row.DataContext = "";
            apply.Content = turnOff ? "Turning off\u2026" : view.State == Power.On ? "Switching\u2026" : "Starting\u2026";
            string message;
            bool error = false;
            try
            {
                if (turnOff)
                {
                    await Task.Run(() => controller.TurnOff());
                    manualChoice = false;
                    message = "Hotspot turned off. Check the selected source before starting again.";
                }
                else
                {
                    await Task.Run(() => controller.Apply(target, expected));
                    started = choice = target;
                    manualChoice = false;
                    changedAt = DateTimeOffset.UtcNow;
                    message = "Check the public IP on a connected device. Restarting disconnects all devices.";
                }
            }
            catch (Exception e)
            {
                started = null;
                changedAt = DateTimeOffset.UtcNow;
                message = Failure(e);
                error = true;
            }
            try { await Read(message, error); }
            finally { Changing = false; Lock(false); networkChanged = true; }
            if (error) return message;
            if (view.State != (turnOff ? Power.Off : Power.On))
                return "Windows has not confirmed the hotspot state. Check it before retrying.";
            return null;
        }
    }

    static class App
    {
        const string RestoreName = @"Local\HotspotSwitch-5f725626-Show";

        internal static bool TrayOnly(string[] args)
        {
            return args.Any(a => String.Equals(a, StartupShortcut.Argument, StringComparison.OrdinalIgnoreCase));
        }

        [STAThread]
        public static void Main(string[] args)
        {
            bool trayOnly = TrayOnly(args);
            bool first;
            // Publish the restore event before acquiring the mutex. A double-click
            // during sign-in can then queue a restore while WPF is still loading.
            using (var signal = new EventWaitHandle(false, EventResetMode.AutoReset, RestoreName))
            using (var single = new Mutex(true, @"Local\HotspotSwitch-5f725626", out first))
            {
                if (!first)
                {
                    if (!trayOnly) signal.Set();
                    return;
                }
                try
                {
                    var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                    var panel = new Panel(WindowsNetwork.Scan, WindowsNetwork.Controls);
                    var win = new Window {
                        Title = "Hotspot Switch", Width = 448, SizeToContent = SizeToContent.Height,
                        MaxHeight = SystemParameters.WorkArea.Height, MaxWidth = SystemParameters.WorkArea.Width,
                        ResizeMode = ResizeMode.CanMinimize, WindowStartupLocation = WindowStartupLocation.CenterScreen,
                        Content = panel.Root, Background = ((ScrollViewer)panel.Root).Background
                    };
                    panel.Show(new Snapshot { Notice = "Looking for available sources\u2026" });
                    var updates = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
                    updates.Tick += async delegate { await panel.CheckChanges(); };
                    win.Activated += async delegate
                    {
                        NetworkChange.NetworkAddressChanged += panel.NetworkChanged;
                        updates.Start();
                        await Task.WhenAll(panel.Refresh(), panel.Startup.Refresh());
                    };
                    win.Deactivated += delegate
                    {
                        updates.Stop();
                        NetworkChange.NetworkAddressChanged -= panel.NetworkChanged;
                    };
                    win.PreviewKeyDown += async delegate(object sender, KeyEventArgs e)
                    {
                        if (e.Key == Key.F5) { e.Handled = true; await panel.Refresh(); }
                        if (e.Key == Key.Escape) win.Close();
                    };
                    app.MainWindow = win;
                    using (var tray = new Tray(panel, win, app))
                    {
                        var wait = ThreadPool.RegisterWaitForSingleObject(signal, delegate
                        {
                            app.Dispatcher.BeginInvoke(new Action(tray.Restore));
                        }, null, Timeout.Infinite, false);
                        // At sign-in the network may still be starting. Scan on first interaction.
                        if (!trayOnly) app.Startup += delegate { tray.Restore(); };
                        try { app.Run(); }
                        finally { wait.Unregister(null); }
                    }
                }
                catch (Exception e)
                {
                    MessageBox.Show("Hotspot Switch could not continue.\n\n" +
                        e.GetBaseException().Message, "Hotspot Switch", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
        }
    }
}
