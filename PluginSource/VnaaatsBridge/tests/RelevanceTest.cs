using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using vatsys;
using VnaaatsBridge;

static class T
{
    static double Lat(string s) { int sg = s[0] == '-' ? -1 : 1; s = s.Substring(1); return sg * (double.Parse(s.Substring(0, 2)) + double.Parse(s.Substring(2, 2)) / 60 + double.Parse(s.Substring(4)) / 3600); }
    static double Lon(string s) { int sg = s[0] == '-' ? -1 : 1; s = s.Substring(1); return sg * (double.Parse(s.Substring(0, 3)) + double.Parse(s.Substring(3, 2)) / 60 + double.Parse(s.Substring(5)) / 3600); }
    static int fails = 0;
    static void Check(string name, Coordinate pos, double gs, List<Coordinate> route, bool expect)
    {
        string why; bool r = Relevance.Qualifies(pos, gs, route, out why);
        Console.WriteLine((r == expect ? "PASS " : "FAIL ") + name + " -> " + r + " (" + why + ")");
        if (r != expect) fails++;
    }
    static List<Coordinate> R(params double[] ll) { var l = new List<Coordinate>(); for (int i = 0; i < ll.Length; i += 2) l.Add(new Coordinate(ll[i], ll[i + 1])); return l; }
    static int Main(string[] a)
    {
        string xml = File.ReadAllText(a[0]);
        var names = new[] { "SHANWICK", "GANDER", "NY_TRANSITION", "SONDRESTROM", "BIRD_6", "BIRD_SOUTH", "NUUK", "LPPO_FSS", "NY_FSS" };
        foreach (Match m in Regex.Matches(xml, "<Boundary Name=\"([^\"]+)\">(.*?)</Boundary>", RegexOptions.Singleline))
        {
            if (!names.Contains(m.Groups[1].Value)) continue;
            var pts = Regex.Matches(m.Groups[2].Value, @"([+-]\d{6}\.\d+)([+-]\d{7}\.\d+)/?").Cast<Match>().ToList();
            Relevance.AddPolygonForTest(m.Groups[1].Value, pts.Select(p => Lat(p.Groups[1].Value)).ToArray(), pts.Select(p => Lon(p.Groups[2].Value)).ToArray());
            Console.WriteLine("polygon " + m.Groups[1].Value + ": " + pts.Count + " points");
        }
        // 1 inside Shanwick with no flight plan at all
        Check("inside Shanwick (no plan)", new Coordinate(52, -20), 450, null, true);
        // 2 inside Gander oceanic
        Check("inside Gander (no plan)", new Coordinate(50, -45), 450, null, true);
        // 3 London -> New York, just after take-off, far from the ocean (over 60 min)
        var egll_kjfk = R(51.5, -0.5, 52.0, -4.0, 52.5, -8.0, 52.0, -15.0, 51.0, -30.0, 49.0, -50.0, 45.0, -60.0, 41.0, -73.0);
        Check("EGLL-KJFK over London (too far ahead)", new Coordinate(51.5, -0.5), 300, egll_kjfk, false);
        // 4 same flight over Wales/Irish Sea, 20 min from the boundary
        Check("EGLL-KJFK near Ireland (enters soon)", new Coordinate(52.3, -6.5), 450, egll_kjfk, true);
        // 5 European domestic flight at altitude over Germany
        var edds_egll = R(48.3, 11.5, 49.5, 7.0, 50.5, 2.0, 51.5, -0.5);
        Check("Frankfurt-ish domestic", new Coordinate(49.5, 7.0), 450, edds_egll, false);
        // 6 Spain to UK overflying Biscay, never entering the ocean
        var lemd_egll = R(40.5, -3.6, 43.0, -3.0, 46.0, -2.0, 49.0, -1.5, 51.5, -0.5);
        Check("Madrid-London along Biscay coast", new Coordinate(44.0, -2.5), 450, lemd_egll, false);
        // 7 transatlantic inbound just past the boundary heading east (already out of the oceanic area)
        var kjfk_egll = R(41.0, -73.0, 45.0, -60.0, 49.0, -50.0, 51.0, -30.0, 52.0, -15.0, 52.5, -8.0, 51.5, -0.5);
        Check("KJFK-EGLL landfall over Wales (left the ocean)", new Coordinate(52.0, -4.0), 450, kjfk_egll, false);
        // 8 flight with no flight plan outside
        Check("no plan, outside", new Coordinate(50, 5), 450, null, false);
        // 9 Iceland bound flight from Scotland
        var egpf_bikf = R(55.9, -4.4, 58.0, -9.0, 60.0, -14.0, 63.9, -22.6);
        Check("Glasgow-Keflavik", new Coordinate(56.5, -6.0), 400, egpf_bikf, true);
        // 10 slow aircraft (no speed): treated as 250 kt so entry 100 NM ahead = 24 min
        Check("slow but close (speed 0)", new Coordinate(52.0, -12.0), 0, egll_kjfk.Skip(3).ToList(), true);
        Check("slow, entry later than 60 min (speed 0)", new Coordinate(52.0, -5.5), 0, egll_kjfk.Skip(2).ToList(), false);
        Check("leg crosses boundary between two waypoints", new Coordinate(53.0, -4.0), 450, R(53.0, -4.0, 53.0, -25.0), true);
        Check("leg that never enters", new Coordinate(53.0, -1.0), 450, R(53.0, -1.0, 60.0, 10.0), false);
        Console.WriteLine(fails == 0 ? "ALL PASS" : fails + " FAILED");
        return fails;
    }
}
