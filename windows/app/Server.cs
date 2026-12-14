using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security;
using System.ServiceProcess;
using System.Text.RegularExpressions;

namespace StalwartControl
{
    /// <summary>Controls the "Stalwart" Windows service and reads its usage.</summary>
    internal static class Server
    {
        public const string ServiceName = "Stalwart";
        private static TimeSpan _lastCpu;
        private static DateTime _lastSample;
        private static int _lastPid;

        public static string ServiceXml => Path.Combine(Settings.InstallDir, "service", "StalwartService.xml");
        public static string StalwartExe => Path.Combine(Settings.InstallDir, "bin", "stalwart.exe");

        public static string Status()
        {
            try
            {
                using (var sc = new ServiceController(ServiceName))
                {
                    switch (sc.Status)
                    {
                        case ServiceControllerStatus.Running: return "running";
                        case ServiceControllerStatus.StartPending: return "starting";
                        case ServiceControllerStatus.StopPending: return "stopping";
                        default: return "stopped";
                    }
                }
            }
            catch { return "missing"; }
        }

        public static bool IsRunning => Status() == "running";

        public static void Start()
        {
            using (var sc = new ServiceController(ServiceName))
            {
                if (sc.Status == ServiceControllerStatus.Running) return;
                if (sc.Status != ServiceControllerStatus.StartPending) sc.Start();
                sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(60));
            }
            ApplyPriority();
        }

