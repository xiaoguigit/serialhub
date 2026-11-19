using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace SerialHubUi
{
    internal static class Paths
    {
        // everything is relative to the folder that contains SerialHub.exe
        public static readonly string Root = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
        public static readonly string Ini = Root + @"\etc\serialhub.ini";
        public static readonly string HubExe = Root + @"\bin\hub4com.exe";
        public static readonly string WebExe = Root + @"\bin\serialweb.exe";
        public static readonly string WebRoot = Root + @"\web";
        public static readonly string Log = Root + @"\logs\hub4com.log";
        public static readonly string WebLog = Root + @"\logs\serialweb.log";
        public static readonly string Version = ReadVersion();

        private static string ReadVersion()
        {
            try
            {
                string f = Root + @"\VERSION";
                if (File.Exists(f)) return File.ReadAllText(f).Trim();
            }
            catch { }
            return "dev";
        }
    }

    internal static class Ini
    {
        public static string Get(string section, string key, string fallback)
        {
            if (!File.Exists(Paths.Ini)) return fallback;
            string cur = null;
            foreach (string raw in File.ReadAllLines(Paths.Ini))
            {
                string line = raw.Trim();
                if (line.StartsWith("[") && line.EndsWith("]")) { cur = line.Substring(1, line.Length - 2).Trim(); continue; }
                if (cur != null && cur.Equals(section, StringComparison.OrdinalIgnoreCase))
                {
                    int eq = line.IndexOf('=');
                    if (eq > 0 && line.Substring(0, eq).Trim().Equals(key, StringComparison.OrdinalIgnoreCase))
                        return line.Substring(eq + 1).Trim();
                }
            }
            return fallback;
        }

        public static void Set(string section, string key, string value)
        {
            var lines = File.Exists(Paths.Ini) ? new List<string>(File.ReadAllLines(Paths.Ini)) : new List<string>();
            string cur = null;
            int sectionStart = -1, sectionEnd = lines.Count;
            for (int i = 0; i < lines.Count; i++)
            {
                string line = lines[i].Trim();
                if (line.StartsWith("[") && line.EndsWith("]"))
                {
                    if (cur != null && cur.Equals(section, StringComparison.OrdinalIgnoreCase)) { sectionEnd = i; break; }
                    cur = line.Substring(1, line.Length - 2).Trim();
                    if (cur.Equals(section, StringComparison.OrdinalIgnoreCase)) sectionStart = i;
                    continue;
                }
                if (sectionStart >= 0 && sectionEnd == lines.Count && cur != null &&
                    cur.Equals(section, StringComparison.OrdinalIgnoreCase))
                {
                    int eq = line.IndexOf('=');
                    if (eq > 0 && line.Substring(0, eq).Trim().Equals(key, StringComparison.OrdinalIgnoreCase))
                    {
                        lines[i] = key + "=" + value;
                        File.WriteAllLines(Paths.Ini, lines.ToArray());
                        return;
                    }
                }
            }
            if (sectionStart < 0)
            {
                lines.Add("[" + section + "]");
                lines.Add(key + "=" + value);
            }
            else
            {
                lines.Insert(sectionEnd, key + "=" + value);
            }
            File.WriteAllLines(Paths.Ini, lines.ToArray());
        }
    }

    internal static class Proxy
    {
        private static Process hub;
        private static Process web;
        private static readonly object logLock = new object();

        public static event Action<string> Line;

        private static Process FindByPid(Process own, string name)
        {
            if (own != null) { try { if (!own.HasExited) return own; } catch { } }
            try
            {
                Process[] ps = Process.GetProcessesByName(name);
                if (ps.Length > 0) return ps[0];
            }
            catch { }
            return null;
        }

        public static bool Running { get { return FindByPid(hub, "hub4com") != null; } }
        public static bool WebRunning { get { return FindByPid(web, "serialweb") != null; } }
        public static int HubPid { get { Process p = FindByPid(hub, "hub4com"); return p == null ? 0 : p.Id; } }
        public static int TcpPort { get { return int.Parse(Ini.Get("net", "tcp_port", "2101")); } }
        public static int WebPort { get { return int.Parse(Ini.Get("web", "port", "8080")); } }
        public static bool WebEnabled { get { return Ini.Get("web", "enabled", "1") != "0"; } }

        public class Settings
        {
            public string Port = "COM1";
            public string Baud = "115200";
            public string Data = "8";
            public string Parity = "n";
            public string Stop = "1";
            public string Flow = "none";
            public string Desc() { return Port + " " + Baud + " " + Data + Parity + Stop; }
        }

        public static Settings LoadSettings()
        {
            Settings s = new Settings();
            s.Port = Ini.Get("serial", "port", s.Port);
            s.Baud = Ini.Get("serial", "baud", s.Baud);
            s.Data = Ini.Get("serial", "data", s.Data);
            s.Parity = Ini.Get("serial", "parity", s.Parity);
            s.Stop = Ini.Get("serial", "stop", s.Stop);
            s.Flow = Ini.Get("serial", "flow", s.Flow);
            return s;
        }

        public static void SaveSettings(Settings s)
        {
            Ini.Set("serial", "port", s.Port);
            Ini.Set("serial", "baud", s.Baud);
            Ini.Set("serial", "data", s.Data);
            Ini.Set("serial", "parity", s.Parity);
            Ini.Set("serial", "stop", s.Stop);
            Ini.Set("serial", "flow", s.Flow);
        }

        private static void Append(string text)
        {
            try
            {
                lock (logLock) File.AppendAllText(Paths.Log,
                    "[" + DateTime.Now.ToString("HH:mm:ss") + "] " + text + "\r\n");
            }
            catch { }
        }

        public static string Start(Settings s)
        {
            if (Running) return "代理已经在运行";
            if (!File.Exists(Paths.HubExe)) return "找不到 " + Paths.HubExe;

            SaveSettings(s);

            int slots = 12;
            int.TryParse(Ini.Get("net", "max_clients", "12"), out slots);
            if (slots < 1) slots = 1;

            StringBuilder args = new StringBuilder();
            args.Append("--route=All:All --use-driver=tcp ");
            for (int i = 0; i < slots; i++) args.Append("*").Append(TcpPort).Append(' ');
            args.Append("--use-driver=serial ");
            args.Append("--baud=").Append(s.Baud).Append(' ');
            args.Append("--data=").Append(s.Data).Append(' ');
            args.Append("--parity=").Append(s.Parity).Append(' ');
            args.Append("--stop=").Append(s.Stop).Append(' ');
            args.Append("--octs=").Append(s.Flow == "cts" ? "on" : "off").Append(' ');
            args.Append("--odsr=off ");
            args.Append("\\\\.\\").Append(s.Port);

            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(Paths.HubExe, args.ToString());
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                psi.WorkingDirectory = Paths.Root;

                hub = new Process();
                hub.StartInfo = psi;
                hub.OutputDataReceived += delegate(object o, DataReceivedEventArgs e)
                {
                    if (e.Data == null) return;
                    Append(e.Data);
                    Action<string> h = Line; if (h != null) h(e.Data);
                };
                hub.ErrorDataReceived += delegate(object o, DataReceivedEventArgs e)
                {
                    if (e.Data == null) return;
                    Append("ERR " + e.Data);
                    Action<string> h = Line; if (h != null) h("ERR " + e.Data);
                };
                hub.Start();
                hub.BeginOutputReadLine();
                hub.BeginErrorReadLine();

                Thread.Sleep(900);
                if (hub.HasExited)
                {
                    string tail = Tail(Paths.Log, 12);
                    hub = null;
                    return "启动失败（端口可能被占用）\n" + tail;
                }

                if (WebEnabled && File.Exists(Paths.WebExe))
                {
                    StringBuilder wargs = new StringBuilder();
                    wargs.Append("--listen 0.0.0.0:").Append(WebPort).Append(' ');
                    wargs.Append("--upstream 127.0.0.1:").Append(TcpPort).Append(' ');
                    wargs.Append("--serial \"").Append(s.Desc()).Append("\" ");
                    wargs.Append("--webroot \"").Append(Paths.WebRoot).Append("\" ");
                    wargs.Append("--log \"").Append(Paths.WebLog).Append('"');
                    ProcessStartInfo wpsi = new ProcessStartInfo(Paths.WebExe, wargs.ToString());
                    wpsi.UseShellExecute = false;
                    wpsi.CreateNoWindow = true;
                    wpsi.WorkingDirectory = Paths.Root;
                    web = Process.Start(wpsi);
                }
                return null;
            }
            catch (Exception ex)
            {
                return "启动异常: " + ex.Message;
            }
        }

        public static void Stop()
        {
            try { if (web != null && !web.HasExited) { web.Kill(); web.WaitForExit(2000); } } catch { }
            web = null;
            try { if (hub != null && !hub.HasExited) { hub.Kill(); hub.WaitForExit(2000); } } catch { }
            hub = null;

            // make sure nothing else of ours is left over
            foreach (string name in new string[] { "serialweb", "hub4com" })
            {
                try
                {
                    foreach (Process p in Process.GetProcessesByName(name))
                    {
                        try { p.Kill(); } catch { }
                    }
                }
                catch { }
            }
            Thread.Sleep(300);
        }

        public static bool PortFree(string port)
        {
            try
            {
                using (var sp = new System.IO.Ports.SerialPort(port))
                {
                    sp.Open();
                    sp.Close();
                }
                return true;
            }
            catch { return false; }
        }

        public static string Tail(string path, int lines)
        {
            try
            {
                if (!File.Exists(path)) return "";
                string[] all = File.ReadAllLines(path);
                int start = Math.Max(0, all.Length - lines);
                return string.Join("\r\n", all, start, all.Length - start);
            }
            catch { return ""; }
        }
    }

    internal class MainForm : Form
    {
        private ComboBox cmbPort, cmbBaud, cmbData, cmbParity, cmbStop, cmbFlow;
        private Button btnStart, btnStop, btnWeb, btnLog, btnRefresh, btnCopy;
        private Label lblState, lblInfo, lblHint;
        private TextBox txtLog;
        private TabControl tabs;
        private TextBox txtData;
        private CheckBox chkHexData;
        private Button btnClearData;
        private Label lblTap;
        private TcpClient tap;
        private Thread tapThread;
        private volatile bool tapRun;
        private readonly object tapWriteLock = new object();
        private TextBox txtSend;
        private Button btnSendData;
        private CheckBox chkCrlfSend;
        private CheckBox chkHexSend;
        private CheckBox chkEcho;
        private CheckBox chkShowTx;
        private Button btnDirect;
        private bool directMode;
        private volatile bool tapConnected;
        private System.Windows.Forms.Timer timer;
        private long logPos;

        public MainForm()
        {
            Text = "SerialHub 串口代理 v" + Paths.Version;
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.Sizable;
            MaximizeBox = true;
            MinimumSize = new Size(820, 620);
            ClientSize = new Size(860, 660);
            Font = new Font("Microsoft YaHei", 9F);
            BackColor = Color.FromArgb(248, 249, 251);

            BuildUi();
            LoadSettingsIntoUi();
            RefreshPorts();
            UpdateState();
            AppendLog(Proxy.Tail(Paths.Log, 30));
            logPos = FileLength(Paths.Log);

            timer = new System.Windows.Forms.Timer();
            timer.Interval = 1000;
            timer.Tick += delegate { OnTick(); };
            timer.Start();
            Proxy.Line += delegate(string s) { BeginInvoke(new Action(delegate { AppendLog(s); })); };
        }

        private static long FileLength(string p)
        {
            try { return File.Exists(p) ? new FileInfo(p).Length : 0; } catch { return 0; }
        }

        private void BuildUi()
        {
            GroupBox gbSerial = new GroupBox();
            gbSerial.Text = "串口设置";
            gbSerial.SetBounds(14, 10, 752, 96);
            Controls.Add(gbSerial);

            gbSerial.Controls.Add(MakeLabel("串口", 14, 26));
            cmbPort = MakeCombo(52, 23, 120, true);
            gbSerial.Controls.Add(cmbPort);

            btnRefresh = MakeButton("刷新", 180, 22, 56, 26);
            btnRefresh.Click += delegate { RefreshPorts(); };
            gbSerial.Controls.Add(btnRefresh);

            gbSerial.Controls.Add(MakeLabel("波特率", 252, 26));
            cmbBaud = MakeCombo(304, 23, 96, true);
            foreach (string b in new string[] { "9600", "19200", "38400", "57600", "115200", "230400", "460800", "921600" })
                cmbBaud.Items.Add(b);
            gbSerial.Controls.Add(cmbBaud);

            gbSerial.Controls.Add(MakeLabel("数据位", 414, 26));
            cmbData = MakeCombo(466, 23, 56, false);
            cmbData.Items.AddRange(new object[] { "8", "7", "6", "5" });
            gbSerial.Controls.Add(cmbData);

            gbSerial.Controls.Add(MakeLabel("校验", 534, 26));
            cmbParity = MakeCombo(572, 23, 62, false);
            cmbParity.Items.AddRange(new object[] { "无", "奇", "偶", "标记", "空格" });
            gbSerial.Controls.Add(cmbParity);

            gbSerial.Controls.Add(MakeLabel("停止位", 646, 26));
            cmbStop = MakeCombo(696, 23, 44, false);
            cmbStop.Items.AddRange(new object[] { "1", "1.5", "2" });
            gbSerial.Controls.Add(cmbStop);

            gbSerial.Controls.Add(MakeLabel("流控", 14, 62));
            cmbFlow = MakeCombo(52, 59, 120, false);
            cmbFlow.Items.AddRange(new object[] { "无", "硬件 CTS" });
            gbSerial.Controls.Add(cmbFlow);

            lblHint = MakeLabel("提示：停止代理后 COM 口立即释放，本地串口软件可直接打开。", 190, 62);
            lblHint.ForeColor = Color.FromArgb(110, 118, 129);
            gbSerial.Controls.Add(lblHint);

            GroupBox gbRun = new GroupBox();
            gbRun.Text = "代理服务";
            gbRun.SetBounds(14, 114, 752, 110);
            Controls.Add(gbRun);

            btnStart = MakeButton("启动代理", 14, 26, 120, 36);
            btnStart.BackColor = Color.FromArgb(31, 111, 235);
            btnStart.ForeColor = Color.White;
            btnStart.FlatStyle = FlatStyle.Flat;
            btnStart.FlatAppearance.BorderSize = 0;
            btnStart.Font = new Font("Microsoft YaHei", 10F, FontStyle.Bold);
            btnStart.Click += delegate { DoStart(); };
            gbRun.Controls.Add(btnStart);

            btnStop = MakeButton("停止代理", 146, 26, 120, 36);
            btnStop.BackColor = Color.FromArgb(218, 54, 51);
            btnStop.ForeColor = Color.White;
            btnStop.FlatStyle = FlatStyle.Flat;
            btnStop.FlatAppearance.BorderSize = 0;
            btnStop.Font = new Font("Microsoft YaHei", 10F, FontStyle.Bold);
            btnStop.Click += delegate { DoStop(); };
            gbRun.Controls.Add(btnStop);

            lblState = MakeLabel("未运行", 286, 30);
            lblState.Font = new Font("Microsoft YaHei", 11F, FontStyle.Bold);
            lblState.AutoSize = true;
            gbRun.Controls.Add(lblState);

            lblInfo = MakeLabel("", 286, 54);
            lblInfo.AutoSize = true;
            lblInfo.ForeColor = Color.FromArgb(90, 98, 108);
            gbRun.Controls.Add(lblInfo);

            btnWeb = MakeButton("打开监控页", 286, 74, 110, 26);
            btnWeb.Click += delegate { OpenWeb(); };
            gbRun.Controls.Add(btnWeb);

            btnCopy = MakeButton("复制连接地址", 404, 74, 110, 26);
            btnCopy.Click += delegate { Clipboard.SetText(Endpoints()); };
            gbRun.Controls.Add(btnCopy);

            btnLog = MakeButton("打开日志", 522, 74, 90, 26);
            btnLog.Click += delegate { Process.Start("notepad.exe", Paths.Log); };
            gbRun.Controls.Add(btnLog);

            GroupBox gbLog = new GroupBox();
            gbLog.Text = "监视";
            gbLog.SetBounds(14, 232, 752, 352);
            Controls.Add(gbLog);

            tabs = new TabControl();
            tabs.Dock = DockStyle.Fill;
            tabs.Font = new Font("Microsoft YaHei", 9F);

            TabPage pageData = new TabPage("串口数据");
            Panel dataBar = new Panel();
            dataBar.Dock = DockStyle.Top;
            dataBar.Height = 28;
            chkHexData = new CheckBox();
            chkHexData.Text = "HEX";
            chkHexData.SetBounds(6, 5, 60, 20);
            chkHexData.Checked = false;
            chkHexData.CheckedChanged += delegate { txtData.Clear(); };
            dataBar.Controls.Add(chkHexData);
            btnClearData = MakeButton("清空", 70, 3, 56, 22);
            btnClearData.Click += delegate { txtData.Clear(); };
            dataBar.Controls.Add(btnClearData);
            chkEcho = new CheckBox();
            chkEcho.Text = "本地回显";
            chkEcho.SetBounds(130, 5, 80, 20);
            chkEcho.Checked = false;
            dataBar.Controls.Add(chkEcho);

            chkShowTx = new CheckBox();
            chkShowTx.Text = "显示 TX";
            chkShowTx.SetBounds(214, 5, 80, 20);
            chkShowTx.Checked = false;
            dataBar.Controls.Add(chkShowTx);

            lblTap = new Label();
            lblTap.Text = "未连接";
            lblTap.AutoSize = true;
            lblTap.Location = new Point(300, 7);
            lblTap.ForeColor = Color.FromArgb(150, 156, 166);
            dataBar.Controls.Add(lblTap);

            Panel sendBar = new Panel();
            sendBar.Dock = DockStyle.Bottom;
            sendBar.Height = 36;
            sendBar.Padding = new Padding(4, 5, 4, 4);

            Panel sendRight = new Panel();
            sendRight.Dock = DockStyle.Right;
            sendRight.Width = 500;

            btnSendData = MakeButton("发送", 4, 2, 56, 24);
            btnSendData.Click += delegate { SendFromPanel(); };
            sendRight.Controls.Add(btnSendData);

            chkCrlfSend = new CheckBox();
            chkCrlfSend.Text = "+CRLF";
            chkCrlfSend.SetBounds(66, 4, 68, 20);
            chkCrlfSend.Checked = true;
            sendRight.Controls.Add(chkCrlfSend);

            chkHexSend = new CheckBox();
            chkHexSend.Text = "HEX";
            chkHexSend.SetBounds(136, 4, 56, 20);
            sendRight.Controls.Add(chkHexSend);

            btnDirect = MakeButton("直通", 196, 2, 72, 24);
            btnDirect.Click += delegate
            {
                directMode = !directMode;
                btnDirect.BackColor = directMode ? Color.FromArgb(31, 111, 235) : SystemColors.Control;
                btnDirect.ForeColor = directMode ? Color.White : SystemColors.ControlText;
                txtSend.Text = "";
                txtSend.BackColor = directMode ? Color.FromArgb(232, 245, 233) : SystemColors.Window;
                txtSend.Focus();
            };
            sendRight.Controls.Add(btnDirect);

            string[] quick = new string[] { "Ctrl+C", "Ctrl+D", "Esc", "Tab" };
            int qx = 280;
            foreach (string label in quick)
            {
                Button qb = MakeButton(label, qx, 2, 50, 24);
                string cap = label;
                qb.Click += delegate { SendQuick(cap); };
                sendRight.Controls.Add(qb);
                qx += 54;
            }

            txtSend = new TextBox();
            txtSend.Dock = DockStyle.Fill;
            txtSend.Font = new Font("Consolas", 9F);
            txtSend.KeyDown += TxtSend_KeyDown;
            txtSend.KeyPress += TxtSend_KeyPress;
            txtSend.Enter += delegate { if (directMode) txtSend.Text = ""; };

            sendBar.Controls.Add(txtSend);
            sendBar.Controls.Add(sendRight);

            txtData = new TextBox();
            txtData.Multiline = true;
            txtData.ReadOnly = true;
            txtData.ScrollBars = ScrollBars.Vertical;
            txtData.Dock = DockStyle.Fill;
            txtData.BackColor = Color.FromArgb(17, 22, 29);
            txtData.ForeColor = Color.FromArgb(201, 209, 217);
            txtData.Font = new Font("Consolas", 9F);
            txtData.BorderStyle = BorderStyle.None;
            txtData.WordWrap = true;
            pageData.Controls.Add(txtData);
            pageData.Controls.Add(dataBar);
            pageData.Controls.Add(sendBar);

            TabPage pageLog = new TabPage("运行日志");
            txtLog = new TextBox();
            txtLog.Multiline = true;
            txtLog.ReadOnly = true;
            txtLog.ScrollBars = ScrollBars.Vertical;
            txtLog.Dock = DockStyle.Fill;
            txtLog.BackColor = Color.FromArgb(17, 22, 29);
            txtLog.ForeColor = Color.FromArgb(201, 209, 217);
            txtLog.Font = new Font("Consolas", 9F);
            txtLog.BorderStyle = BorderStyle.None;
            pageLog.Controls.Add(txtLog);

            tabs.TabPages.Add(pageData);
            tabs.TabPages.Add(pageLog);
            gbLog.Controls.Add(tabs);

            // --- resize behaviour ---
            gbSerial.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            gbRun.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            gbLog.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            foreach (Control c in gbSerial.Controls)
            {
                if (c.Left >= 520) c.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            }
            foreach (Control c in gbRun.Controls)
            {
                if (c.Left >= 280 && c.Top >= 60) c.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            }
        }

        private static Label MakeLabel(string text, int x, int y)
        {
            Label l = new Label();
            l.Text = text;
            l.Location = new Point(x, y);
            l.AutoSize = true;
            return l;
        }

        private static ComboBox MakeCombo(int x, int y, int w, bool editable)
        {
            ComboBox c = new ComboBox();
            c.SetBounds(x, y, w, 24);
            c.DropDownStyle = editable ? ComboBoxStyle.DropDown : ComboBoxStyle.DropDownList;
            c.FlatStyle = FlatStyle.System;
            return c;
        }

        private static Button MakeButton(string text, int x, int y, int w, int h)
        {
            Button b = new Button();
            b.Text = text;
            b.SetBounds(x, y, w, h);
            b.FlatStyle = FlatStyle.System;
            return b;
        }

        private void RefreshPorts()
        {
            string cur = cmbPort.Text;
            string[] names = System.IO.Ports.SerialPort.GetPortNames();
            Array.Sort(names, StringComparer.OrdinalIgnoreCase);
            cmbPort.Items.Clear();
            foreach (string n in names) cmbPort.Items.Add(n);
            if (!string.IsNullOrEmpty(cur) && !cmbPort.Items.Contains(cur)) cmbPort.Items.Add(cur);
            if (!string.IsNullOrEmpty(cur)) cmbPort.Text = cur;
            else if (cmbPort.Items.Count > 0) cmbPort.SelectedIndex = 0;
        }

        private void LoadSettingsIntoUi()
        {
            Proxy.Settings s = Proxy.LoadSettings();
            cmbPort.Text = s.Port;
            cmbBaud.Text = s.Baud;
            cmbData.SelectedItem = s.Data; if (cmbData.SelectedIndex < 0) cmbData.Text = "8";
            cmbParity.SelectedIndex = s.Parity == "o" ? 1 : (s.Parity == "e" ? 2 : (s.Parity == "m" ? 3 : (s.Parity == "s" ? 4 : 0)));
            cmbStop.SelectedIndex = s.Stop == "2" ? 2 : (s.Stop == "1.5" ? 1 : 0);
            cmbFlow.SelectedIndex = s.Flow == "cts" ? 1 : 0;
        }

        private Proxy.Settings ReadUi()
        {
            Proxy.Settings s = new Proxy.Settings();
            s.Port = (cmbPort.Text ?? "").Trim();
            s.Baud = (cmbBaud.Text ?? "").Trim();
            if (s.Baud.Length == 0) s.Baud = "115200";
            s.Data = cmbData.SelectedItem == null ? "8" : cmbData.SelectedItem.ToString();
            s.Parity = cmbParity.SelectedIndex == 1 ? "o" : cmbParity.SelectedIndex == 2 ? "e" :
                       cmbParity.SelectedIndex == 3 ? "m" : cmbParity.SelectedIndex == 4 ? "s" : "n";
            s.Stop = cmbStop.SelectedItem == null ? "1" : cmbStop.SelectedItem.ToString();
            s.Flow = cmbFlow.SelectedIndex == 1 ? "cts" : "none";
            return s;
        }

        private string Endpoints()
        {
            string ip = LocalIp();
            return "TCP: " + ip + ":" + Proxy.TcpPort + "    WEB: http://" + ip + ":" + Proxy.WebPort + "/";
        }

        private static string LocalIp()
        {
            try
            {
                foreach (IPAddress a in Dns.GetHostAddresses(Dns.GetHostName()))
                {
                    if (a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a)) return a.ToString();
                }
            }
            catch { }
            return "127.0.0.1";
        }

        private void DoStart()
        {
            Proxy.Settings s = ReadUi();
            if (s.Port.Length == 0) { MessageBox.Show("请选择串口", "SerialHub"); return; }
            long startLen = FileLength(Paths.Log);
            Cursor = Cursors.WaitCursor;
            string err;
            try { err = Proxy.Start(s); }
            finally { Cursor = Cursors.Default; }
            if (err != null)
            {
                MessageBox.Show(err, "启动失败", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            else
            {
                txtLog.Clear();
                logPos = startLen;
                AppendLog("=== 已启动: " + s.Desc() + " ===");
            }
            UpdateState();
        }

        private void DoStop()
        {
            Proxy.Stop();
            AppendLog("=== proxy stopped, " + ReadUi().Port + " released ===");
            UpdateState();
        }

        private void OpenWeb()
        {
            try { Process.Start("http://127.0.0.1:" + Proxy.WebPort + "/"); }
            catch (Exception ex) { MessageBox.Show(ex.Message); }
        }

        private static bool IsNoise(string line)
        {
            return line.Contains("Route data") || line.Contains("Route flow control") ||
                   line.Contains("No route for") || line.Contains("ERR Write lost") ||
                   line.Contains("ERROR 64") || line.Contains("ErrReadOverlapped") ||
                   line.Contains("ReadFileEx");
        }

        private void AppendLog(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            foreach (string raw in text.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string line = raw.TrimEnd();
                if (line.Length == 0 || IsNoise(line)) continue;
                txtLog.AppendText(line + "\r\n");
            }
            if (txtLog.Lines.Length > 900)
            {
                string[] all = txtLog.Lines;
                txtLog.Text = string.Join("\r\n", all, all.Length - 600, 600);
                txtLog.SelectionStart = txtLog.TextLength;
                txtLog.ScrollToCaret();
            }
        }

        private static int ClientCount()
        {
            int n = 0;
            try
            {
                foreach (TcpConnectionInformation c in IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpConnections())
                {
                    if (c.State == TcpState.Established && c.LocalEndPoint.Port == Proxy.TcpPort) n++;
                }
            }
            catch { }
            return n;
        }

        private void OnTick()
        {
            UpdateState();
            try
            {
                long len = FileLength(Paths.Log);
                if (len < logPos) logPos = 0;
                if (len > logPos)
                {
                    using (FileStream fs = new FileStream(Paths.Log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    {
                        fs.Seek(logPos, SeekOrigin.Begin);
                        byte[] buf = new byte[len - logPos];
                        int n = fs.Read(buf, 0, buf.Length);
                        logPos = fs.Position;
                        string s = Encoding.UTF8.GetString(buf, 0, n);
                        if (s.Length > 0) AppendLog(s.TrimEnd());
                    }
                }
            }
            catch { }
        }

        private void StartTap()
        {
            if (tapRun) return;
            tapRun = true;
            tapThread = new Thread(TapLoop);
            tapThread.IsBackground = true;
            tapThread.Start();
        }

        private void StopTap()
        {
            if (!tapRun) return;
            tapRun = false;
            try { if (tap != null) tap.Close(); } catch { }
            tap = null;
            SetTapLabel("未连接", false);
        }

        private void SetTapLabel(string text, bool ok)
        {
            try
            {
                if (lblTap == null || lblTap.IsDisposed) return;
                lblTap.Text = text;
                lblTap.ForeColor = ok ? Color.FromArgb(35, 134, 54) : Color.FromArgb(150, 156, 166);
            }
            catch { }
        }

        private void TapLoop()
        {
            // Subscribe to the web gateway's SSE stream: it labels RX (serial) and
            // TX (writes from any client), so the panel can show serial data only.
            while (tapRun)
            {
                TcpClient c = null;
                try
                {
                    c = new TcpClient();
                    c.NoDelay = true;
                    c.Connect(IPAddress.Loopback, Proxy.WebPort);
                    tap = c;
                    NetworkStream s = c.GetStream();
                    s.ReadTimeout = 700;

                    string req = "GET /api/stream HTTP/1.1\r\nHost: 127.0.0.1\r\n" +
                                 "Accept: text/event-stream\r\nConnection: keep-alive\r\n\r\n";
                    byte[] rb = Encoding.ASCII.GetBytes(req);
                    s.Write(rb, 0, rb.Length);
                    s.Flush();

                    StringBuilder head = new StringBuilder();
                    while (true)
                    {
                        int hb;
                        try { hb = s.ReadByte(); }
                        catch (IOException) { continue; }
                        if (hb < 0) throw new IOException("closed by server");
                        head.Append((char)hb);
                        if (head.Length >= 4 && head.ToString().EndsWith("\r\n\r\n")) break;
                        if (head.Length > 8192) throw new IOException("bad response header");
                    }
                    tapConnected = true;

                    StringBuilder line = new StringBuilder();
                    string ev = "";
                    while (tapRun)
                    {
                        int b;
                        try { b = s.ReadByte(); }
                        catch (IOException) { continue; }        // read timeout
                        if (b < 0) break;
                        if (b == '\n')
                        {
                            string ln = line.ToString().TrimEnd('\r');
                            line.Clear();
                            if (ln.Length == 0) { ev = ""; continue; }
                            if (ln.StartsWith("event: ")) { ev = ln.Substring(7).Trim(); }
                            else if (ln.StartsWith("data: "))
                            {
                                byte[] data;
                                try { data = Convert.FromBase64String(ln.Substring(6)); }
                                catch { continue; }
                                bool isTx = (ev == "tx");
                                if (isTx && !(chkShowTx != null && chkShowTx.Checked)) continue;
                                byte[] copy = data;
                                bool tx = isTx;
                                try { BeginInvoke(new Action(delegate { AppendData(copy, tx); })); } catch { }
                            }
                            continue;
                        }
                        if (line.Length < 65536) line.Append((char)b);
                    }
                }
                catch { }
                finally
                {
                    try { if (c != null) c.Close(); } catch { }
                    tap = null;
                    tapConnected = false;
                }
                if (!tapRun) break;
                try { BeginInvoke(new Action(delegate { SetTapLabel("重连中…", false); })); } catch { }
                Thread.Sleep(800);
            }
        }
        private static byte[] HexToBytes(string s)
        {
            StringBuilder sb = new StringBuilder();
            foreach (char c in s) if (Uri.IsHexDigit(c)) sb.Append(c);
            string hex = sb.ToString();
            if (hex.Length % 2 != 0) hex = hex.Substring(0, hex.Length - 1);
            byte[] b = new byte[hex.Length / 2];
            for (int i = 0; i < b.Length; i++) b[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
            return b;
        }

        private void SendQuick(string what)
        {
            switch (what)
            {
                case "Ctrl+C": TapWrite(new byte[] { 3 }); break;
                case "Ctrl+D": TapWrite(new byte[] { 4 }); break;
                case "Esc":    TapWrite(new byte[] { 27 }); break;
                case "Tab":    TapWrite(new byte[] { 9 }); break;
            }
        }

        private void TxtSend_KeyDown(object sender, KeyEventArgs e)
        {
            if (!directMode) return;

            byte[] data = null;
            if (e.Control && e.KeyCode >= Keys.A && e.KeyCode <= Keys.Z)
            {
                data = new byte[] { (byte)(e.KeyCode - Keys.A + 1) };      // Ctrl+A..Z -> 0x01..0x1A
            }
            else
            {
                switch (e.KeyCode)
                {
                    case Keys.Enter:  data = new byte[] { 13 }; break;
                    case Keys.Back:   data = new byte[] { 127 }; break;
                    case Keys.Tab:    data = new byte[] { 9 }; break;
                    case Keys.Escape: data = new byte[] { 27 }; break;
                    case Keys.Up:     data = new byte[] { 27, 91, 65 }; break;
                    case Keys.Down:   data = new byte[] { 27, 91, 66 }; break;
                    case Keys.Right:  data = new byte[] { 27, 91, 67 }; break;
                    case Keys.Left:   data = new byte[] { 27, 91, 68 }; break;
                    case Keys.Home:   data = new byte[] { 27, 91, 72 }; break;
                    case Keys.End:    data = new byte[] { 27, 91, 70 }; break;
                    case Keys.Insert: data = new byte[] { 27, 91, 50, 126 }; break;
                    case Keys.Delete: data = new byte[] { 27, 91, 51, 126 }; break;
                }
            }
            if (data != null)
            {
                TapWrite(data);
                txtSend.Clear();
                e.SuppressKeyPress = true;
                e.Handled = true;
            }
        }

        private void TxtSend_KeyPress(object sender, KeyPressEventArgs e)
        {
            if (!directMode) return;
            if (e.KeyChar < 32) return;                 // control keys are handled in KeyDown
            TapWrite(Encoding.UTF8.GetBytes(e.KeyChar.ToString()));
            txtSend.Clear();
            e.Handled = true;
        }
        private void SendFromPanel()
        {
            if (txtSend == null) return;
            string text = txtSend.Text;
            if (string.IsNullOrEmpty(text)) return;
            byte[] data;
            if (chkHexSend != null && chkHexSend.Checked) data = HexToBytes(text);
            else
            {
                string payload = text;
                if (chkCrlfSend == null || chkCrlfSend.Checked) payload += "\r\n";
                data = Encoding.UTF8.GetBytes(payload);
            }
            if (TapWrite(data)) txtSend.Clear();
        }

        private bool TapWrite(byte[] data)
        {
            // writes go through the HTTP API so that the gateway puts them on the bus
            if (!tapConnected)
            {
                SetTapLabel("未连接，无法发送", false);
                return false;
            }
            try
            {
                string hex = BitConverter.ToString(data).Replace("-", "");
                string body = "{\"data\":\"" + hex + "\",\"encoding\":\"hex\"}";
                byte[] payload = Encoding.UTF8.GetBytes(body);
                var req = (System.Net.HttpWebRequest)System.Net.WebRequest.Create(
                    "http://127.0.0.1:" + Proxy.WebPort + "/api/send");
                req.Method = "POST";
                req.ContentType = "application/json";
                req.Proxy = null;
                req.Timeout = 4000;
                req.ContentLength = payload.Length;
                using (var st = req.GetRequestStream()) st.Write(payload, 0, payload.Length);
                using (var resp = req.GetResponse()) { }
                if (chkEcho != null && chkEcho.Checked) AppendData(data, true);
                return true;
            }
            catch (Exception ex)
            {
                SetTapLabel("发送失败: " + ex.Message, false);
                return false;
            }
        }

        private void AppendData(byte[] b)
        {
            AppendData(b, false);
        }

        private void AppendData(byte[] b, bool isTx)
        {
            if (txtData == null || txtData.IsDisposed) return;
            StringBuilder sb = new StringBuilder();
            if (chkHexData != null && chkHexData.Checked)
            {
                for (int i = 0; i < b.Length; i++) sb.Append(b[i].ToString("X2")).Append(' ');
                sb.Append("\r\n");
            }
            else
            {
                for (int i = 0; i < b.Length; i++)
                {
                    byte x = b[i];
                    if (x == 13) continue;
                    if (x == 10) { sb.Append("\r\n"); continue; }
                    if (x == 9) { sb.Append('\t'); continue; }
                    if (x >= 32 && x < 127) sb.Append((char)x);
                    else sb.Append('.');
                }
            }
            txtData.AppendText(sb.ToString());
            if (txtData.TextLength > 200000)
            {
                txtData.Text = txtData.Text.Substring(txtData.TextLength - 150000);
            }
            txtData.SelectionStart = txtData.TextLength;
            txtData.ScrollToCaret();
        }

        private void UpdateState()
        {
            bool run = Proxy.Running;
            btnStart.Enabled = !run;
            btnStop.Enabled = run;
            cmbPort.Enabled = !run;
            cmbBaud.Enabled = !run;
            cmbData.Enabled = !run;
            cmbParity.Enabled = !run;
            cmbStop.Enabled = !run;
            cmbFlow.Enabled = !run;
            btnRefresh.Enabled = !run;
            btnWeb.Enabled = run && Proxy.WebRunning;

            if (run)
            {
                StartTap();
                SetTapLabel(tapConnected ? "已连接 · 实时显示收发" : "连接中…", tapConnected);
            }
            else StopTap();

            btnStop.BackColor = run ? Color.FromArgb(218, 54, 51) : Color.FromArgb(232, 234, 237);
            btnStop.ForeColor = run ? Color.White : Color.FromArgb(160, 166, 175);
            btnStart.BackColor = run ? Color.FromArgb(232, 234, 237) : Color.FromArgb(31, 111, 235);
            btnStart.ForeColor = run ? Color.FromArgb(160, 166, 175) : Color.White;

            if (run)
            {
                lblState.Text = "运行中 · PID " + Proxy.HubPid + " · 客户端 " + ClientCount();
                lblState.ForeColor = Color.FromArgb(35, 134, 54);
                lblInfo.Text = Endpoints();
            }
            else
            {
                lblState.Text = "未运行";
                lblState.ForeColor = Color.FromArgb(110, 118, 129);
                lblInfo.Text = "串口空闲，本地软件可直接使用";
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (Proxy.Running)
            {
                DialogResult r = MessageBox.Show(
                    "代理正在运行，退出会停止代理并释放串口。确定退出吗？",
                    "SerialHub", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (r != DialogResult.Yes) { e.Cancel = true; return; }
                Proxy.Stop();
            }
            StopTap();
            base.OnFormClosing(e);
        }
    }

    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            if (args.Length > 0)
            {
                string cmd = args[0].ToLowerInvariant();
                if (cmd == "--stop") { Proxy.Stop(); Environment.Exit(0); }
                if (cmd == "--start")
                {
                    Proxy.Settings s = Proxy.LoadSettings();
                    for (int i = 1; i + 1 < args.Length; i += 2)
                    {
                        if (args[i] == "--port") s.Port = args[i + 1];
                        else if (args[i] == "--baud") s.Baud = args[i + 1];
                    }
                    string err = Proxy.Start(s);
                    Environment.Exit(err == null ? 0 : 2);
                }
                if (cmd == "--status")
                {
                    Environment.Exit(Proxy.Running ? 0 : 1);
                }
                return;
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            bool isNew;
            using (Mutex single = new Mutex(true, "SerialHub.ControlPanel.SingleInstance", out isNew))
            {
                if (!isNew)
                {
                    MessageBox.Show("SerialHub 控制面板已经在运行了。", "SerialHub",
                        MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                Application.Run(new MainForm());
                GC.KeepAlive(single);
            }
        }
    }
}
