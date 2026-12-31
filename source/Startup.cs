using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace HotspotSwitch
{
    enum StartupState { Off, On, DisabledByWindows, Conflict, Unavailable }

    // The shortcut itself is the preference. Never keep a separate "enabled" flag.
    sealed class StartupShortcut
    {
        internal const string Argument = "--tray";
        internal const string FileName = "Hotspot Switch.lnk";
        const string Description = "Start Hotspot Switch in the system tray at sign-in";
        readonly string folder, executable;
        readonly Func<bool> disabled;

        public StartupShortcut() : this(Environment.GetFolderPath(Environment.SpecialFolder.Startup,
            Environment.SpecialFolderOption.DoNotVerify), Assembly.GetExecutingAssembly().Location, WindowsDisabled) { }

        internal StartupShortcut(string folder, string executable, Func<bool> disabled)
        {
            this.folder = folder;
            this.executable = executable;
            this.disabled = disabled;
        }

        static bool WindowsDisabled()
        {
            // Best-effort hint only. Never change Windows' Startup Apps decision.
            using (var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\StartupFolder"))
            {
                var value = key == null ? null : key.GetValue(FileName) as byte[];
                return value != null && value.Length >= 4 && (value[0] == 3 || value[0] == 7);
            }
        }

        bool ShortcutMatches(string path, bool create)
        {
            object shell = null, shortcut = null;
            try
            {
                shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true));
                shortcut = ((dynamic)shell).CreateShortcut(path);
                dynamic link = shortcut;
                if (create)
                {
                    link.TargetPath = executable;
                    link.Arguments = Argument;
                    link.WorkingDirectory = Path.GetDirectoryName(executable);
                    link.Description = Description;
                    link.Save();
                }
                return String.Equals((string)link.TargetPath, executable, StringComparison.OrdinalIgnoreCase)
                    && (string)link.Arguments == Argument && (string)link.Description == Description;
            }
            finally
            {
                if (shortcut != null) Marshal.ReleaseComObject(shortcut);
                if (shell != null) Marshal.ReleaseComObject(shell);
            }
        }

        public StartupState Read()
        {
            try
            {
                if (String.IsNullOrWhiteSpace(folder) || !Path.IsPathRooted(folder)) return StartupState.Unavailable;
                string path = Path.Combine(folder, FileName);
                FileAttributes attributes;
                try { attributes = File.GetAttributes(path); }
                catch (FileNotFoundException) { return StartupState.Off; }
                catch (DirectoryNotFoundException) { return StartupState.Off; }
                if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0 ||
                    !ShortcutMatches(path, false)) return StartupState.Conflict;
                return disabled() ? StartupState.DisabledByWindows : StartupState.On;
            }
            catch (Exception) { return StartupState.Unavailable; }
        }

        public StartupState Set(bool enable)
        {
            var before = Read();
            if (before == StartupState.Conflict || before == StartupState.Unavailable)
                throw new InvalidOperationException(Explain(before));
            if (enable == Registered(before)) return before;
            string path = Path.Combine(folder, FileName);
            if (enable)
            {
                if (!File.Exists(executable)) throw new FileNotFoundException("The application has moved.");
                Directory.CreateDirectory(folder);
                // Validate the saved shortcut before publishing it. Never overwrite another entry.
                string temp = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".lnk");
                try
                {
                    if (!ShortcutMatches(temp, true) || !ShortcutMatches(temp, false))
                        throw new IOException("Windows could not verify the startup shortcut.");
                    File.Copy(temp, path, false);
                }
                finally { if (File.Exists(temp)) File.Delete(temp); }
            }
            else File.Delete(path);
            var after = Read();
            if (enable ? !Registered(after) : after != StartupState.Off)
                throw new IOException("Windows could not confirm the new startup setting.");
            return after;
        }

        internal static bool Registered(StartupState state)
        {
            return state == StartupState.On || state == StartupState.DisabledByWindows;
        }

        internal static string Explain(StartupState state)
        {
            switch (state)
            {
                case StartupState.Conflict: return "A different shortcut uses this name. Check Hotspot Switch.lnk in shell:startup.";
                case StartupState.Unavailable: return "Cannot read the Startup folder. Check access to shell:startup.";
                case StartupState.DisabledByWindows: return "Windows disabled this shortcut. Enable Hotspot Switch in Settings > Apps > Startup.";
                default: return "Open in the system tray when you sign in. The hotspot stays unchanged.";
            }
        }
    }

    // Both controls use the same state. Run shortcut I/O off the UI thread and
    // serialize reads and writes so a slow refresh cannot overwrite a user action.
    sealed class StartupOption
    {
        readonly StartupShortcut shortcut;
        readonly CheckBox box;
        StartupState state = StartupState.Unavailable;
        Task pending = Task.FromResult(0);
        public bool Saving { get; private set; }

        public StartupOption(CheckBox box, StartupShortcut shortcut)
        {
            this.box = box;
            this.shortcut = shortcut;
            box.Click += async delegate { await Toggle(); };
        }

        bool Editable
        {
            get { return state != StartupState.Conflict && state != StartupState.Unavailable; }
        }

        string Caption
        {
            get
            {
                if (state == StartupState.DisabledByWindows) return "Startup disabled by Windows";
                if (state == StartupState.Conflict) return "Startup shortcut conflict";
                if (state == StartupState.Unavailable) return "Startup unavailable";
                return "Start with Windows";
            }
        }

        public Task Refresh()
        {
            if (pending.IsCompleted) pending = Sync(null);
            return pending;
        }

        internal Task Toggle()
        {
            if (!pending.IsCompleted || !Editable) return pending;
            pending = Sync(!StartupShortcut.Registered(state));
            return pending;
        }

        async Task Sync(bool? enable)
        {
            Saving = enable.HasValue;
            box.IsEnabled = false;
            string warning = null;
            state = await Task.Run(delegate
            {
                if (!enable.HasValue) return shortcut.Read();
                try { return shortcut.Set(enable.Value); }
                catch (Exception e) { warning = "Could not change startup. " + e.Message; }
                return shortcut.Read();
            });
            Saving = false;
            box.IsChecked = StartupShortcut.Registered(state);
            box.Content = Caption;
            box.ToolTip = StartupShortcut.Explain(state);
            box.IsEnabled = Editable;
            if (enable == true && state == StartupState.DisabledByWindows && warning == null)
                warning = StartupShortcut.Explain(state);
            if (warning != null)
                MessageBox.Show(warning, "Hotspot Switch", MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        internal Forms.ToolStripMenuItem MenuItem(bool loading)
        {
            var item = new Forms.ToolStripMenuItem("Start with Windows") { Enabled = false };
            if (!loading) Render(item);
            item.Click += async delegate { await Toggle(); };
            return item;
        }

        internal void Render(Forms.ToolStripMenuItem item)
        {
            if (!pending.IsCompleted) return;
            item.Text = Caption;
            item.Enabled = Editable;
            item.Checked = StartupShortcut.Registered(state);
            item.ToolTipText = StartupShortcut.Explain(state);
        }
    }
}
