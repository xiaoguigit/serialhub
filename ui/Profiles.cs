using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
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
        public static readonly string PortsJson = LogDir + @"\ports.json";
        public static readonly string Log = LogDir + @"\hub4com.log";
        public static readonly string WebLog = LogDir + @"\serialweb.log";
        public static readonly string BuildInfo = ReadBuildInfo();
        public static readonly string Version = ShortVersion(BuildInfo);
        public static readonly string Build = BuildInfo.IndexOf('+') >= 0 ? BuildInfo.Substring(BuildInfo.IndexOf('+') + 1) : "";

        private static string ReadBuildInfo()
        {
            try
            {
                var asm = typeof(Paths).Assembly;
                var inf = (System.Reflection.AssemblyInformationalVersionAttribute)
                    System.Attribute.GetCustomAttribute(asm, typeof(System.Reflection.AssemblyInformationalVersionAttribute));
                if (inf != null && !string.IsNullOrEmpty(inf.InformationalVersion)) return inf.InformationalVersion;
            }
            catch { }
            try
            {
                string f = Root + @"\VERSION";
                if (File.Exists(f)) return File.ReadAllText(f).Trim();
            }
            catch { }
            return "0.0.0";
        }

        private static string ShortVersion(string info)
        {
            int plus = info.IndexOf('+');
            return plus > 0 ? info.Substring(0, plus) : info;
        }
    }

    /// <summary>Settings shared by all profiles ([hub] section).</summary>
    internal static class HubConfig
    {
        public static string Token = "";
        public static int LastTab = 0;
        /// <summary>ANSI 调色板 ansi0..ansi15，RRGGBB；空串表示用默认值。</summary>
        public static readonly string[] AnsiHex = new string[16];
        public static readonly string[] DefaultAnsiHex = new string[]
        {
            "000000","CD0000","00CD00","CDCD00","0000EE","CD00CD","00CDCD","E5E5E5",
            "7F7F7F","FF0000","00FF00","FFFF00","5C5CFF","FF00FF","00FFFF","FFFFFF"
        };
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
            RestoreBackupIfMissing();
            if (!File.Exists(Paths.Ini))
            {
                var recovered = RecoverFromPortsJson();
                if (recovered.Count > 0)
                {
                    try { Save(recovered); } catch { }
                    return recovered;
                }
                return list;
            }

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
            if (values.ContainsKey("hub"))
            {
                string tk;
                if (values["hub"].TryGetValue("token", out tk)) HubConfig.Token = tk;
                string lt;
                if (values["hub"].TryGetValue("last_tab", out lt))
                {
                    int v;
                    if (int.TryParse(lt, out v)) HubConfig.LastTab = v;
                }
            }
            if (values.ContainsKey("colors"))
            {
                var c = values["colors"];
                for (int i = 0; i < 16; i++)
                {
                    string v;
                    if (c.TryGetValue("ansi" + i, out v) && v.Length >= 6)
                        HubConfig.AnsiHex[i] = v.TrimStart('#');
                }
            }
            if (list.Count == 0)
            {
                var rec = RecoverFromPortsJson();
                if (rec.Count > 0)
                {
                    try { Save(rec); } catch { }
                    return rec;
                }
                list.Add(new Profile());
            }
            else if (list.Count == 1 && IsFactoryDefault(list[0]))
            {
                // 旧安装包的 ignoreversion 会覆盖配置；只剩出厂默认而 ports.json 更完整时恢复
                var rec = RecoverFromPortsJson();
                if (rec.Count > 0 && !(rec.Count == 1 && rec[0].TcpPort == list[0].TcpPort))
                {
                    try { Save(rec); } catch { }
                    return rec;
                }
            }
            return list;
        }

        private static bool IsFactoryDefault(Profile p)
        {
            return string.Equals(p.Section, "com1", StringComparison.OrdinalIgnoreCase)
                && string.Equals(p.Port, "COM1", StringComparison.OrdinalIgnoreCase)
                && p.TcpPort == 2101 && p.WebPort == 8080;
        }

        private static void RestoreBackupIfMissing()
        {
            try
            {
                string bak = Paths.Ini + ".bak";
                if (File.Exists(Paths.Ini) || !File.Exists(bak)) return;
                File.Copy(bak, Paths.Ini, false);
            }
            catch { }
        }

        /// <summary>Rebuild profiles from logs\ports.json (last-resort recovery after a config loss).</summary>
        private static List<Profile> RecoverFromPortsJson()
        {
            var list = new List<Profile>();
            try
            {
                string path = Paths.PortsJson;
                if (!File.Exists(path)) return list;
                string json = File.ReadAllText(path);
                var re = new System.Text.RegularExpressions.Regex(
                    "\"section\"\\s*:\\s*\"([^\"]*)\"\\s*,\\s*\"name\"\\s*:\\s*\"([^\"]*)\"" +
                    "\\s*,\\s*\"serial\"\\s*:\\s*\"([^\"]*)\"\\s*,\\s*\"tcp\"\\s*:\\s*(\\d+)" +
                    "\\s*,\\s*\"web\"\\s*:\\s*(\\d+)");
                foreach (System.Text.RegularExpressions.Match m in re.Matches(json))
                {
                    var p = new Profile();
                    p.Section = m.Groups[1].Value;
                    p.Name = m.Groups[2].Value;
                    ParseSerialDesc(p, m.Groups[3].Value);
                    p.TcpPort = Int(m.Groups[4].Value, p.TcpPort);
                    int web = Int(m.Groups[5].Value, 0);
                    if (web > 0) { p.WebPort = web; p.EnableWeb = true; }
                    else p.EnableWeb = false;
                    list.Add(p);
                }
            }
            catch { list.Clear(); }
            return list;
        }

        private static void ParseSerialDesc(Profile p, string desc)
        {
            if (string.IsNullOrEmpty(desc)) return;
            string[] parts = desc.Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length > 0) p.Port = parts[0];
            if (parts.Length > 1) p.Baud = Int(parts[1], p.Baud);
            if (parts.Length > 2 && parts[2].Length >= 3)
            {
                p.Data = parts[2].Substring(0, 1);
                p.Parity = parts[2].Substring(1, 1);
                p.StopBits = parts[2].Substring(2);
            }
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
            try
            {
                if (File.Exists(Paths.Ini)) File.Copy(Paths.Ini, Paths.Ini + ".bak", true);
            }
            catch { }
            var sb = new StringBuilder();
            sb.AppendLine("# SerialHub configuration - one [com*] section per serial port");
            sb.AppendLine("# Edit in the control panel; restart the profile to apply.");
            sb.AppendLine();
            sb.AppendLine("[hub]");
            sb.AppendLine("# optional access token for all web monitors (/api/* and pages)");
            sb.AppendLine("token=" + HubConfig.Token);
            sb.AppendLine("last_tab=" + HubConfig.LastTab);
            sb.AppendLine();
            sb.AppendLine("[colors]");
            sb.AppendLine("# ANSI palette: ansi0-7 normal, ansi8-15 bright, RRGGBB. Empty = built-in default.");
            for (int i = 0; i < 16; i++)
            {
                string v = HubConfig.AnsiHex[i];
                if (string.IsNullOrEmpty(v)) v = HubConfig.DefaultAnsiHex[i];
                sb.AppendLine("ansi" + i + "=" + v);
            }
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
            string temp = Paths.Ini + ".tmp";
            File.WriteAllText(temp, sb.ToString(), new UTF8Encoding(true));
            if (File.Exists(Paths.Ini)) File.Replace(temp, Paths.Ini, null);
            else File.Move(temp, Paths.Ini);
        }
    }

    /// <summary>10 MB x 3 rotating text log shared by all writers.</summary>
    internal static class LogRotator
    {
        private const long MaxBytes = 10L * 1024 * 1024;
        private const int Keep = 3;
        private static readonly object gate = new object();

        public static void Append(string path, string text)
        {
            try
            {
                lock (gate)
                {
                    var fi = new FileInfo(path);
                    if (fi.Exists && fi.Length > MaxBytes)
                    {
                        for (int i = Keep - 1; i >= 1; i--)
                        {
                            string src = path + "." + i, dst = path + "." + (i + 1);
                            if (File.Exists(src)) { if (File.Exists(dst)) File.Delete(dst); File.Move(src, dst); }
                        }
                        if (File.Exists(path + ".1")) File.Delete(path + ".1");
                        File.Move(path, path + ".1");
                    }
                    File.AppendAllText(path, text, new UTF8Encoding(true));
                }
            }
            catch { }
        }
    }

    /// <summary>Map a listening TCP port to the owning process (no WMI, no admin).</summary>
    internal static class PortOwner
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct MIB_TCPROW_OWNER_PID
        {
            public uint state;
            public uint localAddr;
            public uint localPort;
            public uint remoteAddr;
            public uint remotePort;
            public uint owningPid;
        }

        [DllImport("iphlpapi.dll", SetLastError = true)]
        private static extern uint GetExtendedTcpTable(IntPtr pTcpTable, ref int dwOutBufLen,
            bool sort, int ipVersion, int tblClass, uint reserved);

        public static List<int> ListeningPids(int port)
        {
            var result = new List<int>();
            int size = 0;
            GetExtendedTcpTable(IntPtr.Zero, ref size, false, 2, 4, 0);
            if (size <= 0) return result;
            IntPtr buf = Marshal.AllocHGlobal(size);
            try
            {
                if (GetExtendedTcpTable(buf, ref size, false, 2, 4, 0) != 0) return result;
                int rows = Marshal.ReadInt32(buf);
                IntPtr p = (IntPtr)((long)buf + 4);
                int rowSize = Marshal.SizeOf(typeof(MIB_TCPROW_OWNER_PID));
                for (int i = 0; i < rows; i++)
                {
                    var row = (MIB_TCPROW_OWNER_PID)Marshal.PtrToStructure(p, typeof(MIB_TCPROW_OWNER_PID));
                    int localPort = (int)(((row.localPort & 0xFF) << 8) | ((row.localPort >> 8) & 0xFF));
                    if (localPort == port && row.state == 2)       // MIB_TCP_STATE_LISTEN
                    {
                        int pid = (int)row.owningPid;
                        if (pid > 0 && !result.Contains(pid)) result.Add(pid);
                    }
                    p = (IntPtr)((long)p + rowSize);
                }
            }
            finally { Marshal.FreeHGlobal(buf); }
            return result;
        }
    }

    /// <summary>Shared files the web gateways serve (ports catalogue).</summary>
    internal static class HubFiles
    {
        public static void WritePortsJson(List<Profile> profiles, string path, string version)
        {
            var listening = ListeningPorts();
            var sb = new StringBuilder();
            sb.Append("{\"version\":\"").Append(Escape(version)).Append("\",\"updated\":\"")
              .Append(DateTime.Now.ToString("yyyy-MM-ddTHH:mm:sszzz"))
              .Append("\",\"auth\":").Append(string.IsNullOrEmpty(HubConfig.Token) ? "false" : "true")
              .Append(",\"ports\":[");
            for (int i = 0; i < profiles.Count; i++)
            {
                var p = profiles[i];
                if (i > 0) sb.Append(',');
                sb.Append("{\"section\":\"").Append(Escape(p.Section))
                  .Append("\",\"name\":\"").Append(Escape(p.Name))
                  .Append("\",\"serial\":\"").Append(Escape(p.Desc))
                  .Append("\",\"tcp\":").Append(p.TcpPort)
                  .Append(",\"web\":").Append(p.EnableWeb ? p.WebPort : 0)
                  .Append(",\"running\":").Append(listening.Contains(p.TcpPort) ? "true" : "false")
                  .Append('}');
            }
            sb.Append("]}");
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            string temp = path + ".tmp";
            File.WriteAllText(temp, sb.ToString(), new UTF8Encoding(false));
            if (File.Exists(path)) File.Replace(temp, path, null);
            else File.Move(temp, path);
        }

        private static string Escape(string value)
        {
            return (value ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"")
                .Replace("\r", "\\r").Replace("\n", "\\n");
        }

        public static bool IsListening(int port)
        {
            return ListeningPorts().Contains(port);
        }

        /// <summary>Snapshot of all TCP listening ports (one expensive call instead of one per profile).</summary>
        public static HashSet<int> ListeningPorts()
        {
            var set = new HashSet<int>();
            try
            {
                foreach (var ep in System.Net.NetworkInformation.IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners())
                    set.Add(ep.Port);
            }
            catch { }
            return set;
        }
    }

    /// <summary>hub4com + serialweb pair for one profile.</summary>
    internal sealed class ProfileRunner
    {
        public Process Hub;
        public Process Web;
        public bool IsRunning { get { return Hub != null && !Hub.HasExited; } }

        /// <summary>Hub alive and, when enabled, the web gateway alive too.</summary>
        public bool IsHealthy
        {
            get
            {
                if (!IsRunning) return false;
                if (Web == null) return true;          // web disabled for this profile
                return !Web.HasExited;
            }
        }

        public static ProfileRunner Start(Profile p, string webRoot, string logDir, bool waitReady = true)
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
                LogRotator.Append(logFile, "[" + DateTime.Now.ToString("HH:mm:ss") + "] " + e.Data + "\r\n");
            };
            r.Hub.ErrorDataReceived += delegate(object o, DataReceivedEventArgs e)
            {
                if (e.Data == null) return;
                LogRotator.Append(logFile, "[" + DateTime.Now.ToString("HH:mm:ss") + "] ERR " + e.Data + "\r\n");
            };
            r.Hub.Start();
            r.Hub.BeginOutputReadLine();
            r.Hub.BeginErrorReadLine();
            if (waitReady) Thread.Sleep(700);
            if (waitReady && r.Hub.HasExited) throw new IOException("hub4com 退出（端口可能被占用）");

            if (p.EnableWeb && File.Exists(Paths.WebExe))
            {
                var w = new StringBuilder();
                w.Append("--listen 0.0.0.0:").Append(p.WebPort).Append(' ');
                w.Append("--upstream 127.0.0.1:").Append(p.TcpPort).Append(' ');
                w.Append("--serial \"").Append(p.Desc).Append("\" ");
                w.Append("--webroot \"").Append(webRoot).Append("\" ");
                w.Append("--ports \"").Append(Paths.PortsJson).Append("\" ");
                w.Append("--log \"").Append(Path.Combine(logDir, "serialweb-" + p.Section + ".log")).Append('"');
                if (!string.IsNullOrEmpty(HubConfig.Token))
                    w.Append(" --token \"").Append(HubConfig.Token).Append('"');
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
                    LogRotator.Append(wlog, "[" + DateTime.Now.ToString("HH:mm:ss") + "] " + e.Data + "\r\n");
                };
                r.Web.ErrorDataReceived += delegate(object o, DataReceivedEventArgs e)
                {
                    if (e.Data == null) return;
                    LogRotator.Append(wlog, "[" + DateTime.Now.ToString("HH:mm:ss") + "] ERR " + e.Data + "\r\n");
                };
                r.Web.Start();
                r.Web.BeginOutputReadLine();
                r.Web.BeginErrorReadLine();
            }
            return r;
        }

        public void Stop(bool wait = true)
        {
            try
            {
                if (Web != null && !Web.HasExited)
                {
                    Web.Kill();
                    if (wait) Web.WaitForExit(1500);
                }
            }
            catch { }
            try
            {
                if (Hub != null && !Hub.HasExited)
                {
                    Hub.Kill();
                    if (wait) Hub.WaitForExit(1500);
                }
            }
            catch { }
        }
    }
}
