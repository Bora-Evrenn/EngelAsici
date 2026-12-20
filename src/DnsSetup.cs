using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Text;
using Microsoft.Win32;
using System.Web.Script.Serialization;

namespace EngelAsici
{
    public sealed class DohProvider
    {
        public string Key;
        public string Label;
        public string Primary;
        public string Secondary;
        public string Template;
    }

    /// <summary>
    /// Sistem DNS'ini DNS-over-HTTPS (DoH) sunucularına yönlendirir / geri alır.
    /// Yönetici yetkisi gerekir. DNS tabanlı engellemeleri aşmanın en etkili yolu.
    /// </summary>
    public static class DnsSetup
    {
        public static readonly DohProvider[] Providers = new DohProvider[]
        {
            new DohProvider
            {
                Key = "cloudflare", Label = "Cloudflare (1.1.1.1)",
                Primary = "1.1.1.1", Secondary = "1.0.0.1",
                Template = "https://cloudflare-dns.com/dns-query"
            },
            new DohProvider
            {
                Key = "google", Label = "Google (8.8.8.8)",
                Primary = "8.8.8.8", Secondary = "8.8.4.4",
                Template = "https://dns.google/dns-query"
            },
            new DohProvider
            {
                Key = "quad9", Label = "Quad9 (9.9.9.9)",
                Primary = "9.9.9.9", Secondary = "149.112.112.112",
                Template = "https://dns.quad9.net/dns-query"
            }
        };

        public static DohProvider Find(string key)
        {
            if (!string.IsNullOrEmpty(key))
            {
                foreach (DohProvider p in Providers)
                    if (string.Equals(p.Key, key, StringComparison.OrdinalIgnoreCase)) return p;
            }
            return Providers[0];
        }

        public static string BackupPath
        {
            get { return Path.Combine(Log.DataDirectory, "dns-backup.json"); }
        }

        public static bool HasBackup
        {
            get { return File.Exists(BackupPath); }
        }

        /// <summary>netsh dns add encryption yalnızca Windows 11 / Server 2022+ üzerinde var.</summary>
        public static bool IsDohSupported
        {
            get { return Environment.OSVersion.Version.Build >= 19645; }
        }

        /// <summary>Etkin (Up) fiziksel ağ arabirimlerinin adları — .NET ile (PowerShell'den ~100× hızlı).</summary>
        public static List<string> GetActiveInterfaces()
        {
            List<string> result = new List<string>();
            foreach (NetworkInterface nic in GetActiveNics())
                if (!result.Contains(nic.Name)) result.Add(nic.Name);
            return result;
        }

