using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using vatsys;

namespace VnaaatsBridge
{
    /// <summary>
    /// Tells the server who vatSys is hearing on the controller's frequencies (pilots and controllers talking), so the FDD can show
    /// the talker box, the Last RX list and F3 without TrackAudio, and Auto RCL can wait while somebody is talking.
    /// Read-only: it only looks at vatSys's frequency list and never transmits, tunes or changes anything.
    /// Settings: rx=off in vnaaats-bridge.cfg stops it.
    /// </summary>
    internal static class RxReport
    {
        public static bool Enabled = true;

        private static Timer _timer;
        private static int _busy;
        private static string _lastSent = "";
        private static DateTime _lastSentAt = DateTime.MinValue;
        private static bool _loggedWorking;

        /// <summary>One frequency as vatSys shows it: MHz text and the callsigns heard on it right now.</summary>
        internal struct Heard
        {
            public string Freq;
            public IList<string> Callsigns;
        }

        /// <summary>The two comma lists the server wants: callsigns, and the frequency of each in the same order. A callsign heard on two frequencies is listed once.</summary>
        internal static void Build(IEnumerable<Heard> heard, out string who, out string freq)
        {
            var names = new List<string>();
            var freqs = new List<string>();
            foreach (Heard h in heard)
            {
                if (h.Callsigns == null) { continue; }
                foreach (string raw in h.Callsigns)
                {
                    string cs = new string((raw ?? "").ToUpperInvariant().Where(c => char.IsLetterOrDigit(c) || c == '_' || c == '-').ToArray());
                    if (cs.Length == 0 || names.Contains(cs)) { continue; }
                    if (names.Count >= 8) { break; }
                    names.Add(cs);
                    freqs.Add(h.Freq ?? "");
                }
            }
            who = string.Join(",", names);
            freq = string.Join(",", freqs);
        }

        /// <summary>vatSys gives a frequency in Hz, kHz or MHz depending on the place; show it as MHz with three decimals ("" if it does not look like one).</summary>
        internal static string Mhz(double f)
        {
            if (f > 1000000) { f = f / 1000000.0; }
            else if (f > 1000) { f = f / 1000.0; }
            return f >= 100 && f <= 140 ? f.ToString("0.000", CultureInfo.InvariantCulture) : "";
        }

        /// <summary>Whether to send now: always when what is heard changed, and otherwise a quiet "still here" every few seconds (while somebody is talking, more often).</summary>
        internal static bool ShouldSend(string current, string last, TimeSpan sinceLast)
        {
            if (current != last) { return true; }
            bool talking = current.Length > 1;          // "who|freq": just "|" means nobody
            return sinceLast >= (talking ? TimeSpan.FromSeconds(3) : TimeSpan.FromSeconds(4));
        }

        public static void Start()
        {
            if (!Enabled || _timer != null) { return; }
            _timer = new Timer(_ => Tick(), null, 3000, 700);
        }

        private static void Tick()
        {
            if (Interlocked.Exchange(ref _busy, 1) == 1) { return; }
            try
            {
                if (!Enabled || Bridge.Paused || Config.Problem.Length > 0 || Bridge.Me().Length == 0) { return; }

                // only while vatSys's own voice (Audio for VATSIM) is connected; otherwise the FDD keeps using TrackAudio
                var heard = new List<Heard>();
                bool voice = false;
                var done = new ManualResetEvent(false);
                MMI.InvokeOnGUI(() =>
                {
                    try
                    {
                        voice = Audio.IsAFVConnected;
                        if (voice)
                        {
                            foreach (VSCSFrequency f in Audio.VSCSFrequencies.ToList())
                            {
                                if (f == null || !f.Receiving) { continue; }
                                var list = f.ReceivingCallsigns == null ? new List<string>() : f.ReceivingCallsigns.ToList();
                                heard.Add(new Heard { Freq = Mhz(f.Frequency), Callsigns = list });
                            }
                        }
                    }
                    catch { }
                    finally { done.Set(); }
                });
                if (!done.WaitOne(3000) || !voice) { return; }

                string who, freq;
                Build(heard, out who, out freq);
                string current = who + "|" + freq;
                if (!ShouldSend(current, _lastSent, DateTime.UtcNow - _lastSentAt)) { return; }

                Bridge.Get(Bridge.Url("/PluginRx", "&me=" + Uri.EscapeDataString(Bridge.Me()) + "&who=" + Uri.EscapeDataString(who) + "&freq=" + Uri.EscapeDataString(freq)));
                _lastSent = current;
                _lastSentAt = DateTime.UtcNow;
                if (!_loggedWorking)
                {
                    _loggedWorking = true;
                    Bridge.Log("Radio: reporting what vatSys hears to the server (for the FDD's talker box and Last RX). Turn off with rx=off.");
                }
            }
            catch (Exception ex)
            {
                Bridge.LogOnce("rx-" + (ex.Message.Length > 40 ? ex.Message.Substring(0, 40) : ex.Message), "Radio report failed (the FDD then has no vatSys RX): " + ex.Message);
            }
            finally
            {
                Interlocked.Exchange(ref _busy, 0);
            }
        }
    }
}
