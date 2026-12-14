using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace StalwartControl
{
    /// <summary>"Keep laptop awake": on AC power, never sleep/hibernate and ignore closing the lid.</summary>
    internal static class Power
    {
        private static readonly (string sub, string setting, string reg, int fallback)[] Items =
        {
            ("SUB_SLEEP", "STANDBYIDLE", "PrevStandbyAC", 1800),
            ("SUB_SLEEP", "HIBERNATEIDLE", "PrevHibernateAC", 0),
            ("SUB_BUTTONS", "LIDACTION", "PrevLidAC", 1),
        };

        public static void Apply()
        {
            if (Settings.KeepAwake)
            {
                foreach (var (sub, setting, reg, _) in Items)
                {
                    if (!Settings.Has(reg)) Settings.Set(reg, ReadAc(sub, setting) ?? 0);
                    Shell.Run("powercfg.exe", $"/setacvalueindex SCHEME_CURRENT {sub} {setting} 0");
                }
            }
            else
            {
                foreach (var (sub, setting, reg, fallback) in Items)
                {
                    if (!Settings.Has(reg)) continue;
                    Shell.Run("powercfg.exe", $"/setacvalueindex SCHEME_CURRENT {sub} {setting} {Settings.GetInt(reg, fallback)}");
                    DeleteValue(reg);
                }
            }
            Shell.Run("powercfg.exe", "/setactive SCHEME_CURRENT");
        }

        private static void DeleteValue(string name)
        {
            using (var k = Microsoft.Win32.RegistryKey.OpenBaseKey(Microsoft.Win32.RegistryHive.LocalMachine, Microsoft.Win32.RegistryView.Registry64)
                .OpenSubKey(@"SOFTWARE\StalwartWin", true))
                k?.DeleteValue(name, false);
        }

        /// <summary>powercfg output is localized; the last two 0x values are the AC and DC indexes.</summary>
        private static int? ReadAc(string sub, string setting)
        {
            Shell.Run("powercfg.exe", $"/query SCHEME_CURRENT {sub} {setting}", out var output);
            var hex = Regex.Matches(output, @"0x([0-9a-fA-F]{8})").Cast<Match>().Select(m => m.Groups[1].Value).ToList();
            if (hex.Count < 2) return null;
            return Convert.ToInt32(hex[hex.Count - 2], 16);
        }

        public static bool OnBattery =>
            System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Offline;
    }

    /// <summary>
    /// Lets the admin page open without a port number: mail.local resolves to 127.0.0.2
    /// (loopback, this laptop only) and Windows forwards 127.0.0.2:80 to Stalwart's admin port.
    /// 127.0.0.2 avoids clashing with other local web servers on 127.0.0.1:80.
    /// </summary>
    internal static class LocalProxy
    {
        public const string Address = "127.0.0.2";

        public static void Apply()
        {
            Shell.Run("sc.exe", "config iphlpsvc start= auto");
            Shell.Run("sc.exe", "start iphlpsvc");
            Shell.Run("netsh.exe", $"interface portproxy delete v4tov4 listenaddress={Address} listenport=80");
            int code = Shell.Run("netsh.exe",
                $"interface portproxy add v4tov4 listenaddress={Address} listenport=80 connectaddress=127.0.0.1 connectport={Settings.AdminPort}", out var output);
            if (code != 0) throw new Exception("Could not set up the port-free admin address: " + output.Trim());
        }
    }

    /// <summary>Hosts-file entry that makes http://mail.local (or mail.localhost) open this laptop.</summary>
    internal static class Hosts
    {
        private const string Tag = "# StalwartWin";
        private static string HostsFile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "drivers", "etc", "hosts");

        public static void Apply(string name)
        {
            var lines = File.Exists(HostsFile) ? File.ReadAllLines(HostsFile).Where(l => !l.Contains(Tag)).ToList() : new System.Collections.Generic.List<string>();
            // Browsers resolve *.localhost themselves, but other apps need the hosts entry too.
            if (!string.IsNullOrEmpty(name)) lines.Add($"{LocalProxy.Address}\t{name}\t{Tag}");
            File.WriteAllLines(HostsFile, lines, Encoding.ASCII);
            Shell.Run("ipconfig.exe", "/flushdns");
        }
    }

    /// <summary>Scheduled task that opens Stalwart Control (tray) at logon.</summary>
    internal static class Startup
    {
        public static void Apply()
        {
            // The app must start at logon to show the tray icon, or to host the server
            // when "Run in background" is off but "Start with Windows" is on.
            bool atLogon = Settings.ShowTrayAtStartup || (Settings.StartWithWindows && !Settings.RunInBackground);
            Shell.Run("schtasks.exe", $"/change /tn \"\\Stalwart\\ControlAtLogon\" {(atLogon ? "/enable" : "/disable")}");
        }
    }

    /// <summary>Windows Credential Manager (generic credentials).</summary>
    internal static class CredStore
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct CREDENTIAL
        {
            public int Flags; public int Type; public string TargetName; public string Comment;
            public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
            public int CredentialBlobSize; public IntPtr CredentialBlob; public int Persist;
            public int AttributeCount; public IntPtr Attributes; public string TargetAlias; public string UserName;
        }

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CredWrite(ref CREDENTIAL cred, int flags);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CredRead(string target, int type, int flags, out IntPtr cred);
        [DllImport("advapi32.dll")]
        private static extern void CredFree(IntPtr cred);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CredDelete(string target, int type, int flags);

        private const int CRED_TYPE_GENERIC = 1, CRED_PERSIST_LOCAL_MACHINE = 2;

        public static void Save(string target, string user, string secret)
        {
            var bytes = Encoding.Unicode.GetBytes(secret ?? "");
            var blob = Marshal.AllocHGlobal(bytes.Length);
            try
            {
                Marshal.Copy(bytes, 0, blob, bytes.Length);
                var c = new CREDENTIAL
                {
                    Type = CRED_TYPE_GENERIC, TargetName = target, UserName = user,
                    CredentialBlob = blob, CredentialBlobSize = bytes.Length, Persist = CRED_PERSIST_LOCAL_MACHINE,
                };
                if (!CredWrite(ref c, 0)) throw new System.ComponentModel.Win32Exception();
            }
            finally { Marshal.FreeHGlobal(blob); }
        }

        public static string Read(string target)
        {
            if (!CredRead(target, CRED_TYPE_GENERIC, 0, out var ptr)) return null;
            try
            {
                var c = (CREDENTIAL)Marshal.PtrToStructure(ptr, typeof(CREDENTIAL));
                return c.CredentialBlobSize == 0 ? "" : Marshal.PtrToStringUni(c.CredentialBlob, c.CredentialBlobSize / 2);
            }
            finally { CredFree(ptr); }
        }

        public static void Delete(string target) => CredDelete(target, CRED_TYPE_GENERIC, 0);
    }
}
