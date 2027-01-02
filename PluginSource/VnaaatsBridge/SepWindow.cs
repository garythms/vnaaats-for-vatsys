using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using vatsys;
using static vatsys.FDP2;
using static vatsys.RDP;

namespace VnaaatsBridge
{
    /// <summary>
    /// The Sep and PIV tools of the EuroScope screen, as a window. Pick two aircraft (type the callsigns, or select one in vatSys and press
    /// "Use selected as A / B"), then Sep gives the closest approach and the separation status against the SOP minima (Conflicts.cs),
    /// and PIV lists both routes ahead with each fix, its estimate and level, and the time between the two at fixes they share.
    /// An aid only: the controller still applies the SOP.
    /// </summary>
    internal sealed class SepWindow : Form
    {
        private static SepWindow _w;
        private readonly TextBox _a = new TextBox(), _b = new TextBox(), _out = new TextBox();

        public static void Show_()
        {
            MMI.InvokeOnGUI(() =>
            {
                if (_w == null || _w.IsDisposed) { _w = new SepWindow(); }
                _w.Show();
                _w.BringToFront();
            });
        }

        private SepWindow()
        {
            Text = "Separation (Sep / PIV)";
            StartPosition = FormStartPosition.Manual;
            Size = new Size(560, 460);
            MinimumSize = new Size(460, 300);
            ShowInTaskbar = false;
            BackColor = Color.FromArgb(24, 24, 24);
            ForeColor = Color.White;

            Controls.Add(new Label { Left = 10, Top = 14, Width = 20, Text = "A:" });
            _a.SetBounds(32, 10, 110, 24);
            Controls.Add(_a);
            AddButton("Use selected as A", 148, 9, 120, (s, e) => Pick(_a));
            Controls.Add(new Label { Left = 290, Top = 14, Width = 20, Text = "B:" });
            _b.SetBounds(312, 10, 110, 24);
            Controls.Add(_b);
            AddButton("Use selected as B", 428, 9, 120, (s, e) => Pick(_b));
            AddButton("Sep", 10, 42, 80, (s, e) => Run(false));
            AddButton("PIV", 96, 42, 80, (s, e) => Run(true));
            Controls.Add(new Label { Left = 184, Top = 47, Width = 360, ForeColor = Color.Gray, Text = "An aid only: you still apply the SOP minima." });

            _out.SetBounds(10, 76, ClientSize.Width - 20, ClientSize.Height - 86);
            _out.Multiline = true;
            _out.ReadOnly = true;
            _out.ScrollBars = ScrollBars.Both;
            _out.WordWrap = false;
            _out.Font = new Font("Consolas", 9f);
            _out.BackColor = Color.FromArgb(24, 24, 24);
            _out.ForeColor = Color.White;
            _out.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            Controls.Add(_out);
        }

        private void AddButton(string text, int x, int y, int w, EventHandler h)
        {
            var b = new Button { Text = text, Left = x, Top = y, Width = w, Height = 26, ForeColor = Color.Black, BackColor = Color.Gainsboro };
            b.Click += h;
            Controls.Add(b);
        }

        private static string SelectedCallsign()
        {
            Track t = MMI.SelectedTrack;
            if (t == null) { return null; }
            FDR f = t.GetFDR(false);
            if (f != null && !string.IsNullOrEmpty(f.Callsign)) { return f.Callsign; }
            return t.GetPilot() != null ? t.GetPilot().Callsign : null;
        }

        private void Pick(TextBox box)
        {
            string cs = SelectedCallsign();
            if (cs == null) { _out.Text = "Select an aircraft in vatSys first."; return; }
            box.Text = cs.ToUpperInvariant();
        }

        private void Run(bool piv)
        {
            try
            {
                string ca = (_a.Text ?? "").Trim().ToUpperInvariant(), cb = (_b.Text ?? "").Trim().ToUpperInvariant();
                if (ca.Length == 0 || cb.Length == 0 || ca == cb) { _out.Text = "Pick two different aircraft (A and B)."; return; }
                ConfAc a = Make(ca), b = Make(cb);
                if (a == null || b == null) { _out.Text = (a == null ? ca : cb) + " has no radar track in vatSys right now."; return; }
                _out.Text = piv ? Piv(ca, cb, a, b) : Summary(a, b);
            }
            catch (Exception ex) { _out.Text = "Could not work it out: " + ex.Message; }
        }

        private static ConfAc Make(string cs)
        {
            foreach (RadarTrack rt in RDP.RadarTracks.ToList())
            {
                if (rt == null || rt.LatLong == null) { continue; }
                FDR f = rt.CoupledFDR;
                string name = f != null ? (f.Callsign ?? "") : (rt.ActualAircraft != null ? (rt.ActualAircraft.Callsign ?? "") : "");
                if (!string.Equals(name, cs, StringComparison.OrdinalIgnoreCase)) { continue; }
                FlightRec rec = TagData.Get(cs);
                return new ConfAc
                {
                    Callsign = cs, Lat = rt.LatLong.Latitude, Lon = rt.LatLong.Longitude, Alt = rt.CorrectedAltitude, Gs = rt.GroundSpeed, Hdg = rt.Heading,
                    Equipped = rec != null && rec.Equipped, Type = f != null ? (f.AircraftType ?? "") : ""
                };
            }
            return null;
        }

