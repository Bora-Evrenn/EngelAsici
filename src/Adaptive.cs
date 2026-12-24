using System;
using System.Collections.Generic;
using System.Net.Sockets;
using System.Threading;
using EngelAsici.Enums;

namespace EngelAsici
{
    /// <summary>
    /// Her site için ÇALIŞAN gönderim yöntemini bulur ve hatırlar.
    /// Tek yöntem herkese uymaz: engelli siteler ClientHello'nun iki TLS kaydına bölünmesini
    /// ("record") ister; Microsoft'un oturum açma sunucuları ise bölünmüş ClientHello'ya hiç
    /// yanıt vermez. İstemciye henüz tek bayt gitmediği için, yanıt gelmezse yeni bağlantı açıp
    /// aynı ClientHello'yu başka yöntemle göndermek güvenlidir.
    /// </summary>
    internal static class Adaptive
    {
        /// <summary>Son yöntem dışındaki denemelerde sunucunun ilk yanıtı için beklenen süre.</summary>
        public static int ReplyTimeoutMs = 3000;

        private const int MaxEntries = 4096;
        private static readonly Dictionary<string, SplitMode> Learned =
            new Dictionary<string, SplitMode>(StringComparer.OrdinalIgnoreCase);
        private static readonly object Sync = new object();

        private enum Reply { Ok, Rejected, Timeout }

        public static void Clear()
        {
            lock (Sync) Learned.Clear();
        }

        /// <summary>Denenecek yöntemler: öğrenilen, siteye uygun varsayılan, sonra diğerleri.</summary>
        public static List<SplitMode> Order(AppConfig cfg, string host)
        {
            List<SplitMode> order = new List<SplitMode>();
            SplitMode chosen = cfg.ToSplitMode();
            if (chosen == SplitMode.Off)                  // kullanıcı parçalamayı kapattı
            {
                order.Add(SplitMode.Off);
                return order;
            }

            SplitMode known;
            lock (Sync)
            {
                if (!string.IsNullOrEmpty(host) && Learned.TryGetValue(host, out known)) order.Add(known);
            }
            if (DirectDomains.Contains(host, cfg.DirectDomains)) AddOnce(order, SplitMode.Off);
            AddOnce(order, chosen);
            AddOnce(order, SplitMode.Record);
            AddOnce(order, SplitMode.Off);
            return order;
        }

        private static void AddOnce(List<SplitMode> list, SplitMode mode)
        {
            if (!list.Contains(mode)) list.Add(mode);
        }

        /// <summary>
        /// İlk paketi gönderir; gerekirse <paramref name="reconnect"/> ile yeniden bağlanıp sıradaki
        /// yöntemi dener. Kullanılacak bağlantıyı döndürür (eskisi değiştiyse kapatılmıştır);
        /// hiç bağlantı kalmadıysa null.
        /// </summary>
        public static TcpClient SendFirst(AppConfig cfg, string host, byte[] first, ClientHelloInfo hello,
                                          TcpClient upstream, Func<TcpClient> reconnect,
                                          Relay.Counters counters, string tag)
        {
            Interlocked.Add(ref counters.BytesUp, first.Length);

            if (hello == null || !hello.IsClientHello)
            {
                SplitPlan plain = Relay.Plan(cfg, first, hello);
                if (plain.Parts.Count > 1) Interlocked.Increment(ref counters.Fragmented);
                Log.Debug("{0} -> {1}", tag, plain.Description);
                Relay.SendParts(upstream.GetStream(), plain.Parts, cfg.FragmentDelayMs);
                return upstream;
            }

            string key = string.IsNullOrEmpty(hello.Sni) ? host : hello.Sni;
            List<SplitMode> order = Order(cfg, key);

            for (int i = 0; i < order.Count; i++)
            {
                SplitMode mode = order[i];
                bool last = i == order.Count - 1;
                SplitPlan plan = TlsFragmenter.BuildPlan(mode, cfg.SplitPosition, cfg.Fragments, first, hello);
                Log.Debug("{0} -> {1}", tag, plan.Description);

                Reply reply;
                try
                {
                    Relay.SendParts(upstream.GetStream(), plan.Parts, cfg.FragmentDelayMs);
                    if (order.Count == 1) return upstream;
                    reply = WaitReply(upstream, ReplyTimeoutMs);
                }
                catch (System.IO.IOException) { reply = Reply.Rejected; }       // gönderirken RST
                catch (SocketException) { reply = Reply.Rejected; }

                if (reply == Reply.Ok)
                {
                    if (plan.Parts.Count > 1) Interlocked.Increment(ref counters.Fragmented);
                    Remember(key, mode, i > 0);
                    return upstream;
                }
                if (last) return upstream;                // sonucu istemci kendisi görsün

                Log.Debug("{0}: {1} yöntemi {2}; sıradaki deneniyor.", tag, mode,
                    reply == Reply.Timeout ? "yanıtsız kaldı" : "reddedildi");
                try { upstream.Close(); } catch { }
                upstream = reconnect();
                if (upstream == null) return null;
            }
            return upstream;
        }

