using System;
using System.Diagnostics;
using System.Linq;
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
[assembly: AssemblyVersion("1.1.0.0")]

namespace HotspotSwitch
{
    sealed class Panel
    {
        public readonly FrameworkElement Root;
        readonly Button refresh, apply, stop, settings;
        readonly StackPanel options;
        readonly TextBlock info, status;
        readonly Controller controller;
        readonly Func<Snapshot> scan;
        Source choice, started, reported;
        DateTimeOffset changedAt;
        Snapshot view;
        bool busy;
        public bool Changing { get; private set; }
        public T Find<T>(string name) where T : class { return (T)Root.FindName(name); }

        public Panel(Func<Snapshot> scan) : this(scan, scan) { }

        internal Panel(Func<Snapshot> scan, Func<Snapshot> controls)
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

        void Add(Source item)
        {
            var button = new RadioButton {
                Content = item.Label, GroupName = "Source",
                Tag = item.Problem ?? (item.Ready ? item.Detail ?? item.Name : "Unavailable. Refresh to try again."),
                IsEnabled = item.Ready && view.Stable
            };
            if (item.Name != null) button.ToolTip = item.Name;
            AutomationProperties.SetName(button, item.Label + ", " + button.Tag);
            button.Checked += delegate
            {
                choice = item;
                bool on = view.State == Power.On;
                ActionLabel();
                apply.IsEnabled = !busy && item.Ready && view.Stable;
                Message(on ? "Switching restarts the hotspot and disconnects all devices. Check their public IP after reconnecting."
                           : "Your PC keeps its current VPN settings. Check the public IP on a connected device.", false);
            };
            options.Children.Add(button);
        }

        void ActionLabel()
        {
            bool on = view.State == Power.On;
            if (choice == null) apply.Content = on ? "Switch source" : "Start hotspot";
            else apply.Content = (!on ? "Start hotspot with " : choice.Matches(reported)
                ? "Restart with " : "Switch to ") + (choice.Kind == Kind.Wifi ? "Wi-Fi" : "VPN");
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
                started = null;
                if (current.State == Power.Off) changedAt = DateTimeOffset.UtcNow;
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
                detail.Text = "Windows has no clear recent report. Refresh in a minute.";
            }
            card.Background = Ink(reported == null ? "#E2EAF3" : "#E0F2ED");
            title.Foreground = Ink(reported == null ? "#254567" : "#005D49");
            card.Visibility = Visibility.Visible;
        }

        internal void Show(Snapshot snapshot, string note = null, bool error = false)
        {
            view = snapshot;
            choice = null;
            options.Children.Clear();
            bool on = view.State == Power.On;
            var color = Ink(on ? "#00735B" : "#4D6176");
            Find<Path>("Waves").Stroke = Find<Ellipse>("Center").Fill = status.Foreground = color;
            StatusLabel(view);
            stop.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            DisplaySharing(view);
            ActionLabel();
            apply.IsEnabled = false;
            foreach (Kind kind in new[] { Kind.Wifi, Kind.Vpn })
            {
                var group = view.Sources.Where(s => s.Kind == kind).OrderBy(s => s.Name).ToArray();
                if (group.Length == 0)
                    Add(new Source { Kind = kind, Problem = kind == Kind.Wifi ?
                        "No connected Wi-Fi adapter" : "No supported VPN connected" });
                else foreach (var src in group) Add(src);
            }
            Message(note ?? view.Notice ?? (on ?
                "Switching sources will disconnect all devices until the hotspot restarts." :
                "Choose a source to start sharing. Your PC keeps its current VPN settings."), error);
        }

        async Task Read(string note, bool error)
        {
            try { Show(await Task.Run(scan), note, error); }
            catch (Exception e) { Show(new Snapshot(), (note == null ? "" : note + " ") + Failure(e), true); }
        }

        public async Task Refresh()
        {
            if (busy) return;
            Lock(true);
            status.Text = "Checking connections\u2026";
            try { await Read(null, false); }
            finally { Lock(false); }
        }

