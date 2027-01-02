using System;
using VnaaatsBridge;

static class SpliceTest
{
    static int fails;
    static void Is(string name, bool ok) { Console.WriteLine((ok ? "PASS " : "FAIL ") + name); if (!ok) fails++; }
    static void Main()
    {
        string have = "EGLL DCT LESLU NATB ETARI 52/50 53/40 54/30 ELSIR DCT KJFK";
        string want = "ETARI 52/40 53/30 54/20 ELSIR";
        Is("oceanic fixes replaced, rest kept", RouteSplice.Splice(have, want) == "EGLL DCT LESLU NATB ETARI 52/40 53/30 54/20 ELSIR DCT KJFK");
        Is("same fixes give the same route", RouteSplice.Splice(have, "ETARI 52/50 53/40 54/30 ELSIR") == have);
        Is("no oceanic fixes in the new route: left alone", RouteSplice.Splice(have, "ETARI DCT ELSIR") == "");
        Is("no oceanic fixes in the current route: left alone", RouteSplice.Splice("EGLL DCT KJFK", want) == "");
        double lon;
        Is("60N050W is 50W", RouteSplice.OceanicCoordLon("60N050W", out lon) && lon == -50);
        Is("6630N02000W is 20W", RouteSplice.OceanicCoordLon("6630N02000W", out lon) && lon == -20);
        Is("4060N is 60W", RouteSplice.OceanicCoordLon("4060N", out lon) && lon == -60);
        Is("a plain fix is not a coordinate", !RouteSplice.OceanicCoordLon("ELSIR", out lon));
        string rev = RouteSplice.Splice(have, "ELSIR 54/30 53/40 52/50 ETARI");
        Is("typed the other way round: turned to match", rev.Contains("52/50 53/40 54/30"));
        Console.WriteLine(fails == 0 ? "ALL PASS" : fails + " FAILED");
        Environment.Exit(fails);
    }
}