        private static void Remember(string host, SplitMode mode, bool viaFallback)
        {
            if (string.IsNullOrEmpty(host)) return;
            lock (Sync)
            {
                if (Learned.Count >= MaxEntries) Learned.Clear();
                Learned[host] = mode;
            }
            if (viaFallback) Log.Info("{0} için çalışan yöntem bulundu: {1}", host, mode);
        }

        private static Reply WaitReply(TcpClient upstream, int timeoutMs)
        {
            Socket s = upstream.Client;
            if (!s.Poll(timeoutMs * 1000, SelectMode.SelectRead)) return Reply.Timeout;
            byte[] head = new byte[1];
            int n = s.Receive(head, 0, 1, SocketFlags.Peek);
            if (n <= 0) return Reply.Rejected;
            return head[0] == 0x15 ? Reply.Rejected : Reply.Ok;      // 0x15 = TLS uyarısı (ör. decode_error)
        }
    }

    /// <summary>
    /// Engelli olmayan ve proxy'den/parçalamadan zarar gören alan adları (Microsoft hesabı, Store,
    /// Office, Xbox). PAC dosyası bunları doğrudan bağlar; mağaza uygulamaları (AppContainer)
    /// 127.0.0.1'deki bir proxy'ye zaten erişemez.
    /// </summary>
    internal static class DirectDomains
    {
        public static readonly string[] BuiltIn = new string[]
        {
            "microsoft.com", "cloud.microsoft", "microsoft365.com", "windows.com", "windows.net",
            "windowsupdate.com", "live.com", "live.net", "microsoftonline.com", "microsoftonline-p.com",
            "onmicrosoft.com", "msauth.net", "msftauth.net", "msauthimages.net", "msftauthimages.net",
            "msidentity.com", "msftconnecttest.com", "msftncsi.com", "s-microsoft.com", "msocdn.com",
            "office.com", "office.net", "office365.com", "outlook.com", "hotmail.com", "sharepoint.com",
            "onedrive.com", "1drv.com", "1drv.ms", "onenote.com", "onenote.net", "sfx.ms", "aka.ms",
            "gfx.ms", "skype.com", "msn.com", "bing.com", "bing.net", "azure.com", "azure.net",
            "visualstudio.com", "xbox.com", "xboxlive.com", "xboxservices.com", "gamepass.com",
            "minecraft.net", "minecraftservices.com", "mojang.com"
        };

        public static bool Contains(string host, string[] extra)
        {
            if (string.IsNullOrEmpty(host)) return false;
            string h = host.TrimEnd('.').ToLowerInvariant();
            foreach (string d in All(extra))
                if (h == d || h.EndsWith("." + d, StringComparison.Ordinal)) return true;
            return false;
        }

        public static List<string> All(string[] extra)
        {
            List<string> all = new List<string>(BuiltIn);
            if (extra != null)
            {
                foreach (string raw in extra)
                {
                    string d = Clean(raw);
                    if (d.Length > 0 && !all.Contains(d)) all.Add(d);
                }
            }
            return all;
        }

        /// <summary>Alan adını sadeleştirir; ad olamayacak karakter varsa boş döner (PAC'e gömülür).</summary>
        public static string Clean(string raw)
        {
            if (raw == null) return "";
            string d = raw.Trim().TrimEnd('.').ToLowerInvariant();
            if (d.StartsWith("*.")) d = d.Substring(2);
            d = d.TrimStart('.');
            foreach (char c in d)
                if (!(c >= 'a' && c <= 'z') && !(c >= '0' && c <= '9') && c != '-' && c != '.' && c != '_') return "";
            return d;
        }
    }
}
