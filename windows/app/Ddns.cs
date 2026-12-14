using System;
using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace StalwartControl
{
    /// <summary>Dynu dynamic DNS: keeps your Dynu hostname pointing at your current home IP.</summary>
    internal static class Ddns
    {
        public const string CredTarget = "StalwartWin:Dynu";
        private static DateTime _lastForced = DateTime.MinValue;

        public static string PublicIp()
        {
            using (var wc = new WebClient())
            {
                wc.Headers[HttpRequestHeader.UserAgent] = "StalwartControl";
                return wc.DownloadString("https://api.ipify.org").Trim();
            }
        }

        /// <summary>Checks the public IP and updates Dynu when it changed (or once a day).</summary>
        public static string Update(bool force = false)
        {
            var host = Settings.DdnsHost;
            var user = Settings.DdnsUser;
            var pass = CredStore.Read(CredTarget);
            if (string.IsNullOrEmpty(host) || string.IsNullOrEmpty(user) || string.IsNullOrEmpty(pass))
                return Save("Enter your Dynu hostname, username and password.", null);

            string ip;
            try { ip = PublicIp(); }
            catch (Exception e) { return Save("Could not get public IP: " + e.Message, null); }

            bool daily = (DateTime.UtcNow - _lastForced).TotalHours >= 24;
            if (!force && !daily && ip == Settings.DdnsLastIp) return Settings.DdnsLastResult;

            try
            {
                // Dynu accepts a SHA-256 hash instead of the plain password.
                string hash;
                using (var sha = SHA256.Create())
                    hash = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(pass))).Replace("-", "").ToLowerInvariant();
                var url = "https://api.dynu.com/nic/update?hostname=" + Uri.EscapeDataString(host) +
                          "&myip=" + Uri.EscapeDataString(ip) +
                          "&username=" + Uri.EscapeDataString(user) +
                          "&password=" + hash;
                string reply;
                using (var wc = new WebClient())
                {
                    wc.Headers[HttpRequestHeader.UserAgent] = "StalwartControl";
                    reply = wc.DownloadString(url).Trim();
                }
                _lastForced = DateTime.UtcNow;
                bool ok = reply.StartsWith("good") || reply.StartsWith("nochg");
                return Save(ok ? $"OK: {host} → {ip}" : "Dynu replied: " + reply, ok ? ip : null);
            }
            catch (Exception e)
            {
                return Save("Update failed: " + e.Message, null);
            }
        }

        private static string Save(string result, string ip)
        {
            Settings.DdnsLastResult = result;
            Settings.DdnsLastUpdate = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
            if (ip != null) Settings.DdnsLastIp = ip;
            return result;
        }
    }
}
