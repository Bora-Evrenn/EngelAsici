using System;
using System.Text;

namespace EngelAsici
{
    /// <summary>
    /// Otomatik proxy yapılandırması (PAC). Sabit sistem proxy'si yerine kullanılır, çünkü
    /// "PROXY ...; DIRECT" satırı güvenlidir: EngelAsici çökse, zorla kapatılsa ya da elektrik
    /// gitse bile Windows kendiliğinden doğrudan bağlanır, internet kesilmez.
    /// </summary>
    internal static class Pac
    {
        public const string Path = "/proxy.pac";

        /// <summary>Sürüm eki, Windows'un eski PAC içeriğini önbellekten kullanmasını önler.</summary>
        public static string Url(int port)
        {
            return "http://127.0.0.1:" + port + Path + "?v=" + DateTime.UtcNow.Ticks;
        }

        /// <summary>Adres bizim PAC adresimizse portunu, değilse 0 döndürür.</summary>
        public static int OwnPort(string url)
        {
            Uri uri;
            if (string.IsNullOrEmpty(url) || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out uri)) return 0;
            return uri.Host == "127.0.0.1" && uri.AbsolutePath == Path ? uri.Port : 0;
        }

        public static string Build(AppConfig cfg)
        {
            StringBuilder list = new StringBuilder();
            foreach (string d in DirectDomains.All(cfg.DirectDomains))
            {
                if (list.Length > 0) list.Append(',');
                list.Append('"').Append(d).Append('"');
            }

            return
                "var direct = [" + list + "];\n" +
                "function FindProxyForURL(url, host) {\n" +
                "  host = host.toLowerCase();\n" +
                "  if (isPlainHostName(host) || host == \"localhost\" || host.indexOf(\":\") >= 0) return \"DIRECT\";\n" +
                "  if (/^\\d+\\.\\d+\\.\\d+\\.\\d+$/.test(host) &&\n" +
                "      /^(127\\.|10\\.|192\\.168\\.|169\\.254\\.|172\\.(1[6-9]|2\\d|3[01])\\.)/.test(host)) return \"DIRECT\";\n" +
                "  if (/\\.(local|lan|home|internal|localhost)$/.test(host)) return \"DIRECT\";\n" +
                "  for (var i = 0; i < direct.length; i++) {\n" +
                "    if (host == direct[i] || dnsDomainIs(host, \".\" + direct[i])) return \"DIRECT\";\n" +
                "  }\n" +
                "  return \"PROXY 127.0.0.1:" + cfg.Port + "; DIRECT\";\n" +
                "}\n";
        }
    }
}
