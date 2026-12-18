using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace PeriphPower
{
    internal sealed class HttpRequestInfo
    {
        public string Method = "";
        public string Path = "";
        public readonly Dictionary<string, string> Query =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, string> Headers =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public byte[] Body = new byte[0];

        public string BodyText()
        {
            return Encoding.UTF8.GetString(Body);
        }

        public string QueryValue(string name)
        {
            string v;
            return Query.TryGetValue(name, out v) ? v : "";
        }
    }

    internal sealed class HttpResult
    {
        public int Status = 200;
        public string ContentType = "text/plain; charset=utf-8";
        public byte[] Body = new byte[0];
        public string ExtraHeaders = "";

        public static HttpResult Ok()
        {
            return Text("ok");
        }

        public static HttpResult Text(string text)
        {
            HttpResult r = new HttpResult();
            r.Body = Encoding.UTF8.GetBytes(text ?? "");
            return r;
        }

        public static HttpResult Json(string json)
        {
            HttpResult r = new HttpResult();
            r.ContentType = "application/json; charset=utf-8";
            r.Body = Encoding.UTF8.GetBytes(json ?? "{}");
            return r;
        }

        public static HttpResult Bytes(string contentType, byte[] body)
        {
            HttpResult r = new HttpResult();
            r.ContentType = contentType;
            r.Body = body ?? new byte[0];
            return r;
        }

        public static HttpResult Error(int status, string message)
        {
            HttpResult r = Json("{\"ok\":false,\"error\":" + JsonWriter.Quote(message) + "}");
            r.Status = status;
            return r;
        }

        public static HttpResult Plain(int status, string message)
        {
            HttpResult r = Text(message);
            r.Status = status;
            return r;
        }
    }

    /// <summary>
    /// Hand-written HTTP/1.1 server bound to 127.0.0.1 only.
    ///
    /// HttpListener is deliberately NOT used: it requires a URL ACL reservation
    /// (administrator) before it will accept a non-loopback-style prefix, while
    /// a plain TcpListener needs no privilege at all. Every request is answered
    /// on its own connection and the socket is closed, which is plenty for a
    /// page polling once per second.
    ///
    /// Guards: Host must be 127.0.0.1:port or localhost:port, a present Origin
    /// must be same-origin, and every /api/ path except /api/health needs the
    /// per-launch random token that is injected into the page.
    /// </summary>
    internal sealed class HttpServer : IDisposable
    {
        private readonly Func<HttpRequestInfo, HttpResult> handler;
        private readonly string token;
        private TcpListener listener;
        private Thread thread;
        private volatile bool running;

        public int Port { get; private set; }

        public HttpServer(int preferredPort, Func<HttpRequestInfo, HttpResult> handler)
        {
            this.handler = handler;
            this.token = NewToken();
            Port = preferredPort;
        }

        public string Token { get { return token; } }

        private static string NewToken()
        {
            byte[] raw = new byte[32];
            using (System.Security.Cryptography.RandomNumberGenerator rng =
                System.Security.Cryptography.RandomNumberGenerator.Create())
            {
                rng.GetBytes(raw);
            }
            StringBuilder sb = new StringBuilder(64);
            foreach (byte b in raw) sb.Append(b.ToString("x2"));
            return sb.ToString();
        }

        public void Start()
        {
            for (int i = 0; i < 21; i++)
            {
                TcpListener candidate = null;
                try
                {
                    candidate = new TcpListener(IPAddress.Loopback, Port);
                    candidate.Start(64);
                    listener = candidate;
                    thread = new Thread(Loop);
                    thread.IsBackground = true;
                    thread.Start();
                    running = true;
                    return;
                }
                catch (SocketException)
                {
                    if (candidate != null)
                    {
                        try { candidate.Stop(); } catch (Exception) { }
                    }
                    Port++;
                }
            }
            throw new InvalidOperationException("没有可用的本地端口");
        }

        public void Stop()
        {
            running = false;
            try { if (listener != null) listener.Stop(); } catch (Exception) { }
            listener = null;
        }

        public void Dispose()
        {
            Stop();
        }

        private void Loop()
        {
            while (running)
            {
                TcpClient client = null;
                try
                {
                    client = listener.AcceptTcpClient();
                    ThreadPool.QueueUserWorkItem(HandleClient, client);
                }
                catch (Exception)
                {
                    if (client != null) { try { client.Close(); } catch (Exception) { } }
                    if (!running) return;
                    Thread.Sleep(50);
                }
            }
        }

        private void HandleClient(object state)
        {
            TcpClient client = (TcpClient)state;
            try
            {
                client.NoDelay = true;
                client.ReceiveTimeout = 10000;
                client.SendTimeout = 10000;
                using (NetworkStream stream = client.GetStream())
                {
                    HttpRequestInfo req;
                    if (!TryReadRequest(stream, out req))
                    {
                        WriteResponse(stream, HttpResult.Plain(400, "bad request"), false);
                        return;
                    }

                    HttpResult guard = Validate(req);
                    HttpResult result;
                    if (guard != null) result = guard;
                    else
                    {
                        try { result = handler(req); }
                        catch (Exception) { result = HttpResult.Error(500, "internal error"); }
                    }
                    if (result == null) result = HttpResult.Error(404, "not found");
                    WriteResponse(stream, result, req.Path == "/" || req.Path.EndsWith(".html"));
                }
            }
            catch (Exception)
            {
            }
            finally
            {
                try { client.Close(); } catch (Exception) { }
            }
        }

        private HttpResult Validate(HttpRequestInfo req)
        {
            string host = "";
            req.Headers.TryGetValue("Host", out host);
            host = (host ?? "").Trim().ToLowerInvariant();
            string expected = "127.0.0.1:" + Port.ToString(CultureInfo.InvariantCulture);
            string expectedLocal = "localhost:" + Port.ToString(CultureInfo.InvariantCulture);
            if (host != expected && host != expectedLocal) return HttpResult.Error(403, "forbidden host");

            string origin = "";
            if (req.Headers.TryGetValue("Origin", out origin) && origin.Length > 0)
            {
                string o = origin.Trim().ToLowerInvariant();
                if (o != "http://" + expected && o != "http://" + expectedLocal)
                    return HttpResult.Error(403, "forbidden origin");
            }

            string path = req.Path ?? "";
            if (!path.StartsWith("/api/", StringComparison.OrdinalIgnoreCase)) return null;
            if (path.Equals("/api/health", StringComparison.OrdinalIgnoreCase)) return null;

            string supplied = "";
            req.Headers.TryGetValue("X-PeriphPower-Token", out supplied);
            if (supplied == null || supplied != token) return HttpResult.Error(403, "forbidden token");
            return null;
        }

        private static bool TryReadRequest(NetworkStream stream, out HttpRequestInfo req)
        {
            req = null;
            byte[] buffer = new byte[8192];
            MemoryStream head = new MemoryStream();
            int headerEnd = -1;
            while (headerEnd < 0)
            {
                int n = stream.Read(buffer, 0, buffer.Length);
                if (n <= 0) return false;
                head.Write(buffer, 0, n);
                if (head.Length > 65536) return false;
                byte[] all = head.GetBuffer();
                headerEnd = IndexOfHeaderEnd(all, (int)head.Length);
            }

            byte[] headerBytes = head.ToArray();
            string headerText = Encoding.UTF8.GetString(headerBytes, 0, headerEnd);
            string[] lines = headerText.Split(new string[] { "\r\n" }, StringSplitOptions.None);
            if (lines.Length == 0) return false;

            string[] parts = lines[0].Split(' ');
            if (parts.Length < 3) return false;

            HttpRequestInfo info = new HttpRequestInfo();
            info.Method = parts[0].ToUpperInvariant();
            string target = parts[1];
            int q = target.IndexOf('?');
            if (q >= 0)
            {
                info.Path = target.Substring(0, q);
                ParseQuery(target.Substring(q + 1), info.Query);
            }
            else info.Path = target;

            for (int i = 1; i < lines.Length; i++)
            {
                string line = lines[i];
                if (line.Length == 0) continue;
                int colon = line.IndexOf(':');
                if (colon <= 0) continue;
                string name = line.Substring(0, colon).Trim();
                string value = line.Substring(colon + 1).Trim();
                if (!info.Headers.ContainsKey(name)) info.Headers[name] = value;
            }

            int contentLength = 0;
            string cl;
            if (info.Headers.TryGetValue("Content-Length", out cl))
            {
                int.TryParse(cl, out contentLength);
                if (contentLength < 0 || contentLength > 262144) return false;
            }

            int already = headerBytes.Length - (headerEnd + 4);
            if (already < 0) already = 0;
            byte[] body = new byte[contentLength];
            int copied = Math.Min(already, contentLength);
            if (copied > 0) Array.Copy(headerBytes, headerEnd + 4, body, 0, copied);
            int readTotal = copied;
            while (readTotal < contentLength)
            {
                int n = stream.Read(body, readTotal, contentLength - readTotal);
                if (n <= 0) break;
                readTotal += n;
            }
            if (readTotal != contentLength) return false;
            info.Body = body;
            req = info;
            return true;
        }

        private static int IndexOfHeaderEnd(byte[] data, int length)
        {
            for (int i = 0; i + 3 < length; i++)
            {
                if (data[i] == 13 && data[i + 1] == 10 && data[i + 2] == 13 && data[i + 3] == 10)
                    return i;
            }
            return -1;
        }

        private static void ParseQuery(string query, Dictionary<string, string> into)
        {
            foreach (string pair in query.Split('&'))
            {
                if (pair.Length == 0) continue;
                int eq = pair.IndexOf('=');
                string name = eq >= 0 ? pair.Substring(0, eq) : pair;
                string value = eq >= 0 ? pair.Substring(eq + 1) : "";
                try
                {
                    name = Uri.UnescapeDataString(name.Replace('+', ' '));
                    value = Uri.UnescapeDataString(value.Replace('+', ' '));
                }
                catch (Exception) { }
                if (!into.ContainsKey(name)) into[name] = value;
            }
        }

        private static void WriteResponse(NetworkStream stream, HttpResult r, bool html)
        {
            byte[] body = r.Body ?? new byte[0];
            StringBuilder head = new StringBuilder();
            head.Append("HTTP/1.1 ").Append(r.Status).Append(' ').Append(Reason(r.Status)).Append("\r\n");
            head.Append("Content-Type: ").Append(r.ContentType).Append("\r\n");
            head.Append("Content-Length: ").Append(body.Length.ToString(CultureInfo.InvariantCulture)).Append("\r\n");
            head.Append("Cache-Control: no-store\r\n");
            head.Append("X-Content-Type-Options: nosniff\r\n");
            head.Append("Referrer-Policy: no-referrer\r\n");
            if (html)
                head.Append("Content-Security-Policy: default-src 'self'; style-src 'self' 'unsafe-inline'; script-src 'self'; img-src 'self' data:\r\n");
            if (!string.IsNullOrEmpty(r.ExtraHeaders)) head.Append(r.ExtraHeaders);
            head.Append("Connection: close\r\n\r\n");
            byte[] headBytes = Encoding.ASCII.GetBytes(head.ToString());
            stream.Write(headBytes, 0, headBytes.Length);
            if (body.Length > 0) stream.Write(body, 0, body.Length);
            stream.Flush();
        }

        private static string Reason(int status)
        {
            switch (status)
            {
                case 200: return "OK";
                case 204: return "No Content";
                case 400: return "Bad Request";
                case 403: return "Forbidden";
                case 404: return "Not Found";
                case 405: return "Method Not Allowed";
                default: return "Internal Server Error";
            }
        }
    }
}