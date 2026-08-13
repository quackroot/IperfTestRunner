// IperfTestRunner - criado por Rafael Diego
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Net.NetworkInformation;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using System.Windows.Forms.DataVisualization.Charting;

[assembly: AssemblyTitle("IperfTestRunner")]
[assembly: AssemblyProduct("IperfTestRunner")]
[assembly: AssemblyCompany("Rafael Diego")]
[assembly: AssemblyCopyright("Criado por Rafael Diego")]
[assembly: AssemblyDescription("Cliente iperf3 grafico para testes de circuito")]
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: AssemblyFileVersion("1.0.0.0")]

namespace IperfTestRunner
{
    class IperfDataPoint
    {
        public double StartSec;
        public double EndSec;
        public double ThroughputMbps;
        public int Retransmits = -1;
        public double JitterMs = -1;
        public int Lost = -1;
        public int Total = -1;
        public double LossPercent = -1;
        public bool IsSummary;
        public string SummarySide; // "sender", "receiver" ou null
    }

    static class IperfLineParser
    {
        // O grupo opcional [TX-C]/[RX-C] so aparece em testes --bidir (formato "[  4][TX-C]  0.00-...").
        private static readonly Regex Prefix = new Regex(
            @"^\[\s*(?:\d+|SUM)\](?:\[(TX-C|RX-C)\])?\s+([\d.]+)-([\d.]+)\s+sec\s+([\d.]+)\s+(\w+)\s+([\d.]+)\s+(\w+)/sec(.*)$");

        private static readonly Regex TcpInterval = new Regex(@"^\s+(\d+)\s+([\d.]+)\s+(\w+)\s*$");
        private static readonly Regex TcpSummary = new Regex(@"^\s+(\d+)\s*(sender|receiver)?\s*$");
        private static readonly Regex UdpSummary = new Regex(@"^\s+([\d.]+)\s+ms\s+(\d+)/(\d+)\s+\(([\d.]+)%\)\s*(sender|receiver)?\s*$");
        private static readonly Regex UdpInterval = new Regex(@"^\s+(\d+)\s*(datagrams)?\s*$");

        public static IperfDataPoint TryParse(string line, bool isUdp)
        {
            if (line == null) return null;
            var m = Prefix.Match(line);
            if (!m.Success) return null;

            var dp = new IperfDataPoint();
            dp.StartSec = double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
            dp.EndSec = double.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
            double rate = double.Parse(m.Groups[6].Value, CultureInfo.InvariantCulture);
            dp.ThroughputMbps = ConvertToMbps(rate, m.Groups[7].Value);

            string rest = m.Groups[8].Value;

            if (isUdp)
            {
                var mUdpS = UdpSummary.Match(rest);
                var mUdpI = UdpInterval.Match(rest);
                if (mUdpS.Success)
                {
                    dp.JitterMs = double.Parse(mUdpS.Groups[1].Value, CultureInfo.InvariantCulture);
                    dp.Lost = int.Parse(mUdpS.Groups[2].Value, CultureInfo.InvariantCulture);
                    dp.Total = int.Parse(mUdpS.Groups[3].Value, CultureInfo.InvariantCulture);
                    dp.LossPercent = double.Parse(mUdpS.Groups[4].Value, CultureInfo.InvariantCulture);
                    dp.IsSummary = true;
                    dp.SummarySide = mUdpS.Groups[5].Success ? mUdpS.Groups[5].Value : null;
                }
                else if (mUdpI.Success)
                {
                    dp.Total = int.Parse(mUdpI.Groups[1].Value, CultureInfo.InvariantCulture);
                }
            }
            else
            {
                var mTcpI = TcpInterval.Match(rest);
                var mTcpS = TcpSummary.Match(rest);
                if (mTcpI.Success)
                {
                    dp.Retransmits = int.Parse(mTcpI.Groups[1].Value, CultureInfo.InvariantCulture);
                }
                else if (mTcpS.Success)
                {
                    dp.Retransmits = int.Parse(mTcpS.Groups[1].Value, CultureInfo.InvariantCulture);
                    dp.IsSummary = true;
                    dp.SummarySide = mTcpS.Groups[2].Success ? mTcpS.Groups[2].Value : null;
                }
            }

            return dp;
        }

        private static double ConvertToMbps(double value, string unit)
        {
            if (unit.StartsWith("G", StringComparison.OrdinalIgnoreCase)) return value * 1000.0;
            if (unit.StartsWith("K", StringComparison.OrdinalIgnoreCase)) return value / 1000.0;
            if (unit.StartsWith("M", StringComparison.OrdinalIgnoreCase)) return value;
            return value / 1000000.0;
        }
    }

    class MainForm : Form
    {
        // --- Paleta (mesma linha visual dos guias HTML) ---
        private static readonly Color ColorBg = Color.FromArgb(245, 246, 248);
        private static readonly Color ColorCard = Color.White;
        private static readonly Color ColorBorder = Color.FromArgb(223, 227, 232);
        private static readonly Color ColorAccent = Color.FromArgb(45, 108, 223);
        private static readonly Color ColorAccentDark = Color.FromArgb(28, 63, 143);
        private static readonly Color ColorOk = Color.FromArgb(31, 138, 76);
        private static readonly Color ColorWarn = Color.FromArgb(184, 134, 11);
        private static readonly Color ColorBad = Color.FromArgb(198, 40, 40);
        private static readonly Color ColorMuted = Color.FromArgb(91, 102, 114);
        private static readonly Color ColorText = Color.FromArgb(28, 33, 38);

        // --- Configuracao ---
        private TextBox txtTarget, txtTestName, txtBandwidth, txtWindow, txtMss, txtTos, txtBind;
        private TextBox txtMinThroughput, txtMaxJitter, txtMaxLoss, txtMaxRetrans;
        private TextBox txtTecnico, txtLocal;
        private ComboBox cmbProtocol;
        private NumericUpDown numDuration, numStreams, numInterval;
        private CheckBox chkReverse, chkBidir, chkAdvanced;
        private GroupBox grpAdvanced;
        private Panel configPanel, resultsPanel;
        private Button btnRun, btnCompareReports, btnSaveProfile;
        private ComboBox cmbProfile;
        private bool suppressProfileEvent;
        private bool noDataWarningShown;

        // --- Modo (cliente/servidor) ---
        private Button btnModeClient, btnModeServer;
        private Panel clientFormPanel, serverFormPanel, serverRunningPanel;
        private TextBox txtServerPort, txtServerBind, txtServerLog;
        private Button btnStartServer, btnStopServer, btnServerBack, btnServerFirewall;
        private DateTime serverStartTime;
        private Label lblServerStatus, lblServerConnections;
        private Process serverProc;
        private volatile bool serverRunning;
        private bool serverLogSaved;
        private int serverConnectionCount;
        private Chart serverChart;
        private Series serverSeries;
        private bool srvSawDivider;
        private int srvHeaderCount;

        // --- Resultados ---
        private Label lblStatus, lblSentValue, lblRecvValue, lblRetransValue, lblLatencyValue, lblElapsed;
        private ProgressBar progressBar;
        private Chart chart;
        private Series seriesThroughput, seriesLatency;
        private Panel verdictBanner;
        private Label verdictLabel;
        private Button btnSaveReport, btnCancel, btnNewConfig;
        private Label lblSaveStatus;

        // --- Estado do teste ---
        private Process iperfProc;
        private volatile bool testRunning;
        private Thread pingThread;
        private System.Windows.Forms.Timer elapsedTimer;
        private DateTime testStartTime;
        private int testDurationSec;
        private int configuredStreams;
        private bool isUdp;
        private bool sawDivider;
        private int headerCount;
        private List<IperfDataPoint> livePoints = new List<IperfDataPoint>();
        private IperfDataPoint senderSummary;
        private IperfDataPoint receiverSummary;
        private List<string> rawOutputLines = new List<string>();
        private readonly object dataLock = new object();
        private string iperf3Path;
        private string lastReportPath;

        public MainForm()
        {
            Text = "IperfTestRunner - Criado por Rafael Diego";
            Width = 1040;
            Height = 900;
            StartPosition = FormStartPosition.CenterScreen;
            Font = new Font("Segoe UI", 9);
            BackColor = ColorBg;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            iperf3Path = Path.Combine(baseDir, "iperf3.exe");

            BuildConfigPanel();
            BuildResultsPanel();
            BuildServerRunningPanel();

            Controls.Add(serverRunningPanel);
            Controls.Add(resultsPanel);
            Controls.Add(configPanel);
            resultsPanel.Visible = false;
            serverRunningPanel.Visible = false;

            FormClosing += delegate
            {
                if (serverRunning) StopServer();
                try { if (iperfProc != null && !iperfProc.HasExited) iperfProc.Kill(); } catch { }
            };
        }

