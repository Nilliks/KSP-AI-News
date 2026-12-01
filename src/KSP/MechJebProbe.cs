using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using KerbalNews;

namespace KerbalNews.KSP
{
    /// <summary>
    /// Reads MechJeb for the engineering team, by reflection so there is no dependency on it: which MechJeb unit is doing
    /// the thinking, which of its autopilots are switched on, their targets, and the lines MechJeb writes to the game log.
    /// MechJeb steers the craft's control point, so the team is told that in the same breath.
    /// </summary>
    public static class MechJebProbe
    {
        const int KeepLines = 40;
        static readonly List<string> lines = new List<string>();
        static readonly object gate = new object();
        static bool hooked;

        /// <summary>Starts keeping MechJeb's log lines. Safe to call every frame.</summary>
        public static void Hook()
        {
            if (hooked) return;
            hooked = true;
            try { Application.logMessageReceivedThreaded += OnLog; }
            catch (Exception e) { Debug.LogWarning("[KerbalNews] MechJeb log tap: " + e.Message); }
        }

        static void OnLog(string condition, string stackTrace, LogType type)
        {
            if (string.IsNullOrEmpty(condition) || condition.Length > 600) return;
            if (condition.IndexOf("MechJeb", StringComparison.OrdinalIgnoreCase) < 0 && condition.IndexOf("MuMech", StringComparison.Ordinal) < 0) return;
            if (condition.StartsWith("[KerbalNews]", StringComparison.Ordinal)) return;
            // Part and module loading chatter says nothing about a flight.
            if (condition.StartsWith("PartLoader", StringComparison.Ordinal) || condition.StartsWith("[ModuleManager]", StringComparison.Ordinal) || condition.Contains("AssemblyLoader") || condition.Contains("Load(") || condition.Contains("Config(")) return;
            string line = (type == LogType.Error || type == LogType.Exception ? "ERROR " : type == LogType.Warning ? "warning " : "") + condition.Replace('\n', ' ').Replace('\r', ' ').Trim();
            if (line.Length > 220) line = line.Substring(0, 220) + "...";
            lock (gate)
            {
                // The same line over and over (a per-frame complaint) is kept once with a count.
                if (lines.Count > 0 && lines[lines.Count - 1].StartsWith(line, StringComparison.Ordinal)) { if (!lines[lines.Count - 1].EndsWith(" (repeated)")) lines[lines.Count - 1] = line + " (repeated)"; return; }
                lines.Add(line);
                if (lines.Count > KeepLines) lines.RemoveAt(0);
            }
        }

        // ------------------------------------------------------------ live state

        static readonly Dictionary<Type, bool> coreTypes = new Dictionary<Type, bool>();
        static bool IsCore(PartModule m)
        {
            var type = m.GetType();
            bool yes;
            if (coreTypes.TryGetValue(type, out yes)) return yes;
            for (var t = type; t != null && !yes; t = t.BaseType) yes = t.Name == "MechJebCore";
            coreTypes[type] = yes;
            return yes;
        }

        // Readings taken moments apart (the recorder and a question to the team in the same second) share one read.
        const float ShareSeconds = 1f;
        static uint lastVessel; static float lastAt = -100; static int lastParts;
        static List<string> lastLines = new List<string>(); static string lastBrief = "";

        static double Val(object o, string name) { return CraftReader.Num(CraftReader.Get(o, name), "Val"); }
        static bool On(object module) { object e = CraftReader.Get(module, "Enabled"); return e is bool && (bool)e; }
        static string Short(object module) { return module == null ? "" : Words(module.GetType().Name.Replace("MechJebModule", "")); }
        static string Words(string camel) { return System.Text.RegularExpressions.Regex.Replace(camel ?? "", "(?<=[a-z])(?=[A-Z])", " ").Trim(); }
        static string Title(Part p) { return p != null && p.partInfo != null ? CraftReader.Clean(p.partInfo.title) : "an unknown part"; }

        /// <summary>Who has switched a MechJeb controller on (its user pool), as short names.</summary>
        static string Users(object controller)
        {
            var pool = CraftReader.Get(controller, "Users") as IEnumerable;
            if (pool == null) return "";
            var names = new List<string>();
            foreach (var u in pool) { string n = u is string ? (string)u : Short(u); if (n != "" && !names.Contains(n)) names.Add(n); }
            return string.Join(", ", names.ToArray());
        }

