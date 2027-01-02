using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json.Linq;
using vatsys;
using vatsys.Plugin;
using static vatsys.FDP2;
using static vatsys.RDP;

namespace VnaaatsBridge
{
    /// <summary>What the vNAAATS server knows about one flight, as the EuroScope plugin's tag uses it.</summary>
    internal sealed class FlightRec
    {
        public string Type = "";
        public string Arrival = "";
        public string TrackedBy = "";
        public string TrackedById = "";
        public string Scratch = "";
        public int Level;              // the level assigned on the FDD, in flight levels (350)
        public int Mach;               // the assigned Mach, hundredths (84)
        public int ReqLevel;           // a level the pilot asked for by CPDLC that nobody has answered
        public int ReqMach;            // the same for Mach
        public bool Equipped = true;
        public bool NtSent;            // the natTrak reminder has been sent
        public bool Voice;             // the pilot reports positions by voice
        public bool Cpdlc;             // connected to our CPDLC station: the callsign is shown in [brackets]
        public double CmAt;            // when Contact Me was sent from the FDD (unix seconds), 0 = never
    }

    /// <summary>
    /// The EuroScope plugin's look, for the vatSys display: the same colours for the aircraft symbol and the tag text, and the same tag contents
    /// (callsign, level with the cleared level and a CPDLC request, speed or assigned Mach, H/O, not equipped, type and destination, note).
    /// The server's flight data is fetched every few seconds by <see cref="Bridge"/> and kept here.
    /// </summary>
    internal static class TagData
    {
        // The EuroScope plugin's colours (Styles.h)
        public static readonly CustomColour White = new CustomColour(255, 255, 255);
        public static readonly CustomColour Orange = new CustomColour(255, 128, 0);           // tracked by me
        public static readonly CustomColour Blue = new CustomColour(130, 175, 192);           // not mine
        public static readonly CustomColour Green = new CustomColour(0, 200, 83);             // voice position reports nobody tracks
        public static readonly CustomColour Yellow = new CustomColour(240, 231, 76);
        public static readonly CustomColour Red = new CustomColour(195, 67, 67);
        public static readonly CustomColour Purple = new CustomColour(198, 74, 255);          // not cleared yet, and 15 minutes from the airspace or in it
        public static readonly CustomColour RedStar = new CustomColour(255, 0, 0);

        private static Dictionary<string, FlightRec> _recs = new Dictionary<string, FlightRec>(StringComparer.OrdinalIgnoreCase);
        public static DateTime Updated = DateTime.MinValue;
        public static int Count { get { return _recs.Count; } }

        public static FlightRec Get(string callsign)
        {
            FlightRec r;
            return callsign != null && _recs.TryGetValue(callsign, out r) ? r : null;
        }

        /// <summary>Takes the server's answer to /GetAllFlightData (a JSON list). Called from a worker thread.</summary>
        public static void Refresh(string json)
        {
            var next = new Dictionary<string, FlightRec>(StringComparer.OrdinalIgnoreCase);
            foreach (JToken t in JArray.Parse(json))
            {
                string cs = Str(t["callsign"]);
                if (cs.Length == 0)
                {
                    continue;
                }
                var r = new FlightRec
                {
                    Type = Str(t["type"]),
                    Arrival = Str(t["arrival"]),
                    TrackedBy = Str(t["trackedBy"]),
                    TrackedById = Str(t["trackedById"]),
                    Scratch = Str(t["scratch"]),
                    Level = Int(t["assignedLevel"]),
                    Mach = Int(t["assignedMach"]),
                    ReqLevel = Int(t["reqLevel"]),
                    ReqMach = Int(t["reqMach"]),
                    Equipped = t["isEquipped"] == null || t["isEquipped"].Type == JTokenType.Null || Bool(t["isEquipped"]),
                    NtSent = Truthy(t["ntSent"]),
                    Voice = Truthy(t["voiceReports"]),
                    CmAt = Dbl(t["cmAt"]),
                    Cpdlc = Truthy(t["cpdlc"]) && !Truthy(t["cpdlcRelease"]),
                };
                next[cs] = r;
            }
            _recs = next;
            Updated = DateTime.UtcNow;
        }