        // =========================================================
        // PAINEL DE CONFIGURACAO
        // =========================================================

        private void BuildConfigPanel()
        {
            configPanel = new Panel { Dock = DockStyle.Fill };

            var modeBar = new Panel { Dock = DockStyle.Top, Height = 46, BackColor = ColorCard };
            btnModeClient = new Button { Text = "Modo Cliente", Left = 10, Top = 6, Width = 150, Height = 34, FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand };
            btnModeServer = new Button { Text = "Modo Servidor", Left = 165, Top = 6, Width = 150, Height = 34, FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand };
            btnModeClient.FlatAppearance.BorderSize = 0;
            btnModeServer.FlatAppearance.BorderSize = 0;
            btnModeClient.Click += delegate { SetMode(true); };
            btnModeServer.Click += delegate { SetMode(false); };
            modeBar.Controls.Add(btnModeClient);
            modeBar.Controls.Add(btnModeServer);

            var scroll = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                AutoScroll = true,
                Padding = new Padding(10),
                BackColor = ColorBg
            };
            scroll.Resize += delegate
            {
                int w = Math.Max(300, scroll.ClientSize.Width - 30);
                foreach (Control c in scroll.Controls) c.Width = w;
            };

            var grpProfile = new GroupBox { Text = "Perfil de teste", Width = 980, Height = 80, Padding = new Padding(10), BackColor = ColorCard };
            var lblProfile = new Label { Text = "Carregar perfil salvo", Left = 10, Top = 22, Width = 200, AutoSize = false };
            cmbProfile = new ComboBox { Left = 10, Top = 42, Width = 300, DropDownStyle = ComboBoxStyle.DropDownList };
            cmbProfile.SelectedIndexChanged += OnProfileSelected;
            btnSaveProfile = new Button { Text = "Salvar perfil atual...", Left = 330, Top = 41, Width = 180, Height = 26, FlatStyle = FlatStyle.Flat, BackColor = ColorCard, ForeColor = ColorText, Cursor = Cursors.Hand };
            btnSaveProfile.FlatAppearance.BorderColor = ColorBorder;
            btnSaveProfile.Click += OnSaveProfileClicked;
            grpProfile.Controls.Add(lblProfile);
            grpProfile.Controls.Add(cmbProfile);
            grpProfile.Controls.Add(btnSaveProfile);
            RefreshProfileList();

            var grpTest = new GroupBox { Text = "Teste", Width = 980, Height = 100, Padding = new Padding(10), BackColor = ColorCard };
            var l1 = new Label { Text = "Servidor (IP:Porta)*", Left = 10, Top = 22, Width = 200, AutoSize = false };
            txtTarget = new TextBox { Left = 10, Top = 42, Width = 300 };
            var hint1 = new Label { Text = "ex: 192.168.1.10:5201 (porta padrao 5201 se omitida)", Left = 10, Top = 68, Width = 350, AutoSize = false, ForeColor = SystemColors.GrayText, Font = new Font(Font, FontStyle.Italic) };
            var l2 = new Label { Text = "Nome do teste (opcional)", Left = 400, Top = 22, Width = 200, AutoSize = false };
            txtTestName = new TextBox { Left = 400, Top = 42, Width = 300 };
            grpTest.Controls.Add(l1); grpTest.Controls.Add(txtTarget); grpTest.Controls.Add(hint1);
            grpTest.Controls.Add(l2); grpTest.Controls.Add(txtTestName);

            var grpBasic = new GroupBox { Text = "Parametros basicos", Width = 980, Height = 210, Padding = new Padding(10), BackColor = ColorCard };
            var bl1 = new Label { Text = "Protocolo", Left = 10, Top = 22, Width = 120, AutoSize = false };
            cmbProtocol = new ComboBox { Left = 10, Top = 42, Width = 120, DropDownStyle = ComboBoxStyle.DropDownList };
            cmbProtocol.Items.Add("TCP"); cmbProtocol.Items.Add("UDP"); cmbProtocol.SelectedIndex = 0;

            var bl2 = new Label { Text = "Duracao (s)", Left = 150, Top = 22, Width = 120, AutoSize = false };
            numDuration = new NumericUpDown { Left = 150, Top = 42, Width = 120, Minimum = 1, Maximum = 3600, Value = 10 };

            var bl3 = new Label { Text = "Streams paralelos (1-128)", Left = 290, Top = 22, Width = 190, AutoSize = false };
            numStreams = new NumericUpDown { Left = 290, Top = 42, Width = 120, Minimum = 1, Maximum = 128, Value = 1 };

            var bl4 = new Label { Text = "Bandwidth alvo (ex: 100M, 1G)", Left = 500, Top = 22, Width = 220, AutoSize = false };
            txtBandwidth = new TextBox { Left = 500, Top = 42, Width = 150 };

            var bl5 = new Label { Text = "Intervalo de relatorio (s)", Left = 740, Top = 22, Width = 200, AutoSize = false };
            numInterval = new NumericUpDown { Left = 740, Top = 42, Width = 120, Minimum = 1, Maximum = 60, Value = 1 };

            chkReverse = new CheckBox { Text = "Reverse (-R)", Left = 10, Top = 80, Width = 150 };
            chkBidir = new CheckBox { Text = "Bidirecional (--bidir)", Left = 170, Top = 80, Width = 180 };
            chkAdvanced = new CheckBox { Text = "Modo Avancado (janela, MSS, ToS, bind)", Left = 10, Top = 110, Width = 400 };
            chkAdvanced.CheckedChanged += delegate { grpAdvanced.Visible = chkAdvanced.Checked; };

            var bl6 = new Label { Text = "Tecnico", Left = 10, Top = 140, Width = 100, AutoSize = false };
            txtTecnico = new TextBox { Left = 10, Top = 160, Width = 200 };
            var bl7 = new Label { Text = "Local", Left = 220, Top = 140, Width = 100, AutoSize = false };
            txtLocal = new TextBox { Left = 220, Top = 160, Width = 200 };

            grpBasic.Controls.Add(bl1); grpBasic.Controls.Add(cmbProtocol);
            grpBasic.Controls.Add(bl2); grpBasic.Controls.Add(numDuration);
            grpBasic.Controls.Add(bl3); grpBasic.Controls.Add(numStreams);
            grpBasic.Controls.Add(bl4); grpBasic.Controls.Add(txtBandwidth);
            grpBasic.Controls.Add(bl5); grpBasic.Controls.Add(numInterval);
            grpBasic.Controls.Add(chkReverse); grpBasic.Controls.Add(chkBidir); grpBasic.Controls.Add(chkAdvanced);
            grpBasic.Controls.Add(bl6); grpBasic.Controls.Add(txtTecnico);
            grpBasic.Controls.Add(bl7); grpBasic.Controls.Add(txtLocal);

            grpAdvanced = new GroupBox { Text = "Avancado", Width = 980, Height = 100, Padding = new Padding(10), Visible = false, BackColor = ColorCard };
            var al1 = new Label { Text = "Janela TCP -w (ex: 64K, 256K, 1M)", Left = 10, Top = 22, Width = 210, AutoSize = false };
            txtWindow = new TextBox { Left = 10, Top = 42, Width = 150 };
            var al2 = new Label { Text = "MSS (bytes)", Left = 230, Top = 22, Width = 120, AutoSize = false };
            txtMss = new TextBox { Left = 230, Top = 42, Width = 120 };
            var al3 = new Label { Text = "ToS (ex: 0xB8)", Left = 360, Top = 22, Width = 120, AutoSize = false };
            txtTos = new TextBox { Left = 360, Top = 42, Width = 120 };
            var al4 = new Label { Text = "Bind address (IP local)", Left = 490, Top = 22, Width = 180, AutoSize = false };
            txtBind = new TextBox { Left = 490, Top = 42, Width = 150 };
            grpAdvanced.Controls.Add(al1); grpAdvanced.Controls.Add(txtWindow);
            grpAdvanced.Controls.Add(al2); grpAdvanced.Controls.Add(txtMss);
            grpAdvanced.Controls.Add(al3); grpAdvanced.Controls.Add(txtTos);
            grpAdvanced.Controls.Add(al4); grpAdvanced.Controls.Add(txtBind);

