using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UnityEngine;

namespace KerbalNews.KSP
{
    /// <summary>
    /// The craft in the save as the engineering team sees them (name, type, where), and the one change the workshop makes
    /// to them from anywhere: a new name. Debris, flags, asteroids and kerbals on EVA are left out.
    /// </summary>
    static class FleetNames
    {
        static bool Skip(VesselType t)
        {
            return t == VesselType.Debris || t == VesselType.SpaceObject || t == VesselType.Flag || t == VesselType.EVA || t == VesselType.Unknown
                || t == VesselType.DeployedScienceController || t == VesselType.DeployedSciencePart || t == VesselType.DroppedPart || t == VesselType.DeployedGroundPart;
        }

        static string Km(double m) { return (m / 1000).ToString(Math.Abs(m) < 100000 ? "0.#" : "#,0", CultureInfo.InvariantCulture); }

        static string Where(string situation, string body, double ap, double pe, double inc, bool orbit)
        {
            string s = situation.ToLowerInvariant().Replace('_', ' ');
            string where = s == "orbiting" ? "orbiting " + body : s == "landed" || s == "splashed" || s == "prelaunch" ? s + " on " + body : s + " at " + body;
            if (orbit && (s == "orbiting" || s == "escaping" || s == "sub orbital") && pe > -1e9 && ap > -1e9 && ap < 1e13)
                where += ", " + Km(pe) + " by " + Km(ap) + " km, inclined " + inc.ToString("0.#", CultureInfo.InvariantCulture) + "°";
            return where;
        }

        /// <summary>Fills the fleet list, in the same order every time (by the game's own lasting id).</summary>
        public static void Fill(EngSnapshot s)
        {
            var list = new List<KeyValuePair<uint, EngVessel>>();
            var live = FlightGlobals.Vessels;
            var active = HighLogic.LoadedSceneIsFlight ? FlightGlobals.ActiveVessel : null;
            if (live != null && live.Count > 0)
            {
                foreach (var v in live)
                {
                    if (v == null || Skip(v.vesselType)) continue;
                    string body = v.mainBody != null ? v.mainBody.bodyName : "";
                    object o = CraftReader.Get(v, "orbit");
                    double ap = CraftReader.Num(o, "ApA", double.NaN), pe = CraftReader.Num(o, "PeA", double.NaN), inc = CraftReader.Num(o, "inclination");
                    list.Add(new KeyValuePair<uint, EngVessel>(v.persistentId, new EngVessel
                    {
                        Id = v.persistentId.ToString(CultureInfo.InvariantCulture), Name = Names.Of(v.vesselName), Type = v.vesselType.ToString().ToLowerInvariant(),
                        Where = Where(v.situation.ToString(), body, ap, pe, inc, !double.IsNaN(ap) && !double.IsNaN(pe)), Current = active != null && v == active,
                    }));
                }
            }
            else
            {
                var fs = HighLogic.CurrentGame != null ? HighLogic.CurrentGame.flightState : null;
                if (fs != null && fs.protoVessels != null)
                    foreach (var pv in fs.protoVessels)
                    {
                        if (pv == null || Skip(pv.vesselType)) continue;
                        string body = ""; double ap = 0, pe = 0, inc = 0; bool orbit = false;
                        object os = pv.orbitSnapShot;
                        int bi = os != null ? (int)CraftReader.Num(os, "ReferenceBodyIndex", -1) : -1;
                        if (bi >= 0 && FlightGlobals.Bodies != null && bi < FlightGlobals.Bodies.Count)
                        {
                            var b = FlightGlobals.Bodies[bi];
                            body = b.bodyName;
                            double sma = CraftReader.Num(os, "semiMajorAxis"), ecc = CraftReader.Num(os, "eccentricity"), r = CraftReader.Num(b, "Radius");
                            inc = CraftReader.Num(os, "inclination");
                            if (sma > 0 && ecc < 1 && r > 0) { ap = sma * (1 + ecc) - r; pe = sma * (1 - ecc) - r; orbit = true; }
                        }
                        list.Add(new KeyValuePair<uint, EngVessel>(pv.persistentId, new EngVessel
                        {
                            Id = pv.persistentId.ToString(CultureInfo.InvariantCulture), Name = Names.Of(pv.vesselName), Type = pv.vesselType.ToString().ToLowerInvariant(),
                            Where = Where(pv.situation.ToString(), body, ap, pe, inc, orbit),
                        }));
                    }
            }
            s.Fleet.Clear();
            if (HighLogic.LoadedScene == GameScenes.EDITOR && EditorLogic.fetch != null && EditorLogic.fetch.ship != null)
                s.Fleet.Add(new EngVessel { Id = "editor", Name = Names.Of(EditorLogic.fetch.ship.shipName ?? ""), Type = "design", Where = "in the builder", Current = true });
            s.Fleet.AddRange(list.OrderBy(x => x.Key).Select(x => x.Value));
        }

