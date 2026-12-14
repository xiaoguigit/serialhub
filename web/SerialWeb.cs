// SerialWeb - minimal HTTP/SSE gateway in front of the SerialHub TCP hub.
// Serves a browser monitor page, streams serial data via Server-Sent Events and
// accepts writes via POST. No external dependencies; compiled with the built-in
// .NET Framework csc.exe (C# 5).
//
//   serialweb.exe [--listen 0.0.0.0:8080] [--upstream 127.0.0.1:2101] [--serial "COM1 115200 8n1"]
//
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace SerialWeb
{
    internal static class Program
    {
        private static string upstreamHost = "127.0.0.1";
        private static int upstreamPort = 2101;
        private static string listenAddr = "0.0.0.0";
        private static int listenPort = 8080;
        private static string serialDesc = "";
        private static string webRoot = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "web");
        private static string logPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, @"logs\serialweb.log");
        private static string token = "";
        private static string eventsPath;
        private static string portsPath = "";
        private static readonly string cookieName = "sh_token";

        private static TcpClient upstream;
        private static Stream upstreamStream;
        private static readonly object upLock = new object();
        private static long rxBytes;
        private static long lastRxTicks = Environment.TickCount;
        private static long txBytes;
        private static readonly DateTime startedAt = DateTime.Now;

        private static readonly List<SseClient> viewers = new List<SseClient>();
        private static readonly object viewersLock = new object();

        private const int RecentLimit = 8192;
        private static readonly Queue<byte[]> recent = new Queue<byte[]>();
        private static int recentBytes;
        private static readonly object recentLock = new object();

        private static readonly object logLock = new object();
        private const int MaxBodyBytes = 64 * 1024;
        private const int MaxHttpClients = 64;
        private static int activeHttpClients;

        private static void EventJson(string kind, string detail)
        {
            try
            {
                if (eventsPath == null)
                {
                    string dir = Path.GetDirectoryName(logPath);
                    if (string.IsNullOrEmpty(dir)) dir = ".";
                    eventsPath = Path.Combine(dir, "serialweb-events.jsonl");
                }
                string line = "{\"ts\":\"" + DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss.fffzzz") +
                              "\",\"app\":\"serialweb\",\"ver\":\"" + Version +
                              "\",\"event\":\"" + kind + "\",\"detail\":\"" +
                              (detail ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"}";
                AppendRotated(eventsPath, line + Environment.NewLine);
            }
            catch { }
        }

        private const long LogLimit = 10L * 1024 * 1024;

        /// <summary>Append with 10 MB x 3 rotation so long-running gateways cannot fill the disk.</summary>
        private static void AppendRotated(string path, string text)
        {
            try
            {
                var fi = new FileInfo(path);
                if (fi.Exists && fi.Length > LogLimit)
                {
                    string b1 = path + ".1", b2 = path + ".2", b3 = path + ".3";
                    try
                    {
                        if (File.Exists(b3)) File.Delete(b3);
                        if (File.Exists(b2)) File.Move(b2, b3);
                        if (File.Exists(b1)) File.Move(b1, b2);
                        File.Move(path, b1);
                    }
                    catch { }
                }
                File.AppendAllText(path, text);
            }
            catch { }
        }

        /// <summary>Resolve a URL path under webRoot, rejecting anything that escapes it.</summary>
        private static string SafeWebPath(string root, string urlPath)
        {
            try
            {
                string rel = urlPath.TrimStart('/').Replace('/', Path.DirectorySeparatorChar);
                string rootFull = Path.GetFullPath(root);
                if (!rootFull.EndsWith(Path.DirectorySeparatorChar.ToString()))
                    rootFull += Path.DirectorySeparatorChar;
                string full = Path.GetFullPath(Path.Combine(rootFull, rel));
                return full.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase) ? full : null;
            }
            catch { return null; }
        }

        private static void Log(string msg)
        {
            lock (logLock)
            {
                try
                {
                    AppendRotated(logPath,
                        "[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "] " + msg + "\r\n");
                }
                catch { }
            }
        }

        internal static readonly string Version = ReadVersion();

        private static string ReadVersion()
        {
            try
            {
                var a = System.Reflection.Assembly.GetExecutingAssembly();
                var inf = (System.Reflection.AssemblyInformationalVersionAttribute)
                    System.Attribute.GetCustomAttribute(a, typeof(System.Reflection.AssemblyInformationalVersionAttribute));
                if (inf != null && !string.IsNullOrEmpty(inf.InformationalVersion))
                    return inf.InformationalVersion;
                return a.GetName().Version.ToString();
            }
            catch { return "dev"; }
        }

        private static void Main(string[] args)
        {
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                if (a == "--listen" && i + 1 < args.Length) ParseEndpoint(args[++i], ref listenAddr, ref listenPort);
                else if (a == "--upstream" && i + 1 < args.Length) ParseEndpoint(args[++i], ref upstreamHost, ref upstreamPort);
                else if (a == "--serial" && i + 1 < args.Length) serialDesc = args[++i];
                else if (a == "--webroot" && i + 1 < args.Length) webRoot = args[++i];
                else if (a == "--ports" && i + 1 < args.Length) portsPath = args[++i];
                else if (a == "--log" && i + 1 < args.Length) logPath = args[++i];
                else if (a == "--token" && i + 1 < args.Length) token = args[++i];
                else if (a == "--version" || a == "-v")
                {
                    Console.WriteLine("serialweb " + Version);
                    return;
                }
                else if (a == "--help" || a == "-h")
                {
                    Console.WriteLine("serialweb " + Version);
                    Console.WriteLine("  --listen 0.0.0.0:8080   --upstream 127.0.0.1:2101");
                    Console.WriteLine("  --serial \"COM1 115200 8n1\"  --webroot <dir>  --ports <file>  --log <file>");
                    Console.WriteLine("  --token <secret>        require ?token= (or X-Token) for HTTP/SSE");
                    return;
                }
            }

            Log("starting: listen=" + listenAddr + ":" + listenPort + " upstream=" + upstreamHost + ":" + upstreamPort);

            Thread up = new Thread(UpstreamLoop);
            up.IsBackground = true;
            up.Start();

            TcpListener listener = new TcpListener(IPAddress.Parse(listenAddr), listenPort);
            listener.Start(64);
            Log("http listening on " + listenAddr + ":" + listenPort);
            EventJson("listen", listenAddr + ":" + listenPort + " -> " + upstreamHost + ":" + upstreamPort);

            while (true)
            {
                try
                {
                    TcpClient c = listener.AcceptTcpClient();
                    if (Interlocked.Increment(ref activeHttpClients) > MaxHttpClients)
                    {
                        Interlocked.Decrement(ref activeHttpClients);
                        try { c.Close(); } catch { }
                        continue;
                    }
                    Thread t = new Thread(new ParameterizedThreadStart(HandleClient));
                    t.IsBackground = true;
                    t.Start(c);
                }
                catch (Exception ex)
                {
                    Log("accept error: " + ex.Message);
                    Thread.Sleep(200);
                }
            }
        }

        private static void ParseEndpoint(string s, ref string host, ref int port)
        {
            int idx = s.LastIndexOf(':');
            if (idx > 0)
            {
                host = s.Substring(0, idx);
                int p;
                if (int.TryParse(s.Substring(idx + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out p)) port = p;
            }
            else
            {
                host = s;
            }
        }

        // ---------------------------------------------------------------- upstream

        private static void UpstreamLoop()
        {
            byte[] buf = new byte[8192];
            while (true)
            {
                try
                {
                    TcpClient c = new TcpClient();
                    c.NoDelay = true;
                    c.SendTimeout = 5000;
                    c.ReceiveTimeout = 0;
                    try
                    {
                        c.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
                        c.Client.IOControl(IOControlCode.KeepAliveValues,
                            new byte[] { 1, 0, 0, 0, 0x10, 0x27, 0, 0, 0xE8, 0x03, 0, 0 }, null);
                    }
                    catch { }
                    c.Connect(upstreamHost, upstreamPort);
                    lock (upLock)
                    {
                        upstream = c;
                        upstreamStream = c.GetStream();
                    }
                    Log("upstream connected " + upstreamHost + ":" + upstreamPort);
                EventJson("upstream", "connected");

                    while (true)
                    {
                        int n = upstreamStream.Read(buf, 0, buf.Length);
                        if (n <= 0) break;
                        lastRxTicks = Environment.TickCount;
                        rxBytes += n;
                        byte[] chunk = new byte[n];
                        Buffer.BlockCopy(buf, 0, chunk, 0, n);
                        Broadcast(chunk);
                    }
                }
                catch (Exception ex)
                {
                    Log("upstream error: " + ex.Message);
                }
                finally
                {
                    lock (upLock)
                    {
                        try { if (upstream != null) upstream.Close(); } catch { }
                        upstream = null;
                        upstreamStream = null;
                    }
                }
                Thread.Sleep(1000);
            }
        }

        private static bool SendUpstream(byte[] data)
        {
            lock (upLock)
            {
                if (upstreamStream == null) return false;
                try
                {
                    upstreamStream.Write(data, 0, data.Length);
                    upstreamStream.Flush();
                    txBytes += data.Length;
                    return true;
                }
                catch (Exception ex)
                {
                    Log("write error: " + ex.Message);
                    return false;
                }
            }
        }

        private static void Broadcast(byte[] chunk)
        {
            lock (recentLock)
            {
                recent.Enqueue(chunk);
                recentBytes += chunk.Length;
                while (recentBytes > RecentLimit && recent.Count > 0)
                {
                    recentBytes -= recent.Dequeue().Length;
                }
            }

            SseClient[] snapshot;
            lock (viewersLock)
            {
                if (viewers.Count == 0) return;
                snapshot = viewers.ToArray();
            }
            for (int i = 0; i < snapshot.Length; i++) snapshot[i].Enqueue(chunk);
        }

        private static List<byte[]> RecentSnapshot()
        {
            lock (recentLock) return new List<byte[]>(recent);
        }

        // ---------------------------------------------------------------- http

        private static string QueryValue(string rawPath, string key)
        {
            int q = rawPath.IndexOf('?');
            if (q < 0) return null;
            string query = rawPath.Substring(q + 1);
            foreach (string part in query.Split('&'))
            {
                int eq = part.IndexOf('=');
                if (eq <= 0) continue;
                if (string.Equals(part.Substring(0, eq), key, StringComparison.OrdinalIgnoreCase))
                    return Uri.UnescapeDataString(part.Substring(eq + 1));
            }
            return null;
        }

        private static string HeaderValue(string[] lines, string name)
        {
            for (int i = 1; i < lines.Length; i++)
            {
                int colon = lines[i].IndexOf(':');
                if (colon <= 0) continue;
                if (string.Equals(lines[i].Substring(0, colon).Trim(), name, StringComparison.OrdinalIgnoreCase))
                    return lines[i].Substring(colon + 1).Trim();
            }
            return null;
        }

        private static string CookieValue(string[] lines, string name)
        {
            string cookie = HeaderValue(lines, "Cookie");
            if (string.IsNullOrEmpty(cookie)) return null;
            foreach (string part in cookie.Split(';'))
            {
                int eq = part.IndexOf('=');
                if (eq <= 0) continue;
                if (part.Substring(0, eq).Trim() == name) return part.Substring(eq + 1).Trim();
            }
            return null;
        }

        private static bool FixedEquals(string a, string b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            int diff = 0;
            for (int i = 0; i < a.Length; i++) diff |= a[i] ^ b[i];
            return diff == 0;
        }

        private static bool IsCrossSiteWrite(string[] lines)
        {
            string origin = HeaderValue(lines, "Origin");
            if (string.IsNullOrEmpty(origin)) return false; // CLI and native clients
            string host = HeaderValue(lines, "Host");
            Uri uri;
            if (string.IsNullOrEmpty(host) || !Uri.TryCreate(origin, UriKind.Absolute, out uri)) return true;
            if (uri.Scheme != "http" && uri.Scheme != "https") return true;
            return !string.Equals(uri.Authority, host, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Returns null when authorized, or the extra Set-Cookie header to attach.</summary>
        private static string CheckAuth(string rawPath, string[] lines)
        {
            if (string.IsNullOrEmpty(token)) return "";
            string fromQuery = QueryValue(rawPath, "token");
            if (FixedEquals(fromQuery, token))
                return "Set-Cookie: " + cookieName + "=" + token + "; Path=/; HttpOnly; SameSite=Strict\r\n";
            if (FixedEquals(CookieValue(lines, cookieName), token)) return "";
            if (FixedEquals(HeaderValue(lines, "X-Token"), token)) return "";
            return null;
        }

        private static void RespondUnauthorized(Stream stream)
        {
            string html = "<!doctype html><meta charset=utf-8><title>SerialHub</title>" +
                          "<body style='font:14px system-ui;padding:40px'><h2>需要访问令牌</h2>" +
                          "<p>请使用带 <code>?token=</code> 的地址打开本页，或在请求头里带 <code>X-Token</code>。</p></body>";
            Respond(stream, 401, "Unauthorized", "text/html; charset=utf-8", Encoding.UTF8.GetBytes(html));
        }

        private static void HandleClient(object state)
        {
            TcpClient client = (TcpClient)state;
            NetworkStream stream = null;
            try
            {
                client.NoDelay = true;
                client.ReceiveTimeout = 15000;
                stream = client.GetStream();

                string header = ReadHeader(stream);
                if (header == null) return;

                string[] lines = header.Split(new string[] { "\r\n" }, StringSplitOptions.None);
                string[] requestLine = lines[0].Split(' ');
                if (requestLine.Length < 3) return;
                string method = requestLine[0];
                string rawPath = requestLine[1];
                string path = rawPath;
                if (path.IndexOf('?') >= 0) path = path.Substring(0, path.IndexOf('?'));

                string setCookie = CheckAuth(rawPath, lines);
                if (setCookie == null && path != "/favicon.ico")
                {
                    RespondUnauthorized(stream);
                    return;
                }

                int contentLength = 0;
                string contentType = "";
                for (int i = 1; i < lines.Length; i++)
                {
                    string ln = lines[i];
                    int colon = ln.IndexOf(':');
                    if (colon <= 0) continue;
                    string name = ln.Substring(0, colon).Trim().ToLowerInvariant();
                    string value = ln.Substring(colon + 1).Trim();
                    if (name == "content-length")
                    {
                        if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out contentLength) || contentLength < 0)
                        {
                            Respond(stream, 400, "Bad Request", "text/plain", Encoding.UTF8.GetBytes("invalid content-length"));
                            return;
                        }
                        if (contentLength > MaxBodyBytes)
                        {
                            Respond(stream, 413, "Payload Too Large", "text/plain", Encoding.UTF8.GetBytes("request body too large"));
                            return;
                        }
                    }
                    else if (name == "content-type") contentType = value;
                }

                if (method == "GET" && (path == "/" || path == "/index.html"))
                {
                    string page = SafeWebPath(webRoot, "index.html");
                    if (page == null) { Respond(stream, 404, "Not Found", "text/plain", Encoding.UTF8.GetBytes("not found")); return; }
                    byte[] body = File.ReadAllBytes(page);
                    Respond(stream, 200, "OK", "text/html; charset=utf-8", body, setCookie);
                    return;
                }
                if (method == "GET" && path == "/api/ports") path = "/ports.json";
                if (method == "GET" && (path == "/hub.html" || path == "/ports.json"))
                {
                    string file = path == "/ports.json" && !string.IsNullOrEmpty(portsPath)
                        ? portsPath : SafeWebPath(webRoot, path);
                    if (file != null && File.Exists(file))
                    {
                        string ct = path.EndsWith(".json") ? "application/json; charset=utf-8" : "text/html; charset=utf-8";
                        Respond(stream, 200, "OK", ct, File.ReadAllBytes(file), setCookie);
                    }
                    else Respond(stream, 404, "Not Found", "text/plain", Encoding.UTF8.GetBytes("not found"));
                    return;
                }
                if (method == "GET" && path == "/favicon.ico")
                {
                    string fav = SafeWebPath(webRoot, "favicon.ico");
                    if (fav != null && File.Exists(fav))
                        Respond(stream, 200, "OK", "image/x-icon", File.ReadAllBytes(fav));
                    else
                        Respond(stream, 204, "No Content", "text/plain", new byte[0]);
                    return;
                }
                if (method == "GET" && path == "/api/status")
                {
                    Respond(stream, 200, "OK", "application/json; charset=utf-8", Encoding.UTF8.GetBytes(StatusJson()));
                    return;
                }
                if (method == "GET" && path == "/api/stream")
                {
                    ServeSse(stream, QueryValue(rawPath, "hist") != "0");
                    return;
                }
                if (method == "POST" && path == "/api/send")
                {
                    if (IsCrossSiteWrite(lines))
                    {
                        Respond(stream, 403, "Forbidden", "text/plain", Encoding.UTF8.GetBytes("cross-site serial writes are forbidden"));
                        return;
                    }
                    byte[] body = ReadBody(stream, contentLength);
                    string text = Encoding.UTF8.GetString(body);
                    byte[] data;
                    if (contentType.StartsWith("text/", StringComparison.OrdinalIgnoreCase))
                    {
                        data = Encoding.UTF8.GetBytes(text);
                    }
                    else
                    {
                        string payload = JsonField(text, "data");
                        string encoding = JsonField(text, "encoding");
                        data = (encoding == "hex") ? FromHex(payload) : Encoding.UTF8.GetBytes(payload);
                    }
                    bool ok = SendUpstream(data);
                    if (ok) { BroadcastEvent("tx", data); EventJson("tx", data.Length + " bytes"); }
                    string json = "{\"ok\":" + (ok ? "true" : "false") + ",\"tx\":" + data.Length + "}";
                    Respond(stream, ok ? 200 : 503, ok ? "OK" : "Service Unavailable",
                        "application/json; charset=utf-8", Encoding.UTF8.GetBytes(json));
                    return;
                }

                Respond(stream, 404, "Not Found", "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("not found"));
            }
            catch (Exception ex)
            {
                Log("http error: " + ex.Message);
            }
            finally
            {
                try { if (client != null) client.Close(); } catch { }
                Interlocked.Decrement(ref activeHttpClients);
            }
        }

        private static string ReadHeader(Stream s)
        {
            MemoryStream ms = new MemoryStream();
            int b;
            while ((b = s.ReadByte()) >= 0)
            {
                ms.WriteByte((byte)b);
                if (ms.Length >= 4)
                {
                    byte[] a = ms.GetBuffer();
                    int n = (int)ms.Length;
                    if (a[n - 4] == 13 && a[n - 3] == 10 && a[n - 2] == 13 && a[n - 1] == 10) break;
                }
                if (ms.Length > 16384) return null;
            }
            return Encoding.ASCII.GetString(ms.ToArray());
        }

        private static byte[] ReadBody(Stream s, int length)
        {
            byte[] body = new byte[length];
            int read = 0;
            while (read < length)
            {
                int n = s.Read(body, read, length - read);
                if (n <= 0) break;
                read += n;
            }
            if (read < length) Array.Resize(ref body, read);
            return body;
        }

        private static void Respond(Stream s, int code, string reason, string contentType, byte[] body)
        {
            Respond(s, code, reason, contentType, body, null);
        }

        private static void Respond(Stream s, int code, string reason, string contentType, byte[] body, string extraHeaders)
        {
            string head = "HTTP/1.1 " + code + " " + reason + "\r\n" +
                          "Content-Type: " + contentType + "\r\n" +
                          "Content-Length: " + body.Length + "\r\n" +
                          "Cache-Control: no-store\r\n" +
                          "Server: SerialHub/" + Version + "\r\n" +
                          (string.IsNullOrEmpty(extraHeaders) ? "" : extraHeaders) +
                          "Connection: close\r\n\r\n";
            byte[] h = Encoding.ASCII.GetBytes(head);
            s.Write(h, 0, h.Length);
            if (body.Length > 0) s.Write(body, 0, body.Length);
            s.Flush();
        }

        private static string StatusJson()
        {
            bool up;
            lock (upLock) up = upstreamStream != null;
            int nViewers;
            lock (viewersLock) nViewers = viewers.Count;
            long idle = (Environment.TickCount - lastRxTicks) / 1000;
            if (idle < 0) idle = 0;
            return "{\"version\":\"" + EscapeJson(Version) + "\"," +
                   "\"serial\":\"" + EscapeJson(serialDesc) + "\"," +
                   "\"auth\":" + (string.IsNullOrEmpty(token) ? "false" : "true") + "," +
                   "\"upstream\":" + (up ? "true" : "false") + "," +
                   "\"rx\":" + Interlocked.Read(ref rxBytes) + "," +
                   "\"tx\":" + Interlocked.Read(ref txBytes) + "," +
                   "\"viewers\":" + nViewers + "," +
                   "\"idle\":" + idle + "," +
                   "\"uptime\":" + (long)(DateTime.Now - startedAt).TotalSeconds + "," +
                   "\"upstream_addr\":\"" + upstreamHost + ":" + upstreamPort + "\"}";
        }

        // ---------------------------------------------------------------- sse

        private static void ServeSse(Stream stream, bool replayHistory)
        {
            string head = "HTTP/1.1 200 OK\r\n" +
                          "Content-Type: text/event-stream; charset=utf-8\r\n" +
                          "Cache-Control: no-cache\r\n" +
                          "Connection: keep-alive\r\n" +
                          "X-Accel-Buffering: no\r\n\r\n";
            byte[] h = Encoding.ASCII.GetBytes(head);
            stream.Write(h, 0, h.Length);
            stream.Flush();

            SseClient c = new SseClient(stream);
            lock (viewersLock)
            {
                if (viewers.Count >= 20) return;
                viewers.Add(c);
            }
            Log("viewer attached (" + viewers.Count + ")");

            try
            {
                c.Send(": hello\n\n");
                if (replayHistory)
                {
                    foreach (byte[] hb in RecentSnapshot())
                    {
                        c.Send("event: hist\ndata: " + Convert.ToBase64String(hb) + "\n\n");
                    }
                }
                while (true)
                {
                    Frame f = c.Dequeue(15000);
                    if (f == null)
                    {
                        c.Send(": ping\n\n");   // keeps proxies and browsers awake
                        continue;
                    }
                    string prefix = string.IsNullOrEmpty(f.Event) ? "data: " : "event: " + f.Event + "\ndata: ";
                    c.Send(prefix + Convert.ToBase64String(f.Data) + "\n\n");
                }
            }
            catch
            {
                // browser went away
            }
            finally
            {
                lock (viewersLock) viewers.Remove(c);
                Log("viewer detached (" + viewers.Count + ")");
            }
        }

        private sealed class Frame
        {
            public readonly string Event;
            public readonly byte[] Data;
            public Frame(string ev, byte[] data) { Event = ev; Data = data; }
        }

        private static void BroadcastEvent(string ev, byte[] data)
        {
            SseClient[] snapshot;
            lock (viewersLock)
            {
                if (viewers.Count == 0) return;
                snapshot = viewers.ToArray();
            }
            for (int i = 0; i < snapshot.Length; i++) snapshot[i].Enqueue(ev, data);
        }

        private sealed class SseClient
        {
            private readonly Stream stream;
            private readonly Queue<Frame> queue = new Queue<Frame>();
            private readonly object sync = new object();
            private long dropped;

            public SseClient(Stream s) { stream = s; }

            public void Enqueue(byte[] chunk) { Enqueue("", chunk); }

            public void Enqueue(string ev, byte[] chunk)
            {
                lock (sync)
                {
                    if (queue.Count > 512) { dropped += chunk.Length; return; }
                    queue.Enqueue(new Frame(ev, chunk));
                    Monitor.Pulse(sync);
                }
            }

            public Frame Dequeue(int timeoutMs)
            {
                lock (sync)
                {
                    if (queue.Count == 0) Monitor.Wait(sync, timeoutMs);
                    if (queue.Count == 0)
                    {
                        if (dropped > 0) { dropped = 0; }
                        return null;
                    }
                    return queue.Dequeue();
                }
            }

            public void Send(string text)
            {
                byte[] b = Encoding.UTF8.GetBytes(text);
                stream.Write(b, 0, b.Length);
                stream.Flush();
            }
        }

        // ---------------------------------------------------------------- helpers

        private static string EscapeJson(string s)
        {
            if (s == null) return "";
            StringBuilder sb = new StringBuilder();
            foreach (char ch in s)
            {
                switch (ch)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\t': sb.Append("\\t"); break;
                    default: sb.Append(ch); break;
                }
            }
            return sb.ToString();
        }

        private static string JsonField(string json, string name)
        {
            if (string.IsNullOrEmpty(json)) return "";
            string key = "\"" + name + "\"";
            int i = json.IndexOf(key, StringComparison.Ordinal);
            if (i < 0) return "";
            i = json.IndexOf(':', i + key.Length);
            if (i < 0) return "";
            i++;
            while (i < json.Length && char.IsWhiteSpace(json[i])) i++;
            if (i >= json.Length || json[i] != '"') return "";
            i++;
            StringBuilder sb = new StringBuilder();
            while (i < json.Length)
            {
                char ch = json[i++];
                if (ch == '"') break;
                if (ch == '\\' && i < json.Length)
                {
                    char e = json[i++];
                    switch (e)
                    {
                        case 'n': sb.Append('\n'); break;
                        case 'r': sb.Append('\r'); break;
                        case 't': sb.Append('\t'); break;
                        case 'u':
                            if (i + 4 <= json.Length)
                            {
                                int code = int.Parse(json.Substring(i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                                sb.Append((char)code);
                                i += 4;
                            }
                            break;
                        default: sb.Append(e); break;
                    }
                }
                else sb.Append(ch);
            }
            return sb.ToString();
        }

        private static byte[] FromHex(string s)
        {
            if (string.IsNullOrEmpty(s)) return new byte[0];
            s = s.Replace("0x", " ").Replace("0X", " ");
            var clean = new StringBuilder();
            foreach (string token in s.Split(new char[] { ' ', ',', '\t', '\r', '\n', ';', ':', '-' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var part = new StringBuilder();
                foreach (char ch in token)
                    if (Uri.IsHexDigit(ch)) part.Append(ch);
                if (part.Length == 0) continue;
                if ((part.Length & 1) != 0) clean.Append('0');   // "A" -> "0A"
                clean.Append(part);
            }
            string hex = clean.ToString();
            if (hex.Length % 2 != 0) hex = hex.Substring(0, hex.Length - 1);
            byte[] result = new byte[hex.Length / 2];
            for (int i = 0; i < result.Length; i++)
            {
                result[i] = byte.Parse(hex.Substring(i * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            }
            return result;
        }
    }
}
