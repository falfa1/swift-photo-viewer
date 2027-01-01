using System;
using System.Collections.Generic;
using System.Globalization;

namespace SwiftPhoto.Editing
{
    internal enum PType { Number, Choice, Bool, Color, Text, Font, Curve, Note }

    /// <summary>Describes one setting. Panels and the tool options bar are built from these.</summary>
    internal sealed class Param
    {
        public string Key, Label, Unit = "", TextDef = "";
        public PType Type;
        public double Min, Max, Def;
        public int Decimals;
        public bool Curved;             // slider gives small values more room
        public string[] Choices;
        public Func<Values, bool> Shown;

        public static Param Num(string key, string label, double min, double max, double def, int decimals, string unit)
        { return new Param { Key = key, Label = label, Type = PType.Number, Min = min, Max = max, Def = def, Decimals = decimals, Unit = unit }; }
        public static Param Num(string key, string label, double min, double max, double def) { return Num(key, label, min, max, def, 0, ""); }
        public static Param Size(string key, string label, double min, double max, double def) { Param p = Num(key, label, min, max, def, 0, " px"); p.Curved = true; return p; }
        public static Param Pct(string key, string label, double def) { return Num(key, label, 0, 100, def, 0, "%"); }
        public static Param Pick(string key, string label, int def, params string[] choices) { return new Param { Key = key, Label = label, Type = PType.Choice, Def = def, Max = choices.Length - 1, Choices = choices }; }
        public static Param Bool(string key, string label, bool def) { return new Param { Key = key, Label = label, Type = PType.Bool, Def = def ? 1 : 0, Max = 1 }; }
        public static Param Color(string key, string label, uint def) { return new Param { Key = key, Label = label, Type = PType.Color, Def = def, Max = uint.MaxValue }; }
        public static Param Str(string key, string label, string def) { return new Param { Key = key, Label = label, Type = PType.Text, TextDef = def }; }
        public static Param Note(string text) { return new Param { Key = "note" + text.GetHashCode(), Label = text, Type = PType.Note }; }

        public double Limit(double v) { return double.IsNaN(v) ? Def : Math.Max(Min, Math.Min(Max, Type == PType.Number ? Math.Round(v, Decimals) : Math.Round(v))); }
    }

    /// <summary>The chosen settings. Copied before being handed to another thread.</summary>
    internal sealed class Values
    {
        readonly Dictionary<string, double> n = new Dictionary<string, double>();
        readonly Dictionary<string, string> t = new Dictionary<string, string>();

        public Values() { }
        public Values(Param[] ps) { foreach (Param p in ps) { n[p.Key] = p.Def; t[p.Key] = p.TextDef; } }

        public double this[string key] { get { double v; return n.TryGetValue(key, out v) ? v : 0; } set { n[key] = value; } }
        public int Int(string key) { return (int)Math.Round(this[key]); }
        public bool On(string key) { return this[key] != 0; }
        public uint Color(string key) { double v = this[key]; return v < 0 || v > uint.MaxValue ? 0xFF000000 : (uint)v | 0xFF000000; }
        public string Text(string key) { string v; return t.TryGetValue(key, out v) ? v : ""; }
        public Values Set(string key, double v) { n[key] = v; return this; }
        public Values Set(string key, string v) { t[key] = v ?? ""; return this; }
        public Values Clone() { Values c = new Values(); foreach (KeyValuePair<string, double> k in n) c.n[k.Key] = k.Value; foreach (KeyValuePair<string, string> k in t) c.t[k.Key] = k.Value; return c; }

        /// <summary>Keeps only known settings within their limits. Used on anything read from a file.</summary>
        public Values Checked(Param[] ps)
        {
            Values c = new Values(ps);
            foreach (Param p in ps) { double v; string s; if (n.TryGetValue(p.Key, out v)) c.n[p.Key] = p.Limit(v); if (t.TryGetValue(p.Key, out s)) c.t[p.Key] = s; }
            return c;
        }

        public string Save()
        {
            List<string> parts = new List<string>();
            foreach (KeyValuePair<string, double> k in n) parts.Add("n" + k.Key + "=" + k.Value.ToString("R", CultureInfo.InvariantCulture));
            foreach (KeyValuePair<string, string> k in t) if (k.Value.Length > 0) parts.Add("t" + k.Key + "=" + Uri.EscapeDataString(k.Value.Length > 8000 ? k.Value.Substring(0, 8000) : k.Value));
            return string.Join("&", parts.ToArray());
        }

        public static Values Load(string s)
        {
            Values v = new Values();
            foreach (string part in s.Split('&'))
            {
                int i = part.IndexOf('=');
                if (i < 1) continue;
                double d;
                if (part[0] == 't') v.t[part.Substring(1, i - 1)] = Uri.UnescapeDataString(part.Substring(i + 1));
                else if (double.TryParse(part.Substring(i + 1), NumberStyles.Float, CultureInfo.InvariantCulture, out d)) v.n[part.Substring(1, i - 1)] = d;
            }
            return v;
        }
    }
}
