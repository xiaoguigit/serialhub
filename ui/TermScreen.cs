using System;
using System.Collections.Generic;
using System.Drawing;
using System.Text;

namespace SerialHubUi
{
    /// <summary>One ANSI SGR attribute set (null colors mean the theme defaults).</summary>
    internal sealed class TermStyle
    {
        public System.Drawing.Color? Fg;
        public System.Drawing.Color? Bg;
        public bool Bold, Dim, Underline, Inverse;
    }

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

        public char CellChar(int y, int x)
        {
            if (x < 0 || x >= Cols) return ' ';
            if (y < scrollback.Count) return x < scrollback[y].Length ? scrollback[y][x] : ' ';
            int gy = y - scrollback.Count;
            return gy >= 0 && gy < Rows ? grid[gy][x] : ' ';
        }

        public int StyleId(int y, int x)
        {
            if (x < 0 || x >= Cols) return 0;
            if (y < scrollback.Count)
            {
                int[] st = scrollbackStyles[y];
                return x < st.Length ? st[x] : 0;
            }
            int gy = y - scrollback.Count;
            return gy >= 0 && gy < Rows ? styles[gy][x] : 0;
        }

        public TermStyle StyleAt(int id)
        {
            return id > 0 && id < styleList.Count ? styleList[id] : null;
        }

        private const int MaxScrollback = 5000;
        private readonly List<char[]> scrollback = new List<char[]>();
        private readonly List<int[]> scrollbackStyles = new List<int[]>();
        private char[][] grid;
        private int[][] styles;
        private readonly List<TermStyle> styleList = new List<TermStyle>();
        private readonly Dictionary<string, int> styleKeys = new Dictionary<string, int>();
        private int curStyle;
        private System.Drawing.Color? fg, bg;
        private bool bold, dim, underline, inverse;
        private int cx, cy;
        private int state;              // 0 normal, 1 esc, 2 csi, 3 osc, 4 charset
        private readonly StringBuilder csi = new StringBuilder();
        private int sx, sy;

        public static readonly System.Drawing.Color[] DefaultAnsiPalette = new System.Drawing.Color[]
        {
            System.Drawing.Color.FromArgb(0x00,0x00,0x00), System.Drawing.Color.FromArgb(0xCD,0x00,0x00),
            System.Drawing.Color.FromArgb(0x00,0xCD,0x00), System.Drawing.Color.FromArgb(0xCD,0xCD,0x00),
            System.Drawing.Color.FromArgb(0x00,0x00,0xEE), System.Drawing.Color.FromArgb(0xCD,0x00,0xCD),
            System.Drawing.Color.FromArgb(0x00,0xCD,0xCD), System.Drawing.Color.FromArgb(0xE5,0xE5,0xE5),
            System.Drawing.Color.FromArgb(0x7F,0x7F,0x7F), System.Drawing.Color.FromArgb(0xFF,0x00,0x00),
            System.Drawing.Color.FromArgb(0x00,0xFF,0x00), System.Drawing.Color.FromArgb(0xFF,0xFF,0x00),
            System.Drawing.Color.FromArgb(0x5C,0x5C,0xFF), System.Drawing.Color.FromArgb(0xFF,0x00,0xFF),
            System.Drawing.Color.FromArgb(0x00,0xFF,0xFF), System.Drawing.Color.FromArgb(0xFF,0xFF,0xFF)
        };

        private static System.Drawing.Color[] ansiPalette = (System.Drawing.Color[])DefaultAnsiPalette.Clone();

        /// <summary>Replaces the 16 ANSI colors used by the panel terminal (null/invalid entries keep defaults).</summary>
        public static void SetAnsiPalette(System.Drawing.Color[] p)
        {
            if (p == null || p.Length < 16) return;
            ansiPalette = (System.Drawing.Color[])p.Clone();
        }

        /// <summary>RRGGBB (or #RRGGBB) to an opaque Color; returns fallback when invalid.</summary>
        public static System.Drawing.Color ParseHexColor(string hex, System.Drawing.Color fallback)
        {
            try
            {
                if (string.IsNullOrEmpty(hex)) return fallback;
                int v = Convert.ToInt32(hex.TrimStart('#'), 16);
                return System.Drawing.Color.FromArgb(255, (v >> 16) & 0xFF, (v >> 8) & 0xFF, v & 0xFF);
            }
            catch { return fallback; }
        }

        private static System.Drawing.Color AnsiColor(int i)
        {
            if (i < 0) i = 0;
            if (i >= ansiPalette.Length) i = ansiPalette.Length - 1;
            return ansiPalette[i];
        }

