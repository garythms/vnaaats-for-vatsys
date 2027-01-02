using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using vatsys;
using static vatsys.FDP2;

namespace VnaaatsBridge
{
    /// <summary>
    /// The things the EuroScope plugin does by itself that the vatSys bridge was missing:
    /// getting your aircraft back after a crash or reconnect, keeping the scratchpad note in step with the FDD, and telling the FDD about conflicts.
    /// </summary>
    internal static class Parity
    {
        public static bool RetrackOn = true;      // retrack=off
        public static bool NotesOn = true;        // notes=off
        public static bool ConflictsOn = true;    // conflicts=off

        // ---- re-track after a crash / reconnect -----------------------------------------------------------

        private static int _phase;                // 0 = not connected, 1 = ask the server, 3 = taking them back, 4 = done
        private static DateTime _phaseAt = DateTime.MinValue;
        private static List<string> _todo = new List<string>();

        /// <summary>The server's "who had what" list must not be overwritten with an empty one before we have got the aircraft back.</summary>
        public static bool TrackedReportAllowed { get { return !RetrackOn || _phase == 4; } }

        /// <summary>The callsigns still to take back (for tests and the status line).</summary>
        public static int RetrackPending { get { return _phase == 3 ? _todo.Count : 0; } }

        public static void RetrackTick()
        {
            string me = Bridge.Me();
            if (me.Length == 0) { _phase = 0; return; }              // disconnected: start again at the next connection
            if (!RetrackOn) { _phase = 4; return; }
            if (_phase == 0) { _phase = 1; _phaseAt = DateTime.UtcNow; }
            if (_phase == 1)
            {
                try
                {
                    JObject j = JObject.Parse(Bridge.Get(Bridge.Url("/PluginRetrack", "&me=" + Uri.EscapeDataString(me))));
                    _todo = ((JArray)j["callsigns"] ?? new JArray()).Select(t => ((string)t ?? "").ToUpperInvariant()).Where(t => t.Length > 0).ToList();
                }
                catch (Exception ex)
                {
                    Bridge.LogOnce("retrack-fetch", "Could not ask the server which aircraft to take back: " + ex.Message);
                    if ((DateTime.UtcNow - _phaseAt).TotalSeconds > 60) { _phase = 4; }
                    return;
                }
                _phaseAt = DateTime.UtcNow;
                if (_todo.Count == 0) { _phase = 4; return; }
                Bridge.Log("Re-track: the server says you had " + string.Join(", ", _todo) + " before. Taking them back as their flight plans arrive.");
                _phase = 3;
            }
            if (_phase == 3)
            {
                var left = new List<string>();
                var done = new System.Threading.ManualResetEvent(false);
                MMI.InvokeOnGUI(() =>
                {
                    try
                    {
                        foreach (string cs in _todo)
                        {
                            FDR f = GetFDRs.ToList().FirstOrDefault(x => string.Equals(x.Callsign, cs, StringComparison.OrdinalIgnoreCase));
                            if (f == null) { left.Add(cs); continue; }                    // its flight plan has not arrived yet
                            if (f.IsTrackedByMe || f.IsTracked) { continue; }             // already back, or somebody else has it now
                            string how;
                            bool ok = Bridge.TakeAircraftForRetrack(f, out how);
                            Bridge.Log("Re-track " + cs + ": " + (ok ? "taken back" : "not taken (" + how + ")"));
                        }
                    }
                    catch (Exception ex) { Bridge.Log("Re-track failed: " + ex.Message); left.Clear(); }
                    finally { done.Set(); }
                });
                done.WaitOne(10000);
                _todo = left;
                if (_todo.Count == 0 || (DateTime.UtcNow - _phaseAt).TotalSeconds > 180)
                {
                    if (_todo.Count > 0) { Bridge.Log("Re-track: gave up on " + string.Join(", ", _todo) + " (no flight plan after 3 minutes)."); }
                    _phase = 4;
                }
            }
        }

        // ---- the scratchpad note --------------------------------------------------------------------------

        private static readonly Dictionary<string, string> NoteSeen = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, DateTime> NotePushed = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        private static readonly Regex NoteBad = new Regex("[^A-Z0-9 /.,+*-]");

