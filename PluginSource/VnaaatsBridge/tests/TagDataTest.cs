using System;
using System.Collections;
using System.IO;
using System.Reflection;
using vatsys.Plugin;
using VnaaatsBridge;

static class TagTest
{
    static int fails;
    static void Is(string name, bool ok) { Console.WriteLine((ok ? "PASS " : "FAIL ") + name); if (!ok) fails++; }
    static bool Same(CustomColour a, CustomColour b) { return a.R == b.R && a.G == b.G && a.B == b.B; }
    static int Main(string[] a)
    {
        TagData.Refresh(File.ReadAllText(a[0]));
        Is("three flights read", TagData.Count == 3);
        var baw = TagData.Get("baw117");
        Is("level 350, Mach 84, type/arrival, scratch", baw.Level == 350 && baw.Mach == 84 && baw.Type == "B772" && baw.Arrival == "KJFK" && baw.Scratch == "HOLD 10W");
        Is("not equipped read as false", !baw.Equipped);
        var dlh = TagData.Get("DLH400");
        Is("request 370 / M85, natTrak sent, voice reports", dlh.ReqLevel == 370 && dlh.ReqMach == 85 && dlh.NtSent && dlh.Voice && dlh.CmAt > 0);

        Is("connected by CPDLC: flagged", baw.Cpdlc && !dlh.Cpdlc);
        Is("released after UNICOM: not flagged", !TagData.Get("UAL1").Cpdlc);
        Is("CPDLC callsign shown in brackets", TagData.CallsignText("BAW117") == "[BAW117]");

        var l1 = TagData.Of("BAW117", null);
        Is("tracked by someone else, cleared: blue text, blue callsign, blue symbol", l1.Tracked && l1.Cleared && Same(l1.Text, TagData.Blue) && Same(l1.Callsign, TagData.Blue) && Same(l1.Symbol, TagData.Blue));
        var l2 = TagData.Of("DLH400", null);
        Is("voice reports, nobody tracking: green callsign and symbol", l2.Voice && Same(l2.Callsign, TagData.Green) && Same(l2.Symbol, TagData.Green));
        Is("not cleared but entry unknown: not purple", !l2.Purple);

        // pretend the relevance test found DLH400 10 minutes from the airspace: not cleared -> purple callsign
        var states = (IDictionary)typeof(Relevance).GetField("States", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);
        var stType = typeof(Relevance).GetNestedType("State", BindingFlags.NonPublic);
        var st = Activator.CreateInstance(stType, true);
        stType.GetField("EntryMin").SetValue(st, 10);
        states["DLH400"] = st;
        var l3 = TagData.Of("DLH400", null);
        Is("not cleared, 10 min out: purple callsign", l3.Purple && Same(l3.Callsign, TagData.Purple));
        Is("... the symbol stays green (voice)", Same(l3.Symbol, TagData.Green));
        stType.GetField("EntryMin").SetValue(st, 40);
        Is("not cleared, 40 min out: not purple", !TagData.Of("DLH400", null).Purple);
        Is("unknown callsign: no record, not cleared", TagData.Of("ZZZ1", null).Rec == null && !TagData.Of("ZZZ1", null).Cleared);
        Console.WriteLine(fails == 0 ? "ALL PASS" : fails + " FAILED");
        return fails;
    }
}
