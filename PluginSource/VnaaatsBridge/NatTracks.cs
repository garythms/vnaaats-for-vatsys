using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using Newtonsoft.Json.Linq;
using vatsys;

namespace VnaaatsBridge
{
    /// <summary>
    /// Option: builds today's North Atlantic Tracks as a vatSys map ("Tracks and Airways/Current NAT Tracks") from the natTrak feed.
    /// The map file is rewritten for the next start of vatSys, and the tracks already on the map are replaced while vatSys is running
    /// (vatSys only reads map files when it starts, so the running map is updated directly).
    /// On by default: built 8 seconds after start-up and every 30 minutes. nattracks=off in vnaaats-bridge.cfg stops it; there is also a button in the bridge window.
    /// </summary>
    internal static class NatTracks
    {
        public const string FeedUrl = "https://nattrak.vatsim.net/api/tracks";
        public const string MapFolder = "Tracks and Airways";
        public const string MapFile = "Current NAT Tracks.xml";
        public const string MapName = "Current NAT Tracks";

        public static bool Enabled = true;          // nattracks=off turns it off
        private static System.Threading.Timer _timer;
        private static int _busy;
        public static volatile string LastResult = "not built yet";

        private static readonly Regex LatLon = new Regex(@"^(\d{2})(\d{2})?/(\d{2,3})$", RegexOptions.Compiled);

        /// <summary>'56/20' -> '+56.000-020.000', '5730/30' -> '+57.500-030.000'; a fix name stays a name.</summary>
        internal static string PointText(string token)
        {
            Match m = LatLon.Match(token);
            if (!m.Success) { return token; }
            double lat = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            if (m.Groups[2].Success) { lat += int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) / 60.0; }
            int lon = int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
            return "+" + lat.ToString("00.000", CultureInfo.InvariantCulture) + "-" + lon.ToString("000.000", CultureInfo.InvariantCulture);
        }

        /// <summary>true, 1, "1", "true" count as yes; missing, null, false, 0 as no.</summary>
        private static bool Truthy(JToken t)
        {
            if (t == null || t.Type == JTokenType.Null) { return false; }
            if (t.Type == JTokenType.Boolean) { return (bool)t; }
            string v = t.ToString();
            return v.Length > 0 && v != "0" && !string.Equals(v, "false", StringComparison.OrdinalIgnoreCase);
        }

        private static string Esc(string s) { return System.Security.SecurityElement.Escape(s ?? ""); }

        /// <summary>The map file text for the tracks in the feed (JSON array). Returns the identifiers used through <paramref name="used"/>.</summary>
        internal static string BuildXml(string json, DateTime nowUtc, out List<string> used)
        {
            used = new List<string>();
            var sb = new StringBuilder();
            sb.AppendLine("<?xml version=\"1.0\" encoding=\"UTF-8\"?>");
            sb.AppendLine("<Maps>");
            sb.AppendLine("  <Map Type=\"System\" Name=\"" + MapName + "\" Priority=\"1\" CustomColourName=\"OffWhite\">");
            foreach (KeyValuePair<string, string[]> t in Select(json, nowUtc))
            {
                string id = t.Key;
                var pts = new List<string>();
                foreach (string r in t.Value) { pts.Add(PointText(r)); }
                sb.AppendLine("    <Line>");
                sb.AppendLine("      <Point>" + Esc(string.Join("/", pts)) + "</Point>");
                sb.AppendLine("    </Line>");
                sb.AppendLine("    <Label>");
                sb.AppendLine("      <Point Name=\"" + Esc(id) + "\">" + Esc(pts[0]) + "</Point>");
                sb.AppendLine("    </Label>");
                used.Add(id);
            }
            sb.AppendLine("  </Map>");
            sb.AppendLine("</Maps>");
            return sb.ToString();
        }

        /// <summary>The tracks to draw: identifier and route tokens, for tracks that are active, not Concorde, not expired and have at least two points.</summary>
        internal static List<KeyValuePair<string, string[]>> Select(string json, DateTime nowUtc)
        {
            var list = new List<KeyValuePair<string, string[]>>();
            foreach (JToken t in JArray.Parse(json))
            {
                if (!Truthy(t["active"])) { continue; }
                if (Truthy(t["concorde"])) { continue; }        // Concorde routes are already in the profile
                string validTo = (string)t["valid_to"];
                if (!string.IsNullOrEmpty(validTo))
                {
                    DateTime end;
                    if (DateTime.TryParse(validTo, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out end) && end < nowUtc) { continue; }
                }
                string routeing = ((string)t["last_routeing"] ?? "").Trim();
                string id = (string)t["identifier"] ?? "";
                string[] route = routeing.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                if (route.Length < 2 || id.Length == 0) { continue; }
                list.Add(new KeyValuePair<string, string[]>(id, route));
            }
            return list;
        }