        private static string Str(JToken t) { return t == null || t.Type == JTokenType.Null ? "" : t.ToString().Trim(); }
        private static int Int(JToken t) { int v; return t != null && int.TryParse(t.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out v) ? v : 0; }
        private static double Dbl(JToken t) { double v; return t != null && double.TryParse(t.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out v) ? v : 0; }
        private static bool Bool(JToken t) { return t != null && (t.Type == JTokenType.Boolean ? (bool)t : string.Equals(t.ToString(), "true", StringComparison.OrdinalIgnoreCase) || t.ToString() == "1"); }
        private static bool Truthy(JToken t)
        {
            if (t == null || t.Type == JTokenType.Null) { return false; }
            if (t.Type == JTokenType.Boolean) { return (bool)t; }
            if (t.Type == JTokenType.Object) { return ((JObject)t).HasValues; }
            string s = t.ToString();
            return s.Length > 0 && s != "0" && !string.Equals(s, "false", StringComparison.OrdinalIgnoreCase);
        }

        // ---- the look ------------------------------------------------------------------------------------

        /// <summary>The first line of the tag names who tracks the aircraft. For my own aircraft it is my own callsign, so it is hidden unless vnaaats-bridge.cfg says owner=all.</summary>
        internal static bool ShowOwnOwner = false;

        /// <summary>EuroScope flashes on a 2.2 s cycle: the first half of it is the "white" phase.</summary>
        private static bool FlashWhite { get { return (DateTime.UtcNow.Ticks / TimeSpan.TicksPerMillisecond) % 2200 >= 1100; } }

        internal sealed class Look
        {
            public FlightRec Rec;
            public bool Mine;
            public bool Tracked;          // by anyone
            public bool HandoffToMe;
            public bool HandoffByMe;      // I track it and have offered it on
            public bool Voice;            // reports by voice and nobody tracks it
            public bool Cleared;
            public bool Purple;           // not cleared, and inside the airspace or within 15 minutes of it
            public CustomColour Text;     // colour of the level, speed and the rest of the tag
            public CustomColour Callsign;
            public CustomColour Symbol;
        }

        public static Look Of(string callsign, FDR fdr)
        {
            var l = new Look { Rec = Get(callsign) };
            l.Mine = fdr != null && fdr.IsTrackedByMe;
            l.Tracked = l.Mine || (fdr != null && fdr.IsTracked) || (l.Rec != null && l.Rec.TrackedBy.Length > 0);
            l.HandoffToMe = fdr != null && Bridge.HandoffToMe(fdr);
            l.HandoffByMe = l.Mine && fdr != null && fdr.HandoffController != null;
            l.Voice = l.Rec != null && l.Rec.Voice && !l.Tracked;
            l.Cleared = (l.Rec != null && l.Rec.Level > 0) || l.Tracked;
            int entry = Relevance.EntryMinutes(callsign);
            l.Purple = !l.Cleared && entry >= 0 && entry < 15;

            // the tag text: blue, orange when mine, white when a handoff is offered to me
            l.Text = l.HandoffToMe ? White : l.Mine ? Orange : Blue;

            // the callsign: the same, then green (voice), white (I offered it on), purple (no clearance yet) in that order of strength
            l.Callsign = l.Mine ? Orange : Blue;
            if (l.Voice) { l.Callsign = Green; }
            if (l.HandoffByMe) { l.Callsign = White; }
            if (l.Purple) { l.Callsign = Purple; }

            // the aircraft symbol
            l.Symbol = Blue;
            if (l.Voice) { l.Symbol = Green; }
            else if (l.HandoffToMe) { l.Symbol = White; }
            else if (l.Mine) { l.Symbol = Orange; }
            // a conflict alert on it (same as EuroScope): warning = yellow symbol, callsign and tag; critical = symbol and callsign flash white and red
            int conf = Parity.ConflictOf(callsign);
            if (conf == 1) { l.Symbol = Yellow; l.Callsign = Yellow; l.Text = Yellow; }
            else if (conf == 2) { CustomColour c = Parity.FlashWhite() ? White : Red; l.Symbol = c; l.Callsign = c; }
            return l;
        }

        /// <summary>The callsign as shown on the tag for an aircraft connected by CPDLC: [BAW123].</summary>
        public static string CallsignText(string cs) { return "[" + cs + "]"; }

        private static CustomLabelItem Item(string text, CustomColour colour)
        {
            return new CustomLabelItem()
            {
                Text = text,
                Border = BorderFlags.None,
                ForeColourIdentity = Colours.Identities.Custom,
                CustomForeColour = colour,
            };
        }

