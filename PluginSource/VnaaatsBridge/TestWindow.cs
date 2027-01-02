using System;
using System.Drawing;
using System.Windows.Forms;
using vatsys;
using static vatsys.FDP2;
using static vatsys.RDP;

namespace VnaaatsBridge
{
    /// <summary>
    /// Plain WinForms test window. Every button works on the aircraft currently selected in vatSys
    /// and writes what it did (or the error) to the log box, so a test session leaves a readable record.
    /// </summary>
    internal class TestWindow : Form
    {
        private readonly TextBox _log = new TextBox();
        private readonly TextBox _level = new TextBox();
        private readonly TextBox _status = new TextBox();
        private readonly Label _link = new Label();

        private void OnBridgeLog(string line)
        {
            if (IsDisposed || !IsHandleCreated)
            {
                return;
            }
            try { BeginInvoke((Action)(() => _log.AppendText(line + Environment.NewLine))); } catch { }
        }

        public TestWindow()
        {
            Text = "vNAAATS Bridge - test";
            Size = new Size(640, 680);
            StartPosition = FormStartPosition.CenterScreen;
            TopMost = true;

            var warn = new Label
            {
                Left = 10, Top = 8, Width = 600, Height = 34,
                Text = "TEST ONLY. Use the vatSys sweatbox, not the live network: commands from the FDD and the " +
                       "buttons below (accept, handoff, contact me) can send messages to other controllers and pilots.",
                ForeColor = Color.DarkRed,
            };
            Controls.Add(warn);

            _link.SetBounds(10, 44, 605, 34);
            _link.ForeColor = Color.DarkBlue;
            Controls.Add(_link);
            var refresh = new System.Windows.Forms.Timer { Interval = 1000 };
            refresh.Tick += (s, e) => _link.Text = Bridge.StatusText();
            refresh.Start();
            Disposed += (s, e) => { refresh.Stop(); Bridge.LogLine -= OnBridgeLog; };
            Bridge.LogLine += OnBridgeLog;
            _link.Text = Bridge.StatusText();

            var pause = new CheckBox { Left = 10, Top = 78, Width = 600, Height = 20, Text = "Pause the bridge (nothing is collected from or sent to the server)" };
            pause.CheckedChanged += (s, e) => { Bridge.Paused = pause.Checked; Bridge.Log(pause.Checked ? "Bridge PAUSED" : "Bridge resumed"); };
            Controls.Add(pause);

            int y = 104;
            Controls.Add(new Label { Left = 10, Top = y + 4, Width = 150, Text = "Hide non-oceanic traffic:" });
            var mode = new ComboBox { Left = 165, Top = y, Width = 170, DropDownStyle = ComboBoxStyle.DropDownList };
            mode.Items.AddRange(new object[] { "Off (show everything)", "Colour and label", "Colour only", "Label only" });
            mode.SelectedIndex = Relevance.Mode == "off" ? 0 : Relevance.Mode == "colour" ? 2 : Relevance.Mode == "label" ? 3 : 1;
            mode.SelectedIndexChanged += (s, e) =>
            {
                Relevance.SetMode(new[] { "off", "both", "colour", "label" }[mode.SelectedIndex]);
                Bridge.Log("Traffic filter mode: " + Relevance.Mode + " - look at the radar and say what disappeared");
            };
            Controls.Add(mode);
            AddButton("Show filter result", 345, y, (s, e) => Write(Relevance.Report()));
            y += 36;
            AddButton("1. Show selected aircraft", 10, y, ShowSelected);
            AddButton("Poll server now", 200, y, (s, e) => Bridge.PollNow());
            AddButton("Clear log", 370, y, (s, e) => _log.Clear());
            y += 36;
            var nat = new CheckBox { Left = 10, Top = y + 4, Width = 250, Height = 20, Text = "Show today's NAT tracks on the map", Checked = NatTracks.Enabled };
            nat.CheckedChanged += (s, e) =>
            {
                bool on = nat.Checked;
                Write(on ? "Building today's NAT tracks from the natTrak feed..." : "Switching the NAT tracks off...");
                System.Threading.ThreadPool.QueueUserWorkItem(_ =>
                {
                    string result = NatTracks.SetEnabled(on);
                    try { BeginInvoke((Action)(() => Write(result))); } catch { }
                });
            };
            Controls.Add(nat);
            AddButton("Refresh NAT tracks now", 270, y, (s, e) =>
            {
                Write("Refreshing the NAT tracks from the natTrak feed...");
                System.Threading.ThreadPool.QueueUserWorkItem(_ =>
                {
                    string result = NatTracks.Enabled ? NatTracks.BuildNow(true) : "NAT tracks are switched off: tick the box first.";
                    try { BeginInvoke((Action)(() => Write(result))); } catch { }
                });
            });

            y += 36;
            var fnt = new CheckBox { Left = 10, Top = y + 4, Width = 400, Height = 20, Text = "Radar text in Segoe UI (untick = vatSys's font)", Checked = FontSwap.Wanted };
            fnt.CheckedChanged += (s, e) =>
            {
                bool on = fnt.Checked;
                System.Threading.ThreadPool.QueueUserWorkItem(_ =>
                {
                    string result = FontSwap.Set(on);
                    try { BeginInvoke((Action)(() => Write(result))); } catch { }
                });
            };
            Controls.Add(fnt);
            y += 36;
            Controls.Add(new Label { Left = 10, Top = y + 4, Width = 110, Text = "Cleared level (FL):" });
            _level.SetBounds(125, y, 60, 24);
            _level.Text = "350";
            Controls.Add(_level);
            AddButton("2. Set cleared level (no message)", 200, y, SetLevel);

            y += 36;
            AddButton("3. Accept jurisdiction (track)", 10, y, Accept);
            AddButton("4. Open handoff menu", 200, y, Handoff);

            y += 36;
            AddButton("5. Open Contact Me menu", 10, y, ContactMe);
            AddButton("6. Open SELCAL window", 200, y, Selcal);

            y += 36;
            Controls.Add(new Label { Left = 10, Top = y + 4, Width = 110, Text = "Status tag text:" });
            _status.SetBounds(125, y, 60, 24);
            _status.Text = "CPDLC";
            _status.MaxLength = 8;
            Controls.Add(_status);
            AddButton("7. Set status tag", 200, y, SetStatus);
            AddButton("Clear status tag", 370, y, ClearStatus);

            y += 40;
            _log.SetBounds(10, y, 605, ClientSize.Height - y - 10);
            _log.Multiline = true;
            _log.ReadOnly = true;
            _log.ScrollBars = ScrollBars.Vertical;
            _log.Font = new Font("Consolas", 9f);
            _log.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            Controls.Add(_log);

            Write("Select an aircraft on the vatSys radar (or a strip), then press a button.");
        }