        // Update the status without discarding a selection or stealing keyboard focus.
        internal async Task UpdateStatus()
        {
            if (busy || view == null) return;
            var previous = view;
            Snapshot next;
            try { next = await Task.Run(scan); }
            catch { next = new Snapshot { Notice = "Could not read Windows status. Refresh to retry." }; }
            if (busy || previous != view) return;
            if (next.State != previous.State || next.Sources.Count != previous.Sources.Count
                || next.Sources.Any(s => !previous.Sources.Any(p => s.Matches(p) && s.Problem == p.Problem && s.Ready == p.Ready)))
            {
                Show(next);
                return;
            }
            view = next;
            DisplaySharing(next);
            StatusLabel(next);
            ActionLabel();
        }

        static string Failure(Exception e)
        {
            if (e is UnauthorizedAccessException)
                return "Windows denied access. Check Mobile hotspot in Settings.";
            if (e is InvalidOperationException || e is TimeoutException) return e.Message;
            return "Windows could not complete the request (0x" + e.HResult.ToString("X8") + "). Check hotspot settings.";
        }

        internal async Task Change(bool turnOff)
        {
            if (busy || view == null || !view.Stable || (!turnOff && choice == null)) return;
            Changing = true;
            Lock(true);
            Find<Border>("SourcePanel").Visibility = Visibility.Collapsed;
            apply.Content = turnOff ? "Turning off\u2026" : view.State == Power.On ? "Switching\u2026" : "Starting\u2026";
            string message;
            bool error = false;
            try
            {
                if (turnOff)
                {
                    await Task.Run(() => controller.TurnOff());
                    message = "Hotspot turned off. Choose a source to start again.";
                }
                else
                {
                    await Task.Run(() => controller.Apply(choice, view.State));
                    started = choice;
                    changedAt = DateTimeOffset.UtcNow;
                    message = "Check the public IP on a connected device to verify its route.";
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
            finally { Changing = false; Lock(false); }
        }
    }

    static class App
    {
        [STAThread]
        public static void Main()
        {
            bool first;
            using (var single = new Mutex(true, @"Local\HotspotSwitch-5f725626", out first))
            {
                if (!first)
                {
                    MessageBox.Show("Hotspot Switch is already open. Select it on the taskbar.", "Hotspot Switch");
                    return;
                }
                try
                {
                    var app = new Application();
                    var panel = new Panel(WindowsNetwork.Scan, WindowsNetwork.Controls);
                    var win = new Window {
                        Title = "Hotspot Switch", Width = 448, SizeToContent = SizeToContent.Height,
                        MaxHeight = SystemParameters.WorkArea.Height, MaxWidth = SystemParameters.WorkArea.Width,
                        ResizeMode = ResizeMode.CanMinimize, WindowStartupLocation = WindowStartupLocation.CenterScreen,
                        Content = panel.Root, Background = ((ScrollViewer)panel.Root).Background
                    };
                    panel.Show(new Snapshot { Notice = "Looking for available sources\u2026" });
                    var updates = new DispatcherTimer();
                    updates.Tick += async delegate
                    {
                        updates.Interval = TimeSpan.FromMinutes(1);
                        await panel.UpdateStatus();
                    };
                    win.Activated += async delegate
                    {
                        // Check just after the minute boundary, when Windows usually posts a sample.
                        updates.Interval = TimeSpan.FromSeconds((62 - DateTime.UtcNow.Second) % 60 + 1);
                        updates.Start();
                        await panel.Refresh();
                    };
                    win.Deactivated += delegate { updates.Stop(); };
                    win.Closed += delegate { updates.Stop(); };
                    win.PreviewKeyDown += async delegate(object sender, KeyEventArgs e)
                    {
                        if (e.Key == Key.F5) { e.Handled = true; await panel.Refresh(); }
                        if (e.Key == Key.Escape) win.Close();
                    };
                    win.Closing += delegate(object sender, System.ComponentModel.CancelEventArgs e) { e.Cancel = panel.Changing; };
                    app.Run(win);
                }
                catch (Exception e)
                {
                    MessageBox.Show("Open Windows Settings > Network & internet > Mobile hotspot.\n\n" +
                        e.GetBaseException().Message, "Hotspot Switch", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
        }
    }
}
