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
using Microsoft.Win32;

namespace SerialHubUi
{
    internal static class Paths
    {
        public static readonly string Root = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
        public static readonly string Ini = Root + @"\etc\serialhub.ini";
        public static readonly string HubExe = Root + @"\bin\hub4com.exe";
        public static readonly string WebExe = Root + @"\bin\serialweb.exe";
        public static readonly string WebRoot = Root + @"\web";
        public static readonly string LogDir = Root + @"\logs";
        public static readonly string Log = LogDir + @"\hub4com.log";
        public static readonly string WebLog = LogDir + @"\serialweb.log";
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

    /// <summary>One serial port = one profile (own TCP port and web port).</summary>
    internal sealed class Profile
    {
        public string Section = "com1";
        public string Name = "COM1";
        public string Port = "COM1";
        public int Baud = 115200;
        public string Data = "8";
        public string Parity = "n";
        public string StopBits = "1";
        public string Flow = "none";
        public int TcpPort = 2101;
        public int WebPort = 8080;
        public int Slots = 12;
        public bool EnableWeb = true;

        public string Desc { get { return Port + " " + Baud + " " + Data + Parity + StopBits; } }
        public string Label { get { return Name + " (" + Port + ")"; } }
    }

    internal static class ProfileStore
    {
        /// <summary>Reads [com*] sections; migrates the old single-port config on first run.</summary>
        public static List<Profile> Load()
        {
            var list = new List<Profile>();
            if (!File.Exists(Paths.Ini)) return list;

            string section = "";
            var values = new Dictionary<string, Dictionary<string, string>>();
            foreach (string raw in File.ReadAllLines(Paths.Ini))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#") || line.StartsWith(";")) continue;
                if (line.StartsWith("[") && line.EndsWith("]"))
                {
                    section = line.Substring(1, line.Length - 2).Trim().ToLowerInvariant();
                    if (!values.ContainsKey(section)) values[section] = new Dictionary<string, string>();
                    continue;
                }
                int eq = line.IndexOf('=');
                if (eq > 0 && values.ContainsKey(section))
                    values[section][line.Substring(0, eq).Trim().ToLowerInvariant()] = line.Substring(eq + 1).Trim();
            }

            int webSeq = 8080, tcpSeq = 2101;
            foreach (var kv in values)
            {
                if (!kv.Key.StartsWith("com")) continue;
                var d = kv.Value;
                var p = new Profile();
                p.Section = kv.Key;
                p.Port = Get(d, "port", "COM1");
                p.Name = Get(d, "name", p.Port);
                p.Baud = Int(Get(d, "baud", "115200"), 115200);
                p.Data = Get(d, "data", "8");
                p.Parity = Get(d, "parity", "n");
                p.StopBits = Get(d, "stop", "1");
                p.Flow = Get(d, "flow", "none");
                p.Slots = Int(Get(d, "slots", "12"), 12);
                p.TcpPort = Int(Get(d, "tcp_port", (tcpSeq++).ToString()), 2101);
                p.WebPort = Int(Get(d, "web_port", (webSeq++).ToString()), 8080);
                p.EnableWeb = Get(d, "enable_web", "1") != "0";
                list.Add(p);
            }

            if (list.Count == 0 && values.ContainsKey("serial"))
            {
                // migrate the old single-port layout
                var s = values["serial"];
                var n = values.ContainsKey("net") ? values["net"] : new Dictionary<string, string>();
                var w = values.ContainsKey("web") ? values["web"] : new Dictionary<string, string>();
                var p = new Profile();
                p.Section = "com1";
                p.Port = Get(s, "port", "COM1");
                p.Name = p.Port;
                p.Baud = Int(Get(s, "baud", "115200"), 115200);
                p.Data = Get(s, "data", "8");
                p.Parity = Get(s, "parity", "n");
                p.StopBits = Get(s, "stop", "1");
                p.Flow = Get(s, "flow", "none");
                p.TcpPort = Int(Get(n, "tcp_port", "2101"), 2101);
                p.WebPort = Int(Get(w, "port", "8080"), 8080);
                p.Slots = Int(Get(n, "max_clients", "12"), 12);
                p.EnableWeb = Get(w, "enabled", "1") != "0";
                list.Add(p);
            }
            if (list.Count == 0)
            {
                list.Add(new Profile());
            }
            return list;
        }

        private static string Get(Dictionary<string, string> d, string k, string def)
        {
            string v;
            return d.TryGetValue(k, out v) && v.Length > 0 ? v : def;
        }

        private static int Int(string s, int def)
        {
            int v;
            return int.TryParse(s, out v) ? v : def;
        }

