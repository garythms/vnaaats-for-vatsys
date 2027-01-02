using System;
using System.Collections.Concurrent;
using System.ComponentModel.Composition;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using vatsys;
using vatsys.Plugin;
using static vatsys.FDP2;
using static vatsys.RDP;

namespace VnaaatsBridge
{
    /// <summary>
    /// vNAAATS Bridge - TEST plugin.
    ///
    /// Purpose: prove on a real vatSys install that a plugin can do the things the vNAAATS FDD will
    /// later ask for (set cleared level, take/hand off a track, open Contact Me / SELCAL, show a status
    /// tag on the label). Nothing here talks to the vNAAATS server or to the network: every action
    /// is started by a button click in the test window, on the aircraft selected in vatSys.
    ///
    /// Open it from the vatSys menu bar: Windows > "vNAAATS Bridge test".
    /// </summary>
    [Export(typeof(IPlugin))]
    public class Plugin : IPlugin, ILabelPlugin
    {
        public string Name => "vNAAATS Bridge (test)";

        // Label item type names. They must also appear as <Item Type="..."/> lines in the profile's Labels.xml.
        public const string StatusItem = "VNAAATS_Status";
        public const string SelcalItem = "VNAAATS_Selcal";

        // The EuroScope-style tag (see TagData.cs); every one is listed in the profile's Labels.xml
        public const string OwnerItem = "VNAAATS_Owner";
        public const string CallsignItem = "VNAAATS_Callsign";
        public const string NtStarItem = "VNAAATS_NtStar";
        public const string LevelItem = "VNAAATS_Level";
        public const string LevelReqItem = "VNAAATS_LevelReq";
        public const string SpeedItem = "VNAAATS_Speed";
        public const string SpeedReqItem = "VNAAATS_SpeedReq";
        public const string HandoffItem = "VNAAATS_Handoff";
        public const string EquipItem = "VNAAATS_Equip";
        public const string TypeDestItem = "VNAAATS_TypeDest";
        public const string ScratchItem = "VNAAATS_Scratch";

        private static readonly Regex SelcalRegex = new Regex(@"\bSEL/(\w{4})\b", RegexOptions.Compiled);

        /// <summary>Status text per callsign, shown by the VNAAATS_Status label item (test data set from the window).</summary>
        internal static readonly ConcurrentDictionary<string, string> Status =
            new ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        private static CustomToolStripMenuItem _menu;
        private static TestWindow _window;

        public Plugin()
        {
            _menu = new CustomToolStripMenuItem(
                CustomToolStripMenuItemWindowType.Main,
                CustomToolStripMenuItemCategory.Windows,
                new ToolStripMenuItem("vNAAATS Bridge test"));
            _menu.Item.Click += (s, e) => ShowWindow();
            MMI.AddCustomMenuItem(_menu);

            // Connects to the vNAAATS server (settings in vnaaats-bridge.cfg next to this dll)
            Bridge.Start();

            // Only the controllers that matter, instead of every controller in range (atclist=off keeps vatSys's own list)
            AtcWindow.Start();
            PilotChat.Start();
            var atc = new CustomToolStripMenuItem(
                CustomToolStripMenuItemWindowType.Main,
                CustomToolStripMenuItemCategory.Windows,
                new ToolStripMenuItem("Relevant controllers"));
            atc.Item.Click += (s, e) => AtcWindow.Show_();
            MMI.AddCustomMenuItem(atc);
            var conf = new CustomToolStripMenuItem(
                CustomToolStripMenuItemWindowType.Main,
                CustomToolStripMenuItemCategory.Windows,
                new ToolStripMenuItem("vNAAATS Conflicts"));
            conf.Item.Click += (s, e) => ConflictWindow.Show_();
            MMI.AddCustomMenuItem(conf);
            var sep = new CustomToolStripMenuItem(
                CustomToolStripMenuItemWindowType.Main,
                CustomToolStripMenuItemCategory.Windows,
                new ToolStripMenuItem("vNAAATS Sep / PIV"));
            sep.Item.Click += (s, e) => SepWindow.Show_();
            MMI.AddCustomMenuItem(sep);
        }

        internal static void ShowWindow()
        {
            MMI.InvokeOnGUI(() =>
            {
                if (_window == null || _window.IsDisposed)
                {
                    _window = new TestWindow();
                }
                _window.Show();
                _window.BringToFront();
            });
        }

