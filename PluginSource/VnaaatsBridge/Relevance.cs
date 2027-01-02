using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using vatsys;
using static vatsys.FDP2;
using static vatsys.RDP;
using static vatsys.SectorsVolumes;

namespace VnaaatsBridge
{
    /// <summary>
    /// Which aircraft are "oceanic traffic", like the EuroScope plugin's relevance test: an aircraft is relevant when it is inside the
    /// oceanic airspace, or its flight plan route enters it within <see cref="Minutes"/> minutes, and it stays relevant for
    /// <see cref="TailMinutes"/> minutes after it stops qualifying. Everything else (the rest of Europe, say) can be hidden on the display.
    ///
    /// The airspace is taken from the vatSys profile itself (the named volumes in Volumes.xml), so nothing is hard-coded in geometry.
    /// The hiding is done through the two levers a plugin has: a fully transparent track colour, and switching the track's label off.
    /// Which of the two vatSys honours is not known yet, so the test window can switch each on its own.
    /// </summary>
    internal static class Relevance
    {
        // ---- settings (vnaaats-bridge.cfg, or the test window) ---------------------------------------------
        public static string Mode = "both";               // off | both | colour | label
        public static int Minutes = 60;                   // relevant when the route enters the airspace within this many minutes
        public static int TailMinutes = 15;               // and for this long after the aircraft stops qualifying
        public static string[] VolumeNames =
        {
            "EGGX_SHANWICK", "CZQX_GANDER", "CZQX_NYTRANSITION", "CZQX_SONDERSTROM", "BIRD_6", "BIRD_1", "BIRD_2", "BIRD_3", "NUUK", "LPPO_FSS", "NY_FSS",
        };

        private const double EarthNm = 3440.065;
        private const double MinSpeedKt = 250;            // slower aircraft (or none reported) are treated as this fast when timing the entry
        private const int RecheckSeconds = 4;
        private const double StepNm = 10;                 // the route is checked every 10 NM along each leg

        private sealed class Poly
        {
            public string Name;
            public double[] Lat;
            public double[] Lon;
        }

        private sealed class State
        {
            public DateTime Checked = DateTime.MinValue;
            public DateTime LastQualified = DateTime.MinValue;
            public bool Relevant = true;
            public int EntryMin = -1;                 // 0 = inside the airspace, n = enters in about n minutes, -1 = not known / not entering
            public string Why = "not checked yet";
        }

        private static readonly List<Poly> Polys = new List<Poly>();
        private static bool _loaded;
        private static readonly Dictionary<string, State> States = new Dictionary<string, State>(StringComparer.OrdinalIgnoreCase);
        private static readonly HashSet<Track> LabelOff = new HashSet<Track>();
        private static int _logged;
        private static DateTime _logWindow = DateTime.MinValue;

        public static bool UseColour { get { return Mode == "both" || Mode == "colour"; } }
        public static bool UseLabel { get { return Mode == "both" || Mode == "label"; } }

        public static void SetMode(string mode)
        {
            mode = (mode ?? "").Trim().ToLowerInvariant();
            if (mode != "off" && mode != "both" && mode != "colour" && mode != "label")
            {
                return;
            }
            Mode = mode;
        }

        // ---- the airspace ----------------------------------------------------------------------------------

