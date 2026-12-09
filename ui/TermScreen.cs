using System;
using System.Collections.Generic;
using System.Text;

namespace SerialHubUi
{
    /// <summary>
    /// Minimal VT100 screen buffer: enough for busybox/bash readline, top, vi-lite.
    /// The panel feeds the bytes it receives and renders the resulting screen.
    /// </summary>
    internal sealed class TermScreen
    {
        public int Cols { get; private set; }
        public int Rows { get; private set; }
        public int ScrollbackLines { get { return scrollback.Count; } }
        public int TotalLines { get { return scrollback.Count + Rows; } }

        public string DisplayLine(int y)
        {
            if (y < 0 || y >= TotalLines) return "";
            return y < scrollback.Count ? new string(scrollback[y]).TrimEnd() : Line(y - scrollback.Count);
        }

        private const int MaxScrollback = 5000;
        private readonly List<char[]> scrollback = new List<char[]>();
        private char[][] grid;
        private int cx, cy;
        private int state;              // 0 normal, 1 esc, 2 csi, 3 osc, 4 charset
        private readonly StringBuilder csi = new StringBuilder();
        private int sx, sy;

        public TermScreen(int cols, int rows) { Resize(cols, rows); }

        public void Resize(int cols, int rows)
        {
            cols = Math.Max(20, cols);
            rows = Math.Max(5, rows);
            char[][] g = new char[rows][];
            for (int y = 0; y < rows; y++)
            {
                g[y] = new char[cols];
                for (int x = 0; x < cols; x++) g[y][x] = ' ';
            }
            if (grid != null)
            {
                int my = Math.Min(rows, Rows), mx = Math.Min(cols, Cols);
                for (int y = 0; y < my; y++)
                    for (int x = 0; x < mx; x++) g[y][x] = grid[y][x];
            }
            grid = g; Cols = cols; Rows = rows;
            for (int i = 0; i < scrollback.Count; i++)
            {
                char[] old = scrollback[i];
                if (old.Length == cols) continue;
                char[] resized = new char[cols];
                for (int x = 0; x < cols; x++) resized[x] = x < old.Length ? old[x] : ' ';
                scrollback[i] = resized;
            }
            if (cy >= rows) cy = rows - 1;
            if (cx >= cols) cx = cols - 1;
        }

        public void Clear()
        {
            scrollback.Clear();
            for (int y = 0; y < Rows; y++)
                for (int x = 0; x < Cols; x++) grid[y][x] = ' ';
            cx = 0; cy = 0;
        }

        private void Scroll()
        {
            char[] old = new char[Cols];
            Array.Copy(grid[0], old, Cols);
            scrollback.Add(old);
            if (scrollback.Count > MaxScrollback + 512)
                scrollback.RemoveRange(0, scrollback.Count - MaxScrollback);
            for (int y = 1; y < Rows; y++) grid[y - 1] = grid[y];
            char[] blank = new char[Cols];
            for (int x = 0; x < Cols; x++) blank[x] = ' ';
            grid[Rows - 1] = blank;
        }

        private void NewLine()
        {
            cy++;
            if (cy >= Rows) { Scroll(); cy = Rows - 1; }
        }

        private void Put(char c)
        {
            if (cx >= Cols) { cx = 0; NewLine(); }
            grid[cy][cx] = c;
            cx++;
        }

        private void EraseLine(int mode)
        {
            if (mode == 0) for (int x = cx; x < Cols; x++) grid[cy][x] = ' ';
            else if (mode == 1) for (int x = 0; x <= cx && x < Cols; x++) grid[cy][x] = ' ';
            else for (int x = 0; x < Cols; x++) grid[cy][x] = ' ';
        }

        private void EraseDisplay(int mode)
        {
            if (mode == 0)
            {
                EraseLine(0);
                for (int y = cy + 1; y < Rows; y++)
                    for (int x = 0; x < Cols; x++) grid[y][x] = ' ';
            }
            else if (mode == 1)
            {
                for (int y = 0; y < cy; y++)
                    for (int x = 0; x < Cols; x++) grid[y][x] = ' ';
                EraseLine(1);
            }
            else
            {
                for (int y = 0; y < Rows; y++)
                    for (int x = 0; x < Cols; x++) grid[y][x] = ' ';
            }
        }

