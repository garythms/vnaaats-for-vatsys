using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using vatsys;
using static vatsys.FDP2;
using static vatsys.RDP;
using static vatsys.SectorsVolumes;

namespace VnaaatsBridge
{
    /// <summary>
    /// Settings from vnaaats-bridge.cfg (next to the plugin dll). Lines are  name=value ; '#' starts a comment.
    ///   server=https://vnaaats.com   the vNAAATS server (https only, except localhost)
    ///   key=...                      your personal plugin key: the same one as in the EuroScope plugin's vnaaats.cfg
    ///   me=CZQO_FSS                  optional: which position's commands to collect. Default: the callsign you are
    ///                                connected to vatSys with
    ///   poll=3                       seconds between checks for commands (2 to 10)
    ///   remotelog=1                  send a copy of the log to the server, like the EuroScope plugin (0 = off)
    /// The key is only ever read from this file. It is never written to the log or the window.
    /// </summary>
    internal static class Config
    {
        public static string Server = "https://vnaaats.com";
        public static string Key = "";
        public static string Me = "";
        public static int PollSeconds = 3;
        public static bool RemoteLog = true;
        public static bool EuroScopeTags = true;   // estags=0: leave vatSys's own symbol and tag colours alone
        public static bool AutoCouple = true;    // autocouple=0 turns off joining flight plans to their live track by callsign
        public static bool Activate = false;     // takeactivate=1: allow the vatSys activation step (EST) as a last resort when taking an aircraft
        public static string Path = "";
        public static string Problem = "";