        public static void Stop()
        {
            using (var sc = new ServiceController(ServiceName))
            {
                if (sc.Status == ServiceControllerStatus.Stopped) return;
                if (sc.Status != ServiceControllerStatus.StopPending) sc.Stop();
                sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(60));
            }
        }

        /// <summary>Service starts at boot only when it should run in the background and start with Windows.</summary>
        public static void ApplyStartMode()
        {
            bool auto = Settings.RunInBackground && Settings.StartWithWindows;
            Shell.Run("sc.exe", $"config {ServiceName} start= {(auto ? "delayed-auto" : "demand")}");
            EditXml("startmode", auto ? "Automatic" : "Manual");
        }

        /// <summary>Efficient mode: below-normal CPU priority (now and after restarts).</summary>
        public static void ApplyPriority()
        {
            bool efficient = Settings.EfficientMode;
            EditXml("priority", efficient ? "belownormal" : "normal");
            var p = FindProcess();
            if (p == null) return;
            try { p.PriorityClass = efficient ? ProcessPriorityClass.BelowNormal : ProcessPriorityClass.Normal; }
            catch { }
            try
            {
                // Efficient mode also trims memory that is not in active use.
                if (efficient) EmptyWorkingSet(p.Handle);
            }
            catch { }
        }

        [System.Runtime.InteropServices.DllImport("psapi.dll")]
        private static extern bool EmptyWorkingSet(IntPtr hProcess);

        private static void EditXml(string element, string value)
        {
            try
            {
                if (!File.Exists(ServiceXml)) return;
                var xml = File.ReadAllText(ServiceXml);
                var re = new Regex($"<{element}>.*?</{element}>");
                xml = re.IsMatch(xml)
                    ? re.Replace(xml, $"<{element}>{value}</{element}>")
                    : xml.Replace("</service>", $"  <{element}>{value}</{element}>\r\n</service>");
                File.WriteAllText(ServiceXml, xml);
            }
            catch { }
        }

        public static Process FindProcess()
        {
            Process fallback = null;
            foreach (var p in Process.GetProcessesByName("stalwart"))
            {
                try
                {
                    if (string.Equals(p.MainModule?.FileName, StalwartExe, StringComparison.OrdinalIgnoreCase)) return p;
                }
                catch { fallback = fallback ?? p; } // path unreadable: still the only stalwart.exe we know
            }
            return fallback;
        }

        /// <summary>CPU % (of the whole machine), RAM MB and uptime seconds of stalwart.exe.</summary>
        public static (double cpu, double ramMb, long uptimeSec) Usage()
        {
            var p = FindProcess();
            if (p == null) { _lastPid = 0; return (0, 0, 0); }
            try
            {
                p.Refresh();
                var now = DateTime.UtcNow;
                var cpuTime = p.TotalProcessorTime;
                double cpu = 0;
                if (_lastPid == p.Id && _lastSample != default)
                {
                    var wall = (now - _lastSample).TotalMilliseconds * Environment.ProcessorCount;
                    if (wall > 0) cpu = Math.Max(0, Math.Min(100, (cpuTime - _lastCpu).TotalMilliseconds / wall * 100));
                }
                _lastPid = p.Id; _lastCpu = cpuTime; _lastSample = now;
                var uptime = (long)(DateTime.Now - p.StartTime).TotalSeconds;
                return (Math.Round(cpu, 1), Math.Round(p.WorkingSet64 / 1048576.0, 1), uptime);
            }
            catch { return (0, 0, 0); }
        }

        /// <summary>
        /// On first start Stalwart prints a temporary admin password (bootstrap mode).
        /// Returns the last such block from the service logs, or null.
        /// </summary>
        public static string BootstrapInfo()
        {
            try
            {
                var logs = Path.Combine(Settings.DataDir, "logs");
                if (!Directory.Exists(logs)) return null;
                // Stalwart prints a framed block on each bootstrap start; only the newest is valid:
                //   🔑 Stalwart bootstrap mode - temporary administrator account
                //      username: admin
                //      password: <16 characters>
                string found = null;
                var ansi = new Regex(@"\x1b\[[0-9;]*m");
                foreach (var f in new DirectoryInfo(logs).GetFiles("*.err.log").Concat(new DirectoryInfo(logs).GetFiles("*.out.log"))
                             .OrderBy(f => f.LastWriteTimeUtc))
                {
                    string[] lines;
                    using (var fs = new FileStream(f.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (var sr = new StreamReader(fs, System.Text.Encoding.UTF8))
                        lines = sr.ReadToEnd().Split('\n').Select(l => ansi.Replace(l, "").TrimEnd('\r')).ToArray();

                    int head = Array.FindLastIndex(lines, l => l.IndexOf("temporary administrator account", StringComparison.OrdinalIgnoreCase) >= 0);
                    if (head < 0) continue;
                    string user = null, pass = null;
                    foreach (var l in lines.Skip(head + 1).Take(8))
                    {
                        var t = l.Trim();
                        if (t.StartsWith("username:", StringComparison.OrdinalIgnoreCase)) user = t.Substring(9).Trim();
                        else if (t.StartsWith("password:", StringComparison.OrdinalIgnoreCase)) pass = t.Substring(9).Trim();
                    }
                    if (user != null && pass != null) found = $"username: {user}\npassword: {pass}";
                }
                // Once setup has written the config file, bootstrap mode is over.
                return File.Exists(Settings.ConfigFile) ? null : found;
            }
            catch { return null; }
        }

        /// <summary>Moves the whole data folder, fixes paths in config + service, restarts.</summary>
        public static void MoveDataDir(string newDir)
        {
            var oldDir = Settings.DataDir.TrimEnd('\\');
            newDir = Path.GetFullPath(newDir).TrimEnd('\\');
            if (string.Equals(oldDir, newDir, StringComparison.OrdinalIgnoreCase)) return;
            if (Directory.Exists(newDir) && Directory.EnumerateFileSystemEntries(newDir).Any())
                throw new InvalidOperationException("The new folder must be empty.");

            bool wasRunning = IsRunning;
            Stop();
            Shell.CopyDir(oldDir, newDir);

            ReplaceInFile(Path.Combine(newDir, "etc", "config.json"), oldDir, newDir);
            ReplaceInFile(ServiceXml, SecurityElement.Escape(oldDir), SecurityElement.Escape(newDir));
            Settings.DataDir = newDir;

            // Keep the old copy until the user deletes it themselves.
            Directory.Move(oldDir, oldDir + ".moved-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
            if (wasRunning) Start();
        }

        private static void ReplaceInFile(string file, string from, string to)
        {
            if (!File.Exists(file)) return;
            var text = File.ReadAllText(file);
            // config.json stores Windows paths with escaped backslashes.
            text = text.Replace(from.Replace("\\", "\\\\"), to.Replace("\\", "\\\\")).Replace(from, to);
            File.WriteAllText(file, text);
        }
    }
}
