using System;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace StalwartControl
{
    /// <summary>The tray icon. Lives for the whole app; the Settings window is created only when opened.</summary>
    internal sealed class TrayContext : ApplicationContext
    {
        private readonly NotifyIcon _icon;
        private readonly SynchronizationContext _ui;
        private readonly System.Windows.Forms.Timer _housekeeping;
        private readonly EventWaitHandle _showEvent;
        private readonly RegisteredWaitHandle _showWait;
        private MainForm _window;
        private DateTime _lastTip = DateTime.MinValue;
        private int _ticks;
        private bool _batteryWarned;

        public static Icon AppIcon { get; } = LoadIcon();

        public TrayContext(bool showWindow, bool firstRun)
        {
            _ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();

            var menu = new ContextMenuStrip();
            menu.Items.Add("Open Stalwart Control", null, (s, e) => ShowWindow());
            menu.Items.Add("Open mail admin (" + Settings.LocalHost + ")", null, (s, e) => Shell.Open(Settings.AdminUrl));
            menu.Items.Add(new ToolStripSeparator());
            var start = menu.Items.Add("Start server", null, (s, e) => RunServer(true));
            var stop = menu.Items.Add("Stop server", null, (s, e) => RunServer(false));
            menu.Items.Add("Backup now", null, (s, e) => BackupNow());
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Exit", null, (s, e) => ExitApp());
            menu.Opening += (s, e) =>
            {
                bool running = Server.IsRunning;
                start.Enabled = !running;
                stop.Enabled = running;
            };

            _icon = new NotifyIcon { Icon = AppIcon, Text = "Stalwart Control", ContextMenuStrip = menu, Visible = true };
            _icon.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) ShowWindow(); };
            _icon.MouseMove += (s, e) => UpdateTooltip();

            // Another launch (Start menu, desktop shortcut) asks us to show the window.
            _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, Program.ShowEventName);
            _showWait = ThreadPool.RegisterWaitForSingleObject(_showEvent, (st, to) => _ui.Post(_ => ShowWindow(), null), null, -1, false);

            // Light background work once a minute: battery warning and Dynu updates.
            _housekeeping = new System.Windows.Forms.Timer { Interval = 60_000 };
            _housekeeping.Tick += (s, e) => Housekeeping();
            _housekeeping.Start();

            Task.Run(() =>
            {
                try
                {
                    if (firstRun || !Settings.Has("Initialized"))
                    {
                        Server.ApplyStartMode();
                        Startup.Apply();
                        try { Backup.ApplySchedule(); } catch { }
                        Settings.Set("Initialized", 1);
                    }
                    // Port-free admin address (mail.local -> 127.0.0.2:80 -> admin port).
                    if (Settings.GetInt("LocalProxy", 0) < 1)
                    {
                        LocalProxy.Apply();
                        Hosts.Apply(Settings.LocalHost);
                        Settings.Set("LocalProxy", 1);
                    }
                    // "Run in background" off: the server runs only while this app is open.
                    // Start the server unless the user switched it off on purpose.
                    if (Settings.GetBool("ServerOn", true) && !Server.IsRunning) Server.Start();
                    else if (Settings.EfficientMode) Server.ApplyPriority();
                    if (Settings.DdnsEnabled) Ddns.Update();
                }
                catch (Exception ex) { Notify("Stalwart", ex.Message, ToolTipIcon.Warning); }
            });

            if (showWindow) ShowWindow();
        }

        private static Icon LoadIcon()
        {
            var ico = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "app.ico");
            try { if (File.Exists(ico)) return new Icon(ico, SystemInformation.SmallIconSize); } catch { }
            return Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? SystemIcons.Application;
        }

        public void ShowWindow()
        {
            if (_window == null || _window.IsDisposed)
            {
                _window = new MainForm(this);
                _window.FormClosed += (s, e) => { _window = null; GC.Collect(); };
            }
            _window.Show();
            if (_window.WindowState == FormWindowState.Minimized) _window.WindowState = FormWindowState.Normal;
            _window.Activate();
        }

        public void Notify(string title, string text, ToolTipIcon kind = ToolTipIcon.Info) =>
            _ui.Post(_ => _icon.ShowBalloonTip(5000, title, text, kind), null);

        private void UpdateTooltip()
        {
            if ((DateTime.UtcNow - _lastTip).TotalSeconds < 2) return;
            _lastTip = DateTime.UtcNow;
            var status = Server.Status();
            string tip;
            if (status == "running")
            {
                var u = Server.Usage();
                tip = $"Stalwart · Running · CPU {u.cpu:0.0}% · RAM {u.ramMb:0} MB";
            }
            else tip = "Stalwart · " + char.ToUpper(status[0]) + status.Substring(1);
            _icon.Text = tip.Length > 63 ? tip.Substring(0, 63) : tip;
        }

        private void RunServer(bool on)
        {
            Task.Run(() =>
            {
                try
                {
                    Settings.Set("ServerOn", on);
                    if (on) Server.Start(); else Server.Stop();
                    Notify("Stalwart", on ? "Server started." : "Server stopped.");
                }
                catch (Exception ex) { Notify("Stalwart", ex.Message, ToolTipIcon.Error); }
            });
        }

        private void BackupNow()
        {
            Notify("Stalwart backup", "Backup started. The server pauses for a few seconds.");
            Task.Run(() =>
            {
                try { Notify("Stalwart backup", "Saved " + Path.GetFileName(Backup.RunNow())); }
                catch (Exception ex) { Notify("Stalwart backup failed", ex.Message, ToolTipIcon.Error); }
            });
        }

        private void Housekeeping()
        {
            _ticks++;
            if (Settings.BatteryNotify && Server.IsRunning)
            {
                bool battery = Power.OnBattery;
                if (battery && !_batteryWarned)
                    Notify("Laptop is on battery", "Your mail server is running on battery. Plug in to keep receiving mail.", ToolTipIcon.Warning);
                _batteryWarned = battery;
            }
            if (Settings.DdnsEnabled && _ticks % 5 == 0) Task.Run(() => Ddns.Update());
        }

        public void ExitApp()
        {
            _window?.Close();
            _housekeeping.Stop();
            _icon.Visible = false;
            if (!Settings.RunInBackground)
            {
                try { Server.Stop(); } catch { }
            }
            _showWait.Unregister(null);
            _showEvent.Dispose();
            _icon.Dispose();
            ExitThread();
        }
    }
}
