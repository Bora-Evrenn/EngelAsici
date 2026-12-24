using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace EngelAsici
{
    /// <summary>
    /// Windows sistem proxy'sini (WinINET: tarayıcılar, Discord, Steam vb.)
    /// ayarlar / geri alır. Önceki ayarlar JSON olarak yedeklenir.
    /// </summary>
    public static class SystemProxy
    {
        private const string RegPath = @"Software\Microsoft\Windows\CurrentVersion\Internet Settings";
        private const int InternetOptionSettingsChanged = 39;
        private const int InternetOptionRefresh = 37;

        [DllImport("wininet.dll", SetLastError = true, CharSet = CharSet.Auto)]
        private static extern bool InternetSetOption(IntPtr hInternet, int dwOption, IntPtr lpBuffer, int dwBufferLength);

        public sealed class Snapshot
        {
            public bool ProxyEnable;
            public string ProxyServer;
            public string ProxyOverride;
            public string AutoConfigURL;
        }

        public static string BackupPath
        {
            get { return Path.Combine(Log.DataDirectory, "proxy-backup.json"); }
        }

        public static bool HasBackup
        {
            get { return File.Exists(BackupPath); }
        }

        public static Snapshot Capture()
        {
            Snapshot s = new Snapshot();
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RegPath, false))
                {
                    if (k != null)
                    {
                        object v = k.GetValue("ProxyEnable");
                        s.ProxyEnable = v != null && Convert.ToInt32(v) != 0;
                        s.ProxyServer = Convert.ToString(k.GetValue("ProxyServer"));
                        s.ProxyOverride = Convert.ToString(k.GetValue("ProxyOverride"));
                        s.AutoConfigURL = Convert.ToString(k.GetValue("AutoConfigURL"));
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Warn("Sistem proxy ayarları okunamadı: {0}", ex.Message);
            }
            return s;
        }

        /// <summary>Yalnızca henüz yedek yoksa yazar (orijinal ayarlar korunur).</summary>
        public static void EnsureBackup(string ownServer)
        {
            try
            {
                if (File.Exists(BackupPath)) return;
                Snapshot s = Capture();

                // Çökmeden kalan KENDİ adresimizi "özgün ayar" diye yedekleme: kapanışta ölü
                // proxy geri yüklenir ve internet tamamen giderdi.
                if (string.Equals(s.ProxyServer, ownServer, StringComparison.OrdinalIgnoreCase))
                {
                    s.ProxyEnable = false;
                    s.ProxyServer = null;
                }
                if (Pac.OwnPort(s.AutoConfigURL) > 0) s.AutoConfigURL = null;
                File.WriteAllText(BackupPath, new JavaScriptSerializer().Serialize(s), Encoding.UTF8);
                Log.Info("Sistem proxy ayarları yedeklendi: {0}", BackupPath);
            }
            catch (Exception ex)
            {
                Log.Warn("Proxy ayarları yedeklenemedi: {0}", ex.Message);
            }
        }

        public static Snapshot LoadBackup()
        {
            try
            {
                if (!File.Exists(BackupPath)) return null;
                return new JavaScriptSerializer().Deserialize<Snapshot>(File.ReadAllText(BackupPath, Encoding.UTF8));
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// Sistemi yerel PAC dosyamıza yönlendirir. Sabit ProxyServer YAZILMAZ: uygulama ölürse
        /// sabit proxy interneti tamamen keser, PAC ise kendiliğinden doğrudan bağlantıya düşer.
        /// </summary>
        public static void Apply(int port)
        {
            EnsureBackup("127.0.0.1:" + port);
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RegPath, true))
            {
                if (k == null) throw new InvalidOperationException("Internet Settings anahtarı açılamadı.");
                k.SetValue("ProxyEnable", 0, RegistryValueKind.DWord);
                k.SetValue("AutoConfigURL", Pac.Url(port), RegistryValueKind.String);
            }
            Notify();
            Log.Info("Sistem proxy'si ayarlandı (PAC): 127.0.0.1:{0}", port);
        }

        /// <summary>Önceki ayarlara döner ve yedek dosyasını siler.</summary>
        public static void Restore()
        {
            Snapshot s = LoadBackup();
            if (s == null)
            {
                // Yedek yoksa kullanıcının ayarlarına dokunma; yalnızca ölü yerel proxy'yi kapat.
                if (!ClearDeadLoopback())
                {
                    Notify();
                    Log.Info("Proxy yedeği bulunamadı; sistem ayarlarına dokunulmadı.");
                }
                return;
            }

            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RegPath, true))
            {
                if (k == null) throw new InvalidOperationException("Internet Settings anahtarı açılamadı.");
                k.SetValue("ProxyEnable", s.ProxyEnable ? 1 : 0, RegistryValueKind.DWord);
                if (string.IsNullOrEmpty(s.ProxyServer)) k.DeleteValue("ProxyServer", false);
                else k.SetValue("ProxyServer", s.ProxyServer, RegistryValueKind.String);
                if (string.IsNullOrEmpty(s.ProxyOverride)) k.DeleteValue("ProxyOverride", false);
                else k.SetValue("ProxyOverride", s.ProxyOverride, RegistryValueKind.String);
                if (string.IsNullOrEmpty(s.AutoConfigURL)) k.DeleteValue("AutoConfigURL", false);
                else k.SetValue("AutoConfigURL", s.AutoConfigURL, RegistryValueKind.String);
            }
            Notify();
            try { File.Delete(BackupPath); } catch { }
            Log.Info("Sistem proxy ayarları geri yüklendi.");
            ClearDeadLoopback();
        }

        /// <summary>Sistem proxy'si dinlenmeyen yerel bir porta işaret ediyorsa kapatır.</summary>
        public static bool ClearDeadLoopback()
        {
            int port = GetLoopbackProxyPort();
            if (port <= 0 || NetUtil.PortIsOpen("127.0.0.1", port, 700)) return false;
            return ClearIfLoopback(port);
        }

        /// <summary>Sistem, verilen porttaki PAC dosyamıza ayarlı mı? (doğrulama için)</summary>
        public static bool IsApplied(int expectedPort)
        {
            try
            {
                int port = Pac.OwnPort(Capture().AutoConfigURL);
                return port > 0 && (expectedPort <= 0 || port == expectedPort);
            }
            catch { return false; }
        }

        /// <summary>
        /// Sistem bizim PAC'imize ya da (eski sürümden kalan) 127.0.0.1'deki sabit bir proxy'ye
        /// işaret ediyorsa portu döndürür; yoksa 0.
        /// </summary>
        public static int GetLoopbackProxyPort()
        {
            Snapshot s = Capture();
            int pacPort = Pac.OwnPort(s.AutoConfigURL);
            if (pacPort > 0) return pacPort;
            if (!s.ProxyEnable || string.IsNullOrEmpty(s.ProxyServer)) return 0;

            string value = s.ProxyServer.Trim();
            int port;

            if (value.IndexOf('=') > 0)          // "http=127.0.0.1:8899;https=127.0.0.1:8899"
            {
                foreach (string part in value.Split(';'))
                {
                    int eq = part.IndexOf('=');
                    if (eq > 0 && TryParseLoopback(part.Substring(eq + 1), out port)) return port;
                }
                return 0;
            }

            return TryParseLoopback(value, out port) ? port : 0;
        }

        private static bool TryParseLoopback(string value, out int port)
        {
            port = 0;
            if (string.IsNullOrEmpty(value)) return false;

            string v = value.Trim();
            int idx = v.LastIndexOf(':');
            if (idx <= 0) return false;

            string host = v.Substring(0, idx).Trim();
            if (!int.TryParse(v.Substring(idx + 1), out port)) return false;

            return host == "127.0.0.1" || host == "::1" || host == "[::1]" ||
                   string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Sistem proxy'si yalnızca verilen loopback portuna işaret ediyorsa proxy'yi kapatır.
        /// (Başka bir proxy'ye asla dokunmaz.)
        /// </summary>
        public static bool ClearIfLoopback(int port)
        {
            if (GetLoopbackProxyPort() != port) return false;
            bool pac = Pac.OwnPort(Capture().AutoConfigURL) > 0;

            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RegPath, true))
            {
                if (k == null) return false;
                if (pac) k.DeleteValue("AutoConfigURL", false);
                else
                {
                    k.SetValue("ProxyEnable", 0, RegistryValueKind.DWord);
                    k.DeleteValue("ProxyServer", false);
                }
            }

            Notify();
            Log.Info("Ölü proxy ayarı temizlendi (127.0.0.1:{0}).", port);
            return true;
        }

        /// <summary>
        /// EngelAsici çöktü/zorla kapatıldıysa geride kalan ölü proxy ayarını onarır.
        /// </summary>
        public static bool HealStaleProxy()
        {
            int port = GetLoopbackProxyPort();
            if (port <= 0) return false;
            if (NetUtil.PortIsOpen("127.0.0.1", port, 700)) return false;   // proxy gerçekten çalışıyor

            Log.Warn("Sistem proxy'si çalışmayan bir porta (127.0.0.1:{0}) işaret ediyor; onarılıyor...", port);

            Restore();
            ClearIfLoopback(port);
            return true;
        }

        /// <summary>Değişikliği çalışan uygulamalara (WinINET) bildirir.</summary>
        public static void Notify()
        {
            try
            {
                InternetSetOption(IntPtr.Zero, InternetOptionSettingsChanged, IntPtr.Zero, 0);
                InternetSetOption(IntPtr.Zero, InternetOptionRefresh, IntPtr.Zero, 0);
            }
            catch (Exception ex)
            {
                Log.Debug("InternetSetOption hatası: {0}", ex.Message);
            }
        }

        /// <summary>WinHTTP proxy'si (hizmetler/.NET uygulamaları) - yönetici gerekir.</summary>
        public static bool ApplyWinHttp(string server)
        {
            string so, se;
            int code = Proc.Run("netsh.exe", "winhttp set proxy \"" + server + "\" \"<local>\"", out so, out se, 15000);
            bool ok = code == 0;
            if (ok) Log.Info("WinHTTP proxy ayarlandı: {0}", server);
            else Log.Warn("WinHTTP proxy ayarlanamadı (yönetici gerekir): {0}", se);
            return ok;
        }

        public static bool ResetWinHttp()
        {
            string so, se;
            int code = Proc.Run("netsh.exe", "winhttp reset proxy", out so, out se, 15000);
            bool ok = code == 0;
            if (ok) Log.Info("WinHTTP proxy sıfırlandı.");
            else Log.Warn("WinHTTP proxy sıfırlanamadı: {0}", se);
            return ok;
        }
    }
}
