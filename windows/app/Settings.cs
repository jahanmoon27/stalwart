using System;
using Microsoft.Win32;

namespace StalwartControl
{
    /// <summary>All settings live in HKLM\SOFTWARE\StalwartWin (shared with the installer and backup script).</summary>
    internal static class Settings
    {
        private const string KeyPath = @"SOFTWARE\StalwartWin";

        private static RegistryKey Open(bool write)
        {
            var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            return write ? hklm.CreateSubKey(KeyPath, true) : hklm.OpenSubKey(KeyPath, false);
        }

        public static string GetString(string name, string fallback = "")
        {
            using (var k = Open(false)) return k?.GetValue(name) is object v ? v.ToString() : fallback;
        }

        public static int GetInt(string name, int fallback)
        {
            using (var k = Open(false))
            {
                var v = k?.GetValue(name);
                return v is int i ? i : (v != null && int.TryParse(v.ToString(), out var p) ? p : fallback);
            }
        }

        public static bool GetBool(string name, bool fallback) => GetInt(name, fallback ? 1 : 0) == 1;

        public static void Set(string name, string value)
        {
            using (var k = Open(true)) k.SetValue(name, value ?? "", RegistryValueKind.String);
        }

        public static void Set(string name, int value)
        {
            using (var k = Open(true)) k.SetValue(name, value, RegistryValueKind.DWord);
        }

        public static void Set(string name, bool value) => Set(name, value ? 1 : 0);

        public static bool Has(string name)
        {
            using (var k = Open(false)) return k?.GetValue(name) != null;
        }

        // ---- Typed settings ----
        public static string InstallDir => GetString("InstallDir", AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\'));
        public static string DataDir { get => GetString("DataDir"); set => Set("DataDir", value); }
        public static string BackupDir { get => GetString("BackupDir"); set => Set("BackupDir", value); }
        public static int BackupKeep { get => GetInt("BackupKeep", 7); set => Set("BackupKeep", value); }
        public static string BackupSchedule { get => GetString("BackupSchedule", "daily"); set => Set("BackupSchedule", value); }
        public static string LocalHost { get => GetString("LocalHost", "mail.local"); set => Set("LocalHost", value); }
        public static int AdminPort { get => GetInt("AdminPort", 8080); set => Set("AdminPort", value); }
        public static string Version => GetString("Version", "");

        public static bool RunInBackground { get => GetBool("RunInBackground", true); set => Set("RunInBackground", value); }
        public static bool StartWithWindows { get => GetBool("StartWithWindows", true); set => Set("StartWithWindows", value); }
        public static bool ShowTrayAtStartup { get => GetBool("ShowTrayAtStartup", true); set => Set("ShowTrayAtStartup", value); }
        public static bool EfficientMode { get => GetBool("EfficientMode", false); set => Set("EfficientMode", value); }
        public static bool KeepAwake { get => GetBool("KeepAwake", false); set => Set("KeepAwake", value); }
        public static bool BatteryNotify { get => GetBool("BatteryNotify", true); set => Set("BatteryNotify", value); }
        public static bool DdnsEnabled { get => GetBool("DdnsEnabled", false); set => Set("DdnsEnabled", value); }
        public static string DdnsHost { get => GetString("DdnsHost"); set => Set("DdnsHost", value); }
        public static string DdnsUser { get => GetString("DdnsUser"); set => Set("DdnsUser", value); }
        public static string DdnsLastIp { get => GetString("DdnsLastIp"); set => Set("DdnsLastIp", value); }
        public static string DdnsLastResult { get => GetString("DdnsLastResult"); set => Set("DdnsLastResult", value); }
        public static string DdnsLastUpdate { get => GetString("DdnsLastUpdate"); set => Set("DdnsLastUpdate", value); }

        // No port in the address: LocalProxy forwards mail.local:80 to the admin port.
        public static string AdminUrl => $"http://{LocalHost}/admin";
        public static string ConfigFile => System.IO.Path.Combine(DataDir, "etc", "config.json");
    }
}