        /// <summary>The tag items the profile's Labels.xml lays out. Returns null for an item that has nothing to show.</summary>
        public static CustomLabelItem LabelItem(string itemType, Track track, FDR fdr, RadarTrack rt)
        {
            string cs = fdr != null && !string.IsNullOrEmpty(fdr.Callsign) ? fdr.Callsign : (track.GetPilot() != null ? track.GetPilot().Callsign : null);
            if (string.IsNullOrEmpty(cs))
            {
                return null;
            }
            Look l = Of(cs, fdr);
            FlightRec r = l.Rec;
            int actual = rt != null ? (int)Math.Round(rt.CorrectedAltitude / 100.0) : 0;
            int cleared = r != null && l.Cleared ? r.Level : 0;

            switch (itemType)
            {
                case Plugin.OwnerItem:
                {
                    // the controller who has the aircraft (above the symbol in EuroScope)
                    string who = fdr != null && fdr.ControllingSector != null ? fdr.ControllingSector.Name : "";
                    if (who.Length == 0 && r != null) { who = r.TrackedById; }
                    // my own callsign over my own aircraft tells me nothing, so it is left out (owner=all in the cfg brings it back)
                    if (l.Mine && !ShowOwnOwner) { return null; }
                    return l.Tracked && who.Length > 0 ? Item(who, l.Text) : null;
                }

                case Plugin.CallsignItem:
                {
                    // [CALLSIGN] in square brackets while the aircraft is connected to our CPDLC station (as in EuroScope)
                    CustomLabelItem it = Item(r != null && r.Cpdlc ? CallsignText(cs) : cs, l.Callsign);
                    // Contact Me sent from the FDD and nobody tracking: a yellow outline, red after 20 minutes (gone after 4 hours)
                    if (r != null && r.CmAt > 0 && !l.Tracked)
                    {
                        double ageMin = (DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMinutes - r.CmAt / 60.0;
                        if (ageMin >= 0 && ageMin <= 240)
                        {
                            it.Border = BorderFlags.All;
                            it.CustomBorderColour = ageMin < 20 ? Yellow : Red;
                            it.BorderColourIdentity = Colours.Identities.Custom;
                        }
                    }
                    return it;
                }

                case Plugin.NtStarItem:
                    return r != null && r.NtSent ? Item("*", RedStar) : null;

                case Plugin.LevelItem:
                {
                    string text = actual > 0 ? actual.ToString(CultureInfo.InvariantCulture) : "---";
                    // a cleared level that differs from where the aircraft is: 390^400 climbing, 400v380 descending
                    if (cleared >= 10 && actual > 0 && Math.Abs(cleared - actual) >= 2)
                    {
                        text += (cleared > actual ? "^" : "v") + cleared.ToString(CultureInfo.InvariantCulture);
                    }
                    return Item(text, l.Text);
                }

                case Plugin.LevelReqItem:
                    // a level the pilot asked for by CPDLC and nobody has answered: ?370, flashing yellow and white
                    return r != null && r.ReqLevel >= 10 && r.ReqLevel != actual && r.ReqLevel != cleared
                        ? Item("?" + r.ReqLevel.ToString(CultureInfo.InvariantCulture), FlashWhite ? White : Yellow) : null;

                case Plugin.SpeedItem:
                {
                    // once somebody tracks it and a Mach is entered: the assigned Mach (M84), otherwise the ground speed (N485)
                    if (l.Tracked && r != null && r.Mach > 0)
                    {
                        return Item("M" + r.Mach.ToString(CultureInfo.InvariantCulture), l.Text);
                    }
                    return Item("N" + ((int)Math.Round(track.GetGroundspeed())).ToString(CultureInfo.InvariantCulture), l.Text);
                }

                case Plugin.SpeedReqItem:
                    return r != null && r.ReqMach >= 50 && r.ReqMach <= 99 && r.ReqMach != r.Mach
                        ? Item("?M" + r.ReqMach.ToString(CultureInfo.InvariantCulture), FlashWhite ? White : Yellow) : null;

                case Plugin.HandoffItem:
                    return l.HandoffToMe ? Item("H/O", l.Text) : null;

                case Plugin.EquipItem:
                    return r != null && !r.Equipped ? Item("*", l.Text) : null;

                case Plugin.TypeDestItem:
                {
                    string type = r != null && r.Type.Length > 0 ? r.Type : (fdr != null ? fdr.AircraftType : "");
                    string dest = r != null ? r.Arrival : "";
                    string text = (type + " " + dest).Trim();
                    return text.Length > 0 ? Item(text, l.Text) : null;
                }

                case Plugin.ScratchItem:
                    return r != null && r.Scratch.Length > 0 ? Item(r.Scratch, l.Text) : null;
            }
            return null;
        }
    }
}
