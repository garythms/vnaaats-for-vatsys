using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace VnaaatsBridge
{
    /// <summary>One aircraft as the conflict check sees it (no vatSys types, so it can be tested on its own).</summary>
    internal sealed class ConfAc
    {
        public string Callsign = "";
        public double Lat, Lon;          // degrees
        public int Alt;                  // pressure altitude, feet
        public double Gs;                // ground speed, knots
        public double Hdg;               // true track, degrees
        public bool HavePrev;            // PLat/PLon hold its position from a few seconds ago
        public double PLat, PLon;
        public bool Equipped;            // ADS-C/CPDLC equipped (reduced separation minima allowed)
        public string Type = "";         // aircraft type (CONC gets the supersonic vertical minimum)
    }

    internal sealed class ConfResult
    {
        public int Status;               // 0 = OK, 1 = warning, 2 = critical
        public string Track = "NA";      // SAME, OPPOSITE, RECIPROCAL, CROSSING or NA (paths never meet)
        public int Minutes;              // separation as minutes at the speed they close
        public double Nm;                // distance between them now
    }

    /// <summary>
    /// The EuroScope plugin's short-term conflict alert (ConflictDetection.cpp, DetectStatus / BuildConflictReport) for vatSys.
    /// Same minima, same classification. Only difference: where EuroScope works out "is the crossing point behind one of them" on screen
    /// pixels, this uses a flat plane around the first aircraft (the answer is the same at these distances).
    /// </summary>
    internal static class Conflicts
    {
        public const int SEPV_LOW = 800;              // 1000 ft RVSM
        public const int SEPV_HIGH = 1700;            // 2000 ft above FL410
        public const int SEPV_SUPERSONIC = 3700;      // 4000 ft supersonic / Concorde
        public const int SEPLAT_NONREDUCED = 60;      // NM
        public const int SEPLAT_REDUCED = 15;         // NM, equipped pairs: lateral
        public const int SEPLAT_REDUCED_WARN = 17;    // NM, equipped pairs: a warning while the lateral gap is 17 NM or less (critical below 15)
        public const int SEPLON_REDUCED = 15;         // NM, equipped pairs: longitudinal, whatever the angle between the tracks
        public const int SEPLON_REDUCED_UNDER45 = 15; // NM (the same: no separate figure for tracks under 45 degrees apart)
        public const int SEPLON_REDUCED_WARNMARGIN = 2; // NM, warning from this far above the minimum down to it (17 NM or less, critical below 15)
        public const int SEPLON_NONRED_SAME_WARN = 15, SEPLON_NONRED_SAME = 10;
        public const int SEPLON_NONRED_X_WARN = 20, SEPLON_NONRED_X = 15;
        public const int SEPLON_OPP_WARN = 20, SEPLON_OPP = 15;
        public const int RVSM_CEILING = 41100;

        private const double Rad = Math.PI / 180.0;

        public static double DistanceNm(double lat1, double lon1, double lat2, double lon2)
        {
            double p1 = lat1 * Rad, p2 = lat2 * Rad, dl = (lon2 - lon1) * Rad;
            double a = Math.Sin((p2 - p1) / 2) * Math.Sin((p2 - p1) / 2) + Math.Cos(p1) * Math.Cos(p2) * Math.Sin(dl / 2) * Math.Sin(dl / 2);
            return 2 * Math.Asin(Math.Min(1.0, Math.Sqrt(a))) * 3440.065;
        }

        public static double BearingDeg(double lat1, double lon1, double lat2, double lon2)
        {
            double p1 = lat1 * Rad, p2 = lat2 * Rad, dl = (lon2 - lon1) * Rad;
            double y = Math.Sin(dl) * Math.Cos(p2), x = Math.Cos(p1) * Math.Sin(p2) - Math.Sin(p1) * Math.Cos(p2) * Math.Cos(dl);
            double b = Math.Atan2(y, x) / Rad;
            return b < 0 ? b + 360 : b;
        }

        /// <summary>EuroScope's whole-minute maths: whole NM over whole knots (both cut down), times 60, cut down.</summary>
        private static int Minutes(double nm, double gs)
        {
            int d = (int)nm, s = (int)gs;
            return s <= 0 ? 99999 : (int)(((float)d / (float)s) * 60);
        }

        private static bool Eastbound(double hdg) { int h = (int)hdg; return h >= 0 && h <= 179; }

        /// <summary>Is the crossing point of the two tracks still ahead of both aircraft?</summary>
        private static bool InterceptAhead(ConfAc a, ConfAc b)
        {
            double kx = 60.0 * Math.Cos(a.Lat * Rad);
            double bx = (b.Lon - a.Lon) * kx, by = (b.Lat - a.Lat) * 60.0;
            double ax = Math.Sin(a.Hdg * Rad), ay = Math.Cos(a.Hdg * Rad), cx = Math.Sin(b.Hdg * Rad), cy = Math.Cos(b.Hdg * Rad);
            double det = ax * (-cy) - ay * (-cx);                  // A + t*dA = B + s*dB
            if (Math.Abs(det) < 1e-9) { return false; }
            double t = (bx * (-cy) - by * (-cx)) / det;
            double s = (ax * by - ay * bx) / det;
            return t > 0 && s > 0;
        }

        /// <summary>Quick out: a pair this far apart cannot be in conflict (same margin as EuroScope's).</summary>
        public static bool TooFar(ConfAc a, ConfAc b)
        {
            double far = DistanceNm(a.Lat, a.Lon, b.Lat, b.Lon);
            double reach = Math.Max(20.0, (a.Gs + b.Gs) / 3.0) * 1.15 + 5.0;
            return far > reach;
        }

        public static ConfResult Detect(ConfAc A, ConfAc B)
        {
            var r = new ConfResult();
            double nmNow = DistanceNm(A.Lat, A.Lon, B.Lat, B.Lon);
            double hdgDiff = Math.Abs(A.Hdg - B.Hdg);
            if (hdgDiff > 180) { hdgDiff = 360 - hdgDiff; }
            int altDiff = Math.Abs(A.Alt - B.Alt);
            int minutes = Minutes(nmNow, A.Gs > B.Gs ? A.Gs : B.Gs);
            r.Nm = nmNow;
            string track = "NA";

            if (hdgDiff <= 4)
            {
                bool aFront = Eastbound(A.Hdg) ? A.Lon > B.Lon : A.Lon < B.Lon;
                ConfAc rear = aFront ? B : A;
                minutes = Minutes(nmNow, rear.Gs);
                track = "SAME";
            }
            else if (hdgDiff >= 180 - 4)
            {
                minutes = Minutes(nmNow, A.Gs + B.Gs);
                track = "OPPOSITE";
            }
            else if (InterceptAhead(A, B))
            {
                minutes = Minutes(nmNow, A.Gs > B.Gs ? A.Gs : B.Gs);
                double ang = hdgDiff > 90 ? 180 - hdgDiff : hdgDiff;      // the angle between the two lines, whichever way they point
                track = ang < 45 ? "RECIPROCAL" : "CROSSING";
            }
            r.Track = track;
            r.Minutes = minutes;

            bool rvsm = A.Alt <= RVSM_CEILING && B.Alt <= RVSM_CEILING;
            bool vsep = rvsm ? altDiff >= SEPV_LOW : altDiff >= SEPV_HIGH;
            if ((A.Gs / 573.0 * 100.0 >= 100 || B.Gs / 573.0 * 100.0 >= 100) && altDiff < SEPV_SUPERSONIC
                && (string.Equals(A.Type, "CONC", StringComparison.OrdinalIgnoreCase) || string.Equals(B.Type, "CONC", StringComparison.OrdinalIgnoreCase)))
            {
                vsep = false;
            }

            bool both = A.Equipped && B.Equipped;
            bool latSep = false;
            if (track == "SAME" || track == "OPPOSITE")
            {
                double brg = BearingDeg(A.Lat, A.Lon, B.Lat, B.Lon);
                double cross = Math.Abs(nmNow * Math.Sin((brg - A.Hdg) * Rad));
                latSep = cross >= (both ? SEPLAT_REDUCED : SEPLAT_NONREDUCED - 1);
            }

            double lastDist = nmNow;
            if (A.HavePrev && B.HavePrev) { lastDist = DistanceNm(A.PLat, A.PLon, B.PLat, B.PLon); }
            bool apart = lastDist < nmNow;

            int st = 0;
            if (track == "OPPOSITE")
            {
                bool passed = apart && (both ? nmNow >= 5 : minutes >= 10);
                if (!passed && !vsep)
                {
                    if (minutes < SEPLON_OPP) { st = 2; } else if (minutes <= SEPLON_OPP_WARN) { st = 1; }
                }
            }
            else if (both)
            {
                if (track == "SAME" || track == "RECIPROCAL" || track == "CROSSING")
                {
                    double min = hdgDiff < 45 ? SEPLON_REDUCED_UNDER45 : SEPLON_REDUCED;
                    double warn = min + SEPLON_REDUCED_WARNMARGIN;
                    if (nmNow <= warn && nmNow >= min) { if (!vsep) { st = 1; } }
                    else if (nmNow < min) { if (!vsep) { st = 2; } }
                }
            }
            else
            {
                if (track == "SAME" || track == "RECIPROCAL")
                {
                    if (minutes <= SEPLON_NONRED_SAME_WARN && minutes >= SEPLON_NONRED_SAME) { if (!vsep) { st = 1; } }
                    else if (minutes < SEPLON_NONRED_SAME) { if (!vsep) { st = 2; } }
                }
                else if (track == "CROSSING")
                {
                    if (minutes <= SEPLON_NONRED_X_WARN && minutes >= SEPLON_NONRED_X) { if (!vsep) { st = 1; } }
                    else if (minutes < SEPLON_NONRED_X) { if (!vsep) { st = 2; } }
                }
            }
            if (latSep) { st = 0; }
            // equipped pair on parallel or opposite tracks: lateral gap of 15 to 17 NM is only a warning (below 15 NM the longitudinal rules above decide)
            if (latSep && both && !vsep && (track == "SAME" || track == "OPPOSITE"))
            {
                double brgW = BearingDeg(A.Lat, A.Lon, B.Lat, B.Lon);
                double crossW = Math.Abs(nmNow * Math.Sin((brgW - A.Hdg) * Rad));
                if (crossW <= SEPLAT_REDUCED_WARN) { st = 1; }
            }
            if (apart && lastDist > 5 && track != "OPPOSITE") { st = 0; }
            r.Status = st;
            return r;
        }

        /// <summary>One alert in the form the server's /PluginConflicts takes: callsignA,callsignB,W|C,minutes,gap,levelA,levelB,SAME|OPP|CROSS,lat,lon,nowNm</summary>
        public static string Line(ConfAc a, ConfAc b, int status)
        {
            double lat0 = a.Lat, lon0 = a.Lon;
            double kx = 60.0 * Math.Cos(lat0 * Rad);
            double bx = (b.Lon - lon0) * kx, by = (b.Lat - lat0) * 60.0;
            double hA = a.Hdg * Rad, hB = b.Hdg * Rad, sA = a.Gs / 60.0, sB = b.Gs / 60.0;
            double avx = sA * Math.Sin(hA), avy = sA * Math.Cos(hA), bvx = sB * Math.Sin(hB), bvy = sB * Math.Cos(hB);
            double wx = bvx - avx, wy = bvy - avy, ww = wx * wx + wy * wy;
            double t = ww > 1e-9 ? -(bx * wx + by * wy) / ww : 0.0;
            if (t < 0.0) { t = 0.0; }
            if (t > 20.0) { t = 20.0; }
            double cax = avx * t, cay = avy * t, cbx = bx + bvx * t, cby = by + bvy * t;
            double gap = Math.Sqrt((cbx - cax) * (cbx - cax) + (cby - cay) * (cby - cay));
            double now = Math.Sqrt(bx * bx + by * by);
            double diff = Math.Abs(a.Hdg - b.Hdg); if (diff > 180.0) { diff = 360.0 - diff; }
            string rel = diff > 150.0 ? "OPP" : (diff < 30.0 ? "SAME" : "CROSS");
            var ci = CultureInfo.InvariantCulture;
            return string.Join(",", new[]
            {
                a.Callsign, b.Callsign, status == 2 ? "C" : "W",
                ((int)Math.Round(t)).ToString(ci), ((int)Math.Round(gap)).ToString(ci),
                ((int)Math.Round(a.Alt / 100.0)).ToString(ci), ((int)Math.Round(b.Alt / 100.0)).ToString(ci), rel,
                (lat0 + cay / 60.0).ToString("0.000", ci), (lon0 + cax / kx).ToString("0.000", ci), ((int)Math.Round(now)).ToString(ci)
            });
        }

        /// <summary>
        /// All alerts where at least one of the two aircraft is in <paramref name="mine"/>. Only aircraft in <paramref name="scope"/>
        /// (oceanic airspace, or just left it) are checked, and a pair needs both to be in scope.
        /// </summary>
        public static string Report(IList<ConfAc> all, ISet<string> mine, ISet<string> scope, out int count)
        {
            var sb = new StringBuilder();
            count = 0;
            for (int i = 0; i < all.Count; i++)
            {
                for (int j = 0; j < all.Count; j++)
                {
                    if (i == j) { continue; }
                    ConfAc a = all[i], b = all[j];
                    if (!mine.Contains(a.Callsign)) { continue; }
                    if (mine.Contains(b.Callsign) && j < i) { continue; }          // a pair of mine is reported once
                    if (!scope.Contains(a.Callsign) || !scope.Contains(b.Callsign)) { continue; }
                    if (TooFar(a, b)) { continue; }
                    ConfResult r = Detect(a, b);
                    if (r.Status == 0) { continue; }
                    if (count >= 30) { return sb.ToString(); }
                    if (sb.Length > 0) { sb.Append(';'); }
                    sb.Append(Line(a, b, r.Status));
                    count++;
                }
            }
            return sb.ToString();
        }
    }
}
