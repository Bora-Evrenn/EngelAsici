using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;

namespace EngelAsici
{
    /// <summary>
    /// Loopback portları için yardımcılar: bir port/ailenin kullanılabilirliğini
    /// ölçer ve gerekirse IPv6 loopback'e (::1) düşer. Orphan (ölü süreç) soketleri
    /// yüzünden 127.0.0.1 kullanılamıyorsa uygulama yine de çalışabilsin diye.
    /// </summary>
    internal static class PortUtil
    {
        public static bool IsTcpFree(IPAddress address, int port)
        {
            try
            {
                TcpListener listener = new TcpListener(address, port);
                listener.Start();
                NetUtil.DisableInheritance(listener.Server);
                listener.Stop();
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static bool IsUdpFree(IPAddress address, int port)
        {
            try
            {
                using (UdpClient client = new UdpClient(new IPEndPoint(address, port)))
                {
                    NetUtil.DisableInheritance(client.Client);
                    return true;
                }
            }
            catch
            {
                return false;
            }
        }

        /// <summary>DNS (udp+tcp) ve tünel (tcp) portları verilen ailede boş mu?</summary>
        public static bool IsFamilyFree(IPAddress address, int[] tcpPorts, int dnsPort)
        {
            foreach (int port in tcpPorts)
                if (!IsTcpFree(address, port)) return false;

            return IsUdpFree(address, dnsPort) && IsTcpFree(address, dnsPort);
        }

        /// <summary>
        /// Kullanılabilir bir loopback adresi seçer.
        /// Sıra: 127.0.0.1 → ::1 → 127.0.0.2 … 127.0.0.9
        /// (Orphan soketler bir adresi kilitlese bile diğerleri kullanılabilir.)
        /// </summary>
        public static IPAddress PickHijackAddress(int[] tcpPorts, int dnsPort)
        {
            List<IPAddress> candidates = new List<IPAddress>();
            candidates.Add(IPAddress.Loopback);
            candidates.Add(IPAddress.IPv6Loopback);
            for (int i = 2; i <= 9; i++)
                candidates.Add(new IPAddress(new byte[] { 127, 0, 0, (byte)i }));

            foreach (IPAddress candidate in candidates)
            {
                if (IsFamilyFree(candidate, tcpPorts, dnsPort))
                {
                    if (!candidate.Equals(IPAddress.Loopback) && !candidate.Equals(IPAddress.IPv6Loopback))
                        Log.Info("127.0.0.1/::1 portları doluydu; {0} adresi kullanılacak.", candidate);

                    return candidate;
                }
            }

            return null;
        }

        /// <summary>Adres bir loopback adresi mi (127.0.0.0/8 veya ::1)?</summary>
        public static bool IsLoopbackAddress(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            string value = text.Trim();

            if (value == "::1" || value == "[::1]") return true;

            IPAddress ip;
            if (!IPAddress.TryParse(value, out ip)) return false;
            return IPAddress.IsLoopback(ip) ||
                   (ip.AddressFamily == AddressFamily.InterNetwork && ip.GetAddressBytes()[0] == 127);
        }

        /// <summary>Tercih edilen port dolduysa (ör. orphan) sıradaki boş portu döner.</summary>
        public static int PickFreeTcpPort(int preferred)
        {
            for (int port = preferred; port < preferred + 20 && port <= 65535; port++)
                if (IsTcpFree(IPAddress.Loopback, port)) return port;

            return preferred;
        }
    }
}
