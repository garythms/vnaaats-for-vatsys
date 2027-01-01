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
        public const string Version = "0.1-vatsys-test";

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
            return "Config: " + (string.IsNullOrEmpty(Config.Problem) ? "ok" : Config.Problem) +
                   "   |   vatSys network: " + (Network.IsConnected ? "connected as " + Network.Callsign : "not connected") +
                   "   |   position polled: " + (me.Length == 0 ? "none" : me) +
                   "   |   last good poll: " + (LastPollOk == DateTime.MinValue ? "never" : LastPollOk.ToString("HH:mm:ss") + "Z") +
                   "   |   commands done: " + Handled + ", failed: " + Failed;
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
        }

        // ---- logging -------------------------------------------------------------------------------------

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

        private static string Url(string path, string extra)
        {
            return Config.Server + path + "?code=" + Uri.EscapeDataString(Config.Key) + extra;
        }

        private static string Get(string url)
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
                string body = Get(Url("/PluginCommands", "&me=" + Uri.EscapeDataString(me)));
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
                Get(Url("/PluginCommandDone", "&id=" + id + "&ok=" + (r.Ok ? "1" : "0") + "&msg=" + Uri.EscapeDataString(Trim(r.Message, 200))));
            }
            catch (Exception ex)
            {
                Log("Could not report command " + id + ": " + ex.Message);
            }
        }

        // ---- the commands (always on vatSys's user-interface thread) ----------------------------------

        private static bool HandoffToMe(FDR fdr)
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

        private static string Code(JObject args)
        {
            string text = (string)args["text"] ?? "";
            int i = text.IndexOf(' ');
            return i < 0 ? "" : text.Substring(i + 1).Trim().ToUpperInvariant();
        }

        private static Result Execute(string type, string callsign, JObject args)
        {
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
                    return Result.Good("Selected " + callsign);

                case "track":
                case "takeover":
                    {
                        bool mine = fdr.IsTrackedByMe;
                        bool offered = HandoffToMe(fdr);
                        if (!mine)
                        {
                            if (fdr.IsTracked && !offered)
                            {
                                string by = fdr.ControllingSector != null ? fdr.ControllingSector.Name : "someone else";
                                return Result.Fail(callsign + " is already tracked by " + by);
                            }
                            MMI.AcceptJurisdiction(fdr);
                        }
                        string extra = "";
                        int level = (int?)args["level"] ?? 0;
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
                                           " (tracked by me now: " + fdr.IsTrackedByMe + ")");
                    }

                case "untrack":
                    if (!fdr.IsTrackedByMe) { return Result.Fail(callsign + " is not tracked by you"); }
                    HandoffToNone(fdr);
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
                        MMI.HandoffJurisdiction(fdr, to);
                        return Result.Good("Handoff of " + callsign + " to " + target + " (" + to.Name + ") started");
                    }

                case "selcal":
                    {
                        string code = Code(args);
                        if (code.Length == 4) { Selcal[callsign] = code; }
                        MMI.OpenSELCALWindow(fdr);
                        return Result.Good("SELCAL window opened for " + callsign + (code.Length == 4 ? " (code " + code + " noted)" : "") + " - press its send button");
                    }

                case "contactme":
                    if (track == null) { return Result.Fail(callsign + " has no track on the vatSys display"); }
                    MMI.SelectedTrack = track;
                    MMI.OpenContactMeMenu(track);
                    return Result.Good("Contact Me menu opened for " + callsign + " - choose the frequency");

                default:
                    return Result.Fail("'" + type + "' is not supported by the vatSys test bridge yet");
            }
        }

        // ---- reports to the server ------------------------------------------------------------------------

        private static void ReportSelected()
        {
            try
            {
                if (Config.Problem.Length > 0 || Me().Length == 0)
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
                if (Config.Problem.Length == 0 && Me().Length > 0)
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
            if (!Config.RemoteLog || Config.Problem.Length > 0)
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
