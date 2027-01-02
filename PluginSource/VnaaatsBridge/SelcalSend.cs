using System;
using System.Reflection;
using System.Threading;
using vatsys;

namespace VnaaatsBridge
{
    /// <summary>
    /// Sends a SELCAL the way vatSys's own SELCAL window does, without the window: the two tone pairs go out on the frequency set to transmit
    /// (vatSys's voice), and when the tones have finished vatSys sends the written "SELCAL AB-CD" to the pilot.
    /// </summary>
    internal static class SelcalSend
    {
        public static bool Window;           // selcal=window in the config: only open vatSys's window (the old way)
        private static FieldInfo _instance;
        private static MethodInfo _send;
        private static string _problem;

        private static void Find()
        {
            if (_send != null || _problem != null) { return; }
            try
            {
                const BindingFlags all = BindingFlags.Static | BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
                _instance = typeof(Network).GetField("Instance", all);
                _send = typeof(Network).GetMethod("SendSELCAL", all, null, new[] { typeof(string) }, null);
                if (_instance == null || _send == null) { _problem = "this vatSys build cannot send the written SELCAL by itself"; }
            }
            catch (Exception ex) { _problem = ex.Message; }
        }

        /// <summary>The code as vatSys's network message wants it: AB-CD.</summary>
        internal static string Dashed(string code) { return code.Substring(0, 2) + "-" + code.Substring(2, 2); }

        /// <summary>Starts the tones and arranges the written message. Returns "" when it is under way, or why it could not be done.</summary>
        public static string Send(string code)
        {
            if (code == null || code.Length != 4) { return "no four-character SELCAL code"; }
            Find();
            if (_problem != null) { return _problem; }
            if (!Audio.IsAFVConnected) { return "vatSys voice (AFV) is not connected, so there are no tones to send"; }
            if (Audio.Transmitting) { return "you are transmitting"; }
            if (Audio.SelcalTransmitting) { return "a SELCAL is already being sent"; }
            Audio.TransmitSELCAL(code);
            if (!Audio.SelcalTransmitting && !Audio.Transmitting) { return "vatSys would not send the tones (no frequency set to transmit, or the code was refused)"; }
            string dashed = Dashed(code);
            DateTime start = DateTime.UtcNow;
            bool seen = false;
            Timer t = null;
            t = new Timer(_ =>
            {
                try
                {
                    bool on = Audio.Transmitting || Audio.SelcalTransmitting;
                    seen = seen || on;
                    bool late = (DateTime.UtcNow - start).TotalSeconds > 8;
                    if ((seen && !on) || late)
                    {
                        t.Dispose();
                        MMI.InvokeOnGUI(() =>
                        {
                            try
                            {
                                object inst = _instance.GetValue(null);
                                if (inst != null) { _send.Invoke(inst, new object[] { dashed }); }
                                Bridge.Log("SELCAL " + dashed + " sent in writing after the tones.");
                            }
                            catch (Exception ex) { Bridge.Log("SELCAL tones went out but the written message failed: " + ex.Message); }
                        });
                    }
                }
                catch { }
            }, null, 300, 250);
            return "";
        }
    }
}