        public static void Load()
        {
            Problem = "";
            try
            {
                string dir = System.IO.Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location) ?? ".";
                Path = System.IO.Path.Combine(dir, "vnaaats-bridge.cfg");
                if (!File.Exists(Path))
                {
                    Problem = "vnaaats-bridge.cfg not found next to the plugin (see the README)";
                    return;
                }
                foreach (string raw in File.ReadAllLines(Path))
                {
                    string line = raw.Trim();
                    int eq = line.IndexOf('=');
                    if (line.Length == 0 || line[0] == '#' || eq < 1)
                    {
                        continue;
                    }
                    string k = line.Substring(0, eq).Trim().ToLowerInvariant();
                    string v = line.Substring(eq + 1).Trim();
                    switch (k)
                    {
                        case "server": Server = v.TrimEnd('/'); break;
                        case "key": Key = v; break;
                        case "me": Me = new string(v.ToUpperInvariant().Where(c => char.IsLetterOrDigit(c) || c == '_' || c == '-').ToArray()); break;
                        case "poll": int p; if (int.TryParse(v, out p)) PollSeconds = Math.Max(2, Math.Min(10, p)); break;
                        case "remotelog": RemoteLog = v != "0"; break;
                        case "takeactivate": Activate = v == "1"; break;
                        case "autocouple": AutoCouple = v != "0"; break;
                        case "estags": EuroScopeTags = v != "0"; break;
                        case "retrack": Parity.RetrackOn = v != "0" && v != "off"; break;
                        case "notes": Parity.NotesOn = v != "0" && v != "off"; break;
                        case "conflicts": Parity.ConflictsOn = v != "0" && v != "off"; break;
                        case "selcal": SelcalSend.Window = v == "window"; break;
                        case "chat": PilotChat.Enabled = v != "off" && v != "0"; break;
                        case "rx": RxReport.Enabled = v != "off" && v != "0"; break;
                        case "font": FontSwap.Name = v; break;
                        case "fontscale": { double sc; if (double.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out sc) && sc >= 0.5 && sc <= 2.0) { FontSwap.Scale = sc; } break; }
                        case "nattracks": NatTracks.Enabled = v != "off" && v != "0"; break;
                        case "owner": TagData.ShowOwnOwner = v == "all" || v == "on" || v == "1"; break;
                        case "atclist": AtcWindow.Enabled = v != "off" && v != "0"; break;
                        case "relevance": Relevance.SetMode(v); break;
                        case "relevantminutes": int rm; if (int.TryParse(v, out rm)) Relevance.Minutes = Math.Max(10, Math.Min(240, rm)); break;
                        case "tailminutes": int tm; if (int.TryParse(v, out tm)) Relevance.TailMinutes = Math.Max(0, Math.Min(120, tm)); break;
                        case "oceanicvolumes": Relevance.VolumeNames = v.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).ToArray(); break;
                    }
                }
                Uri u;
                if (!Uri.TryCreate(Server, UriKind.Absolute, out u))
                {
                    Problem = "server= is not a web address";
                }
                else if (u.Scheme != Uri.UriSchemeHttps && !(u.IsLoopback && u.Scheme == Uri.UriSchemeHttp))
                {
                    Problem = "server= must start with https:// (the key is sent with every request)";
                }
                else if (Key.Length < 8)
                {
                    Problem = "key= is missing in vnaaats-bridge.cfg";
                }
            }
            catch (Exception ex)
            {
                Problem = "could not read vnaaats-bridge.cfg: " + ex.Message;
            }
        }
    }

    internal struct Result
    {
        public bool Ok;
        public string Message;
        public static Result Good(string m) { return new Result { Ok = true, Message = m }; }
        public static Result Fail(string m) { return new Result { Ok = false, Message = m }; }
    }

    /// <summary>
    /// Talks to the vNAAATS server exactly like the EuroScope plugin does:
    ///   GET  /PluginCommands      collect commands the FDD queued for this position (track, untrack, transfer, ...)
    ///   GET  /PluginCommandDone   report what happened to each command
    ///   GET  /PluginAsel          tell the FDD which aircraft is selected in vatSys
    ///   GET  /PluginTracked       tell the server which aircraft this controller is tracking
    ///   POST /PluginLog           a copy of this plugin's log, so it can be read on the server
    /// Every command is carried out on vatSys's own user-interface thread, and its result (or the error) is reported back.
    /// </summary>
    internal static class Bridge
    {
        public const string Version = "0.11-live-test";

        private static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
        private static Timer _poll;
        private static Timer _slow;
        private static int _pollBusy;
        private static int _slowBusy;
        private static bool _started;
        private static string _lastTracked = "";
        private static string _lastAsel = "";
        private static string _lastNotice = "";

        private static readonly object LogLock = new object();
        private static readonly List<string> RemoteLines = new List<string>();
        private static string _logFile = "";

        public static event Action<string> LogLine;

        /// <summary>SELCAL codes given by the FDD (callsign -> code), shown by the VNAAATS_Selcal label item.</summary>
        public static readonly ConcurrentDictionary<string, string> Selcal =
            new ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        // What the FDD last asked for, used when the server is told about a change (callsign -> ...)
        private static readonly ConcurrentDictionary<string, int[]> PendingTrack =
            new ConcurrentDictionary<string, int[]>(StringComparer.OrdinalIgnoreCase);          // level, mach from the Track command
        private static readonly ConcurrentDictionary<string, string> PendingFreq =
            new ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);         // frequency from a Transfer command
        private static Dictionary<string, TrackInfo> _trackSnap;

        /// <summary>When true the bridge collects no commands and sends nothing (the test window has a switch for it).</summary>
        public static volatile bool Paused;

        private static readonly Dictionary<string, string> Posted = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);   // what the server's record last got from us (level|selcal)
        private static readonly System.Text.RegularExpressions.Regex SelcalRx = new System.Text.RegularExpressions.Regex(@"\bSEL/(\w{4})\b");

        public static DateTime LastPollOk = DateTime.MinValue;
        public static int Handled;
        public static int Failed;

        public static string Me()
        {
            if (!string.IsNullOrEmpty(Config.Me))
            {
                return Config.Me;
            }
            return Network.IsConnected ? (Network.Callsign ?? "") : "";
        }

        public static string StatusText()
        {
            string me = Me();
            return (Paused ? "PAUSED - nothing is collected or sent   |   " : "") + "Server: " + Config.Server +
                   "   |   Config: " + (string.IsNullOrEmpty(Config.Problem) ? "ok" : Config.Problem) +
                   "   |   vatSys network: " + (Network.IsConnected ? "connected as " + Network.Callsign : "not connected") +
                   "   |   position polled: " + (me.Length == 0 ? "none" : me) +
                   "   |   last good poll: " + (LastPollOk == DateTime.MinValue ? "never" : LastPollOk.ToString("HH:mm:ss") + "Z") +
                   "   |   commands done: " + Handled + ", failed: " + Failed + "   |   " + Relevance.Summary() + "   |   tag data: " + (TagData.Updated == DateTime.MinValue ? "none yet" : TagData.Count + " flights, " + (int)(DateTime.UtcNow - TagData.Updated).TotalSeconds + " s old");
        }

        // ---- start ---------------------------------------------------------------------------------------

        public static void Start()
        {
            if (_started)
            {
                return;
            }
            _started = true;
            Config.Load();
            try
            {
                string dir = System.IO.Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location) ?? ".";
                _logFile = System.IO.Path.Combine(dir, "vnaaats-bridge.log");
            }
            catch { }
            Log("vNAAATS Bridge " + Version + " started. Server " + Config.Server + ", key " + (Config.Key.Length >= 8 ? "set" : "MISSING") +
                (Config.Problem.Length > 0 ? ". PROBLEM: " + Config.Problem : "."));

            MMI.SelectedTrackChanged += (s, e) => ReportSelected();
            _poll = new Timer(_ => PollOnce(), null, 2000, Timeout.Infinite);
            _slow = new Timer(_ => SlowTasks(), null, 5000, 10000);
            RxReport.Start();
            NatTracks.Start();
            FontSwap.Start();
        }

        // ---- logging -------------------------------------------------------------------------------------

        private static readonly HashSet<string> LoggedOnce = new HashSet<string>();

        /// <summary>Logs a line the first time only (for a problem that would otherwise repeat on every redraw).</summary>
        public static void LogOnce(string key, string text)
        {
            lock (LoggedOnce)
            {
                if (!LoggedOnce.Add(key))
                {
                    return;
                }
            }
            Log(text);
        }

        public static void Log(string text)
        {
            text = Clean(text);
            string line = DateTime.UtcNow.ToString("HH:mm:ss") + "Z  " + text;
            lock (LogLock)
            {
                if (RemoteLines.Count < 500)
                {
                    RemoteLines.Add("[VATSYS] " + text);
                }
                try
                {
                    if (_logFile.Length > 0)
                    {
                        File.AppendAllText(_logFile, DateTime.UtcNow.ToString("yyyy-MM-dd ") + line + Environment.NewLine);
                    }
                }
                catch { }
            }
            var h = LogLine;
            if (h != null)
            {
                try { h(line); } catch { }
            }
        }

        /// <summary>Removes the key from any text before it is shown, saved or sent.</summary>
        private static string Clean(string s)
        {
            s = s ?? "";
            if (Config.Key.Length >= 8)
            {
                s = s.Replace(Config.Key, "***").Replace(Uri.EscapeDataString(Config.Key), "***");
            }
            return s;
        }

        private static void Notice(string text)
        {
            if (text != _lastNotice)
            {
                _lastNotice = text;
                Log(text);
            }
        }

        // ---- http ----------------------------------------------------------------------------------------

        internal static string Url(string path, string extra)
        {
            return Config.Server + path + "?code=" + Uri.EscapeDataString(Config.Key) + extra;
        }

        internal static string Get(string url)
        {
            using (var resp = Http.GetAsync(url).GetAwaiter().GetResult())
            {
                string body = resp.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                if (!resp.IsSuccessStatusCode)
                {
                    throw new Exception("server said " + (int)resp.StatusCode + " " + Trim(body, 120));
                }
                return body;
            }
        }

        private static string Trim(string s, int n)
        {
            s = (s ?? "").Replace("\r", " ").Replace("\n", " ");
            return s.Length <= n ? s : s.Substring(0, n);
        }

        // ---- collecting and running commands ------------------------------------------------------------

        public static void PollNow()
        {
            ThreadPool.QueueUserWorkItem(_ => PollOnce(rearm: false));
        }

        private static void PollOnce(bool rearm = true)
        {
            if (Interlocked.Exchange(ref _pollBusy, 1) == 1)
            {
                return;
            }
            try
            {
                if (Paused)
                {
                    Notice("Paused: not collecting commands.");
                    return;
                }
                if (Config.Problem.Length > 0)
                {
                    Notice("Not polling: " + Config.Problem);
                    return;
                }
                string me = Me();
                if (me.Length == 0)
                {
                    Notice("Not polling: not connected to the vatSys network (or put me=YOURCALLSIGN in vnaaats-bridge.cfg).");
                    return;
                }
                string body = Get(Url("/PluginCommands", "&kind=vatsys&me=" + Uri.EscapeDataString(me)));
                LastPollOk = DateTime.UtcNow;
                _lastNotice = "";
                var arr = JArray.Parse(body);
                foreach (JToken t in arr)
                {
                    var c = t as JObject;
                    if (c == null)
                    {
                        continue;
                    }
                    RunCommand(c);
                }
                AutoCouple();
                SyncTracking();
                Parity.RetrackTick();
                Parity.ConflictsTick();
            }
            catch (Exception ex)
            {
                Notice("Poll failed: " + ex.Message);
            }
            finally
            {
                Interlocked.Exchange(ref _pollBusy, 0);
                if (rearm)
                {
                    try { _poll.Change(Config.PollSeconds * 1000, Timeout.Infinite); } catch { }
                }
            }
        }

        private static void RunCommand(JObject c)
        {
            int id = (int?)c["id"] ?? 0;
            string type = ((string)c["type"] ?? "").ToLowerInvariant();
            string callsign = ((string)c["callsign"] ?? "").ToUpperInvariant();
            JObject args = c["args"] as JObject ?? new JObject();
            if (type == "cancel")
            {
                Log("Command " + id + " cancelled on the FDD");
                return;
            }

            Log("Command " + id + ": " + type + " " + callsign);
            Result r;
            try
            {
                var done = new TaskCompletionSource<Result>();
                MMI.InvokeOnGUI(() =>
                {
                    try { done.TrySetResult(Execute(type, callsign, args)); }
                    catch (Exception ex) { done.TrySetResult(Result.Fail(ex.GetType().Name + ": " + ex.Message)); }
                });
                r = done.Task.Wait(15000) ? done.Task.Result : Result.Fail("vatSys did not answer within 15 seconds");
            }
            catch (Exception ex)
            {
                r = Result.Fail(ex.GetType().Name + ": " + ex.Message);
            }

            if (r.Ok) { Interlocked.Increment(ref Handled); } else { Interlocked.Increment(ref Failed); }
            Log("Command " + id + " " + (r.Ok ? "OK" : "FAILED") + ": " + r.Message);
            try
            {
                Get(Url("/PluginCommandDone", "&id=" + id + "&ok=" + (r.Ok ? "1" : "0") + "&msg=" + Uri.EscapeDataString(Trim(r.Message, type == "planget" ? 6000 : 200))));
            }
            catch (Exception ex)
            {
                Log("Could not report command " + id + ": " + ex.Message);
            }
        }

        // ---- the commands (always on vatSys's user-interface thread) ----------------------------------

        internal static bool HandoffToMe(FDR fdr)
        {
            var hc = fdr.HandoffController;
            return hc != null && string.Equals(hc.Callsign, Network.Callsign, StringComparison.OrdinalIgnoreCase);
        }

        private static Sector FindSectorByCallsign(string callsign)
        {
            foreach (object o in (System.Collections.IEnumerable)Sectors)
            {
                var s = o as Sector;
                if (s == null)
                {
                    var pv = o.GetType().GetProperty("Value");
                    if (pv != null)
                    {
                        s = pv.GetValue(o, null) as Sector;
                    }
                }
                if (s != null && string.Equals(s.Callsign, callsign, StringComparison.OrdinalIgnoreCase))
                {
                    return s;
                }
            }
            return null;
        }

        private static void Step(FDR fdr, StringBuilder sb, string name, Action act)
        {
            string before = fdr.State.ToString();
            try
            {
                act();
                sb.Append(name + " (" + before + " -> " + fdr.State + (fdr.IsTrackedByMe ? ", now mine" : "") + "); ");
            }
            catch (Exception ex)
            {
                sb.Append(name + " failed: " + ex.GetType().Name + " " + Trim(ex.Message, 60) + "; ");
            }
        }

        /// <summary>
        /// Takes an aircraft without the vatSys steps the NAT does not use (activation, departure, estimates).
        /// Tries, in order, and stops at the first that makes the aircraft yours:
        ///   1. the ordinary accept,
        ///   2. accept naming your own controlled sector directly,
        ///   3. inhibit the flight (vatSys lets anyone accept an inhibited flight), then accept,
        ///   4. only if takeactivate=1 in the cfg: activate it (EST) then accept.
        /// Every step and the state before and after it is written to the result, so the log shows which one works.
        /// </summary>
        internal static bool TakeAircraftForRetrack(FDR fdr, out string how) { return TakeAircraft(fdr, out how); }

        private static bool TakeAircraft(FDR fdr, out string how)
        {
            var sb = new StringBuilder("started in state " + fdr.State + ": ");
            Sector mySector = MMI.SectorsControlled != null ? MMI.SectorsControlled.FirstOrDefault() : null;

            Step(fdr, sb, "accept", () => MMI.AcceptJurisdiction(fdr));
            if (!fdr.IsTrackedByMe && mySector != null)
            {
                Step(fdr, sb, "accept as sector " + mySector.Name, () => FDP2.AcceptJurisdiction(fdr, mySector));
            }
            if (!fdr.IsTrackedByMe)
            {
                Step(fdr, sb, "inhibit", () => FDP2.Inhibit(fdr));
                Step(fdr, sb, "accept after inhibit", () => MMI.AcceptJurisdiction(fdr));
                if (!fdr.IsTrackedByMe)
                {
                    Step(fdr, sb, "un-inhibit (put back)", () => FDP2.UnInhibit(fdr));
                }
            }
            if (!fdr.IsTrackedByMe && Config.Activate)
            {
                Step(fdr, sb, "activate (EST, local only)", () => FDP2.EstFDR(fdr, false));
                Step(fdr, sb, "accept after activate", () => MMI.AcceptJurisdiction(fdr));
            }
            if (!fdr.IsTrackedByMe && mySector == null)
            {
                sb.Append("you control no sector (choose your position in vatSys Settings > Position); ");
            }
            how = sb.ToString().TrimEnd(' ', ';');
            return fdr.IsTrackedByMe;
        }

        private static string Code(JObject args)
        {
            string text = (string)args["text"] ?? "";
            int i = text.IndexOf(' ');
            return i < 0 ? "" : text.Substring(i + 1).Trim().ToUpperInvariant();
        }

        private static Result Execute(string type, string callsign, JObject args)
        {
            if (type == "contactme" && !string.IsNullOrEmpty((string)args["chat"]))
            {
                return PilotChat.Send(callsign, (string)args["chat"]);       // the server supplied the message (your name and frequency): no menu to click
            }
            if (type == "natmsg" || type == "chatmsg")      // Auto RCL / RCL REQ message, and replies typed on the FDD strip: a private message to the pilot
            {
                string said = (string)args["chat"];
                if (string.IsNullOrEmpty(said))
                {
                    string t = (string)args["text"] ?? "";              // EuroScope types ".msg CALLSIGN text": vatSys sends just the text
                    string head = ".msg " + callsign + " ";
                    said = t.StartsWith(head, StringComparison.OrdinalIgnoreCase) ? t.Substring(head.Length) : t;
                }
                if (string.Equals((string)args["via"], "radio", StringComparison.OrdinalIgnoreCase)) { return PilotChat.SendOnFrequency(callsign, said); }
                return PilotChat.Send(callsign, said);       // no flight plan needed: the pilot only has to be online
            }

            FDR fdr = GetFDRs.ToList().FirstOrDefault(f => string.Equals(f.Callsign, callsign, StringComparison.OrdinalIgnoreCase));
            if (fdr == null)
            {
                return Result.Fail("vatSys has no flight plan for " + callsign);
            }
            Track track = MMI.FindTrack(fdr);

            switch (type)
            {
                case "highlight":
                    if (track == null) { return Result.Fail(callsign + " has no track on the vatSys display"); }
                    MMI.SelectedTrack = track;
                    Highlight.Start(callsign);
                    return Result.Good("Selected " + callsign + " (symbol flashes white/yellow for " + Highlight.Seconds + " s)");

                case "track":
                case "takeover":
                    {
                        bool mine = fdr.IsTrackedByMe;
                        bool offered = HandoffToMe(fdr);
                        string took = "";
                        if (!mine)
                        {
                            if (fdr.IsTracked && !offered)
                            {
                                string by = fdr.ControllingSector != null ? fdr.ControllingSector.Name : "someone else";
                                return Result.Fail(callsign + " is already tracked by " + by);
                            }
                            string how;
                            if (!TakeAircraft(fdr, out how))
                            {
                                return Result.Fail("vatSys would not let you take " + callsign + " (state " + fdr.State + "). Tried: " + how);
                            }
                            took = how;
                        }
                        string extra = "";
                        int level = (int?)args["level"] ?? 0;
                        if (type == "track")
                        {
                            PendingTrack[callsign] = new[] { level, (int?)args["mach"] ?? 0 };
                        }
                        if (type == "track" && level > 0)
                        {
                            SetCFL(fdr, -1, level * 100, false, false);
                            extra += ", cleared level FL" + level;
                        }
                        string sel = (string)args["selcal"] ?? "";
                        if (type == "track" && sel.Length == 4)
                        {
                            Selcal[callsign] = sel;
                            extra += ", SELCAL " + sel + " noted";
                        }
                        return Result.Good((offered ? "Accepted the handoff" : mine ? "Already tracking" : "Asked vatSys to track") + " " + callsign + extra +
                                           " (tracked by me now: " + fdr.IsTrackedByMe + "; " + took + "). The FDD is updated within a few seconds.");
                    }

                case "untrack":
                    if (!fdr.IsTrackedByMe) { return Result.Fail(callsign + " is not tracked by you"); }
                    // MMI.HandoffToNone tells the network to stop tracking first (what vatSys's own Release does);
                    // the bare FDP2.HandoffToNone only changed vatSys's local copy, so the flight stayed tracked by me.
                    MMI.HandoffToNone(fdr);
                    return Result.Good("Released " + callsign + " (tracked by me now: " + fdr.IsTrackedByMe + ")");

                case "transfer":
                    {
                        if (!fdr.IsTrackedByMe) { return Result.Fail("Track " + callsign + " first - you can only transfer your own aircraft"); }
                        string target = ((string)args["target"] ?? "").ToUpperInvariant();
                        Sector to = FindSectorByCallsign(target);
                        if (to == null)
                        {
                            MMI.OpenHandoffMenu(fdr);
                            return Result.Fail("No sector with callsign " + target + " in this vatSys profile; the handoff menu was opened instead");
                        }
                        PendingFreq[callsign] = (string)args["freq"] ?? "";
                        MMI.HandoffJurisdiction(fdr, to);
                        return Result.Good("Handoff of " + callsign + " to " + target + " (" + to.Name + ") started");
                    }

                case "selcal":
                    {
                        string code = Code(args);
                        if (code.Length != 4 && Selcal.TryGetValue(callsign, out code) == false) { code = ""; }
                        if (code.Length != 4)
                        {
                            var m = SelcalRx.Match(fdr.Remarks ?? "");
                            code = m.Success ? m.Groups[1].Value.ToUpperInvariant() : "";
                        }
                        if (code.Length == 4) { Selcal[callsign] = code; }
                        string why = SelcalSend.Window ? "set to open the window only" : SelcalSend.Send(code);
                        if (why.Length == 0)
                        {
                            return Result.Good("SELCAL " + SelcalSend.Dashed(code) + " sent for " + callsign + " (tones on your frequency, then the written message)");
                        }
                        MMI.OpenSELCALWindow(fdr);
                        return Result.Good("SELCAL window opened for " + callsign + (code.Length == 4 ? " (code " + code + ")" : "") + " - press its send button (" + why + ")");
                    }

                case "planget":
                    return PlanEdit.Get(fdr);

                case "planset":
                    return PlanEdit.Set(fdr, args["plan"] as JObject);

                case "routeset":
                    return PlanEdit.SetRoute(fdr, (string)args["text"] ?? "");

                case "contactme":
                    if (track == null) { return Result.Fail(callsign + " has no track on the vatSys display"); }
                    MMI.SelectedTrack = track;
                    MMI.OpenContactMeMenu(track);
                    return Result.Good("Contact Me menu opened for " + callsign + " - choose the frequency");

                default:
                    return Result.Fail("'" + type + "' is not supported by the vatSys test bridge yet");
            }
        }

        // ---- telling the server about tracking (like the EuroScope plugin) -----------------------------------

        private sealed class TrackInfo
        {
            public string Callsign = "";
            public bool Mine;
            public string By = "";          // callsign of whoever tracks it ("" = nobody)
            public string HandoffTo = "";   // controller I have offered it to
            public int Level;               // cleared level in hundreds of feet (0 = none)
            public string Selcal = "";      // SEL/xxxx from the flight plan remarks
            public string Key { get { return (Mine ? "1" : "0") + "|" + By + "|" + HandoffTo; } }
        }

        private static TrackInfo ToInfo(FDR f)
        {
            var i = new TrackInfo { Callsign = f.Callsign ?? "", Mine = f.IsTrackedByMe };
            if (i.Mine)
            {
                i.By = Network.Callsign ?? "";
                var hc = f.HandoffController;
                i.HandoffTo = hc != null ? (hc.Callsign ?? "") : "";
            }
            else if (f.IsTracked && f.ControllingSector != null)
            {
                i.By = f.ControllingSector.Callsign ?? "";
            }
            i.Level = f.CFLUpper > 0 ? f.CFLUpper / 100 : 0;
            var m = SelcalRx.Match(f.Remarks ?? "");
            i.Selcal = m.Success ? m.Groups[1].Value.ToUpperInvariant() : "";
            return i;
        }

        private static List<TrackInfo> Snapshot()
        {
            List<TrackInfo> list = null;
            var done = new ManualResetEvent(false);
            MMI.InvokeOnGUI(() =>
            {
                try { list = GetFDRs.ToList().Select(ToInfo).ToList(); }
                catch { }
                finally { done.Set(); }
            });
            return done.WaitOne(5000) ? list : null;
        }

        /// <summary>
        /// Compares who tracks each aircraft with last time and tells the server about changes that involve me:
        /// I took it (flight record + /TrackChange), I released it, or I offered it to another controller (/TrackChange with handoffTo).
        /// This is what makes the FDD show the aircraft as tracked by you, whether the change came from the FDD or was done in vatSys.
        /// </summary>
        private static void SyncTracking()
        {
            var now = Snapshot();
            if (now == null)
            {
                return;
            }
            var first = _trackSnap == null;
            var prev = _trackSnap ?? new Dictionary<string, TrackInfo>(StringComparer.OrdinalIgnoreCase);
            var next = new Dictionary<string, TrackInfo>(StringComparer.OrdinalIgnoreCase);
            foreach (TrackInfo i in now)
            {
                if (i.Callsign.Length == 0)
                {
                    continue;
                }
                next[i.Callsign] = i;
                TrackInfo was;
                bool known = prev.TryGetValue(i.Callsign, out was);
                bool wasMine = known && was.Mine;
                bool changed = !known ? i.Mine : (was.Key != i.Key);
                try
                {
                    if (changed && (i.Mine || wasMine))
                    {
                        ReportTracking(i, wasMine);
                    }
                    else if (i.Mine && known && wasMine)
                    {
                        // still mine: send a level or SELCAL change made in vatSys (by hand, or by an FDD command)
                        string have;
                        if (!Posted.TryGetValue(i.Callsign, out have) || have != PostKey(i))
                        {
                            PostFlightRecord(i, Me());
                        }
                    }
                    if (!i.Mine)
                    {
                        Posted.Remove(i.Callsign);
                    }
                }
                catch (Exception ex)
                {
                    Log("Could not tell the server about " + i.Callsign + ": " + ex.Message);
                }
            }
            _trackSnap = next;
        }

        /// <summary>A field of the server's flight record as text for a query string (booleans as true/false).</summary>
        private static string Low(JObject rec, string key)
        {
            JToken t = rec[key];
            if (t == null || t.Type == JTokenType.Null)
            {
                return "";
            }
            return t.Type == JTokenType.Boolean ? ((bool)t ? "true" : "false") : t.ToString();
        }

        private static string PostKey(TrackInfo i)
        {
            string sel;
            if (!Selcal.TryGetValue(i.Callsign, out sel) || sel.Length != 4)
            {
                sel = i.Selcal;
            }
            return i.Level + "|" + sel;
        }

        private static readonly Dictionary<string, DateTime> CoupleTried = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Joins each flight plan that has no live track to the live VATSIM track with the same callsign, so nobody has to
        /// couple by hand (vatSys's own automatic coupling needs the aircraft within 7 NM of its filed route). Local to this
        /// vatSys only. Each attempt is tried at most once a minute and logged.
        /// </summary>
        private static void AutoCouple()
        {
            if (!Config.AutoCouple || Paused)
            {
                return;
            }
            string result = null;
            var done = new ManualResetEvent(false);
            MMI.InvokeOnGUI(() =>
            {
                try
                {
                    var sb = new StringBuilder();
                    var tracks = RDP.RadarTracks.ToList();
                    foreach (FDR f in GetFDRs.ToList())
                    {
                        if (f.CoupledTrack != null || string.IsNullOrEmpty(f.Callsign))
                        {
                            continue;
                        }
                        DateTime last;
                        if (CoupleTried.TryGetValue(f.Callsign, out last) && (DateTime.UtcNow - last).TotalSeconds < 60)
                        {
                            continue;
                        }
                        RadarTrack rt = tracks.FirstOrDefault(t => t.CoupledFDR == null &&
                            t.ActualAircraft != null && string.Equals(t.ActualAircraft.Callsign, f.Callsign, StringComparison.OrdinalIgnoreCase));
                        if (rt == null)
                        {
                            continue;
                        }
                        CoupleTried[f.Callsign] = DateTime.UtcNow;
                        RDP.Couple(f, rt);
                        sb.Append(f.Callsign + (f.CoupledTrack != null ? " coupled to its live track" : " coupling asked but vatSys still shows it uncoupled") + "; ");
                    }
                    result = sb.ToString();
                }
                catch (Exception ex)
                {
                    result = "failed: " + ex.GetType().Name + " " + Trim(ex.Message, 80);
                }
                finally
                {
                    done.Set();
                }
            });
            if (done.WaitOne(5000) && !string.IsNullOrEmpty(result))
            {
                Log("Auto-couple: " + result.TrimEnd(' ', ';'));
            }
        }

        private static string Q(string v)
        {
            return Uri.EscapeDataString(v ?? "");
        }

        private static void ReportTracking(TrackInfo i, bool wasMine)
        {
            string me = Me();
            if (i.Mine && !wasMine)
            {
                PostFlightRecord(i, me);
            }
            string freq;
            PendingFreq.TryGetValue(i.Callsign, out freq);
            string url = Url("/TrackChange",
                "&callsign=" + Q(i.Callsign) +
                "&trackedBy=" + Q(i.Mine ? me : i.By) +
                "&trackedById=" + Q(i.Mine ? me : "") +
                "&mine=" + (i.Mine ? "1" : "0") +
                "&handoffTo=" + Q(i.HandoffTo) +
                "&freq=" + Q(i.HandoffTo.Length > 0 ? freq : "") +
                "&by=" + Q(me));
            Get(url);
            Log("Told the server: " + i.Callsign + (i.Mine ? (i.HandoffTo.Length > 0 ? " tracked by " + me + ", handoff offered to " + i.HandoffTo : " tracked by " + me)
                                                           : wasMine ? " released by " + me + (i.By.Length > 0 ? " (now " + i.By + ")" : "") : ""));
            if (!i.Mine || i.HandoffTo.Length == 0)
            {
                string dump;
                PendingFreq.TryRemove(i.Callsign, out dump);
            }
        }

        /// <summary>
        /// Updates the server's flight record for an aircraft I have just taken: cleared level, Mach, SELCAL and who tracks it.
        /// The record is first read back from the server and every other field is sent unchanged, so the route and times the
        /// FDD already has are kept. If the server has no record for the aircraft nothing is sent.
        /// </summary>
        private static void PostFlightRecord(TrackInfo i, string me)
        {
            string body = Get(Url("/GetSingleFlightData", "&callsign=" + Q(i.Callsign)));
            var arr = JArray.Parse(body);
            var rec = arr.Count > 0 ? arr[0] as JObject : null;
            if (rec == null)
            {
                Posted[i.Callsign] = PostKey(i);
                Log("The server has no flight record for " + i.Callsign + " yet; only the tracking change was sent");
                return;
            }
            int[] cmd;
            PendingTrack.TryGetValue(i.Callsign, out cmd);
            int level = cmd != null && cmd[0] > 0 ? cmd[0] : (i.Level > 0 ? i.Level : (int?)rec["assignedLevel"] ?? 0);
            int mach = cmd != null && cmd[1] > 0 ? cmd[1] : (int?)rec["assignedMach"] ?? 0;
            string sel;
            if (!Selcal.TryGetValue(i.Callsign, out sel) || sel.Length != 4)
            {
                sel = i.Selcal.Length == 4 ? i.Selcal : ((string)rec["selcal"] ?? "");
            }
            string url = Url("/UpdateFlightData",
                "&callsign=" + Q(i.Callsign) + "&type=" + Q(Low(rec, "type")) +
                "&level=" + level + "&mach=" + mach +
                "&track=" + Q(Low(rec, "track")) + "&route=" + Q(Low(rec, "route")) + "&routeEtas=" + Q(Low(rec, "routeEtas")) +
                "&departure=" + Q(Low(rec, "departure")) + "&arrival=" + Q(Low(rec, "arrival")) +
                "&direction=" + Q(Low(rec, "direction")) + "&etd=" + Q(Low(rec, "etd")) + "&selcal=" + Q(sel) +
                "&datalinkConnected=" + Q(Low(rec, "datalinkConnected")) + "&isEquipped=" + Q(Low(rec, "isEquipped")) +
                "&state=" + Q(Low(rec, "state")) + "&relevant=true&targetMode=" + Q(Low(rec, "targetMode")) +
                "&trackedBy=" + Q(me) + "&trackedById=" + Q(me) + "&by=" + Q(me));
            Get(url);
            int[] gone;
            PendingTrack.TryRemove(i.Callsign, out gone);
            Posted[i.Callsign] = PostKey(i);
            Log("Updated the server's flight record for " + i.Callsign + ": level " + (level > 0 ? "FL" + level : "none") +
                ", Mach " + (mach > 0 ? "." + mach : "none") + (sel.Length > 0 ? ", SELCAL " + sel : ""));
        }

        // ---- reports to the server ------------------------------------------------------------------------

        private static void ReportSelected()
        {
            try
            {
                if (Paused || Config.Problem.Length > 0 || Me().Length == 0)
                {
                    return;
                }
                Track t = MMI.SelectedTrack;
                string cs = "";
                if (t != null)
                {
                    FDR fdr = t.GetFDR(false);
                    var pilot = t.GetPilot();
                    cs = fdr != null ? fdr.Callsign : (pilot != null ? pilot.Callsign : "");
                }
                cs = cs ?? "";
                if (cs == _lastAsel)
                {
                    return;
                }
                _lastAsel = cs;
                string url = Url("/PluginAsel", "&me=" + Uri.EscapeDataString(Me()) + "&callsign=" + Uri.EscapeDataString(cs));
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    try { Get(url); } catch (Exception ex) { Notice("Could not report the selected aircraft: " + ex.Message); }
                });
            }
            catch (Exception ex)
            {
                Notice("Selected-aircraft report failed: " + ex.Message);
            }
        }

        private static void SlowTasks()
        {
            if (Interlocked.Exchange(ref _slowBusy, 1) == 1)
            {
                return;
            }
            try
            {
                if (!Paused && Config.Problem.Length == 0 && Me().Length > 0 && Parity.TrackedReportAllowed)
                {
                    // which aircraft this controller is tracking (read on vatSys's own thread)
                    string list = "";
                    var done = new ManualResetEvent(false);
                    MMI.InvokeOnGUI(() =>
                    {
                        try { list = string.Join(",", GetFDRs.ToList().Where(f => f.IsTrackedByMe).Select(f => f.Callsign)); }
                        catch { }
                        finally { done.Set(); }
                    });
                    if (done.WaitOne(5000))
                    {
                        _lastTracked = list;
                        Get(Url("/PluginTracked", "&me=" + Uri.EscapeDataString(Me()) + "&list=" + Uri.EscapeDataString(list)));
                    }
                }
            }
            catch (Exception ex)
            {
                Notice("Tracked-list report failed: " + ex.Message);
            }

            try
            {
                // the flight data the EuroScope-style tags show (levels, Mach, CPDLC requests, notes, clearance state)
                if (!Paused && Config.Problem.Length == 0 && Config.EuroScopeTags)
                {
                    TagData.Refresh(Get(Url("/GetAllFlightData", "&sort=0")));
                    if (Me().Length > 0) { Parity.NotesTick(); }
                }
            }
            catch (Exception ex)
            {
                LogOnce("tagdata-" + Trim(ex.Message, 40), "Could not read the flight data for the tags (tags show what they can): " + ex.Message);
            }

            try
            {
                SendLog();
            }
            catch { }
            finally
            {
                Interlocked.Exchange(ref _slowBusy, 0);
            }
        }

        private static void SendLog()
        {
            if (Paused || !Config.RemoteLog || Config.Problem.Length > 0)
            {
                return;
            }
            List<string> lines;
            lock (LogLock)
            {
                if (RemoteLines.Count == 0)
                {
                    return;
                }
                lines = RemoteLines.Take(150).ToList();
                RemoteLines.RemoveRange(0, lines.Count);
            }
            string body = new JObject { ["lines"] = new JArray(lines) }.ToString(Newtonsoft.Json.Formatting.None);
            string url = Url("/PluginLog", "&me=" + Uri.EscapeDataString(Me()) + "&v=" + Uri.EscapeDataString(Version));
            using (var content = new StringContent(body, Encoding.UTF8, "application/json"))
            using (var resp = Http.PostAsync(url, content).GetAwaiter().GetResult())
            {
                // a failed send drops these lines from the server copy; the file next to the plugin still has them
            }
        }
    }
}
