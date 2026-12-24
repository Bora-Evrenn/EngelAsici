using System;
using System.Collections.Generic;
using System.Net;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32;

namespace EngelAsici
{
    /// <summary>
    /// Windows Ad Çözümleme İlkesi Tablosu (NRPT): YALNIZCA engelli alan adlarını yerel DNS'imize
    /// yönlendirir. Ağ bağdaştırıcısının DNS ayarına dokunulmaz; bu yüzden uygulama nasıl
    /// kapanırsa kapansın internetin geri kalanı çalışmaya devam eder.
    /// Alt süreç kullanmaz: oturum kapanırken/bilgisayar kapanırken de geri alınabilir.
    /// </summary>
    internal static class Nrpt
    {
        private const string LocalBase =
            @"SYSTEM\CurrentControlSet\Services\Dnscache\Parameters\DnsPolicyConfig";
        private const string PolicyBase =
            @"SOFTWARE\Policies\Microsoft\Windows NT\DNSClient\DnsPolicyConfig";

        // Kurallarımızı başkalarınınkinden (VPN, kurum ilkesi) ayıran sabit GUID öneki
        private const string KeyPrefix = "{E9A51C10-5D2B-4C6E-9A7F-";
        private const int NamesPerRule = 40;

        [DllImport("dnsapi.dll")]
        private static extern bool DnsFlushResolverCache();

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr OpenSCManager(string machine, string database, uint access);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr OpenService(IntPtr manager, string name, uint access);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool ControlService(IntPtr service, uint control, byte[] status);

        [DllImport("advapi32.dll")]
        private static extern bool CloseServiceHandle(IntPtr handle);

        /// <summary>Kural adları: ".alan.com" alt alan adlarını, "alan.com" adın kendisini kapsar.</summary>
        public static List<string> BuildNames(IEnumerable<string> domains, bool all)
        {
            List<string> names = new List<string>();
            if (all) { names.Add("."); return names; }
            if (domains == null) return names;
            foreach (string raw in domains)
            {
                string d = DirectDomains.Clean(raw);
                if (d.Length == 0 || names.Contains(d)) continue;
                names.Add("." + d);
                names.Add(d);
            }
            return names;
        }

        public static void Apply(IList<string> names, IPAddress server)
        {
            Remove();

            // Kurum ilkesi (GPO) kuralı varsa Windows yerel tabloyu yok sayar → oraya yaz
            string path = LocalBase;
            using (RegistryKey policy = Registry.LocalMachine.OpenSubKey(PolicyBase))
                if (policy != null && policy.SubKeyCount > 0) path = PolicyBase;

            using (RegistryKey root = Registry.LocalMachine.CreateSubKey(path))
            {
                for (int i = 0, rule = 0; i < names.Count; i += NamesPerRule, rule++)
                {
                    int count = Math.Min(NamesPerRule, names.Count - i);
                    string[] part = new string[count];
                    for (int k = 0; k < count; k++) part[k] = names[i + k];

                    using (RegistryKey key = root.CreateSubKey(KeyPrefix + rule.ToString("X12") + "}"))
                    {
                        key.SetValue("Version", 2, RegistryValueKind.DWord);
                        key.SetValue("Name", part, RegistryValueKind.MultiString);
                        key.SetValue("ConfigOptions", 8, RegistryValueKind.DWord);   // yalnızca DNS sunucusu
                        key.SetValue("GenericDNSServers", server.ToString(), RegistryValueKind.String);
                        key.SetValue("IPSECCARestriction", "", RegistryValueKind.String);
                        key.SetValue("DisplayName", "EngelAsici", RegistryValueKind.String);
                        key.SetValue("Comment", "EngelAsici", RegistryValueKind.String);
                    }
                }
            }
            Reload();
        }

        /// <summary>Yalnızca kendi kurallarımızı siler. Silinen varsa true.</summary>
        public static bool Remove()
        {
            bool removed = false;
            foreach (string path in new string[] { LocalBase, PolicyBase })
            {
                try
                {
                    if (!HasOurs(path)) continue;        // yetkisizken boşuna yazma izni isteme
                    using (RegistryKey root = Registry.LocalMachine.OpenSubKey(path, true))
                    {
                        foreach (string sub in root.GetSubKeyNames())
                        {
                            if (!IsOurs(sub)) continue;
                            root.DeleteSubKeyTree(sub, false);
                            removed = true;
                        }
                    }
                }
                catch (Exception ex) { Log.Warn("DNS yönlendirme kuralı silinemedi: {0}", ex.Message); }
            }
            if (removed) Reload();
            return removed;
        }

        public static bool Present { get { return HasOurs(LocalBase) || HasOurs(PolicyBase); } }

        private static bool IsOurs(string name)
        {
            return name.StartsWith(KeyPrefix, StringComparison.OrdinalIgnoreCase);
        }

        private static bool HasOurs(string path)
        {
            using (RegistryKey root = Registry.LocalMachine.OpenSubKey(path))
            {
                if (root == null) return false;
                foreach (string sub in root.GetSubKeyNames()) if (IsOurs(sub)) return true;
                return false;
            }
        }

        /// <summary>Kuralın gerçekten işlediğini Windows çözümleyicisiyle doğrular.</summary>
        public static bool Verify(string name, IPAddress expected)
        {
            for (int i = 0; i < 10; i++)
            {
                try
                {
                    foreach (IPAddress a in Dns.GetHostAddresses(name))
                        if (a.Equals(expected)) return true;
                }
                catch (System.Net.Sockets.SocketException) { }
                Thread.Sleep(300);
                Flush();
            }
            return false;
        }

        public static void Flush()
        {
            try { DnsFlushResolverCache(); } catch { }
        }

        /// <summary>DNS istemcisi hizmetine tabloyu yeniden okutur ve önbelleği boşaltır.</summary>
        private static void Reload()
        {
            const uint ScManagerConnect = 0x1, ServicePauseContinue = 0x40, ControlParamChange = 6;
            IntPtr manager = OpenSCManager(null, null, ScManagerConnect);
            if (manager != IntPtr.Zero)
            {
                IntPtr service = OpenService(manager, "Dnscache", ServicePauseContinue);
                if (service != IntPtr.Zero)
                {
                    if (!ControlService(service, ControlParamChange, new byte[28]))
                        Log.Debug("DNS istemcisi yenilenemedi (hata {0}).", Marshal.GetLastWin32Error());
                    CloseServiceHandle(service);
                }
                CloseServiceHandle(manager);
            }
            Flush();
        }
    }
}
