using System;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Security.Principal;
using System.Threading;
using System.Windows.Forms;

namespace StalwartControl
{
    internal static class Program
    {
        private const string InstanceMutex = "Local\\StalwartControl.Instance";
        internal const string ShowEventName = "Local\\StalwartControl.Show";

        [STAThread]
        private static void Main(string[] args)
        {
            bool trayOnly = args.Contains("--tray");
            bool firstRun = args.Contains("--first-run");

            // The app manages a Windows service, firewall and power settings, so it
            // needs admin rights. Relaunch through the "Stalwart\Control" scheduled
            // task (runs elevated with no UAC prompt), or fall back to a UAC prompt.
            if (!IsElevated())
            {
                if (Shell.Run("schtasks.exe", "/run /tn \"\\Stalwart\\Control\"") == 0) return;
                try
                {
                    Process.Start(new ProcessStartInfo(Application.ExecutablePath, string.Join(" ", args))
                    { UseShellExecute = true, Verb = "runas" });
                }
                catch { /* user declined UAC */ }
                return;
            }

            using (var mutex = new Mutex(true, InstanceMutex, out bool isFirst))
            {
                if (!isFirst)
                {
                    // Already running: ask that instance to show its window.
                    if (!trayOnly && EventWaitHandle.TryOpenExisting(ShowEventName, out var ev)) ev.Set();
                    return;
                }

                // The server runs as SYSTEM; reading its CPU/RAM and setting its
                // priority needs the debug privilege that elevated admins hold.
                try { Process.EnterDebugMode(); } catch { }
                ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new TrayContext(showWindow: !trayOnly, firstRun: firstRun));
                GC.KeepAlive(mutex);
            }
        }

        private static bool IsElevated()
        {
            using (var id = WindowsIdentity.GetCurrent())
                return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }
    }
}