        private static void EnsureLoaded()
        {
            if (_loaded)
            {
                return;
            }
            _loaded = true;
            try
            {
                var missing = new List<string>();
                foreach (string want in VolumeNames)
                {
                    Volume vol = SectorsVolumes.Volumes.FirstOrDefault(v => string.Equals(v.Name, want, StringComparison.OrdinalIgnoreCase));
                    if (vol == null || vol.Boundary == null || vol.Boundary.Count < 3)
                    {
                        missing.Add(want);
                        continue;
                    }
                    var pts = vol.Boundary;
                    Polys.Add(new Poly { Name = want, Lat = pts.Select(p => p.Latitude).ToArray(), Lon = pts.Select(p => p.Longitude).ToArray() });
                }
                Bridge.Log("Traffic filter: loaded " + Polys.Count + " oceanic volume(s) from the profile" +
                           (missing.Count > 0 ? "; NOT found in the profile: " + string.Join(", ", missing) : "") + ". Mode " + Mode + ", " + Minutes + " min ahead, " + TailMinutes + " min tail.");
                if (Polys.Count == 0)
                {
                    Bridge.Log("Traffic filter: no oceanic volume found, so NOTHING is hidden (check oceanicvolumes= in vnaaats-bridge.cfg).");
                }
            }
            catch (Exception ex)
            {
                Polys.Clear();
                Bridge.Log("Traffic filter: could not read the profile's volumes (" + ex.GetType().Name + ": " + ex.Message + "), so NOTHING is hidden.");
            }
        }

        internal static void AddPolygonForTest(string name, double[] lat, double[] lon)
        {
            Polys.Add(new Poly { Name = name, Lat = lat, Lon = lon });
        }

        private static bool Inside(double lat, double lon, out string name)
        {
            foreach (Poly p in Polys)
            {
                bool inside = false;
                for (int i = 0, j = p.Lat.Length - 1; i < p.Lat.Length; j = i++)
                {
                    if ((p.Lat[i] > lat) != (p.Lat[j] > lat) &&
                        lon < (p.Lon[j] - p.Lon[i]) * (lat - p.Lat[i]) / (p.Lat[j] - p.Lat[i]) + p.Lon[i])
                    {
                        inside = !inside;
                    }
                }
                if (inside)
                {
                    name = p.Name;
                    return true;
                }
            }
            name = null;
            return false;
        }

        /// <summary>The point a fraction f of the way from a to b along the great circle.</summary>
        private static void Between(Coordinate a, Coordinate b, double f, out double lat, out double lon)
        {
            double la1 = a.Latitude * Math.PI / 180, lo1 = a.Longitude * Math.PI / 180, la2 = b.Latitude * Math.PI / 180, lo2 = b.Longitude * Math.PI / 180;
            double d = Math.Acos(Math.Max(-1, Math.Min(1, Math.Sin(la1) * Math.Sin(la2) + Math.Cos(la1) * Math.Cos(la2) * Math.Cos(lo2 - lo1))));
            if (d < 1e-9)
            {
                lat = a.Latitude; lon = a.Longitude;
                return;
            }
            double A = Math.Sin((1 - f) * d) / Math.Sin(d), B = Math.Sin(f * d) / Math.Sin(d);
            double x = A * Math.Cos(la1) * Math.Cos(lo1) + B * Math.Cos(la2) * Math.Cos(lo2);
            double y = A * Math.Cos(la1) * Math.Sin(lo1) + B * Math.Cos(la2) * Math.Sin(lo2);
            double z = A * Math.Sin(la1) + B * Math.Sin(la2);
            lat = Math.Atan2(z, Math.Sqrt(x * x + y * y)) * 180 / Math.PI;
            lon = Math.Atan2(y, x) * 180 / Math.PI;
        }

        private static double Nm(double lat1, double lon1, double lat2, double lon2)
        {
            double p1 = lat1 * Math.PI / 180, p2 = lat2 * Math.PI / 180, dl = (lon2 - lon1) * Math.PI / 180;
            double c = Math.Sin(p1) * Math.Sin(p2) + Math.Cos(p1) * Math.Cos(p2) * Math.Cos(dl);
            return Math.Acos(Math.Max(-1, Math.Min(1, c))) * EarthNm;
        }

        // ---- the test -------------------------------------------------------------------------------------

