using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace SerialHubUi
{
    internal class MainForm : Form
    {
        private readonly List<Profile> profiles;
        private readonly Dictionary<string, ProfileRunner> runners = new Dictionary<string, ProfileRunner>();
        private readonly HashSet<string> wanted = new HashSet<string>();
        private readonly Dictionary<string, int> restarts = new Dictionary<string, int>();
        private readonly Dictionary<string, DateTime> nextTry = new Dictionary<string, DateTime>();
        private readonly Dictionary<string, string> lastError = new Dictionary<string, string>();
        private readonly Dictionary<string, string> traffic = new Dictionary<string, string>();
        private readonly object idleGate = new object();
        private readonly Dictionary<string, int> idleSecs = new Dictionary<string, int>();
        private readonly HashSet<string> silentWarned = new HashSet<string>();
        private readonly Dictionary<string, DateTime> healthySince = new Dictionary<string, DateTime>();
        private readonly HashSet<string> missingWarned = new HashSet<string>();
        private volatile bool trafficBusy;
        private NotifyIcon tray;
        private bool exitRequested;
        private DateTime lastTrafficPoll = DateTime.MinValue;

        private ListView list;

        private Button btnStartSel, btnStopSel, btnRestart, btnStartAll, btnStopAll, btnAdd, btnDel, btnEdit;
        private Label lblSummary, lblUrl;
        private Button btnCopyUrl, btnOpenUrl;
        private Label lblHint, lblTap;
        private GroupBox gbMon;
        private TextBox txtActions;
        private sealed class LogChunk { public DateTime At; public byte[] Data; }
        private readonly Queue<LogChunk> logChunks = new Queue<LogChunk>();
        private readonly object rxGate = new object();
        private readonly List<byte[]> rxPending = new List<byte[]>();
        private bool rxFlushQueued;
        private Button btnPauseDisplay;
        private TextBox txtFilter;
        private Label lblMatch;
        private bool displayPaused;
        private CheckBox chkHex;
        private CheckBox chkSendHex;
        private TextBox txtHex;
        private bool hexMode;
        private long hexOffset;
        private int hexLen;
        private readonly byte[] hexBuf = new byte[16];
        private const int HexViewBytes = 512 * 1024;
        private const int HexTextLimit = 2500000;
        private long logBytes;
        private const long LogLimit = 8L * 1024 * 1024;
        private Button btnExportLog;
        private TabPage pageActions;
        private TabControl tabs;
        private TermView termView;
        private Panel termScrollPanel;
        private TextBox txtLogBox, txtSend;
        private CheckBox chkEcho, chkShowTx, chkBs08;
        private ToolTip tips;
        private TermScreen screen;

        private TcpClient tap;
        private Thread tapThread;
        private volatile bool tapRun;
        private volatile int tapWebPort;
        private int tapGeneration;
        private readonly object tapGate = new object();
        private readonly object tapWriteLock = new object();

        private System.Windows.Forms.Timer timer;
        private long logPos;
        private string logPath;

        public MainForm()
        {
            profiles = ProfileStore.Load();
            ApplyAnsiPalette();

            Text = "SerialHub 多串口代理 v" + Paths.Version + (Paths.Build.Length > 0 ? "  ·  build " + Paths.Build : "");
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.Sizable;
            MaximizeBox = true;
            MinimumSize = new Size(940, 660);
            ClientSize = new Size(980, 720);
            Font = new Font("Microsoft YaHei", 9F);
            BackColor = Color.FromArgb(248, 249, 251);

            BuildUi();
            KeyPreview = true;
            KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.Control && e.Shift && e.KeyCode == Keys.C) { CopySelectedUrl(); e.Handled = true; }
                else if (e.Control && e.Shift && e.KeyCode == Keys.O) { OpenSelectedWeb(); e.Handled = true; }
            };
            SaveProfiles();
            RefreshList(0);
            LoadSelected();
            WritePortsJson();

            timer = new System.Windows.Forms.Timer();
            timer.Interval = 1000;
            timer.Tick += delegate { OnTick(); };
            timer.Start();
        }

        private static void ApplyAnsiPalette()
        {
            var pal = new Color[16];
            for (int i = 0; i < 16; i++)
            {
                string h = HubConfig.AnsiHex[i];
                if (string.IsNullOrEmpty(h)) h = HubConfig.DefaultAnsiHex[i];
                HubConfig.AnsiHex[i] = h;              // 空值填默认，保存时落盘便于用户编辑
                pal[i] = TermScreen.ParseHexColor(h, TermScreen.DefaultAnsiPalette[i]);
            }
            TermScreen.SetAnsiPalette(pal);
        }

        // ---------------------------------------------------------------- ui

        private void BuildUi()
        {
            var gbList = new GroupBox();
            gbList.Text = "串口端口（每个端口一行，各自独立的 TCP / Web 端口）";
            gbList.SetBounds(12, 8, 956, 206);
            gbList.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            Controls.Add(gbList);

            list = new ListView();
            list.View = View.Details;
            list.FullRowSelect = true;
            list.HideSelection = false;
            list.MultiSelect = false;
            list.SetBounds(10, 22, 812, 172);
            list.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            list.Columns.Add("名称", 100);
            list.Columns.Add("串口", 80);
            list.Columns.Add("波特率", 70);
            list.Columns.Add("TCP", 60);
            list.Columns.Add("Web", 60);
            list.Columns.Add("状态", 430);
            list.SelectedIndexChanged += delegate { LoadSelected(); };
            list.DoubleClick += delegate { OpenSelectedWeb(); };
            gbList.Controls.Add(list);

            int bx = 830, by = 22;
            btnStartSel = MiniButton(gbList, "启动选中", bx, by, 112, 24);
            btnStartSel.Click += delegate { StartSelected(); };
            btnStopSel = MiniButton(gbList, "停止选中", bx, by + 26, 112, 24);
            btnStopSel.Click += delegate { StopSelected(); };
            btnRestart = MiniButton(gbList, "重启选中", bx, by + 52, 112, 24);
            btnRestart.Click += delegate { RestartSelected(); };
            btnStartAll = MiniButton(gbList, "全部启动", bx, by + 78, 112, 24);
            btnStartAll.Click += delegate { StartAll(); };
            btnStopAll = MiniButton(gbList, "全部停止", bx, by + 104, 112, 24);
            btnStopAll.Click += delegate { StopAll(); };
            btnAdd = MiniButton(gbList, "新增", bx, by + 130, 52, 24);
            btnAdd.Click += delegate { AddProfile(); };
            btnDel = MiniButton(gbList, "删除", bx + 58, by + 130, 54, 24);
            btnDel.Click += delegate { RemoveProfile(); };

            var gbSet = new GroupBox();
            gbSet.Text = "选中端口的设置";
            gbSet.SetBounds(12, 222, 956, 118);
            gbSet.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            Controls.Add(gbSet);

            lblSummary = new Label();
            lblSummary.SetBounds(16, 22, 660, 26);
            lblSummary.Font = new Font("Consolas", 10F);
            lblSummary.ForeColor = Color.FromArgb(32, 38, 46);
            lblSummary.Text = "-";
            gbSet.Controls.Add(lblSummary);

            btnEdit = MakeButton("编辑端口…", 690, 20, 110, 30);
            btnEdit.Click += delegate { EditSelected(); };
            gbSet.Controls.Add(btnEdit);

            lblUrl = new Label();
            lblUrl.SetBounds(16, 58, 560, 22);
            lblUrl.Font = new Font("Consolas", 9.5F);
            lblUrl.ForeColor = Color.FromArgb(31, 111, 235);
            lblUrl.Text = "-";
            lblUrl.AutoEllipsis = true;
            lblUrl.Cursor = Cursors.Hand;
            lblUrl.Click += delegate { OpenSelectedWeb(); };
            gbSet.Controls.Add(lblUrl);

            btnCopyUrl = MakeButton("复制地址", 600, 56, 90, 26);
            btnCopyUrl.Click += delegate { CopySelectedUrl(); };
            gbSet.Controls.Add(btnCopyUrl);
            btnCopyUrl.BringToFront();

            btnOpenUrl = MakeButton("打开", 696, 56, 90, 26);
            btnOpenUrl.Click += delegate { OpenSelectedWeb(); };
            gbSet.Controls.Add(btnOpenUrl);
            btnOpenUrl.BringToFront();

            lblHint = MakeLabel("", 16, 88);
            lblHint.AutoSize = false;
            lblHint.SetBounds(16, 86, 920, 20);
            lblHint.ForeColor = Color.FromArgb(110, 118, 129);
            gbSet.Controls.Add(lblHint);

            gbMon = new GroupBox();
            gbMon.Text = "监视";
            gbMon.SetBounds(12, 346, 956, 366);
            gbMon.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            Controls.Add(gbMon);

            tabs = new TabControl();
            tabs.Dock = DockStyle.Fill;

            var pageData = new TabPage("串口数据");
            var dataBar = new Panel();
            dataBar.Dock = DockStyle.Top;
            dataBar.Height = 28;

            chkEcho = new CheckBox();
            chkEcho.Text = "本地回显";
            chkEcho.SetBounds(6, 5, 80, 20);
            dataBar.Controls.Add(chkEcho);

            chkShowTx = new CheckBox();
            chkShowTx.Text = "显示 TX";
            chkShowTx.SetBounds(92, 5, 80, 20);
            dataBar.Controls.Add(chkShowTx);

            chkBs08 = new CheckBox();
            chkBs08.Text = "BS=08";
            chkBs08.SetBounds(178, 5, 76, 20);
            dataBar.Controls.Add(chkBs08);

            chkHex = new CheckBox();
            chkHex.Text = "HEX";
            chkHex.AutoSize = true;
            chkHex.Location = new Point(262, 5);
            chkHex.CheckedChanged += delegate { SetHexMode(chkHex.Checked); };
            dataBar.Controls.Add(chkHex);
            chkHex.BringToFront();

            lblTap = new Label();
            lblTap.Text = "未连接";
            lblTap.AutoSize = true;
            lblTap.Location = new Point(342, 7);
            lblTap.ForeColor = Color.FromArgb(150, 156, 166);
            dataBar.Controls.Add(lblTap);

            var btnClear = MakeButton("清空", 456, 3, 56, 22);
            btnClear.Click += delegate { if (screen != null) screen.Clear(); if (txtHex != null) txtHex.Clear(); hexOffset = 0; hexLen = 0; UpdateTermExtent(true); logChunks.Clear(); logBytes = 0; Action("清空数据", "屏幕与导出缓冲"); };
            dataBar.Controls.Add(btnClear);

            btnExportLog = MakeButton("导出日志…", 518, 3, 92, 22);
            btnExportLog.Click += delegate { ExportLog(); };
            dataBar.Controls.Add(btnExportLog);

            btnPauseDisplay = MakeButton("暂停显示", 616, 3, 82, 22);
            btnPauseDisplay.Click += delegate { ToggleDisplayPause(); };
            dataBar.Controls.Add(btnPauseDisplay);

            var lblFilter = MakeLabel("过滤", 706, 6);
            lblFilter.AutoSize = true;
            dataBar.Controls.Add(lblFilter);

            txtFilter = new TextBox();
            txtFilter.SetBounds(742, 4, 150, 20);
            txtFilter.TextChanged += delegate { UpdateMatchLabel(); };
            dataBar.Controls.Add(txtFilter);

            lblMatch = new Label();
            lblMatch.SetBounds(898, 6, 46, 18);
            lblMatch.ForeColor = Color.FromArgb(110, 118, 129);
            dataBar.Controls.Add(lblMatch);

            var sendBar = new Panel();
            sendBar.Dock = DockStyle.Bottom;
            sendBar.Height = 36;
            sendBar.Padding = new Padding(4, 5, 4, 4);

            var sendRight = new Panel();
            sendRight.Dock = DockStyle.Right;
            sendRight.Width = 430;
            string[] quick = new string[] { "Ctrl+C", "Ctrl+D", "Esc", "Tab", "BS", "↑", "↓", "Enter" };
            int qx = 4;
            foreach (string label in quick)
            {
                Button qb = MakeButton(label, qx, 2, 50, 24);
                string cap = label;
                qb.Click += delegate { SendQuick(cap); };
                sendRight.Controls.Add(qb);
                qx += 52;
            }

            var sendLeft = new Panel();
            sendLeft.Dock = DockStyle.Left;
            sendLeft.Width = 64;
            chkSendHex = new CheckBox();
            chkSendHex.Text = "HEX";
            chkSendHex.AutoSize = true;
            chkSendHex.Location = new Point(6, 9);
            chkSendHex.CheckedChanged += delegate
            {
                if (txtSend == null) return;
                txtSend.Clear();
                txtSend.BackColor = chkSendHex.Checked ? Color.FromArgb(255, 248, 225) : Color.FromArgb(232, 245, 233);
                SetTapLabel(chkSendHex.Checked ? "HEX 发送：输入如 AA 55 0D，按 Enter 发送" : "文本发送模式", tapRun);
            };
            sendLeft.Controls.Add(chkSendHex);

            txtSend = new TextBox();
            txtSend.Dock = DockStyle.Fill;
            txtSend.Font = new Font("Consolas", 9F);
            txtSend.Multiline = true;
            txtSend.AcceptsTab = true;
            txtSend.WordWrap = false;
            txtSend.ScrollBars = ScrollBars.None;
            txtSend.BackColor = Color.FromArgb(232, 245, 233);
            txtSend.KeyDown += TxtSend_KeyDown;
            txtSend.KeyPress += TxtSend_KeyPress;
            sendBar.Controls.Add(txtSend);
            sendBar.Controls.Add(sendRight);
            sendBar.Controls.Add(sendLeft);

            termScrollPanel = new Panel();
            termScrollPanel.Dock = DockStyle.Fill;
            termScrollPanel.AutoScroll = true;
            termScrollPanel.BackColor = Color.FromArgb(17, 22, 29);
            termScrollPanel.Scroll += delegate { if (termView != null) termView.Invalidate(); };
            termScrollPanel.Resize += delegate { EnsureScreen(); };

            termView = new TermView();
            termView.Font = new Font("Consolas", 9F);
            termView.Location = Point.Empty;
            termView.Cursor = Cursors.IBeam;
            termView.Click += delegate { if (txtSend != null) txtSend.Focus(); };
            termScrollPanel.Controls.Add(termView);

            txtHex = new TextBox();
            txtHex.Multiline = true;
            txtHex.ReadOnly = true;
            txtHex.WordWrap = false;
            txtHex.ScrollBars = ScrollBars.Both;
            txtHex.Dock = DockStyle.Fill;
            txtHex.Visible = false;
            txtHex.Font = new Font("Consolas", 9F);
            txtHex.BackColor = Color.FromArgb(17, 22, 29);
            txtHex.ForeColor = Color.FromArgb(201, 209, 217);
            txtHex.BorderStyle = BorderStyle.None;
            termScrollPanel.Controls.Add(txtHex);

            pageData.Controls.Add(termScrollPanel);
            pageData.Controls.Add(dataBar);
            pageData.Controls.Add(sendBar);

            var pageLog = new TabPage("运行日志");
            txtLogBox = new TextBox();
            txtLogBox.Multiline = true;
            txtLogBox.ReadOnly = true;
            txtLogBox.ScrollBars = ScrollBars.Vertical;
            txtLogBox.Dock = DockStyle.Fill;
            txtLogBox.BackColor = Color.FromArgb(17, 22, 29);
            txtLogBox.ForeColor = Color.FromArgb(201, 209, 217);
            txtLogBox.Font = new Font("Consolas", 9F);
            txtLogBox.BorderStyle = BorderStyle.None;
            pageLog.Controls.Add(txtLogBox);

            pageActions = new TabPage("操作日志");
            txtActions = new TextBox();
            txtActions.Multiline = true;
            txtActions.ReadOnly = true;
            txtActions.ScrollBars = ScrollBars.Vertical;
            txtActions.Dock = DockStyle.Fill;
            txtActions.BackColor = Color.FromArgb(17, 22, 29);
            txtActions.ForeColor = Color.FromArgb(201, 209, 217);
            txtActions.Font = new Font("Consolas", 9F);
            txtActions.BorderStyle = BorderStyle.None;
            pageActions.Controls.Add(txtActions);

            tabs.TabPages.Add(pageData);
            tabs.TabPages.Add(pageLog);
            tabs.TabPages.Add(pageActions);
            gbMon.Controls.Add(tabs);


            tips = new ToolTip();
            tips.SetToolTip(txtSend, "键盘直通：每敲一个键立即发送；Tab/方向键/Ctrl+字母 都支持");
            tips.SetToolTip(chkBs08, "Backspace 发送 0x08（勾选）或 0x7F（默认）；板卡 stty -a 看 erase 是 ^H 还是 ^?");
        }

        private static Label MakeLabel(string text, int x, int y)
        {
            var l = new Label(); l.Text = text; l.Location = new Point(x, y); l.AutoSize = true; return l;
        }

        private static ComboBox MakeCombo(int x, int y, int w, bool editable)
        {
            var c = new ComboBox();
            c.SetBounds(x, y, w, 24);
            c.DropDownStyle = editable ? ComboBoxStyle.DropDown : ComboBoxStyle.DropDownList;
            c.FlatStyle = FlatStyle.System;
            return c;
        }

        private static Button MakeButton(string text, int x, int y, int w, int h)
        {
            var b = new Button();
            b.Text = text; b.SetBounds(x, y, w, h); b.FlatStyle = FlatStyle.System;
            return b;
        }

        private static Button MiniButton(Control parent, string text, int x, int y, int w, int h)
        {
            var b = MakeButton(text, x, y, w, h);
            parent.Controls.Add(b);
            return b;
        }

        private static Button MiniButton(Control parent, string text, int x, int y, int w)
        {
            var b = MakeButton(text, x, y, w, 26);
            parent.Controls.Add(b);
            return b;
        }

        // ---------------------------------------------------------------- list

        private Profile Selected
        {
            get
            {
                if (list == null || list.SelectedIndices.Count == 0) return null;
                int i = list.SelectedIndices[0];
                return i >= 0 && i < profiles.Count ? profiles[i] : null;
            }
        }

        private void RefreshList(int select)
        {
            var presentPorts = DetectedPorts();
            var listening = HubFiles.ListeningPorts();
            list.BeginUpdate();
            list.Items.Clear();
            foreach (var p in profiles)
            {
                var it = new ListViewItem(p.Name);
                bool present = PortPresent(presentPorts, p.Port);
                it.SubItems.Add(p.Port.Length == 0 ? "(未选择)" : (present ? p.Port : p.Port + "  ⚠"));
                it.SubItems.Add(p.Baud.ToString());
                it.SubItems.Add(p.TcpPort.ToString());
                it.SubItems.Add(p.EnableWeb ? p.WebPort.ToString() : "-");
                it.SubItems.Add(StatusOf(p, listening, presentPorts));
                list.Items.Add(it);
            }
            list.EndUpdate();
            if (profiles.Count > 0)
            {
                int idx = Math.Max(0, Math.Min(select, profiles.Count - 1));
                list.Items[idx].Selected = true;
                list.Items[idx].Focused = true;
            }
        }

        private string StatusOf(Profile p, HashSet<int> listening, string[] presentPorts)
        {
            bool missing = p.Port.Length > 0 && !PortPresent(presentPorts, p.Port);
            ProfileRunner r;
            if (!runners.TryGetValue(p.Section, out r) || r == null)
            {
                string s0 = (listening != null && listening.Contains(p.TcpPort)) ? "运行中（外部启动）" : "未运行";
                if (missing) s0 = (s0 == "未运行" ? "未运行" : s0) + " · 串口 " + p.Port + " 不存在（已拔掉/未连接）";
                string err0;
                if (lastError.TryGetValue(p.Section, out err0) && !string.IsNullOrEmpty(err0)) s0 += " · " + err0;
                return s0;
            }
            if (!r.IsRunning)
            {
                string s1 = "已停止";
                if (missing) s1 += " · 串口 " + p.Port + " 不存在（已拔掉/未连接）";
                string err1;
                if (lastError.TryGetValue(p.Section, out err1) && !string.IsNullOrEmpty(err1)) s1 += " · " + err1;
                return s1;
            }
            string s = "运行中 · PID " + r.Hub.Id;
            if (r.Web != null && !r.Web.HasExited) s += " · web " + p.WebPort;
            if (missing) s += " · 串口 " + p.Port + " 已消失";
            int idle;
            lock (idleGate) idleSecs.TryGetValue(p.Section, out idle);
            if (idle >= 10) s += " · 静默 " + idle + "s";
            string err;
            if (lastError.TryGetValue(p.Section, out err) && !string.IsNullOrEmpty(err)) s += " · " + err;
            return s;
        }

        private static bool PortPresent(string[] presentPorts, string port)
        {
            return !string.IsNullOrEmpty(port) && presentPorts != null &&
                   Array.IndexOf(presentPorts, port) >= 0;
        }

        private bool IsOwnPid(int pid)
        {
            foreach (var r in runners.Values)
            {
                if (r == null) continue;
                try { if (r.Hub != null && r.Hub.Id == pid) return true; } catch { }
                try { if (r.Web != null && r.Web.Id == pid) return true; } catch { }
            }
            return false;
        }

        /// <summary>Returns a message when a TCP/Web port is already held by something other than this panel.</summary>
        private string PortConflict(Profile p)
        {
            var ports = new List<int> { p.TcpPort };
            if (p.EnableWeb && p.WebPort > 0 && p.WebPort != p.TcpPort) ports.Add(p.WebPort);
            foreach (int port in ports)
            {
                if (!IsListening(port)) continue;
                int pid = 0;
                foreach (int x in PortOwner.ListeningPids(port)) { pid = x; if (!IsOwnPid(x)) break; }
                if (pid != 0 && IsOwnPid(pid)) continue;
                string name = "其他程序";
                if (pid > 0)
                {
                    try { name = Process.GetProcessById(pid).ProcessName; } catch { }
                }
                return "端口 " + port + " 已被 " + name + (pid > 0 ? " (PID " + pid + ")" : "") + " 占用";
            }
            return null;
        }

        private static void WaitPortFree(Profile p, int timeoutMs)
        {
            var end = DateTime.Now.AddMilliseconds(timeoutMs);
            while (DateTime.Now < end)
            {
                if (!IsListening(p.TcpPort) && (!p.EnableWeb || !IsListening(p.WebPort))) return;
                System.Threading.Thread.Sleep(25);
            }
        }

        private void FailStart(Profile p, string message, bool automaticRestart)
        {
            lastError[p.Section] = message;
            healthySince.Remove(p.Section);
            Event(p.Section, "start_failed", message);
            if (automaticRestart)
            {
                wanted.Remove(p.Section);              // 明确原因后停止自动重试，避免日志风暴
                nextTry.Remove(p.Section);
            }
        }

        private static bool IsListening(int port)
        {
            try
            {
                foreach (var ep in System.Net.NetworkInformation.IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners())
                    if (ep.Port == port) return true;
            }
            catch { }
            return false;
        }

        private static string[] DetectedPorts()
        {
            try
            {
                string[] names = System.IO.Ports.SerialPort.GetPortNames();
                Array.Sort(names, StringComparer.OrdinalIgnoreCase);
                return names;
            }
            catch { return new string[0]; }
        }


        private void UpdateMonitorTitle()
        {
            if (gbMon == null) return;
            var p = Selected;
            if (p == null) { gbMon.Text = "监视"; return; }
            bool mine;
            ProfileRunner r;
            mine = runners.TryGetValue(p.Section, out r) && r != null && r.IsHealthy;
            string state = mine ? "运行中" : (IsListening(p.TcpPort) ? "运行中（外部）" : "未运行");
            gbMon.Text = "监视 · " + p.Name + "（" + (p.EnableWeb ? "http :" + p.WebPort : "无网页") + " · " + state + "）";
        }

        private void LoadSelected()
        {
            var p = Selected;
            if (p == null) { if (lblSummary != null) lblSummary.Text = "-"; return; }
            if (lblSummary != null)
                lblSummary.Text = p.Port + "    " + p.Baud + " " + p.Data + p.Parity + p.StopBits +
                                  "   流控 " + (p.Flow == "cts" ? "CTS" : "无") +
                                  "   TCP " + p.TcpPort +
                                  "   Web " + (p.EnableWeb ? p.WebPort.ToString() : "关");

            if (lblUrl != null)
            {
                string webUrl = WebUrl(p);
                lblUrl.Text = webUrl ?? "（该端口未启用网页监控，可在「编辑端口…」里设置 Web 端口）";
                lblUrl.ForeColor = webUrl != null ? Color.FromArgb(31, 111, 235) : Color.FromArgb(120, 126, 136);
            }
            SwitchTap(p);
            LoadLog(p);
            UpdateMonitorTitle();
            Action("选择端口", p.Section + " " + p.Port);
        }


        private static string Snapshot(Profile p)
        {
            return p.Port + " " + p.Baud + " " + p.Data + p.Parity + p.StopBits + " flow=" + p.Flow
                 + " tcp=" + p.TcpPort + " web=" + (p.EnableWeb ? p.WebPort.ToString() : "off");
        }

        private static string LocalIp()
        {
            try
            {
                foreach (var ni in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up) continue;
                    if (ni.NetworkInterfaceType == System.Net.NetworkInformation.NetworkInterfaceType.Loopback) continue;
                    foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                    {
                        if (ua.Address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork) continue;
                        string ip = ua.Address.ToString();
                        if (ip.StartsWith("169.254.")) continue;
                        return ip;
                    }
                }
            }
            catch { }
            return "127.0.0.1";
        }

        private static string WebUrl(Profile p)
        {
            if (p == null || !p.EnableWeb) return null;
            string url = "http://" + LocalIp() + ":" + p.WebPort + "/";
            if (!string.IsNullOrEmpty(HubConfig.Token))
                url += "?token=" + Uri.EscapeDataString(HubConfig.Token);
            return url;
        }

        private static readonly System.Text.RegularExpressions.Regex AnsiRe =
            new System.Text.RegularExpressions.Regex(@"\x1b\][^\x07\x1b]*(?:\x07|\x1b\\)|\x1b\[[0-9;?]*[ -/]*[@-~]|\x1b[@-_]",
                System.Text.RegularExpressions.RegexOptions.Compiled);

        private void ExportLog()
        {
            var p = Selected;
            if (logChunks.Count == 0)
            {
                lblHint.Text = "还没有接收到数据，先启动端口或刷新一下";
                lblHint.ForeColor = Color.FromArgb(198, 40, 40);
                return;
            }

            string autoPath = Environment.GetEnvironmentVariable("SERIALHUB_EXPORT");
            if (!string.IsNullOrEmpty(autoPath))
            {
                int mode = 1;
                int.TryParse(Environment.GetEnvironmentVariable("SERIALHUB_EXPORT_MODE") ?? "1", out mode);
                WriteLogFile(autoPath, mode, p);
                return;
            }

            var dlg = new SaveFileDialog();
            dlg.Title = "导出串口日志";
            dlg.FileName = "SerialHub-" + (p != null ? p.Name : "port") + "-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
            dlg.Filter = "文本日志 (*.log)|*.log|带时间戳 (*.log)|*.log|原始字节 (*.bin)|*.bin";
            dlg.FilterIndex = 1;
            dlg.AddExtension = true;
            if (dlg.ShowDialog(this) != DialogResult.OK) { Action("导出取消", dlg.FileName); return; }

            WriteLogFile(dlg.FileName, dlg.FilterIndex, p);
        }

        private void WriteLogFile(string path, int mode, Profile p)
        {
            try
            {
                byte[] payload;
                if (mode == 3)
                {
                    using (var ms = new MemoryStream())
                    {
                        foreach (var c in logChunks) ms.Write(c.Data, 0, c.Data.Length);
                        payload = ms.ToArray();
                    }
                    File.WriteAllBytes(path, payload);
                }
                else
                {
                    bool stamps = mode == 2;
                    var sb = new StringBuilder();
                    sb.Append("# SerialHub 串口日志").Append(Environment.NewLine);
                    sb.Append("# 端口: ").Append(p != null ? p.Desc : "?").Append(Environment.NewLine);
                    sb.Append("# 导出时间: ").Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")).Append(Environment.NewLine);
                    if (stamps) sb.Append("# 时间戳按接收批次标注").Append(Environment.NewLine);
                    sb.Append("# ----").Append(Environment.NewLine);

                    // concatenate first so lines split across chunks stay intact
                    var text = new StringBuilder();
                    var marks = new List<KeyValuePair<int, DateTime>>();
                    foreach (var c in logChunks)
                    {
                        marks.Add(new KeyValuePair<int, DateTime>(text.Length, c.At));
                        string part = AnsiRe.Replace(Encoding.UTF8.GetString(c.Data), "");
                        text.Append(part.Replace("\r\n", "\n").Replace("\r", "\n"));
                    }

                    string all = text.ToString();
                    if (!stamps) { sb.Append(all); }
                    else
                    {
                        int lineStart = 0;
                        while (lineStart <= all.Length)
                        {
                            int nl = all.IndexOf((char)10, lineStart);
                            int lineEnd = nl < 0 ? all.Length : nl;
                            string line = all.Substring(lineStart, lineEnd - lineStart);
                            if (line.Length > 0)
                            {
                                DateTime at = marks.Count > 0 ? marks[0].Value : DateTime.Now;
                                foreach (var m in marks) { if (m.Key <= lineStart) at = m.Value; else break; }
                                sb.Append(at.ToString("HH:mm:ss.fff ")).Append(line).Append(Environment.NewLine);
                            }
                            if (nl < 0) break;
                            lineStart = nl + 1;
                        }
                    }
                    payload = new UTF8Encoding(true).GetBytes(sb.ToString());
                    File.WriteAllBytes(path, payload);
                }
                lblHint.Text = "已导出 " + payload.Length + " 字节 → " + path;
                lblHint.ForeColor = Color.FromArgb(35, 134, 54);
                Action("导出日志", (p != null ? p.Section + " " : "") + payload.Length + " bytes -> " + path);
            }
            catch (Exception ex)
            {
                lblHint.Text = "导出失败：" + ex.Message;
                lblHint.ForeColor = Color.FromArgb(198, 40, 40);
                Action("导出失败", ex.Message);
            }
        }
        private void CopySelectedUrl()
        {
            var p = Selected;
            string url = WebUrl(p);
            if (url == null) { lblHint.Text = "该端口未启用网页监控"; lblHint.ForeColor = Color.FromArgb(198, 40, 40); return; }
            try { Clipboard.SetText(url); }
            catch { try { System.Threading.Thread.Sleep(120); Clipboard.SetText(url); } catch { } }
            lblHint.Text = "已复制：" + url;
            lblHint.ForeColor = Color.FromArgb(35, 134, 54);
            Action("复制地址", (p != null ? p.Section + " " : "") + url);
        }


        private void EditSelected()
        {
            var p = Selected;
            if (p == null) return;
            using (var dlg = new PortEditorForm(p))
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) { Action("编辑取消", p.Section + " " + p.Port); return; }
                var edited = dlg.Result;
                var source = new Profile();
                source.Port = p.Port; source.Name = p.Name; source.Baud = p.Baud;
                source.Data = p.Data; source.Parity = p.Parity; source.StopBits = p.StopBits;
                source.Flow = p.Flow; source.TcpPort = p.TcpPort; source.WebPort = p.WebPort;
                source.EnableWeb = p.EnableWeb;
                string before = Snapshot(p);
                bool wasRunning = runners.ContainsKey(p.Section) && runners[p.Section] != null && runners[p.Section].IsRunning;
                p.Port = edited.Port;
                p.Name = edited.Name;
                p.Baud = edited.Baud;
                p.Data = edited.Data;
                p.Parity = edited.Parity;
                p.StopBits = edited.StopBits;
                p.Flow = edited.Flow;
                p.TcpPort = edited.TcpPort;
                p.WebPort = edited.WebPort;
                p.EnableWeb = edited.EnableWeb;
                string after = Snapshot(p);
                if (!SaveProfiles())
                {
                    p.Port = source.Port;
                    p.Name = source.Name;
                    p.Baud = source.Baud;
                    p.Data = source.Data;
                    p.Parity = source.Parity;
                    p.StopBits = source.StopBits;
                    p.Flow = source.Flow;
                    p.TcpPort = source.TcpPort;
                    p.WebPort = source.WebPort;
                    p.EnableWeb = source.EnableWeb;
                    Action("保存被拒绝", p.Section + " " + before + " -> " + after);
                    return;
                }
                Action("保存", p.Section + " " + (before == after ? "无变化" : before + " -> " + after) + (wasRunning ? "（运行中，将重启）" : ""));
                int sel = list.SelectedIndices.Count > 0 ? list.SelectedIndices[0] : 0;
                RefreshList(sel);
                if (wasRunning)
                {
                    RestartSelected();
                    lblHint.Text = "已按新配置重启：" + p.Name;
                }
                else lblHint.Text = "已保存。点「启动选中」后生效。";
                lblHint.ForeColor = Color.FromArgb(35, 134, 54);
                LoadSelected();
            }
        }
        private bool SaveProfiles()
        {
            string err = ValidateProfiles();
            if (err != null)
            {
                lblHint.Text = "⚠ " + err;
                lblHint.ForeColor = Color.FromArgb(198, 40, 40);
                return false;
            }
            lblHint.Text = "提示：停止后串口立即释放；Web 端口 0 = 不启用网页。";
            lblHint.ForeColor = Color.FromArgb(110, 118, 129);
            try
            {
                ProfileStore.Save(profiles);
                WritePortsJson();
                return true;
            }
            catch (Exception ex)
            {
                lblHint.Text = "保存失败：" + ex.Message;
                lblHint.ForeColor = Color.FromArgb(198, 40, 40);
                Action("保存失败", ex.Message);
                return false;
            }
        }

        private void WritePortsJson()
        {
            try { HubFiles.WritePortsJson(profiles, Paths.PortsJson, Paths.Version); }
            catch (Exception ex)
            {
                if (lblHint != null)
                {
                    lblHint.Text = "端口总览更新失败：" + ex.Message;
                    lblHint.ForeColor = Color.FromArgb(198, 40, 40);
                }
                Action("端口总览失败", ex.Message);
            }
        }
        private string ValidateProfiles()
        {
            var ports = new Dictionary<string, string>();
            var tcps = new Dictionary<int, string>();
            var webs = new Dictionary<int, string>();
            foreach (var p in profiles)
            {
                if (string.IsNullOrEmpty(p.Port)) return p.Name + "：串口不能为空";
                string key = p.Port.ToUpperInvariant();
                if (ports.ContainsKey(key)) return "串口 " + p.Port + " 被 " + ports[key] + " 和 " + p.Section + " 重复使用";
                ports[key] = p.Name;

                if (tcps.ContainsKey(p.TcpPort)) return "TCP 端口 " + p.TcpPort + " 被 " + tcps[p.TcpPort] + " 和 " + p.Section + " 重复使用";
                tcps[p.TcpPort] = p.Name;

                if (p.EnableWeb)
                {
                    if (webs.ContainsKey(p.WebPort)) return "Web 端口 " + p.WebPort + " 被 " + webs[p.WebPort] + " 和 " + p.Section + " 重复使用";
                    webs[p.WebPort] = p.Name;
                }
                if (p.TcpPort == p.WebPort) return p.Name + "：TCP 端口和 Web 端口不能相同";
            }
            foreach (var kv in webs)
                if (tcps.ContainsKey(kv.Key)) return "Web 端口 " + kv.Key + " 与 " + tcps[kv.Key] + " 的 TCP 端口冲突";
            return null;
        }

        private void AddProfile()
        {
            Action("新增端口", "(before) " + profiles.Count + " 个端口");
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var x in profiles) if (!string.IsNullOrEmpty(x.Port)) used.Add(x.Port);

            string pick = null;
            foreach (string name in DetectedPorts())
            {
                if (!used.Contains(name)) { pick = name; break; }
            }

            int n = profiles.Count + 1;
            var p = new Profile();
            p.Section = "com" + n;
            while (profiles.Exists(x => x.Section == p.Section)) { n++; p.Section = "com" + n; }

            p.Port = pick ?? "";
            p.Name = pick ?? ("端口" + n);
            p.TcpPort = NextFree(2101, x => x.TcpPort);
            p.WebPort = NextFree(8080, x => x.WebPort);

            profiles.Add(p);
            SaveProfiles();
            RefreshList(profiles.Count - 1);
            LoadSelected();

            if (pick == null)
            {
                lblHint.Text = "没有检测到空闲串口，请在「编辑端口…」里手动填写";
                lblHint.ForeColor = Color.FromArgb(198, 40, 40);
            }
        }

        private int NextFree(int start, Func<Profile, int> get)
        {
            var busy = HubFiles.ListeningPorts();
            int port = start;
            while (profiles.Exists(x => get(x) == port) || busy.Contains(port)) port++;
            return port;
        }

        private void RemoveProfile()
        {
            Action("删除端口", (Selected != null ? Selected.Section + " " + Selected.Port : "-"));
            var p = Selected;
            if (p == null || profiles.Count <= 1) return;
            if (MessageBox.Show("删除端口 " + p.Name + " ？", "SerialHub", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
            Stop(p);
            profiles.Remove(p);
            SaveProfiles();
            RefreshList(0);
            LoadSelected();
            WritePortsJson();
        }

        // ---------------------------------------------------------------- running

        private void StartSelected()
        {
            if (!SaveProfiles()) return;
            var p = Selected;
            if (p == null) return;
            Start(p);
            RefreshCurrent();
        }

        private void RestartSelected()
        {
            Action("重启", (Selected != null ? Selected.Section : "-"));
            var p = Selected;
            if (p == null) return;
            bool wasWanted = wanted.Contains(p.Section);
            Stop(p);
            System.Threading.Thread.Sleep(400);
            if (wasWanted) wanted.Add(p.Section);
            Start(p);
            RefreshCurrent();
        }

        private void Start(Profile p) { Start(p, false, true); }

        private void Start(Profile p, bool automaticRestart) { Start(p, automaticRestart, true); }

        private void Start(Profile p, bool automaticRestart, bool waitReady)
        {
            Action(automaticRestart ? "自动重启" : "启动", p.Section + " " + p.Port + " tcp " + p.TcpPort + " web " + (p.EnableWeb ? p.WebPort.ToString() : "off"));
            ProfileRunner r;
            if (runners.TryGetValue(p.Section, out r) && r != null && r.IsRunning)
            {
                wanted.Add(p.Section);
                return;
            }
            if (!PortPresent(DetectedPorts(), p.Port))
            {
                FailStart(p, "串口 " + (string.IsNullOrEmpty(p.Port) ? "(未选择)" : p.Port) + " 不存在（已拔掉或未连接）", automaticRestart);
                return;
            }
            string conflict = PortConflict(p);
            if (conflict != null)
            {
                FailStart(p, conflict, automaticRestart);
                return;
            }
            if (r != null) r.Stop(waitReady);
            try
            {
                runners[p.Section] = ProfileRunner.Start(p, Paths.WebRoot, Paths.LogDir, waitReady);
                wanted.Add(p.Section);
                if (!automaticRestart) restarts[p.Section] = 0;
                nextTry.Remove(p.Section);
                lastError.Remove(p.Section);
                healthySince.Remove(p.Section);
                Event(p.Section, "start", "ok");
            }
            catch (Exception ex)
            {
                if (!automaticRestart) restarts[p.Section] = 0;
                lastError[p.Section] = ex.Message;
                Event(p.Section, "start_failed", ex.Message);
            }
        }

        private void StopSelected()
        {
            var p = Selected;
            if (p != null) Stop(p);
            RefreshCurrent();
        }

        private void Stop(Profile p) { Stop(p, true); }

        private void Stop(Profile p, bool wait)
        {
            wanted.Remove(p.Section);
            restarts.Remove(p.Section);
            nextTry.Remove(p.Section);
            lastError.Remove(p.Section);

            ProfileRunner r;
            if (runners.TryGetValue(p.Section, out r))
            {
                if (r != null) r.Stop(wait);
                runners.Remove(p.Section);
            }
            else
            {
                // instance started outside the panel (script / scheduled task)
                KillListeners(p.TcpPort, wait);
                if (p.EnableWeb) KillListeners(p.WebPort, wait);
            }
            Action("停止", p.Section + " " + p.Port);
        }

        internal static void KillListeners(int port, bool wait = true)
        {
            foreach (int pid in PortOwner.ListeningPids(port))
            {
                try
                {
                    var pr = Process.GetProcessById(pid);
                    string n = pr.ProcessName.ToLowerInvariant();
                    if (n == "hub4com" || n == "serialweb")
                    {
                        pr.Kill();
                        if (wait) pr.WaitForExit(1500);
                    }
                }
                catch { }
            }
        }

        private void StartAll()
        {
            Action("全部启动", profiles.Count + " 个端口（使用已保存的配置）");
            if (!SaveProfiles()) return;
            foreach (var p in profiles) Start(p, false, false);   // 不逐个等待 700ms
            RefreshCurrent();
        }

        private void StopAll()
        {
            Action("全部停止", profiles.Count + " 个端口");
            foreach (var p in profiles) Stop(p, false);            // 不逐个 WaitForExit
            RefreshCurrent();
        }

        private void RefreshCurrent()
        {
            int sel = list.SelectedIndices.Count > 0 ? list.SelectedIndices[0] : 0;
            RefreshList(sel);
            LoadSelected();
            WritePortsJson();
        }

        private bool AnyRunning()
        {
            foreach (var r in runners.Values) if (r != null && r.IsRunning) return true;
            return AnyWanted();
        }

        private bool AnyWanted() { return wanted.Count > 0; }

        /// <summary>Restart profiles the user asked for when their process died.</summary>
        private void HealthCheck()
        {
            if (wanted.Count == 0) return;
            foreach (string sec in new List<string>(wanted))
            {
                var p = profiles.Find(x => x.Section == sec);
                if (p == null) { wanted.Remove(sec); continue; }
                ProfileRunner r;
                bool alive = runners.TryGetValue(sec, out r) && r != null && r.IsHealthy;
                if (alive)
                {
                    DateTime since;
                    if (!healthySince.TryGetValue(sec, out since))
                    {
                        healthySince[sec] = DateTime.Now;
                    }
                    else if ((DateTime.Now - since).TotalSeconds >= 10)
                    {
                        restarts[sec] = 0;                 // 连续健康 10 秒才清零重试次数
                        nextTry.Remove(sec);
                    }
                    continue;
                }
                healthySince.Remove(sec);

                DateTime due;
                if (nextTry.TryGetValue(sec, out due) && DateTime.Now < due) continue;

                int n;
                restarts.TryGetValue(sec, out n);
                if (n >= 5)
                {
                    lastError[sec] = "连续启动失败 5 次，已停止自动重启";
                    wanted.Remove(sec);
                    if (r != null) r.Stop();
                    runners.Remove(sec);
                    Event(sec, "restart_gaveup", "5 attempts");
                    continue;
                }
                restarts[sec] = n + 1;
                nextTry[sec] = DateTime.Now.AddSeconds(Math.Min(30, 2 << Math.Min(4, n)));
                if (r != null) r.Stop(false);          // 自动重启不阻塞 UI
                runners.Remove(sec);
                WaitPortFree(p, 400);                   // 等旧进程释放端口，避免误判占用
                Event(sec, "restart", "attempt " + (n + 1));
                Start(p, true, false);
                wanted.Add(sec);
            }
        }

        /// <summary>Warn once when a running port stops delivering data for a while.</summary>
        private void CheckSilent()
        {
            foreach (var p in profiles)
            {
                ProfileRunner r;
                bool running = runners.TryGetValue(p.Section, out r) && r != null && r.IsRunning;
                int idle;
                bool warned;
                lock (idleGate)
                {
                    idleSecs.TryGetValue(p.Section, out idle);
                    warned = silentWarned.Contains(p.Section);
                }
                if (running && idle >= 30 && !warned)
                {
                    lock (idleGate) silentWarned.Add(p.Section);
                    Action("串口静默", p.Section + " " + p.Port + " 已 " + idle + " 秒无数据");
                    Event(p.Section, "silent", idle + "s without data");
                }
                else if (idle < 5 && warned)
                {
                    lock (idleGate) silentWarned.Remove(p.Section);
                    Event(p.Section, "silent_clear", "data resumed");
                }
            }
        }

        private void Action(string kind, string detail)
        {
            string line = DateTime.Now.ToString("HH:mm:ss.fff") + "  " + kind.PadRight(12) + " " + detail;
            try
            {
                LogRotator.Append(Paths.LogDir + @"\panel-actions.log", line + "\r\n");
            }
            catch { }
            try
            {
                if (txtActions != null && !txtActions.IsDisposed)
                {
                    if (txtActions.TextLength > 400000)
                        txtActions.Text = txtActions.Text.Substring(txtActions.TextLength - 300000);
                    txtActions.AppendText(line + "\r\n");
                }
            }
            catch { }
            Event(Selected != null ? Selected.Section : "-", kind, detail);
        }

        private void Event(string section, string kind, string detail)
        {
            try
            {
                string line = "{\"ts\":\"" + DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss.fffzzz") +
                              "\",\"app\":\"SerialHub\",\"ver\":\"" + Paths.Version +
                              "\",\"profile\":\"" + section + "\",\"event\":\"" + kind +
                              "\",\"detail\":\"" + (detail ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"}\r\n";
                LogRotator.Append(Paths.LogDir + @"\events.jsonl", line);
            }
            catch { }
        }


        // ---------------------------------------------------------------- monitor

        private void SwitchTap(Profile p)
        {
            int port = (p != null && p.EnableWeb) ? p.WebPort : 0;
            if (port == tapWebPort && tapRun) return;
            tapWebPort = port;
            Action("切换监视", port > 0 ? ("web " + port) : "无网页端口");
            StopTap();
            if (screen != null) screen.Clear();
            UpdateTermExtent(true);
            if (port > 0) StartTap();
            else SetTapLabel(p != null ? "该端口未启用 Web 网关" : "未连接", false);
        }

        private void StartTap()
        {
            lock (tapGate)
            {
                if (tapRun) return;
                tapRun = true;
                tapGeneration++;
                tapThread = new Thread(TapLoop);
                tapThread.IsBackground = true;
                tapThread.Start();
            }
        }

        private void StopTap()
        {
            lock (tapGate)
            {
                if (!tapRun) return;
                tapRun = false;
                tapGeneration++;
            }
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
            int generation = tapGeneration;
            bool firstConnect = true;
            while (tapRun && generation == tapGeneration)
            {
                int port = tapWebPort;
                TcpClient c = null;
                if (port <= 0) { Thread.Sleep(400); continue; }
                try
                {
                    c = new TcpClient();
                    c.NoDelay = true;
                    c.Connect(IPAddress.Loopback, port);
                    tap = c;
                    NetworkStream s = c.GetStream();
                    s.ReadTimeout = 700;
                    string req = "GET /api/stream?hist=0 HTTP/1.1\r\nHost: 127.0.0.1\r\nAccept: text/event-stream\r\n\r\n";
                    byte[] rb = Encoding.ASCII.GetBytes(req);
                    s.Write(rb, 0, rb.Length); s.Flush();

                    var head = new StringBuilder();
                    while (true)
                    {
                        int hb;
                        try { hb = s.ReadByte(); }
                        catch (IOException io) { if (IsTimeout(io)) continue; throw; }
                        catch (ObjectDisposedException) { throw new IOException("closed"); }
                        if (hb < 0) throw new IOException("closed");
                        head.Append((char)hb);
                        if (head.Length >= 4 && head.ToString().EndsWith("\r\n\r\n")) break;
                        if (head.Length > 8192) throw new IOException("bad header");
                    }
                    bool reconnected = !firstConnect;
                    firstConnect = false;
                    try
                    {
                        BeginInvoke(new Action(delegate
                        {
                            var curSel = Selected;
                            SetTapLabel(curSel != null ? "已连接 · " + curSel.Name : "已连接", true);
                            bool hadContent = screen != null && screen.Render().Trim().Length > 0;
                            if (reconnected || hadContent)
                            {
                                if (screen != null) screen.Clear();
                                UpdateTermExtent(true);
                                if (!hexMode)
                                    AppendData(Encoding.UTF8.GetBytes("[SerialHub] 已重新连接，屏幕从当前状态重新开始\r\n"));
                            }
                        }));
                    }
                    catch { }

                    var line = new StringBuilder();
                    string ev = "";
                    while (tapRun && port == tapWebPort)
                    {
                        int b;
                        try { b = s.ReadByte(); }
                        catch (IOException io) { if (IsTimeout(io)) continue; else break; }
                        catch (ObjectDisposedException) { break; }
                        if (b < 0) break;
                        if (b == '\n')
                        {
                            string ln = line.ToString().TrimEnd('\r');
                            line.Clear();
                            if (ln.Length == 0) { ev = ""; continue; }
                            if (ln.StartsWith("event: ")) ev = ln.Substring(7).Trim();
                            else if (ln.StartsWith("data: "))
                            {
                                byte[] data;
                                try { data = Convert.FromBase64String(ln.Substring(6)); } catch { continue; }
                                if (ev == "hist") continue;          // never replay history into the screen
                                bool isTx = ev == "tx";
                                if (isTx && !(chkShowTx != null && chkShowTx.Checked)) continue;
                                byte[] copy = data;
                                QueueData(copy);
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
                }
                if (!tapRun) break;
                if (port == tapWebPort)
                {
                    try { BeginInvoke(new Action(delegate { SetTapLabel("重连中…", false); })); } catch { }
                }
                Thread.Sleep(600);
            }
        }

        private static bool IsTimeout(IOException ex)
        {
            var se = ex.InnerException as SocketException;
            return se != null && se.SocketErrorCode == SocketError.TimedOut;
        }

        private int TermLineHeight()
        {
            if (termView == null) return 14;
            int h = termView.Font.Height;
            return h > 0 ? h : 14;
        }

        private void EnsureScreen()
        {
            if (termView == null) return;
            int cw = (int)Math.Round(TextRenderer.MeasureText("MMMMMMMMMM", termView.Font).Width / 10.0);
            int ch = TermLineHeight();
            if (cw <= 0) cw = 7;
            int availableWidth = termScrollPanel != null ? termScrollPanel.ClientSize.Width : termView.ClientSize.Width;
            int cols = Math.Max(20, (availableWidth - 10) / cw - 1);
            int availableHeight = termScrollPanel != null ? termScrollPanel.ClientSize.Height : termView.ClientSize.Height;
            int rows = Math.Max(5, (availableHeight - 8) / ch);
            bool resized = screen == null || screen.Cols != cols || screen.Rows != rows;
            if (screen == null) screen = new TermScreen(cols, rows);
            else if (screen.Cols != cols || screen.Rows != rows) screen.Resize(cols, rows);
            termView.Screen = screen;
            if (resized) UpdateTermExtent(false);
        }

        private void UpdateTermExtent(bool followBottom)
        {
            if (termView == null || termScrollPanel == null || screen == null) return;
            int lineH = TermLineHeight();
            int contentHeight = Math.Max(termScrollPanel.ClientSize.Height, screen.TotalLines * lineH + 4);
            int width = Math.Max(1, termScrollPanel.ClientSize.Width - SystemInformation.VerticalScrollBarWidth);
            if (termView.Width != width || termView.Height != contentHeight)
            {
                termView.Size = new Size(width, contentHeight);
                termScrollPanel.PerformLayout();
            }
            termView.Invalidate();
            if (followBottom && termScrollPanel.VerticalScroll.Visible)
            {
                int bottom = Math.Max(termScrollPanel.VerticalScroll.Minimum,
                    termScrollPanel.VerticalScroll.Maximum - termScrollPanel.VerticalScroll.LargeChange + 1);
                if (termScrollPanel.VerticalScroll.Value != bottom)
                {
                    termScrollPanel.VerticalScroll.Value = bottom;
                    termScrollPanel.PerformLayout();
                }
            }
        }

        private void QueueData(byte[] data)
        {
            if (data == null || data.Length == 0) return;
            lock (rxGate)
            {
                rxPending.Add(data);
                if (rxFlushQueued) return;          // 已有一次待处理的刷新，合并进这一批
                rxFlushQueued = true;
            }
            try { BeginInvoke(new Action(FlushRx)); }
            catch { lock (rxGate) { rxFlushQueued = false; } }
        }

        private void FlushRx()
        {
            List<byte[]> batch;
            lock (rxGate)
            {
                if (rxPending.Count == 0) { rxFlushQueued = false; return; }
                batch = new List<byte[]>(rxPending);
                rxPending.Clear();
                rxFlushQueued = false;
            }
            int total = 0;
            foreach (var d in batch) total += d.Length;
            var all = new byte[total];
            int off = 0;
            foreach (var d in batch) { Buffer.BlockCopy(d, 0, all, off, d.Length); off += d.Length; }
            AppendData(all);
        }

        private void AppendData(byte[] b)
        {
            bool followBottom = true;
            if (termScrollPanel != null && termScrollPanel.VerticalScroll.Visible)
            {
                int bottom = termScrollPanel.VerticalScroll.Maximum - termScrollPanel.VerticalScroll.LargeChange + 1;
                followBottom = termScrollPanel.VerticalScroll.Value >= bottom - TermLineHeight() * 2;
            }
            if (b != null && b.Length > 0)
            {
                logChunks.Enqueue(new LogChunk { At = DateTime.Now, Data = b });
                logBytes += b.Length;
                while (logBytes > LogLimit && logChunks.Count > 1)
                {
                    logBytes -= logChunks.Peek().Data.Length;
                    logChunks.Dequeue();
                }
            }
            if (displayPaused) return;              // 暂停：只入缓冲，恢复显示时重建
            if (hexMode) { AppendHex(b); return; }  // HEX 视图不经过终端渲染
            EnsureScreen();
            if (screen == null) return;
            screen.Feed(b);
            UpdateTermExtent(followBottom);
        }

        private void SetHexMode(bool on)
        {
            hexMode = on;
            if (txtHex == null) return;
            txtHex.Visible = on;
            if (termView != null) termView.Visible = !on;
            if (termScrollPanel != null) termScrollPanel.AutoScroll = !on;
            if (txtFilter != null)
            {
                txtFilter.Enabled = !on;
                if (on) txtFilter.Text = "";
            }
            if (on)
            {
                RebuildHex();
            }
            else
            {
                EnsureScreen();
                if (screen != null)
                {
                    screen.Clear();
                    foreach (var c in logChunks) screen.Feed(c.Data);
                }
                UpdateTermExtent(true);
                UpdateMatchLabel();
            }
            Action(on ? "切换 HEX 显示" : "切换文本显示", "串口数据页签");
        }

        private void AppendHex(byte[] data, int start = 0)
        {
            if (txtHex == null || data == null) return;
            for (int i = start; i < data.Length; i++)
            {
                hexBuf[hexLen++] = data[i];
                if (hexLen == 16) EmitHexLine(16);
            }
        }

        private void EmitHexLine(int count)
        {
            if (txtHex == null || count <= 0) return;
            string line = HexDump.FormatLine(hexOffset, hexBuf, 0, count);
            hexOffset += count; hexLen = 0;
            txtHex.AppendText(line + "\r\n");
            TrimHex();
        }

        private void FlushHex()
        {
            if (hexLen > 0) EmitHexLine(hexLen);
        }

        private void TrimHex()
        {
            if (txtHex.TextLength <= HexTextLimit) return;
            string s = txtHex.Text;
            int cut = Math.Min(s.Length - 1, 500000);
            int nl = s.IndexOf('\n', cut);
            if (nl < 0) nl = s.Length - 1;
            txtHex.Text = s.Substring(nl + 1);
            txtHex.SelectionStart = txtHex.TextLength;
            txtHex.ScrollToCaret();
        }

        private void RebuildHex()
        {
            if (txtHex == null) return;
            hexOffset = 0; hexLen = 0;
            txtHex.Clear();
            long total = 0;
            foreach (var c in logChunks) total += c.Data.Length;
            long skip = Math.Max(0, total - HexViewBytes);
            foreach (var c in logChunks)
            {
                var d = c.Data;
                if (skip >= d.Length) { skip -= d.Length; continue; }
                int off = (int)skip; skip = 0;
                AppendHex(d, off);
            }
            FlushHex();
            txtHex.SelectionStart = txtHex.TextLength;
            txtHex.ScrollToCaret();
        }

        private void ToggleDisplayPause()
        {
            displayPaused = !displayPaused;
            if (btnPauseDisplay != null) btnPauseDisplay.Text = displayPaused ? "继续显示" : "暂停显示";
            if (!displayPaused) ResumeDisplay();
            Action(displayPaused ? "暂停显示" : "恢复显示", "串口数据页签");
        }

        private void ResumeDisplay()
        {
            if (hexMode) { RebuildHex(); return; }
            EnsureScreen();
            if (screen == null) return;
            screen.Clear();
            foreach (var c in logChunks) screen.Feed(c.Data);
            UpdateTermExtent(true);
            UpdateMatchLabel();
        }

        private void UpdateMatchLabel()
        {
            if (termView == null) return;
            if (hexMode)
            {
                termView.Filter = "";
                if (lblMatch != null) lblMatch.Text = "";
                termView.Invalidate();
                return;
            }
            string f = txtFilter != null ? txtFilter.Text.Trim() : "";
            termView.Filter = f;
            int n = 0;
            if (f.Length > 0 && f.Length <= 100 && screen != null)
            {
                for (int y = 0; y < screen.TotalLines; y++)
                {
                    string line = screen.DisplayLine(y);
                    int idx = 0;
                    while ((idx = line.IndexOf(f, idx, StringComparison.OrdinalIgnoreCase)) >= 0)
                    {
                        n++; idx += f.Length;
                        if (f.Length == 0) break;
                    }
                }
            }
            if (lblMatch != null) lblMatch.Text = f.Length == 0 ? "" : ("匹配 " + n);
            termView.Invalidate();
        }

        // ---------------------------------------------------------------- sending

        private void SendQuick(string what)
        {
            switch (what)
            {
                case "Ctrl+C": TapWrite(new byte[] { 3 }); break;
                case "Ctrl+D": TapWrite(new byte[] { 4 }); break;
                case "Esc": TapWrite(new byte[] { 27 }); break;
                case "Tab": TapWrite(new byte[] { 9 }); break;
                case "BS": TapWrite(new byte[] { (byte)((chkBs08 != null && chkBs08.Checked) ? 8 : 127) }); break;
                case "Enter": TapWrite(new byte[] { 13 }); break;
                case "↑": TapWrite(new byte[] { 27, 91, 65 }); break;
                case "↓": TapWrite(new byte[] { 27, 91, 66 }); break;
            }
        }

        private void TxtSend_KeyDown(object sender, KeyEventArgs e)
        {
            if (chkSendHex != null && chkSendHex.Checked)
            {
                if (e.KeyCode == Keys.Enter)
                {
                    if (e.Shift || e.Control) return;          // 允许换行/其他组合
                    byte[] parsed;
                    if (HexDump.TryParse(txtSend.Text, out parsed) && parsed.Length > 0)
                    {
                        TapWrite(parsed);
                        txtSend.Clear();
                    }
                    else
                    {
                        SetTapLabel("HEX 格式无效，示例：AA 55 01 或 0xAA,0x55", false);
                    }
                    e.SuppressKeyPress = true;
                    e.Handled = true;
                }
                return;                                        // HEX 模式下其余按键正常编辑文本
            }

            byte[] data = null;
            if (e.Control && e.KeyCode >= Keys.A && e.KeyCode <= Keys.Z)
                data = new byte[] { (byte)(e.KeyCode - Keys.A + 1) };
            else
            {
                switch (e.KeyCode)
                {
                    case Keys.Enter: data = new byte[] { 13 }; break;
                    case Keys.Back: data = new byte[] { (byte)((chkBs08 != null && chkBs08.Checked) ? 8 : 127) }; break;
                    case Keys.Tab: data = new byte[] { 9 }; break;
                    case Keys.Escape: data = new byte[] { 27 }; break;
                    case Keys.Up: data = new byte[] { 27, 91, 65 }; break;
                    case Keys.Down: data = new byte[] { 27, 91, 66 }; break;
                    case Keys.Right: data = new byte[] { 27, 91, 67 }; break;
                    case Keys.Left: data = new byte[] { 27, 91, 68 }; break;
                    case Keys.Home: data = new byte[] { 27, 91, 72 }; break;
                    case Keys.End: data = new byte[] { 27, 91, 70 }; break;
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
            if (chkSendHex != null && chkSendHex.Checked) return;   // HEX 模式：先编辑，Enter 再发送
            if (e.KeyChar < 32) { e.Handled = true; return; }
            TapWrite(Encoding.UTF8.GetBytes(e.KeyChar.ToString()));
            txtSend.Clear();
            e.Handled = true;
        }

        private bool TapWrite(byte[] data)
        {
            var p = Selected;
            if (p == null || !p.EnableWeb) { SetTapLabel("该端口未启用 Web 网关", false); return false; }
            try
            {
                string hex = BitConverter.ToString(data).Replace("-", "");
                string body = "{\"data\":\"" + hex + "\",\"encoding\":\"hex\"}";
                byte[] payload = Encoding.UTF8.GetBytes(body);
                var req = (HttpWebRequest)WebRequest.Create("http://127.0.0.1:" + p.WebPort + "/api/send");
                req.Method = "POST";
                req.ContentType = "application/json";
                req.Proxy = null;
                req.Timeout = 4000;
                req.ContentLength = payload.Length;
                using (var st = req.GetRequestStream()) st.Write(payload, 0, payload.Length);
                using (var resp = req.GetResponse()) { }
                if (chkEcho != null && chkEcho.Checked) AppendData(data);
                try
                {
                    LogRotator.Append(Paths.LogDir + @"\panel-send.log",
                        DateTime.Now.ToString("HH:mm:ss.fff") + "  " + p.Section + "  " +
                        BitConverter.ToString(data).Replace("-", " ") + "\r\n");
                }
                catch { }
                return true;
            }
            catch (Exception ex)
            {
                SetTapLabel("发送失败: " + ex.Message, false);
                return false;
            }
        }

        // ---------------------------------------------------------------- log

        private void LoadLog(Profile p)
        {
            logPath = Path.Combine(Paths.LogDir, "hub4com-" + p.Section + ".log");
            txtLogBox.Clear();
            logPos = 0;
            if (File.Exists(logPath)) TailLog();
        }

        private void TailLog()
        {
            try
            {
                if (logPath == null || !File.Exists(logPath)) return;
                long len = new FileInfo(logPath).Length;
                if (len < logPos) { logPos = 0; txtLogBox.Clear(); }
                if (len == logPos) return;
                using (var fs = new FileStream(logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    fs.Seek(logPos, SeekOrigin.Begin);
                    var buf = new byte[len - logPos];
                    int n = fs.Read(buf, 0, buf.Length);
                    logPos = fs.Position;
                    txtLogBox.AppendText(Encoding.UTF8.GetString(buf, 0, n));
                }
            }
            catch { }
        }

        private void OpenSelectedWeb()
        {
            var p = Selected;
            if (p == null || !p.EnableWeb) return;
            string url = "http://127.0.0.1:" + p.WebPort + "/";
            if (!string.IsNullOrEmpty(HubConfig.Token))
                url += "?token=" + Uri.EscapeDataString(HubConfig.Token);
            try { Process.Start(url); } catch { }
        }

        private void SetTray()
        {
            tray = new NotifyIcon();
            tray.Icon = Icon != null ? Icon : SystemIcons.Application;
            tray.Text = "SerialHub v" + Paths.Version;
            var menu = new ContextMenuStrip();
            menu.Items.Add("显示面板", null, delegate { ShowPanel(); });
            menu.Items.Add("全部启动", null, delegate { StartAll(); });
            menu.Items.Add("全部停止", null, delegate { StopAll(); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("退出", null, delegate { exitRequested = true; Close(); });
            tray.ContextMenuStrip = menu;
            tray.DoubleClick += delegate { ShowPanel(); };
            tray.Visible = true;
        }

        private void ShowPanel()
        {
            Show();
            WindowState = FormWindowState.Normal;
            Activate();
        }

        private static string Human(long n)
        {
            if (n < 1024) return n + "B";
            if (n < 1024 * 1024) return (n / 1024.0).ToString("0.0") + "K";
            return (n / 1024.0 / 1024.0).ToString("0.0") + "M";
        }

        private void PollTraffic()
        {
            if (trafficBusy) return;
            trafficBusy = true;
            var snapshot = new List<Profile>(profiles);
            var th = new Thread(delegate()
            {
                try
                {
                    foreach (var p in snapshot)
                    {
                        if (!p.EnableWeb || !IsListening(p.WebPort))
                        {
                            traffic[p.Section] = "";
                            lock (idleGate) { idleSecs.Remove(p.Section); silentWarned.Remove(p.Section); }
                            continue;
                        }
                        try
                        {
                            var req = (HttpWebRequest)WebRequest.Create("http://127.0.0.1:" + p.WebPort + "/api/status");
                            req.Proxy = null;
                            req.Timeout = 900;
                            string json;
                            using (var resp = req.GetResponse())
                            using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                                json = sr.ReadToEnd();
                            long rx = MatchLong(json, "rx"), tx = MatchLong(json, "tx"), cli = MatchLong(json, "viewers");
                            traffic[p.Section] = "  ↓" + Human(rx) + " ↑" + Human(tx) + " · " + cli + "cli";
                            long idle = MatchLong(json, "idle");
                            lock (idleGate) { idleSecs[p.Section] = (int)idle; }
                        }
                        catch { traffic[p.Section] = ""; }
                    }
                }
                finally { trafficBusy = false; }
            });
            th.IsBackground = true;
            th.Start();
        }

        private static long MatchLong(string json, string key)
        {
            var m = System.Text.RegularExpressions.Regex.Match(json, "\"" + key + "\":(\\d+)");
            long v;
            return m.Success && long.TryParse(m.Groups[1].Value, out v) ? v : 0;
        }

        private void OnTick()
        {
            HealthCheck();
            CheckSilent();
            if ((DateTime.Now - lastTrafficPoll).TotalSeconds >= 2)
            {
                lastTrafficPoll = DateTime.Now;
                PollTraffic();
            }
            var listening = HubFiles.ListeningPorts();
            var present = DetectedPorts();
            for (int i = 0; i < profiles.Count && i < list.Items.Count; i++)
            {
                var p = profiles[i];
                bool ok = PortPresent(present, p.Port);
                string portText = p.Port.Length == 0 ? "(未选择)" : (ok ? p.Port : p.Port + "  ⚠");
                if (list.Items[i].SubItems[1].Text != portText) list.Items[i].SubItems[1].Text = portText;
                bool warned = missingWarned.Contains(p.Section);
                if (!ok && !warned)
                {
                    missingWarned.Add(p.Section);
                    if (!string.IsNullOrEmpty(p.Port))
                    {
                        Action("串口不存在", p.Section + " " + p.Port + "（已拔掉或未连接）");
                        Event(p.Section, "serial_missing", p.Port + " not present");
                    }
                }
                else if (ok && warned)
                {
                    missingWarned.Remove(p.Section);
                    Event(p.Section, "serial_present", p.Port + " back");
                }
                string s = StatusOf(p, listening, present);
                if (list.Items[i].SubItems[5].Text != s) list.Items[i].SubItems[5].Text = s;
            }
            if (tabs.SelectedIndex == 1) TailLog();
            if (txtFilter != null && txtFilter.Text.Trim().Length > 0) UpdateMatchLabel();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!exitRequested && e.CloseReason == CloseReason.UserClosing && AnyWanted())
            {
                Hide();
                e.Cancel = true;
                if (tray != null) tray.ShowBalloonTip(1500, "SerialHub", "仍在后台运行，双击托盘图标可恢复面板", ToolTipIcon.Info);
                return;
            }
            if (AnyRunning())
            {
                var r = MessageBox.Show("还有端口在运行，退出会停止全部代理并释放串口。确定退出吗？",
                    "SerialHub", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (r != DialogResult.Yes) { e.Cancel = true; return; }
                StopAll();
            }
            StopTap();
            if (tray != null) { tray.Visible = false; tray.Dispose(); tray = null; }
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
                var profiles = ProfileStore.Load();
                if (cmd == "--stop")
                {
                    foreach (var p in profiles)
                    {
                        MainForm.KillListeners(p.TcpPort);
                        if (p.EnableWeb) MainForm.KillListeners(p.WebPort);
                    }
                    System.Threading.Thread.Sleep(600);
                    try { HubFiles.WritePortsJson(profiles, Paths.PortsJson, Paths.Version); } catch { }
                    Environment.Exit(0);
                }
                if (cmd == "--start")
                {
                    foreach (var p in profiles)
                    {
                        try { ProfileRunner.Start(p, Paths.WebRoot, Paths.LogDir); }
                        catch (Exception ex) { Console.Error.WriteLine(p.Name + ": " + ex.Message); }
                    }
                    try { HubFiles.WritePortsJson(profiles, Paths.PortsJson, Paths.Version); } catch { }
                    Environment.Exit(0);
                }
                if (cmd == "--status")
                {
                    bool running = false;
                    foreach (var p in profiles) if (HubFiles.IsListening(p.TcpPort)) { running = true; break; }
                    Environment.Exit(running ? 0 : 1);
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
