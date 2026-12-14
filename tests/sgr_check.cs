// Shared SGR vector checker for the panel terminal (C# side).
// Compiled by tests\run-all.ps1 together with ui\TermScreen.cs.
using System;
using System.Drawing;
using System.IO;
using System.Text;
using SerialHubUi;

internal static class SgrCheck
{
    private static int Main(string[] args)
    {
        string file = args.Length > 0 ? args[0] : @"tests\sgr-vectors.txt";
        if (!File.Exists(file)) { Console.Error.WriteLine("missing " + file); return 2; }

        int pass = 0, fail = 0;
        foreach (string raw in File.ReadAllLines(file))
        {
            string line = raw.Trim();
            if (line.Length == 0 || line.StartsWith("#")) continue;
            string[] parts = line.Split('|');
            if (parts.Length < 4) { Console.Error.WriteLine("bad vector: " + line); fail++; continue; }

            string code = parts[0].Trim();
            string[] rgb = parts[1].Trim().Split(',');
            int r = int.Parse(rgb[0]), g = int.Parse(rgb[1]), b = int.Parse(rgb[2]);
            bool bold = parts[2].Trim() == "1";
            bool underline = parts[3].Trim() == "1";

            var screen = new TermScreen(20, 3);
            screen.Feed(Encoding.ASCII.GetBytes("\u001b[" + code + "mX"));
            int id = screen.StyleId(0, 0);
            var st = screen.StyleAt(id);
            bool ok = st != null && st.Fg.HasValue &&
                      st.Fg.Value.R == r && st.Fg.Value.G == g && st.Fg.Value.B == b &&
                      st.Bold == bold && st.Underline == underline &&
                      st.Fg.Value.A == 255;

            if (ok) { pass++; Console.WriteLine("PASS  sgr " + code); }
            else
            {
                fail++;
                Console.WriteLine("FAIL  sgr " + code +
                    " got=" + (st != null && st.Fg.HasValue
                        ? (st.Fg.Value.R + "," + st.Fg.Value.G + "," + st.Fg.Value.B +
                           " bold=" + st.Bold + " underline=" + st.Underline)
                        : "(none)"));
            }
        }
        Console.WriteLine();
        Console.WriteLine("sgr vectors: {0} passed, {1} failed", pass, fail);
        return fail == 0 ? 0 : 1;
    }
}
