using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using Forms = System.Windows.Forms;

namespace HotspotSwitch
{
    // Each command owns its original adapter identity and power state.
    sealed class TrayCommand
    {
        public string Text, Hint;
        public Source Target;
        public Power Expected;
        public bool Stop, Enabled, Current;

        public static IEnumerable<TrayCommand> List(Panel panel)
        {
            var state = panel.Current;
            if (state == null) yield break;
            bool on = state.State == Power.On;
            foreach (var kind in new[] { Kind.Wifi, Kind.Vpn })
            {
                string mode = kind == Kind.Wifi ? "Wi-Fi" : "VPN";
                var sources = state.Sources.Where(s => s.Kind == kind).OrderBy(s => s.Name).ToArray();
                if (sources.Length == 0)
                    yield return new TrayCommand { Text = mode + " unavailable" };
                foreach (var source in sources)
                {
                    bool current = source.Matches(panel.Active);
                    string label = mode;
                    if (kind == Kind.Vpn || sources.Length > 1)
                        label += " (" + (sources.Length > 1 ? source.Name : source.Detail ?? source.Name) + ")";
                    string text = current ? label + (panel.Confirmed ? "  ·  Active" : "  ·  Pending")
                        : !source.Ready ? label + " unavailable"
                        : (on ? "Switch to " : "Start with ") + label;
                    yield return new TrayCommand {
                        Text = text, Target = source, Expected = state.State, Current = current,
                        Hint = source.Problem ?? source.Detail ?? source.Name,
                        Enabled = state.Stable && !panel.Busy && source.Ready && !current
                    };
                }
            }
            if (on)
                yield return new TrayCommand { Text = "Turn off hotspot", Stop = true,
                    Expected = Power.On, Enabled = !panel.Busy };
        }

        public async Task<string> Run(Panel panel, Func<string, bool> confirm)
        {
            if (!Enabled || panel.Busy || panel.Current == null || panel.Current.State != Expected)
                return "Hotspot status changed. Open the menu again.";
            if (Expected == Power.On && (panel.Current.Clients != 0 || panel.Current.Radio == null ||
                panel.Current.Radio.Clients != 0))
            {
                string question = Stop ? "Turn off the hotspot?" : "Switch to " + Target.Summary + "?";
                if (!confirm(question + "\n\nConnected devices will disconnect.")) return null;
            }
            return await panel.Change(Stop, Target, Expected);
        }
    }

    sealed class Tray : IDisposable
    {
        readonly Lazy<Panel> lazyPanel;
        readonly Func<Panel, Window> createWindow;
        Panel panel { get { return lazyPanel.Value; } }
        Window window;
        readonly Application app;
        readonly Forms.NotifyIcon icon;
        readonly Forms.ContextMenuStrip menu = new Forms.ContextMenuStrip();
        readonly Icon image;
        Forms.ToolStripMenuItem startupItem;
        bool exiting, explained, confirming;
        int generation;

        public Tray(Application app, Func<Panel> createPanel, Func<Panel, Window> createWindow)
        {
            // Sign-in needs only the icon. Both factories run on the UI thread.
            lazyPanel = new Lazy<Panel>(createPanel);
            this.createWindow = createWindow;
            this.app = app;
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Hotspot.ico"))
                image = new Icon(stream, Forms.SystemInformation.SmallIconSize);
            menu.Renderer = new Forms.ToolStripSystemRenderer();
            menu.ShowImageMargin = false;
            menu.ShowCheckMargin = true;
            menu.Opening += delegate(object sender, System.ComponentModel.CancelEventArgs e)
            {
                FillMenu(true);
                e.Cancel = false;
            };
            // A redirected Startup folder can be slow. Let the hotspot and
            // startup commands become usable independently of each other.
            menu.Opened += async delegate
            {
                await panel.Startup.Refresh();
                if (!exiting && menu.Visible) panel.Startup.Render(startupItem);
            };
            menu.Opened += async delegate
            {
                int id = ++generation;
                if (!panel.Busy && !confirming) await panel.Refresh();
                if (!exiting && id == generation && menu.Visible) FillMenu(false);
            };
            menu.Closed += delegate { generation++; };
            icon = new Forms.NotifyIcon {
                Icon = image, Text = "Hotspot Switch — right-click for controls",
                ContextMenuStrip = menu, Visible = true
            };
            icon.MouseClick += delegate(object sender, Forms.MouseEventArgs e)
            {
                if (e.Button == Forms.MouseButtons.Left) Restore();
            };
            app.SessionEnding += delegate { exiting = true; };
        }

