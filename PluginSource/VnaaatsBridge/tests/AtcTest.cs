using System;
using VnaaatsBridge;
class AtcTest
{
    static int fails = 0;
    static void T(string cs, string me, bool want)
    {
        bool got = AtcFilter.IsRelevant(cs, me);
        if (got != want) { fails++; Console.WriteLine("FAIL " + cs + " want " + want + " got " + got); } else Console.WriteLine("ok   " + cs + " -> " + got);
    }
    static void Main()
    {
        T("CZQO_CTR", "", true); T("CZQO_FSS", "", true); T("EGGX_FSS", "", true); T("NAT_FSS", "", true);
        T("NY_CTR", "", true); T("KZWY_CTR", "", true); T("LPPO_CTR", "", true); T("BIRD_CTR", "", true);
        T("SCO_CTR", "", true); T("EISN_CTR", "", true); T("EISN_W_CTR", "", true); T("CZQX_CTR", "", true); T("MTL_CTR", "", true);
        T("LFRR_CTR", "", true); T("BGGL_FSS", "", true);
        T("EISN_L_CTR", "", false); T("LDZO_CTR", "", false); T("EDDW_APP", "", false); T("EGLL_S_TWR", "", false);
        T("EDDS_TWR", "", false); T("EDDF_ATIS", "", false); T("EGGX_ATIS", "", false); T("CZQX_TWR", "", false);
        T("EGPX_W_CTR", "", true); T("LON_W_CTR", "", false); T("", "", false);
        T("EGLL_GND", "EGLL_GND", true); T("czqo_fss", "", true);
        Console.WriteLine(AtcFilter.Freq(132100) + " " + AtcFilter.Freq(132100000) + " [" + AtcFilter.Freq(0) + "]");
        Console.WriteLine(fails == 0 ? "ALL PASS" : fails + " FAILED");
    }
}
