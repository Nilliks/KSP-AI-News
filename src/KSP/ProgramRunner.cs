using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace KerbalNews.KSP
{
    /// <summary>
    /// Runs the engineering team's programs on the craft being flown: gathers the readings they test, lets the rule engine
    /// decide, and carries out what fires. Nothing runs while the craft is packed (loading, or on rails in time warp);
    /// the rules are looked at again when it unpacks. Every action and its outcome goes in the work log.
    /// </summary>
    public static class ProgramRunner
    {
        static bool pruned;
        static string lastSkip = "";

        public static void NewScene() { pruned = false; lastSkip = ""; }

        public static void Tick(NewsEngine eng)
        {
            if (!HighLogic.LoadedSceneIsFlight || !FlightGlobals.ready) return;
            var v = FlightGlobals.ActiveVessel;
            if (v == null || eng.State.EngPrograms.Count == 0) return;
            if (!pruned)
            {
                pruned = true;
                if (FlightGlobals.Vessels != null) eng.EngProgramsPrune(new HashSet<string>(FlightGlobals.Vessels.Where(x => x != null).Select(x => x.persistentId.ToString())));
            }
            string id = v.persistentId.ToString(), craft = v.vesselName ?? "";
            if (!eng.EngProgramsWanted(id, craft)) return;
            if (v.packed)
            {
                if (lastSkip != id) { lastSkip = id; WorkLog.Write("program", "programs of " + craft + " are waiting: the craft is packed (loading or on rails)"); }
                return;
            }
            if (lastSkip == id) { lastSkip = ""; WorkLog.Write("program", "programs of " + craft + " are being checked again"); }

            var readings = new Dictionary<string, double>();
            var words = new Dictionary<string, string>();
            try { Read(v, eng.EngProgramResources(id), readings, words); }
            catch (Exception e) { WorkLog.Write("program", "READINGS THREW: " + e.Message); return; }
            var fired = eng.EngProgramsTick(id, craft, v.situation == Vessel.Situations.PRELAUNCH, readings, words, Planetarium.GetUniversalTime());
            foreach (var f in fired)
            {
                var did = new List<string>();
                foreach (var a in f.Actions)
                {
                    string res;
                    try { res = Run(v, a); } catch (Exception e) { res = "failed: " + (e.InnerException ?? e).Message; }
                    WorkLog.Write("program " + f.Program.Id, "  " + a.Do + " (" + a.Text + ") -> " + res);
                    f.Program.LastNote = (f.Rising ? "fired" : "stopped holding") + ": " + a.Text + " (" + res + ")";
                    if (a.Do != "message") did.Add(a.Text + (res.StartsWith("done") ? "" : " (" + res + ")"));
                }
                if (did.Count > 0)
                    try { ScreenMessages.PostScreenMessage("<color=#ffd27f>Engineering program \"" + f.Program.Name + "\":</color> " + string.Join(", ", did.ToArray()), 5f, ScreenMessageStyle.UPPER_CENTER); } catch { }
            }
        }

        static void Read(Vessel v, List<string> resources, Dictionary<string, double> r, Dictionary<string, string> w)
        {
            r["radar"] = v.radarAltitude; r["altitude"] = v.altitude; r["speed"] = v.srfSpeed; r["orbitspeed"] = v.obt_speed; r["vspeed"] = v.verticalSpeed;
            r["missiontime"] = v.missionTime; r["gforce"] = v.geeForce; r["q"] = v.dynamicPressurekPa; r["stage"] = v.currentStage;
            if (v.ctrlState != null) r["throttle"] = v.ctrlState.mainThrottle * 100;
            if (v.orbit != null)
            {
                r["apoapsis"] = v.orbit.ApA; r["periapsis"] = v.orbit.PeA;
                r["timetoap"] = CraftReader.Num(v.orbit, "timeToAp", double.NaN); r["timetope"] = CraftReader.Num(v.orbit, "timeToPe", double.NaN);
            }
            string sit = v.situation.ToString().ToLowerInvariant().Replace("_", "");
            w["situation"] = sit == "docked" ? "orbiting" : sit;
            w["body"] = v.mainBody != null ? CraftReader.Str(v.mainBody, "bodyName") : "";
            var want = new HashSet<string>(resources ?? new List<string>()) { CraftSheet.EC };
            var have = new Dictionary<string, double[]>();
            if (v.parts != null)
                foreach (var p in v.parts)
                {
                    if (p == null || p.Resources == null) continue;
                    foreach (PartResource res in p.Resources)
                    {
                        if (res == null || !want.Contains(res.resourceName)) continue;
                        double[] t;
                        if (!have.TryGetValue(res.resourceName, out t)) have[res.resourceName] = t = new double[2];
                        t[0] += res.amount; t[1] += res.maxAmount;
                    }
                }
            foreach (var kv in have) r[kv.Key == CraftSheet.EC ? "ec" : "res:" + kv.Key] = kv.Value[1] > 0 ? kv.Value[0] / kv.Value[1] * 100 : 0;
            foreach (var name in want) { string key = name == CraftSheet.EC ? "ec" : "res:" + name; if (!r.ContainsKey(key)) r[key] = 0; }
        }

        static object GroupValue(string name)
        {
            var gt = CraftReader.FindType("KSPActionGroup");
            return gt == null ? null : Enum.Parse(gt, name);
        }

        /// <summary>Carries out one program action on the vessel and says what happened.</summary>
        public static string Run(Vessel v, ProgAction a)
        {
            switch (a.Do)
            {
                case "group":
                {
                    object g = GroupValue(a.Arg("group")), ag = CraftReader.Get(v, "ActionGroups");
                    if (g == null || ag == null) return "failed: the action groups could not be reached";
                    string state = a.Arg("state", "on");
                    if (state == "toggle") CraftReader.Call(ag, "ToggleGroup", g); else CraftReader.Call(ag, "SetGroup", g, state == "on");
                    object now = CraftReader.Call(ag, "get_Item", g);
                    return "done (the group now reads " + (now is bool ? ((bool)now ? "on" : "off") : "?") + ")";
                }
                case "action":
                {
                    var pt = CraftReader.FindType("KSPActionParam"); var tt = CraftReader.FindType("KSPActionType");
                    if (pt == null || tt == null) return "failed: the game's action types could not be found";
                    object param = Activator.CreateInstance(pt, GroupValue("None"), Enum.Parse(tt, a.Arg("state") == "off" ? "Deactivate" : "Activate"));
                    int n = 0;
                    foreach (var p in Parts(v, a.Arg("part")))
                        foreach (var act in WorkShop.ActionsOf(p, a.Arg("module")).Where(x => CraftReader.Str(x, "name") == a.Arg("actionname")))
                        { CraftReader.Call(act, "Invoke", param); n++; }
                    return n > 0 ? "done on " + n + " part(s)" : "failed: no " + a.Arg("part") + " with that action is on the craft now";
                }
                case "set":
                {
                    int n = 0;
                    foreach (var p in Parts(v, a.Arg("part")))
                        foreach (var host in WorkShop.Hosts(p, a.Arg("module")))
                        {
                            var field = WorkShop.FieldOf(host, a.Arg("field"));
                            if (field == null) continue;
                            object old = CraftReader.Call(field, "GetValue", host), want;
                            string kind = a.Arg("kind"), value = a.Arg("value");
                            if (kind == "range") want = double.Parse(value, System.Globalization.CultureInfo.InvariantCulture);
                            else if (kind == "toggle") want = value == "on";
                            else
                            {
                                object ui = CraftReader.Get(field, "uiControlFlight");
                                var options = CraftReader.Get(ui, "options") as string[]; var display = CraftReader.Get(ui, "display") as string[];
                                var shown = display != null && options != null && display.Length == options.Length ? display : options;
                                int at = shown == null ? -1 : Array.FindIndex(shown, x => CraftReader.Clean(x) == value);
                                if (at < 0) continue;
                                want = old is int ? (object)at : options[at];
                            }
                            WorkShop.WriteField(field, host, want, false);
                            n++;
                            break;
                        }
                    return n > 0 ? "done on " + n + " part(s)" : "failed: no " + a.Arg("part") + " with that setting is on the craft now";
                }
                case "throttle":
                {
                    float t = (float)(double.Parse(a.Arg("value", "0"), System.Globalization.CultureInfo.InvariantCulture) / 100);
                    if (FlightInputHandler.state != null) FlightInputHandler.state.mainThrottle = t;
                    if (v.ctrlState != null) v.ctrlState.mainThrottle = t;
                    return "done";
                }
                case "stage":
                    global::KSP.UI.Screens.StageManager.ActivateNextStage();
                    return "done (stage is now " + v.currentStage + ")";
                case "sas":
                {
                    object ag = CraftReader.Get(v, "ActionGroups"), sas = GroupValue("SAS");
                    if (ag != null && sas != null) CraftReader.Call(ag, "SetGroup", sas, true);
                    var mt = CraftReader.FindType("VesselAutopilot+AutopilotMode");
                    if (mt == null || v.Autopilot == null) return "failed: the autopilot could not be reached";
                    object mode = Enum.Parse(mt, a.Arg("mode"));
                    object can = CraftReader.Call(v.Autopilot, "CanSetMode", mode);
                    if (can is bool && !(bool)can) return "failed: this craft's SAS cannot hold " + a.Arg("mode").ToLowerInvariant() + " (pilot or probe core level)";
                    CraftReader.Call(v.Autopilot, "SetMode", mode);
                    return "done";
                }
                case "message":
                    ScreenMessages.PostScreenMessage("<color=#ffd27f>Engineering:</color> " + a.Arg("text"), 6f, ScreenMessageStyle.UPPER_CENTER);
                    return "done";
                default: return "failed: the runner does not know \"" + a.Do + "\"";
            }
        }

        static IEnumerable<Part> Parts(Vessel v, string title)
        {
            if (v.parts == null) yield break;
            foreach (var p in v.parts) if (p != null && WorkShop.NameOf(p) == title) yield return p;
        }
    }
}
