using System;
using System.IO;
using System.IO.Compression;
using System.Linq;

namespace StalwartControl
{
    internal static class Backup
    {
        private const string TaskName = "\\Stalwart\\Backup";
        public static readonly string[] Schedules = { "off", "twice-daily", "daily", "weekly", "monthly" };

        private static string Script => Path.Combine(Settings.InstallDir, "scripts", "backup.ps1");

        /// <summary>Runs a backup now. Returns the zip path; throws with the script's output on failure.</summary>
        public static string RunNow()
        {
            int code = Shell.PowerShellFile(Script, "", out var output);
            if (code != 0) throw new Exception(string.IsNullOrWhiteSpace(output) ? "Backup failed." : output.Trim());
            return output.Trim().Split('\n').Last().Trim();
        }

        /// <summary>Creates/updates the Windows scheduled task that runs backup.ps1 as SYSTEM.</summary>
        public static void ApplySchedule()
        {
            var s = Settings.BackupSchedule;
            Shell.Run("schtasks.exe", $"/delete /tn \"{TaskName}\" /f");
            if (s == "off") return;

            string when;
            switch (s)
            {
                case "twice-daily": when = "/sc daily /st 03:00 /ri 720 /du 23:59"; break;
                case "weekly": when = "/sc weekly /d SUN /st 03:00"; break;
                case "monthly": when = "/sc monthly /d 1 /st 03:00"; break;
                default: when = "/sc daily /st 03:00"; break;
            }
            var tr = $"powershell.exe -NoProfile -ExecutionPolicy Bypass -File \\\"{Script}\\\"";
            int code = Shell.Run("schtasks.exe", $"/create /tn \"{TaskName}\" {when} /ru SYSTEM /rl HIGHEST /tr \"{tr}\" /f", out var output);
            if (code != 0) throw new Exception("Could not schedule backups: " + output.Trim());
        }

        public static object[] List()
        {
            var dir = Settings.BackupDir;
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return new object[0];
            return new DirectoryInfo(dir).GetFiles("stalwart-backup-*.zip")
                .OrderByDescending(f => f.Name)
                .Select(f => (object)new
                {
                    name = f.Name,
                    path = f.FullName,
                    sizeMb = Math.Round(f.Length / 1048576.0, 1),
                    date = f.LastWriteTime.ToString("yyyy-MM-dd HH:mm"),
                })
                .ToArray();
        }

        /// <summary>Replaces the data folder with a backup. The current data is kept aside, not deleted.</summary>
        public static void Restore(string zipPath)
        {
            if (!File.Exists(zipPath)) throw new FileNotFoundException("Backup not found.", zipPath);
            var dataDir = Settings.DataDir.TrimEnd('\\');
            bool wasRunning = Server.IsRunning;
            Server.Stop();

            var aside = dataDir + ".before-restore-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
            if (Directory.Exists(dataDir)) Directory.Move(dataDir, aside);
            try
            {
                ZipFile.ExtractToDirectory(zipPath, dataDir);
                Directory.CreateDirectory(Path.Combine(dataDir, "logs"));
            }
            catch
            {
                // Put the original data back if the backup could not be extracted.
                if (Directory.Exists(dataDir)) Directory.Delete(dataDir, true);
                if (Directory.Exists(aside)) Directory.Move(aside, dataDir);
                throw;
            }
            if (wasRunning) Server.Start();
        }
    }
}