        private static System.Drawing.Color Ansi256(int i)
        {
            if (i < 16) return AnsiColor(i < 0 ? 0 : i);
            if (i >= 232)
            {
                int v = 8 + (i - 232) * 10;
                v = Math.Min(255, v);
                return System.Drawing.Color.FromArgb(v, v, v);
            }
            int n = i - 16, r = n / 36, g = (n % 36) / 6, b = n % 6;
            int rr = r == 0 ? 0 : 55 + r * 40;
            int gg = g == 0 ? 0 : 55 + g * 40;
            int bb = b == 0 ? 0 : 55 + b * 40;
            return System.Drawing.Color.FromArgb(rr, gg, bb);
        }

        public TermScreen(int cols, int rows) { styleList.Add(null); Resize(cols, rows); }

        public void Resize(int cols, int rows)
        {
            cols = Math.Max(20, cols);
            rows = Math.Max(5, rows);
            char[][] g = new char[rows][];
            int[][] st = new int[rows][];
            for (int y = 0; y < rows; y++)
            {
                g[y] = new char[cols];
                st[y] = new int[cols];
                for (int x = 0; x < cols; x++) g[y][x] = ' ';
            }
            if (grid != null)
            {
                int my = Math.Min(rows, Rows), mx = Math.Min(cols, Cols);
                for (int y = 0; y < my; y++)
                    for (int x = 0; x < mx; x++) { g[y][x] = grid[y][x]; st[y][x] = styles[y][x]; }
            }
            grid = g; styles = st; Cols = cols; Rows = rows;
            for (int i = 0; i < scrollback.Count; i++)
            {
                char[] old = scrollback[i];
                int[] olds = scrollbackStyles[i];
                if (old.Length == cols) continue;
                char[] resized = new char[cols];
                int[] rs = new int[cols];
                for (int x = 0; x < cols; x++)
                {
                    resized[x] = x < old.Length ? old[x] : ' ';
                    rs[x] = x < olds.Length ? olds[x] : 0;
                }
                scrollback[i] = resized;
                scrollbackStyles[i] = rs;
            }
            if (cy >= rows) cy = rows - 1;
            if (cx >= cols) cx = cols - 1;
        }

        public void Clear()
        {
            scrollback.Clear();
            scrollbackStyles.Clear();
            for (int y = 0; y < Rows; y++)
                for (int x = 0; x < Cols; x++) { grid[y][x] = ' '; styles[y][x] = 0; }
            cx = 0; cy = 0;
        }

        private void Scroll()
        {
            char[] old = new char[Cols];
            int[] olds = new int[Cols];
            Array.Copy(grid[0], old, Cols);
            Array.Copy(styles[0], olds, Cols);
            scrollback.Add(old);
            scrollbackStyles.Add(olds);
            if (scrollback.Count > MaxScrollback + 512)
            {
                int cut = scrollback.Count - MaxScrollback;
                scrollback.RemoveRange(0, cut);
                scrollbackStyles.RemoveRange(0, cut);
            }
            for (int y = 1; y < Rows; y++) { grid[y - 1] = grid[y]; styles[y - 1] = styles[y]; }
            char[] blank = new char[Cols];
            int[] blankSt = new int[Cols];
            for (int x = 0; x < Cols; x++) blank[x] = ' ';
            grid[Rows - 1] = blank;
            styles[Rows - 1] = blankSt;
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
            styles[cy][cx] = curStyle;
            cx++;
        }

        private void EraseCell(int y, int x)
        {
            grid[y][x] = ' ';
            styles[y][x] = curStyle;
        }

        private void EraseLine(int mode)
        {
            if (mode == 0) for (int x = cx; x < Cols; x++) EraseCell(cy, x);
            else if (mode == 1) for (int x = 0; x <= cx && x < Cols; x++) EraseCell(cy, x);
            else for (int x = 0; x < Cols; x++) EraseCell(cy, x);
        }

        private void EraseDisplay(int mode)
        {
            if (mode == 0)
            {
                EraseLine(0);
                for (int y = cy + 1; y < Rows; y++)
                    for (int x = 0; x < Cols; x++) EraseCell(y, x);
            }
            else if (mode == 1)
            {
                for (int y = 0; y < cy; y++)
                    for (int x = 0; x < Cols; x++) EraseCell(y, x);
                EraseLine(1);
            }
            else
            {
                for (int y = 0; y < Rows; y++)
                    for (int x = 0; x < Cols; x++) EraseCell(y, x);
            }
        }