        public static void Save(List<Profile> profiles)
        {
            var sb = new StringBuilder();
            sb.AppendLine("# SerialHub configuration - one [com*] section per serial port");
            sb.AppendLine("# Edit in the control panel; restart the profile to apply.");
            sb.AppendLine();
            foreach (var p in profiles)
            {
                sb.AppendLine("[" + p.Section + "]");
                sb.AppendLine("name=" + p.Name);
                sb.AppendLine("port=" + p.Port);
                sb.AppendLine("baud=" + p.Baud);
                sb.AppendLine("data=" + p.Data);
                sb.AppendLine("parity=" + p.Parity);
                sb.AppendLine("stop=" + p.StopBits);
                sb.AppendLine("flow=" + p.Flow);
                sb.AppendLine("tcp_port=" + p.TcpPort);
                sb.AppendLine("web_port=" + p.WebPort);
                sb.AppendLine("slots=" + p.Slots);
                sb.AppendLine("enable_web=" + (p.EnableWeb ? "1" : "0"));
                sb.AppendLine();
            }
            Directory.CreateDirectory(Path.GetDirectoryName(Paths.Ini));
            File.WriteAllText(Paths.Ini, sb.ToString());
        }
    }

    /// <summary>hub4com + serialweb pair for one profile.</summary>
    internal sealed class ProfileRunner
    {
        public Process Hub;
        public Process Web;
        public bool IsRunning { get { return Hub != null && !Hub.HasExited; } }

        public static ProfileRunner Start(Profile p, string webRoot, string logDir)
        {
            if (!File.Exists(Paths.HubExe)) throw new IOException("missing " + Paths.HubExe);
            var r = new ProfileRunner();

            var a = new StringBuilder();
            a.Append("--route=All:All --use-driver=tcp ");
            for (int i = 0; i < Math.Max(1, p.Slots); i++) a.Append("*").Append(p.TcpPort).Append(' ');
            a.Append("--use-driver=serial ");
            a.Append("--baud=").Append(p.Baud).Append(' ');
            a.Append("--data=").Append(p.Data).Append(' ');
            a.Append("--parity=").Append(p.Parity).Append(' ');
            a.Append("--stop=").Append(p.StopBits).Append(' ');
            a.Append("--octs=").Append(p.Flow == "cts" ? "on" : "off").Append(' ');
            a.Append("--odsr=off ");
            a.Append("\\\\.\\").Append(p.Port);

            var psi = new ProcessStartInfo(Paths.HubExe, a.ToString());
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            psi.WorkingDirectory = Paths.Root;

            r.Hub = new Process();
            r.Hub.StartInfo = psi;
            string logFile = Path.Combine(logDir, "hub4com-" + p.Section + ".log");
            r.Hub.OutputDataReceived += delegate(object o, DataReceivedEventArgs e)
            {
                if (e.Data == null) return;
                try { File.AppendAllText(logFile, "[" + DateTime.Now.ToString("HH:mm:ss") + "] " + e.Data + "\r\n"); } catch { }
            };
            r.Hub.ErrorDataReceived += delegate(object o, DataReceivedEventArgs e)
            {
                if (e.Data == null) return;
                try { File.AppendAllText(logFile, "[" + DateTime.Now.ToString("HH:mm:ss") + "] ERR " + e.Data + "\r\n"); } catch { }
            };
            r.Hub.Start();
            r.Hub.BeginOutputReadLine();
            r.Hub.BeginErrorReadLine();
            Thread.Sleep(700);
            if (r.Hub.HasExited) throw new IOException("hub4com 退出（端口可能被占用）");

            if (p.EnableWeb && File.Exists(Paths.WebExe))
            {
                var w = new StringBuilder();
                w.Append("--listen 0.0.0.0:").Append(p.WebPort).Append(' ');
                w.Append("--upstream 127.0.0.1:").Append(p.TcpPort).Append(' ');
                w.Append("--serial \"").Append(p.Desc).Append("\" ");
                w.Append("--webroot \"").Append(webRoot).Append("\" ");
                w.Append("--log \"").Append(Path.Combine(logDir, "serialweb-" + p.Section + ".log")).Append('"');
                var wpsi = new ProcessStartInfo(Paths.WebExe, w.ToString());
                wpsi.UseShellExecute = false;
                wpsi.CreateNoWindow = true;
                wpsi.RedirectStandardOutput = true;      // don't inherit the caller's console
                wpsi.RedirectStandardError = true;
                wpsi.WorkingDirectory = Paths.Root;
                string wlog = Path.Combine(logDir, "serialweb-" + p.Section + ".log");
                r.Web = new Process();
                r.Web.StartInfo = wpsi;
                r.Web.OutputDataReceived += delegate(object o, DataReceivedEventArgs e)
                {
                    if (e.Data == null) return;
                    try { File.AppendAllText(wlog, "[" + DateTime.Now.ToString("HH:mm:ss") + "] " + e.Data + "\r\n"); } catch { }
                };
                r.Web.ErrorDataReceived += delegate(object o, DataReceivedEventArgs e)
                {
                    if (e.Data == null) return;
                    try { File.AppendAllText(wlog, "[" + DateTime.Now.ToString("HH:mm:ss") + "] ERR " + e.Data + "\r\n"); } catch { }
                };
                r.Web.Start();
                r.Web.BeginOutputReadLine();
                r.Web.BeginErrorReadLine();
            }
            return r;
        }

        public void Stop()
        {
            try { if (Web != null && !Web.HasExited) { Web.Kill(); Web.WaitForExit(1500); } } catch { }
            try { if (Hub != null && !Hub.HasExited) { Hub.Kill(); Hub.WaitForExit(1500); } } catch { }
        }
    }
}
