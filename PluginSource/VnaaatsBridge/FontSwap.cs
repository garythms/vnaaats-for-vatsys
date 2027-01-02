using System;
using System.Drawing;
using System.Threading;
using vatsys;

namespace VnaaatsBridge
{
    /// <summary>
    /// Option: draws the radar text (tags, labels, map text) in another typeface, e.g. Consolas, instead of vatSys's Terminus.
    /// vatSys keeps its radar fonts in four public static fields (MMI.eurofont_*); this replaces them and asks the radar to rebuild its text.
    /// On by default (Consolas); font=off in vnaaats-bridge.cfg turns it off, font="Segoe UI" (or any installed font) picks another, fontscale=1.0 makes it bigger or smaller, and the tick box in the bridge window switches it live.
    /// Terminus and Consolas are both fixed-width, so tag columns still line up; a proportional font (Segoe UI) will not.
    /// Only the radar text changes; vatSys's own menus and windows keep Terminus. Unticking puts the original fonts back.
    /// </summary>
    internal static class FontSwap
    {
        public static string Name = "Consolas";    // on by default; font=off in the cfg (or the tick box) leaves vatSys's own font; font=Segoe UI etc. picks another
        public static double Scale = 1.0;          // fontscale=1.1
        public const string DefaultName = "Consolas";

        private static Font _xlrg, _lrg, _sml, _xsml;   // the originals, kept so it can be undone
        private static bool _swapped;
        public static volatile string LastResult = "not used";

        public static bool Wanted { get { return !string.IsNullOrEmpty(Name) && !string.Equals(Name, "off", StringComparison.OrdinalIgnoreCase) && Name != "0"; } }

        /// <summary>At start-up, when font= is set in the cfg. Waits a few seconds so vatSys has made its fonts and the radar.</summary>
        public static void Start()
        {
            if (!Wanted) { return; }
            new Timer(_ => Apply(true), null, 6000, Timeout.Infinite);
        }

        /// <summary>The tick box: on = the chosen font (Consolas unless font= names another), off = vatSys's own.</summary>
        public static string Set(bool on)
        {
            if (on && !Wanted) { Name = DefaultName; }
            return Apply(on);
        }

        private static Font Make(Font orig, string family)
        {
            float size = (float)Math.Max(6.0, orig.Size * Scale);
            return new Font(family, size, orig.Style, orig.Unit);
        }

        private static string Apply(bool on)
        {
            string result = "";
            var done = new ManualResetEvent(false);
            try
            {
                MMI.InvokeOnGUI(() =>
                {
                    try
                    {
                        if (on)
                        {
                            if (!_swapped)
                            {
                                _xlrg = MMI.eurofont_xlrg; _lrg = MMI.eurofont_lrg; _sml = MMI.eurofont_sml; _xsml = MMI.eurofont_xsml;
                            }
                            using (var probe = new Font(Name, 10f))
                            {
                                if (!string.Equals(probe.Name, Name, StringComparison.OrdinalIgnoreCase))
                                {
                                    result = "The font '" + Name + "' is not installed on this computer (Windows gave '" + probe.Name + "'), so vatSys's font is kept.";
                                    return;
                                }
                            }
                            MMI.eurofont_xlrg = Make(_xlrg, Name); MMI.eurofont_lrg = Make(_lrg, Name);
                            MMI.eurofont_sml = Make(_sml, Name); MMI.eurofont_xsml = Make(_xsml, Name);
                            _swapped = true;
                            result = "Radar text now uses " + Name + (Scale != 1.0 ? " at " + Scale.ToString("0.00") + " x" : "") + ".";
                        }
                        else if (_swapped)
                        {
                            MMI.eurofont_xlrg = _xlrg; MMI.eurofont_lrg = _lrg; MMI.eurofont_sml = _sml; MMI.eurofont_xsml = _xsml;
                            _swapped = false;
                            result = "Radar text is back to vatSys's own font.";
                        }
                        else { result = "Radar text already uses vatSys's own font."; return; }
                        MMI.FontWidth = -1; MMI.FontHeight = -1;            // measured again from the new font
                        MMI.LabelFontSize = MMI.LabelFontSize;              // the setters ask the radar to rebuild its text
                        MMI.MapFontSize = MMI.MapFontSize;
                    }
                    catch (Exception ex) { result = "Could not change the font: " + ex.GetType().Name + " " + ex.Message; }
                    finally { done.Set(); }
                });
                if (!done.WaitOne(8000) && result.Length == 0) { result = "vatSys did not answer; the font may not have changed."; }
            }
            catch (Exception ex) { result = "Could not change the font: " + ex.Message; }
            if (result.Length == 0) { result = "Done."; }
            LastResult = result;
            Bridge.Log("Font: " + result);
            return result;
        }
    }
}
