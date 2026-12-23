// ReStage core: a small, dependency-free JSON reader/writer.
// Parses into Dictionary<string,object>, List<object>, double, string, bool and null.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace ReStage.Core
{
    public static class MiniJson
    {
        public static object Parse(string json)
        {
            if (json == null) throw new ArgumentNullException(nameof(json));
            var p = new Parser(json);
            object v = p.ParseValue();
            p.SkipWs();
            if (!p.End) throw new FormatException($"Unexpected trailing characters at {p.Pos}");
            return v;
        }

        public static string Serialize(object value, bool pretty = true)
        {
            var sb = new StringBuilder();
            Write(sb, value, pretty, 0);
            return sb.ToString();
        }

        // ---------- helpers for typed access ----------
        public static Dictionary<string, object> Obj(object o) => o as Dictionary<string, object>;
        public static List<object> Arr(object o) => o as List<object>;

        public static object Get(Dictionary<string, object> d, string key) => d != null && d.TryGetValue(key, out var v) ? v : null;
        public static double Num(Dictionary<string, object> d, string key, double def = 0) => Get(d, key) is double x ? x : def;
        public static int Int(Dictionary<string, object> d, string key, int def = 0) => Get(d, key) is double x ? (int)Math.Round(x) : def;
        public static string Str(Dictionary<string, object> d, string key, string def = null) => Get(d, key) is string s ? s : def;
        public static bool Bool(Dictionary<string, object> d, string key, bool def = false) => Get(d, key) is bool b ? b : def;

        public static double[] NumArray(object o)
        {
            var a = Arr(o);
            if (a == null) return null;
            var r = new double[a.Count];
            for (int i = 0; i < a.Count; i++) r[i] = a[i] is double x ? x : 0;
            return r;
        }

        public static List<string> StrList(object o)
        {
            var a = Arr(o);
            var r = new List<string>();
            if (a == null) return r;
            foreach (var x in a) if (x is string s) r.Add(s);
            return r;
        }

        // ---------- parser ----------
        class Parser
        {
            readonly string s; int i;
            public Parser(string s) { this.s = s; }
            public bool End => i >= s.Length;
            public int Pos => i;

            public void SkipWs()
            {
                while (i < s.Length)
                {
                    char c = s[i];
                    if (c == ' ' || c == '\t' || c == '\n' || c == '\r') { i++; continue; }
                    // tolerate // line comments in hand-written data files
                    if (c == '/' && i + 1 < s.Length && s[i + 1] == '/') { while (i < s.Length && s[i] != '\n') i++; continue; }
                    break;
                }
            }

            public object ParseValue()
            {
                SkipWs();
                if (End) throw new FormatException("Unexpected end of JSON");
                char c = s[i];
                switch (c)
                {
                    case '{': return ParseObject();
                    case '[': return ParseArray();
                    case '"': return ParseString();
                    case 't': Expect("true"); return true;
                    case 'f': Expect("false"); return false;
                    case 'n': Expect("null"); return null;
                    default: return ParseNumber();
                }
            }

            void Expect(string word)
            {
                if (string.CompareOrdinal(s, i, word, 0, word.Length) != 0) throw new FormatException($"Expected '{word}' at {i}");
                i += word.Length;
            }

            Dictionary<string, object> ParseObject()
            {
                var d = new Dictionary<string, object>();
                i++; // {
                SkipWs();
                if (i < s.Length && s[i] == '}') { i++; return d; }
                while (true)
                {
                    SkipWs();
                    if (s[i] != '"') throw new FormatException($"Expected key string at {i}");
                    string key = ParseString();
                    SkipWs();
                    if (s[i] != ':') throw new FormatException($"Expected ':' at {i}");
                    i++;
                    d[key] = ParseValue();
                    SkipWs();
                    if (s[i] == ',') { i++; SkipWs(); if (s[i] == '}') { i++; return d; } continue; } // allow trailing comma
                    if (s[i] == '}') { i++; return d; }
                    throw new FormatException($"Expected ',' or '}}' at {i}");
                }
            }

            List<object> ParseArray()
            {
                var a = new List<object>();
                i++; // [
                SkipWs();
                if (i < s.Length && s[i] == ']') { i++; return a; }
                while (true)
                {
                    a.Add(ParseValue());
                    SkipWs();
                    if (s[i] == ',') { i++; SkipWs(); if (s[i] == ']') { i++; return a; } continue; }
                    if (s[i] == ']') { i++; return a; }
                    throw new FormatException($"Expected ',' or ']' at {i}");
                }
            }

            string ParseString()
            {
                var sb = new StringBuilder();
                i++; // opening quote
                while (i < s.Length)
                {
                    char c = s[i++];
                    if (c == '"') return sb.ToString();
                    if (c != '\\') { sb.Append(c); continue; }
                    char e = s[i++];
                    switch (e)
                    {
                        case '"': sb.Append('"'); break;
                        case '\\': sb.Append('\\'); break;
                        case '/': sb.Append('/'); break;
                        case 'b': sb.Append('\b'); break;
                        case 'f': sb.Append('\f'); break;
                        case 'n': sb.Append('\n'); break;
                        case 'r': sb.Append('\r'); break;
                        case 't': sb.Append('\t'); break;
                        case 'u':
                            sb.Append((char)int.Parse(s.Substring(i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                            i += 4; break;
                        default: throw new FormatException($"Bad escape at {i}");
                    }
                }
                throw new FormatException("Unterminated string");
            }

            double ParseNumber()
            {
                int start = i;
                while (i < s.Length && "+-0123456789.eE".IndexOf(s[i]) >= 0) i++;
                if (start == i) throw new FormatException($"Unexpected character '{s[i]}' at {i}");
                return double.Parse(s.Substring(start, i - start), NumberStyles.Float, CultureInfo.InvariantCulture);
            }
        }

        // ---------- writer ----------
        static void Write(StringBuilder sb, object v, bool pretty, int depth)
        {
            switch (v)
            {
                case null: sb.Append("null"); return;
                case string str: WriteString(sb, str); return;
                case bool b: sb.Append(b ? "true" : "false"); return;
                case double d: sb.Append(FormatNum(d)); return;
                case float f: sb.Append(FormatNum(f)); return;
                case int n: sb.Append(n.ToString(CultureInfo.InvariantCulture)); return;
                case long l: sb.Append(l.ToString(CultureInfo.InvariantCulture)); return;
                case IDictionary dict:
                {
                    if (dict.Count == 0) { sb.Append("{}"); return; }
                    sb.Append('{');
                    bool first = true;
                    foreach (DictionaryEntry kv in dict)
                    {
                        if (!first) sb.Append(',');
                        first = false;
                        if (pretty) { sb.Append('\n'); Indent(sb, depth + 1); }
                        WriteString(sb, kv.Key.ToString());
                        sb.Append(pretty ? ": " : ":");
                        Write(sb, kv.Value, pretty, depth + 1);
                    }
                    if (pretty) { sb.Append('\n'); Indent(sb, depth); }
                    sb.Append('}');
                    return;
                }
                case IEnumerable list:
                {
                    var items = new List<object>();
                    foreach (var x in list) items.Add(x);
                    if (items.Count == 0) { sb.Append("[]"); return; }
                    // keep short numeric arrays (points, sizes) on one line
                    bool inline = !pretty || IsFlat(items);
                    sb.Append('[');
                    for (int k = 0; k < items.Count; k++)
                    {
                        if (k > 0) sb.Append(inline && pretty ? ", " : ",");
                        if (!inline) { sb.Append('\n'); Indent(sb, depth + 1); }
                        Write(sb, items[k], pretty, depth + 1);
                    }
                    if (!inline) { sb.Append('\n'); Indent(sb, depth); }
                    sb.Append(']');
                    return;
                }
                default: WriteString(sb, v.ToString()); return;
            }
        }

        static bool IsFlat(List<object> items)
        {
            if (items.Count > 12) return false;
            foreach (var x in items)
            {
                if (x is double || x is float || x is int || x is long || x is bool || x is string) continue;
                if (x is List<object> inner && inner.Count <= 3 && inner.TrueForAll(e => e is double || e is int)) continue;
                if (x is double[] da && da.Length <= 3) continue;
                return false;
            }
            return true;
        }

        static string FormatNum(double d)
        {
            if (double.IsNaN(d) || double.IsInfinity(d)) return "0";
            double r = Math.Round(d, 4);
            if (r == Math.Floor(r) && Math.Abs(r) < 1e15) return ((long)r).ToString(CultureInfo.InvariantCulture);
            return r.ToString("0.####", CultureInfo.InvariantCulture);
        }

        static void Indent(StringBuilder sb, int depth) => sb.Append(' ', depth * 2);

        static void WriteString(StringBuilder sb, string str)
        {
            sb.Append('"');
            foreach (char c in str)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }
    }
}
