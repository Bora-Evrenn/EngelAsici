using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;

namespace EngelAsici
{
    /// <summary>
    /// Gerekli portlar (53 / 443 / 8899) eski bir EngelAsici süreci tarafından
    /// tutuluyorsa temizler; başka bir program tutuyorsa anlaşılır hata döndürür.
    /// </summary>
    internal static class PortGuard
    {
        private static readonly object Gate = new object();

        /// <summary>Verilen portu LISTEN durumunda tutan PID'leri bulur.</summary>
        public static List<int> FindListeners(int port)
        {
            Dictionary<int, List<int>> map = FindAllListeners();
            List<int> pids;
            if (map.TryGetValue(port, out pids)) return pids;
            return new List<int>();
        }

        /// <summary>
        /// TEK netstat çağrısıyla tüm portların sahiplerini döndürür.
        /// (Eskiden port başına netstat çalışıyordu → açılışta ~4 sn kayıp.)
        /// </summary>
        public static Dictionary<int, List<int>> FindAllListeners()
        {
            Dictionary<int, List<int>> map = new Dictionary<int, List<int>>();

            try
            {
                string stdout, stderr;
                Proc.Run("netstat.exe", "-ano", out stdout, out stderr, 15000);
                if (string.IsNullOrEmpty(stdout)) return map;

                foreach (string raw in stdout.Split(new string[] { "\r\n", "\n" }, StringSplitOptions.None))
                {
                    string line = raw.Trim();
                    if (line.IndexOf("LISTENING", StringComparison.OrdinalIgnoreCase) < 0) continue;

                    string[] parts = line.Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length < 5) continue;

                    string local = parts[1];
                    int colon = local.LastIndexOf(':');
                    if (colon <= 0) continue;

                    int listeningPort;
                    if (!int.TryParse(local.Substring(colon + 1), out listeningPort)) continue;

                    int pid;
                    if (!int.TryParse(parts[4], out pid) || pid <= 0) continue;

                    List<int> pids;
                    if (!map.TryGetValue(listeningPort, out pids))
                    {
                        pids = new List<int>();
                        map[listeningPort] = pids;
                    }
                    if (!pids.Contains(pid)) pids.Add(pid);
                }
            }
            catch { }

            return map;
        }

        private static string OwnerName(int pid)
        {
            try { using (Process p = Process.GetProcessById(pid)) return p.ProcessName; }
            catch { return null; }          // erişilemiyor (yönetici / zombi süreç)
        }

        /// <summary>
        /// Portları hazırlar: eski EngelAsici süreçlerini kapatır.
        /// Başka bir uygulama tutuyorsa false döner ve nedeni açıklar.
        /// </summary>
        public static bool TryPrepare(int[] ports, out string message)
        {
            lock (Gate)
            {
                return TryPrepareCore(ports, out message);
            }
        }

        private static bool TryPrepareCore(int[] ports, out string message)
        {
            message = string.Empty;

            // Önce hızlı kontrol: portlardan biri kapalıysa hiç iş yapma
            List<int> busy = new List<int>();
            foreach (int port in ports)
                if (NetUtil.PortIsOpen("127.0.0.1", port, 400)) busy.Add(port);

            if (busy.Count == 0) return true;

            Dictionary<int, List<int>> listeners = FindAllListeners();   // TEK netstat
            int self = Process.GetCurrentProcess().Id;

            foreach (int port in busy)
            {
                List<int> pids;
                if (!listeners.TryGetValue(port, out pids)) continue;

                foreach (int pid in pids)
                {
                    if (pid == self) continue;

                    string name = OwnerName(pid);
                    if (name == null)
                    {
                        // Süreç bitmiş (orphan soket) ya da adı okunamıyor. Eskiden "bizim" sayılıp
                        // öldürülüyordu → başka bir programı (hizmet, sistem süreci) öldürebiliyordu.
                        Log.Debug("Port {0}: PID {1} sahibi okunamadı (orphan olabilir); dokunulmadı.", port, pid);
                        continue;
                    }

                    if (!name.StartsWith("EngelAsici", StringComparison.OrdinalIgnoreCase))
                    {
                        message = string.Format(
                            "{0} portunu başka bir program kullanıyor: {1} (PID {2}).\r\n\r\n" +
                            "Lütfen o programı kapatıp tekrar deneyin.", port, name, pid);
                        return false;
                    }

                    Log.Warn("Port {0} eski bir EngelAsici süreci tarafından tutuluyor (PID {1}); kapatılıyor...",
                        port, pid);

                    try
                    {
                        using (Process p = Process.GetProcessById(pid))
                        {
                            p.Kill();
                            p.WaitForExit(3000);
                        }
                    }
                    catch
                    {
                        string so, se;
                        Proc.Run("taskkill.exe", "/F /PID " + pid, out so, out se, 8000);
                    }
                }

                for (int i = 0; i < 10 && NetUtil.PortIsOpen("127.0.0.1", port, 120); i++)
                    Thread.Sleep(100);

                if (NetUtil.PortIsOpen("127.0.0.1", port, 300))
                {
                    message = string.Format(
                        "{0} portu hâlâ kullanımda.\r\n\r\n" +
                        "Bilgisayarı yeniden başlatın ya da Görev Yöneticisi'nden " +
                        "EngelAsici süreçlerini kapatıp tekrar deneyin.", port);
                    return false;
                }

                Log.Info("Port {0} boşaltıldı.", port);
            }

            return true;
        }
    }
}
