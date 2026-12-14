using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;

namespace StalwartControl
{
    internal static class Shell
    {
        /// <summary>Runs a program hidden and returns its exit code.</summary>
        public static int Run(string exe, string args) => Run(exe, args, out _);

        public static int Run(string exe, string args, out string output)
        {
            var psi = new ProcessStartInfo(exe, args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            try
            {
                using (var p = Process.Start(psi))
                {
                    var stderr = p.StandardError.ReadToEndAsync();
                    output = p.StandardOutput.ReadToEnd();
                    p.WaitForExit();
                    output += stderr.Result;
                    return p.ExitCode;
                }
            }
            catch (Exception e)
            {
                output = e.Message;
                return -1;
            }
        }

        public static int PowerShellFile(string script, string args, out string output) =>
            Run("powershell.exe", $"-NoProfile -ExecutionPolicy Bypass -File \"{script}\" {args}", out output);

        public static void Open(string target)
        {
            try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); } catch { }
        }

        public static long DirSize(string dir)
        {
            try
            {
                if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return 0;
                return new DirectoryInfo(dir).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f =>
                {
                    try { return f.Length; } catch { return 0L; }
                });
            }
            catch { return 0; }
        }

        public static void CopyDir(string src, string dst)
        {
            Directory.CreateDirectory(dst);
            foreach (var d in Directory.GetDirectories(src, "*", SearchOption.AllDirectories))
                Directory.CreateDirectory(d.Replace(src, dst));
            foreach (var f in Directory.GetFiles(src, "*", SearchOption.AllDirectories))
                File.Copy(f, f.Replace(src, dst), true);
        }
    }
}
