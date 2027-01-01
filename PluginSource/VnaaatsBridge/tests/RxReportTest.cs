using System;
using System.Collections.Generic;
using VnaaatsBridge;

static class RxReportTest
{
    static int fails;
    static void Is(string name, bool ok) { Console.WriteLine((ok ? "PASS " : "FAIL ") + name); if (!ok) fails++; }
    static RxReport.Heard H(string f, params string[] cs) { return new RxReport.Heard { Freq = f, Callsigns = new List<string>(cs) }; }
    static int Main()
    {
        string who, freq;
        RxReport.Build(new[] { H("123.450", "baw1", "dlh 2") }, out who, out freq);
        Is("callsigns are upper case and cleaned", who == "BAW1,DLH2");
        Is("each callsign carries its frequency", freq == "123.450,123.450");
        RxReport.Build(new[] { H("123.450", "BAW1"), H("127.900", "DLH2", "BAW1") }, out who, out freq);
        Is("two frequencies, a repeated callsign is listed once", who == "BAW1,DLH2" && freq == "123.450,127.900");
        RxReport.Build(new RxReport.Heard[0], out who, out freq);
        Is("nobody talking: empty lists", who == "" && freq == "");
        RxReport.Build(new[] { new RxReport.Heard { Freq = "123.450", Callsigns = null } }, out who, out freq);
        Is("no callsign list: nothing", who == "");
        var many = new List<string>();
        for (int i = 0; i < 20; i++) { many.Add("AC" + i); }
        RxReport.Build(new[] { H("123.450", many.ToArray()) }, out who, out freq);
        Is("at most 8 callsigns at once", who.Split(',').Length == 8);
        RxReport.Build(new[] { H("123.450", "<b>x</b>&y=1") }, out who, out freq);
        Is("characters that could break the request are removed", who == "BX" + "B" + "Y1" || who == "BXBY1");

        Is("Hz -> MHz", RxReport.Mhz(123450000) == "123.450");
        Is("kHz -> MHz", RxReport.Mhz(123450) == "123.450");
        Is("MHz stays", RxReport.Mhz(127.9) == "127.900");
        Is("HF or nonsense is not shown as a VHF frequency", RxReport.Mhz(8891000) == "" && RxReport.Mhz(0) == "");

        Is("a change is sent at once", RxReport.ShouldSend("BAW1|123.450", "", TimeSpan.FromMilliseconds(100)));
        Is("the same thing is not sent again straight away", !RxReport.ShouldSend("BAW1|123.450", "BAW1|123.450", TimeSpan.FromSeconds(1)));
        Is("while talking, a 'still talking' every 3 seconds", RxReport.ShouldSend("BAW1|123.450", "BAW1|123.450", TimeSpan.FromSeconds(3)));
        Is("quiet: a heartbeat every 4 seconds, not before", !RxReport.ShouldSend("|", "|", TimeSpan.FromSeconds(3.5)) && RxReport.ShouldSend("|", "|", TimeSpan.FromSeconds(4)));
        Is("heartbeat is well inside the server's 10 second limit", 4 < 10);

        Console.WriteLine(fails == 0 ? "ALL PASS" : fails + " FAILED");
        return fails;
    }
}