        void InitializeWindow()
        {
            app.MainWindow = window = createWindow(panel);
            window.Closing += delegate(object sender, System.ComponentModel.CancelEventArgs e)
            {
                if (exiting) return;
                e.Cancel = true;
                Hide();
            };
            window.StateChanged += delegate { if (window.WindowState == WindowState.Minimized) Hide(); };
        }

        public void Restore()
        {
            if (exiting) return;
            if (window == null) InitializeWindow();
            if (!window.IsVisible) window.Show();
            if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
            window.Activate();
        }

        void Hide()
        {
            if (exiting) return;
            window.Hide();
            if (explained) return;
            explained = true;
            Notify("Right-click the tray icon for hotspot controls or Exit. Left-click to reopen the window.", false);
        }

        void Notify(string message, bool error)
        {
            if (!exiting)
                icon.ShowBalloonTip(3500, "Hotspot Switch", message, error ? Forms.ToolTipIcon.Warning : Forms.ToolTipIcon.Info);
        }

        void FillMenu(bool loading)
        {
            bool busy = panel.Busy || confirming;
            menu.SuspendLayout();
            try
            {
                while (menu.Items.Count > 0) menu.Items[0].Dispose();
                string status = busy ? "Updating hotspot…" : loading ? "Checking connections…" :
                    "Hotspot " + panel.StatusText.ToLowerInvariant();
                menu.Items.Add(new Forms.ToolStripLabel(status));
                menu.Items.Add(new Forms.ToolStripSeparator());
                foreach (var command in TrayCommand.List(panel))
                {
                    var item = new Forms.ToolStripMenuItem(command.Text.Replace("&", "&&")) {
                        Enabled = !loading && !busy && command.Enabled,
                        Checked = command.Current, ToolTipText = command.Hint ?? ""
                    };
                    item.Click += async delegate { await Invoke(command); };
                    menu.Items.Add(item);
                }
                menu.Items.Add(new Forms.ToolStripSeparator());
                menu.Items.Add("Open Hotspot Switch", null, delegate { Restore(); });
                startupItem = panel.Startup.MenuItem(loading);
                menu.Items.Add(startupItem);
                menu.Items.Add("Exit", null, delegate
                {
                    if (panel.Busy || confirming || panel.Startup.Saving) return;
                    exiting = true;
                    app.Shutdown();
                }).Enabled = !busy && !panel.Startup.Saving;
            }
            finally { menu.ResumeLayout(true); }
        }

        async Task Invoke(TrayCommand command)
        {
            if (exiting || confirming || panel.Busy) return;
            bool cancelled = false;
            try
            {
                string error = await command.Run(panel, delegate(string question)
                {
                    confirming = true;
                    try
                    {
                        cancelled = MessageBox.Show(question, "Hotspot Switch", MessageBoxButton.YesNo,
                            MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes;
                        return !cancelled;
                    }
                    finally { confirming = false; }
                });
                if (cancelled) return;
                if (error != null) Notify(error, true);
                else Notify(command.Stop ? "Hotspot turned off." : "Hotspot started with " + command.Target.Summary + ".", false);
            }
            catch (Exception e) { Notify("Check the hotspot in Windows Settings. " + e.Message, true); }
            finally { if (!exiting && menu.Visible) FillMenu(false); }
        }

        public void Dispose()
        {
            exiting = true;
            icon.Visible = false;
            icon.Dispose();
            menu.Dispose();
            image.Dispose();
        }
    }
}
