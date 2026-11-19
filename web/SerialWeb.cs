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

        private static TcpClient upstream;
        private static Stream upstreamStream;
        private static readonly object upLock = new object();
        private static long rxBytes;
        private static long txBytes;
        private static readonly DateTime startedAt = DateTime.Now;

        private static readonly List<SseClient> viewers = new List<SseClient>();
        private static readonly object viewersLock = new object();

        private const int RecentLimit = 8192;
        private static readonly Queue<byte[]> recent = new Queue<byte[]>();
        private static int recentBytes;
        private static readonly object recentLock = new object();

        private static readonly object logLock = new object();

        private static void Log(string msg)
        {
            lock (logLock)
            {
                try
                {
                    File.AppendAllText(logPath,
                        "[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "] " + msg + "\r\n");
                }
                catch { }
            }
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
                else if (a == "--log" && i + 1 < args.Length) logPath = args[++i];
            }

            Log("starting: listen=" + listenAddr + ":" + listenPort + " upstream=" + upstreamHost + ":" + upstreamPort);

            Thread up = new Thread(UpstreamLoop);
            up.IsBackground = true;
            up.Start();

            TcpListener listener = new TcpListener(IPAddress.Parse(listenAddr), listenPort);
            listener.Start(64);
            Log("http listening on " + listenAddr + ":" + listenPort);

            while (true)
            {
                try
                {
                    TcpClient c = listener.AcceptTcpClient();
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
                    c.Connect(upstreamHost, upstreamPort);
                    lock (upLock)
                    {
                        upstream = c;
                        upstreamStream = c.GetStream();
                    }
                    Log("upstream connected " + upstreamHost + ":" + upstreamPort);

                    while (true)
                    {
                        int n = upstreamStream.Read(buf, 0, buf.Length);
                        if (n <= 0) break;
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
                string path = requestLine[1];
                if (path.IndexOf('?') >= 0) path = path.Substring(0, path.IndexOf('?'));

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
                        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out contentLength);
                    }
                    else if (name == "content-type") contentType = value;
                }

                if (method == "GET" && (path == "/" || path == "/index.html"))
                {
                    byte[] body = File.ReadAllBytes(Path.Combine(webRoot, "index.html"));
                    Respond(stream, 200, "OK", "text/html; charset=utf-8", body);
                    return;
                }
                if (method == "GET" && path == "/favicon.ico")
                {
                    string fav = Path.Combine(webRoot, "favicon.ico");
                    if (File.Exists(fav))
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
                    ServeSse(stream);
                    return;
                }
                if (method == "POST" && path == "/api/send")
                {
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
                    if (ok) BroadcastEvent("tx", data);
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
            string head = "HTTP/1.1 " + code + " " + reason + "\r\n" +
                          "Content-Type: " + contentType + "\r\n" +
                          "Content-Length: " + body.Length + "\r\n" +
                          "Cache-Control: no-store\r\n" +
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
            return "{\"serial\":\"" + EscapeJson(serialDesc) + "\"," +
                   "\"upstream\":" + (up ? "true" : "false") + "," +
                   "\"rx\":" + Interlocked.Read(ref rxBytes) + "," +
                   "\"tx\":" + Interlocked.Read(ref txBytes) + "," +
                   "\"viewers\":" + nViewers + "," +
                   "\"uptime\":" + (long)(DateTime.Now - startedAt).TotalSeconds + "," +
                   "\"upstream_addr\":\"" + upstreamHost + ":" + upstreamPort + "\"}";
        }

        // ---------------------------------------------------------------- sse

        private static void ServeSse(Stream stream)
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
                foreach (byte[] hb in RecentSnapshot())
                {
                    c.Send("event: hist\ndata: " + Convert.ToBase64String(hb) + "\n\n");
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
            StringBuilder clean = new StringBuilder();
            foreach (char ch in s)
            {
                if (Uri.IsHexDigit(ch)) clean.Append(ch);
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