        /// <summary>The note the way the FDD keeps it: capitals, single spaces, 15 characters, only the characters the server accepts.</summary>
        internal static string NoteNorm(string s)
        {
            string t = string.Join(" ", (s ?? "").ToUpperInvariant().Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries));
            t = NoteBad.Replace(t, "");
            return t.Length > 15 ? t.Substring(0, 15).TrimEnd() : t;
        }

        /// <summary>
        /// What to do with one aircraft's note. Returns "push" (send the vatSys note to the server), "write" (put the server's note into vatSys) or "".
        /// <paramref name="last"/> is what both sides said last time (null = first look).
        /// </summary>
        internal static string NoteDecide(string local, string server, string last, bool mine, bool justPushed, out string newLast)
        {
            string act = "";
            if (last == null)
            {
                newLast = local;                                   // first look: what vatSys has is the starting point
                if (local.Length > 0 && local != server) { return "push"; }
                last = local;
            }
            else { newLast = last; }
            if (local != last)                                     // changed in vatSys
            {
                newLast = local;
                return local != server ? "push" : "";
            }
            if (server != local && mine && !justPushed) { act = "write"; }   // changed on the FDD (only the tracking controller writes into vatSys)
            return act;
        }

        public static void NotesTick()
        {
            if (!NotesOn) { return; }
            var pushes = new List<KeyValuePair<string, string>>();
            var done = new System.Threading.ManualResetEvent(false);
            MMI.InvokeOnGUI(() =>
            {
                try
                {
                    foreach (FDR f in GetFDRs.ToList())
                    {
                        string cs = f.Callsign ?? "";
                        FlightRec rec = TagData.Get(cs);
                        if (cs.Length == 0 || rec == null) { continue; }
                        string local = NoteNorm(f.GlobalOpData), server = NoteNorm(rec.Scratch), last;
                        string seen;
                        NoteSeen.TryGetValue(cs, out seen);
                        DateTime at;
                        bool just = NotePushed.TryGetValue(cs, out at) && (DateTime.UtcNow - at).TotalSeconds < 25;
                        string act = NoteDecide(local, server, seen, f.IsTrackedByMe, just, out last);
                        if (act == "push") { pushes.Add(new KeyValuePair<string, string>(cs, local)); NotePushed[cs] = DateTime.UtcNow; }
                        else if (act == "write")
                        {
                            FDP2.SetGlobalOps(f, server);
                            last = NoteNorm(f.GlobalOpData);
                            Bridge.Log("Note for " + cs + " set in vatSys from the FDD: " + server);
                        }
                        NoteSeen[cs] = last;
                    }
                }
                catch (Exception ex) { Bridge.LogOnce("notes", "Note sync failed: " + ex.Message); }
                finally { done.Set(); }
            });
            if (!done.WaitOne(8000)) { return; }
            foreach (var p in pushes)
            {
                try { Bridge.Get(Bridge.Url("/PluginScratch", "&callsign=" + Uri.EscapeDataString(p.Key) + "&text=" + Uri.EscapeDataString(p.Value))); }
                catch (Exception ex) { Bridge.LogOnce("notes-push", "Could not send the note for " + p.Key + ": " + ex.Message); }
            }
        }

        // ---- conflict alerts --------------------------------------------------------------------------------

        private sealed class Hist { public double CurLat, CurLon; public DateTime CurAt; public bool Has; public double PrevLat, PrevLon; }
        private static readonly Dictionary<string, Hist> Histories = new Dictionary<string, Hist>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, DateTime> LastInside = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        private static DateTime _confAt = DateTime.MinValue, _confSentAt = DateTime.MinValue;
        private static string _confLast = "\u0001";
        private const double TailMinutes = 15;          // an aircraft that has left the oceanic airspace is checked for this long

        public static string LastConflicts = "";

        // callsign -> 1 (warning) or 2 (critical), for every aircraft in a reported pair: the symbol and callsign are coloured from it
        private static volatile Dictionary<string, int> _confStatus = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        public static int ConflictOf(string callsign)
        {
            int st;
            return ConflictsOn && callsign != null && _confStatus.TryGetValue(callsign, out st) ? st : 0;
        }

