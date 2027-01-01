using System;
using System.Collections.Concurrent;
using vatsys;
using vatsys.Plugin;

namespace VnaaatsBridge
{
    /// <summary>The FDD's Highlight button: the aircraft's symbol flashes white and yellow for 3 seconds (EuroScope draws a white circle).
    /// vatSys plugins cannot draw, so the colour callback does it; the aircraft is also selected.</summary>
    public static class Highlight
    {
        public const int Seconds = 3;
        private static readonly ConcurrentDictionary<string, DateTime> Until = new ConcurrentDictionary<string, DateTime>();
        private static readonly CustomColour White = new CustomColour(255, 255, 255);
        private static readonly CustomColour Yellow = new CustomColour(255, 230, 0);

        public static void Start(string callsign)
        {
            if (string.IsNullOrEmpty(callsign)) { return; }
            Until[callsign.ToUpperInvariant()] = DateTime.UtcNow.AddSeconds(Seconds);
        }

        /// <summary>The colour to draw the symbol in right now, or null when the aircraft is not being highlighted.</summary>
        public static CustomColour ColourFor(string callsign)
        {
            if (Until.Count == 0 || string.IsNullOrEmpty(callsign)) { return null; }
            DateTime end;
            if (!Until.TryGetValue(callsign.ToUpperInvariant(), out end)) { return null; }
            DateTime now = DateTime.UtcNow;
            if (now >= end)
            {
                DateTime ignore;
                Until.TryRemove(callsign.ToUpperInvariant(), out ignore);
                return null;
            }
            return ((int)((end - now).TotalMilliseconds / 350) % 2 == 0) ? White : Yellow;
        }
    }
}
