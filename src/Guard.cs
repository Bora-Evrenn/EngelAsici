using System;
using System.Diagnostics;
using System.Threading;

namespace EngelAsici
{
    /// <summary>
    /// Bekçi: ana süreç zorla kapatılırsa (Görev Yöneticisi, antivirüs, çökme) PAC adresi ve DNS
    /// yönlendirme kuralı kalır. İnternet bu hâlde de çalışır, ama engelli siteler hiç çözümlenmez.
    /// Bu küçük yardımcı süreç ana sürecin bitmesini bekler, kalanları temizler ve kapanır.
    /// </summary>
    internal static class Guard
    {
        private static Process _guard;

        public static void EnsureRunning()
        {
            if (!Admin.IsElevated) return;
            try
            {
                if (_guard != null && !_guard.HasExited) return;

                ProcessStartInfo psi = new ProcessStartInfo(
                    System.Reflection.Assembly.GetExecutingAssembly().Location,
                    "--guard " + Process.GetCurrentProcess().Id);
                psi.UseShellExecute = true;              // soket tutamaçları miras kalmasın
                psi.WindowStyle = ProcessWindowStyle.Hidden;
                _guard = Process.Start(psi);
            }
            catch (Exception ex) { Log.Warn("Bekçi başlatılamadı: {0}", ex.Message); }
        }

        public static void Run(string pidText)
        {
            int pid;
            if (!int.TryParse(pidText, out pid)) return;

            try { using (Process main = Process.GetProcessById(pid)) main.WaitForExit(); }
            catch (ArgumentException) { }                // zaten bitmiş

            Thread.Sleep(300);

            // Yeni bir pencere açıldıysa onarımı o yapar; iki süreç aynı ayara yazmasın
            bool created;
            using (Mutex mutex = new Mutex(true, "EngelAsici_SingleInstance", out created))
            {
                if (!created) return;

                bool healed = false;
                try { healed |= SystemProxy.HealStaleProxy(); } catch { }
                try { healed |= Nrpt.Remove(); } catch { }
                try { healed |= DnsSetup.HealStaleDns(); } catch { }
                if (healed) Log.Warn("Bekçi: uygulama beklenmedik şekilde kapandı; internet ayarları geri alındı.");
            }
        }
    }
}