        private void Csi(int[] p, char final)
        {
            int n0 = p.Length > 0 ? p[0] : 0;
            switch (final)
            {
                case 'H':
                case 'f':
                    cy = Math.Max(0, Math.Min(Rows - 1, (p.Length > 0 && p[0] > 0 ? p[0] : 1) - 1));
                    cx = Math.Max(0, Math.Min(Cols - 1, (p.Length > 1 && p[1] > 0 ? p[1] : 1) - 1));
                    break;
                case 'A': cy = Math.Max(0, cy - (n0 == 0 ? 1 : n0)); break;
                case 'B': cy = Math.Min(Rows - 1, cy + (n0 == 0 ? 1 : n0)); break;
                case 'C': cx = Math.Min(Cols - 1, cx + (n0 == 0 ? 1 : n0)); break;
                case 'D': cx = Math.Max(0, cx - (n0 == 0 ? 1 : n0)); break;
                case 'G': cx = Math.Max(0, Math.Min(Cols - 1, (n0 == 0 ? 1 : n0) - 1)); break;
                case 'd': cy = Math.Max(0, Math.Min(Rows - 1, (n0 == 0 ? 1 : n0) - 1)); break;
                case 'J': EraseDisplay(n0); break;
                case 'K': EraseLine(n0); break;
                case 'X':
                    for (int i = 0; i < (n0 == 0 ? 1 : n0) && cx + i < Cols; i++) grid[cy][cx + i] = ' ';
                    break;
                case 'P':
                    {
                        int n = n0 == 0 ? 1 : n0;
                        for (int i = 0; i < n; i++)
                        {
                            for (int x = cx; x < Cols - 1; x++) grid[cy][x] = grid[cy][x + 1];
                            grid[cy][Cols - 1] = ' ';
                        }
                    }
                    break;
                case '@':
                    {
                        int n = n0 == 0 ? 1 : n0;
                        for (int i = 0; i < n; i++)
                        {
                            for (int x = Cols - 1; x > cx; x--) grid[cy][x] = grid[cy][x - 1];
                            grid[cy][cx] = ' ';
                        }
                    }
                    break;
                case 'L':
                    {
                        int n = n0 == 0 ? 1 : n0;
                        for (int i = 0; i < n; i++)
                        {
                            for (int y = Rows - 1; y > cy; y--) grid[y] = grid[y - 1];
                            char[] blank = new char[Cols];
                            for (int x = 0; x < Cols; x++) blank[x] = ' ';
                            grid[cy] = blank;
                        }
                    }
                    break;
                case 'M':
                    {
                        int n = n0 == 0 ? 1 : n0;
                        for (int i = 0; i < n; i++)
                        {
                            for (int y = cy; y < Rows - 1; y++) grid[y] = grid[y + 1];
                            char[] blank = new char[Cols];
                            for (int x = 0; x < Cols; x++) blank[x] = ' ';
                            grid[Rows - 1] = blank;
                        }
                    }
                    break;
                case 's': sx = cx; sy = cy; break;
                case 'u': cx = sx; cy = sy; break;
                default: break;                 // m, h, l, r ... ignored
            }
        }

        private readonly Decoder utf8 = Encoding.UTF8.GetDecoder();
        private char[] decodeBuf = new char[8192];

        public void Feed(byte[] data)
        {
            if (decodeBuf.Length < data.Length + 8) decodeBuf = new char[data.Length + 64];
            int n = utf8.GetChars(data, 0, data.Length, decodeBuf, 0);
            for (int i = 0; i < n; i++) FeedChar(decodeBuf[i]);
        }

        private void FeedChar(char ch)
        {
            int b = ch;
            if (state == 0)
            {
                if (b == 27) { state = 1; csi.Length = 0; }
                else if (b == 13) cx = 0;
                else if (b == 10) NewLine();
                else if (b == 8) { if (cx > 0) cx--; }
                else if (b == 9) cx = Math.Min(Cols - 1, (cx / 8 + 1) * 8);
                else if (b == 7) { }
                else if (b >= 32 && b != 127) Put(ch);
            }
            else if (state == 1)
            {
                if (ch == '[') { state = 2; csi.Length = 0; }
                else if (ch == ']') state = 3;
                else if (ch == '(' || ch == ')') state = 4;
                else state = 0;
            }
            else if (state == 2)
            {
                if (b >= 0x40 && b <= 0x7e)
                {
                    string[] parts = csi.ToString().Split(';');
                    int[] p = new int[parts.Length];
                    for (int k = 0; k < parts.Length; k++)
                    {
                        int v;
                        int.TryParse(parts[k], out v);
                        p[k] = v;
                    }
                    Csi(p, ch);
                    state = 0; csi.Length = 0;
                }
                else
                {
                    if (csi.Length < 32) csi.Append(ch); else { state = 0; csi.Length = 0; }
                }
            }
            else if (state == 3)
            {
                if (b == 7 || b == 27) state = 0;
            }
            else if (state == 4)
            {
                state = 0;
            }
        }
        public string Line(int y)
        {
            if (y < 0 || y >= Rows) return "";
            return new string(grid[y]).TrimEnd();
        }

