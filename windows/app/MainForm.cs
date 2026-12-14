using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace StalwartControl
{
    /// <summary>
    /// Settings window. The UI is HTML (ui\index.html) styled with Stalwart's design tokens.
    /// Usage is sampled only while this window is open; closing it frees its memory.
    /// </summary>
    internal sealed class MainForm : Form
    {
        private readonly TrayContext _tray;
        private readonly WebView2 _web;
        private readonly Timer _stats = new Timer { Interval = 2000 };
        private int _statTicks;

        public MainForm(TrayContext tray)
        {
            _tray = tray;
            Text = "Stalwart Control";
            Icon = TrayContext.AppIcon;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(1040, 760);
            MinimumSize = new Size(760, 560);
            BackColor = ColorTranslator.FromHtml("#121213");

            _web = new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.Transparent };
            Controls.Add(_web);

            _stats.Tick += (s, e) => SendStats();
            Load += async (s, e) => await InitAsync();
            FormClosed += (s, e) => { _stats.Stop(); _stats.Dispose(); _web.Dispose(); };
        }

        private async Task InitAsync()
        {
            try
            {
                var dataFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "StalwartControl", "WebView2");
                var env = await CoreWebView2Environment.CreateAsync(null, dataFolder);
                await _web.EnsureCoreWebView2Async(env);
                var core = _web.CoreWebView2;
                core.Settings.AreDevToolsEnabled = false;
                core.Settings.AreDefaultContextMenusEnabled = false;
                core.Settings.IsStatusBarEnabled = false;
                core.Settings.IsZoomControlEnabled = false;
                var ui = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ui");
                core.SetVirtualHostNameToFolderMapping("app.stalwart", ui, CoreWebView2HostResourceAccessKind.Allow);
                core.WebMessageReceived += (s, e) => OnMessage(e.WebMessageAsJson);
                core.NewWindowRequested += (s, e) => { e.Handled = true; Shell.Open(e.Uri); };
                core.Navigate("https://app.stalwart/index.html");
            }
            catch (Exception ex)
            {
                MessageBox.Show(this,
                    "Microsoft Edge WebView2 Runtime is needed for this window.\n\n" + ex.Message,
                    "Stalwart Control", MessageBoxButtons.OK, MessageBoxIcon.Error);
                Close();
            }
        }

        // ------------------------------------------------------------------ messaging

        /// <summary>Thread-safe: WebView2 may only be touched on the UI thread.</summary>
        private void Post(object payload)
        {
            if (IsDisposed || !IsHandleCreated) return;
            var json = new JavaScriptSerializer().Serialize(payload);
            if (InvokeRequired)
            {
                try { BeginInvoke((Action)(() => PostOnUi(json))); } catch (InvalidOperationException) { }
            }
            else PostOnUi(json);
        }

        private void PostOnUi(string json)
        {
            if (IsDisposed) return;
            try { _web.CoreWebView2?.PostWebMessageAsJson(json); } catch { }
        }

        /// <summary>Opens dialogs after the WebView2 event returns (modal dialogs inside its events can hang).</summary>
        private void Later(Action a) => BeginInvoke(a);

        private void Toast(string text, string kind = "ok") => Post(new { type = "toast", text, kind });

        private void Busy(string name, bool on) => Post(new { type = "busy", name, on });

        /// <summary>Runs slow work off the UI thread, then refreshes the UI.</summary>
        private void Work(string busyName, Func<string> job)
        {
            Busy(busyName, true);
            Task.Run(() =>
            {
                try { var msg = job(); if (!string.IsNullOrEmpty(msg)) Toast(msg); }
                catch (Exception ex) { Toast(ex.Message, "error"); }
                finally { Busy(busyName, false); SendState(); }
            });
        }

        private void OnMessage(string raw)
        {
            Dictionary<string, object> m;
            try { m = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(raw); } catch { return; }
            string Str(string k) => m.TryGetValue(k, out var v) && v != null ? v.ToString() : "";

            switch (Str("cmd"))
            {
                case "ready":
                    SendState(); SendStats(); SendDisk();
                    _stats.Start();
                    break;
                case "set":
                    ApplySetting(Str("key"), m.TryGetValue("value", out var val) ? val : null);
                    break;
                case "open":
                    switch (Str("what"))
                    {
                        case "admin": Shell.Open(Settings.AdminUrl); break;
                        case "data": Shell.Open(Settings.DataDir); break;
                        case "backup": Shell.Open(Settings.BackupDir); break;
                        case "logs": Shell.Open(Path.Combine(Settings.DataDir, "logs")); break;
                        case "url": var u = Str("url"); if (u.StartsWith("https://")) Shell.Open(u); break;
                    }
                    break;
                case "copy":
                    Clipboard.SetText(Str("text"));
                    Toast("Copied to clipboard.");
                    break;
                case "backupNow":
                    Work("backup", () => "Backup saved: " + Path.GetFileName(Backup.RunNow()));
                    break;
                case "restore":
                    var zip = Str("path");
                    Later(() => RestoreBackup(zip));
                    break;
                case "restoreFile":
                    Later(() =>
                    {
                        using (var dlg = new OpenFileDialog { Filter = "Stalwart backup (*.zip)|*.zip", InitialDirectory = Settings.BackupDir })
                            if (dlg.ShowDialog(this) == DialogResult.OK) RestoreBackup(dlg.FileName);
                    });
                    break;
                case "changeFolder":
                    var which = Str("which");
                    Later(() => ChangeFolder(which));
                    break;
                case "ddnsSave":
                    Settings.DdnsHost = Str("host").Trim();
                    Settings.DdnsUser = Str("user").Trim();
                    if (!string.IsNullOrEmpty(Str("password"))) CredStore.Save(Ddns.CredTarget, Settings.DdnsUser, Str("password"));
                    Work("ddns", () => Ddns.Update(force: true));
                    break;
                case "ddnsUpdate":
                    Work("ddns", () => Ddns.Update(force: true));
                    break;
                case "refresh":
                    SendState(); SendDisk();
                    break;
            }
        }

        private void ApplySetting(string key, object value)
        {
            bool on = value is bool b && b;
            switch (key)
            {
                case "server":
                    Settings.Set("ServerOn", on);
                    Work("server", () => { if (on) Server.Start(); else Server.Stop(); return on ? "Server started." : "Server stopped."; });
                    return;
                case "runInBackground":
                    Settings.RunInBackground = on;
                    Work("settings", () => { Server.ApplyStartMode(); Startup.Apply(); if (!on) Server.Start(); return on ? "Server keeps running when this app is closed." : "Server now runs only while Stalwart Control is open."; });
                    return;
                case "startWithWindows":
                    Settings.StartWithWindows = on;
                    Work("settings", () => { Server.ApplyStartMode(); Startup.Apply(); return on ? "Server starts with Windows." : "Server no longer starts with Windows."; });
                    return;
                case "showTray":
                    Settings.ShowTrayAtStartup = on;
                    Work("settings", () => { Startup.Apply(); return null; });
                    return;
                case "efficient":
                    Settings.EfficientMode = on;
                    Work("settings", () => { Server.ApplyPriority(); return on ? "Efficient mode on: lower priority and memory trimming." : "Efficient mode off."; });
                    return;
                case "keepAwake":
                    Settings.KeepAwake = on;
                    Work("settings", () => { Power.Apply(); return on ? "Laptop stays awake on AC power, even with the lid closed." : "Normal sleep settings restored."; });
                    return;
                case "batteryNotify":
                    Settings.BatteryNotify = on;
                    break;
                case "ddnsEnabled":
                    Settings.DdnsEnabled = on;
                    if (on) Work("ddns", () => Ddns.Update(force: true));
                    break;
                case "backupSchedule":
                    var sched = value?.ToString();
                    if (Array.IndexOf(Backup.Schedules, sched) < 0) return;
                    Settings.BackupSchedule = sched;
                    Work("settings", () => { Backup.ApplySchedule(); return "Backup schedule saved."; });
                    return;
                case "backupKeep":
                    if (int.TryParse(value?.ToString(), out var keep)) Settings.BackupKeep = Math.Max(1, Math.Min(365, keep));
                    break;
                case "localHost":
                    var name = value?.ToString();
                    if (name != "mail.local" && name != "mail.localhost") return;
                    Settings.LocalHost = name;
                    Work("settings", () => { Hosts.Apply(name); return "Admin address is now " + Settings.AdminUrl; });
                    return;
                case "adminPort":
                    if (int.TryParse(value?.ToString(), out var port) && port > 0 && port < 65536 && port != 80)
                    {
                        Settings.AdminPort = port;
                        Work("settings", () => { LocalProxy.Apply(); return "Admin address now forwards to port " + port; });
                        return;
                    }
                    break;
            }
            SendState();
        }

        private void RestoreBackup(string path)
        {
            if (MessageBox.Show(this,
                    "Restore this backup?\n\n" + Path.GetFileName(path) +
                    "\n\nThe server stops for a moment. Your current data is kept in a separate folder next to it, not deleted.",
                    "Restore backup", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            Work("restore", () => { Backup.Restore(path); return "Backup restored."; });
        }

        private void ChangeFolder(string which)
        {
            bool data = which == "data";
            using (var dlg = new FolderBrowserDialog
            {
                Description = data ? "Choose an EMPTY folder for your mail data. Everything will be moved there." : "Choose the backup folder.",
                SelectedPath = data ? Settings.DataDir : Settings.BackupDir,
                ShowNewFolderButton = true,
            })
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                var path = dlg.SelectedPath;
                if (data)
                {
                    if (MessageBox.Show(this, "Move all mail data to:\n" + path + "\n\nThe server stops while files are copied. The old folder is kept (renamed) until you delete it.",
                            "Move data folder", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                    Work("folder", () => { Server.MoveDataDir(path); return "Mail data moved to " + path; });
                }
                else
                {
                    Directory.CreateDirectory(path);
                    Settings.BackupDir = path;
                    SendState(); SendDisk();
                    Toast("Backups will be saved to " + path);
                }
            }
        }

        // ------------------------------------------------------------------ state

        private void SendState()
        {
            try
            {
                Post(new
                {
                    type = "state",
                    status = Server.Status(),
                    version = Settings.Version,
                    adminUrl = Settings.AdminUrl,
                    dataDir = Settings.DataDir,
                    dbDir = Path.Combine(Settings.DataDir, "db"),
                    backupDir = Settings.BackupDir,
                    bootstrap = Server.BootstrapInfo(),
                    onBattery = Power.OnBattery,
                    settings = new
                    {
                        runInBackground = Settings.RunInBackground,
                        startWithWindows = Settings.StartWithWindows,
                        showTray = Settings.ShowTrayAtStartup,
                        efficient = Settings.EfficientMode,
                        keepAwake = Settings.KeepAwake,
                        batteryNotify = Settings.BatteryNotify,
                        backupSchedule = Settings.BackupSchedule,
                        backupKeep = Settings.BackupKeep,
                        ddnsEnabled = Settings.DdnsEnabled,
                        ddnsHost = Settings.DdnsHost,
                        ddnsUser = Settings.DdnsUser,
                        ddnsHasPassword = CredStore.Read(Ddns.CredTarget) != null,
                        localHost = Settings.LocalHost,
                        adminPort = Settings.AdminPort,
                    },
                    ddns = new { lastIp = Settings.DdnsLastIp, lastResult = Settings.DdnsLastResult, lastUpdate = Settings.DdnsLastUpdate },
                    backups = Backup.List(),
                });
            }
            catch (Exception ex) { Toast(ex.Message, "error"); }
        }

        private void SendStats()
        {
            var status = Server.Status();
            var u = Server.Usage();
            Post(new { type = "stats", status, cpu = u.cpu, ram = u.ramMb, uptime = u.uptimeSec, onBattery = Power.OnBattery });
            if (++_statTicks % 15 == 0) SendDisk(); // folder sizes every 30 s
        }

        private void SendDisk()
        {
            Task.Run(() =>
            {
                var data = Shell.DirSize(Settings.DataDir) / 1048576.0;
                var backup = Shell.DirSize(Settings.BackupDir) / 1048576.0;
                Post(new { type = "disk", dataMb = Math.Round(data, 1), backupMb = Math.Round(backup, 1) });
            });
        }
    }
}