        private void AddButton(string text, int x, int y, EventHandler click)
        {
            var b = new Button { Text = text, Left = x, Top = y, Width = 170, Height = 28 };
            if (text.Length > 26)
            {
                b.Width = 250;
            }
            b.Click += click;
            Controls.Add(b);
        }

        private void Write(string line)
        {
            _log.AppendText(DateTime.UtcNow.ToString("HH:mm:ss") + "Z  " + line + Environment.NewLine);
        }

        /// <summary>Gets the selected track and its flight plan, or logs why not.</summary>
        private bool Selected(out Track track, out FDR fdr)
        {
            track = MMI.SelectedTrack;
            fdr = null;
            if (track == null)
            {
                Write("No aircraft selected in vatSys.");
                return false;
            }
            fdr = track.GetFDR(false);
            if (fdr == null)
            {
                Write("Selected aircraft has no flight plan.");
                return false;
            }
            return true;
        }

        private void Run(string what, Action<Track, FDR> action)
        {
            Track track;
            FDR fdr;
            if (!Selected(out track, out fdr))
            {
                return;
            }
            try
            {
                action(track, fdr);
                Write(fdr.Callsign + ": " + what + " - done");
            }
            catch (Exception ex)
            {
                Write(fdr.Callsign + ": " + what + " - FAILED: " + ex.GetType().Name + ": " + ex.Message);
            }
        }

        private void ShowSelected(object s, EventArgs e)
        {
            Run("show", (track, fdr) =>
            {
                Write("  callsign     " + fdr.Callsign);
                Write("  state        " + fdr.State);
                Write("  route        " + fdr.Route);
                Write("  cleared lvl  " + (fdr.CFLUpper == -1 ? "none" : "FL" + fdr.CFLUpper / 100));
                Write("  requested    " + (fdr.RFL <= 0 ? "none" : "FL" + fdr.RFL / 100));
                Write("  tracked      " + fdr.IsTracked + " (by me: " + fdr.IsTrackedByMe + ")");
                Write("  controlling  " + (fdr.ControllingSector == null ? "none" : fdr.ControllingSector.Name));
                Write("  remarks      " + fdr.Remarks);
                Write("  connected    " + Network.IsConnected + ", me: " + Network.Callsign);
            });
        }

        private void SetLevel(object s, EventArgs e)
        {
            int fl;
            if (!int.TryParse(_level.Text.Trim(), out fl) || fl < 0 || fl > 600)
            {
                Write("Enter a level as a number of hundreds of feet, e.g. 350.");
                return;
            }
            Run("set cleared level FL" + fl, (track, fdr) =>
            {
                // lowerLevel -1 = single level, upper = feet, visual=false, sendMessage=false.
                FDP2.SetCFL(fdr, -1, fl * 100, false, false);
            });
        }

        private void Accept(object s, EventArgs e)
        {
            Run("accept jurisdiction", (track, fdr) => MMI.AcceptJurisdiction(fdr));
        }

        private void Handoff(object s, EventArgs e)
        {
            Run("open handoff menu", (track, fdr) => MMI.OpenHandoffMenu(fdr));
        }

        private void ContactMe(object s, EventArgs e)
        {
            Run("open contact me menu", (track, fdr) => MMI.OpenContactMeMenu(track));
        }

        private void Selcal(object s, EventArgs e)
        {
            Run("open SELCAL window", (track, fdr) => MMI.OpenSELCALWindow(fdr));
        }

        private void SetStatus(object s, EventArgs e)
        {
            Run("set status tag '" + _status.Text + "'", (track, fdr) =>
            {
                Plugin.Status[fdr.Callsign] = _status.Text.Trim();
                Write("  (shows on the label once the VNAAATS_Status item is in Labels.xml)");
            });
        }

        private void ClearStatus(object s, EventArgs e)
        {
            Run("clear status tag", (track, fdr) =>
            {
                string removed;
                Plugin.Status.TryRemove(fdr.Callsign, out removed);
            });
        }
    }
}
