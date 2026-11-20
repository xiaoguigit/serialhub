using System;
using System.Drawing;
using System.Windows.Forms;

namespace SerialHubUi
{
    /// <summary>Modal editor for one serial port profile. Returns a copy; the caller decides to apply.</summary>
    internal sealed class PortEditorForm : Form
    {
        public Profile Result;

        private ComboBox cmbPort, cmbBaud, cmbData, cmbParity, cmbStop, cmbFlow;
        private NumericUpDown numTcp, numWeb;
        private Label lblError;
        private readonly Profile source;

        public PortEditorForm(Profile p)
        {
            source = p;
            Result = Clone(p);

            Text = "编辑端口 · " + p.Section;
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ClientSize = new Size(520, 268);
            Font = new Font("Microsoft YaHei", 9F);

            int y = 18;
            AddLabel("串口", 18, y + 3);
            cmbPort = Combo(80, y, 150, true);
            string cur = p.Port;
            foreach (string n in Detected())
                cmbPort.Items.Add(n);
            if (cur.Length > 0 && !cmbPort.Items.Contains(cur)) cmbPort.Items.Add(cur);
            cmbPort.Text = cur;

            AddLabel("波特率", 250, y + 3);
            cmbBaud = Combo(312, y, 120, true);
            foreach (string b in new string[] { "9600", "19200", "38400", "57600", "115200", "230400", "460800", "921600" })
                cmbBaud.Items.Add(b);
            cmbBaud.Text = p.Baud.ToString();

            y += 40;
            AddLabel("数据位", 18, y + 3);
            cmbData = Combo(80, y, 60, false);
            cmbData.Items.AddRange(new object[] { "8", "7", "6", "5" });
            cmbData.SelectedItem = p.Data;
            if (cmbData.SelectedIndex < 0) cmbData.SelectedIndex = 0;

            AddLabel("校验", 160, y + 3);
            cmbParity = Combo(206, y, 70, false);
            cmbParity.Items.AddRange(new object[] { "无", "奇", "偶", "标记", "空格" });
            cmbParity.SelectedIndex = p.Parity == "o" ? 1 : p.Parity == "e" ? 2 : p.Parity == "m" ? 3 : p.Parity == "s" ? 4 : 0;

            AddLabel("停止位", 296, y + 3);
            cmbStop = Combo(356, y, 60, false);
            cmbStop.Items.AddRange(new object[] { "1", "1.5", "2" });
            cmbStop.SelectedIndex = p.StopBits == "2" ? 2 : p.StopBits == "1.5" ? 1 : 0;

            y += 40;
            AddLabel("流控", 18, y + 3);
            cmbFlow = Combo(80, y, 150, false);
            cmbFlow.Items.AddRange(new object[] { "无", "硬件 CTS" });
            cmbFlow.SelectedIndex = p.Flow == "cts" ? 1 : 0;

            AddLabel("TCP 端口", 250, y + 3);
            numTcp = new NumericUpDown();
            numTcp.SetBounds(330, y, 80, 24);
            numTcp.Minimum = 1; numTcp.Maximum = 65535; numTcp.Value = p.TcpPort;
            Controls.Add(numTcp);

            AddLabel("Web 端口", 250, y + 32);
            numWeb = new NumericUpDown();
            numWeb.SetBounds(330, y + 29, 80, 24);
            numWeb.Minimum = 0; numWeb.Maximum = 65535;
            numWeb.Value = Math.Max(0, Math.Min(65535, p.EnableWeb ? p.WebPort : 0));
            Controls.Add(numWeb);

            var note = new Label();
            note.Text = "Web 端口填 0 表示这个口不开网页监控。";
            note.AutoSize = true;
            note.ForeColor = Color.FromArgb(110, 118, 129);
            note.Location = new Point(18, 168);
            Controls.Add(note);

            lblError = new Label();
            lblError.SetBounds(18, 190, 480, 20);
            lblError.ForeColor = Color.FromArgb(198, 40, 40);
            Controls.Add(lblError);

            var ok = new Button();
            ok.Text = "确定";
            ok.SetBounds(300, 220, 90, 30);
            ok.Click += delegate { TryAccept(); };
            Controls.Add(ok);

            var cancel = new Button();
            cancel.Text = "取消";
            cancel.SetBounds(400, 220, 90, 30);
            cancel.DialogResult = DialogResult.Cancel;
            Controls.Add(cancel);

            AcceptButton = ok;
            CancelButton = cancel;
        }

        private static string[] Detected()
        {
            try
            {
                string[] names = System.IO.Ports.SerialPort.GetPortNames();
                Array.Sort(names, StringComparer.OrdinalIgnoreCase);
                return names;
            }
            catch { return new string[0]; }
        }

        private static Profile Clone(Profile p)
        {
            var c = new Profile();
            c.Section = p.Section; c.Name = p.Name; c.Port = p.Port; c.Baud = p.Baud;
            c.Data = p.Data; c.Parity = p.Parity; c.StopBits = p.StopBits; c.Flow = p.Flow;
            c.TcpPort = p.TcpPort; c.WebPort = p.WebPort; c.Slots = p.Slots; c.EnableWeb = p.EnableWeb;
            return c;
        }

        private void AddLabel(string text, int x, int y)
        {
            var l = new Label();
            l.Text = text;
            l.AutoSize = true;
            l.Location = new Point(x, y);
            Controls.Add(l);
        }

        private ComboBox Combo(int x, int y, int w, bool editable)
        {
            var c = new ComboBox();
            c.SetBounds(x, y, w, 24);
            c.DropDownStyle = editable ? ComboBoxStyle.DropDown : ComboBoxStyle.DropDownList;
            c.FlatStyle = FlatStyle.System;
            Controls.Add(c);
            return c;
        }

        private void TryAccept()
        {
            string portText = (cmbPort.Text ?? "").Trim();
            if (portText.Length == 0) { lblError.Text = "请填写或选择串口名（例如 COM7）"; return; }
            int baud;
            if (!int.TryParse((cmbBaud.Text ?? "").Trim(), out baud) || baud <= 0)
            {
                lblError.Text = "波特率必须是正整数";
                return;
            }
            int web = (int)numWeb.Value;
            Result.Port = portText;
            Result.Name = portText;
            Result.Baud = baud;
            Result.Data = cmbData.SelectedItem == null ? "8" : cmbData.SelectedItem.ToString();
            Result.Parity = cmbParity.SelectedIndex == 1 ? "o" : cmbParity.SelectedIndex == 2 ? "e" : cmbParity.SelectedIndex == 3 ? "m" : cmbParity.SelectedIndex == 4 ? "s" : "n";
            Result.StopBits = cmbStop.SelectedItem == null ? "1" : cmbStop.SelectedItem.ToString();
            Result.Flow = cmbFlow.SelectedIndex == 1 ? "cts" : "none";
            Result.TcpPort = (int)numTcp.Value;
            Result.WebPort = web;
            Result.EnableWeb = web > 0;
            Result.Slots = source.Slots;
            DialogResult = DialogResult.OK;
            Close();
        }
    }
}
