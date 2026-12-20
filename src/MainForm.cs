using System;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace EngelAsici
{
    /// <summary>
    /// Koyu temalı sade arayüz: tek ana düğme + iki bölüm (Koruma / Gelişmiş).
    /// Teknik ayarlar yalnızca "Gelişmiş" bölümünde.
    /// </summary>
    public sealed class MainForm : Form
    {
        private readonly AppConfig _cfg;
        private readonly bool _autoStart;
        private int _preferredPort;

        private ProxyServer _proxy;
        private GeneralMode _general;
        private bool _proxyApplied;
        private bool _winhttpApplied;
        private bool _busy;

        // Gezinme
        private Button navHome;
        private Button navAdvanced;
        private Panel navUnderline;
        private Panel panelHome;
        private Panel panelAdvanced;

        // Koruma bölümü
        private Label lblState;
        private Label lblDetail;
        private Label lblInfo;
        private Label lblAdmin;
        private Button btnToggle;
        private Button btnTest;
        private Button btnRestore;
        private Button btnElevate;

        // Gelişmiş bölümü
        private ComboBox cmbMethod;
        private NumericUpDown numPort;
        private NumericUpDown numDelay;
        private NumericUpDown numFragments;
        private NumericUpDown numSplit;
        private CheckBox chkVerbose;
        private TextBox txtLog;
        private Label lblStats;
        private System.Windows.Forms.Timer _timer;

        private bool IsRunning
        {
            get
            {
                if (_general != null && _general.Running) return true;
                if (_proxy != null && _proxy.Running) return true;
                return false;
            }
        }

        private bool IsGeneralRunning
        {
            get { return _general != null && _general.Running; }
        }

        public MainForm()
            : this(false)
        {
        }

        /// <param name="autoStart">true ise açılış bakımından sonra koruma otomatik başlar.</param>
        public MainForm(bool autoStart)
        {
            _autoStart = autoStart;
            _cfg = AppConfig.Load();

            BuildUi();
            LoadConfigIntoUi();

            Log.Message += OnLogMessage;

            _timer = new System.Windows.Forms.Timer();
            _timer.Interval = 1500;
            _timer.Tick += delegate { UpdateStats(); };
            _timer.Start();

            // Ağır bakım (port temizliği, DNS onarımı) pencere göründükten SONRA,
            // arka planda yapılır; aksi hâlde pencere saniyelerce açılmıyor gibi görünür.
            Shown += delegate { StartBackgroundMaintenance(); };

            UpdateStatus();
        }

        private void StartBackgroundMaintenance()
        {
            Log.Info("EngelAsici açıldı. Yönetici yetkisi: {0}", Admin.IsElevated ? "VAR" : "YOK");

            Thread worker = new Thread(delegate()
            {
                // Bakım, koruma açma/kapama ile AYNI ANDA çalışmasın: eskiden bakım sürerken
                // "Başlat"a basılınca bakım, yeni yazılan DNS ayarını ve yedeği siliyordu.
                Monitor.Enter(_stopLock);
                try
                {
                    if (_closing) return;

                    // 1) Portları tutan eski EngelAsici süreçleri
                    Stopwatch m = Stopwatch.StartNew();
                    string guardMessage;
                    if (!PortGuard.TryPrepare(new int[] { 53, 80, 443, _cfg.GeneralSpeedPort, _cfg.Port }, out guardMessage))
                        Log.Warn("Port bilgisi: {0}", guardMessage.Replace("\r\n", " "));
                    Log.Debug("Bakım: port {0} ms", m.ElapsedMilliseconds);

                    // 2) Ölü proxy/DNS ayarlarını onar
                    m.Restart();
                    SystemProxy.HealStaleProxy();
                    Log.Debug("Bakım: proxy {0} ms", m.ElapsedMilliseconds);

                    m.Restart();
                    DnsSetup.HealStaleDns();
                    Log.Debug("Bakım: DNS {0} ms", m.ElapsedMilliseconds);

                    Log.Info("Başlangıç bakımı tamamlandı.");

                    if (_autoStart)
                    {
                        Log.Info("Otomatik başlatma istendi; koruma açılıyor...");
                        // Normal düğme yolu: arka plan iş parçacığı + _busy koruması
                        // (eskiden StartProtection arayüz iş parçacığında çalışıp pencereyi donduruyordu)
                        try { BeginInvoke((Action)delegate { if (!_busy && !IsRunning) OnToggle(null, EventArgs.Empty); }); }
                        catch { }
                    }
                }
                catch (Exception ex)
                {
                    Log.Debug("Başlangıç bakımı hatası: {0}", ex.Message);
                }
                finally { Monitor.Exit(_stopLock); }
            });
            worker.IsBackground = true;
            worker.Start();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Theme.ApplyDarkTitleBar(this);
        }

        // ------------------------------------------------------------------ arayüz

        private void BuildUi()
        {
            Text = "EngelAsici";
            ClientSize = new Size(740, 580);
            MinimumSize = new Size(756, 620);
            StartPosition = FormStartPosition.CenterScreen;
            Font = new Font("Segoe UI", 9.5f);
            BackColor = Theme.Background;
            ForeColor = Theme.Text;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;

            TryLoadIcon();

            PictureBox logo = new PictureBox();
            logo.Location = new Point(16, 16);
            logo.Size = new Size(38, 38);
            logo.SizeMode = PictureBoxSizeMode.Zoom;
            logo.BackColor = Color.Transparent;
            try { logo.Image = Logo.Render(76); }
            catch { }
            Controls.Add(logo);

            Controls.Add(Theme.MakeLabel("EngelAsici", 64, 10, 300, 30,
                new Font("Segoe UI", 16f, FontStyle.Bold), Theme.Text));

            Controls.Add(Theme.MakeLabel("İnternet engellerini aşar · tek düğme", 66, 37, 420, 18,
                new Font("Segoe UI", 9f), Theme.Muted));

            navHome = MakeNavButton("Koruma", 16, 68, 132);
            navHome.Click += delegate { ShowSection(true); };
            Controls.Add(navHome);

            navAdvanced = MakeNavButton("Gelişmiş", 148, 68, 148);
            navAdvanced.Click += delegate { ShowSection(false); };
            Controls.Add(navAdvanced);

            navUnderline = new Panel();
            navUnderline.BackColor = Theme.Accent;
            navUnderline.Location = new Point(18, 100);
            navUnderline.Size = new Size(128, 3);
            Controls.Add(navUnderline);

            panelHome = new Panel();
            panelHome.Location = new Point(0, 110);
            panelHome.Size = new Size(740, 470);
            panelHome.BackColor = Theme.Background;
            Controls.Add(panelHome);

            panelAdvanced = new Panel();
            panelAdvanced.Location = new Point(0, 110);
            panelAdvanced.Size = new Size(740, 470);
            panelAdvanced.BackColor = Theme.Background;
            panelAdvanced.Visible = false;
            Controls.Add(panelAdvanced);

            BuildHomeSection();
            BuildAdvancedSection();
            ShowSection(true);
        }

        private Button MakeNavButton(string text, int x, int y, int w)
        {
            Button button = new Button();
            button.Text = text;
            button.Location = new Point(x, y);
            button.Size = new Size(w, 32);
            button.FlatStyle = FlatStyle.Flat;
            button.FlatAppearance.BorderSize = 0;
            button.FlatAppearance.MouseOverBackColor = Theme.Background;
            button.FlatAppearance.MouseDownBackColor = Theme.Background;
            button.BackColor = Theme.Background;
            button.ForeColor = Theme.Text;
            button.Font = new Font("Segoe UI", 10.5f, FontStyle.Bold);
            button.Cursor = Cursors.Hand;
            button.UseVisualStyleBackColor = false;
            return button;
        }

        private void ShowSection(bool home)
        {
            panelHome.Visible = home;
            panelAdvanced.Visible = !home;

            navHome.ForeColor = home ? Theme.Text : Theme.Muted;
            navAdvanced.ForeColor = home ? Theme.Muted : Theme.Text;

            navUnderline.Left = (home ? navHome.Left : navAdvanced.Left) + 2;
            navUnderline.Width = (home ? navHome.Width : navAdvanced.Width) - 4;
        }

        private void TryLoadIcon()
        {
            try
            {
                using (Bitmap bmp = Logo.Render(64))
                {
                    IntPtr handle = bmp.GetHicon();
                    using (Icon temp = Icon.FromHandle(handle))
                        this.Icon = (Icon)temp.Clone();
                    DestroyIcon(handle);
                }
            }
            catch
            {
                // Simge oluşturulamazsa varsayılan kalır.
            }
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyIcon(IntPtr handle);

        private void BuildHomeSection()
        {
            Panel card = Theme.MakeCard(14, 6, 688, 116);
            panelHome.Controls.Add(card);

            lblState = Theme.MakeLabel("Koruma kapalı", 20, 12, 460, 34,
                new Font("Segoe UI", 17f, FontStyle.Bold), Theme.Text);
            card.Controls.Add(lblState);

            lblDetail = Theme.MakeLabel("İnternet engellerini aşmak için korumayı açın.",
                22, 50, 455, 56, new Font("Segoe UI", 9.5f), Theme.Muted);
            card.Controls.Add(lblDetail);

            btnToggle = Theme.MakeButton("Korumayı Aç", 498, 24, 176, 68, true);
            btnToggle.Click += OnToggle;
            card.Controls.Add(btnToggle);

            btnTest = Theme.MakeButton("Bağlantıyı test et", 16, 134, 210, 44, false);
            btnTest.Click += OnTest;
            panelHome.Controls.Add(btnTest);

            btnRestore = Theme.MakeButton("Ayarları geri al", 238, 134, 210, 44, false);
            btnRestore.Click += OnRestore;
            panelHome.Controls.Add(btnRestore);

            btnElevate = Theme.MakeButton("Yönetici olarak yeniden başlat", 460, 134, 242, 44, false);
            btnElevate.Click += OnElevate;
            panelHome.Controls.Add(btnElevate);

            lblAdmin = Theme.MakeLabel("", 16, 190, 688, 20,
                new Font("Segoe UI", 8.5f), Theme.Muted);
            panelHome.Controls.Add(lblAdmin);

            lblInfo = Theme.MakeLabel("", 16, 212, 688, 40,
                new Font("Segoe UI", 9.5f), Theme.Text);
            panelHome.Controls.Add(lblInfo);

            Panel hint = Theme.MakeCard(14, 264, 688, 194);
            panelHome.Controls.Add(hint);

            hint.Controls.Add(Theme.MakeLabel("Nasıl kullanılır?", 18, 10, 300, 22,
                new Font("Segoe UI", 10f, FontStyle.Bold), Theme.Text));

            Label hintText = Theme.MakeLabel(
                "1.  \"Korumayı Aç\" düğmesine basın.\r\n" +
                "2.  Discord'u, tarayıcıyı veya oyunu normal şekilde kullanın.\r\n" +
                "3.  İşiniz bitince \"Korumayı Kapat\"a basın; internet ayarları eski hâline döner.\r\n" +
                "\r\n" +
                "•  Discord'da sesli sohbet bu yöntemle çalışmaz (yazılı kanallar çalışır).\r\n" +
                "•  Sorun olursa \"Ayarları geri al\" düğmesine basın.",
                18, 38, 650, 146, new Font("Segoe UI", 9.5f), Theme.Muted);
            hint.Controls.Add(hintText);
        }

        private void BuildAdvancedSection()
        {
            Font labelFont = new Font("Segoe UI", 9.5f);

            panelAdvanced.Controls.Add(Theme.MakeLabel("Yöntem:", 16, 16, 90, 20, labelFont, Theme.Text));

            cmbMethod = new ComboBox();
            cmbMethod.DropDownStyle = ComboBoxStyle.DropDownList;
            cmbMethod.FlatStyle = FlatStyle.Flat;
            cmbMethod.Location = new Point(110, 13);
            cmbMethod.Size = new Size(280, 24);
            Theme.StyleInput(cmbMethod);
            cmbMethod.Items.Add("Otomatik (önerilen)");
            cmbMethod.Items.Add("SNI ortası (alternatif)");
            cmbMethod.Items.Add("Sabit konum (alternatif)");
            cmbMethod.Items.Add("Kapalı");
            panelAdvanced.Controls.Add(cmbMethod);

            panelAdvanced.Controls.Add(Theme.MakeLabel("Yerel port:", 16, 52, 90, 20, labelFont, Theme.Text));
            numPort = MakeNumeric(110, 49, 80, 1024, 65535);
            panelAdvanced.Controls.Add(numPort);

            panelAdvanced.Controls.Add(Theme.MakeLabel("Gecikme (ms):", 212, 52, 95, 20, labelFont, Theme.Text));
            numDelay = MakeNumeric(310, 49, 60, 0, 500);
            numDelay.Increment = 5;
            panelAdvanced.Controls.Add(numDelay);

            panelAdvanced.Controls.Add(Theme.MakeLabel("Parça:", 394, 52, 50, 20, labelFont, Theme.Text));
            numFragments = MakeNumeric(450, 49, 55, 1, 16);
            panelAdvanced.Controls.Add(numFragments);

            panelAdvanced.Controls.Add(Theme.MakeLabel("Sabit konum (bayt):", 524, 52, 120, 20, labelFont, Theme.Text));
            numSplit = MakeNumeric(642, 49, 55, 1, 4000);
            panelAdvanced.Controls.Add(numSplit);

            panelAdvanced.Controls.Add(Theme.MakeLabel(
                "Bu ayarları yalnızca gerektiğinde değiştirin. Varsayılan değerler önerilir\r\n" +
                "(\"Otomatik\" = ClientHello iki TLS kaydına bölünür; Discord dahil her yerde çalışır).",
                16, 86, 690, 40, new Font("Segoe UI", 9f), Theme.Muted));

            chkVerbose = new CheckBox();
            chkVerbose.Text = "Ayrıntılı günlük kaydı (sorun giderme için)";
            chkVerbose.Location = new Point(16, 132);
            chkVerbose.Size = new Size(420, 22);
            chkVerbose.ForeColor = Theme.Text;
            chkVerbose.BackColor = Color.Transparent;
            panelAdvanced.Controls.Add(chkVerbose);

            Button btnOpenLog = Theme.MakeButton("Günlük dosyasını aç", 16, 162, 180, 30, false);
            btnOpenLog.Click += delegate
            {
                try { Process.Start("notepad.exe", Log.LogFilePath); }
                catch (Exception ex) { Log.Warn("Günlük açılamadı: {0}", ex.Message); }
            };
            panelAdvanced.Controls.Add(btnOpenLog);

            lblStats = Theme.MakeLabel("", 206, 166, 482, 40,
                new Font("Segoe UI", 8.5f), Theme.Muted);
            panelAdvanced.Controls.Add(lblStats);

            txtLog = new TextBox();
            txtLog.Multiline = true;
            txtLog.ReadOnly = true;
            txtLog.ScrollBars = ScrollBars.Vertical;
            txtLog.WordWrap = false;
            txtLog.BorderStyle = BorderStyle.FixedSingle;
            txtLog.Font = new Font("Consolas", 8.5f);
            txtLog.BackColor = Theme.Input;
            txtLog.ForeColor = Color.FromArgb(201, 209, 217);
            txtLog.Location = new Point(16, 206);
            txtLog.Size = new Size(686, 254);
            panelAdvanced.Controls.Add(txtLog);
        }

        private NumericUpDown MakeNumeric(int x, int y, int w, int min, int max)
        {
            NumericUpDown number = new NumericUpDown();
            number.Location = new Point(x, y);
            number.Size = new Size(w, 24);
            number.Minimum = min;
            number.Maximum = max;
            number.BorderStyle = BorderStyle.FixedSingle;
            Theme.StyleInput(number);
            return number;
        }

        // ------------------------------------------------------------------ ayarlar

        private void LoadConfigIntoUi()
        {
            numPort.Value = _cfg.Port;
            numDelay.Value = _cfg.FragmentDelayMs;
            numFragments.Value = _cfg.Fragments;
            numSplit.Value = _cfg.SplitPosition;
            chkVerbose.Checked = _cfg.Verbose;
            Log.Verbose = _cfg.Verbose;

            int index = 0;
            switch (_cfg.Mode)
            {
                case "record": index = 0; break;
                case "sni":
                case "sni-end":
                    index = 0;      // eski "sni" ayarı "Otomatik"e taşınır (Discord uyumu)
                    break;
                case "fixed": index = 2; break;
                default: index = 3; break;
            }
            cmbMethod.SelectedIndex = index;
        }

        private void ReadUiIntoConfig()
        {
            switch (cmbMethod.SelectedIndex)
            {
                case 1: _cfg.Mode = "sni"; break;
                case 2: _cfg.Mode = "fixed"; break;
                case 3: _cfg.Mode = "off"; break;
                default: _cfg.Mode = "record"; break;
            }

            _cfg.Port = (int)numPort.Value;
            _cfg.FragmentDelayMs = (int)numDelay.Value;
            _cfg.Fragments = (int)numFragments.Value;
            _cfg.SplitPosition = (int)numSplit.Value;
            _cfg.Verbose = chkVerbose.Checked;

            _cfg.GeneralMode = true;             // önce genel mod denenir
            _cfg.ApplySystemProxy = true;        // yönetici yoksa sistem proxy'sine düşer
            _cfg.EnableHttpProxy = true;
            _cfg.EnableSocks5 = true;
            _cfg.GeneralIncludeHttp = true;      // port 80 de tünellenir (Steam/CDN, CRL/OCSP)
            _cfg.ApplyWinHttpProxy = false;
            _cfg.ApplyDohDns = false;

            Log.Verbose = _cfg.Verbose;
            _cfg.Normalize();
        }

        // ------------------------------------------------------------------ durum

        private void UpdateStatus()
        {
            bool running = IsRunning;
            bool general = IsGeneralRunning;

            if (_busy)
            {
                lblState.Text = "Başlatılıyor...";
                lblState.ForeColor = Theme.Accent;
                btnToggle.Text = "...";
                btnToggle.Enabled = false;
                return;
            }

            if (general)
            {
                lblState.Text = "Koruma açık";
                lblState.ForeColor = Theme.Good;
                lblDetail.Text = "Tüm uygulamalar korunuyor: Discord, oyunlar, tarayıcılar.\r\n" +
                                 "İnternet bu pencere açık olduğu sürece korunur.";
                lblInfo.ForeColor = Theme.Muted;
                lblInfo.Text = "Discord açıktıysa otomatik yeniden başlatıldı. " +
                               "\"Korumayı Kapat\"a basınca internet ayarları eski hâline döner.";
                SetToggle(btnToggle, "Korumayı Kapat", Theme.Danger);
            }
            else if (running)
            {
                lblState.Text = "Koruma açık (sınırlı)";
                lblState.ForeColor = Theme.Warn;
                lblDetail.Text = "Yönetici izni olmadığı için yalnızca sistem proxy'sini kullanan\r\n" +
                                 "uygulamalar (tarayıcılar, Steam) korunuyor.";
                lblInfo.ForeColor = Theme.Warn;
                lblInfo.Text = "Discord ve oyunlar için: \"Yönetici olarak yeniden başlat\" düğmesine basın.";
                SetToggle(btnToggle, "Korumayı Kapat", Theme.Danger);
            }
            else
            {
                lblState.Text = "Koruma kapalı";
                lblState.ForeColor = Theme.Text;
                lblDetail.Text = "İnternet engellerini aşmak için korumayı açın.";
                lblInfo.Text = "";
                SetToggle(btnToggle, "Korumayı Aç", Theme.Accent);
            }

            btnToggle.Enabled = !_busy;
            btnTest.Enabled = running && !_busy;
            btnRestore.Enabled = !_busy;

            lblAdmin.Text = Admin.IsElevated
                ? "Yönetici yetkisi: VAR — tüm uygulamalar korunabilir."
                : "Yönetici yetkisi: YOK — tüm uygulamalar için \"Yönetici olarak yeniden başlat\"ı kullanın.";
            btnElevate.Enabled = !Admin.IsElevated && !_busy;
        }

        private static void SetToggle(Button button, string text, Color backColor)
        {
            button.Text = text;
            button.BackColor = backColor;
            button.FlatAppearance.MouseOverBackColor = ControlPaint.Dark(backColor, 0.08f);
            button.FlatAppearance.MouseDownBackColor = ControlPaint.Dark(backColor, 0.15f);
            button.ForeColor = Color.White;
        }

        // ------------------------------------------------------------------ eylemler

        private void OnToggle(object sender, EventArgs e)
        {
            if (_busy) return;

            if (IsRunning)
            {
                _busy = true;
                Cursor = Cursors.WaitCursor;
                UpdateStatus();

                // DNS/proxy geri yükleme netsh/PowerShell çalıştırır: arayüzü dondurmasın
                Thread stopper = new Thread(delegate()
                {
                    try
                    {
                        StopProtection();
                        Log.Info("Koruma kapatıldı.");
                    }
                    catch (Exception ex) { Log.Warn("Kapatma hatası: {0}", ex.Message); }
                    finally
                    {
                        try
                        {
                            BeginInvoke(new Action(delegate
                            {
                                _busy = false;
                                Cursor = Cursors.Default;
                                UpdateStatus();
                            }));
                        }
                        catch { }
                    }
                });
                stopper.IsBackground = true;
                stopper.Start();
                return;
            }

            ReadUiIntoConfig();
            if (_preferredPort > 0) _cfg.Port = _preferredPort;   // tercihi kaydet, çalışma portunu değil
            _cfg.Save();

            _busy = true;
            Cursor = Cursors.WaitCursor;
            UpdateStatus();

            Thread worker = new Thread(delegate()
            {
                try { StartProtection(); }
                catch (Exception ex)
                {
                    Log.Error("Başlatılamadı: {0}", ex.Message);
                    try
                    {
                        BeginInvoke(new Action(delegate
                        {
                            lblInfo.ForeColor = Theme.Danger;
                            lblInfo.Text = "Koruma başlatılamadı: " + ex.Message;
                            MessageBox.Show(this, ex.Message, "Koruma başlatılamadı",
                                MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        }));
                    }
                    catch { }
                }
                finally
                {
                    try
                    {
                        BeginInvoke(new Action(delegate
                        {
                            _busy = false;
                            Cursor = Cursors.Default;
                            UpdateStatus();
                        }));
                    }
                    catch { }
                }
            });
            worker.IsBackground = true;
            worker.Start();
        }

        private void StartProtection()
        {
            lock (_stopLock)
            {
                if (_closing) return;
                Guard.EnsureRunning();      // süreç zorla kapatılırsa ayarları geri alır
                StartProtectionCore();
            }
        }

        private void StartProtectionCore()
        {
            Stopwatch phase = Stopwatch.StartNew();

            // Portları tutan CANLI eski süreçleri kapat. (Orphan soketler öldürülemez;
            //  o durumda genel mod otomatik olarak ::1 (IPv6 loopback) üzerinden çalışır.)
            string guardMessage;
            if (!PortGuard.TryPrepare(new int[] { 53, 80, 443, _cfg.GeneralSpeedPort, _cfg.Port }, out guardMessage))
                Log.Warn("Port bilgisi: {0}", guardMessage.Replace("\r\n", " "));
            Log.Debug("Süre: port hazırlığı {0} ms", phase.ElapsedMilliseconds);

            // Proxy yedek yolu için boş port seç (8899 orphan kalmış olabilir).
            // Tercih edilen port ayrıca saklanır ki config'e kaydırılmış port yazılmasın.
            _preferredPort = _cfg.Port;
            _cfg.Port = PortUtil.PickFreeTcpPort(_preferredPort);

            if (_cfg.GeneralMode)
            {
                GeneralMode general = null;
                try
                {
                    general = new GeneralMode(_cfg);
                    general.Start();
                    _general = general;

                    // Discord gibi uygulamalar için yerel proxy'yi de ayakta tut
                    try
                    {
                        _proxy = new ProxyServer(_cfg);
                        _proxy.Start();
                    }
                    catch (Exception proxyEx)
                    {
                        Log.Debug("Yerel proxy açılamadı: {0}", proxyEx.Message);
                        _proxy = null;
                    }

                    Log.Info("Koruma açıldı: tüm uygulamalar korunuyor. ({0} ms)", phase.ElapsedMilliseconds);
                    ApplySystemProxyForGeneral();
                    PrepareDiscord();
                    Log.Info("Koruma başlatma toplam {0} ms.", phase.ElapsedMilliseconds);
                    return;
                }
                catch (Exception ex)
                {
                    Log.Warn("Genel mod açılamadı, proxy moduna geçiliyor: {0}", ex.Message);
                    try { if (general != null) general.Stop(); } catch { }

                    // GÜVENCE: DNS loopback'te kaldıysa interneti kurtar
                    try
                    {
                        if (DnsSetup.PointingToLoopback())
                        {
                            Log.Warn("DNS loopback'te kaldı; DHCP'ye sıfırlanıyor.");
                            DnsSetup.ResetLoopbackDns();
                        }
                    }
                    catch { }

                    _general = null;
                }
            }

            ProxyServer proxy = new ProxyServer(_cfg);
            proxy.Start();
            _proxy = proxy;

            string server = "127.0.0.1:" + _cfg.Port;
            for (int attempt = 0; attempt < 4; attempt++)
            {
                try
                {
                    SystemProxy.Apply(server, "<local>;localhost;127.*;10.*;172.16.*;192.168.*");
                }
                catch (Exception ex)
                {
                    Log.Error("Sistem proxy'si ayarlanamadı: {0}", ex.Message);
                }

                if (SystemProxy.IsApplied(_cfg.Port)) { _proxyApplied = true; break; }
                Thread.Sleep(600);
            }

            Log.Info("Koruma açıldı (sınırlı): proxy {0}", server);
            PrepareDiscord();
        }

        /// <summary>
        /// Genel modda da sistem proxy'sini açar. Böylece DNS yönlendirmesini atlayan
        /// IP tabanlı bağlantılar (Speedtest sunucuları :8080, oyun/mağaza uçları) da
        /// proxy üzerinden gider. Proxy yalnızca 127.0.0.1'de dinler.
        /// </summary>
        private void ApplySystemProxyForGeneral()
        {
            if (_proxy == null) return;

            // Genel modda sistem proxy'si ZORUNLUDUR: DNS yönlendirmesini atlayan
            // IP adresi/özel port bağlantıları (Speedtest, oyun uçları) ancak böyle korunur.
            if (!_cfg.ApplySystemProxy)
                Log.Info("Genel mod: sistem proxy'si (IP tabanlı bağlantılar için) otomatik açılıyor.");

            // Yarış durumu: eski örnek kapanırken proxy'yi geri alabilir → doğrula ve tekrar dene
            string server = "127.0.0.1:" + _cfg.Port;
            for (int attempt = 0; attempt < 4; attempt++)
            {
                try
                {
                    SystemProxy.Apply(server, "<local>;localhost;127.*;10.*;172.16.*;192.168.*");
                }
                catch (Exception ex)
                {
                    Log.Debug("Sistem proxy'si açılamadı: {0}", ex.Message);
                }

                if (SystemProxy.IsApplied(_cfg.Port))
                {
                    _proxyApplied = true;
                    if (attempt == 0)
                        Log.Info("Sistem proxy'si de açıldı (IP tabanlı bağlantılar için): {0}", server);
                    else
                        Log.Info("Sistem proxy'si {0}. denemede doğrulandı: {1}", attempt + 1, server);
                    return;
                }

                Thread.Sleep(600);
            }

            Log.Warn("Sistem proxy'si doğrulanamadı ({0}); IP tabanlı bağlantılar korunmuyor olabilir.", server);
        }

        /// <summary>
        /// Discord açıksa kapatıp proxy üzerinden yeniden başlatır. Discord kendi
        /// DNS/IP önbelleğini tuttuğu için aksi hâlde eski (engelli) IP'ye bağlı kalır.
        /// </summary>
        private void PrepareDiscord()
        {
            // Discord'u kapatıp açmak ~3 sn sürer; koruma durumunu bekletmesin diye arka planda yap
            string proxyUrl = "http://127.0.0.1:" + _cfg.Port;
            Thread worker = new Thread(delegate ()
            {
                try
                {
                    bool relaunched;
                    string message = DiscordLauncher.RelaunchIfRunning(proxyUrl, out relaunched);

                    if (relaunched) Log.Info("Discord proxy üzerinden yeniden başlatıldı.");
                    else Log.Info(message);
                }
                catch (Exception ex)
                {
                    Log.Debug("Discord yeniden başlatılamadı: {0}", ex.Message);
                }
            });
            worker.IsBackground = true;
            worker.Start();
        }

        // Açma, kapama, bakım ve sağlık kontrolü bu kilitle sıraya girer.
        private readonly object _stopLock = new object();
        private volatile bool _closing;

        private void StopProtection()
        {
            // Arka plan durdurması ile pencere kapanışı aynı anda çalışabilir
            lock (_stopLock) StopProtectionCore();
        }

        private void StopProtectionCore()
        {
            Stopwatch stopping = Stopwatch.StartNew();
            if (_general != null)
            {
                try { _general.Stop(); }
                catch (Exception ex) { Log.Warn("Genel mod kapatılamadı: {0}", ex.Message); }
                _general = null;
            }

            if (_proxy != null)
            {
                try { _proxy.Stop(); } catch { }
                _proxy = null;
            }

            if (_proxyApplied)
            {
                try { SystemProxy.Restore(); } catch { }
                _proxyApplied = false;
            }

            if (_winhttpApplied)
            {
                SystemProxy.ResetWinHttp();
                _winhttpApplied = false;
            }

            Log.Info("Koruma kapatma toplam {0} ms.", stopping.ElapsedMilliseconds);
        }

        private void OnTest(object sender, EventArgs e)
        {
            if (!IsRunning) return;

            bool general = IsGeneralRunning;
            int port = _cfg.Port;

            btnTest.Enabled = false;
            lblInfo.ForeColor = Theme.Muted;
            lblInfo.Text = "Bağlantı test ediliyor, lütfen bekleyin...";

            Thread worker = new Thread(delegate()
            {
                string message;
                Color color;

                try
                {
                    if (general)
                    {
                        string google = SelfTest.CheckWithCurl("www.google.com", 0);
                        string discord = SelfTest.CheckWithCurl("discord.com", 0);
                        bool okGoogle = google.StartsWith("BAŞARILI");
                        bool okDiscord = discord.StartsWith("BAŞARILI");

                        message = string.Format("Google: {0}     Discord: {1}",
                            okGoogle ? "çalışıyor ✔" : "başarısız ✘",
                            okDiscord ? "çalışıyor ✔" : "başarısız ✘");

                        color = okGoogle && okDiscord ? Theme.Good
                                : (okGoogle ? Theme.Warn : Theme.Danger);

                        Log.Info("Test sonucu: {0} | {1}", google, discord);
                    }
                    else
                    {
                        string result = SelfTest.CheckWithCurl("www.google.com", port);
                        bool ok = result.StartsWith("BAŞARILI");
                        message = "Bağlantı: " + (ok ? "çalışıyor ✔" : "başarısız ✘");
                        color = ok ? Theme.Good : Theme.Danger;
                        Log.Info("Test sonucu: {0}", result);
                    }
                }
                catch (Exception ex)
                {
                    message = "Test yapılamadı: " + ex.Message;
                    color = Theme.Danger;
                }

                try
                {
                    BeginInvoke(new Action(delegate
                    {
                        lblInfo.Text = message;
                        lblInfo.ForeColor = color;
                        btnTest.Enabled = IsRunning;
                    }));
                }
                catch { }
            });
            worker.IsBackground = true;
            worker.Start();
        }

        private void OnRestore(object sender, EventArgs e)
        {
            _busy = true;
            Cursor = Cursors.WaitCursor;
            UpdateStatus();

            try
            {
                StopProtection();
                SystemProxy.Restore();

                if (Admin.IsElevated)
                {
                    SystemProxy.ResetWinHttp();
                    DnsSetup.Restore();
                }

                DnsSetup.FlushDns();

                lblInfo.ForeColor = Theme.Good;
                lblInfo.Text = Admin.IsElevated
                    ? "İnternet ayarları eski hâline döndürüldü."
                    : "Proxy ayarları geri alındı. DNS ayarları için yönetici olarak yeniden başlatın.";

                Log.Info("Ayarlar geri alındı.");
            }
            catch (Exception ex)
            {
                lblInfo.ForeColor = Theme.Danger;
                lblInfo.Text = "Geri alma sırasında hata: " + ex.Message;
                Log.Error("Geri alma hatası: {0}", ex.Message);
            }
            finally
            {
                _busy = false;
                Cursor = Cursors.Default;
                UpdateStatus();
            }
        }

        private void OnElevate(object sender, EventArgs e)
        {
            if (Admin.IsElevated) return;

            _busy = true;
            UpdateStatus();
            try { StopProtection(); } catch { }

            if (Admin.RelaunchElevated(string.Empty))
                Application.Exit();
            else
            {
                _busy = false;
                UpdateStatus();
            }
        }

        // ------------------------------------------------------------------ günlük/istatistik

        // Günlük satırları kuyrukta biriktirilip arayüze TOPLU yazılır. Eskiden her satır ayrı
        // BeginInvoke + "txtLog.Lines" (tüm metni baştan böler) yapıyordu; ayrıntılı günlükte
        // saniyede yüzlerce satır arayüzü donduruyordu.
        private readonly System.Collections.Generic.Queue<string> _pendingLog =
            new System.Collections.Generic.Queue<string>();
        private bool _logFlushQueued;
        private int _logLineCount;

        private void OnLogMessage(string line)
        {
            if (IsDisposed || txtLog == null) return;

            bool schedule;
            lock (_pendingLog)
            {
                _pendingLog.Enqueue(line);
                while (_pendingLog.Count > 600) _pendingLog.Dequeue();
                schedule = !_logFlushQueued;
                _logFlushQueued = true;
            }
            if (!schedule) return;

            try { BeginInvoke(new Action(FlushLog)); }
            catch { lock (_pendingLog) _logFlushQueued = false; }   // pencere kapanıyor
        }

        private void FlushLog()
        {
            string[] lines;
            lock (_pendingLog)
            {
                lines = _pendingLog.ToArray();
                _pendingLog.Clear();
                _logFlushQueued = false;
            }
            if (lines.Length == 0 || IsDisposed || txtLog == null) return;

            try
            {
                txtLog.AppendText(string.Join(Environment.NewLine, lines) + Environment.NewLine);
                _logLineCount += lines.Length;

                if (_logLineCount > 1000)
                {
                    string[] all = txtLog.Lines;
                    int keep = Math.Min(600, all.Length);
                    string[] tail = new string[keep];
                    Array.Copy(all, all.Length - keep, tail, 0, keep);
                    txtLog.Lines = tail;
                    _logLineCount = keep;
                    txtLog.SelectionStart = txtLog.TextLength;
                    txtLog.ScrollToCaret();
                }
            }
            catch
            {
                // Pencere kapanırken günlük yazımı başarısız olabilir.
            }
        }

        // ------------------------------------------------------------ sağlık kontrolü

        private DateTime _lastWatchdog = DateTime.MinValue;
        private int _watchdogDnsFails;

        /// <summary>
        /// 20 saniyede bir çalışır: yerel DNS yanıt veriyor mu, sistem DNS'i hâlâ bizde mi?
        /// Bozulma varsa otomatik onarır (internet kesilmesini önler).
        /// </summary>
        private void RunWatchdog()
        {
            if (_busy) return;
            if ((DateTime.UtcNow - _lastWatchdog).TotalSeconds < 20) return;
            if (!Monitor.TryEnter(_stopLock)) return;      // açma/kapama/bakım sürüyor
            _lastWatchdog = DateTime.UtcNow;

            try
            {
                bool pointing = false;
                try { pointing = DnsSetup.PointingToLoopback(); } catch { }

                // --- Proxy sağlığı: sistem proxy'si bize ayarlı ama proxy çalışmıyorsa geri al
                try
                {
                    if (_proxyApplied && _proxy == null)
                    {
                        Log.Warn("Sağlık kontrolü: sistem proxy'si ayarlı ama yerel proxy yok; geri alınıyor.");
                        try { SystemProxy.Restore(); } catch { }
                        _proxyApplied = false;
                    }
                }
                catch { }

                // --- Ters durum: genel mod koruması açık ama sistem proxy'si kapanmışsa geri aç
                try
                {
                    if (_general != null && _proxy != null && _cfg.ApplySystemProxy &&
                        !SystemProxy.IsApplied(_cfg.Port))
                    {
                        Log.Warn("Sağlık kontrolü: sistem proxy'si kapanmış; yeniden açılıyor.");
                        ApplySystemProxyForGeneral();
                    }
                }
                catch { }

                if (_general == null || _general.Dns == null)
                {
                    _watchdogDnsFails = 0;
                    if (pointing)
                    {
                        // Genel mod kapalı ama DNS hâlâ bize ayarlı → internet kesilmesin
                        Log.Warn("Sağlık kontrolü: sistem DNS'i bize ayarlı ama yerel DNS yok; geri alınıyor.");
                        try { DnsSetup.Restore(); } catch { }
                    }
                    return;
                }

                if (_general.Dns.SelfTest())
                {
                    _watchdogDnsFails = 0;
                    return;
                }

                _watchdogDnsFails++;
                Log.Warn("Sağlık kontrolü: yerel DNS yanıt vermiyor ({0}/2)", _watchdogDnsFails);

                if (_watchdogDnsFails >= 2)
                {
                    _watchdogDnsFails = 0;
                    Log.Warn("Yerel DNS yeniden başlatılıyor...");
                    try
                    {
                        _general.Dns.Stop();
                        System.Threading.Thread.Sleep(300);
                        _general.Dns.Start();
                        Log.Info("Yerel DNS yeniden başlatıldı.");
                    }
                    catch (Exception ex)
                    {
                        Log.Error("DNS yeniden başlatılamadı ({0}); ayarlar geri alınıyor.", ex.Message);
                        try { DnsSetup.Restore(); } catch { }
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Debug("Sağlık kontrolü hatası: {0}", ex.Message);
            }
            finally { Monitor.Exit(_stopLock); }
        }

        private void UpdateStats()
        {
            RunWatchdog();
            if (lblStats == null) return;

            if (IsGeneralRunning)
            {
                lblStats.Text = _general.DescribeStats();
                return;
            }

            if (_proxy != null)
            {
                lblStats.Text = string.Format("Bağlantı: {0}   Parçalanan: {1}",
                    _proxy.TotalConnections, _proxy.FragmentedPayloads);
                return;
            }

            lblStats.Text = "";
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            base.OnFormClosing(e);

            // Koruma AÇILIRKEN kapatılırsa StopProtection kilitte bekler, sonra tam geri alır.
            // (Eskiden hiçbir şey yapmadan çıkıyor, DNS 127.0.0.1'de kalıyordu.)
            _closing = true;
            try { _timer.Stop(); } catch { }
            try { StopProtection(); } catch { }

            // Son güvence: önceki oturumdan kalan ayar varsa onu da geri al
            try { SystemProxy.ClearDeadLoopback(); } catch { }
            try { DnsSetup.HealStaleDns(); } catch { }

            Log.Message -= OnLogMessage;
        }
    }
}
