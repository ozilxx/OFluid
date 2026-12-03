using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Text;

// A small self-contained JSON reader/writer with the subset of the System.Text.Json API OFluid uses.
// It ships inside OFluid.dll, so the .NET Framework 4.8 build (AutoCAD 2020-2024) needs no extra
// assemblies that could clash with other add-ins, and every AutoCAD version runs the same code.
namespace OFluid.Json
{
    [AttributeUsage(AttributeTargets.Property)]
    public sealed class JsonPropertyNameAttribute : Attribute
    {
        public string Name { get; }
        public JsonPropertyNameAttribute(string name) { Name = name; }
    }

    public enum JsonCommentHandling { Disallow, Skip }

    public sealed class JsonSerializerOptions
    {
        public JsonCommentHandling ReadCommentHandling { get; set; }   // comments are always skipped
        public bool AllowTrailingCommas { get; set; }                    // trailing commas are always allowed
        public bool WriteIndented { get; set; }
    }

    public static class JsonSerializer
    {
        public static T Deserialize<T>(string json, JsonSerializerOptions options = null)
        {
            var p = new Parser(json ?? "");
            var tree = p.ParseValue();
            return (T)Convert(tree, typeof(T));
        }

        public static string Serialize(object value, JsonSerializerOptions options = null)
        {
            var sb = new StringBuilder();
            Write(sb, value, options?.WriteIndented == true, 0);
            return sb.ToString();
        }

        // ---------------- reading
        sealed class Parser
        {
            readonly string s; int i;
            public Parser(string text) { s = text; }

            void Skip()
            {
                while (i < s.Length)
                {
                    char c = s[i];
                    if (char.IsWhiteSpace(c) || c == '﻿') { i++; continue; }
                    if (c == '/' && i + 1 < s.Length && s[i + 1] == '/') { while (i < s.Length && s[i] != '\n') i++; continue; }
                    if (c == '/' && i + 1 < s.Length && s[i + 1] == '*')
                    {
                        int e = s.IndexOf("*/", i + 2, StringComparison.Ordinal);
                        i = e < 0 ? s.Length : e + 2; continue;
                    }
                    break;
                }
            }

            Exception Err(string m) => new FormatException($"JSON: {m} at position {i}.");

            public object ParseValue()
            {
                Skip();
                if (i >= s.Length) throw Err("unexpected end");
                char c = s[i];
                if (c == '{') return ParseObject();
                if (c == '[') return ParseArray();
                if (c == '"') return ParseString();
                if (Match("true")) return true;
                if (Match("false")) return false;
                if (Match("null")) return null;
                return ParseNumber();
            }

            bool Match(string w)
            {
                if (string.CompareOrdinal(s, i, w, 0, w.Length) != 0) return false;
                i += w.Length; return true;
            }

            Dictionary<string, object> ParseObject()
            {
                var d = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
                i++;
                while (true)
                {
                    Skip();
                    if (i >= s.Length) throw Err("unterminated object");
                    if (s[i] == '}') { i++; return d; }
                    if (s[i] != '"') throw Err("property name expected");
                    var key = ParseString();
                    Skip();
                    if (i >= s.Length || s[i] != ':') throw Err("':' expected");
                    i++;
                    d[key] = ParseValue();
                    Skip();
                    if (i < s.Length && s[i] == ',') { i++; continue; }
                    if (i < s.Length && s[i] == '}') { i++; return d; }
                    throw Err("',' or '}' expected");
                }
            }

            List<object> ParseArray()
            {
                var l = new List<object>();
                i++;
                while (true)
                {
                    Skip();
                    if (i >= s.Length) throw Err("unterminated array");
                    if (s[i] == ']') { i++; return l; }
                    l.Add(ParseValue());
                    Skip();
                    if (i < s.Length && s[i] == ',') { i++; continue; }
                    if (i < s.Length && s[i] == ']') { i++; return l; }
                    throw Err("',' or ']' expected");
                }
            }