        /// <summary>Is this aircraft oceanic traffic right now? Asked for every drawn track, so the answer is kept for a few seconds.</summary>
        public static bool IsRelevant(string callsign, Coordinate pos, double groundspeed, FDR fdr)
        {
            State st;
            if (!States.TryGetValue(callsign, out st))
            {
                st = new State();
                States[callsign] = st;
            }
            DateTime now = DateTime.UtcNow;
            if ((now - st.Checked).TotalSeconds < RecheckSeconds)
            {
                return st.Relevant;
            }
            st.Checked = now;

            bool was = st.Relevant;
            string why;
            int entry;
            bool qualifies = Qualifies(pos, groundspeed, RouteOf(fdr), out why, out entry);
            st.EntryMin = entry;
            if (qualifies)
            {
                st.LastQualified = now;
                st.Relevant = true;
                st.Why = why;
            }
            else if (st.LastQualified != DateTime.MinValue && (now - st.LastQualified).TotalMinutes <= TailMinutes)
            {
                st.Relevant = true;
                st.Why = "kept for " + TailMinutes + " min after leaving (" + (int)(now - st.LastQualified).TotalMinutes + " min ago)";
            }
            else
            {
                st.Relevant = false;
                st.Why = why;
            }
            if (st.Relevant != was)
            {
                LogChange(callsign, st);
            }
            return st.Relevant;
        }

        private static List<Coordinate> RouteOf(FDR fdr)
        {
            var traj = fdr == null ? null : fdr.Trajectory;
            return traj == null ? null : traj.Select(p => p.Location).ToList();
        }

        /// <summary>The test itself. <paramref name="route"/> is the flight plan's predicted route (null when there is no flight plan).</summary>
        internal static bool Qualifies(Coordinate pos, double groundspeed, IList<Coordinate> route, out string why)
        {
            int entry;
            return Qualifies(pos, groundspeed, route, out why, out entry);
        }

        internal static bool Qualifies(Coordinate pos, double groundspeed, IList<Coordinate> route, out string why, out int entryMin)
        {
            string area;
            entryMin = -1;
            if (Inside(pos.Latitude, pos.Longitude, out area))
            {
                entryMin = 0;
                why = "inside " + area;
                return true;
            }
            var traj = route;
            if (traj == null || traj.Count < 2)
            {
                why = route == null ? "outside, no flight plan" : "outside, flight plan has no route ahead yet";
                return false;
            }

            // the route point nearest the aircraft, then along the route to the first point inside the airspace
            int near = 0;
            double best = double.MaxValue;
            for (int i = 0; i < traj.Count; i++)
            {
                double d = Nm(pos.Latitude, pos.Longitude, traj[i].Latitude, traj[i].Longitude);
                if (d < best) { best = d; near = i; }
            }
            double along = best;
            double speed = Math.Max(groundspeed, MinSpeedKt);
            double limit = (Minutes + 5) / 60.0 * speed;              // no need to look further along the route than this
            bool seenLater = false;
            string laterArea = null;
            int laterMins = 0;
            for (int i = near + 1; i < traj.Count && along <= limit + StepNm; i++)
            {
                Coordinate a = traj[i - 1], b = traj[i];
                double len = Nm(a.Latitude, a.Longitude, b.Latitude, b.Longitude);
                int steps = Math.Max(1, (int)Math.Ceiling(len / StepNm));
                for (int k = 1; k <= steps; k++)
                {
                    double lat, lon;
                    Between(a, b, (double)k / steps, out lat, out lon);      // a leg can cross the boundary between two waypoints
                    double here = along + len * k / steps;
                    if (Inside(lat, lon, out area))
                    {
                        int mins = (int)Math.Round(here / speed * 60.0);
                        entryMin = mins;
                        if (mins <= Minutes)
                        {
                            why = "enters " + area + " in about " + mins + " min";
                            return true;
                        }
                        if (!seenLater) { seenLater = true; laterArea = area; laterMins = mins; }
                        k = steps;
                        i = traj.Count;
                        break;
                    }
                }
                along += len;
            }
            if (seenLater)
            {
                why = "enters " + laterArea + " in about " + laterMins + " min (later than " + Minutes + ")";
                return false;
            }
            why = "outside, route does not enter the oceanic airspace within " + Minutes + " min";
            return false;
        }

