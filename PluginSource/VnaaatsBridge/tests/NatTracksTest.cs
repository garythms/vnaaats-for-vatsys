using System;
using System.Collections.Generic;
using VnaaatsBridge;

static class NatTracksTest
{
    static int fails;
    static void Is(string name, bool ok) { Console.WriteLine((ok ? "PASS " : "FAIL ") + name); if (!ok) fails++; }
    static int Main()
    {
        Is("56/20 -> +56.000-020.000", NatTracks.PointText("56/20") == "+56.000-020.000");
        Is("5730/30 -> +57.500-030.000", NatTracks.PointText("5730/30") == "+57.500-030.000");
        Is("a fix name stays a name", NatTracks.PointText("NICSO") == "NICSO");
        Is("a 3-digit longitude", NatTracks.PointText("50/140") == "+50.000-140.000");

        string json = @"[
          {""identifier"":""A"",""active"":true,""concorde"":false,""valid_to"":""2027-01-02T10:00:00Z"",""last_routeing"":""NICSO 56/20 57/30 DOGAL""},
          {""identifier"":""B"",""active"":false,""last_routeing"":""PORTI 55/20 BEXET""},
          {""identifier"":""C"",""active"":true,""concorde"":true,""last_routeing"":""SM15W SM20W""},
          {""identifier"":""D"",""active"":true,""valid_to"":""2026-12-31T10:00:00Z"",""last_routeing"":""AAA 50/20 BBB""},
          {""identifier"":""E"",""active"":true,""last_routeing"":""ONLYONE""},
          {""identifier"":""F&G"",""active"":1,""last_routeing"":""SUPRY 4530/30 RAFIN""}
        ]";
        List<string> used;
        string xml = NatTracks.BuildXml(json, new DateTime(2027, 1, 1, 18, 0, 0, DateTimeKind.Utc), out used);
        Is("only the live, non-Concorde, unexpired tracks with a route are used", string.Join(",", used) == "A,F&G");
        Is("a line with the route as one slash list", xml.Contains("<Point>NICSO/+56.000-020.000/+57.000-030.000/DOGAL</Point>"));
        Is("the label carries the track letter at the first point", xml.Contains("<Point Name=\"A\">NICSO</Point>"));
        Is("names are escaped", xml.Contains("Name=\"F&amp;G\""));
        Is("half degrees", xml.Contains("SUPRY/+45.500-030.000/RAFIN"));
        Is("the map name and colour", xml.Contains("Name=\"Current NAT Tracks\"") && xml.Contains("CustomColourName=\"OffWhite\""));
        Is("inactive, Concorde, expired and one-point routes are left out", !xml.Contains("PORTI") && !xml.Contains("SM15W") && !xml.Contains("AAA") && !xml.Contains("ONLYONE"));
        string x;
        try { var d = new System.Xml.XmlDocument(); d.LoadXml(xml); x = "ok"; } catch (Exception e) { x = e.Message; }
        Is("the result is well-formed XML (" + x + ")", x == "ok");
        List<string> none;
        string empty = NatTracks.BuildXml("[]", DateTime.UtcNow, out none);
        Is("an empty feed gives an empty map and no tracks", none.Count == 0 && empty.Contains("</Maps>"));
        Console.WriteLine(fails == 0 ? "ALL PASS" : fails + " FAILED");
        return fails;
    }
}
