using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json.Linq;
using vatsys;
using static vatsys.FDP2;

namespace VnaaatsBridge
{
    /// <summary>The FDD's flight plan and route edit (planget / planset / routeset) carried out on vatSys's own flight plan.</summary>
    internal static class PlanEdit
    {
        private static string S(string v) { return v == null ? "" : v; }

        private static string Rules(FDR f)
        {
            string r = S(f.FlightRules).Trim().ToUpperInvariant();
            return r.StartsWith("V") ? "V" : "I";
        }

        private static string Etd(FDR f)
        {
            return f.ETD > DateTime.MinValue.AddDays(2) ? f.ETD.ToString("HHmm", CultureInfo.InvariantCulture) : "0000";
        }

        /// <summary>wake/type/equipment like H/B77W/L (the equipment part only when it is the short kind the FDD shows).</summary>
        private static string AcInfo(FDR f)
        {
            string t = S(f.AircraftType).Trim(), w = S(f.AircraftWake).Trim(), e = S(f.AircraftEquip).Trim();
            string s = (w.Length > 0 ? w + "/" : "") + t;
            if (e.Length > 0 && e.Length <= 2) { s += "/" + e; }
            return s;
        }

        private static string Route(FDR f)
        {
            string r = S(f.RouteNoParse);
            return r.Length > 0 ? r : S(f.Route);
        }

        private static System.Reflection.FieldInfo _inst;
        private static System.Reflection.MethodInfo _sendChange;

        /// <summary>
        /// Tells the network about the change, as vatSys's own Flight Plan window does after it edits a plan (FDP2.ModifyFDR / ModifyRoute only change vatSys's copy).
        /// Returns "" when sent, or why not (the change then stays in vatSys only).
        /// </summary>
        internal static string SendChange(FDR f)
        {
            try
            {
                if (_sendChange == null)
                {
                    const System.Reflection.BindingFlags all = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
                    _inst = typeof(Network).GetField("Instance", all);
                    _sendChange = typeof(Network).GetMethod("SendFlightPlanChange", all, null, new[] { typeof(FDR) }, null);
                    if (_inst == null || _sendChange == null) { return "this vatSys build has no way to send the amendment by itself"; }
                }
                if (!Network.IsConnected) { return "vatSys is not connected to the network"; }
                if (!f.HavePermission) { return "vatSys does not give you permission to amend this flight plan"; }
                _sendChange.Invoke(_inst.GetValue(null), new object[] { f });
                return "";
            }
            catch (Exception ex) { return ex.GetType().Name + ": " + ex.Message; }
        }

        private static string Sent(FDR f, string what)
        {
            string why = SendChange(f);
            return why.Length == 0 ? what + " in vatSys and sent to the network" : what + " in vatSys ONLY - not sent to the network (" + why + ")";
        }

        public static Result Get(FDR f)
        {
            var ci = CultureInfo.InvariantCulture;
            var j = new JObject
            {
                ["callsign"] = S(f.Callsign),
                ["planType"] = Rules(f),
                ["acInfo"] = AcInfo(f),
                ["origin"] = S(f.DepAirport),
                ["dest"] = S(f.DesAirport),
                ["alternate"] = S(f.AltAirport),
                ["tas"] = f.TAS,
                ["alt"] = f.RFL,
                ["etd"] = Etd(f),
                ["enrouteH"] = ((int)f.EET.TotalHours).ToString("00", ci),
                ["enrouteM"] = f.EET.Minutes.ToString("00", ci),
                ["fuelH"] = "00",             // vatSys keeps no fuel on board
                ["fuelM"] = "00",
                ["route"] = Route(f),
                ["remarks"] = S(f.Remarks),
                ["mine"] = f.IsTrackedByMe,
                ["trackedBy"] = f.IsTracked && f.ControllingSector != null ? S(f.ControllingSector.Callsign) : "",
            };
            return Result.Good(j.ToString(Newtonsoft.Json.Formatting.None));
        }

