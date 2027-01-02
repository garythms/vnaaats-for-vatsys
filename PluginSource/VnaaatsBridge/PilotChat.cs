using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using vatsys;

namespace VnaaatsBridge
{
    /// <summary>
    /// Pilot chat between vatSys and the FDD.
    ///   Sending: vatSys's chat window sends with Network.SendTextMessage, which is not public. It is reached by reflection,
    ///            so the FDD's Auto RCL, Contact Me and reply buttons send without typing into any window. If a vatSys update
    ///            renames it, Send fails with a clear message and nothing else is affected.
    ///   Receiving: vatSys raises Network.PrivateMessagesChanged (public) for every private message and Network.NewRadioMessage for
    ///            frequency text. Those from online pilots are handed to the server (/PluginChatIn) for the strip's history.
    /// chat=off in vnaaats-bridge.cfg turns both off.
    /// </summary>
    internal static class PilotChat
    {
        public static bool Enabled = true;
        private static FieldInfo _instanceField;
        private static MethodInfo _sendText;
        private static string _problem = "";
        private static bool _started;

        public static string Problem { get { return _problem; } }

        public static void Start()
        {
            if (!Enabled || _started)
            {
                return;
            }
            _started = true;
            try
            {
                _instanceField = typeof(Network).GetField("Instance", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
                _sendText = typeof(Network).GetMethod("SendTextMessage", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public,
                    null, new[] { typeof(string), typeof(string) }, null);
                if (_instanceField == null || _sendText == null)
                {
                    _problem = "this vatSys build has no SendTextMessage (" + (_instanceField == null ? "no Network.Instance" : "no method") + "): the FDD cannot send chat from here";
                    Bridge.Log("Pilot chat: " + _problem);
                }
            }
            catch (Exception ex)
            {
                _problem = "could not look up vatSys's chat sender: " + ex.GetType().Name + " " + ex.Message;
                Bridge.Log("Pilot chat: " + _problem);
            }

            try
            {
                Network.PrivateMessagesChanged += OnPrivate;
                Network.NewRadioMessage += OnRadio;
            }
            catch (Exception ex)
            {
                Bridge.Log("Pilot chat: could not listen for pilot messages: " + ex.GetType().Name + " " + ex.Message);
            }
        }

        /// <summary>Send a private message to a pilot, exactly as vatSys's own chat window does. Call on vatSys's thread.</summary>
        public static Result Send(string callsign, string text)
        {
            if (!Enabled) { return Result.Fail("chat=off in vnaaats-bridge.cfg"); }
            Start();
            if (_problem.Length > 0) { return Result.Fail(_problem); }
            text = (text ?? "").Trim();
            if (text.Length == 0) { return Result.Fail("there is no message text"); }
            try
            {
                if (!Network.IsConnected) { return Result.Fail("vatSys is not connected to VATSIM"); }
                if (!IsPilotOnline(callsign)) { return Result.Fail(callsign + " is not online (or outside vatSys's range)"); }
                object net = _instanceField.GetValue(null);
                if (net == null) { return Result.Fail("vatSys's network object is not ready"); }
                _sendText.Invoke(net, new object[] { callsign, text });
                return Result.Good("Message sent to " + callsign + " (" + text.Length + " characters)");
            }
            catch (TargetInvocationException ex)
            {
                var inner = ex.InnerException ?? ex;
                return Result.Fail("vatSys refused the message: " + inner.GetType().Name + " " + inner.Message);
            }
            catch (Exception ex)
            {
                return Result.Fail(ex.GetType().Name + ": " + ex.Message);
            }
        }

        /// <summary>Text on the controller's transmitting frequencies (vatSys's public SendRadioMessage), addressed to the pilot by callsign.</summary>
        public static Result SendOnFrequency(string callsign, string text)
        {
            if (!Enabled) { return Result.Fail("chat=off in vnaaats-bridge.cfg"); }
            text = (text ?? "").Trim();
            if (text.Length == 0) { return Result.Fail("there is no message text"); }
            try
            {
                if (!Network.IsConnected) { return Result.Fail("vatSys is not connected to VATSIM"); }
                bool toAll = string.Equals(callsign, "FREQ", StringComparison.OrdinalIgnoreCase);     // the FDD's Freq button: to everyone on the frequency
                string line = toAll ? text : callsign + ", " + text;
                Network.SendRadioMessage(line);
                return Result.Good("Sent on frequency (your transmitting frequencies in vatSys): " + line);
            }
            catch (Exception ex)
            {
                return Result.Fail(ex.GetType().Name + ": " + ex.Message);
            }
        }

        private static bool IsPilotOnline(string callsign)
        {
            try
            {
                return Network.GetOnlinePilots.Any(p => p != null && string.Equals(p.Callsign, callsign, StringComparison.OrdinalIgnoreCase));
            }
            catch { return true; }   // cannot tell: let vatSys try
        }

        private static void OnPrivate(object sender, Network.GenericMessageEventArgs e)
        {
            try
            {
                GenericMessage m = e == null ? null : e.Message;
                if (m == null || m.Sent || m.History) { return; }
                Forward(m.Address, m.Message, "PM");
            }
            catch (Exception ex) { Bridge.LogOnce("chat-pm", "Pilot chat: could not read a private message: " + ex.Message); }
        }

        private static void OnRadio(object sender, RadioMessageEventArgs e)
        {
            try
            {
                RadioMessage m = e == null ? null : e.Changed;
                if (m == null || m.Sent || m.History) { return; }
                Forward(m.Address, m.Message, "RADIO");
            }
            catch (Exception ex) { Bridge.LogOnce("chat-radio", "Pilot chat: could not read frequency text: " + ex.Message); }
        }

        /// <summary>Only text from a pilot who is online goes to the server: controller-to-controller chat stays in vatSys.</summary>
        private static void Forward(string from, string text, string kind)
        {
            if (!Enabled || Bridge.Paused || string.IsNullOrWhiteSpace(from) || string.IsNullOrWhiteSpace(text)) { return; }
            from = from.Trim().ToUpperInvariant();
            if (!IsPilotOnline(from)) { return; }
            string me = Bridge.Me();
            long ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            ThreadPool.QueueUserWorkItem(_ =>
            {
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    try
                    {
                        Bridge.Get(Bridge.Url("/PluginChatIn", "&me=" + Uri.EscapeDataString(me) + "&from=" + Uri.EscapeDataString(from)
                            + "&kind=" + kind + "&ts=" + ts + "&text=" + Uri.EscapeDataString(text.Length > 400 ? text.Substring(0, 400) : text)));
                        return;
                    }
                    catch (Exception ex)
                    {
                        if (attempt == 1) { Bridge.LogOnce("chat-fwd", "Pilot chat: could not pass a message from " + from + " to the server: " + ex.Message); }
                        else { Thread.Sleep(1500); }
                    }
                }
            });
        }
    }
}