        /// <summary>The report lines (A,B,W|C,...) as a callsign -> tier table.</summary>
        internal static Dictionary<string, int> ParseStatus(string pairs)
        {
            var d = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (string pair in (pairs ?? "").Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string[] f = pair.Split(',');
                if (f.Length < 3) { continue; }
                int tier = f[2] == "C" ? 2 : 1;
                foreach (string cs in new[] { f[0], f[1] })
                {
                    int old;
                    if (!d.TryGetValue(cs, out old) || old < tier) { d[cs] = tier; }
                }
            }
            return d;
        }

        /// <summary>Red for a critical conflict flashes with white every second or so, as on the EuroScope screen.</summary>
        public static bool FlashWhite() { return (DateTime.UtcNow.Ticks / TimeSpan.TicksPerMillisecond) % 2000 >= 1100; }

        public static void ConflictsTick()
        {
            if (!ConflictsOn) { return; }
            DateTime now = DateTime.UtcNow;
            if ((now - _confAt).TotalSeconds < 3) { return; }
            _confAt = now;
            string pairs = null;
            var done = new System.Threading.ManualResetEvent(false);
            MMI.InvokeOnGUI(() =>
            {
                try { pairs = BuildPairs(now); }
                catch (Exception ex) { Bridge.LogOnce("conflicts", "Conflict check failed: " + ex.Message); }
                finally { done.Set(); }
            });
            if (!done.WaitOne(8000) || pairs == null) { return; }
            LastConflicts = pairs;
            _confStatus = ParseStatus(pairs);
            if (pairs == _confLast && (now - _confSentAt).TotalSeconds < 15) { return; }
            _confLast = pairs; _confSentAt = now;
            try { Bridge.Get(Bridge.Url("/PluginConflicts", "&me=" + Uri.EscapeDataString(Bridge.Me()) + "&pairs=" + Uri.EscapeDataString(pairs))); }
            catch (Exception ex) { Bridge.LogOnce("conflicts-send", "Could not send the conflict alerts: " + ex.Message); }
        }

        private static string BuildPairs(DateTime now)
        {
            var list = new List<ConfAc>();
            var mine = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var scope = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (RDP.RadarTrack rt in RDP.RadarTracks.ToList())
            {
                if (rt == null || rt.OnGround || rt.GroundSpeed < 50 || rt.LatLong == null) { continue; }
                FDR f = rt.CoupledFDR;
                string cs = f != null ? (f.Callsign ?? "") : (rt.ActualAircraft != null ? (rt.ActualAircraft.Callsign ?? "") : "");
                if (cs.Length == 0) { continue; }
                FlightRec rec = TagData.Get(cs);
                if (rec != null && rec.Voice) { continue; }                 // reports by voice: its position is calculated, not real
                var ac = new ConfAc
                {
                    Callsign = cs.ToUpperInvariant(), Lat = rt.LatLong.Latitude, Lon = rt.LatLong.Longitude, Alt = rt.CorrectedAltitude,
                    Gs = rt.GroundSpeed, Hdg = rt.Heading, Equipped = rec != null && rec.Equipped, Type = f != null ? (f.AircraftType ?? "") : ""
                };
                Hist h;
                if (!Histories.TryGetValue(cs, out h)) { h = new Hist { CurLat = ac.Lat, CurLon = ac.Lon, CurAt = now }; Histories[cs] = h; }
                else if ((now - h.CurAt).TotalSeconds >= 8) { h.PrevLat = h.CurLat; h.PrevLon = h.CurLon; h.Has = true; h.CurLat = ac.Lat; h.CurLon = ac.Lon; h.CurAt = now; }
                if (h.Has) { ac.HavePrev = true; ac.PLat = h.PrevLat; ac.PLon = h.PrevLon; }
                if (Relevance.EntryMinutes(cs) == 0) { LastInside[cs] = now; }
                DateTime li;
                if (LastInside.TryGetValue(cs, out li) && (now - li).TotalMinutes < TailMinutes) { scope.Add(ac.Callsign); }
                if (f != null && f.IsTrackedByMe) { mine.Add(ac.Callsign); }
                list.Add(ac);
            }
            if (Histories.Count > 3000) { Histories.Clear(); }
            int n;
            return Conflicts.Report(list, mine, scope, out n);
        }
    }
}