        /// <summary>Gives the craft with that id a new name. "" when done (was = the old name), otherwise why not.</summary>
        public static string Rename(string id, string to, out string was)
        {
            was = "";
            if (id == "editor")
            {
                var ed = EditorLogic.fetch;
                if (HighLogic.LoadedScene != GameScenes.EDITOR || ed == null || ed.ship == null) return "the design is no longer open in the builder";
                was = ed.ship.shipName ?? "";
                ed.ship.shipName = to;
                object field = CraftReader.Get(ed, "shipNameField");
                if (field != null) WorkShop.Set(field, "text", to);
                return "";
            }
            uint pid;
            if (!uint.TryParse(id, NumberStyles.Integer, CultureInfo.InvariantCulture, out pid)) return "the craft's id could not be read";
            bool found = false;
            if (FlightGlobals.Vessels != null)
                foreach (var v in FlightGlobals.Vessels)
                {
                    if (v == null || v.persistentId != pid) continue;
                    found = true;
                    was = v.vesselName ?? "";
                    v.vesselName = to;
                    object proto = CraftReader.Get(v, "protoVessel");
                    if (proto != null) WorkShop.Set(proto, "vesselName", to);
                    // Tell the game and the other add-ons (map labels, the tracking list, CommNet).
                    try
                    {
                        object ev = CraftReader.Static(typeof(GameEvents), "onVesselRename");
                        if (ev != null)
                        {
                            var argType = ev.GetType().GetGenericArguments().FirstOrDefault();
                            if (argType != null) CraftReader.Call(ev, "Fire", Activator.CreateInstance(argType, v, was, to));
                        }
                    }
                    catch (Exception e) { WorkLog.Write("workshop", "  the rename event threw: " + (e.InnerException ?? e).Message); }
                    break;
                }
            // The copy the save is written from (the only copy there is while in the builder).
            var fs = HighLogic.CurrentGame != null ? HighLogic.CurrentGame.flightState : null;
            if (fs != null && fs.protoVessels != null)
                foreach (var pv in fs.protoVessels)
                    if (pv != null && pv.persistentId == pid) { if (!found) was = pv.vesselName ?? ""; found = true; pv.vesselName = to; }
            return found ? "" : "that craft is no longer in the save";
        }

        /// <summary>What the craft with that id is called now, or null.</summary>
        public static string NameOf(string id)
        {
            if (id == "editor") return EditorLogic.fetch != null && EditorLogic.fetch.ship != null ? EditorLogic.fetch.ship.shipName : null;
            uint pid;
            if (!uint.TryParse(id, NumberStyles.Integer, CultureInfo.InvariantCulture, out pid)) return null;
            if (FlightGlobals.Vessels != null) foreach (var v in FlightGlobals.Vessels) if (v != null && v.persistentId == pid) return v.vesselName;
            var fs = HighLogic.CurrentGame != null ? HighLogic.CurrentGame.flightState : null;
            if (fs != null && fs.protoVessels != null) foreach (var pv in fs.protoVessels) if (pv != null && pv.persistentId == pid) return pv.vesselName;
            return null;
        }
    }
}
