using System;
using System.Drawing;
using System.Text;
using System.Windows.Forms;
using SerialHubUi;

internal static class LocalScrollCheck
{
    [STAThread]
    private static int Main()
    {
        Application.EnableVisualStyles();
        using (var form = new Form())
        using (var panel = new Panel())
        using (var view = new TermView())
        {
            form.ClientSize = new Size(720, 360);
            panel.Dock = DockStyle.Fill;
            panel.AutoScroll = true;
            view.Font = new Font("Consolas", 9F);
            view.Location = Point.Empty;
            panel.Controls.Add(view);
            form.Controls.Add(panel);

            var screen = new TermScreen(80, 20);
            var text = new StringBuilder();
            for (int i = 0; i < 400; i++)
                text.AppendFormat("local scrollback line {0:D4}\r\n", i);
            screen.Feed(Encoding.ASCII.GetBytes(text.ToString()));
            view.Screen = screen;
            view.Size = new Size(680, screen.TotalLines * view.Font.Height + 4);

            form.Show();
            Application.DoEvents();
            if (!panel.VerticalScroll.Visible || panel.VerticalScroll.Maximum <= panel.ClientSize.Height)
            {
                Console.Error.WriteLine("FAIL local scrollbar: visible={0}, max={1}, client={2}",
                    panel.VerticalScroll.Visible, panel.VerticalScroll.Maximum, panel.ClientSize.Height);
                return 1;
            }
            panel.VerticalScroll.Value = 0;
            panel.PerformLayout();
            Application.DoEvents();
            if (screen.ScrollbackLines < 300 || !screen.DisplayLine(0).StartsWith("local scrollback line 0000"))
            {
                Console.Error.WriteLine("FAIL local history: lines={0}, first={1}",
                    screen.ScrollbackLines, screen.DisplayLine(0));
                return 1;
            }
            Console.WriteLine("PASS local scrollbar: {0} history lines, range {1}px",
                screen.ScrollbackLines, panel.VerticalScroll.Maximum);

            // 高频吞吐：3 万块 64 字节，防止历史缓冲裁剪退化成 O(n^2)
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var busy = new TermScreen(80, 24);
            var chunk = new byte[64];
            for (int i = 0; i < chunk.Length; i++) chunk[i] = (byte)'x';
            for (int i = 0; i < 30000; i++) busy.Feed(chunk);
            watch.Stop();
            if (watch.ElapsedMilliseconds > 5000)
            {
                Console.Error.WriteLine("FAIL terminal throughput: {0} ms", watch.ElapsedMilliseconds);
                return 1;
            }
            Console.WriteLine("PASS terminal throughput: 30000x64B in {0} ms", watch.ElapsedMilliseconds);

            // 过滤高亮：同一屏幕渲染两次，带 Filter 的图像应出现黄色像素
            var oldSize = view.Size;
            view.Size = new Size(620, 200);
            Application.DoEvents();
            using (var a = new Bitmap(view.Width, view.Height))
            using (var b = new Bitmap(view.Width, view.Height))
            {
                view.Filter = "";
                view.DrawToBitmap(a, new Rectangle(0, 0, view.Width, view.Height));
                view.Filter = "line 0005";
                view.DrawToBitmap(b, new Rectangle(0, 0, view.Width, view.Height));

                int yellow = 0;
                for (int y = 0; y < b.Height; y++)
                    for (int x = 0; x < b.Width; x++)
                    {
                        Color c = b.GetPixel(x, y);
                        if (c.R > 60 && c.G > 50 && c.B < 40) yellow++;
                    }
                if (yellow < 20)
                {
                    Console.Error.WriteLine("FAIL filter highlight: yellow pixels={0}", yellow);
                    return 1;
                }
                Console.WriteLine("PASS filter highlight: {0} highlighted pixels", yellow);
            }
            var dump = HexDump.FormatLine(0x10, Encoding.ASCII.GetBytes("Hello, SerialHub!"), 0, 16);
            if (!dump.StartsWith("00000010  48 65 6C 6C 6F 2C 20 53") || !dump.EndsWith("|Hello, SerialHub|"))
            {
                Console.Error.WriteLine("FAIL hex dump: " + dump);
                return 1;
            }
            Console.WriteLine("PASS hex dump line: " + dump);

            byte[] parsed;
            if (!HexDump.TryParse("0xAA, 0x55 01", out parsed) || parsed.Length != 3 ||
                parsed[0] != 0xAA || parsed[1] != 0x55 || parsed[2] != 0x01)
            {
                Console.Error.WriteLine("FAIL hex parse: 0xAA,0x55,01");
                return 1;
            }
            if (HexDump.TryParse("AA 5", out parsed) || HexDump.TryParse("GG", out parsed))
            {
                Console.Error.WriteLine("FAIL hex parse accepted invalid input");
                return 1;
            }
            Console.WriteLine("PASS hex input parsing (0x/逗号/空格, 拒绝非法输入)");

            // ANSI 颜色：缓冲区样式 + 实际绘制
            var colorScreen = new TermScreen(40, 5);
            colorScreen.Feed(Encoding.ASCII.GetBytes("\u001b[31mRED\u001b[0m \u001b[1;34mBLUE\u001b[0m"));
            int redId = colorScreen.StyleId(0, 0);
            var redStyle = colorScreen.StyleAt(redId);
            int blueId = colorScreen.StyleId(0, 4);
            var blueStyle = colorScreen.StyleAt(blueId);
            if (redId == 0 || redStyle == null || !redStyle.Fg.HasValue || redStyle.Fg.Value.R < 150 ||
                blueId == 0 || blueStyle == null || !blueStyle.Bold)
            {
                Console.Error.WriteLine("FAIL ansi styles: red={0} blue={1}", redId, blueId);
                return 1;
            }
            view.Screen = colorScreen;
            view.Filter = "";
            view.Size = new Size(320, 100);
            Application.DoEvents();
            using (var c = new Bitmap(view.Width, view.Height))
            {
                view.DrawToBitmap(c, new Rectangle(0, 0, view.Width, view.Height));
                int redPixels = 0;
                for (int y = 0; y < c.Height; y++)
                    for (int x = 0; x < c.Width; x++)
                    {
                        Color px = c.GetPixel(x, y);
                        if (px.R > 120 && px.G < 90 && px.B < 90) redPixels++;
                    }
                if (redPixels < 20)
                {
                    Console.Error.WriteLine("FAIL ansi paint: red pixels={0}", redPixels);
                    return 1;
                }
                Console.WriteLine("PASS ansi colors: red span + bold blue, {0} red pixels", redPixels);
            }

            // 对齐：整行单色 vs 每个字符换色，右边界不应漂移
            var plainLine = new TermScreen(60, 2);
            plainLine.Feed(Encoding.ASCII.GetBytes(new string('M', 40)));
            var rainbow = new TermScreen(60, 2);
            var rb = new StringBuilder();
            string esc2 = "\u001b";
            for (int i = 0; i < 40; i++) rb.Append(esc2).Append("[3").Append((i % 7) + 1).Append("mM");
            rb.Append(esc2).Append("[0m");
            rainbow.Feed(Encoding.ASCII.GetBytes(rb.ToString()));

            Func<TermScreen, int> Width = s =>
            {
                using (var f2 = new Form())
                using (var v2 = new TermView())
                {
                    f2.ClientSize = new Size(600, 80);
                    v2.Dock = DockStyle.Fill;
                    v2.Screen = s;
                    f2.Controls.Add(v2);
                    f2.Show(); Application.DoEvents();
                    using (var b2 = new Bitmap(600, 80))
                    {
                        v2.DrawToBitmap(b2, new Rectangle(0, 0, 600, 80));
                        int maxX = 0;
                        for (int y = 0; y < b2.Height; y++)
                            for (int x = 0; x < b2.Width; x++)
                            {
                                Color c = b2.GetPixel(x, y);
                                if (c.R + c.G + c.B > 90) maxX = Math.Max(maxX, x);
                            }
                        f2.Close();
                        return maxX;
                    }
                }
            };
            int wPlain = Width(plainLine), wRainbow = Width(rainbow);
            if (Math.Abs(wPlain - wRainbow) > 12)
            {
                Console.Error.WriteLine("FAIL ansi alignment: plain={0} colored={1}", wPlain, wRainbow);
                return 1;
            }
            Console.WriteLine("PASS ansi alignment: plain width {0}, per-char colored width {1}", wPlain, wRainbow);

            var green = TermScreen.ParseHexColor("00CD00", Color.Black);
            if (green.A != 255 || green.G != 0xCD || green.R != 0 || green.B != 0)
            {
                Console.Error.WriteLine("FAIL palette hex parse: A={0} R={1} G={2} B={3}", green.A, green.R, green.G, green.B);
                return 1;
            }
            Console.WriteLine("PASS palette hex parse is opaque (A=255, G=0xCD)");
            view.Screen = screen;
            view.Size = oldSize;

            view.Filter = "";
            view.Size = oldSize;
            return 0;
        }
    }
}