        /// <summary>Splits H/B77W/L, B77W/L, H/B77W or B77W into wake, type and equipment (each "" when not given).</summary>
        internal static void SplitAc(string ac, out string wake, out string type, out string equip)
        {
            wake = type = equip = "";
            string[] p = (ac ?? "").Trim().ToUpperInvariant().Split('/');
            if (p.Length >= 3) { wake = p[0]; type = p[1]; equip = p[2]; }
            else if (p.Length == 2)
            {
                if (p[0].Length == 1 && p[1].Length > 1) { wake = p[0]; type = p[1]; }          // H/B77W
                else { type = p[0]; equip = p[1]; }                                              // B77W/L
            }
            else { type = p[0]; }
        }

        public static Result Set(FDR f, JObject plan)
        {
            if (!f.IsTrackedByMe)
            {
                return Result.Fail("Track " + f.Callsign + " first - only the tracking controller can change its flight plan");
            }
            if (plan == null) { return Result.Fail("no flight plan received"); }
            var ci = CultureInfo.InvariantCulture;
            string rules = ((string)plan["planType"] ?? "I").ToUpperInvariant().StartsWith("V") ? "V" : "I";
            string wake, type, equip;
            SplitAc((string)plan["acInfo"], out wake, out type, out equip);
            if (type.Length == 0) { type = S(f.AircraftType); }
            if (wake.Length == 0) { wake = S(f.AircraftWake); }
            string curEquip = S(f.AircraftEquip);
            string newEquip = equip.Length > 0 && curEquip.Length <= 2 ? equip : curEquip;      // never overwrite the full equipment list with a one-letter code
            string dep = ((string)plan["origin"] ?? "").ToUpperInvariant();
            string des = ((string)plan["dest"] ?? "").ToUpperInvariant();
            string alt = ((string)plan["alternate"] ?? "").ToUpperInvariant();
            string route = ((string)plan["route"] ?? "").ToUpperInvariant();
            string remarks = (string)plan["remarks"] ?? "";
            int tas = (int?)plan["tas"] ?? f.TAS;
            int rfl = (int?)plan["alt"] ?? f.RFL;
            string etd = ((string)plan["etd"] ?? Etd(f));
            int eh = (int?)plan["enrouteH"] ?? (int)f.EET.TotalHours, em = (int?)plan["enrouteM"] ?? f.EET.Minutes;
            string eet = (eh * 100 + em).ToString("0000", ci);

            bool same = rules == Rules(f) && type == S(f.AircraftType) && wake == S(f.AircraftWake) && newEquip == curEquip
                && dep == S(f.DepAirport).ToUpperInvariant() && des == S(f.DesAirport).ToUpperInvariant() && alt == S(f.AltAirport).ToUpperInvariant()
                && route == Route(f).ToUpperInvariant() && remarks == S(f.Remarks) && tas == f.TAS && rfl == f.RFL
                && etd == Etd(f) && eh * 60 + em == (int)f.EET.TotalMinutes;
            if (same) { return Result.Good("Flight plan for " + f.Callsign + " is already as sent - nothing to change"); }

            string atd = f.ATD > DateTime.MinValue.AddDays(2) ? f.ATD.ToString("HHmm", ci) : "";
            FDRParseException[] errs = FDP2.TryModifyFDR(f, f.Callsign, rules, dep, des, route, remarks, f.AircraftCount.ToString(ci),
                type, wake, newEquip, S(f.AircraftSurvEquip), tas.ToString(ci), rfl.ToString(ci), etd, eet, atd, alt);
            if (errs != null && errs.Length > 0)
            {
                return Result.Fail("vatSys refused the change: " + string.Join("; ", errs.Select(e => e.Message).Distinct()));
            }
            return Result.Good(Sent(f, "Flight plan for " + f.Callsign + " amended"));
        }

        public static Result SetRoute(FDR f, string want)
        {
            if (!f.IsTrackedByMe)
            {
                return Result.Fail("Track " + f.Callsign + " first - only the tracking controller can change its route in vatSys");
            }
            string have = Route(f);
            string next = RouteSplice.Splice(have, want);
            if (next.Length == 0)
            {
                return Result.Fail("The route in vatSys (or the new one) has no oceanic part to replace, so " + f.Callsign + "'s route was left as it is");
            }
            if (string.Equals(next, have, StringComparison.OrdinalIgnoreCase))
            {
                return Result.Good("Route for " + f.Callsign + " is already as sent - nothing to change");
            }
            FDP2.ModifyRoute(f, next);
            return Result.Good(Sent(f, "Route for " + f.Callsign + " amended"));
        }
    }
}
