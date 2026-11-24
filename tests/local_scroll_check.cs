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
            return 0;
        }
    }
}
