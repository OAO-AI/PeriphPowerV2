using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace PeriphPower
{
    /// <summary>
    /// Minimal JSON writer. The project deliberately stays on C# 5 / .NET
    /// Framework 4.x with zero third-party references, so the state document
    /// exchanged with the embedded page is built here instead of pulling in
    /// a serializer. Every string goes through Escape(), which is what keeps
    /// device names (they may contain quotes, tabs or CJK) valid JSON.
    /// </summary>
    internal sealed class JsonWriter
    {
        private readonly StringBuilder sb = new StringBuilder(4096);
        private readonly Stack<bool> first = new Stack<bool>();
        private bool pendingName;

        public override string ToString()
        {
            return sb.ToString();
        }

        public JsonWriter BeginObject()
        {
            Separate();
            sb.Append('{');
            first.Push(true);
            return this;
        }

        public JsonWriter EndObject()
        {
            sb.Append('}');
            first.Pop();
            return this;
        }

        public JsonWriter BeginArray()
        {
            Separate();
            sb.Append('[');
            first.Push(true);
            return this;
        }

        public JsonWriter EndArray()
        {
            sb.Append(']');
            first.Pop();
            return this;
        }

        public JsonWriter Name(string name)
        {
            Separate();
            sb.Append('"').Append(Escape(name)).Append("\":");
            pendingName = true;
            return this;
        }

        public JsonWriter String(string value)
        {
            Separate();
            sb.Append('"').Append(Escape(value)).Append('"');
            return this;
        }

        public JsonWriter Number(int value)
        {
            Separate();
            sb.Append(value.ToString(CultureInfo.InvariantCulture));
            return this;
        }

        public JsonWriter Number(double value)
        {
            Separate();
            if (double.IsNaN(value) || double.IsInfinity(value)) { sb.Append('0'); return this; }
            sb.Append(value.ToString("0.###", CultureInfo.InvariantCulture));
            return this;
        }

        public JsonWriter Bool(bool value)
        {
            Separate();
            sb.Append(value ? "true" : "false");
            return this;
        }

        public JsonWriter Null()
        {
            Separate();
            sb.Append("null");
            return this;
        }

        public JsonWriter Raw(string json)
        {
            Separate();
            sb.Append(json);
            return this;
        }

        private void Separate()
        {
            if (pendingName) { pendingName = false; return; }
            if (first.Count == 0) return;
            if (first.Peek()) { first.Pop(); first.Push(false); }
            else sb.Append(',');
        }

        public static string Escape(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            StringBuilder b = new StringBuilder(s.Length + 8);
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': b.Append("\\\""); break;
                    case '\\': b.Append("\\\\"); break;
                    case '\n': b.Append("\\n"); break;
                    case '\r': b.Append("\\r"); break;
                    case '\t': b.Append("\\t"); break;
                    default:
                        if (c < 0x20) b.Append("\\u").Append(((int)c).ToString("x4"));
                        else b.Append(c);
                        break;
                }
            }
            return b.ToString();
        }

        /// <summary>Quotes a single string value, for ad-hoc document fragments.</summary>
        public static string Quote(string s)
        {
            return "\"" + Escape(s) + "\"";
        }
    }
}