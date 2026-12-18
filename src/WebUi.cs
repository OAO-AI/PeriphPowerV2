using System;
using System.IO;
using System.Reflection;
using System.Text;

namespace PeriphPower
{
    /// <summary>
    /// Loads the page, stylesheet, script and favicon from the exe's managed
    /// resources. Nothing is read from disk at runtime, so the exe stays a
    /// single portable file; only the Edge profile lives in the data folder.
    /// </summary>
    internal static class WebUi
    {
        private const string TokenPlaceholder = "__PERIPHPOWER_TOKEN__";

        private static readonly object Gate = new object();
        private static byte[] indexHtml;
        private static byte[] stylesCss;
        private static byte[] appJs;
        private static byte[] favicon;

        private static byte[] Load(ref byte[] cache, string name)
        {
            if (cache != null) return cache;
            lock (Gate)
            {
                if (cache == null) cache = IconFactory.ResourceBytes(name);
                return cache;
            }
        }

        public static HttpResult Index(string token)
        {
            byte[] raw = Load(ref indexHtml, "PeriphPower.web.index.html");
            if (raw == null) return HttpResult.Plain(500, "index.html missing");
            string html = Encoding.UTF8.GetString(raw);
            html = html.Replace(TokenPlaceholder, token ?? "");
            return HttpResult.Bytes("text/html; charset=utf-8", Encoding.UTF8.GetBytes(html));
        }

        public static HttpResult Styles()
        {
            byte[] raw = Load(ref stylesCss, "PeriphPower.web.styles.css");
            return raw == null ? HttpResult.Plain(404, "not found")
                : HttpResult.Bytes("text/css; charset=utf-8", raw);
        }

        public static HttpResult Script()
        {
            byte[] raw = Load(ref appJs, "PeriphPower.web.app.js");
            return raw == null ? HttpResult.Plain(404, "not found")
                : HttpResult.Bytes("application/javascript; charset=utf-8", raw);
        }

        public static HttpResult Favicon()
        {
            byte[] raw = Load(ref favicon, "PeriphPower.app.ico");
            return raw == null ? HttpResult.Plain(404, "not found")
                : HttpResult.Bytes("image/x-icon", raw);
        }
    }
}