            var grpCriteria = new GroupBox { Text = "Criterios de aprovacao (opcional)", Width = 980, Height = 90, Padding = new Padding(10), BackColor = ColorCard };
            var cl1 = new Label { Text = "Throughput min. (Gbps)", Left = 10, Top = 22, Width = 180, AutoSize = false };
            txtMinThroughput = new TextBox { Left = 10, Top = 42, Width = 120 };
            var cl2 = new Label { Text = "Jitter max. (ms)", Left = 200, Top = 22, Width = 160, AutoSize = false };
            txtMaxJitter = new TextBox { Left = 200, Top = 42, Width = 120 };
            var cl3 = new Label { Text = "Perda max. (%)", Left = 370, Top = 22, Width = 160, AutoSize = false };
            txtMaxLoss = new TextBox { Left = 370, Top = 42, Width = 120 };
            var cl4 = new Label { Text = "Retransm. max.", Left = 540, Top = 22, Width = 160, AutoSize = false };
            txtMaxRetrans = new TextBox { Left = 540, Top = 42, Width = 120 };
            grpCriteria.Controls.Add(cl1); grpCriteria.Controls.Add(txtMinThroughput);
            grpCriteria.Controls.Add(cl2); grpCriteria.Controls.Add(txtMaxJitter);
            grpCriteria.Controls.Add(cl3); grpCriteria.Controls.Add(txtMaxLoss);
            grpCriteria.Controls.Add(cl4); grpCriteria.Controls.Add(txtMaxRetrans);

            btnRun = new Button
            {
                Text = "Executar teste",
                Left = 10,
                Top = 0,
                Width = 220,
                Height = 38,
                Font = new Font(Font.FontFamily, 10, FontStyle.Bold),
                BackColor = ColorAccent,
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat,
                Cursor = Cursors.Hand
            };
            btnRun.FlatAppearance.BorderSize = 0;
            btnRun.FlatAppearance.MouseOverBackColor = ColorAccentDark;
            btnRun.Click += OnRunClicked;

            btnCompareReports = new Button
            {
                Text = "Comparar relatorios...",
                Left = 240,
                Top = 2,
                Width = 180,
                Height = 34,
                FlatStyle = FlatStyle.Flat,
                BackColor = ColorCard,
                ForeColor = ColorText,
                Cursor = Cursors.Hand
            };
            btnCompareReports.FlatAppearance.BorderColor = ColorBorder;
            btnCompareReports.Click += delegate { using (var f = new CompareReportsForm()) { f.ShowDialog(this); } };

            var runPanel = new Panel { Width = 980, Height = 48, BackColor = ColorBg };
            runPanel.Controls.Add(btnRun);
            runPanel.Controls.Add(btnCompareReports);

            scroll.Controls.Add(grpProfile);
            scroll.Controls.Add(grpTest);
            scroll.Controls.Add(grpBasic);
            scroll.Controls.Add(grpAdvanced);
            scroll.Controls.Add(grpCriteria);
            scroll.Controls.Add(runPanel);

            clientFormPanel = new Panel { Dock = DockStyle.Fill };
            clientFormPanel.Controls.Add(scroll);

            BuildServerFormPanel();

            configPanel.Controls.Add(serverFormPanel);
            configPanel.Controls.Add(clientFormPanel);
            configPanel.Controls.Add(modeBar);

            serverFormPanel.Visible = false;
            clientFormPanel.BringToFront();
            SetModeButtonStyles(true);
        }

        private void SetMode(bool toClient)
        {
            clientFormPanel.Visible = toClient;
            serverFormPanel.Visible = !toClient;
            if (toClient) clientFormPanel.BringToFront();
            else serverFormPanel.BringToFront();
            SetModeButtonStyles(toClient);
        }

        private void SetModeButtonStyles(bool clientActive)
        {
            btnModeClient.BackColor = clientActive ? ColorAccent : ColorBg;
            btnModeClient.ForeColor = clientActive ? Color.White : ColorMuted;
            btnModeServer.BackColor = clientActive ? ColorBg : ColorAccent;
            btnModeServer.ForeColor = clientActive ? ColorMuted : Color.White;
        }

        // =========================================================
        // PERFIS DE TESTE
        // =========================================================

        private string ProfilesDir()
        {
            return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Perfis");
        }

        private void RefreshProfileList()
        {
            suppressProfileEvent = true;
            cmbProfile.Items.Clear();
            cmbProfile.Items.Add("(nenhum)");
            string dir = ProfilesDir();
            if (Directory.Exists(dir))
            {
                var files = Directory.GetFiles(dir, "*.txt");
                Array.Sort(files);
                foreach (var f in files) cmbProfile.Items.Add(Path.GetFileNameWithoutExtension(f));
            }
            cmbProfile.SelectedIndex = 0;
            suppressProfileEvent = false;
        }

