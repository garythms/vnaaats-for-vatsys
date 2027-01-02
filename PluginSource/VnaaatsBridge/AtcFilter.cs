using System;
using System.Text.RegularExpressions;

namespace VnaaatsBridge
{
    /// <summary>
    /// Which online controllers matter to an oceanic controller. The same rule as the vNAAATS web display's neighbour list
    /// (web/src/typescript/fdd/neighbours.ts): a centre or FSS position (callsign ends _CTR or _FSS) of Gander, Shanwick,
    /// New York, Santa Maria, Reykjavik, Scottish, Shannon (not EISN_L_), Gander Domestic, Moncton, Montreal, Brest, Edmonton or Nuuk.
    /// No vatSys types in here, so it can be tested on its own.
    /// </summary>
    internal static class AtcFilter
    {
        public static string[] Prefixes =
        {
            "NAT_", "CZQO", "EGGX", "KZWY", "NY_", "LPPO", "BIRD", "EGPX", "SCO_", "EISN",
            "CZQX", "CZQM", "CZUL", "MTL_", "LFRR", "LFXX", "CZEG", "BGGL"
        };

        private static readonly Regex Centre = new Regex(@"_(CTR|FSS)$", RegexOptions.Compiled);

        public static bool IsRelevant(string callsign, string mine)
        {
            string cs = (callsign ?? "").Trim().ToUpperInvariant();
            if (cs.Length == 0)
            {
                return false;
            }
            if (!string.IsNullOrEmpty(mine) && string.Equals(cs, mine.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            if (!Centre.IsMatch(cs) || cs.StartsWith("EISN_L_", StringComparison.Ordinal))
            {
                return false;
            }
            foreach (string p in Prefixes)
            {
                if (cs.StartsWith(p, StringComparison.Ordinal))
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>vatSys gives frequencies as whole kHz (132100) or Hz (132100000); show 132.100 either way.</summary>
        public static string Freq(int f)
        {
            if (f <= 0)
            {
                return "";
            }
            double mhz = f >= 1000000 ? f / 1000000.0 : f / 1000.0;
            return mhz.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture);
        }
    }
}
