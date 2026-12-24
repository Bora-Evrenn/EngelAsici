using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace EngelAsici
{
    /// <summary>
    /// Discord masaüstü uygulamasını proxy üzerinden başlatır.
    /// Discord, Windows sistem proxy'sini çoğu sürümde yok sayar; Chromium
    /// ağ yığınına <c>--proxy-server</c> parametresi geçirilmesi gerekir.
    /// </summary>
    public static class DiscordLauncher
    {
        public sealed class Install
        {
            public string Name;
            public string ExePath;
        }

        private static readonly string[] Variants = new string[]
        {
            "Discord", "DiscordPTB", "DiscordCanary", "DiscordDevelopment"
        };

        /// <summary>Kurulu Discord sürümlerini (Stable/PTB/Canary) bulur.</summary>
        public static List<Install> FindInstallations()
        {
            List<Install> found = new List<Install>();
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

            foreach (string variant in Variants)
            {
                string root = Path.Combine(localAppData, variant);
                if (!Directory.Exists(root)) continue;

                string bestExe = null;
                long bestVersion = -1;

                try
                {
                    foreach (string dir in Directory.GetDirectories(root, "app-*"))
                    {
                        string exe = Path.Combine(dir, "Discord.exe");
                        if (!File.Exists(exe)) continue;

                        long version = ParseVersion(Path.GetFileName(dir));
                        if (version > bestVersion)
                        {
                            bestVersion = version;
                            bestExe = exe;
                        }
                    }
                }
                catch { }

                if (bestExe != null)
                    found.Add(new Install { Name = variant, ExePath = bestExe });
            }

            return found;
        }

        private static long ParseVersion(string folderName)
        {
            string text = folderName.StartsWith("app-", StringComparison.OrdinalIgnoreCase)
                ? folderName.Substring(4) : folderName;

            long value = 0;
            string[] parts = text.Split('.');
            for (int i = 0; i < parts.Length && i < 4; i++)
            {
                int n;
                if (!int.TryParse(parts[i], out n) || n < 0) n = 0;
                if (n > 999) n = 999;
                value = value * 1000 + n;
            }
            return value;
        }

        public static int RunningCount()
        {
            try { return Process.GetProcessesByName("Discord").Length; }
            catch { return 0; }
        }

        /// <summary>
        /// Çalışan Discord'u kapatıp <paramref name="proxyUrl"/> ile (boşsa parametresiz) yeniden başlatır.
        /// Parametreler yalnızca ilk açılışta okunduğu için yeniden başlatma zorunludur.
        /// </summary>
        public static string LaunchWithProxy(string proxyUrl, out bool success)
        {
            success = false;

            List<Install> installs = FindInstallations();
            if (installs.Count == 0)
            {
                return "Discord kurulumu bulunamadı (%LOCALAPPDATA%\\Discord\\app-*\\Discord.exe). " +
                       "Microsoft Store sürümü komut satırı parametresi kabul etmez; " +
                       "bu durumda sistem proxy'si (WinHTTP dahil) kullanılmalıdır.";
            }

            Install chosen = installs[0];
            int closed = CloseRunning();

            try
            {
                string args = string.IsNullOrEmpty(proxyUrl) ? "" : "--proxy-server=" + proxyUrl;
                string cwd = Path.GetDirectoryName(chosen.ExePath);

                // Yönetici olarak çalışıyorsak Discord'u NORMAL kullanıcı olarak başlat
                // (aksi hâlde Discord da yönetici olur: sürükle-bırak/güncelleme/bildirim bozulur)
                bool started = Admin.IsElevated && Admin.StartUnelevated(chosen.ExePath, args, cwd);
                if (!started)
                {
                    if (Admin.IsElevated) Log.Debug("Discord yetkisiz başlatılamadı; normal yolla başlatılıyor.");
                    ProcessStartInfo psi = new ProcessStartInfo(chosen.ExePath);
                    psi.Arguments = args;
                    psi.UseShellExecute = false;
                    psi.WorkingDirectory = cwd;
                    Process.Start(psi);
                }

                success = true;
                string extra = closed > 0
                    ? string.Format(" Eski {0} süreç kapatıldı.", closed)
                    : string.Empty;

                return string.Format("{0} başlatıldı{1}.{2}", chosen.Name,
                    string.IsNullOrEmpty(proxyUrl) ? "" : " (proxy: " + proxyUrl + ")", extra);
            }
            catch (Exception ex)
            {
                return "Discord başlatılamadı: " + ex.Message;
            }
        }

        /// <summary>
        /// Discord çalışıyorsa kapatıp proxy üzerinden yeniden başlatır.
        /// (Discord süreci kendi DNS/IP önbelleğini tuttuğu için koruma açıldıktan sonra
        ///  yeniden başlatılmadan tünelle bağlantı kurmaz.)
        /// </summary>
        public static string RelaunchIfRunning(string proxyUrl, out bool relaunched)
        {
            relaunched = false;

            if (FindInstallations().Count == 0)
                return "Discord kurulu değil.";

            if (RunningCount() == 0)
                return "Discord açık değil; açtığınızda korumadan geçer.";

            bool ok;
            string message = LaunchWithProxy(proxyUrl, out ok);
            relaunched = ok;
            return message;
        }

        private static int CloseRunning()
        {
            int count = 0;
            Process[] processes;
            try { processes = Process.GetProcessesByName("Discord"); }
            catch { return 0; }

            foreach (Process p in processes)
            {
                try
                {
                    // Discord pencere kapatılınca tepsiye küçülür; kapanmazsa sonlandır
                    if (!p.HasExited && !(p.CloseMainWindow() && p.WaitForExit(2000))) p.Kill();
                    count++;
                }
                catch { }
            }

            // Sabit 1.5 sn yerine tüm Discord süreçleri bitene kadar bekle (en fazla 5 sn):
            // eski süreç yaşarken açılan yeni Discord tek örnek kilidine takılıp hemen kapanıyordu.
            if (count > 0)
            {
                for (int i = 0; i < 25 && RunningCount() > 0; i++) Thread.Sleep(200);
            }
            foreach (Process p in processes) { try { p.Dispose(); } catch { } }
            return count;
        }
    }
}
