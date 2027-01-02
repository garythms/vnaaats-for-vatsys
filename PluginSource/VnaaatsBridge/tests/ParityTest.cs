using System;
using VnaaatsBridge;

static class ParityTest
{
    static int fails;
    static void Is(string name, bool ok) { Console.WriteLine((ok ? "PASS " : "FAIL ") + name); if (!ok) fails++; }
    static string D(string local, string server, string last, bool mine, bool just, out string nl) { return Parity.NoteDecide(local, server, last, mine, just, out nl); }
    static int Main()
    {
        string nl;
        Is("note: capitals, single spaces, 15 characters", Parity.NoteNorm("  hold   10w now please ok ") == "HOLD 10W NOW PL");
        Is("note: characters the server rejects are dropped", Parity.NoteNorm("a<b>c") == "ABC");
        Is("first look, vatSys has a note the server lacks: push", D("HOLD", "", null, true, false, out nl) == "push" && nl == "HOLD");
        Is("first look, server has a note and it is mine: write it into vatSys", D("", "SLOW", null, true, false, out nl) == "write" && nl == "");
        Is("first look, server has a note, not mine: leave it", D("", "SLOW", null, false, false, out nl) == "");
        Is("same on both sides: nothing", D("HOLD", "HOLD", "HOLD", true, false, out nl) == "");
        Is("typed in vatSys: push", D("NEW", "HOLD", "HOLD", true, false, out nl) == "push" && nl == "NEW");
        Is("edited on the FDD, mine: write", D("HOLD", "NEW", "HOLD", true, false, out nl) == "write");
        Is("edited on the FDD, not mine: vatSys is not touched", D("HOLD", "NEW", "HOLD", false, false, out nl) == "");
        Is("just pushed: the old server copy is not written back", D("NEW", "HOLD", "NEW", true, true, out nl) == "");
        Is("cleared on the FDD, mine: write the empty note", D("HOLD", "", "HOLD", true, false, out nl) == "write");
        var cs = Parity.ParseStatus("BAW1,AAL2,W,5,40,350,350,SAME,55.0,-30.0,60;BAW1,DLH3,C,2,10,360,360,OPP,55.0,-30.0,30;");
        Is("conflict status: warning", cs["AAL2"] == 1);
        Is("conflict status: the worse tier wins for an aircraft in two pairs", cs["BAW1"] == 2 && cs["DLH3"] == 2);
        Is("conflict status: nothing reported = empty", Parity.ParseStatus("").Count == 0);
        string w, t, e;
        PlanEdit.SplitAc("H/B77W/L", out w, out t, out e);
        Is("H/B77W/L split", w == "H" && t == "B77W" && e == "L");
        PlanEdit.SplitAc("B77W", out w, out t, out e);
        Is("B77W alone", w == "" && t == "B77W" && e == "");
        PlanEdit.SplitAc("H/B77W", out w, out t, out e);
        Is("H/B77W is wake and type", w == "H" && t == "B77W" && e == "");
        PlanEdit.SplitAc("b77w/l", out w, out t, out e);
        Is("b77w/l is type and equipment", w == "" && t == "B77W" && e == "L");
        Is("SELCAL shown as AB-CD", SelcalSend.Dashed("ABCD") == "AB-CD");
        Console.WriteLine(fails == 0 ? "ALL PASS" : fails + " FAILED");
        return fails;
    }
}
