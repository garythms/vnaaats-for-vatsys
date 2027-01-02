using System;
using VnaaatsBridge;

static class SepTest
{
    static int fails;
    static void Is(string name, bool ok) { Console.WriteLine((ok ? "PASS " : "FAIL ") + name); if (!ok) fails++; }
    static ConfAc Ac(string cs, double lat, double lon, int alt, double hdg, bool eq) { return new ConfAc { Callsign = cs, Lat = lat, Lon = lon, Alt = alt, Gs = 480, Hdg = hdg, Equipped = eq }; }
    static int Main()
    {
        double nm12 = 12 / (60 * Math.Cos(50 * Math.PI / 180));
        var a = Ac("AAA1", 50, -30, 35000, 90, true);
        var b = Ac("BBB2", 50, -30 - nm12, 35000, 90, true);
        string s = SepWindow.Summary(a, b);
        Is("equipped pair 12 NM in trail, same level: critical (15 NM needed)", s.Contains("Status: CRITICAL"));
        Is("mentions the 15 NM minimum", s.Contains("15 NM lateral and longitudinal"));
        b.Alt = 36000;
        s = SepWindow.Summary(a, b);
        Is("1000 ft apart: vertically separated, no alert", s.Contains("vertically separated") && s.Contains("OK (no alert)"));
        double nm64 = 64 / (60 * Math.Cos(50 * Math.PI / 180));
        var c = Ac("CCC3", 50, -30 - nm64, 35000, 90, false);
        var d = Ac("DDD4", 50, -30, 35000, 90, false);
        s = SepWindow.Summary(d, c);
        Is("not equipped, 8 min in trail: critical (10 min needed)", s.Contains("Status: CRITICAL"));
        Is("not equipped wording", s.Contains("10 min same track"));
        double nm96 = 96 / (60 * Math.Cos(50 * Math.PI / 180));
        c.Lon = -30 - nm96;
        s = SepWindow.Summary(d, c);
        Is("not equipped, 12 min in trail: warning (10 to 15 min)", s.Contains("Status: WARNING"));
        double nm200 = 200 / (60 * Math.Cos(50 * Math.PI / 180));
        c.Lon = -30 - nm200;
        s = SepWindow.Summary(d, c);
        Is("25 min in trail: no alert", s.Contains("OK (no alert)"));
        Console.WriteLine(fails == 0 ? "ALL PASS" : fails + " FAILED");
        return fails;
    }
}