        private void OnSaveProfileClicked(object sender, EventArgs e)
        {
            using (var dlg = new SimpleInputDialog("Salvar perfil", "Nome do perfil (ex: Padrao 100M):", ""))
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                string name = dlg.Value;
                if (name.Length == 0) return;

                foreach (char c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');

                string dir = ProfilesDir();
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                string path = Path.Combine(dir, name + ".txt");

                var sb = new StringBuilder();
                sb.AppendLine("Protocolo=" + cmbProtocol.SelectedItem);
                sb.AppendLine("Duracao=" + numDuration.Value);
                sb.AppendLine("Streams=" + numStreams.Value);
                sb.AppendLine("Bandwidth=" + txtBandwidth.Text.Trim());
                sb.AppendLine("Intervalo=" + numInterval.Value);
                sb.AppendLine("Reverse=" + chkReverse.Checked);
                sb.AppendLine("Bidir=" + chkBidir.Checked);
                sb.AppendLine("Avancado=" + chkAdvanced.Checked);
                sb.AppendLine("Janela=" + txtWindow.Text.Trim());
                sb.AppendLine("Mss=" + txtMss.Text.Trim());
                sb.AppendLine("Tos=" + txtTos.Text.Trim());
                sb.AppendLine("Bind=" + txtBind.Text.Trim());
                sb.AppendLine("MinThroughput=" + txtMinThroughput.Text.Trim());
                sb.AppendLine("MaxJitter=" + txtMaxJitter.Text.Trim());
                sb.AppendLine("MaxLoss=" + txtMaxLoss.Text.Trim());
                sb.AppendLine("MaxRetrans=" + txtMaxRetrans.Text.Trim());

                File.WriteAllText(path, sb.ToString(), Encoding.UTF8);
                RefreshProfileList();

                int idx = cmbProfile.Items.IndexOf(name);
                if (idx >= 0) { suppressProfileEvent = true; cmbProfile.SelectedIndex = idx; suppressProfileEvent = false; }

                MessageBox.Show(this, "Perfil \"" + name + "\" salvo.", "Sucesso", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }

        private void OnProfileSelected(object sender, EventArgs e)
        {
            if (suppressProfileEvent) return;
            if (cmbProfile.SelectedIndex <= 0) return;

            string name = cmbProfile.SelectedItem.ToString();
            string path = Path.Combine(ProfilesDir(), name + ".txt");
            if (!File.Exists(path)) return;

            var values = new Dictionary<string, string>();
            foreach (var line in File.ReadAllLines(path))
            {
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                values[line.Substring(0, eq)] = line.Substring(eq + 1);
            }

            string v;
            if (values.TryGetValue("Protocolo", out v)) { int i = cmbProtocol.Items.IndexOf(v); if (i >= 0) cmbProtocol.SelectedIndex = i; }
            decimal d;
            if (values.TryGetValue("Duracao", out v) && decimal.TryParse(v, NumberStyles.Any, CultureInfo.InvariantCulture, out d)) numDuration.Value = Math.Max(numDuration.Minimum, Math.Min(numDuration.Maximum, d));
            if (values.TryGetValue("Streams", out v) && decimal.TryParse(v, NumberStyles.Any, CultureInfo.InvariantCulture, out d)) numStreams.Value = Math.Max(numStreams.Minimum, Math.Min(numStreams.Maximum, d));
            if (values.TryGetValue("Bandwidth", out v)) txtBandwidth.Text = v;
            if (values.TryGetValue("Intervalo", out v) && decimal.TryParse(v, NumberStyles.Any, CultureInfo.InvariantCulture, out d)) numInterval.Value = Math.Max(numInterval.Minimum, Math.Min(numInterval.Maximum, d));
            bool b;
            if (values.TryGetValue("Reverse", out v) && bool.TryParse(v, out b)) chkReverse.Checked = b;
            if (values.TryGetValue("Bidir", out v) && bool.TryParse(v, out b)) chkBidir.Checked = b;
            if (values.TryGetValue("Avancado", out v) && bool.TryParse(v, out b)) chkAdvanced.Checked = b;
            if (values.TryGetValue("Janela", out v)) txtWindow.Text = v;
            if (values.TryGetValue("Mss", out v)) txtMss.Text = v;
            if (values.TryGetValue("Tos", out v)) txtTos.Text = v;
            if (values.TryGetValue("Bind", out v)) txtBind.Text = v;
            if (values.TryGetValue("MinThroughput", out v)) txtMinThroughput.Text = v;
            if (values.TryGetValue("MaxJitter", out v)) txtMaxJitter.Text = v;
            if (values.TryGetValue("MaxLoss", out v)) txtMaxLoss.Text = v;
            if (values.TryGetValue("MaxRetrans", out v)) txtMaxRetrans.Text = v;
        }

        private void BuildServerFormPanel()
        {
            serverFormPanel = new Panel { Dock = DockStyle.Fill, BackColor = ColorBg, Padding = new Padding(10) };

            var grpServer = new GroupBox { Text = "Servidor iperf3", Left = 10, Top = 10, Width = 980, Height = 190, Padding = new Padding(10), BackColor = ColorCard };
            var l1 = new Label { Text = "Porta", Left = 10, Top = 22, Width = 120, AutoSize = false };
            txtServerPort = new TextBox { Left = 10, Top = 42, Width = 120, Text = "5201" };
            var l2 = new Label { Text = "Bind address (opcional - IP local)", Left = 150, Top = 22, Width = 250, AutoSize = false };
            txtServerBind = new TextBox { Left = 150, Top = 42, Width = 200 };
            var hint = new Label { Text = "O servidor fica escutando ate voce clicar em \"Parar servidor\". Aceita quantos testes de clientes chegarem.", Left = 10, Top = 74, Width = 900, AutoSize = false, ForeColor = ColorMuted, Font = new Font(Font, FontStyle.Italic) };

            var firewallHint = new Label
            {
                Text = "Se o outro notebook nao conseguir conectar, o Firewall do Windows pode estar bloqueando essa porta.",
                Left = 10,
                Top = 96,
                Width = 700,
                AutoSize = false,
                ForeColor = ColorWarn
            };
            btnServerFirewall = new Button
            {
                Text = "Liberar porta no Firewall",
                Left = 10,
                Top = 116,
                Width = 210,
                Height = 30,
                FlatStyle = FlatStyle.Flat,
                BackColor = ColorCard,
                ForeColor = ColorText,
                Cursor = Cursors.Hand
            };
            btnServerFirewall.FlatAppearance.BorderColor = ColorBorder;
            btnServerFirewall.Click += OnServerFirewallClicked;

            btnStartServer = new Button
            {
                Text = "Iniciar servidor",
                Left = 10,
                Top = 154,
                Width = 200,
                Height = 34,
                Font = new Font(Font.FontFamily, 10, FontStyle.Bold),
                BackColor = ColorOk,
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat,
                Cursor = Cursors.Hand
            };
            btnStartServer.FlatAppearance.BorderSize = 0;
            btnStartServer.Click += OnStartServerClicked;

            grpServer.Controls.Add(l1); grpServer.Controls.Add(txtServerPort);
            grpServer.Controls.Add(l2); grpServer.Controls.Add(txtServerBind);
            grpServer.Controls.Add(hint);
            grpServer.Controls.Add(firewallHint);
            grpServer.Controls.Add(btnServerFirewall);
            grpServer.Controls.Add(btnStartServer);

            serverFormPanel.Controls.Add(grpServer);
        }

        private void OnServerFirewallClicked(object sender, EventArgs e)
        {
            string port = txtServerPort.Text.Trim();
            if (port.Length == 0) port = "5201";

            var confirm = MessageBox.Show(this,
                "Isso vai criar regras no Firewall do Windows liberando a porta " + port + " (TCP e UDP) para conexoes de entrada.\n\nEssa alteracao precisa de permissao de administrador (uma janela de confirmacao do Windows vai aparecer). Deseja continuar?",
                "Confirmar liberacao de porta", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (confirm != DialogResult.Yes) return;

            string command =
                "if (-not (Get-NetFirewallRule -DisplayName 'IperfTestRunner-Server-" + port + "-TCP' -ErrorAction SilentlyContinue)) { New-NetFirewallRule -DisplayName 'IperfTestRunner-Server-" + port + "-TCP' -Direction Inbound -Protocol TCP -LocalPort " + port + " -Action Allow | Out-Null }\r\n" +
                "if (-not (Get-NetFirewallRule -DisplayName 'IperfTestRunner-Server-" + port + "-UDP' -ErrorAction SilentlyContinue)) { New-NetFirewallRule -DisplayName 'IperfTestRunner-Server-" + port + "-UDP' -Direction Inbound -Protocol UDP -LocalPort " + port + " -Action Allow | Out-Null }";

            string tempScript = Path.Combine(Path.GetTempPath(), "iperftestrunner_fw_" + Guid.NewGuid().ToString("N") + ".ps1");
            File.WriteAllText(tempScript, command, Encoding.UTF8);

            var psi = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"" + tempScript + "\"",
                UseShellExecute = true,
                Verb = "runas"
            };

            try
            {
                using (var proc = Process.Start(psi))
                {
                    proc.WaitForExit();
                    try { File.Delete(tempScript); } catch { }
                    if (proc.ExitCode == 0)
                        MessageBox.Show(this, "Porta " + port + " liberada no Firewall do Windows.", "Sucesso", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    else
                        MessageBox.Show(this, "O comando terminou com codigo " + proc.ExitCode + ". Verifique manualmente.", "Aviso", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
            catch (Win32Exception ex)
            {
                try { File.Delete(tempScript); } catch { }
                if (ex.NativeErrorCode == 1223)
                    MessageBox.Show(this, "Elevacao cancelada pelo usuario.", "Cancelado", MessageBoxButtons.OK, MessageBoxIcon.Information);
                else
                    MessageBox.Show(this, "Erro ao solicitar elevacao: " + ex.Message, "Erro", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        // =========================================================
        // PAINEL DE RESULTADOS
        // =========================================================

        private void BuildResultsPanel()
        {
            resultsPanel = new Panel { Dock = DockStyle.Fill, BackColor = ColorBg };
            resultsPanel.SuspendLayout();

            var topBar = new Panel { Dock = DockStyle.Top, Height = 48, BackColor = ColorBg };
            btnNewConfig = new Button
            {
                Text = "< Nova configuracao",
                Left = 10,
                Top = 8,
                Width = 160,
                Height = 32,
                FlatStyle = FlatStyle.Flat,
                BackColor = ColorCard,
                ForeColor = ColorText,
                Cursor = Cursors.Hand
            };
            btnNewConfig.FlatAppearance.BorderColor = ColorBorder;
            btnNewConfig.Click += delegate { resultsPanel.Visible = false; configPanel.Visible = true; };
            btnCancel = new Button
            {
                Text = "Cancelar teste",
                Left = 180,
                Top = 8,
                Width = 130,
                Height = 32,
                BackColor = ColorBad,
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat,
                Cursor = Cursors.Hand
            };
            btnCancel.FlatAppearance.BorderSize = 0;
            btnCancel.Click += OnCancelClicked;
            lblStatus = new Label { Left = 330, Top = 16, Width = 300, Font = new Font(Font, FontStyle.Bold), ForeColor = ColorText };
            topBar.Controls.Add(btnNewConfig);
            topBar.Controls.Add(btnCancel);
            topBar.Controls.Add(lblStatus);

            var cardsPanel = new Panel { Dock = DockStyle.Top, Height = 96, BackColor = ColorBg };
            lblSentValue = BuildCard(cardsPanel, 10, "THROUGHPUT ATUAL", ColorAccent);
            lblRecvValue = BuildCard(cardsPanel, 260, "RETRANSMISSOES / PERDA", ColorWarn);
            lblRetransValue = lblRecvValue;
            lblLatencyValue = BuildCard(cardsPanel, 510, "LATENCIA (RTT)", Color.MediumPurple);
            lblElapsed = BuildCard(cardsPanel, 760, "TEMPO", ColorMuted);

            progressBar = new ProgressBar { Dock = DockStyle.Top, Height = 6, Minimum = 0, Maximum = 100, Style = ProgressBarStyle.Continuous };

            chart = new Chart { Dock = DockStyle.Fill, BackColor = ColorBg };
            chart.AntiAliasing = AntiAliasingStyles.All;
            chart.TextAntiAliasingQuality = TextAntiAliasingQuality.High;

            var area = new ChartArea("main");
            area.BackColor = ColorCard;
            area.BorderColor = ColorBorder;
            area.BorderWidth = 1;

            area.AxisX.Title = "Segundos";
            area.AxisX.TitleFont = new Font(Font.FontFamily, 8.5f);
            area.AxisX.LabelStyle.Font = new Font(Font.FontFamily, 8);
            area.AxisX.LineColor = ColorBorder;
            area.AxisX.MajorGrid.LineColor = Color.FromArgb(238, 240, 243);
            area.AxisX.MajorTickMark.LineColor = ColorBorder;

            area.AxisY.Title = "Mbps";
            area.AxisY.TitleFont = new Font(Font.FontFamily, 8.5f);
            area.AxisY.LabelStyle.Font = new Font(Font.FontFamily, 8);
            area.AxisY.LineColor = ColorBorder;
            area.AxisY.MajorGrid.LineColor = Color.FromArgb(238, 240, 243);
            area.AxisY.MajorTickMark.LineColor = ColorBorder;

            area.AxisY2.Title = "RTT (ms)";
            area.AxisY2.TitleFont = new Font(Font.FontFamily, 8.5f);
            area.AxisY2.LabelStyle.Font = new Font(Font.FontFamily, 8);
            area.AxisY2.LineColor = ColorBorder;
            area.AxisY2.MajorGrid.Enabled = false;
            area.AxisY2.Enabled = AxisEnabled.True;

            chart.ChartAreas.Add(area);

            seriesThroughput = new Series("Throughput")
            {
                ChartType = SeriesChartType.SplineArea,
                XValueType = ChartValueType.Double,
                BorderWidth = 3,
                Color = Color.FromArgb(55, ColorAccent.R, ColorAccent.G, ColorAccent.B),
                BorderColor = ColorAccent,
                ChartArea = "main"
            };
            seriesThroughput["LineTension"] = "0.4";
            chart.Series.Add(seriesThroughput);

            seriesLatency = new Series("Latencia (RTT)")
            {
                ChartType = SeriesChartType.Spline,
                XValueType = ChartValueType.Double,
                BorderWidth = 2,
                Color = Color.MediumPurple,
                YAxisType = AxisType.Secondary,
                ChartArea = "main"
            };
            seriesLatency["LineTension"] = "0.4";
            chart.Series.Add(seriesLatency);

            var legend = new Legend("legend");
            legend.Font = new Font(Font.FontFamily, 8.5f);
            legend.BackColor = Color.Transparent;
            chart.Legends.Add(legend);

            verdictBanner = new Panel { Dock = DockStyle.Top, Height = 0 };
            verdictLabel = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, Font = new Font(Font.FontFamily, 12, FontStyle.Bold), ForeColor = Color.White };
            verdictBanner.Controls.Add(verdictLabel);

            var bottomBar = new Panel { Dock = DockStyle.Bottom, Height = 44, BackColor = ColorBg };
            btnSaveReport = new Button
            {
                Text = "Salvar relatorio...",
                Left = 10,
                Top = 6,
                Width = 160,
                Height = 30,
                FlatStyle = FlatStyle.Flat,
                BackColor = ColorCard,
                ForeColor = ColorText,
                Cursor = Cursors.Hand
            };
            btnSaveReport.FlatAppearance.BorderColor = ColorBorder;
            btnSaveReport.Click += OnSaveReportClicked;
            lblSaveStatus = new Label { Left = 180, Top = 13, Width = 700, ForeColor = ColorMuted };
            bottomBar.Controls.Add(btnSaveReport);
            bottomBar.Controls.Add(lblSaveStatus);

            resultsPanel.Controls.Add(bottomBar);
            resultsPanel.Controls.Add(verdictBanner);
            resultsPanel.Controls.Add(progressBar);
            resultsPanel.Controls.Add(cardsPanel);
            resultsPanel.Controls.Add(topBar);
            resultsPanel.Controls.Add(chart);

            resultsPanel.ResumeLayout(true);
        }

        private Label BuildCard(Panel parent, int left, string title, Color accent)
        {
            var box = new Panel { Left = left, Top = 6, Width = 240, Height = 84, BackColor = ColorCard };
            var stripe = new Panel { Dock = DockStyle.Left, Width = 4, BackColor = accent };
            var lblTitle = new Label { Text = title, Left = 16, Top = 12, Width = 210, ForeColor = ColorMuted, Font = new Font(Font.FontFamily, 8, FontStyle.Bold) };
            var lblValue = new Label { Text = "-", Left = 16, Top = 32, Width = 210, Height = 40, ForeColor = ColorText, Font = new Font(Font.FontFamily, 17, FontStyle.Bold) };
            box.Controls.Add(lblTitle);
            box.Controls.Add(lblValue);
            box.Controls.Add(stripe);
            parent.Controls.Add(box);
            return lblValue;
        }

        // =========================================================
        // MODO SERVIDOR
        // =========================================================

        private void BuildServerRunningPanel()
        {
            serverRunningPanel = new Panel { Dock = DockStyle.Fill, BackColor = ColorBg };
            serverRunningPanel.SuspendLayout();

            var topBar = new Panel { Dock = DockStyle.Top, Height = 48, BackColor = ColorBg };
            btnServerBack = new Button
            {
                Text = "< Voltar",
                Left = 10,
                Top = 8,
                Width = 110,
                Height = 32,
                FlatStyle = FlatStyle.Flat,
                BackColor = ColorCard,
                ForeColor = ColorText,
                Cursor = Cursors.Hand
            };
            btnServerBack.FlatAppearance.BorderColor = ColorBorder;
            btnServerBack.Click += delegate
            {
                if (serverRunning) StopServer();
                serverRunningPanel.Visible = false;
                configPanel.Visible = true;
            };
            btnStopServer = new Button
            {
                Text = "Parar servidor",
                Left = 130,
                Top = 8,
                Width = 140,
                Height = 32,
                BackColor = ColorBad,
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat,
                Cursor = Cursors.Hand
            };
            btnStopServer.FlatAppearance.BorderSize = 0;
            btnStopServer.Click += delegate { StopServer(); };
            lblServerStatus = new Label { Left = 290, Top = 16, Width = 300, Font = new Font(Font, FontStyle.Bold), ForeColor = ColorOk };
            lblServerConnections = new Label { Left = 600, Top = 16, Width = 350, ForeColor = ColorMuted };
            topBar.Controls.Add(btnServerBack);
            topBar.Controls.Add(btnStopServer);
            topBar.Controls.Add(lblServerStatus);
            topBar.Controls.Add(lblServerConnections);

            serverChart = new Chart { Dock = DockStyle.Top, Height = 220, BackColor = ColorBg };
            serverChart.AntiAliasing = AntiAliasingStyles.All;
            serverChart.TextAntiAliasingQuality = TextAntiAliasingQuality.High;

            var srvArea = new ChartArea("srv");
            srvArea.BackColor = ColorCard;
            srvArea.BorderColor = ColorBorder;
            srvArea.BorderWidth = 1;
            srvArea.AxisX.Title = "Segundos (teste atual)";
            srvArea.AxisX.TitleFont = new Font(Font.FontFamily, 8.5f);
            srvArea.AxisX.LabelStyle.Font = new Font(Font.FontFamily, 8);
            srvArea.AxisX.LineColor = ColorBorder;
            srvArea.AxisX.MajorGrid.LineColor = Color.FromArgb(238, 240, 243);
            srvArea.AxisY.Title = "Mbps";
            srvArea.AxisY.TitleFont = new Font(Font.FontFamily, 8.5f);
            srvArea.AxisY.LabelStyle.Font = new Font(Font.FontFamily, 8);
            srvArea.AxisY.LineColor = ColorBorder;
            srvArea.AxisY.MajorGrid.LineColor = Color.FromArgb(238, 240, 243);
            serverChart.ChartAreas.Add(srvArea);

            serverSeries = new Series("Throughput")
            {
                ChartType = SeriesChartType.SplineArea,
                XValueType = ChartValueType.Double,
                BorderWidth = 3,
                Color = Color.FromArgb(55, ColorAccent.R, ColorAccent.G, ColorAccent.B),
                BorderColor = ColorAccent,
                ChartArea = "srv"
            };
            serverSeries["LineTension"] = "0.4";
            serverChart.Series.Add(serverSeries);

            txtServerLog = new TextBox
            {
                Dock = DockStyle.Fill,
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                Font = new Font("Consolas", 9),
                BackColor = ColorCard,
                ForeColor = ColorText
            };

            serverRunningPanel.Controls.Add(txtServerLog);
            serverRunningPanel.Controls.Add(serverChart);
            serverRunningPanel.Controls.Add(topBar);

            serverRunningPanel.ResumeLayout(true);
        }

        private void OnStartServerClicked(object sender, EventArgs e)
        {
            string port = txtServerPort.Text.Trim();
            if (port.Length == 0) port = "5201";
            if (!File.Exists(iperf3Path))
            {
                MessageBox.Show(this, "iperf3.exe nao encontrado em:\n" + iperf3Path, "Arquivo ausente", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            var args = new List<string>();
            args.Add("-s");
            args.Add("-p"); args.Add(port);
            if (txtServerBind.Text.Trim().Length > 0) { args.Add("-B"); args.Add(txtServerBind.Text.Trim()); }

            txtServerLog.Clear();
            serverSeries.Points.Clear();
            srvSawDivider = false;
            srvHeaderCount = 0;
            serverConnectionCount = 0;
            serverLogSaved = false;
            serverStartTime = DateTime.Now;
            lblServerConnections.Text = "Conexoes recebidas: 0";
            lblServerStatus.Text = "Rodando na porta " + port;
            lblServerStatus.ForeColor = ColorOk;

            configPanel.Visible = false;
            serverRunningPanel.Visible = true;

            StartServerProcess(args);
        }

        private void StartServerProcess(List<string> args)
        {
            serverRunning = true;

            var psi = new ProcessStartInfo
            {
                FileName = iperf3Path,
                Arguments = BuildArgString(args),
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            serverProc = new Process { StartInfo = psi, EnableRaisingEvents = true };
            serverProc.OutputDataReceived += delegate(object s, DataReceivedEventArgs ev) { if (ev.Data != null) OnServerLine(ev.Data); };
            serverProc.ErrorDataReceived += delegate(object s, DataReceivedEventArgs ev) { if (ev.Data != null) OnServerLine(ev.Data); };
            serverProc.Exited += delegate
            {
                BeginInvoke((MethodInvoker)delegate
                {
                    if (serverRunning)
                    {
                        serverRunning = false;
                        lblServerStatus.Text = "Servidor parado (processo encerrou)";
                        lblServerStatus.ForeColor = ColorMuted;
                        SaveServerLog();
                    }
                });
            };

            serverProc.Start();
            serverProc.BeginOutputReadLine();
            serverProc.BeginErrorReadLine();
        }

        private void OnServerLine(string line)
        {
            BeginInvoke((MethodInvoker)delegate
            {
                txtServerLog.AppendText(line + Environment.NewLine);
                if (line.IndexOf("Accepted connection", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    serverConnectionCount++;
                    lblServerConnections.Text = "Conexoes recebidas: " + serverConnectionCount;
                }

                if (line.StartsWith("Server listening on"))
                {
                    serverSeries.Points.Clear();
                    srvSawDivider = false;
                    srvHeaderCount = 0;
                }
                else if (line.StartsWith("[ ID]"))
                {
                    srvHeaderCount++;
                    if (srvHeaderCount >= 2) srvSawDivider = true;
                }
                else if (!srvSawDivider && !Regex.IsMatch(line, @"^-+$"))
                {
                    var dp = IperfLineParser.TryParse(line, false);
                    if (dp != null) serverSeries.Points.AddXY(dp.StartSec, dp.ThroughputMbps);
                }
            });
        }

        private void StopServer()
        {
            serverRunning = false;
            try { if (serverProc != null && !serverProc.HasExited) serverProc.Kill(); } catch { }
            lblServerStatus.Text = "Parado";
            lblServerStatus.ForeColor = ColorMuted;
            SaveServerLog();
        }

        private void SaveServerLog()
        {
            if (serverLogSaved) return;
            if (txtServerLog.Text.Trim().Length == 0) return;
            serverLogSaved = true;
            try
            {
                string dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Relatorios");
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                string name = "IperfServidor_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".txt";
                string path = Path.Combine(dir, name);

                var sb = new StringBuilder();
                sb.AppendLine("Log de servidor iperf3");
                sb.AppendLine("Porta: " + txtServerPort.Text.Trim());
                if (txtServerBind.Text.Trim().Length > 0) sb.AppendLine("Bind: " + txtServerBind.Text.Trim());
                sb.AppendLine("Inicio: " + serverStartTime);
                sb.AppendLine("Fim: " + DateTime.Now);
                sb.AppendLine("Conexoes recebidas: " + serverConnectionCount);
                sb.AppendLine(new string('=', 60));
                sb.AppendLine();
                sb.Append(txtServerLog.Text);

                File.WriteAllText(path, sb.ToString(), Encoding.UTF8);
                lblServerConnections.Text = "Conexoes recebidas: " + serverConnectionCount + " - log salvo em " + path;
            }
            catch (Exception ex)
            {
                lblServerConnections.Text = "Nao foi possivel salvar o log: " + ex.Message;
            }
        }

        // =========================================================
        // EXECUCAO DO TESTE
        // =========================================================

        private void OnRunClicked(object sender, EventArgs e)
        {
            string target = txtTarget.Text.Trim();
            if (target.Length == 0)
            {
                MessageBox.Show(this, "Informe o IP (ou IP:Porta) do servidor.", "Campo obrigatorio", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (!File.Exists(iperf3Path))
            {
                MessageBox.Show(this, "iperf3.exe nao encontrado em:\n" + iperf3Path, "Arquivo ausente", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            string host = target;
            string port = "5201";
            int idx = target.LastIndexOf(':');
            if (idx > 0)
            {
                host = target.Substring(0, idx);
                port = target.Substring(idx + 1);
            }

            isUdp = cmbProtocol.SelectedItem.ToString() == "UDP";
            testDurationSec = (int)numDuration.Value;
            configuredStreams = (int)numStreams.Value;

            var args = new List<string>();
            args.Add("-c"); args.Add(host);
            args.Add("-p"); args.Add(port);
            args.Add("-t"); args.Add(testDurationSec.ToString(CultureInfo.InvariantCulture));
            args.Add("-i"); args.Add(((int)numInterval.Value).ToString(CultureInfo.InvariantCulture));
            if (isUdp) args.Add("-u");
            if (numStreams.Value > 1) { args.Add("-P"); args.Add(((int)numStreams.Value).ToString(CultureInfo.InvariantCulture)); }
            if (txtBandwidth.Text.Trim().Length > 0) { args.Add("-b"); args.Add(txtBandwidth.Text.Trim()); }
            if (chkReverse.Checked) args.Add("-R");
            if (chkBidir.Checked) args.Add("--bidir");
            if (chkAdvanced.Checked)
            {
                if (txtWindow.Text.Trim().Length > 0) { args.Add("-w"); args.Add(txtWindow.Text.Trim()); }
                if (txtMss.Text.Trim().Length > 0) { args.Add("-M"); args.Add(txtMss.Text.Trim()); }
                if (txtTos.Text.Trim().Length > 0) { args.Add("-S"); args.Add(txtTos.Text.Trim()); }
                if (txtBind.Text.Trim().Length > 0) { args.Add("-B"); args.Add(txtBind.Text.Trim()); }
            }
            args.Add("--forceflush");

            lock (dataLock)
            {
                livePoints.Clear();
                rawOutputLines.Clear();
                senderSummary = null;
                receiverSummary = null;
            }
            sawDivider = false;
            headerCount = 0;
            seriesThroughput.Points.Clear();
            seriesLatency.Points.Clear();
            verdictBanner.Height = 0;
            lblSaveStatus.Text = "";
            progressBar.Value = 0;
            lblStatus.Text = "Executando...";
            lblStatus.ForeColor = ColorWarn;
            noDataWarningShown = false;

            configPanel.Visible = false;
            resultsPanel.Visible = true;

            StartIperf(host, args);
            StartPingLoop(host);
            StartElapsedTimer();
        }

        private string BuildArgString(List<string> args)
        {
            var sb = new StringBuilder();
            foreach (var a in args)
            {
                bool needsQuotes = a.Length == 0 || a.IndexOf(' ') >= 0;
                if (sb.Length > 0) sb.Append(' ');
                if (needsQuotes) sb.Append('"').Append(a.Replace("\"", "\\\"")).Append('"');
                else sb.Append(a);
            }
            return sb.ToString();
        }

        private void StartIperf(string host, List<string> args)
        {
            testRunning = true;
            testStartTime = DateTime.Now;

            var psi = new ProcessStartInfo
            {
                FileName = iperf3Path,
                Arguments = BuildArgString(args),
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            iperfProc = new Process { StartInfo = psi, EnableRaisingEvents = true };
            iperfProc.OutputDataReceived += delegate(object s, DataReceivedEventArgs e) { if (e.Data != null) OnIperfLine(e.Data); };
            iperfProc.ErrorDataReceived += delegate(object s, DataReceivedEventArgs e) { if (e.Data != null) OnIperfLine(e.Data); };
            iperfProc.Exited += delegate { BeginInvoke((MethodInvoker)delegate { OnIperfFinished(); }); };

            iperfProc.Start();
            iperfProc.BeginOutputReadLine();
            iperfProc.BeginErrorReadLine();
        }

        private void OnIperfLine(string line)
        {
            lock (dataLock) { rawOutputLines.Add(line); }

            // A linha de cabecalho "[ ID] Interval ..." e impressa exatamente duas vezes:
            // uma no inicio, outra logo antes do resumo final - independente do numero de
            // streams. A linha de traco-corrido ("- - -") repete a cada intervalo quando ha
            // mais de um stream, entao NAO pode ser usada como sinal de "fim do teste".
            if (line.StartsWith("[ ID]"))
            {
                headerCount++;
                if (headerCount >= 2) sawDivider = true;
                return;
            }
            if (Regex.IsMatch(line, @"^-+$")) return;

            // Com mais de um stream, o iperf3 imprime uma linha por stream mais uma linha
            // [SUM] agregada por intervalo. Para o grafico ao vivo, so a linha agregada
            // interessa - misturar as individuais produz um grafico serrilhado sem sentido.
            if (configuredStreams > 1 && !line.TrimStart().StartsWith("[SUM]") && !sawDivider) return;

            var dp = IperfLineParser.TryParse(line, isUdp);
            if (dp == null) return;

            if (sawDivider || dp.IsSummary)
            {
                dp.IsSummary = true;
                if (dp.SummarySide == "receiver") receiverSummary = dp;
                else senderSummary = dp;
                return;
            }

            lock (dataLock) { livePoints.Add(dp); }

            BeginInvoke((MethodInvoker)delegate { OnLiveDataPoint(dp); });
        }

        private void OnLiveDataPoint(IperfDataPoint dp)
        {
            if (noDataWarningShown)
            {
                noDataWarningShown = false;
                lblStatus.Text = "Executando...";
                lblStatus.ForeColor = ColorWarn;
            }

            seriesThroughput.Points.AddXY(dp.StartSec, dp.ThroughputMbps);
            lblSentValue.Text = FormatMbps(dp.ThroughputMbps);

            if (isUdp)
            {
                if (dp.LossPercent >= 0) lblRetransValue.Text = dp.LossPercent.ToString("0.00", CultureInfo.InvariantCulture) + "%";
            }
            else
            {
                if (dp.Retransmits >= 0) lblRetransValue.Text = dp.Retransmits.ToString(CultureInfo.InvariantCulture);
            }
        }

        private void StartPingLoop(string host)
        {
            pingThread = new Thread(delegate ()
            {
                var ping = new Ping();
                double elapsed = 0;
                while (testRunning)
                {
                    long rtt = -1;
                    try
                    {
                        var reply = ping.Send(host, 1000);
                        if (reply != null && reply.Status == IPStatus.Success) rtt = reply.RoundtripTime;
                    }
                    catch { }

                    if (rtt >= 0)
                    {
                        double capturedElapsed = elapsed;
                        long capturedRtt = rtt;
                        try
                        {
                            BeginInvoke((MethodInvoker)delegate { OnLatencySample(capturedElapsed, capturedRtt); });
                        }
                        catch { }
                    }
                    elapsed += 1;
                    Thread.Sleep(1000);
                }
            });
            pingThread.IsBackground = true;
            pingThread.Start();
        }

        private void OnLatencySample(double elapsedSec, long rttMs)
        {
            seriesLatency.Points.AddXY(elapsedSec, rttMs);
            lblLatencyValue.Text = rttMs.ToString(CultureInfo.InvariantCulture) + " ms";
        }

        private void StartElapsedTimer()
        {
            elapsedTimer = new System.Windows.Forms.Timer();
            elapsedTimer.Interval = 500;
            elapsedTimer.Tick += delegate
            {
                double secs = (DateTime.Now - testStartTime).TotalSeconds;
                lblElapsed.Text = ((int)secs) + "s / " + testDurationSec + "s";
                int pct = (int)Math.Min(100, (secs / testDurationSec) * 100);
                progressBar.Value = Math.Max(0, Math.Min(100, pct));

                if (!noDataWarningShown && secs > 8)
                {
                    bool hasData;
                    lock (dataLock) { hasData = livePoints.Count > 0; }
                    if (!hasData)
                    {
                        noDataWarningShown = true;
                        lblStatus.Text = "Sem resposta ha " + (int)secs + "s - confira IP, porta e Firewall do servidor";
                        lblStatus.ForeColor = ColorBad;
                    }
                }
            };
            elapsedTimer.Start();
        }

        private void OnCancelClicked(object sender, EventArgs e)
        {
            testRunning = false;
            try { if (iperfProc != null && !iperfProc.HasExited) iperfProc.Kill(); } catch { }
            lblStatus.Text = "Cancelado";
            lblStatus.ForeColor = ColorBad;
        }

        private void OnIperfFinished()
        {
            testRunning = false;
            if (elapsedTimer != null) elapsedTimer.Stop();
            progressBar.Value = 100;

            bool hasData;
            lock (dataLock) { hasData = livePoints.Count > 0; }

            if (lblStatus.Text != "Cancelado")
            {
                if (!hasData && (iperfProc == null || iperfProc.ExitCode != 0))
                {
                    lblStatus.Text = "Erro";
                    lblStatus.ForeColor = ColorBad;
                }
                else
                {
                    lblStatus.Text = "Concluido";
                    lblStatus.ForeColor = ColorOk;
                }
            }

            ShowVerdict();
            AutoSaveReport();
        }

        // =========================================================
        // AVALIACAO PASS/FAIL
        // =========================================================

        private IperfDataPoint FinalSummary()
        {
            if (receiverSummary != null) return receiverSummary;
            if (senderSummary != null) return senderSummary;
            lock (dataLock)
            {
                if (livePoints.Count > 0) return livePoints[livePoints.Count - 1];
            }
            return null;
        }

        private void ShowVerdict()
        {
            var summary = FinalSummary();
            if (summary == null)
            {
                string lastLine = "";
                lock (dataLock)
                {
                    for (int i = rawOutputLines.Count - 1; i >= 0; i--)
                    {
                        if (rawOutputLines[i].Trim().Length > 0) { lastLine = rawOutputLines[i].Trim(); break; }
                    }
                }
                verdictBanner.Height = 36;
                verdictLabel.Text = "TESTE SEM DADOS - " + (lastLine.Length > 0 ? lastLine : "verifique o servidor/porta");
                verdictLabel.Parent.BackColor = ColorMuted;
                verdictBanner.BackColor = ColorMuted;
                return;
            }

            bool hasCriteria = false;
            bool pass = true;
            var reasons = new List<string>();

            double minThroughput;
            if (double.TryParse(txtMinThroughput.Text.Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out minThroughput) && txtMinThroughput.Text.Trim().Length > 0)
            {
                hasCriteria = true;
                if (summary.ThroughputMbps / 1000.0 < minThroughput) { pass = false; reasons.Add("Throughput abaixo do minimo (" + FormatMbps(summary.ThroughputMbps) + " < " + minThroughput.ToString(CultureInfo.InvariantCulture) + " Gbps)"); }
            }

            double maxJitter;
            if (isUdp && double.TryParse(txtMaxJitter.Text.Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out maxJitter) && txtMaxJitter.Text.Trim().Length > 0)
            {
                hasCriteria = true;
                if (summary.JitterMs > maxJitter) { pass = false; reasons.Add("Jitter acima do maximo (" + summary.JitterMs.ToString(CultureInfo.InvariantCulture) + " ms > " + maxJitter.ToString(CultureInfo.InvariantCulture) + " ms)"); }
            }

            double maxLoss;
            if (isUdp && double.TryParse(txtMaxLoss.Text.Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out maxLoss) && txtMaxLoss.Text.Trim().Length > 0)
            {
                hasCriteria = true;
                if (summary.LossPercent > maxLoss) { pass = false; reasons.Add("Perda acima do maximo (" + summary.LossPercent.ToString(CultureInfo.InvariantCulture) + "% > " + maxLoss.ToString(CultureInfo.InvariantCulture) + "%)"); }
            }

            int maxRetrans;
            if (!isUdp && int.TryParse(txtMaxRetrans.Text.Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out maxRetrans) && txtMaxRetrans.Text.Trim().Length > 0)
            {
                hasCriteria = true;
                if (summary.Retransmits > maxRetrans) { pass = false; reasons.Add("Retransmissoes acima do maximo (" + summary.Retransmits + " > " + maxRetrans + ")"); }
            }

            string prefix = lblStatus.Text == "Cancelado" ? "TESTE CANCELADO (dados parciais) - " : "";

            verdictBanner.Height = 36;
            if (!hasCriteria)
            {
                verdictBanner.BackColor = ColorAccent;
                verdictLabel.Text = prefix.Length > 0 ? prefix + "sem criterios de aprovacao definidos" : "TESTE CONCLUIDO (sem criterios de aprovacao definidos)";
            }
            else if (pass)
            {
                verdictBanner.BackColor = ColorOk;
                verdictLabel.Text = prefix + "APROVADO - todos os criterios foram atendidos";
            }
            else
            {
                verdictBanner.BackColor = ColorBad;
                verdictLabel.Text = prefix + "REPROVADO - " + string.Join("; ", reasons.ToArray());
            }
        }

        private string FormatMbps(double mbps)
        {
            if (mbps >= 1000) return (mbps / 1000.0).ToString("0.00", CultureInfo.InvariantCulture) + " Gbps";
            return mbps.ToString("0.00", CultureInfo.InvariantCulture) + " Mbps";
        }

        // =========================================================
        // RELATORIO
        // =========================================================

        private string BuildReportText()
        {
            var sb = new StringBuilder();
            sb.AppendLine("Relatorio de teste iperf3 - " + DateTime.Now);
            if (txtTestName.Text.Trim().Length > 0) sb.AppendLine("Nome do teste: " + txtTestName.Text.Trim());
            sb.AppendLine("Servidor: " + txtTarget.Text.Trim());
            sb.AppendLine("Protocolo: " + cmbProtocol.SelectedItem);
            sb.AppendLine("Duracao configurada: " + numDuration.Value + "s");
            sb.AppendLine("Streams: " + numStreams.Value);
            if (txtTecnico.Text.Trim().Length > 0) sb.AppendLine("Tecnico: " + txtTecnico.Text.Trim());
            if (txtLocal.Text.Trim().Length > 0) sb.AppendLine("Local: " + txtLocal.Text.Trim());
            sb.AppendLine("Status final: " + lblStatus.Text);
            sb.AppendLine(new string('=', 60));

            sb.AppendLine();
            sb.AppendLine("--- Saida bruta do iperf3 ---");
            lock (dataLock)
            {
                foreach (var line in rawOutputLines) sb.AppendLine(line);
            }

            sb.AppendLine();
            sb.AppendLine("--- Veredito ---");
            sb.AppendLine(verdictLabel.Text);

            return sb.ToString();
        }

        private void AutoSaveReport()
        {
            try
            {
                string dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Relatorios");
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                string name = "IperfTeste_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".txt";
                string path = Path.Combine(dir, name);
                File.WriteAllText(path, BuildReportText(), Encoding.UTF8);
                lastReportPath = path;
                lblSaveStatus.Text = "Relatorio salvo em: " + path;
            }
            catch (Exception ex)
            {
                lblSaveStatus.Text = "Nao foi possivel salvar automaticamente: " + ex.Message;
            }
        }

        private void OnSaveReportClicked(object sender, EventArgs e)
        {
            using (var dlg = new SaveFileDialog { Filter = "Arquivo de texto (*.txt)|*.txt", FileName = "IperfTeste_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".txt" })
            {
                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    File.WriteAllText(dlg.FileName, BuildReportText(), Encoding.UTF8);
                    lblSaveStatus.Text = "Salvo em: " + dlg.FileName;
                }
            }
        }
    }

    class SimpleInputDialog : Form
    {
        private TextBox txtValue;
        public string Value { get { return txtValue.Text.Trim(); } }

        public SimpleInputDialog(string title, string prompt, string defaultValue)
        {
            Text = title;
            Width = 420;
            Height = 160;
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MinimizeBox = false;
            MaximizeBox = false;
            Font = new Font("Segoe UI", 9);

            var lbl = new Label { Text = prompt, Left = 15, Top = 15, Width = 380 };
            txtValue = new TextBox { Left = 15, Top = 40, Width = 375, Text = defaultValue };

            var btnOk = new Button { Text = "OK", Left = 215, Top = 75, Width = 80, DialogResult = DialogResult.OK };
            var btnCancel = new Button { Text = "Cancelar", Left = 305, Top = 75, Width = 85, DialogResult = DialogResult.Cancel };

            Controls.Add(lbl);
            Controls.Add(txtValue);
            Controls.Add(btnOk);
            Controls.Add(btnCancel);

            AcceptButton = btnOk;
            CancelButton = btnCancel;
        }
    }

    class ReportSummary
    {
        public string FileName;
        public string TestName;
        public string Servidor;
        public string Protocolo;
        public string Duracao;
        public string Streams;
        public string StatusFinal;
        public string Veredito;
        public Color VeredictoColor;
    }

    class CompareReportsForm : Form
    {
        private DataGridView grid;
        private Button pickButton;
        private Label infoLabel;

        public CompareReportsForm()
        {
            Text = "Comparar relatorios de testes";
            Width = 1000;
            Height = 600;
            StartPosition = FormStartPosition.CenterParent;
            Font = new Font("Segoe UI", 9);

            var topPanel = new Panel { Dock = DockStyle.Top, Height = 44 };
            pickButton = new Button { Text = "Selecionar relatorios (.txt)...", Left = 10, Top = 8, Width = 220 };
            pickButton.Click += delegate { PickFiles(); };
            topPanel.Controls.Add(pickButton);
            infoLabel = new Label { Left = 240, Top = 14, Width = 700, Text = "Selecione dois ou mais relatorios salvos pelo IperfTestRunner." };
            topPanel.Controls.Add(infoLabel);

            grid = new DataGridView
            {
                Dock = DockStyle.Fill,
                ReadOnly = true,
                AllowUserToAddRows = false,
                AllowUserToDeleteRows = false,
                RowHeadersVisible = false,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill
            };

            Controls.Add(grid);
            Controls.Add(topPanel);
        }

        private void PickFiles()
        {
            string reportsDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Relatorios");
            using (var dlg = new OpenFileDialog { Filter = "Relatorios iperf (*.txt)|*.txt", Multiselect = true, InitialDirectory = Directory.Exists(reportsDir) ? reportsDir : AppDomain.CurrentDomain.BaseDirectory })
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                if (dlg.FileNames.Length == 0) return;

                var summaries = new List<ReportSummary>();
                foreach (var path in dlg.FileNames)
                {
                    var s = ParseReport(path);
                    if (s != null) summaries.Add(s);
                }
                BuildGrid(summaries);
            }
        }

        private ReportSummary ParseReport(string path)
        {
            string[] lines;
            try { lines = File.ReadAllLines(path); } catch { return null; }

            var s = new ReportSummary { FileName = Path.GetFileName(path) };
            bool inVeredito = false;
            foreach (var line in lines)
            {
                if (line.StartsWith("Nome do teste: ")) s.TestName = line.Substring("Nome do teste: ".Length);
                else if (line.StartsWith("Servidor: ")) s.Servidor = line.Substring("Servidor: ".Length);
                else if (line.StartsWith("Protocolo: ")) s.Protocolo = line.Substring("Protocolo: ".Length);
                else if (line.StartsWith("Duracao configurada: ")) s.Duracao = line.Substring("Duracao configurada: ".Length);
                else if (line.StartsWith("Streams: ")) s.Streams = line.Substring("Streams: ".Length);
                else if (line.StartsWith("Status final: ")) s.StatusFinal = line.Substring("Status final: ".Length);
                else if (line.Trim() == "--- Veredito ---") { inVeredito = true; continue; }
                else if (inVeredito && line.Trim().Length > 0) { s.Veredito = line.Trim(); inVeredito = false; }
            }

            if (s.Veredito != null && s.Veredito.StartsWith("APROVADO")) s.VeredictoColor = Color.FromArgb(31, 138, 76);
            else if (s.Veredito != null && s.Veredito.StartsWith("REPROVADO")) s.VeredictoColor = Color.FromArgb(198, 40, 40);
            else s.VeredictoColor = Color.Gray;

            return s;
        }

        private void BuildGrid(List<ReportSummary> summaries)
        {
            grid.Columns.Clear();
            grid.Rows.Clear();
            grid.Columns.Add("arquivo", "Arquivo");
            grid.Columns.Add("nome", "Nome do teste");
            grid.Columns.Add("servidor", "Servidor");
            grid.Columns.Add("protocolo", "Protocolo");
            grid.Columns.Add("duracao", "Duracao");
            grid.Columns.Add("streams", "Streams");
            grid.Columns.Add("status", "Status");
            grid.Columns.Add("veredito", "Veredito");

            foreach (var s in summaries)
            {
                int idx = grid.Rows.Add(s.FileName, s.TestName, s.Servidor, s.Protocolo, s.Duracao, s.Streams, s.StatusFinal, s.Veredito);
                var cell = grid.Rows[idx].Cells["veredito"];
                cell.Style.BackColor = s.VeredictoColor;
                cell.Style.ForeColor = Color.White;
            }

            infoLabel.Text = summaries.Count + " relatorio(s) carregado(s).";
        }
    }

    static class Program
    {
        [STAThread]
        static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm());
        }
    }
}