            string ParseString()
            {
                var sb = new StringBuilder();
                i++;
                while (i < s.Length)
                {
                    char c = s[i++];
                    if (c == '"') return sb.ToString();
                    if (c != '\\') { sb.Append(c); continue; }
                    if (i >= s.Length) break;
                    char e = s[i++];
                    switch (e)
                    {
                        case 'n': sb.Append('\n'); break;
                        case 'r': sb.Append('\r'); break;
                        case 't': sb.Append('\t'); break;
                        case 'b': sb.Append('\b'); break;
                        case 'f': sb.Append('\f'); break;
                        case 'u':
                            if (i + 4 > s.Length) throw Err("bad \\u escape");
                            sb.Append((char)int.Parse(s.Substring(i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                            i += 4; break;
                        default: sb.Append(e); break;
                    }
                }
                throw Err("unterminated string");
            }

            object ParseNumber()
            {
                int st = i;
                while (i < s.Length && "+-0123456789.eE".IndexOf(s[i]) >= 0) i++;
                if (st == i) throw Err("value expected");
                return double.Parse(s.Substring(st, i - st), NumberStyles.Float, CultureInfo.InvariantCulture);
            }
        }

        static object Convert(object v, Type t)
        {
            if (v == null) return t.IsValueType && Nullable.GetUnderlyingType(t) == null ? Activator.CreateInstance(t) : null;
            var u = Nullable.GetUnderlyingType(t) ?? t;
            if (u == typeof(object)) return v;
            if (u == typeof(string)) return v is string str ? str : System.Convert.ToString(v, CultureInfo.InvariantCulture);
            if (u == typeof(bool)) return v is bool b ? b : v is string bs && bool.TryParse(bs, out var bb) && bb;
            if (u.IsEnum)
                return v is string es ? Enum.Parse(u, es, true) : Enum.ToObject(u, System.Convert.ToInt64(v, CultureInfo.InvariantCulture));
            if (u.IsPrimitive || u == typeof(decimal))
            {
                if (v is string ns) v = double.Parse(ns, NumberStyles.Float, CultureInfo.InvariantCulture);
                return System.Convert.ChangeType(v, u, CultureInfo.InvariantCulture);
            }
            if (v is List<object> arr)
            {
                if (u.IsArray)
                {
                    var et = u.GetElementType();
                    var a = Array.CreateInstance(et, arr.Count);
                    for (int k = 0; k < arr.Count; k++) a.SetValue(Convert(arr[k], et), k);
                    return a;
                }
                var lt = u.IsGenericType ? u.GetGenericArguments()[0] : typeof(object);
                var list = (IList)Activator.CreateInstance(u.IsInterface ? typeof(List<>).MakeGenericType(lt) : u);
                foreach (var x in arr) list.Add(Convert(x, lt));
                return list;
            }
            if (v is Dictionary<string, object> obj)
            {
                if (typeof(IDictionary).IsAssignableFrom(u) && u.IsGenericType)
                {
                    var vt = u.GetGenericArguments()[1];
                    var dict = (IDictionary)Activator.CreateInstance(u);
                    foreach (var kv in obj) dict[kv.Key] = Convert(kv.Value, vt);
                    return dict;
                }
                var o = Activator.CreateInstance(u, true);
                foreach (var pr in u.GetProperties(BindingFlags.Public | BindingFlags.Instance))
                {
                    if (!pr.CanWrite || pr.GetIndexParameters().Length > 0) continue;
                    var name = pr.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name ?? pr.Name;
                    if (!obj.TryGetValue(name, out var pv)) continue;
                    try { pr.SetValue(o, Convert(pv, pr.PropertyType)); }
                    catch { /* a bad value keeps the default */ }
                }
                return o;
            }
            throw new FormatException($"JSON: cannot convert {v.GetType().Name} to {u.Name}.");
        }

        // ---------------- writing
        static void Write(StringBuilder sb, object v, bool indent, int depth)
        {
            switch (v)
            {
                case null: sb.Append("null"); return;
                case string str: WriteString(sb, str); return;
                case bool b: sb.Append(b ? "true" : "false"); return;
                case Enum e: sb.Append(System.Convert.ToInt64(e, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture)); return;
                case double d: sb.Append(d.ToString("R", CultureInfo.InvariantCulture)); return;
                case float f: sb.Append(f.ToString("R", CultureInfo.InvariantCulture)); return;
                case IFormattable n when v.GetType().IsPrimitive || v is decimal: sb.Append(n.ToString(null, CultureInfo.InvariantCulture)); return;
            }
            if (v is IDictionary dict)
            {
                var items = new List<KeyValuePair<string, object>>();
                foreach (DictionaryEntry de in dict) items.Add(new KeyValuePair<string, object>(System.Convert.ToString(de.Key, CultureInfo.InvariantCulture), de.Value));
                WriteObject(sb, items, indent, depth);
                return;
            }
            if (v is IEnumerable seq)
            {
                sb.Append('[');
                bool first = true;
                foreach (var x in seq)
                {
                    if (!first) sb.Append(',');
                    first = false;
                    NewLine(sb, indent, depth + 1);
                    Write(sb, x, indent, depth + 1);
                }
                if (!first) NewLine(sb, indent, depth);
                sb.Append(']');
                return;
            }
            var props = new List<KeyValuePair<string, object>>();
            foreach (var pr in v.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (!pr.CanRead || pr.GetIndexParameters().Length > 0 || pr.GetGetMethod() == null) continue;
                var name = pr.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name ?? pr.Name;
                props.Add(new KeyValuePair<string, object>(name, pr.GetValue(v)));
            }
            WriteObject(sb, props, indent, depth);
        }

        static void WriteObject(StringBuilder sb, List<KeyValuePair<string, object>> items, bool indent, int depth)
        {
            sb.Append('{');
            for (int k = 0; k < items.Count; k++)
            {
                if (k > 0) sb.Append(',');
                NewLine(sb, indent, depth + 1);
                WriteString(sb, items[k].Key);
                sb.Append(indent ? ": " : ":");
                Write(sb, items[k].Value, indent, depth + 1);
            }
            if (items.Count > 0) NewLine(sb, indent, depth);
            sb.Append('}');
        }

        static void NewLine(StringBuilder sb, bool indent, int depth)
        {
            if (!indent) return;
            sb.Append("\r\n");
            sb.Append(' ', depth * 2);
        }

        static void WriteString(StringBuilder sb, string s)
        {
            sb.Append('"');
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }
    }
}
