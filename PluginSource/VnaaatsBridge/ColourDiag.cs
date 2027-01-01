using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace VnaaatsBridge
{
    /// <summary>
    /// Remembers the aircraft the bridge gave NO colour to (so vatSys drew them in its own colour, which is purple for an announced flight)
    /// and why, for the "Show filter result" report. Nothing here changes what is drawn.
    /// </summary>
    internal static class ColourDiag
    {
        private const int Max = 300;
        private static readonly object Lock = new object();
        private static readonly Dictionary<string, DateTime> Seen = new Dictionary<string, DateTime>();     // "reason|id" -> last time

        public static void Note(string reason, string id)
        {
            lock (Lock)
            {
                Seen[reason + "|" + id] = DateTime.UtcNow;
                if (Seen.Count > Max)
                {
                    DateTime cut = DateTime.UtcNow.AddSeconds(-60);
                    foreach (string k in Seen.Where(kv => kv.Value < cut).Select(kv => kv.Key).ToList()) { Seen.Remove(k); }
                }
            }
        }

        public static string Report()
        {
            DateTime cut = DateTime.UtcNow.AddSeconds(-15);
            List<string> keys;
            lock (Lock) { keys = Seen.Where(kv => kv.Value >= cut).Select(kv => kv.Key).ToList(); }
            var sb = new StringBuilder();
            if (keys.Count == 0)
            {
                sb.AppendLine("Tracks the bridge gave no colour to (vatSys draws these itself, announced flights in purple): none lately.");
                return sb.ToString().TrimEnd();
            }
            sb.AppendLine("Tracks the bridge gave no colour to (vatSys draws these itself, announced flights in purple): " + keys.Count);
            foreach (var g in keys.GroupBy(k => k.Substring(0, k.IndexOf('|'))).OrderByDescending(g => g.Count()))
            {
                sb.AppendLine("  " + g.Count() + " x " + g.Key);
                foreach (string k in g.Take(8)) { sb.AppendLine("      " + k.Substring(k.IndexOf('|') + 1)); }
            }
            return sb.ToString().TrimEnd();
        }
    }
}