        public string Render()
        {
            StringBuilder sb = new StringBuilder(Rows * (Cols + 2));
            for (int y = 0; y < Rows; y++)
            {
                string line = new string(grid[y]).TrimEnd();
                sb.Append(line);
                if (y < Rows - 1) sb.Append('\n');
            }
            return sb.ToString();
        }
    }
}
namespace SerialHubUi
{
    /// <summary>Draws a TermScreen with a monospaced font; avoids TextBox quirks.</summary>
    internal sealed class TermView : System.Windows.Forms.Control
    {
        public TermScreen Screen;
        public string Filter = "";

        public TermView()
        {
            SetStyle(System.Windows.Forms.ControlStyles.OptimizedDoubleBuffer |
                     System.Windows.Forms.ControlStyles.UserPaint |
                     System.Windows.Forms.ControlStyles.AllPaintingInWmPaint |
                     System.Windows.Forms.ControlStyles.ResizeRedraw, true);
            Font = new System.Drawing.Font("Consolas", 9F);
            BackColor = System.Drawing.Color.FromArgb(17, 22, 29);
            ForeColor = System.Drawing.Color.FromArgb(201, 209, 217);
        }

        protected override void OnPaint(System.Windows.Forms.PaintEventArgs e)
        {
            e.Graphics.Clear(BackColor);
            if (Screen == null) return;
            var font = Font;
            var brush = new System.Drawing.SolidBrush(ForeColor);
            var hi = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(95, 255, 214, 0));
            try
            {
                float lineH = font.GetHeight(e.Graphics);
                float cw = e.Graphics.MeasureString("MMMMMMMMMM", font).Width / 10f;
                int first = Math.Max(0, (int)(e.ClipRectangle.Top / lineH));
                int last = Math.Min(Screen.TotalLines, (int)(e.ClipRectangle.Bottom / lineH) + 1);
                string filter = (Filter ?? "").Trim();
                if (filter.Length > 100) filter = filter.Substring(0, 100);
                for (int y = first; y < last; y++)
                {
                    string line = Screen.DisplayLine(y);
                    if (line.Length == 0) continue;
                    if (filter.Length > 0)
                    {
                        int idx = 0;
                        while ((idx = line.IndexOf(filter, idx, StringComparison.OrdinalIgnoreCase)) >= 0)
                        {
                            e.Graphics.FillRectangle(hi, 2f + idx * cw, 2f + y * lineH, filter.Length * cw, lineH);
                            idx += filter.Length;
                            if (idx >= line.Length) break;
                        }
                    }
                    e.Graphics.DrawString(line, font, brush, 2f, 2f + y * lineH);
                }
            }
            finally { brush.Dispose(); hi.Dispose(); }
        }
    }

    /// <summary>Standard 16-byte hex dump line: offset, hex bytes, ASCII column.</summary>
    internal static class HexDump
    {
        /// <summary>Accepts "AA 55 01", "AA5501", "0xAA,0x55" etc.</summary>
        public static bool TryParse(string text, out byte[] bytes)
        {
            bytes = null;
            if (string.IsNullOrEmpty(text)) return false;
            string s = text.Replace("0x", " ").Replace("0X", " ");
            var hex = new StringBuilder();
            foreach (char c in s)
            {
                if (Uri.IsHexDigit(c)) hex.Append(c);
                else if (char.IsWhiteSpace(c) || c == ',' || c == '-' || c == ':' || c == ';' || c == '|') continue;
                else return false;
            }
            if (hex.Length == 0 || (hex.Length & 1) != 0) return false;
            var result = new byte[hex.Length / 2];
            for (int i = 0; i < result.Length; i++)
                result[i] = Convert.ToByte(hex.ToString(i * 2, 2), 16);
            bytes = result;
            return true;
        }

        public static string FormatLine(long offset, byte[] data, int start, int count)
        {
            var sb = new StringBuilder(96);
            sb.Append(offset.ToString("X8")).Append("  ");
            for (int i = 0; i < 16; i++)
            {
                if (i < count) sb.Append(data[start + i].ToString("X2")).Append(' ');
                else sb.Append("   ");
                if (i == 7) sb.Append(' ');
            }
            sb.Append(" |");
            for (int i = 0; i < count; i++)
            {
                byte b = data[start + i];
                sb.Append(b >= 32 && b < 127 ? (char)b : '.');
            }
            sb.Append('|');
            return sb.ToString();
        }
    }
}