        private void ApplySgr(int[] p)
        {
            if (p.Length == 0) p = new int[] { 0 };
            for (int i = 0; i < p.Length; i++)
            {
                int n = p[i];
                if (n == 0) { fg = null; bg = null; bold = dim = underline = inverse = false; }
                else if (n == 1) bold = true;
                else if (n == 2) dim = true;
                else if (n == 4) underline = true;
                else if (n == 7) inverse = true;
                else if (n == 22) { bold = false; dim = false; }
                else if (n == 24) underline = false;
                else if (n == 27) inverse = false;
                else if (n >= 30 && n <= 37) fg = AnsiColor(n - 30);
                else if (n >= 90 && n <= 97) fg = AnsiColor(n - 90 + 8);
                else if (n >= 40 && n <= 47) bg = AnsiColor(n - 40);
                else if (n >= 100 && n <= 107) bg = AnsiColor(n - 100 + 8);
                else if (n == 39) fg = null;
                else if (n == 49) bg = null;
                else if (n == 38 || n == 48)
                {
                    bool isBg = n == 48;
                    System.Drawing.Color? col = null;
                    if (i + 1 < p.Length && p[i + 1] == 5 && i + 2 < p.Length) { col = Ansi256(p[i + 2]); i += 2; }
                    else if (i + 1 < p.Length && p[i + 1] == 2 && i + 4 < p.Length)
                    {
                        col = System.Drawing.Color.FromArgb(
                            Math.Min(255, Math.Max(0, p[i + 2])),
                            Math.Min(255, Math.Max(0, p[i + 3])),
                            Math.Min(255, Math.Max(0, p[i + 4])));
                        i += 4;
                    }
                    if (col.HasValue) { if (isBg) bg = col; else fg = col; }
                }
            }
            curStyle = ResolveStyle();
        }

