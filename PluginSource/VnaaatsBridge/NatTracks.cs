using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Newtonsoft.Json.Linq;

namespace VnaaatsBridge
{
    /// <summary>
    /// Option: builds today's North Atlantic Tracks as a vatSys map ("Tracks and Airways/Current NAT Tracks") from the natTrak feed.
    /// vatSys reads its maps when it starts, so a map written while it is running shows at the NEXT start of vatSys.
    /// Switch on with nattracks=on in vnaaats-bridge.cfg (built at start-up and every 30 minutes), or press the button in the bridge window.
    /// </summary>
    internal static class NatTracks
    {
        public const string FeedUrl = "https://nattrak.vatsim.net/api/tracks";
        public const string MapFolder = "Tracks and Airways";
        public const string MapFile = "Current NAT Tracks.xml";
        public const string MapName = "Current NAT Tracks";

        public static bool Enabled;                 // nattracks=on
        private static Timer _timer;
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
            JArray tracks = JArray.Parse(json);
            foreach (JToken t in tracks)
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
                var pts = new List<string>();
                foreach (string r in route) { pts.Add(PointText(r)); }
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

        /// <summary>Profile folder = the folder above the one this dll is in (Profiles\NAME\Plugins\VnaaatsBridge.dll).</summary>
        internal static string MapPath()
        {
            string dir = Path.GetDirectoryName(System.Reflection.Assembly.GetExecutingAssembly().Location) ?? ".";
            string profile = Path.GetDirectoryName(dir) ?? dir;
            return Path.Combine(profile, "Maps", MapFolder, MapFile);
        }

        public static void Start()
        {
            if (!Enabled || _timer != null) { return; }
            _timer = new Timer(_ => BuildNow(false), null, 8000, 30 * 60 * 1000);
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
                    LastResult = "The feed had no current tracks, so the map file was left as it was.";
                    Bridge.Log("NAT tracks: " + LastResult);
                    return LastResult;
                }
                string path = MapPath();
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                string tmp = path + ".new";
                File.WriteAllText(tmp, xml, new UTF8Encoding(false));
                if (File.Exists(path)) { File.Delete(path); }
                File.Move(tmp, path);
                LastResult = "Wrote " + used.Count + " tracks (" + string.Join(", ", used) + "). vatSys shows them the next time it starts: Maps > " + MapFolder + " > " + MapName + ".";
                Bridge.Log("NAT tracks: " + LastResult);
                return LastResult;
            }
            catch (Exception ex)
            {
                LastResult = "Could not build the NAT tracks map: " + ex.Message;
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