        private static List<NetworkInterface> GetActiveNics()
        {
            List<NetworkInterface> result = new List<NetworkInterface>();
            try
            {
                foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (nic.OperationalStatus != OperationalStatus.Up) continue;
                    if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    if (nic.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;

                    string name = nic.Name;
                    if (string.IsNullOrEmpty(name)) continue;
                    if (name.IndexOf("Loopback", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                    if (name.IndexOf("vEthernet", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                    if (name.IndexOf("Local Area Connection*", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                    if (name.IndexOf("Teredo", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                    if (name.IndexOf("isatap", StringComparison.OrdinalIgnoreCase) >= 0) continue;

                    result.Add(nic);
                }
            }
            catch (Exception ex) { Log.Debug("Arabirim listesi hatası: {0}", ex.Message); }
            return result;
        }

        // --- upstream (yönlendirme) önbelleği: her DNS sorgusunda dosya okumayı önler ---
        private static string _cachedUpstream;
        private static DateTime _cachedUpstreamAt = DateTime.MinValue;
        private static readonly object UpstreamLock = new object();

        public static void InvalidateUpstreamCache()
        {
            lock (UpstreamLock)
            {
                _cachedUpstream = null; _cachedUpstreamAt = DateTime.MinValue;
                _liveUpstream = null; _liveUpstreamAt = DateTime.MinValue;
            }
        }

        /// <summary>Etkin (Up) fiziksel ağ arabirimlerinin adları.</summary>
        public static List<string> GetActiveInterfacesOld()
        {
            List<string> result = new List<string>();
            string script =
                "Get-NetAdapter -Physical -ErrorAction SilentlyContinue | " +
                "Where-Object { $_.Status -eq 'Up' } | " +
                "ForEach-Object { $_.Name }";
            string output = Proc.PowerShell(script, 25000);
            if (string.IsNullOrEmpty(output)) return result;

            foreach (string raw in output.Split(new string[] { "\r\n", "\n" }, StringSplitOptions.None))
            {
                string name = raw.Trim();
                if (name.Length == 0) continue;
                if (name.StartsWith("Get-NetAdapter", StringComparison.OrdinalIgnoreCase)) continue;
                if (!result.Contains(name)) result.Add(name);
            }
            return result;
        }

        private const string RegV4 = @"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\";
        private const string RegV6 = @"SYSTEM\CurrentControlSet\Services\Tcpip6\Parameters\Interfaces\";

        private static string RegString(string basePath, string id, string name)
        {
            try
            {
                using (RegistryKey key = Registry.LocalMachine.OpenSubKey(basePath + id))
                    return key == null ? null : key.GetValue(name) as string;
            }
            catch { return null; }
        }

        private static List<string> SplitServers(string list)
        {
            List<string> result = new List<string>();
            if (string.IsNullOrEmpty(list)) return result;
            foreach (string t in list.Split(new char[] { ' ', ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                IPAddress ip;
                if (IPAddress.TryParse(t.Trim(), out ip) && !result.Contains(ip.ToString())) result.Add(ip.ToString());
            }
            return result;
        }

        private static bool AnyLoopback(List<string> servers)
        {
            foreach (string s in servers) if (PortUtil.IsLoopbackAddress(s)) return true;
            return false;
        }

        /// <summary>Mevcut DNS ayarlarını yedekler (yoksa).</summary>
        public static bool Backup()
        {
            return Backup(false);
        }

        /// <summary>
        /// DNS ayarlarını dns-backup.json içine kaydeder. Kayıt defterinden okunur (PowerShell'siz,
        /// ~1 ms) ve her arabirim için STATİK mi DHCP mi olduğu saklanır; böylece geri yüklemede
        /// DHCP'den gelen DNS kalıcı statik DNS'e dönüşmez. <paramref name="refresh"/>: mevcut
        /// yedeği güncelle (yalnızca sistem DNS'i şu an bize işaret etmiyorsa).
        /// </summary>
        public static bool Backup(bool refresh)
        {
            try
            {
                if (File.Exists(BackupPath) && !refresh) return true;

                List<Dictionary<string, object>> items = new List<Dictionary<string, object>>();
                foreach (NetworkInterface nic in GetActiveNics())
                {
                    List<string> s4 = SplitServers(RegString(RegV4, nic.Id, "NameServer"));
                    List<string> s6 = SplitServers(RegString(RegV6, nic.Id, "NameServer"));

                    // Bizim yönlendirmemiz hâlâ duruyorsa (çökme sonrası) bu hâli YEDEKLEME
                    if (AnyLoopback(s4) || AnyLoopback(s6))
                    {
                        if (File.Exists(BackupPath)) return true;   // eski (doğru) yedeği koru
                        s4.Clear(); s6.Clear();                      // en güvenlisi: DHCP
                    }

                    bool static4 = s4.Count > 0, static6 = s6.Count > 0;
                    List<string> all = new List<string>();
                    all.AddRange(static4 ? s4 : SplitServers(RegString(RegV4, nic.Id, "DhcpNameServer")));
                    all.AddRange(static6 ? s6 : SplitServers(RegString(RegV6, nic.Id, "DhcpNameServer")));

                    Dictionary<string, object> item = new Dictionary<string, object>();
                    item["InterfaceAlias"] = nic.Name;
                    item["ServerAddresses"] = all.ToArray();
                    item["Static4"] = static4;
                    item["Static6"] = static6;
                    items.Add(item);
                }

                if (items.Count == 0) return File.Exists(BackupPath);

                File.WriteAllText(BackupPath, new JavaScriptSerializer().Serialize(items), Encoding.UTF8);
                Log.Info("DNS ayarları yedeklendi ({0} arabirim): {1}", items.Count, BackupPath);
                InvalidateUpstreamCache();
                return true;
            }
            catch (Exception ex)
            {
                Log.Warn("DNS yedeği hatası: {0}", ex.Message);
                return File.Exists(BackupPath);
            }
        }

        /// <summary>Yedekteki statik/DHCP bilgisi (eski biçimli yedekte bilinmez → null).</summary>
        private static Dictionary<string, bool[]> LoadStaticFlags()
        {
            Dictionary<string, bool[]> flags = new Dictionary<string, bool[]>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (!File.Exists(BackupPath)) return flags;
                object[] array = new JavaScriptSerializer()
                    .DeserializeObject(File.ReadAllText(BackupPath, Encoding.UTF8)) as object[];
                if (array == null) return flags;

                foreach (object o in array)
                {
                    Dictionary<string, object> item = o as Dictionary<string, object>;
                    object alias, s4, s6;
                    if (item == null || !item.TryGetValue("InterfaceAlias", out alias)) continue;
                    if (!item.TryGetValue("Static4", out s4) || !item.TryGetValue("Static6", out s6)) continue;
                    flags[Convert.ToString(alias)] = new bool[] { Convert.ToBoolean(s4), Convert.ToBoolean(s6) };
                }
            }
            catch { }
            return flags;
        }

        /// <summary>Adres, arabirimin şu anki DHCP DNS listesinde mi? (eski biçimli yedekler için)</summary>
        private static bool IsDhcpProvided(string alias, bool ipv6, string address)
        {
            foreach (NetworkInterface nic in GetActiveNics())
            {
                if (!string.Equals(nic.Name, alias, StringComparison.OrdinalIgnoreCase)) continue;
                return SplitServers(RegString(ipv6 ? RegV6 : RegV4, nic.Id, "DhcpNameServer")).Contains(address);
            }
            return false;
        }

        /// <summary>Etkin arabirimlerin DNS'ini seçilen DoH sağlayıcısına çevirir.</summary>
        public static bool ApplyDoh(string providerKey)
        {
            if (!Admin.IsElevated)
            {
                Log.Warn("DNS/DoH ayarı için yönetici yetkisi gerekir. (Uygulamayı yönetici olarak çalıştırın.)");
                return false;
            }

            DohProvider provider = Find(providerKey);
            List<string> interfaces = GetActiveInterfaces();
            if (interfaces.Count == 0)
            {
                Log.Warn("Etkin ağ arabirimi bulunamadı.");
                return false;
            }

            Backup();
            bool allOk = true;

            foreach (string nic in interfaces)
            {
                string quoted = "\"" + nic + "\"";
                bool ipv4Ok = Netsh("interface ipv4 set dnsservers name=" + quoted +
                                    " static " + provider.Primary + " primary");
                Netsh("interface ipv4 add dnsservers name=" + quoted +
                      " " + provider.Secondary + " index=2");

                if (IsDohSupported)
                {
                    Netsh("dns add encryption server=" + provider.Primary +
                          " dohtemplate=" + provider.Template +
                          " autoupgrade=yes udpfallback=no");
                    Netsh("dns add encryption server=" + provider.Secondary +
                          " dohtemplate=" + provider.Template +
                          " autoupgrade=yes udpfallback=no");
                }

                if (ipv4Ok) Log.Info("DNS ayarlandı: {0} -> {1}", nic, provider.Primary);
                else { Log.Warn("DNS ayarlanamadı: {0}", nic); allOk = false; }
            }

            if (!IsDohSupported)
                Log.Warn("Bu Windows sürümü şifreli DNS (DoH) desteklemiyor; yalnızca DNS sunucusu değiştirildi.");

            FlushDns();
            return allOk;
        }

        /// <summary>Genel modda DNS'i değiştirdiğimiz arabirimlerin listesi (geri alma için).</summary>
        public static string HijackTargetsPath
        {
            get { return Path.Combine(Log.DataDirectory, "dns-hijack-targets.json"); }
        }

        private static List<string> LoadHijackTargets()
        {
            List<string> list = new List<string>();
            try
            {
                if (!File.Exists(HijackTargetsPath)) return list;

                object parsed = new JavaScriptSerializer()
                    .DeserializeObject(File.ReadAllText(HijackTargetsPath, Encoding.UTF8));

                object[] array = parsed as object[];
                if (array == null) return list;

                foreach (object item in array)
                {
                    string text = Convert.ToString(item);
                    if (!string.IsNullOrEmpty(text) && !list.Contains(text)) list.Add(text);
                }
            }
            catch { }
            return list;
        }

        /// <summary>Yedeklenen DNS ayarlarını geri yükler (DHCP'ye dönüş dahil).</summary>
        /// <summary>dns-backup.json → { arabirim adı: [sunucular] }</summary>
        private static Dictionary<string, List<string>> LoadBackupMap()
        {
            Dictionary<string, List<string>> map =
                new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

            try
            {
                if (!File.Exists(BackupPath)) return map;

                object parsed = new JavaScriptSerializer()
                    .DeserializeObject(File.ReadAllText(BackupPath, Encoding.UTF8));
                if (parsed == null) return map;

                object[] array = parsed as object[];
                List<object> items = new List<object>();
                if (array != null) items.AddRange(array);
                else items.Add(parsed);

                foreach (object o in items)
                {
                    Dictionary<string, object> item = o as Dictionary<string, object>;
                    if (item == null) continue;

                    object aliasObj;
                    if (!item.TryGetValue("InterfaceAlias", out aliasObj) || aliasObj == null) continue;
                    string alias = Convert.ToString(aliasObj);
                    if (string.IsNullOrEmpty(alias)) continue;

                    object serverObj;
                    if (!item.TryGetValue("ServerAddresses", out serverObj) || serverObj == null) continue;

                    List<string> values;
                    if (!map.TryGetValue(alias, out values))
                    {
                        values = new List<string>();
                        map[alias] = values;
                    }

                    object[] many = serverObj as object[];
                    if (many != null)
                    {
                        foreach (object a in many) values.Add(Convert.ToString(a));
                    }
                    else
                    {
                        values.Add(Convert.ToString(serverObj));
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Debug("DNS yedeği okunamadı: {0}", ex.Message);
            }

            return map;
        }

        public static bool Restore()
        {
            if (!Admin.IsElevated)
            {
                Log.Warn("DNS geri yükleme için yönetici yetkisi gerekir.");
                return false;
            }

            bool hasBackup = File.Exists(BackupPath);
            List<string> hijacked = LoadHijackTargets();

            if (!hasBackup && hijacked.Count == 0)
            {
                // Yedek yok ama DNS hâlâ loopback'te → interneti KESİNLİKLE kurtar
                bool pointing = false;
                try { pointing = PointingToLoopback(); } catch { }

                if (pointing)
                {
                    Log.Warn("DNS yedeği yok ama DNS loopback'te; DHCP'ye sıfırlanıyor.");
                    ResetLoopbackDns();
                    FlushDns();
                    return true;
                }

                Log.Warn("DNS yedeği bulunamadı; geri yükleme yapılmadı.");
                return false;
            }

            bool ok = false;

            // 1) Yedekten geri yükle — C# ile oku, netsh ile yaz (PowerShell'den ~10× hızlı)
            Dictionary<string, List<string>> byAlias = LoadBackupMap();
            Dictionary<string, bool[]> staticFlags = LoadStaticFlags();

            foreach (KeyValuePair<string, List<string>> kv in byAlias)
            {
                string alias = kv.Key;
                List<string> v4 = new List<string>(), v6 = new List<string>();

                foreach (string s in kv.Value)
                {
                    IPAddress ip;
                    if (!IPAddress.TryParse(s, out ip)) continue;
                    if (PortUtil.IsLoopbackAddress(s)) continue;          // bize ait kayıtları yazma
                    if (ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork) v4.Add(s);
                    else if (ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6) v6.Add(s);
                }

                // Orijinal ayar statik miydi? Yeni yedekte saklanır; eski yedekte, adres şu anki
                // DHCP listesindeyse DHCP kabul edilir. DHCP'den gelen DNS'i STATİK yazmak, başka
                // ağa geçince interneti bozar (eski davranış).
                bool[] f;
                bool static4, static6;
                if (staticFlags.TryGetValue(alias, out f)) { static4 = f[0]; static6 = f[1]; }
                else
                {
                    static4 = v4.Count > 0 && !IsDhcpProvided(alias, false, v4[0]);
                    static6 = v6.Count > 0 && !IsDhcpProvided(alias, true, v6[0]);
                }

                bool r4 = static4 && v4.Count > 0
                    ? NetshSetDnsList(alias, "ipv4", v4)
                    : Netsh("interface ipv4 set dnsservers name=\"" + alias + "\" source=dhcp");
                if (static6 && v6.Count > 0) NetshSetDnsList(alias, "ipv6", v6);
                else Netsh("interface ipv6 set dnsservers name=\"" + alias + "\" source=dhcp");
                if (r4) ok = true;

                Log.Info("DNS geri yüklendi: {0} -> {1}", alias,
                    static4 && v4.Count > 0 ? string.Join(", ", v4.ToArray()) : "otomatik (DHCP)");
            }

            // 2) Yedekte kaydı olmayan (DHCP ile gelmiş) ama bizim değiştirdiğimiz arabirimleri sıfırla
            foreach (string alias in hijacked)
            {
                if (byAlias.ContainsKey(alias)) continue;

                Netsh("interface ipv4 set dnsservers name=\"" + alias + "\" source=dhcp");
                Netsh("interface ipv6 set dnsservers name=\"" + alias + "\" source=dhcp");
                ok = true;
                Log.Info("DNS sıfırlandı (DHCP): {0}", alias);
            }

            // DoH şifreleme kayıtlarını da temizle
            foreach (DohProvider p in Providers)
            {
                Netsh("dns delete encryption server=" + p.Primary);
                Netsh("dns delete encryption server=" + p.Secondary);
            }

            FlushDns();

            // GÜVENCE: geri yükleme sonrası DNS hâlâ loopback'te kaldıysa DHCP'ye zorla
            try
            {
                if (PointingToLoopback())
                {
                    Log.Warn("DNS hâlâ loopback'te; DHCP'ye sıfırlanıyor (güvence).");
                    ResetLoopbackDns();
                }
            }
            catch { }

            if (ok)
            {
                // Yedek dosyası SİLİNMEZ: bir sonraki açılışta PowerShell ile yeniden
                // yedek almayı önler (açılışı ~2.5 sn hızlandırır). ISP DNS'i değişmediyse geçerlidir.
                try { File.Delete(HijackTargetsPath); } catch { }
                Log.Info("DNS ayarları geri yüklendi.");
            }
            else
            {
                Log.Warn("DNS ayarları geri yüklenemedi; ağ bağdaştırıcısı DNS'ini elle kontrol edin.");
            }

            return ok;
        }

        private static string _liveUpstream;
        private static DateTime _liveUpstreamAt = DateTime.MinValue;

        /// <summary>
        /// İletme/ISP çözümlemesi için ŞU ANKİ ağın DNS sunucusu. Önce etkin arabirimlerin
        /// DHCP'den aldığı DNS (kayıt defteri DhcpNameServer — biz statik 127.0.0.1 yazsak bile
        /// korunur), sonra kullanıcının kendi statik DNS'i, en son yedek dosyası.
        /// Eskiden yalnızca yedek dosyası kullanılıyordu: başka bir Wi-Fi'ye geçince eski
        /// ağın modem IP'sine soruluyor ve tüm iletilen sorgular zaman aşımına uğruyordu.
        /// </summary>
        public static string GetUpstreamServer()
        {
            lock (UpstreamLock)
            {
                if ((DateTime.UtcNow - _liveUpstreamAt).TotalSeconds < 30) return _liveUpstream;
            }

            string found = null;
            try
            {
                foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (nic.OperationalStatus != OperationalStatus.Up) continue;
                    if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback ||
                        nic.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;

                    using (RegistryKey key = Registry.LocalMachine.OpenSubKey(
                        @"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\" + nic.Id))
                    {
                        if (key == null) continue;
                        found = FirstUsableIpv4(key.GetValue("DhcpNameServer") as string)
                             ?? FirstUsableIpv4(key.GetValue("NameServer") as string);
                    }
                    if (found != null) break;
                }
            }
            catch (Exception ex) { Log.Debug("Güncel DNS sunucusu okunamadı: {0}", ex.Message); }

            if (found == null) found = GetBackupFirstServer();

            lock (UpstreamLock)
            {
                _liveUpstream = found;
                _liveUpstreamAt = DateTime.UtcNow;
            }
            return found;
        }

        private static string FirstUsableIpv4(string list)
        {
            if (string.IsNullOrEmpty(list)) return null;
            foreach (string token in list.Split(new char[] { ' ', ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                IPAddress ip;
                if (!IPAddress.TryParse(token.Trim(), out ip)) continue;
                if (ip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork) continue;
                if (PortUtil.IsLoopbackAddress(ip.ToString())) continue;
                return ip.ToString();
            }
            return null;
        }

        /// <summary>
        /// Yedek dosyasındaki ilk kullanılabilir IPv4 DNS sunucusunu döndürür.
        /// (Genel modda "güvenlik ağı" ikincil DNS olarak kullanılır.)
        /// </summary>
        public static string GetBackupFirstServer()
        {
            lock (UpstreamLock)                          // 5 dk önbellek: her sorguda dosya okumayı önler
            {
                if (_cachedUpstreamAt != DateTime.MinValue &&
                    (DateTime.UtcNow - _cachedUpstreamAt).TotalMinutes < 5)
                    return _cachedUpstream;
            }

            string found = null;
            try
            {
                if (!File.Exists(BackupPath)) return null;

                object parsed = new JavaScriptSerializer()
                    .DeserializeObject(File.ReadAllText(BackupPath, Encoding.UTF8));
                if (parsed == null) return null;

                List<Dictionary<string, object>> items = new List<Dictionary<string, object>>();
                object[] array = parsed as object[];
                if (array != null)
                {
                    foreach (object o in array)
                    {
                        Dictionary<string, object> d = o as Dictionary<string, object>;
                        if (d != null) items.Add(d);
                    }
                }
                else
                {
                    Dictionary<string, object> single = parsed as Dictionary<string, object>;
                    if (single != null) items.Add(single);
                }

                foreach (Dictionary<string, object> item in items)
                {
                    object serverObj;
                    if (!item.TryGetValue("ServerAddresses", out serverObj) || serverObj == null) continue;

                    List<string> addresses = new List<string>();
                    object[] many = serverObj as object[];
                    if (many != null)
                    {
                        foreach (object a in many) addresses.Add(Convert.ToString(a));
                    }
                    else
                    {
                        addresses.Add(Convert.ToString(serverObj));
                    }

                    foreach (string text in addresses)
                    {
                        IPAddress ip;
                        if (!IPAddress.TryParse(text, out ip)) continue;
                        if (IPAddress.IsLoopback(ip)) continue;
                        if (ip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork) continue;
                        found = ip.ToString();
                        break;
                    }
                    if (found != null) break;
                }
            }
            catch (Exception ex)
            {
                Log.Debug("Yedek DNS sunucusu okunamadı: {0}", ex.Message);
            }

            lock (UpstreamLock)
            {
                _cachedUpstream = found;
                _cachedUpstreamAt = DateTime.UtcNow;
            }
            return found;
        }

        /// <summary>
        /// Genel mod: sistem DNS'ini 127.0.0.1 yapar ve ikincil olarak eski sunucuyu bırakır.
        /// Böylece tünel çökse bile internet çalışmaya devam eder.
        /// </summary>
        public static bool SetHijackDns()
        {
            return SetHijackDns(IPAddress.Loopback);
        }

        public static bool SetHijackDns(IPAddress server)
        {
            return SetHijackDns(server, null);
        }

        /// <summary>
        /// Genel mod: sistem DNS'ini verilen loopback adrese çevirir.
        /// <paramref name="extra"/>: ikinci loopback adresi (ör. 127.0.0.2 + ::1).
        /// İKİ AİLE DE ayarlanmalı; aksi hâlde Windows DHCP'den gelen IPv6 DNS'i
        /// (modem, fe80::1) tercih eder ve ISP'nin engel sayfasını döndürür.
        /// </summary>
        public static bool SetHijackDns(IPAddress server, IPAddress extra)
        {
            if (!Admin.IsElevated)
            {
                Log.Warn("Genel mod için yönetici yetkisi gerekir.");
                return false;
            }

            List<string> interfaces = GetActiveInterfaces();
            if (interfaces.Count == 0)
            {
                Log.Warn("Etkin ağ arabirimi bulunamadı.");
                return false;
            }

            string serverText = server.ToString();
            bool ipv4 = server.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork;

            // Yedeği HER SEFERİNDE tazele (kayıt defterinden, ~1 ms). Eskiden yalnızca ilk
            // çalıştırmada alınıyordu; ağ/DNS değişince eski ağın ayarları geri yükleniyordu.
            // Backup(true), DNS hâlâ bizdeyse (çökme sonrası) eski yedeği korur.
            try { Backup(true); } catch { }

            // HIZLI YOL: netsh (PowerShell'den ~10× hızlı). İki aile birlikte ayarlanır.
            int okCount = 0;
            foreach (string nic in interfaces)
            {
                if (NetshSetDns(nic, ipv4 ? "ipv4" : "ipv6", serverText)) okCount++;

                if (extra != null)
                {
                    NetshSetDns(nic, ipv4 ? "ipv6" : "ipv4", extra.ToString());
                }
                else
                {
                    // Diğer aile DHCP'den geleni (modem) kullanmasın
                    Netsh("interface " + (ipv4 ? "ipv6" : "ipv4") +
                          " set dnsservers name=\"" + nic + "\" source=static address=none");
                }
            }

            if (okCount == 0)
            {
                // YAVAŞ YOL (yedek): PowerShell ile de dene
                string listText = extra != null
                    ? "'" + serverText + "','" + extra + "'"
                    : "'" + serverText + "'";
                string otherFamily = extra != null ? "" : (ipv4 ? "ipv6" : "ipv4");

                StringBuilder list = new StringBuilder();
                for (int i = 0; i < interfaces.Count; i++)
                {
                    if (i > 0) list.Append(",");
                    list.Append("'").Append(interfaces[i].Replace("'", "''")).Append("'");
                }

                string script =
                    "$ErrorActionPreference = 'Continue'\n" +
                    "foreach ($nic in @(" + list + ")) {\n" +
                    "  try {\n" +
                    "    Set-DnsClientServerAddress -InterfaceAlias $nic " +
                    "-ServerAddresses @(" + listText + ") -ErrorAction Stop\n" +
                    (otherFamily.Length > 0
                        ? "    netsh interface " + otherFamily + " set dnsservers name=\"$nic\" source=static address=none | Out-Null\n"
                        : "") +
                    "    Write-Output ('OK: ' + $nic)\n" +
                    "  } catch { Write-Output ('FAIL: ' + $nic + ' - ' + $_.Exception.Message) }\n" +
                    "}\n";

                string output = Proc.PowerShell(script, 60000);
                Log.Debug("DNS (PowerShell yedek yol) çıktısı: {0}", output.Replace("\r\n", " | "));

                foreach (string line in output.Split(new string[] { "\r\n", "\n" }, StringSplitOptions.None))
                    if (line.StartsWith("OK:", StringComparison.Ordinal)) okCount++;
            }

            InvalidateUpstreamCache();

            if (okCount == 0)
            {
                Log.Warn("Sistem DNS'i yönlendirilemedi (yönetici yetkisi / ağ arabirimi sorunu).");
                return false;
            }

            try
            {
                File.WriteAllText(HijackTargetsPath,
                    new JavaScriptSerializer().Serialize(interfaces), Encoding.UTF8);
            }
            catch { }

            Log.Info("Sistem DNS'i {0} adresine yönlendirildi ({1} arabirim). Eski sunucular yedekte: {2}",
                serverText, okCount, GetBackupFirstServer() ?? "-");

            // ISP'nin zehirli önbelleğini de temizle
            FlushDns();
            return true;
        }

        /// <summary>
        /// 127.0.0.1:53 (ve ::1:53) gerçekten DNS yanıtı veriyor mu?
        /// (Sadece "port açık" kontrolü, ölmüş/orphan soketlerde yanıltıcı olur.)
        /// </summary>
        public static bool DnsServerResponds()
        {
            byte[] query = DnsServer.BuildQuery(DnsServer.ProbeName, 1);

            if (Probe(query, IPAddress.Loopback)) return true;
            if (Probe(query, IPAddress.IPv6Loopback)) return true;

            return false;
        }

        private static bool Probe(byte[] query, IPAddress target)
        {
            try
            {
                using (System.Net.Sockets.UdpClient client =
                       new System.Net.Sockets.UdpClient(new System.Net.IPEndPoint(target, 0)))
                {
                    client.Client.ReceiveTimeout = 800;
                    client.Send(query, query.Length, new System.Net.IPEndPoint(target, 53));

                    System.Net.IPEndPoint remote = new System.Net.IPEndPoint(System.Net.IPAddress.Any, 0);
                    byte[] response = client.Receive(ref remote);

                    // A kaydı içeren yanıt beklenir (ANCOUNT > 0)
                    return response != null && response.Length > 12 &&
                           ((response[6] << 8) | response[7]) > 0;
                }
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// DNS'i 127.0.0.1 / ::1'den DHCP'ye (otomatik) sıfırlar.
        /// Yedek dosyası bozulmuş olsa bile interneti geri getirir.
        /// </summary>
        public static bool ResetLoopbackDns()
        {
            if (!Admin.IsElevated)
            {
                Log.Warn("DNS sıfırlama için yönetici yetkisi gerekir.");
                return false;
            }

            List<string> interfaces = GetActiveInterfaces();
            if (interfaces.Count == 0) return false;

            StringBuilder list = new StringBuilder();
            for (int i = 0; i < interfaces.Count; i++)
            {
                if (i > 0) list.Append(",");
                list.Append("'").Append(interfaces[i].Replace("'", "''")).Append("'");
            }

            string script =
                "$ErrorActionPreference = 'Continue'\n" +
                "foreach ($nic in @(" + list + ")) {\n" +
                "  $s = (Get-DnsClientServerAddress -InterfaceAlias $nic -AddressFamily IPv4 -ErrorAction SilentlyContinue).ServerAddresses\n" +
                "  if ($s -and ($s | Where-Object { $_ -match '^(127\\.|::1)' })) {\n" +
                "    try { Set-DnsClientServerAddress -InterfaceAlias $nic -ResetServerAddresses -ErrorAction Stop; Write-Output ('RESET: ' + $nic) }\n" +
                "    catch { Write-Output ('FAIL: ' + $nic + ' - ' + $_.Exception.Message) }\n" +
                "  }\n" +
                "  $s6 = (Get-DnsClientServerAddress -InterfaceAlias $nic -AddressFamily IPv6 -ErrorAction SilentlyContinue).ServerAddresses\n" +
                "  if ($s6 -and ($s6 | Where-Object { $_ -match '^(127\\.|::1)' })) {\n" +
                "    try { Set-DnsClientServerAddress -InterfaceAlias $nic -ResetServerAddresses -ErrorAction Stop; Write-Output ('RESET: ' + $nic) }\n" +
                "    catch { Write-Output ('FAIL: ' + $nic + ' - ' + $_.Exception.Message) }\n" +
                "  }\n" +
                "}\n";

            string output = Proc.PowerShell(script, 60000);
            bool ok = output.IndexOf("RESET:", StringComparison.Ordinal) >= 0;

            FlushDns();

            if (ok)
            {
                Log.Info("DNS otomatik (DHCP) ayarına sıfırlandı.");
                try { File.Delete(BackupPath); } catch { }
                try { File.Delete(HijackTargetsPath); } catch { }
            }
            else
            {
                Log.Warn("DNS sıfırlanamadı: {0}", output.Replace("\r\n", " | "));
            }

            return ok;
        }

        /// <summary>
        /// Sistem DNS'i 127.0.0.1'e ayarlı ama DNS sunucumuz yanıt vermiyorsa
        /// (uygulama çöktü/zorla kapatıldı) ayarları geri yükler.
        /// </summary>
        public static bool HealStaleDns()
        {
            try
            {
                // Sistem DNS'i loopback'e işaret etmiyorsa onarılacak bir şey yok.
                // (Eski mantık "işaret etmiyor ama sunucu yanıt veriyor" durumunda da
                //  onarım yapıp kullanıcının DNS'ini değiştirebiliyordu. Ayrıca sonucu
                //  kullanılmayan bir netsh çağrısı açılışı ~1 sn yavaşlatıyordu.)
                if (!PointingToLoopback()) return false;
                if (DnsServerResponds()) return false;                     // bizim sunucu ayakta

                Log.Warn("Sistem DNS'i bize ayarlı ama DNS sunucusu yanıt vermiyor; onarılıyor...");

                if (!Admin.IsElevated)
                {
                    Log.Warn("Onarım için yönetici yetkisi gerekir: uygulamayı yönetici olarak çalıştırın.");
                    return false;
                }

                bool restored = false;
                try { restored = Restore(); } catch { }

                if (!restored || PointingToLoopback()) // yedek bozuksa DHCP'ye sıfırla
                    return ResetLoopbackDns();

                return true;
            }
            catch (Exception ex)
            {
                Log.Debug("DNS onarımı başarısız: {0}", ex.Message);
                return false;
            }
        }

        public static bool PointingToLoopback()
        {
            // Kayıt defteri: DHCP değil, STATİK yazılmış DNS'leri gösterir (bizim yazdıklarımız).
            try
            {
                if (RegistryHasLoopback(@"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces")) return true;
                if (RegistryHasLoopback(@"SYSTEM\CurrentControlSet\Services\Tcpip6\Parameters\Interfaces")) return true;
            }
            catch { }

            // Yedek yol: netsh (kayıt defteri okunamazsa)
            try
            {
                foreach (string family in new string[] { "ipv4", "ipv6" })
                {
                    string so, se;
                    Proc.Run("netsh.exe", "interface " + family + " show dnsservers", out so, out se, 8000);
                    if (string.IsNullOrEmpty(so)) continue;

                    foreach (string raw in so.Split(new string[] { "\r\n", "\n" }, StringSplitOptions.None))
                    {
                        foreach (string token in raw.Split(new char[] { ' ', '\t', ',' }, StringSplitOptions.RemoveEmptyEntries))
                        {
                            if (token.IndexOf('.') < 0 && token.IndexOf(':') < 0) continue;
                            if (PortUtil.IsLoopbackAddress(token)) return true;
                        }
                    }
                }
            }
            catch { }

            return false;
        }

        /// <summary>Kayıt defterindeki statik DNS listesinde loopback var mı?</summary>
        private static bool RegistryHasLoopback(string path)
        {
            try
            {
                using (RegistryKey root = Registry.LocalMachine.OpenSubKey(path))
                {
                    if (root == null) return false;

                    foreach (string sub in root.GetSubKeyNames())
                    {
                        using (RegistryKey key = root.OpenSubKey(sub))
                        {
                            if (key == null) continue;

                            string text = key.GetValue("NameServer") as string;
                            if (string.IsNullOrEmpty(text)) continue;

                            foreach (string token in text.Split(new char[] { ' ', ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
                            {
                                IPAddress ip;
                                if (!IPAddress.TryParse(token.Trim(), out ip)) continue;
                                if (IPAddress.IsLoopback(ip)) return true;
                            }
                        }
                    }
                }
            }
            catch { }
            return false;
        }

        private static bool Netsh(string arguments)
        {
            string so, se;
            int code = Proc.Run("netsh.exe", arguments, out so, out se, 20000);
            if (code != 0) Log.Debug("netsh {0} -> {1} {2}", arguments, so, se);
            return code == 0;
        }

        /// <summary>Birden çok statik DNS sunucusunu sırayla yazar (ilk + ek sunucular).</summary>
        private static bool NetshSetDnsList(string nic, string family, List<string> servers)
        {
            if (servers.Count == 0) return false;
            bool ok = NetshSetDns(nic, family, servers[0]);
            for (int i = 1; i < servers.Count && i < 4; i++)
                Netsh("interface " + family + " add dnsservers name=\"" + nic + "\" address=" + servers[i] +
                      " index=" + (i + 1) + (family == "ipv4" ? " validate=no" : ""));
            return ok;
        }

        /// <summary>netsh ile tek ailenin DNS sunucusunu ayarlar (PowerShell'den ~10× hızlı).</summary>
        private static bool NetshSetDns(string nic, string family, string address)
        {
            string args = "interface " + family + " set dnsservers name=\"" + nic + "\" " +
                          "source=static address=" + address;
            if (family == "ipv4") args += " register=primary validate=no";
            return Netsh(args);
        }

        public static void FlushDns()
        {
            try
            {
                string so, se;
                Proc.Run("ipconfig.exe", "/flushdns", out so, out se, 15000);
                NetUtil.ClearCache();
                Log.Info("DNS önbelleği temizlendi.");
            }
            catch (Exception ex)
            {
                Log.Debug("DNS önbelleği temizlenemedi: {0}", ex.Message);
            }
        }
    }
}