        private static void LogChange(string callsign, State st)
        {
            DateTime now = DateTime.UtcNow;
            if ((now - _logWindow).TotalSeconds > 60) { _logWindow = now; _logged = 0; }
            if (++_logged > 40)
            {
                if (_logged == 41) { Bridge.Log("Traffic filter: more than 40 changes in a minute, not logging the rest of this minute"); }
                return;
            }
            Bridge.Log("Traffic filter: " + callsign + (st.Relevant ? " SHOWN - " : " hidden - ") + st.Why);
        }

        // ---- used by the plugin's track colour hook --------------------------------------------------------

        private static string CallsignOf(Track t, out FDR fdr)
        {
            fdr = t.GetFDR(false);
            if (fdr != null && !string.IsNullOrEmpty(fdr.Callsign))
            {
                return fdr.Callsign;
            }
            var pilot = t.GetPilot();
            return pilot == null ? null : pilot.Callsign;
        }

        /// <summary>True when this track should be hidden (and the hiding is switched on, and the airspace is known).</summary>
        public static bool ShouldHide(Track t)
        {
            EnsureLoaded();
            if (Polys.Count == 0)
            {
                return false;
            }
            FDR fdr;
            string cs = CallsignOf(t, out fdr);
            if (string.IsNullOrEmpty(cs))
            {
                return false;
            }
            Coordinate pos = t.GetLocation();
            bool relevant = IsRelevant(cs, pos, t.GetGroundspeed(), fdr);    // evaluated even when hiding is off: the tag colours use the entry time
            return Mode != "off" && !relevant;
        }

        /// <summary>Minutes until this aircraft enters the oceanic airspace (0 = inside), or -1 when unknown or not entering.</summary>
        public static int EntryMinutes(string callsign)
        {
            State st;
            return callsign != null && States.TryGetValue(callsign, out st) ? st.EntryMin : -1;
        }

        /// <summary>Switches the track's label on or off to match (only tracks this class switched off are ever switched back on).</summary>
        public static void ApplyLabel(Track t, bool hide)
        {
            bool off = hide && UseLabel;
            if (off)
            {
                if (t.HasASDLabel)
                {
                    t.HasASDLabel = false;
                    LabelOff.Add(t);
                }
            }
            else if (LabelOff.Remove(t))
            {
                t.HasASDLabel = true;
            }
        }

        // ---- for the test window --------------------------------------------------------------------------

        public static string Summary()
        {
            if (Mode == "off")
            {
                return "traffic filter: off (all traffic shown)";
            }
            if (_loaded && Polys.Count == 0)
            {
                return "traffic filter: no oceanic volume found in the profile, all traffic shown";
            }
            DateTime now = DateTime.UtcNow;
            int seen = 0, shown = 0;
            foreach (State s in States.Values)
            {
                if ((now - s.Checked).TotalSeconds > 15) { continue; }
                seen++;
                if (s.Relevant) { shown++; }
            }
            return "traffic filter: " + Mode + ", tracks drawn lately " + seen + ", oceanic " + shown + ", hidden " + (seen - shown);
        }

        public static string Report()
        {
            var sb = new StringBuilder();
            DateTime now = DateTime.UtcNow;
            var live = States.Where(kv => (now - kv.Value.Checked).TotalSeconds <= 15).ToList();
            sb.AppendLine("Traffic filter (" + Mode + "): " + live.Count + " tracks drawn lately, " + live.Count(kv => kv.Value.Relevant) + " shown, " + live.Count(kv => !kv.Value.Relevant) + " hidden");
            foreach (var kv in live.Where(k => k.Value.Relevant).OrderBy(k => k.Key).Take(25))
            {
                sb.AppendLine("  shown  " + kv.Key + ": " + kv.Value.Why);
            }
            foreach (var kv in live.Where(k => !k.Value.Relevant).OrderBy(k => k.Key).Take(12))
            {
                sb.AppendLine("  hidden " + kv.Key + ": " + kv.Value.Why);
            }
            sb.AppendLine();
            sb.AppendLine(ColourDiag.Report());
            return sb.ToString().TrimEnd();
        }
    }
}
