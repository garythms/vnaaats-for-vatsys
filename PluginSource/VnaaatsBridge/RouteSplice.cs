using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace VnaaatsBridge
{
    /// <summary>
    /// Replaces only the oceanic part of a route (the EuroScope plugin's CUtils::SpliceOceanicRoute, ported): the FDD sends the oceanic fixes,
    /// the departure, airways and arrival already in the flight plan stay.
    /// </summary>
    internal static class RouteSplice
    {
        private static bool Digits(string s) { return s.Length > 0 && s.All(c => c >= '0' && c <= '9'); }
        private static double Num(string s) { return double.Parse(s, CultureInfo.InvariantCulture); }

        /// <summary>An oceanic coordinate fix: 52/50, 5330/40, 60N050W, 6630N02000W, 4060N. Gives its longitude (west negative).</summary>
        internal static bool OceanicCoordLon(string t, out double lon)
        {
            lon = 0;
            int sl = t.IndexOf('/');
            if (sl >= 0)
            {
                string a = t.Substring(0, sl), b = t.Substring(sl + 1);
                if (!Digits(a) || !Digits(b) || a.Length < 2 || a.Length > 4 || b.Length < 2 || b.Length > 3) { return false; }
                lon = -Num(b);
                return true;
            }
            int ns = t.IndexOfAny(new[] { 'N', 'S' });
            if (ns >= 2 && ns + 1 < t.Length && Digits(t.Substring(0, ns)))
            {
                {
                    int ew = t.IndexOfAny(new[] { 'E', 'W' }, ns + 1);
                    if (ew == t.Length - 1 && Digits(t.Substring(ns + 1, ew - ns - 1)) && ew - ns - 1 >= 3)
                    {
                        double v = Num(t.Substring(ns + 1, ew - ns - 1));
                        if (ew - ns - 1 >= 5) { v /= 100.0; }
                        lon = t[ew] == 'W' ? -v : v;
                        return true;
                    }
                }
                return false;
            }
            if (t.Length == 5 && Digits(t.Substring(0, 4)) && (t[4] == 'N' || t[4] == 'W' || t[4] == 'E' || t[4] == 'S'))
            {
                lon = t[4] == 'E' ? Num(t.Substring(2, 2)) : -Num(t.Substring(2, 2));
                return true;
            }
            return false;
        }

        private static bool PlainFix(string t)
        {
            return t.Length >= 3 && t.Length <= 5 && t != "DCT" && t.All(c => c >= 'A' && c <= 'Z');
        }

        private static void Span(List<string> v, out int first, out int last)
        {
            first = last = -1;
            double lon;
            for (int i = 0; i < v.Count; i++)
            {
                if (OceanicCoordLon(v[i], out lon)) { if (first < 0) { first = i; } last = i; }
            }
        }

        /// <summary>The route with its oceanic part replaced, or "" when there is nothing to replace (or nothing to replace it with).</summary>
        public static string Splice(string cur, string want)
        {
            var c = (cur ?? "").Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries).ToList();
            var w = (want ?? "").Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries).ToList();
            int cf, cl, wf, wl;
            Span(c, out cf, out cl);
            Span(w, out wf, out wl);
            if (cf < 0 || wf < 0) { return ""; }
            double lc1, lc2, lw1, lw2;
            OceanicCoordLon(c[cf], out lc1); OceanicCoordLon(c[cl], out lc2);
            OceanicCoordLon(w[wf], out lw1); OceanicCoordLon(w[wl], out lw2);
            if (cl > cf && wl > wf && ((lc2 > lc1) != (lw2 > lw1))) { w.Reverse(); }
            Span(w, out wf, out wl);
            var ocean = w.GetRange(wf, wl - wf + 1);
            string entry = wf > 0 ? w[wf - 1] : "", exit = wl + 1 < w.Count ? w[wl + 1] : "";
            var prefix = c.GetRange(0, cf);
            var suffix = c.GetRange(cl + 1, c.Count - cl - 1);
            if (entry.Length > 0 && PlainFix(entry))
            {
                if (prefix.Count > 0 && PlainFix(prefix[prefix.Count - 1])) { prefix[prefix.Count - 1] = entry; } else { prefix.Add(entry); }
            }
            if (exit.Length > 0 && PlainFix(exit))
            {
                if (suffix.Count > 0 && PlainFix(suffix[0])) { suffix[0] = exit; } else { suffix.Insert(0, exit); }
            }
            return string.Join(" ", prefix.Concat(ocean).Concat(suffix));
        }
    }
}
