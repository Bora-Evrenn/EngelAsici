using System;
using System.Collections.Generic;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace EngelAsici
{
    /// <summary>
    /// Giriş noktası. Argüman yoksa GUI, varsa konsol modu.
    /// </summary>
    internal static class Program
    {
        private const string Version = "1.0";

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool AttachConsole(int dwProcessId);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr FindWindow(string className, string windowName);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int command);

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        private const uint WM_CLOSE = 0x0010;

        [STAThread]
        private static void Main(string[] args)
        {
            // .NET varsayılanı 2 bağlantı/ana makine → yoğun trafikte DoH istekleri kuyruğa
            // girip zaman aşımına uğruyordu. Yükseltiyoruz + TLS 1.2 garantisi.
            try
            {
                ServicePointManager.DefaultConnectionLimit = 32;
                ServicePointManager.Expect100Continue = false;
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                ThreadPool.SetMinThreads(200, 200);      // ani bağlantı dalgalarında kuyruk olmasın
            }
            catch { }

            // Arka plan iş parçacığındaki yakalanmamış hata süreci SONLANDIRIR (.NET davranışı).
            // Sistem DNS'i 127.0.0.1'de kalırsa tüm internet gider → ölmeden önce geri al.
            AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs e)
            {
                try { Log.Error("Yakalanmamış hata: {0}", e.ExceptionObject); } catch { }
                if (!e.IsTerminating) return;

                try { Log.Error("Uygulama kapanıyor; DNS ve proxy ayarları geri alınıyor..."); } catch { }
                try
                {
                    if (DnsSetup.PointingToLoopback() && !DnsSetup.Restore())
                        DnsSetup.ResetLoopbackDns();
                }
                catch { }
                try { if (SystemProxy.GetLoopbackProxyPort() > 0) SystemProxy.Restore(); } catch { }
            };
            try
            {
                System.Windows.Forms.Application.SetUnhandledExceptionMode(
                    System.Windows.Forms.UnhandledExceptionMode.CatchException);
                System.Windows.Forms.Application.ThreadException += delegate(object s, System.Threading.ThreadExceptionEventArgs e)
                {
                    try { Log.Error("Arayüz hatası: {0}", e.Exception); } catch { }
                };
            }
            catch { }

            if (args.Length > 0)
            {
                // GUI (winexe) derlemesinde de konsol çıktısı görünsün
                try { AttachConsole(-1); } catch { }
                try { Console.OutputEncoding = Encoding.UTF8; } catch { }
            }

            if (args.Length == 0)
            {
                RunGui();
                return;
            }

            string command = args[0].TrimStart('-', '/').ToLowerInvariant();

            switch (command)
            {
                case "help":
                case "h":
                case "?":
                    PrintHelp();
                    return;

                case "selftest":
                case "test":
                    Log.Message += delegate(string line) { Console.WriteLine(line); };
                    try { Environment.ExitCode = SelfTest.RunAll(); }
                    catch (Exception ex) { Console.WriteLine("Test hatası: " + ex.Message); Environment.ExitCode = 3; }
                    return;

                case "restore":
                    RestoreAll();
                    return;

                case "discord":
                case "discord-baslat":
                    LaunchDiscord(ParseOptions(args));
                    return;

                case "general":
                case "genel":
                    RunGeneral(ParseOptions(args));
                    return;

                case "tunnel":
                case "tunel":
                    RunTunnelOnly(ParseOptions(args));
                    return;

                case "ports":
                case "portlar":
                    ShowPorts(ParseOptions(args));
                    return;

                case "gui":
                    RunGui();
                    return;

                case "auto":
                case "otomatik":
                    RunGui(true);
                    return;

                case "guard":
                    Guard.Run(args.Length > 1 ? args[1] : null);
                    return;

                case "stop":
                case "durdur":
                    Environment.ExitCode = StopRunningInstance() ? 0 : 1;
                    return;

                default:
                    RunConsole(ParseOptions(args));
                    return;
            }
        }

        /// <summary>
        /// Açık EngelAsici penceresini nazikçe kapatır (kapanışta DNS/proxy geri alınır),
        /// sonra ölü kalmış ayarları onarır. Yönetici olarak çalıştırılmalıdır.
        /// </summary>
        private static bool StopRunningInstance()
        {
            int self = System.Diagnostics.Process.GetCurrentProcess().Id;
            IntPtr handle = IntPtr.Zero;

            foreach (System.Diagnostics.Process p in System.Diagnostics.Process.GetProcessesByName("EngelAsici"))
            {
                try
                {
                    if (p.Id == self) continue;
                    if (p.MainWindowHandle != IntPtr.Zero) { handle = p.MainWindowHandle; break; }
                }
                catch { }
            }

            if (handle != IntPtr.Zero)
            {
                Console.WriteLine("Açık EngelAsici penceresi kapatılıyor...");
                ShowWindow(handle, 9);                                 // SW_RESTORE
                SetForegroundWindow(handle);
                PostMessage(handle, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
            }

            bool alive = AnyEngelAsiciRunning(self);
            for (int i = 0; i < 40 && alive; i++)                      // en fazla 20 sn
            {
                System.Threading.Thread.Sleep(500);
                alive = AnyEngelAsiciRunning(self);
            }

            if (alive)
                Console.WriteLine("Uyarı: EngelAsici penceresi kapanmadı (yönetici yetkisi gerekir).");

            // Ölü kalmış DNS/proxy ayarlarını onar → internet kesilmesin
            try { SystemProxy.HealStaleProxy(); } catch { }
            try { DnsSetup.HealStaleDns(); } catch { }

            bool loopback = false;
            try { loopback = DnsSetup.PointingToLoopback(); } catch { }
            if (loopback)
            {
                Console.WriteLine("DNS hâlâ loopback: geri yükleniyor...");
                try { if (!DnsSetup.Restore()) DnsSetup.ResetLoopbackDns(); }
                catch { }
            }

            Console.WriteLine(alive
                ? "Uyarı: ayarlar onarılmaya çalışıldı ama uygulama hâlâ açık."
                : "Hazır: EngelAsici kapalı, DNS/proxy normal.");
            return !alive;
        }

        /// <summary>Başka bir EngelAsici süreci çalışıyor mu? (erişim reddedilirse çalışıyor say)</summary>
        private static bool AnyEngelAsiciRunning(int self)
        {
            try
            {
                foreach (System.Diagnostics.Process p in System.Diagnostics.Process.GetProcessesByName("EngelAsici"))
                {
                    try { if (p.Id != self && !p.HasExited) return true; }
                    catch { return true; }
                }
            }
            catch { }
            return false;
        }

        private static void RunGui()
        {
            RunGui(false);
        }

        private static void RunGui(bool autoStart)
        {
            bool created;
            System.Threading.Mutex mutex = new System.Threading.Mutex(true, "EngelAsici_SingleInstance", out created);
            if (!created)
            {
                if (autoStart)
                {
                    // --auto: eski pencereyi kapat ve yeni sürümü başlat
                    Console.WriteLine("Eski EngelAsici kapatılıyor...");
                    StopRunningInstance();

                    for (int i = 0; i < 20 && !created; i++)       // mutex'i devral
                    {
                        System.Threading.Thread.Sleep(300);
                        try { mutex.Dispose(); } catch { }
                        mutex = new System.Threading.Mutex(true, "EngelAsici_SingleInstance", out created);
                    }

                    if (!created)
                        Console.WriteLine("Uyarı: tek örnek kilidi alınamadı; yine de başlatılıyor.");
                }
                else
                {
                    // Zaten açık: yeni pencere açmak yerine var olanı öne getir
                    IntPtr existing = FindWindow(null, "EngelAsici");
                    if (existing != IntPtr.Zero)
                    {
                        ShowWindow(existing, 9);        // SW_RESTORE
                        SetForegroundWindow(existing);
                        return;
                    }
                }
            }

            if (!created)
            {
                MessageBox.Show(
                    "EngelAsici zaten çalışıyor.\r\n\r\nAçık olan pencereyi kullanın " +
                    "(Görev çubuğunda olabilir).",
                    "EngelAsici", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            try
            {
                Application.Run(new MainForm(autoStart));
            }
            catch (Exception ex)
            {
                MessageBox.Show("Beklenmeyen hata:\n\n" + ex, "EngelAsici",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                GC.KeepAlive(mutex);
            }
        }

        private static AppConfig ParseOptions(string[] args)
        {
            AppConfig cfg = AppConfig.Load();

            for (int i = 0; i < args.Length; i++)
            {
                string option = args[i].TrimStart('-', '/').ToLowerInvariant();

                switch (option)
                {
                    case "console":
                    case "run":
                    case "start":
                    case "discord":
                    case "discord-baslat":
                    case "general":
                    case "genel":
                    case "tunnel":
                    case "tunel":
                    case "ports":
                    case "portlar":
                        break;

                    case "general-mode":
                        cfg.GeneralMode = true;
                        break;

                    case "general-http":
                        cfg.GeneralIncludeHttp = true;
                        break;

                    case "port":
                        if (i + 1 < args.Length)
                        {
                            int value;
                            if (int.TryParse(args[++i], out value)) cfg.Port = value;
                        }
                        break;

                    case "bind":
                        if (i + 1 < args.Length)
                        {
                            string value = args[++i];
                            System.Net.IPAddress parsed;
                            if (System.Net.IPAddress.TryParse(value, out parsed)) cfg.BindAddress = value;
                        }
                        break;

                    case "mode":
                        if (i + 1 < args.Length) cfg.Mode = args[++i];
                        break;

                    case "split":
                    case "split-pos":
                        if (i + 1 < args.Length)
                        {
                            int value;
                            if (int.TryParse(args[++i], out value)) cfg.SplitPosition = value;
                        }
                        break;

                    case "fragments":
                        if (i + 1 < args.Length)
                        {
                            int value;
                            if (int.TryParse(args[++i], out value)) cfg.Fragments = value;
                        }
                        break;

                    case "delay":
                        if (i + 1 < args.Length)
                        {
                            int value;
                            if (int.TryParse(args[++i], out value)) cfg.FragmentDelayMs = value;
                        }
                        break;

                    case "dns":
                        if (i + 1 < args.Length)
                        {
                            string value = args[++i].ToLowerInvariant();
                            if (value == "none" || value == "off") cfg.ApplyDohDns = false;
                            else { cfg.ApplyDohDns = true; cfg.DohProvider = value; }
                        }
                        break;

                    case "system-proxy":
                        cfg.ApplySystemProxy = true;
                        break;

                    case "no-system-proxy":
                        cfg.ApplySystemProxy = false;
                        break;

                    case "winhttp":
                        cfg.ApplyWinHttpProxy = true;
                        break;

                    case "no-http":
                        cfg.EnableHttpProxy = false;
                        break;

                    case "no-socks":
                        cfg.EnableSocks5 = false;
                        break;

                    case "no-split-http":
                        cfg.SplitHttpHost = false;
                        break;

                    case "verbose":
                    case "v":
                        cfg.Verbose = true;
                        break;

                    default:
                        Console.WriteLine("Bilinmeyen seçenek: {0}  (yardım için: EngelAsici --help)", args[i]);
                        break;
                }
            }

            cfg.Normalize();
            return cfg;
        }

        private static void RunConsole(AppConfig cfg)
        {
            Log.Verbose = cfg.Verbose;
            Log.Message += delegate(string line) { Console.WriteLine(line); };

            Console.WriteLine("EngelAsici {0} - konsol modu", Version);
            Console.WriteLine("  {0}", cfg.Describe());
            Console.WriteLine();

            // NOT: komut satırı seçenekleri KAYDEDİLMEZ. Eskiden "--port 8950 --no-system-proxy"
            // gibi tek seferlik bir test, arayüzün kalıcı ayarlarını (port, sistem proxy'si)
            // sessizce değiştiriyordu. Ayarları yalnızca arayüz kaydeder.

            ProxyServer proxy = new ProxyServer(cfg);
            try
            {
                proxy.Start();
            }
            catch (Exception ex)
            {
                Console.WriteLine("Proxy başlatılamadı: " + ex.Message);
                Environment.ExitCode = 2;
                return;
            }

            string server = "127.0.0.1:" + cfg.Port;
            bool proxyApplied = false;
            bool winhttpApplied = false;

            if (cfg.ApplySystemProxy)
            {
                try
                {
                    SystemProxy.Apply(server, "<local>;localhost;127.*;10.*;172.16.*;192.168.*");
                    proxyApplied = true;
                }
                catch (Exception ex)
                {
                    Log.Error("Sistem proxy'si ayarlanamadı: {0}", ex.Message);
                }
            }

            if (cfg.ApplyWinHttpProxy) winhttpApplied = SystemProxy.ApplyWinHttp(server);
            if (cfg.ApplyDohDns) DnsSetup.ApplyDoh(cfg.DohProvider);

            ManualResetEvent stopSignal = new ManualResetEvent(false);
            Console.CancelKeyPress += delegate(object sender, ConsoleCancelEventArgs ce)
            {
                ce.Cancel = true;
                stopSignal.Set();
            };

            Console.WriteLine();
            Console.WriteLine("Hazır. Çıkmak için Ctrl+C.");
            stopSignal.WaitOne();

            proxy.Stop();
            if (proxyApplied) SystemProxy.Restore();
            if (winhttpApplied) SystemProxy.ResetWinHttp();
            Console.WriteLine("Kapatıldı.");
        }

        private static void RunGeneral(AppConfig cfg)
        {
            Log.Verbose = cfg.Verbose;
            Log.Message += delegate(string line) { Console.WriteLine(line); };

            cfg.GeneralMode = true;
            Console.WriteLine("EngelAsici {0} - GENEL MOD (tüm uygulamalar)", Version);
            Console.WriteLine("  {0}", cfg.Describe());
            Console.WriteLine();

            GeneralMode general = new GeneralMode(cfg);
            try
            {
                general.Start();
            }
            catch (Exception ex)
            {
                Console.WriteLine("Genel mod başlatılamadı: " + ex.Message);
                Environment.ExitCode = 2;
                return;
            }

            ManualResetEvent stopSignal = new ManualResetEvent(false);
            Console.CancelKeyPress += delegate(object sender, ConsoleCancelEventArgs ce)
            {
                ce.Cancel = true;
                stopSignal.Set();
            };

            Console.WriteLine();
            Console.WriteLine("Hazır. Discord dahil TÜM uygulamalar tünelleniyor.");
            Console.WriteLine("Çıkmak için Ctrl+C (DNS ayarları otomatik geri yüklenir).");

            stopSignal.WaitOne();
            general.Stop();
            Console.WriteLine("Kapatıldı.");
        }

        /// <summary>
        /// Yalnızca şeffaf tüneli çalıştırır (sistem DNS'i değiştirilmez).
        /// Tanılama için: curl --resolve alanadi:443:127.0.0.1 https://alanadi/
        /// </summary>
        /// <summary>Aday loopback adreslerini ve seçimi gösterir (tanılama).</summary>
        private static void ShowPorts(AppConfig cfg)
        {
            Console.WriteLine("=== Loopback port durumu (53/UDP, 80, 443) ===");

            string[] candidates = new string[] { "127.0.0.1", "::1", "127.0.0.2", "127.0.0.3", "127.0.0.4" };
            foreach (string text in candidates)
            {
                System.Net.IPAddress ip = System.Net.IPAddress.Parse(text);
                bool free = PortUtil.IsFamilyFree(ip, new int[] { 80, 443 }, 53);
                Console.WriteLine("  {0,-10} : {1}", text, free ? "BOŞ  ✔" : "DOLU ✘");
            }

            System.Net.IPAddress chosen = PortUtil.PickHijackAddress(new int[] { 80, 443 }, 53);
            Console.WriteLine();
            Console.WriteLine("Seçilecek adres : {0}",
                chosen == null ? "(yok — yeniden başlatma gerekli)" : chosen.ToString());
            Console.WriteLine("Yerel proxy portu: {0} (tercih {1})",
                PortUtil.PickFreeTcpPort(cfg.Port), cfg.Port);
        }

        private static void RunTunnelOnly(AppConfig cfg)
        {
            Log.Verbose = cfg.Verbose;
            Log.Message += delegate(string line) { Console.WriteLine(line); };

            List<int> ports = new List<int>();
            ports.Add(cfg.GeneralHttpsPort);
            if (cfg.GeneralIncludeHttp) ports.Add(cfg.GeneralHttpPort);
            if (cfg.GeneralSpeedPort > 0 && cfg.GeneralSpeedPort != cfg.GeneralHttpsPort
                && cfg.GeneralSpeedPort != cfg.GeneralHttpPort)
                ports.Add(cfg.GeneralSpeedPort);          // Speedtest / 8080

            Console.WriteLine("EngelAsici {0} - yalnızca şeffaf tünel", Version);
            Console.WriteLine("  mod={0} parça={1} gecikme={2}ms", cfg.Mode, cfg.Fragments, cfg.FragmentDelayMs);
            Console.WriteLine();

            TransparentTunnel tunnel = new TransparentTunnel(cfg);

            System.Net.IPAddress bind;
            if (System.Net.IPAddress.TryParse(cfg.BindAddress, out bind))
                tunnel.BindAddress = bind;

            tunnel.Start(ports);

            // Genel moddaki AYNI seçici DNS sunucusu, ama sistem DNS'i değiştirilmez:
            // genel modu interneti kesmeden denemek/teşhis etmek için
            // (ör. --bind 127.0.0.5 ile; "nslookup discord.com 127.0.0.5").
            DnsServer dns = null;
            try
            {
                dns = new DnsServer(tunnel.BindAddress, tunnel.BindAddress, cfg.GeneralDnsPort, true);
                dns.HijackAll = cfg.GeneralHijackAll;
                dns.SetHijackDomains(cfg.GeneralHijackDomains);
                dns.Start();
                tunnel.DnsHint = dns;
            }
            catch (Exception ex)
            {
                Console.WriteLine("DNS sunucusu açılamadı ({0}:{1}): {2}", tunnel.BindAddress, cfg.GeneralDnsPort, ex.Message);
                dns = null;
            }

            ManualResetEvent stopSignal = new ManualResetEvent(false);
            Console.CancelKeyPress += delegate(object sender, ConsoleCancelEventArgs ce)
            {
                ce.Cancel = true;
                stopSignal.Set();
            };

            Console.WriteLine();
            Console.WriteLine("Test:  nslookup discord.com {0}", tunnel.BindAddress);
            Console.WriteLine("       curl --resolve discord.com:443:{0} https://discord.com/ -I", tunnel.BindAddress);
            Console.WriteLine("Çıkmak için Ctrl+C.");
            stopSignal.WaitOne();

            tunnel.Stop();
            if (dns != null) dns.Stop();
        }

        private static void LaunchDiscord(AppConfig cfg)
        {
            Log.Message += delegate(string line) { Console.WriteLine(line); };

            string proxyUrl = "http://127.0.0.1:" + cfg.Port;
            bool running = NetUtil.PortIsOpen("127.0.0.1", cfg.Port, 700);

            Console.WriteLine("Proxy adresi : {0}", proxyUrl);
            Console.WriteLine("Proxy durumu : {0}", running ? "çalışıyor" : "ÇALIŞMIYOR (önce EngelAsici'yi başlatın)");

            Console.WriteLine("Discord kurulumları taranıyor...");
            System.Collections.Generic.List<DiscordLauncher.Install> installs =
                DiscordLauncher.FindInstallations();
            if (installs.Count == 0) Console.WriteLine("  kurulum bulunamadı");

            foreach (DiscordLauncher.Install install in installs)
                Console.WriteLine("  bulundu: {0} -> {1}", install.Name, install.ExePath);

            bool ok;
            string message = DiscordLauncher.LaunchWithProxy(proxyUrl, out ok);
            Console.WriteLine();
            Console.WriteLine(message);
            if (!ok) Environment.ExitCode = 2;
        }

        private static void RestoreAll()
        {
            Log.Message += delegate(string line) { Console.WriteLine(line); };
            Console.WriteLine("EngelAsici - ayarları geri alma");

            try { SystemProxy.Restore(); }
            catch (Exception ex) { Console.WriteLine("Sistem proxy: " + ex.Message); }

            try
            {
                if (Admin.IsElevated) SystemProxy.ResetWinHttp();
                else Console.WriteLine("WinHTTP geri alma atlandı (yönetici yetkisi gerekir).");
            }
            catch (Exception ex) { Console.WriteLine("WinHTTP: " + ex.Message); }

            try
            {
                if (Admin.IsElevated) DnsSetup.Restore();
                else Console.WriteLine("DNS geri yükleme atlandı (yönetici yetkisi gerekir).");
            }
            catch (Exception ex) { Console.WriteLine("DNS: " + ex.Message); }
        }

        private static void PrintHelp()
        {
            Console.WriteLine("EngelAsici {0} - DPI/SNI engellerini aşan yerel proxy", Version);
            Console.WriteLine();
            Console.WriteLine("KULLANIM");
            Console.WriteLine("  EngelAsici.exe                          Grafik arayüzü aç");
            Console.WriteLine("  EngelAsici-cli.exe --console [seçenek]  Konsol modunda çalıştır");
            Console.WriteLine("  EngelAsici-cli.exe --selftest           Kendi kendini test et");
            Console.WriteLine("  EngelAsici-cli.exe --stop               Açık pencereyi kapat + ayarları geri al");
            Console.WriteLine("  EngelAsici-cli.exe --auto               Aç, eskiyi kapat, korumayı otomatik başlat");
            Console.WriteLine("  EngelAsici-cli.exe --discord            Discord'u proxy ile (yeniden) başlat");
            Console.WriteLine("  EngelAsici-cli.exe --general            GENEL MOD: tüm uygulamalar (yönetici gerekir)");
            Console.WriteLine("  EngelAsici-cli.exe --tunnel             Yalnızca şeffaf tünel (tanılama)");
            Console.WriteLine("  EngelAsici-cli.exe --restore            Proxy/DNS ayarlarını geri al");
            Console.WriteLine();
            Console.WriteLine("SEÇENEKLER");
            Console.WriteLine("  --port N               Yerel proxy portu (varsayılan 8899)");
            Console.WriteLine("  --mode M               Sni | sni-end | header | fixed | record | off");
            Console.WriteLine("  --split N              Sabit modda kesme konumu (bayt)");
            Console.WriteLine("  --fragments N          İlk paket kaç parçaya bölünsün (2-16)");
            Console.WriteLine("  --delay MS             Parçalar arası bekleme (ms)");
            Console.WriteLine("  --dns cloudflare       Sistem DNS'ini DoH yap (google|quad9|none)");
            Console.WriteLine("  --system-proxy         Sistem proxy'sini ayarla (varsayılan açık)");
            Console.WriteLine("  --no-system-proxy      Sistem proxy'sine dokunma");
            Console.WriteLine("  --winhttp              WinHTTP proxy'sini de ayarla (yönetici)");
            Console.WriteLine("  --no-http / --no-socks Protokolleri kapat");
            Console.WriteLine("  --no-split-http        HTTP Host başlığını parçalama");
            Console.WriteLine("  --verbose              Ayrıntılı günlük");
            Console.WriteLine();
            Console.WriteLine("ÖRNEK");
            Console.WriteLine("  EngelAsici-cli.exe --console --port 8899 --mode sni --fragments 2 --delay 30");
            Console.WriteLine();
            Console.WriteLine("Bilgi: Ayar dosyası %APPDATA%\\EngelAsici\\config.json,");
            Console.WriteLine("       günlük %APPDATA%\\EngelAsici\\engelasici.log içindedir.");
        }
    }
}