        // ---- IPlugin -------------------------------------------------------------------------------------

        public void OnFDRUpdate(FDR updated)
        {
            // Later: send changes (e.g. new cleared level set in vatSys) back to the vNAAATS server.
        }

        public void OnRadarTrackUpdate(RadarTrack updated)
        {
        }

        // ---- ILabelPlugin --------------------------------------------------------------------------------

        public CustomLabelItem GetCustomLabelItem(string itemType, Track track, FDR flightDataRecord, RadarTrack radarTrack)
        {
            if (Config.EuroScopeTags && itemType.StartsWith("VNAAATS_", StringComparison.Ordinal) && itemType != StatusItem && itemType != SelcalItem)
            {
                try { return TagData.LabelItem(itemType, track, flightDataRecord, radarTrack); }
                catch (Exception ex)
                {
                    Bridge.LogOnce("tag-error-" + itemType, "Tag item " + itemType + " failed: " + ex.GetType().Name + " " + ex.Message);
                    return null;
                }
            }

            if (flightDataRecord == null)
            {
                return null;
            }

            switch (itemType)
            {
                case StatusItem:
                    string text;
                    if (!Status.TryGetValue(flightDataRecord.Callsign, out text) || string.IsNullOrEmpty(text))
                    {
                        return null;
                    }
                    return new CustomLabelItem()
                    {
                        Text = text,
                        Border = BorderFlags.None,
                        ForeColourIdentity = Colours.Identities.State,
                    };

                case SelcalItem:
                    string code;
                    if (!Bridge.Selcal.TryGetValue(flightDataRecord.Callsign, out code))
                    {
                        var m = SelcalRegex.Match(flightDataRecord.Remarks ?? "");
                        if (!m.Success)
                        {
                            return null;
                        }
                        code = m.Groups[1].Value;
                    }
                    return new CustomLabelItem()
                    {
                        Text = code,
                        Border = BorderFlags.None,
                        ForeColourIdentity = Colours.Identities.Default,
                    };
            }

            return null;
        }

        // Returning null keeps vatSys's own track colours.
        public CustomColour SelectASDTrackColour(Track track)
        {
            try
            {
                if (Highlight.ColourFor(Where(track)) != null) { return Highlight.ColourFor(Where(track)); }
                bool hide = Relevance.ShouldHide(track);
                Relevance.ApplyLabel(track, hide);
                if (hide && Relevance.UseColour)
                {
                    return new CustomColour(0, 0, 0, 0);     // fully transparent: the track symbol is not seen (if vatSys honours the alpha)
                }
                if (Config.EuroScopeTags)
                {
                    FDR fdr = track.GetFDR(false);
                    string cs = fdr != null && !string.IsNullOrEmpty(fdr.Callsign) ? fdr.Callsign : (track.GetPilot() != null ? track.GetPilot().Callsign : null);
                    if (!string.IsNullOrEmpty(cs))
                    {
                        return TagData.Of(cs, fdr).Symbol;   // blue, orange when mine, white when offered to me, green for voice reports
                    }
                    ColourDiag.Note("no callsign: no flight plan and no pilot data for the track", Where(track));
                }
            }
            catch (Exception ex)
            {
                Bridge.LogOnce("filter-error", "Traffic filter failed, all traffic is shown: " + ex.GetType().Name + " " + ex.Message);
                ColourDiag.Note("error: " + ex.GetType().Name + " " + (ex.Message.Length > 60 ? ex.Message.Substring(0, 60) : ex.Message), Where(track));
            }
            return null;
        }

        /// <summary>A short identity for a track in the report: its callsign if known, else where it is.</summary>
        private static string Where(Track track)
        {
            try
            {
                FDR fdr = track.GetFDR(false);
                if (fdr != null && !string.IsNullOrEmpty(fdr.Callsign)) { return fdr.Callsign; }
                var pilot = track.GetPilot();
                if (pilot != null && !string.IsNullOrEmpty(pilot.Callsign)) { return pilot.Callsign; }
                var c = track.GetLocation();
                return "unknown aircraft at " + c.Latitude.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + "," + c.Longitude.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);
            }
            catch { return "unknown aircraft"; }
        }

        public CustomColour SelectGroundTrackColour(Track track)
        {
            return null;
        }
    }
}
