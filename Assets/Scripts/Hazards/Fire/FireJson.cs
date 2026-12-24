using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace RescueHazards
{
    // Küçük JSON okuyucu (nesne → Dictionary, dizi → List, sayı → double).
    // JsonUtility anahtarı değişken nesneleri (markers) okuyamadığı için var.
    internal static class FireJson
    {
        public static Dictionary<string, object> ParseObject(string json)
        {
            int i = 0;
            return ReadValue(json, ref i) as Dictionary<string, object> ?? throw new FormatException("JSON kökü nesne değil");
        }

        private static void SkipWhite(string s, ref int i)
        {
            while (i < s.Length && (char.IsWhiteSpace(s[i]) || s[i] == '\uFEFF')) i++;
        }

        private static void Expect(string s, ref int i, char c)
        {
            SkipWhite(s, ref i);
            if (i >= s.Length || s[i] != c) throw new FormatException("JSON: '" + c + "' bekleniyordu, konum " + i);
            i++;
        }

        private static object ReadValue(string s, ref int i)
        {
            SkipWhite(s, ref i);
            if (i >= s.Length) throw new FormatException("JSON erken bitti");
            char c = s[i];
            if (c == '{')
            {
                i++;
                var d = new Dictionary<string, object>();
                SkipWhite(s, ref i);
                if (i < s.Length && s[i] == '}') { i++; return d; }
                while (true)
                {
                    SkipWhite(s, ref i);
                    string key = ReadString(s, ref i);
                    Expect(s, ref i, ':');
                    d[key] = ReadValue(s, ref i);
                    SkipWhite(s, ref i);
                    if (i < s.Length && s[i] == ',') { i++; continue; }
                    Expect(s, ref i, '}');
                    return d;
                }
            }
            if (c == '[')
            {
                i++;
                var list = new List<object>();
                SkipWhite(s, ref i);
                if (i < s.Length && s[i] == ']') { i++; return list; }
                while (true)
                {
                    list.Add(ReadValue(s, ref i));
                    SkipWhite(s, ref i);
                    if (i < s.Length && s[i] == ',') { i++; continue; }
                    Expect(s, ref i, ']');
                    return list;
                }
            }
            if (c == '"') return ReadString(s, ref i);
            if (string.CompareOrdinal(s, i, "true", 0, 4) == 0) { i += 4; return true; }
            if (string.CompareOrdinal(s, i, "false", 0, 5) == 0) { i += 5; return false; }
            if (string.CompareOrdinal(s, i, "null", 0, 4) == 0) { i += 4; return null; }
            int start = i;
            while (i < s.Length && "+-0123456789.eE".IndexOf(s[i]) >= 0) i++;
            return double.Parse(s.Substring(start, i - start), CultureInfo.InvariantCulture);
        }

        private static string ReadString(string s, ref int i)
        {
            Expect(s, ref i, '"');
            var sb = new StringBuilder();
            while (s[i] != '"')
            {
                if (s[i] == '\\')
                {
                    char e = s[++i];
                    if (e == 'u') { sb.Append((char)Convert.ToInt32(s.Substring(i + 1, 4), 16)); i += 4; }
                    else sb.Append(e == 'n' ? '\n' : e == 't' ? '\t' : e == 'r' ? '\r' : e);
                }
                else sb.Append(s[i]);
                i++;
            }
            i++;
            return sb.ToString();
        }
    }
}
