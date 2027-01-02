using System;
using System.Collections.Generic;
using VnaaatsBridge;

static class ConfTest
{
    static int fails;
    static void Is(string name, bool ok) { Console.WriteLine((ok ? "PASS " : "FAIL ") + name); if (!ok) fails++; }
    static ConfAc Ac(string cs, double lat, double lon, int alt, double gs, double hdg, bool eq)
    { return new ConfAc { Callsign = cs, Lat = lat, Lon = lon, Alt = alt, Gs = gs, Hdg = hdg, Equipped = eq }; }
    static void Main()
    {
        // same track, same level, 8 minutes apart (about 66 NM at 500 kt), not equipped -> critical (under 10 min)
        var a = Ac("AAA1", 55, -30, 35000, 500, 90, false);
        var b = Ac("BBB2", 55, -31.8, 35000, 500, 90, false);   // about 61 NM behind
        var r = Conflicts.Detect(a, b);
        Is("same track: SAME", r.Track == "SAME");
        Is("same track 7 min behind, no equipment, same level: critical", r.Status == 2);
        // 12 minutes behind: warning
        var c = Ac("CCC3", 55, -32.7, 35000, 500, 90, false);
        r = Conflicts.Detect(a, c);
        Is("about 12 min behind: warning", r.Status == 1);
        // 2000 ft apart: fine
        var d = Ac("DDD4", 55, -31.8, 37000, 500, 90, false);
        Is("1000 ft or more apart (RVSM): no conflict", Conflicts.Detect(a, d).Status == 0);
        var d2 = Ac("DDD5", 55, -31.8, 35500, 500, 90, false);
        Is("500 ft apart: conflict", Conflicts.Detect(a, d2).Status == 2);
        // equipped pair, 12 NM behind: critical; 16 NM behind: warning (15 NM minimum, warning up to 17 NM)
        var e1 = Ac("EEE1", 55, -30, 35000, 480, 90, true);
        var e2 = Ac("EEE2", 55, -30.37, 35000, 480, 90, true);   // about 12.7 NM
        Is("equipped 12 NM behind: critical", Conflicts.Detect(e1, e2).Status == 2);
        var e3 = Ac("EEE3", 55, -30.47, 35000, 480, 90, true);   // about 16 NM
        Is("equipped 16 NM behind: warning", Conflicts.Detect(e1, e3).Status == 1);
        var e4 = Ac("EEE4", 55, -31.3, 35000, 480, 90, true);    // about 44 NM
        var e5 = Ac("EEE5", 55, -30.56, 35000, 480, 90, true);   // about 19 NM
        Is("equipped 19 NM behind: no conflict", Conflicts.Detect(e1, e5).Status == 0);
        var e6 = Ac("EEE6", 55, -30.41, 35000, 480, 90, true);   // about 14 NM
        Is("equipped 14 NM behind: critical", Conflicts.Detect(e1, e6).Status == 2);
        Is("equipped 44 NM behind: no conflict", Conflicts.Detect(e1, e4).Status == 0);
        // equipped pair side by side on parallel tracks: 16 NM apart = warning, 20 NM = fine, 13 NM = no lateral separation
        var l1 = Ac("LLL1", 55, -30, 35000, 480, 90, true);
        var l2 = Ac("LLL2", 55 + 16 / 60.0, -30, 35000, 480, 90, true);
        Is("equipped parallel 16 NM abreast: warning", Conflicts.Detect(l1, l2).Status == 1);
        var l3 = Ac("LLL3", 55 + 20 / 60.0, -30, 35000, 480, 90, true);
        Is("equipped parallel 20 NM abreast: fine", Conflicts.Detect(l1, l3).Status == 0);
        var l4 = Ac("LLL4", 55 + 13 / 60.0, -30, 35000, 480, 90, true);
        Is("equipped parallel 13 NM abreast: critical", Conflicts.Detect(l1, l4).Status == 2);
        // opposite direction, 2 x 480 kt, 300 NM apart = 18 min, same level: warning; 200 NM = 12 min: critical
        var o1 = Ac("OOO1", 55, -30, 35000, 480, 90, false);
        var o2 = Ac("OOO2", 55, -21.3, 35000, 480, 270, false);  // about 300 NM
        r = Conflicts.Detect(o1, o2);
        Is("head on: OPPOSITE", r.Track == "OPPOSITE");
        Is("head on, 18 min to meet: warning", r.Status == 1);
        var o3 = Ac("OOO3", 55, -24, 35000, 480, 270, false);    // about 200 NM
        Is("head on, 12 min to meet: critical", Conflicts.Detect(o1, o3).Status == 2);
        var o4 = Ac("OOO4", 55, -24, 37000, 480, 270, false);
        Is("head on, 2000 ft apart: fine", Conflicts.Detect(o1, o4).Status == 0);
        // parallel tracks 60+ NM apart laterally: no conflict
        var p1 = Ac("PPP1", 55, -30, 35000, 480, 90, false);
        var p2 = Ac("PPP2", 56.2, -30.9, 35000, 480, 90, false);   // 72 NM north, about the same spot along track
        Is("parallel, more than 60 NM apart: fine", Conflicts.Detect(p1, p2).Status == 0);
        // moving apart and more than 5 NM apart: cleared
        var m1 = Ac("MMM1", 55, -30, 35000, 480, 90, true); m1.HavePrev = true; m1.PLat = 55; m1.PLon = -30.05;
        var m2 = Ac("MMM2", 55, -30.47, 35000, 480, 90, true); m2.HavePrev = true; m2.PLat = 55; m2.PLon = -30.53;
        Is("closing pair 16 NM apart: alert", Conflicts.Detect(m1, m2).Status == 1);
        var g1 = Ac("GGG1", 55, -30, 35000, 480, 90, true); g1.HavePrev = true; g1.PLat = 55; g1.PLon = -30.0;
        var g2 = Ac("GGG2", 55, -30.5, 35000, 480, 90, true); g2.HavePrev = true; g2.PLat = 55; g2.PLon = -30.4;
        Is("same pair moving apart (more than 5 NM): cleared", Conflicts.Detect(g1, g2).Status == 0);
        // crossing tracks: A heading 90 from the west of the crossing point, B heading 0 from the south, both 60 NM away
        var x1 = Ac("XXX1", 55, -32, 35000, 480, 90, false);
        var x2 = Ac("XXX2", 54.0, -30.0, 35000, 480, 0, false);
        r = Conflicts.Detect(x1, x2);
        Is("crossing: CROSSING", r.Track == "CROSSING");
        var y2 = Ac("YYY2", 56.0, -30.0, 35000, 480, 180, false);      // north of the track, heading south: also crosses ahead
        Is("crossing from the other side: CROSSING", Conflicts.Detect(x1, y2).Track == "CROSSING");
        var z2 = Ac("ZZZ2", 54.0, -34.0, 35000, 480, 180, false);      // heading away from the crossing point (behind x1, heading south, south of track)
        Is("paths that diverge: no track, no conflict", Conflicts.Detect(x1, z2).Track == "NA" && Conflicts.Detect(x1, z2).Status == 0);
        // too far apart is skipped
        Is("aircraft 1000 NM apart are skipped", Conflicts.TooFar(a, Ac("FAR1", 40, -10, 35000, 480, 90, false)));
        // report format and scope
        var all = new List<ConfAc> { a, b, c };
        int n;
        string rep = Conflicts.Report(all, new HashSet<string> { "AAA1" }, new HashSet<string> { "AAA1", "BBB2", "CCC3" }, out n);
        Is("report has an alert for each conflicting pair with my aircraft", n == 2 && rep.Split(';').Length == 2);
        string[] f = rep.Split(';')[0].Split(',');
        Is("report line has the 11 fields the server reads", f.Length == 11 && f[2] == "C" && f[7] == "SAME" && f[5] == "350" && f[6] == "350");
        rep = Conflicts.Report(all, new HashSet<string> { "AAA1" }, new HashSet<string> { "AAA1" }, out n);
        Is("aircraft outside the oceanic scope are not checked", n == 0 && rep == "");
        rep = Conflicts.Report(all, new HashSet<string> { "ZZZ9" }, new HashSet<string> { "AAA1", "BBB2", "CCC3" }, out n);
        Is("no alert when neither aircraft is mine", n == 0);
        Console.WriteLine(fails == 0 ? "ALL PASS" : fails + " FAILED");
        Environment.Exit(fails);
    }
}