        private int ResolveStyle()
        {
            if (!fg.HasValue && !bg.HasValue && !bold && !dim && !underline && !inverse) return 0;
            string key = (fg.HasValue ? fg.Value.ToArgb().ToString() : "") + "|" +
                         (bg.HasValue ? bg.Value.ToArgb().ToString() : "") + "|" +
                         (bold ? "1" : "0") + (dim ? "1" : "0") + (underline ? "1" : "0") + (inverse ? "1" : "0");
            int id;
            if (styleKeys.TryGetValue(key, out id)) return id;
            id = styleList.Count;
            styleList.Add(new TermStyle
            {
                Fg = fg, Bg = bg, Bold = bold, Dim = dim, Underline = underline, Inverse = inverse
            });
            styleKeys[key] = id;
            return id;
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
                case 'm': ApplySgr(p); break;
                case 'X':
                    for (int i = 0; i < (n0 == 0 ? 1 : n0) && cx + i < Cols; i++) EraseCell(cy, cx + i);
                    break;
                case 'P':
                    {
                        int n = n0 == 0 ? 1 : n0;
                        for (int i = 0; i < n; i++)
                        {
                            for (int x = cx; x < Cols - 1; x++) { grid[cy][x] = grid[cy][x + 1]; styles[cy][x] = styles[cy][x + 1]; }
                            grid[cy][Cols - 1] = ' ';
                            styles[cy][Cols - 1] = curStyle;
                        }
                    }
                    break;
                case '@':
                    {
                        int n = n0 == 0 ? 1 : n0;
                        for (int i = 0; i < n; i++)
                        {
                            for (int x = Cols - 1; x > cx; x--) { grid[cy][x] = grid[cy][x - 1]; styles[cy][x] = styles[cy][x - 1]; }
                            grid[cy][cx] = ' ';
                            styles[cy][cx] = curStyle;
                        }
                    }
                    break;
                case 'L':
                    {
                        int n = n0 == 0 ? 1 : n0;
                        for (int i = 0; i < n; i++)
                        {
                            for (int y = Rows - 1; y > cy; y--) { grid[y] = grid[y - 1]; styles[y] = styles[y - 1]; }
                            char[] blank = new char[Cols];
                            for (int x = 0; x < Cols; x++) blank[x] = ' ';
                            grid[cy] = blank;
                            styles[cy] = new int[Cols];
                        }
                    }
                    break;
                case 'M':
                    {
                        int n = n0 == 0 ? 1 : n0;
                        for (int i = 0; i < n; i++)
                        {
                            for (int y = cy; y < Rows - 1; y++) { grid[y] = grid[y + 1]; styles[y] = styles[y + 1]; }
                            char[] blank = new char[Cols];
                            for (int x = 0; x < Cols; x++) blank[x] = ' ';
                            grid[Rows - 1] = blank;
                            styles[Rows - 1] = new int[Cols];
                        }
                    }
                    break;
                case 's': sx = cx; sy = cy; break;
                case 'u': cx = sx; cy = sy; break;
                default: break;                 // h, l, r ... ignored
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

        private Font boldFontCache;

        private Font GetBold(Font baseFont)
        {
            if (boldFontCache == null ||
                boldFontCache.FontFamily.Name != baseFont.FontFamily.Name ||
                Math.Abs(boldFontCache.Size - baseFont.Size) > 0.01f)
            {
                if (boldFontCache != null) boldFontCache.Dispose();
                boldFontCache = new Font(baseFont, FontStyle.Bold);
            }
            return boldFontCache;
        }

        private static System.Drawing.Color Blend(System.Drawing.Color a, System.Drawing.Color b, float weightB)
        {
            return System.Drawing.Color.FromArgb(
                (int)(a.R * (1 - weightB) + b.R * weightB),
                (int)(a.G * (1 - weightB) + b.G * weightB),
                (int)(a.B * (1 - weightB) + b.B * weightB));
        }

        protected override void OnPaint(System.Windows.Forms.PaintEventArgs e)
        {
            e.Graphics.Clear(BackColor);
            if (Screen == null) return;
            var font = Font;
            var hi = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(95, 255, 214, 0));
            var brushes = new Dictionary<int, System.Drawing.SolidBrush>();
            var underline = new System.Drawing.Pen(ForeColor);
            var typo = System.Drawing.StringFormat.GenericTypographic;
            try
            {
                float lineH = font.GetHeight(e.Graphics);
                float cw = e.Graphics.MeasureString("MMMMMMMMMM", font, new System.Drawing.PointF(0, 0), typo).Width / 10f;
                int first = Math.Max(0, (int)(e.ClipRectangle.Top / lineH));
                int last = Math.Min(Screen.TotalLines, (int)(e.ClipRectangle.Bottom / lineH) + 1);
                string filter = (Filter ?? "").Trim();
                if (filter.Length > 100) filter = filter.Substring(0, 100);

                for (int y = first; y < last; y++)
                {
                    if (filter.Length > 0)
                    {
                        string plain = Screen.DisplayLine(y);
                        int idx = 0;
                        while ((idx = plain.IndexOf(filter, idx, StringComparison.OrdinalIgnoreCase)) >= 0)
                        {
                            e.Graphics.FillRectangle(hi, 2f + idx * cw, 2f + y * lineH, filter.Length * cw, lineH);
                            idx += filter.Length;
                            if (idx >= plain.Length) break;
                        }
                    }

                    int x = 0;
                    while (x < Screen.Cols)
                    {
                        int id = Screen.StyleId(y, x);
                        int start = x;
                        var sb = new StringBuilder();
                        while (x < Screen.Cols && Screen.StyleId(y, x) == id)
                        {
                            sb.Append(Screen.CellChar(y, x));
                            x++;
                        }
                        string text = sb.ToString();
                        if (id == 0 && text.Trim().Length == 0) continue;

                        var st = Screen.StyleAt(id);
                        var fg = (st != null && st.Fg.HasValue) ? st.Fg.Value : ForeColor;
                        var bg = (st != null) ? st.Bg : null;
                        bool isBold = st != null && st.Bold;
                        bool isDim = st != null && st.Dim;
                        bool isUnderline = st != null && st.Underline;
                        bool isInverse = st != null && st.Inverse;

                        if (isInverse)
                        {
                            var tmp = fg;
                            fg = bg.HasValue ? bg.Value : BackColor;
                            bg = (st != null && st.Fg.HasValue) ? st.Fg.Value : ForeColor;
                        }
                        if (isDim) fg = Blend(fg, BackColor, 0.45f);

                        if (bg.HasValue)
                        {
                            using (var bgBrush = new System.Drawing.SolidBrush(bg.Value))
                                e.Graphics.FillRectangle(bgBrush, 2f + start * cw, 2f + y * lineH, text.Length * cw, lineH);
                        }

                        int key = fg.ToArgb();
                        System.Drawing.SolidBrush brush;
                        if (!brushes.TryGetValue(key, out brush))
                        {
                            brush = new System.Drawing.SolidBrush(fg);
                            brushes[key] = brush;
                        }
                        e.Graphics.DrawString(text, isBold ? GetBold(font) : font, brush,
                            2f + start * cw, 2f + y * lineH, typo);

                        if (isUnderline)
                        {
                            underline.Color = fg;
                            float uy = 2f + y * lineH + lineH - 1f;
                            e.Graphics.DrawLine(underline, 2f + start * cw, uy, 2f + (start + text.Length) * cw, uy);
                        }
                    }
                }
            }
            finally
            {
                foreach (var b in brushes.Values) b.Dispose();
                hi.Dispose();
                underline.Dispose();
                typo.Dispose();
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && boldFontCache != null)
            {
                boldFontCache.Dispose();
                boldFontCache = null;
            }
            base.Dispose(disposing);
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