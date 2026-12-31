using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Framework.XYEditor.ArtWorkbench
{
    /// <summary>
    /// 零依赖轻量 JSON 解析与序列化工具，避免 Unity JsonUtility 静默补零或吞字段的问题。
    /// 支持 Dictionary&lt;string, object&gt;、List&lt;object&gt;、string、double、bool、null。
    /// </summary>
    public static class ArtJson
    {
        public static object Parse(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
                throw new FormatException("JSON 内容为空。");
            int idx = 0;
            object val = ParseValue(json, ref idx, 0);
            SkipWs(json, ref idx);
            if (idx != json.Length)
                throw new FormatException("JSON 末尾包含多余字符。");
            return val;
        }

        public static Dictionary<string, object> ParseObject(string json)
        {
            if (Parse(json) is Dictionary<string, object> obj)
                return obj;
            throw new FormatException("预期 JSON 顶层为对象。");
        }

        /// <summary>
        /// 从模型回复中容错提取最外层 JSON 对象（自动剥离 Markdown ```json 代码块包裹）。
        /// </summary>
        public static string ExtractJsonObject(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
                throw new InvalidOperationException("AI 返回内容为空。");
            string s = raw.Trim();
            if (s.StartsWith("```", StringComparison.Ordinal))
            {
                int firstNl = s.IndexOf('\n');
                if (firstNl >= 0) s = s.Substring(firstNl + 1);
                int lastFence = s.LastIndexOf("```", StringComparison.Ordinal);
                if (lastFence >= 0) s = s.Substring(0, lastFence);
                s = s.Trim();
            }
            int start = s.IndexOf('{');
            int end = s.LastIndexOf('}');
            if (start < 0 || end <= start)
                throw new InvalidOperationException("AI 未返回合法的 JSON 对象。");
            return s.Substring(start, end - start + 1);
        }

        public static string Stringify(object value)
        {
            var sb = new StringBuilder(256);
            WriteValue(sb, value);
            return sb.ToString();
        }

        public static string Escape(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder(s.Length + 8);
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20 || c == '\u0085' || c == '\u2028' || c == '\u2029')
                            sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else
                            sb.Append(c);
                        break;
                }
            }
            return sb.ToString();
        }

        public static string GetString(Dictionary<string, object> obj, string key, string fallback = "")
        {
            if (obj != null && obj.TryGetValue(key, out object v) && v != null)
                return v is string str ? str : Convert.ToString(v, CultureInfo.InvariantCulture);
            return fallback;
        }

        public static bool TryGetDouble(Dictionary<string, object> obj, string key, out double result)
        {
            result = 0;
            if (obj == null || !obj.TryGetValue(key, out object v) || v == null) return false;
            if (v is double d) { result = d; return !double.IsNaN(d) && !double.IsInfinity(d); }
            if (v is long l) { result = l; return true; }
            if (v is int i) { result = i; return true; }
            if (v is float f) { result = f; return !float.IsNaN(f) && !float.IsInfinity(f); }
            return double.TryParse(Convert.ToString(v, CultureInfo.InvariantCulture),
                NumberStyles.Float, CultureInfo.InvariantCulture, out result)
                && !double.IsNaN(result) && !double.IsInfinity(result);
        }

        public static float GetFloat(Dictionary<string, object> obj, string key, float fallback = 0f)
            => TryGetDouble(obj, key, out double d) ? (float)d : fallback;

        public static int GetInt(Dictionary<string, object> obj, string key, int fallback = 0)
            => TryGetDouble(obj, key, out double d) ? (int)Math.Round(d) : fallback;

        public static bool GetBool(Dictionary<string, object> obj, string key, bool fallback = false)
        {
            if (obj != null && obj.TryGetValue(key, out object v) && v is bool b) return b;
            return fallback;
        }

        public static List<object> GetList(Dictionary<string, object> obj, string key)
            => obj != null && obj.TryGetValue(key, out object v) ? v as List<object> : null;

        public static Dictionary<string, object> GetObject(Dictionary<string, object> obj, string key)
            => obj != null && obj.TryGetValue(key, out object v) ? v as Dictionary<string, object> : null;

        static void SkipWs(string s, ref int idx)
        {
            while (idx < s.Length)
            {
                char c = s[idx];
                if (c == ' ' || c == '\t' || c == '\r' || c == '\n' || c == '\uFEFF') idx++;
                else break;
            }
        }

        static object ParseValue(string s, ref int idx, int depth)
        {
            if (depth > 64) throw new FormatException("JSON 嵌套层数过深。");
            SkipWs(s, ref idx);
            if (idx >= s.Length) throw new FormatException("JSON 意外结束。");
            char c = s[idx];
            if (c == '{') return ParseObj(s, ref idx, depth + 1);
            if (c == '[') return ParseArr(s, ref idx, depth + 1);
            if (c == '"') return ParseStr(s, ref idx);
            if (c == 't' && MatchLit(s, ref idx, "true")) return true;
            if (c == 'f' && MatchLit(s, ref idx, "false")) return false;
            if (c == 'n' && MatchLit(s, ref idx, "null")) return null;
            if (c == '-' || (c >= '0' && c <= '9')) return ParseNum(s, ref idx);
            throw new FormatException("无法识别的 JSON 字符: " + c);
        }

        static Dictionary<string, object> ParseObj(string s, ref int idx, int depth)
        {
            idx++; // '{'
            var dict = new Dictionary<string, object>(StringComparer.Ordinal);
            SkipWs(s, ref idx);
            if (idx < s.Length && s[idx] == '}') { idx++; return dict; }
            while (true)
            {
                SkipWs(s, ref idx);
                if (idx >= s.Length || s[idx] != '"') throw new FormatException("JSON 对象缺少键名。");
                string key = ParseStr(s, ref idx);
                SkipWs(s, ref idx);
                if (idx >= s.Length || s[idx] != ':') throw new FormatException("JSON 对象缺少冒号。");
                idx++;
                dict[key] = ParseValue(s, ref idx, depth);
                SkipWs(s, ref idx);
                if (idx < s.Length && s[idx] == ',') { idx++; continue; }
                if (idx < s.Length && s[idx] == '}') { idx++; return dict; }
                throw new FormatException("JSON 对象未正确闭合。");
            }
        }

        static List<object> ParseArr(string s, ref int idx, int depth)
        {
            idx++; // '['
            var list = new List<object>();
            SkipWs(s, ref idx);
            if (idx < s.Length && s[idx] == ']') { idx++; return list; }
            while (true)
            {
                list.Add(ParseValue(s, ref idx, depth));
                SkipWs(s, ref idx);
                if (idx < s.Length && s[idx] == ',') { idx++; continue; }
                if (idx < s.Length && s[idx] == ']') { idx++; return list; }
                throw new FormatException("JSON 数组未正确闭合。");
            }
        }

        static string ParseStr(string s, ref int idx)
        {
            idx++; // '"'
            var sb = new StringBuilder();
            while (idx < s.Length)
            {
                char c = s[idx++];
                if (c == '"') return sb.ToString();
                if (c != '\\') { sb.Append(c); continue; }
                if (idx >= s.Length) throw new FormatException("字符串转义不完整。");
                char e = s[idx++];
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
                        if (idx + 4 > s.Length) throw new FormatException("Unicode 转义不完整。");
                        string hex = s.Substring(idx, 4);
                        sb.Append((char)Convert.ToInt32(hex, 16));
                        idx += 4;
                        break;
                    default:
                        throw new FormatException("非法转义符: \\" + e);
                }
            }
            throw new FormatException("字符串未闭合。");
        }

        static double ParseNum(string s, ref int idx)
        {
            int start = idx;
            if (s[idx] == '-') idx++;
            while (idx < s.Length && s[idx] >= '0' && s[idx] <= '9') idx++;
            if (idx < s.Length && s[idx] == '.')
            {
                idx++;
                while (idx < s.Length && s[idx] >= '0' && s[idx] <= '9') idx++;
            }
            if (idx < s.Length && (s[idx] == 'e' || s[idx] == 'E'))
            {
                idx++;
                if (idx < s.Length && (s[idx] == '+' || s[idx] == '-')) idx++;
                while (idx < s.Length && s[idx] >= '0' && s[idx] <= '9') idx++;
            }
            string raw = s.Substring(start, idx - start);
            if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double d))
                throw new FormatException("无效数字: " + raw);
            return d;
        }

        static bool MatchLit(string s, ref int idx, string lit)
        {
            if (idx + lit.Length > s.Length) return false;
            for (int i = 0; i < lit.Length; i++)
                if (s[idx + i] != lit[i]) return false;
            idx += lit.Length;
            return true;
        }

        static void WriteValue(StringBuilder sb, object val)
        {
            if (val == null) { sb.Append("null"); return; }
            if (val is string str) { sb.Append('"').Append(Escape(str)).Append('"'); return; }
            if (val is bool b) { sb.Append(b ? "true" : "false"); return; }
            if (val is int i) { sb.Append(i.ToString(CultureInfo.InvariantCulture)); return; }
            if (val is long l) { sb.Append(l.ToString(CultureInfo.InvariantCulture)); return; }
            if (val is float f)
            {
                sb.Append(float.IsNaN(f) || float.IsInfinity(f) ? "0" : f.ToString("G7", CultureInfo.InvariantCulture));
                return;
            }
            if (val is double d)
            {
                sb.Append(double.IsNaN(d) || double.IsInfinity(d) ? "0" : d.ToString("G15", CultureInfo.InvariantCulture));
                return;
            }
            if (val is IDictionary dict)
            {
                sb.Append('{');
                bool first = true;
                foreach (DictionaryEntry e in dict)
                {
                    if (!first) sb.Append(',');
                    first = false;
                    sb.Append('"').Append(Escape(Convert.ToString(e.Key, CultureInfo.InvariantCulture))).Append("\":");
                    WriteValue(sb, e.Value);
                }
                sb.Append('}');
                return;
            }
            if (val is IEnumerable list)
            {
                sb.Append('[');
                bool first = true;
                foreach (object item in list)
                {
                    if (!first) sb.Append(',');
                    first = false;
                    WriteValue(sb, item);
                }
                sb.Append(']');
                return;
            }
            sb.Append('"').Append(Escape(Convert.ToString(val, CultureInfo.InvariantCulture))).Append('"');
        }
    }
}