        /// <summary>
        /// Fills the snapshot with what MechJeb says about itself on this craft. Leaves it empty when MechJeb is not
        /// installed or the craft carries no MechJeb unit. Every reading is optional: a renamed member only drops its line.
        /// </summary>
        public static void Read(EngSnapshot s, Vessel v)
        {
            if (s == null || v == null || v.parts == null) return;
            if (CraftReader.FindType("MuMech.MechJebCore") == null) return;
            float now = Time.realtimeSinceStartup;
            if (v.persistentId == lastVessel && v.parts.Count == lastParts && now - lastAt >= 0 && now - lastAt < ShareSeconds)
            {
                s.MechJeb.AddRange(lastLines); s.MechJebBrief = lastBrief;
                if (lastLines.Count > 0) s.MechJebLog = Log();
                return;
            }
            lastVessel = v.persistentId; lastParts = v.parts.Count; lastAt = now; lastLines = new List<string>(); lastBrief = "";
            var units = new List<PartModule>();
            foreach (var p in v.parts)
            {
                if (p == null || p.Modules == null) continue;
                foreach (PartModule m in p.Modules) if (m != null && IsCore(m)) units.Add(m);
            }
            if (units.Count == 0) return;
            object core = null;
            try { core = CraftReader.Call(CraftReader.FindType("MuMech.VesselExtensions"), "GetMasterMechJeb", v); } catch { }
            if (core == null) core = units.FirstOrDefault(u => CraftReader.Bool(u, "running")) ?? units[0];
            var corePart = core is PartModule ? ((PartModule)core).part : null;
            var controlPart = CraftReader.Call(v, "GetReferenceTransformPart") as Part;
            var brief = new List<string>();
            var L = s.MechJeb;

            string version = CraftReader.Str(core, "version");
            L.Add(units.Count + " MechJeb unit" + (units.Count == 1 ? "" : "s") + " aboard" + (version != "" ? " (MechJeb " + version + ")" : "") + ". Only one does the thinking at a time: right now the one in " + Title(corePart)
                + (units.Count > 1 ? ". The others are idle spares that take over only when their own craft separates" : ""));
            // The point that matters: MechJeb steers the control point, wherever its own box sits.
            string from = controlPart != null ? Title(controlPart) : s.ControlFrom;
            bool own = controlPart != null && corePart != null && controlPart == corePart;
            L.Add("MechJeb steers the craft by its CONTROL POINT, not by where the thinking unit sits. Control point now: " + from
                + (own ? " (the same part as the thinking unit)" : "") + (s.ControlTilt >= 0 && s.ControlFrom != "" ? ", facing " + s.ControlTilt.ToString("0") + "° away from the thrust" : ""));
            if (s.ControlTilt > CraftChecks.TiltLimit && s.ControlFrom != "")
                L.Add("! MechJeb believes \"forward\" is the way " + from + " faces, which is " + s.ControlTilt.ToString("0") + "° off the way the engines push. Every heading and pitch it flies is wrong by that much: an ascent turns the wrong way and cannot hold its course. Fix: right-click a pod, core or MechJeb case that faces along the rocket and choose Control From Here before launch");
            try
            {
                // MechJeb's own measure of the same thing.
                object vs = CraftReader.Get(core, "VesselState");
                var f = CraftReader.Vec(CraftReader.Get(vs, "forward")); var t = CraftReader.Vec(CraftReader.Get(vs, "thrustForward"));
                if (f != null && t != null)
                {
                    double fl = Math.Sqrt(f[0] * f[0] + f[1] * f[1] + f[2] * f[2]), tl = Math.Sqrt(t[0] * t[0] + t[1] * t[1] + t[2] * t[2]);
                    if (fl > 1e-6 && tl > 1e-6)
                    {
                        double a = Math.Acos(Math.Max(-1, Math.Min(1, (f[0] * t[0] + f[1] * t[1] + f[2] * t[2]) / (fl * tl)))) * 180 / Math.PI;
                        L.Add("MechJeb's own readings: nose heading " + CraftReader.Num(vs, "currentHeading").ToString("0") + "°, pitch " + CraftReader.Num(vs, "currentPitch").ToString("0") + "°, roll " + CraftReader.Num(vs, "currentRoll").ToString("0")
                            + "°; it measures its \"forward\" " + a.ToString("0") + "° away from its thrust direction");
                    }
                }
            }
            catch { }

            try
            {
                object asc = CraftReader.Get(core, "Ascent"), set = CraftReader.Get(core, "AscentSettings");
                bool on = asc != null && On(asc);
                if (set != null)
                {
                    string target = (Val(set, "DesiredOrbitAltitude") / 1000).ToString("0.#") + " km at " + Val(set, "DesiredInclination").ToString("0.#") + "° inclination, " + CraftReader.Str(set, "AscentType") + " profile, its own autostaging "
                        + (CraftReader.Bool(set, "Autostage") ? "on" : "off");
                    if (on)
                    {
                        string mode = CraftReader.Str(asc, "_mode"), status = CraftReader.Clean(CraftReader.Str(asc, "Status"));
                        string want = "";
                        if (CraftReader.Get(asc, "_desiredHeading") != null) want = "; it is asking for heading " + CraftReader.Num(asc, "_desiredHeading").ToString("0") + "°, pitch " + CraftReader.Num(asc, "_desiredPitch").ToString("0") + "°";
                        L.Add("Ascent Guidance is ENGAGED and flying the craft: target " + target + (mode != "" ? "; phase " + mode : "") + (status != "" ? "; it reports \"" + status + "\"" : "") + want);
                        brief.Add("ascent guidance" + (mode != "" ? " " + mode : "") + " to " + (Val(set, "DesiredOrbitAltitude") / 1000).ToString("0") + " km/" + Val(set, "DesiredInclination").ToString("0") + "°");
                    }
                    else L.Add("Ascent Guidance is off (its window is set to " + target + ")");
                }
            }
            catch { }

            try
            {
                object ass = CraftReader.Call(core, "GetComputerModule", "MechJebModuleSmartASS");
                string target = CraftReader.Str(ass, "target");
                if (ass != null && target != "" && target != "OFF")
                {
                    string extra = target.StartsWith("SURFACE", StringComparison.Ordinal) || CraftReader.Str(ass, "mode") == "SURFACE"
                        ? " (heading " + Val(ass, "srfHdg").ToString("0") + "°, pitch " + Val(ass, "srfPit").ToString("0") + "°, roll " + Val(ass, "srfRol").ToString("0") + "°)" : "";
                    L.Add("Smart A.S.S. is holding " + target.Replace('_', ' ') + " in " + CraftReader.Str(ass, "mode") + " mode" + extra);
                    brief.Add("Smart A.S.S. " + target);
                }
                else if (ass != null) L.Add("Smart A.S.S. is off");
            }
            catch { }

            try
            {
                var others = new List<string>();
                var all = CraftReader.Call(core, "GetComputerModules") as IEnumerable;
                if (all != null)
                    foreach (var m in all)
                    {
                        if (m == null) continue;
                        string n = m.GetType().Name;
                        if (n.Contains("Ascent") || n.Contains("SmartASS")) continue;
                        if (!(n.Contains("Autopilot") || n.Contains("NodeExecutor") || n.Contains("RoverController") || n.Contains("Translatron") || n.Contains("Rendezvous") || n.Contains("Docking") || n.Contains("Landing"))) continue;
                        if (n.Contains("Window") || n.Contains("Guidance") || n.Contains("Predictions") || !On(m)) continue;
                        string name = Short(m);
                        if (n.Contains("NodeExecutor")) name += " (burning the manoeuvre node" + (CraftReader.Bool(m, "Autowarp") ? ", auto-warp on" : "") + ")";
                        if (!others.Contains(name)) others.Add(name);
                    }
                if (others.Count > 0) { L.Add("Other autopilots switched on: " + string.Join(", ", others.ToArray())); brief.AddRange(others.Select(o => o.ToLowerInvariant())); }
            }
            catch { }

            try
            {
                object att = CraftReader.Get(core, "Attitude");
                if (att != null && On(att))
                {
                    string who = Users(att);
                    object err = CraftReader.Get(att, "attitudeError");
                    var refPart = CraftReader.Get(att, "lastReferencePart") as Part;
                    L.Add("MechJeb is steering (attitude control on" + (who != "" ? ", asked for by " + who : "") + "), reference " + CraftReader.Str(att, "attitudeReference").Replace('_', ' ')
                        + (err != null ? ", " + CraftReader.Num(att, "attitudeError").ToString("0") + "° away from where it wants to point" : "")
                        + (refPart != null ? ", steering from " + Title(refPart) : ""));
                    if (brief.Count == 0) brief.Add("steering");
                }
                else if (att != null) L.Add("MechJeb is not steering right now (the pilot or stock SAS has the controls)");
            }
            catch { }

            try
            {
                object thr = CraftReader.Get(core, "Thrust");
                // The throttle controller always lists itself as a user; it only matters when something else asked for it.
                string who = thr != null ? string.Join(", ", Users(thr).Split(new[] { ", " }, StringSplitOptions.RemoveEmptyEntries).Where(u => u != "Thrust Controller").ToArray()) : "";
                if (thr != null && On(thr) && (who != "" || brief.Count > 0))
                {
                    string mode = CraftReader.Str(thr, "Tmode");
                    L.Add("MechJeb has the throttle" + (who != "" ? " (asked for by " + who + ")" : "") + (mode != "" && mode != "OFF" ? ", mode " + mode.Replace('_', ' ') : "")
                        + (CraftReader.Get(thr, "TargetThrottle") != null ? ", asking for " + (CraftReader.Num(thr, "TargetThrottle") * 100).ToString("0") + "%" : ""));
                }
                object stg = CraftReader.Get(core, "Staging");
                if (stg != null && On(stg))
                {
                    L.Add("MechJeb autostaging is ON" + (CraftReader.Get(stg, "AutostageLimit") != null ? " (it stops at stage " + Val(stg, "AutostageLimit").ToString("0") + ")" : "") + ": it fires the next stage by itself when the current one runs dry");
                    brief.Add("autostage");
                }
            }
            catch { }

            if (brief.Count == 0) L.Add("No MechJeb autopilot is switched on: MechJeb is aboard but is not flying the craft");
            s.MechJebBrief = string.Join(", ", brief.ToArray());
            s.MechJebLog = Log();
            lastLines = new List<string>(L); lastBrief = s.MechJebBrief;
        }

        public static List<string> Log() { lock (gate) return new List<string>(lines); }

        /// <summary>Forgets the log lines of the last flight (called when a new flight scene loads).</summary>
        public static void NewFlight() { lock (gate) lines.Clear(); }
    }
}
