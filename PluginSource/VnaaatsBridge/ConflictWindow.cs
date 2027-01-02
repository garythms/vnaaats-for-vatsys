using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using vatsys;
using static vatsys.FDP2;

namespace VnaaatsBridge
{
    /// <summary>
    /// The conflict list of the EuroScope screen: one row per alert on an aircraft you track, critical first.
    /// Double-click a row to select the first aircraft of the pair in vatSys (the pair's tags are coloured while the alert lasts).
    /// </summary>
    internal sealed class ConflictWindow : Form
    {
        private static ConflictWindow _w;
        private readonly ListView _list = new ListView();
        private readonly Label _foot = new Label();
        private readonly Timer _t = new Timer();

        public static void Show_()
        {
            MMI.InvokeOnGUI(() =>
            {
                if (_w == null || _w.IsDisposed) { _w = new ConflictWindow(); }
                _w.Show();
                _w.BringToFront();
            });
        }

        private ConflictWindow()
        {
            Text = "Conflicts";
            StartPosition = FormStartPosition.Manual;
            Size = new Size(470, 260);
            MinimumSize = new Size(360, 120);
            ShowInTaskbar = false;
            BackColor = Color.FromArgb(24, 24, 24);
            ForeColor = Color.White;

            _list.Dock = DockStyle.Fill;
            _list.View = View.Details;
            _list.FullRowSelect = true;
            _list.BackColor = Color.FromArgb(24, 24, 24);
            _list.ForeColor = Color.White;
            _list.BorderStyle = BorderStyle.None;
            _list.Columns.Add("", 24);
            _list.Columns.Add("Aircraft", 150);
            _list.Columns.Add("Levels", 90);
            _list.Columns.Add("In", 50);
            _list.Columns.Add("Apart now", 70);
            _list.Columns.Add("Type", 60);
            _list.DoubleClick += (s, e) => SelectFirst();

            _foot.Dock = DockStyle.Bottom;
            _foot.Height = 20;
            _foot.ForeColor = Color.Gray;
            _foot.TextAlign = ContentAlignment.MiddleLeft;

            Controls.Add(_list);
            Controls.Add(_foot);

            _t.Interval = 3000;
            _t.Tick += (s, e) => Refresh_();
            _t.Start();
            Refresh_();
            FormClosed += (s, e) => _t.Stop();
        }

        /// <summary>The alert lines (A,B,W|C,minutes,gap,levelA,levelB,rel,lat,lon,nowNm) critical first, then the soonest.</summary>
        internal static string[][] Rows(string report)
        {
            return (report ?? "").Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(p => p.Split(','))
                .Where(f => f.Length >= 11)
                .OrderBy(f => f[2] == "C" ? 0 : 1)
                .ThenBy(f => { int m; return int.TryParse(f[3], out m) ? m : 99; })
                .ToArray();
        }

        private void Refresh_()
        {
            try
            {
                string[][] rows = Rows(Parity.LastConflicts);
                _list.BeginUpdate();
                _list.Items.Clear();
                foreach (string[] f in rows)
                {
                    bool crit = f[2] == "C";
                    var it = new ListViewItem(new[]
                    {
                        crit ? "C" : "W", f[0] + " / " + f[1], "F" + f[5] + " / F" + f[6], f[3] + " min", f[10] + " NM", f[7]
                    });
                    it.ForeColor = crit ? Color.FromArgb(225, 96, 96) : Color.FromArgb(240, 231, 76);
                    it.Tag = f[0];
                    _list.Items.Add(it);
                }
                _list.EndUpdate();
                _foot.Text = Parity.ConflictsOn
                    ? " " + rows.Length + " alert(s). C = critical, W = warning. Double-click selects the first aircraft."
                    : " Conflict alerts are switched off (conflicts=off in vnaaats-bridge.cfg).";
            }
            catch (Exception ex) { _foot.Text = " List failed: " + ex.Message; }
        }

        private void SelectFirst()
        {
            try
            {
                if (_list.SelectedItems.Count == 0) { return; }
                string cs = (string)_list.SelectedItems[0].Tag;
                FDR fdr = GetFDRs.ToList().FirstOrDefault(f => string.Equals(f.Callsign, cs, StringComparison.OrdinalIgnoreCase));
                Track track = fdr != null ? MMI.FindTrack(fdr) : null;
                if (track != null) { MMI.SelectedTrack = track; }
            }
            catch (Exception ex) { Bridge.LogOnce("conf-select", "Could not select the aircraft: " + ex.Message); }
        }
    }
}
