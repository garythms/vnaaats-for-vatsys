using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using vatsys;

namespace VnaaatsBridge
{
    /// <summary>
    /// A small list of only the controllers that matter (see AtcFilter). vatSys has no way for a plugin to filter its own
    /// ATC list, so this replaces it: the plugin switches vatSys's list off and shows this one instead.
    /// </summary>
    internal sealed class AtcWindow : Form
    {
        private static AtcWindow _w;
        private readonly ListView _list = new ListView();
        private readonly Label _foot = new Label();
        private readonly Timer _t = new Timer();

        public static bool Enabled = true;   // atclist=off in vnaaats-bridge.cfg leaves vatSys's own list alone

        public static void Show_()
        {
            MMI.InvokeOnGUI(() =>
            {
                if (_w == null || _w.IsDisposed)
                {
                    _w = new AtcWindow();
                }
                _w.Show();
                _w.BringToFront();
            });
        }

        /// <summary>Called once at start: hide vatSys's own (unfiltered) list and open ours.</summary>
        public static void Start()
        {
            if (!Enabled)
            {
                return;
            }
            MMI.InvokeOnGUI(() =>
            {
                try
                {
                    MMI.ATCList = false;
                    MMI.ATCList2 = false;
                }
                catch (Exception ex)
                {
                    Bridge.LogOnce("atc-off", "Could not switch vatSys's own ATC list off: " + ex.Message);
                }
                try { Show_(); }
                catch (Exception ex) { Bridge.LogOnce("atc-win", "Could not open the controllers list: " + ex.Message); }
            });
        }

        private AtcWindow()
        {
            Text = "Relevant controllers";
            StartPosition = FormStartPosition.Manual;
            Size = new Size(330, 300);
            MinimumSize = new Size(260, 120);
            ShowInTaskbar = false;
            BackColor = Color.FromArgb(24, 24, 24);
            ForeColor = Color.White;

            _list.Dock = DockStyle.Fill;
            _list.View = View.Details;
            _list.FullRowSelect = true;
            _list.HeaderStyle = ColumnHeaderStyle.None;
            _list.BackColor = Color.FromArgb(24, 24, 24);
            _list.ForeColor = Color.White;
            _list.BorderStyle = BorderStyle.None;
            _list.Columns.Add("Callsign", 150);
            _list.Columns.Add("Freq", 70);
            _list.Columns.Add("Name", 100);

            _foot.Dock = DockStyle.Bottom;
            _foot.Height = 20;
            _foot.ForeColor = Color.Gray;
            _foot.TextAlign = ContentAlignment.MiddleLeft;

            Controls.Add(_list);
            Controls.Add(_foot);

            _t.Interval = 5000;
            _t.Tick += (s, e) => Refresh_();
            _t.Start();
            Refresh_();
            FormClosed += (s, e) => _t.Stop();
        }

        private void Refresh_()
        {
            try
            {
                string mine = "";
                try { mine = Network.Callsign ?? ""; } catch { }
                List<NetworkATC> all = Network.GetOnlineATCs ?? new List<NetworkATC>();
                var rows = all.Where(a => a != null && AtcFilter.IsRelevant(a.Callsign, mine))
                              .OrderBy(a => a.Callsign, StringComparer.Ordinal).ToList();
                _list.BeginUpdate();
                _list.Items.Clear();
                foreach (NetworkATC a in rows)
                {
                    string f = a.Frequencies != null && a.Frequencies.Length > 0 ? AtcFilter.Freq(a.Frequencies[0]) : "";
                    var it = new ListViewItem(new[] { a.Callsign, f, a.RealName ?? "" });
                    if (string.Equals(a.Callsign, mine, StringComparison.OrdinalIgnoreCase))
                    {
                        it.ForeColor = Color.FromArgb(255, 128, 0);
                    }
                    _list.Items.Add(it);
                }
                _list.EndUpdate();
                _foot.Text = " " + rows.Count + " shown, " + (all.Count - rows.Count) + " others online not shown";
            }
            catch (Exception ex)
            {
                _foot.Text = " List failed: " + ex.Message;
            }
        }
    }
}