        /// <summary>The Sep result for two aircraft (pure: no vatSys calls, so it can be tested).</summary>
        internal static string Summary(ConfAc a, ConfAc b)
        {
            var ci = CultureInfo.InvariantCulture;
            ConfResult r = Conflicts.Detect(a, b);
            string[] f = Conflicts.Line(a, b, r.Status == 0 ? 1 : r.Status).Split(',');     // minutes to closest approach, NM apart then
            int alt = Math.Abs(a.Alt - b.Alt);
            bool rvsm = a.Alt <= Conflicts.RVSM_CEILING && b.Alt <= Conflicts.RVSM_CEILING;
            bool vsep = rvsm ? alt >= Conflicts.SEPV_LOW : alt >= Conflicts.SEPV_HIGH;
            bool both = a.Equipped && b.Equipped;
            var sb = new StringBuilder();
            sb.AppendLine("SEP  " + a.Callsign + " / " + b.Callsign);
            sb.AppendLine("Label: " + f[4] + "(" + f[3] + ")/" + (int)Math.Round(alt / 100.0) * 100 + "   closest approach in " + f[3] + " min at " + f[4] + " NM");
            sb.AppendLine("Now: " + (int)Math.Round(r.Nm) + " NM apart, about " + r.Minutes + " min at the closing speed");
            sb.AppendLine("Levels: F" + (int)Math.Round(a.Alt / 100.0) + " and F" + (int)Math.Round(b.Alt / 100.0) + " = " + alt + " ft apart: "
                + (vsep ? "vertically separated" : "NOT vertically separated (" + (rvsm ? "1000" : "2000") + " ft needed)"));
            sb.AppendLine("Tracks: " + r.Track + (r.Track == "NA" ? " (the paths do not meet ahead)" : ""));
            sb.AppendLine("Pair: " + (both ? "both equipped (FDD): 19 NM lateral, 14 NM longitudinal (17 NM if the tracks differ 45-89 degrees)"
                                           : "not both equipped: 60 NM lateral, 10 min same track, 15 min crossing"));
            sb.AppendLine("Opposite direction: vertical separation until 15 min before closest approach; not needed again once passed by "
                + (both ? "5 NM" : "10 min"));
            sb.AppendLine();
            sb.AppendLine("Status: " + (r.Status == 2 ? "CRITICAL" : r.Status == 1 ? "WARNING" : "OK (no alert)") + (vsep ? "  (vertical separation exists: no alert is raised)" : ""));
            return sb.ToString();
        }

        private static List<Tuple<string, DateTime, int>> RouteAhead(string callsign)
        {
            var list = new List<Tuple<string, DateTime, int>>();
            FDR fdr = GetFDRs.ToList().FirstOrDefault(x => string.Equals(x.Callsign, callsign, StringComparison.OrdinalIgnoreCase));
            if (fdr == null || fdr.Trajectory == null) { return list; }
            DateTime now = DateTime.UtcNow;
            foreach (FDR.PositionPrediction p in fdr.Trajectory.ToList())
            {
                if (p == null || p.RouteSegment == null || p.RouteSegment.Intersection == null) { continue; }
                if (p.ETO < now.AddMinutes(-2)) { continue; }
                string name = p.RouteSegment.Intersection.Name;
                if (string.IsNullOrEmpty(name) || (list.Count > 0 && list[list.Count - 1].Item1 == name)) { continue; }
                list.Add(Tuple.Create(name, p.ETO, (int)Math.Round(p.Altitude / 100.0)));
            }
            return list;
        }

        private static string Piv(string ca, string cb, ConfAc a, ConfAc b)
        {
            List<Tuple<string, DateTime, int>> ra = RouteAhead(ca), rb = RouteAhead(cb);
            var sb = new StringBuilder();
            sb.AppendLine("PIV  " + ca + " / " + cb + "   (fix, estimate UTC, level)");
            if (ra.Count == 0 || rb.Count == 0)
            {
                sb.AppendLine((ra.Count == 0 ? ca : cb) + " has no predicted route in vatSys yet.");
                return sb.ToString();
            }
            sb.AppendLine(ca.PadRight(24) + cb);
            int rows = Math.Max(ra.Count, rb.Count);
            for (int i = 0; i < rows; i++)
            {
                string l = i < ra.Count ? Row(ra[i]) : "", r = i < rb.Count ? Row(rb[i]) : "";
                sb.AppendLine(l.PadRight(24) + r);
            }
            sb.AppendLine();
            sb.AppendLine("Fixes both use (time between the two):");
            bool any = false;
            foreach (var x in ra)
            {
                var y = rb.FirstOrDefault(z => z.Item1 == x.Item1);
                if (y == null) { continue; }
                any = true;
                double d = (y.Item2 - x.Item2).TotalMinutes;
                sb.AppendLine("  " + x.Item1.PadRight(8) + (d >= 0 ? cb : ca) + " is " + Math.Abs(Math.Round(d)) + " min behind"
                    + (Math.Abs(d) < 10 ? "   (under 10 min)" : ""));
            }
            if (!any) { sb.AppendLine("  none: the routes share no fix"); }
            sb.AppendLine();
            sb.AppendLine("Check the minima: same track 10 min / crossing 15 min, or 14 NM (17 NM) for equipped pairs; Mach number technique may reduce 10 min.");
            return sb.ToString();
        }

        private static string Row(Tuple<string, DateTime, int> p)
        {
            return p.Item1.PadRight(7) + p.Item2.ToString("HHmm", CultureInfo.InvariantCulture) + " F" + p.Item3;
        }
    }
}
