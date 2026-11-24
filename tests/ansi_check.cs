// Console runner that feeds tests\ansi-vectors.txt into TermScreen and compares the result.
// Compiled by tests\run-all.ps1 together with ui\TermScreen.cs.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using SerialHubUi;

internal static class AnsiCheck
{
    private static int Main(string[] args)
    {
        string file = args.Length > 0 ? args[0] : @"tests\ansi-vectors.txt";
        if (!File.Exists(file)) { Console.Error.WriteLine("missing " + file); return 2; }

        int pass = 0, fail = 0;
        foreach (string raw in File.ReadAllLines(file))
        {
            string line = raw.Trim();
            if (line.Length == 0 || line.StartsWith("#")) continue;
            string[] parts = line.Split('|');
            if (parts.Length < 5) { Console.Error.WriteLine("bad vector: " + line); fail++; continue; }

            string name = parts[0].Trim();
            int cols = int.Parse(parts[1].Trim());
            int rows = int.Parse(parts[2].Trim());
            string input = Unescape(StripOneSpace(parts[3]));
            string expect = StripOneSpace(parts[4]).TrimEnd();

            var screen = new TermScreen(cols, rows);
            screen.Feed(Encoding.UTF8.GetBytes(input));
            string got = TrimEnd(screen.Render());
            string want = Unescape(expect);

            if (got == want) { pass++; Console.WriteLine("PASS  " + name); }
            else
            {
                fail++;
                Console.WriteLine("FAIL  " + name);
                Console.WriteLine("  want: " + Escape(want));
                Console.WriteLine("  got : " + Escape(got));
            }
        }
        var history = new TermScreen(20, 5);
        var lines = new StringBuilder();
        for (int i = 0; i < 30; i++) lines.Append("line ").Append(i).Append("\r\n");
        history.Feed(Encoding.UTF8.GetBytes(lines.ToString()));
        if (history.ScrollbackLines >= 25 && history.DisplayLine(0).StartsWith("line 0"))
        { pass++; Console.WriteLine("PASS  scrollback-history"); }
        else
        { fail++; Console.WriteLine("FAIL  scrollback-history"); }
        history.Clear();
        if (history.ScrollbackLines == 0 && history.TotalLines == history.Rows)
        { pass++; Console.WriteLine("PASS  scrollback-clear"); }
        else
        { fail++; Console.WriteLine("FAIL  scrollback-clear"); }

        Console.WriteLine();
        Console.WriteLine("ansi vectors: {0} passed, {1} failed", pass, fail);
        return fail == 0 ? 0 : 1;
    }

    /// <summary>Drop the single separator space after '|' but keep meaningful leading spaces.</summary>
    private static string StripOneSpace(string s)
    {
        return s.StartsWith(" ") ? s.Substring(1) : s;
    }

    private static string TrimEnd(string s)
    {
        string[] lines = s.Split('\n');
        int last = lines.Length - 1;
        while (last > 0 && lines[last].Trim().Length == 0) last--;
        var sb = new StringBuilder();
        for (int i = 0; i <= last; i++)
        {
            if (i > 0) sb.Append('\n');
            sb.Append(lines[i].TrimEnd());
        }
        return sb.ToString();
    }

    private static string Unescape(string s)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] != '\\' || i + 1 >= s.Length) { sb.Append(s[i]); continue; }
            char c = s[++i];
            switch (c)
            {
                case 'r': sb.Append('\r'); break;
                case 'n': sb.Append('\n'); break;
                case 't': sb.Append('\t'); break;
                case 'b': sb.Append('\b'); break;
                case '0': sb.Append('\0'); break;
                case 'x':
                    {
                        int v = 0, digits = 0;
                        while (i + 1 < s.Length && digits < 2 && Uri.IsHexDigit(s[i + 1]))
                        {
                            v = v * 16 + Convert.ToInt32(s[++i].ToString(), 16);
                            digits++;
                        }
                        sb.Append((char)v);
                    }
                    break;
                default: sb.Append(c); break;
            }
        }
        return sb.ToString();
    }

    private static string Escape(string s)
    {
        return s.Replace("\r", "\\r").Replace("\n", "\\n").Replace("\t", "\\t");
    }
}