        /// <summary>A route token as a position: '56/20' is 56N 20W, '5730/30' is 57.5N 30W, anything else is looked up as a fix.</summary>
        private static Coordinate Position(string token)
        {
            Match m = LatLon.Match(token);
            if (m.Success)
            {
                double lat = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                if (m.Groups[2].Success) { lat += int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) / 60.0; }
                return new Coordinate(lat, -int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture));
            }
            Airspace2.Intersection fix = Airspace2.GetIntersection(token);
            return fix != null ? fix.LatLong : null;
        }

        /// <summary>Replaces the lines and labels of the running map. Runs on vatSys's window thread. Returns the number of tracks drawn, or -1 if the profile has no such map.</summary>
        internal static int ApplyLive(string json, DateTime nowUtc)
        {
            DisplayMaps.Map map = null;
            foreach (DisplayMaps.Map m in DisplayMaps.Maps.ToArray())
            {
                if (m.Name == MapName && m.Folder == MapFolder) { map = m; break; }
            }
            if (map == null) { return -1; }
            var lines = new List<DisplayMaps.Map.Line>();
            var labels = new List<DisplayMaps.Map.Label>();
            foreach (KeyValuePair<string, string[]> t in Select(json, nowUtc))
            {
                var pts = new List<Coordinate>();
                foreach (string tok in t.Value)
                {
                    Coordinate c = Position(tok);
                    if (c != null) { pts.Add(c); } else { Bridge.LogOnce("nat-fix-" + tok, "NAT tracks: the fix " + tok + " (track " + t.Key + ") is not known to vatSys, so it is left out of the drawn line."); }
                }
                if (pts.Count < 2) { continue; }
                var line = new DisplayMaps.Map.Line();
                line.Points = pts;
                lines.Add(line);
                var label = new DisplayMaps.Map.Label();
                label.Name = t.Key;
                label.Location = pts[0];
                labels.Add(label);
            }
            map.Lines = lines;
            map.Labels = labels;
            return lines.Count;
        }

        /// <summary>Profile folder = the folder above the one this dll is in (Profiles\NAME\Plugins\VnaaatsBridge.dll).</summary>
        internal static string MapPath()
        {
            string dir = Path.GetDirectoryName(System.Reflection.Assembly.GetExecutingAssembly().Location) ?? ".";
            string profile = Path.GetDirectoryName(dir) ?? dir;
            return Path.Combine(profile, "Maps", MapFolder, MapFile);
        }

        /// <summary>Empties the running map (nothing is drawn) so that a file left from an earlier day never shows.</summary>
        internal static void ClearLive()
        {
            try
            {
                MMI.InvokeOnGUI(() =>
                {
                    try { ApplyLive("[]", DateTime.UtcNow); } catch (Exception ex) { Bridge.Log("NAT tracks: could not clear the map: " + ex.Message); }
                });
            }
            catch { }
        }

        /// <summary>The tick box in the bridge window: on builds and draws today's tracks now, off empties the map.</summary>
        public static string SetEnabled(bool on)
        {
            Enabled = on;
            if (on) { return BuildNow(true); }
            ClearLive();
            LastResult = "NAT tracks are switched off; the map is empty.";
            Bridge.Log("NAT tracks: " + LastResult);
            return LastResult;
        }

        public static void Start()
        {
            if (_timer != null) { return; }
            _timer = new System.Threading.Timer(_ => { if (Enabled) { BuildNow(false); } else { ClearLive(); } }, null, 8000, 30 * 60 * 1000);
        }

        /// <summary>Fetches the feed and rewrites the map file. Safe to call from any thread; never throws. Returns a line for the window.</summary>
        public static string BuildNow(bool fromButton)
        {
            if (Interlocked.Exchange(ref _busy, 1) == 1) { return "Already building."; }
            try
            {
                string json;
                using (var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) })
                {
                    http.DefaultRequestHeaders.UserAgent.ParseAdd("vnaaats-bridge");
                    json = http.GetStringAsync(FeedUrl).GetAwaiter().GetResult();
                }
                List<string> used;
                string xml = BuildXml(json, DateTime.UtcNow, out used);
                if (used.Count == 0)
                {
                    ClearLive();
                    LastResult = "The feed had no current tracks, so nothing is drawn.";
                    Bridge.Log("NAT tracks: " + LastResult);
                    return LastResult;
                }
                string path = MapPath();
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                string tmp = path + ".new";
                File.WriteAllText(tmp, xml, new UTF8Encoding(false));
                if (File.Exists(path)) { File.Delete(path); }
                File.Move(tmp, path);
                int drawn = -2;
                try
                {
                    var done = new ManualResetEvent(false);
                    MMI.InvokeOnGUI(() =>
                    {
                        try { drawn = ApplyLive(json, DateTime.UtcNow); } catch (Exception ex) { Bridge.Log("NAT tracks: live update failed: " + ex.Message); }
                        finally { done.Set(); }
                    });
                    done.WaitOne(5000);
                }
                catch (Exception ex) { Bridge.Log("NAT tracks: live update failed: " + ex.Message); }
                LastResult = "Today's tracks (" + string.Join(", ", used) + "): " + (drawn >= 0
                    ? "updated on the map now (Maps > " + MapFolder + " > " + MapName + ")."
                    : "saved for the next start of vatSys (Maps > " + MapFolder + " > " + MapName + ").");
                Bridge.Log("NAT tracks: " + LastResult);
                return LastResult;
            }
            catch (Exception ex)
            {
                ClearLive();
                LastResult = "Could not read today's NAT tracks (" + ex.Message + "), so none are drawn.";
                Bridge.Log("NAT tracks: " + LastResult);
                return LastResult;
            }
            finally
            {
                Interlocked.Exchange(ref _busy, 0);
            }
        }
    }
}
