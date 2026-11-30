using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace KerbalNews.KSP
{
    /// <summary>
    /// Reads what the engineering team can see: the craft in flight or in the editor, its orbit, target and the game's own
    /// delta-v readout. Called when the director sends a message or opens the page, never every frame.
    /// </summary>
    static class EngineeringCapture
    {
        public static EngSnapshot Snapshot() { return Snapshot(true); }

        /// <summary><paramref name="sheet"/> false skips the full parts reading: the flight recorder samples every few
        /// seconds and only needs the numbers.</summary>
        public static EngSnapshot Snapshot(bool sheet)
        {
            string was = Crumb.Enter(sheet ? "craft reading" : "flight numbers");
            try
            {
                var s = SnapshotInner(sheet);
                // Every craft in the save, for renaming: only with the full reading, never on the flight recorder's samples.
                if (sheet && s != null) try { FleetNames.Fill(s); } catch (Exception e) { Debug.LogWarning("[KerbalNews] Fleet list: " + e.Message); }
                return s;
            }
            finally { Crumb.Exit(was); }
        }

        static EngSnapshot SnapshotInner(bool sheet)
        {
            var s = new EngSnapshot();
            s.StockSystem = IsStock();
            if (sheet) { try { s.Bodies = BodyList(); } catch (Exception e) { Debug.LogWarning("[KerbalNews] Bodies: " + e.Message); } }
            var scene = HighLogic.LoadedScene;
            if (scene == GameScenes.EDITOR) { Editor(s, sheet); if (sheet) EngineeringExtras.Fill(s); return s; }
            if (scene == GameScenes.FLIGHT && FlightGlobals.ActiveVessel != null)
            {
                Flight(s, FlightGlobals.ActiveVessel, sheet);
                if (sheet) { EngineeringExtras.Fill(s); s.RadarAlt = CraftReader.Num(FlightGlobals.ActiveVessel, "radarAltitude", -1); }
                return s;
            }
            s.Scene = scene == GameScenes.TRACKSTATION ? "tracking" : "spacecenter";
            if (sheet) EngineeringExtras.Fill(s);
            Fleet(s);
            return s;
        }

        static bool IsStock()
        {
            var bodies = FlightGlobals.Bodies;
            if (bodies == null) return true;
            var kerbin = bodies.FirstOrDefault(b => b != null && b.bodyName == "Kerbin");
            return kerbin != null && Math.Abs(kerbin.Radius - 600000) < 1 && bodies.Any(b => b != null && b.bodyName == "Duna");
        }

        // ---- the live craft sheet -------------------------------------------------------------
        // Reading every module of every part is too much to do on each page redraw, so the sheet is kept until the
        // craft changes: the editor says so itself, and a part count or stage change (or a few seconds) catches the rest.
        static CraftSheet cached;
        static string cachedKey = "";
        static bool editorDirty = true, hooked;
        static List<EngBody> bodies;
        static int bodiesFor = -1;
        const float EditorMaxAge = 6f, FlightMaxAge = 8f;

        static List<EngBody> BodyList()
        {
            int n = FlightGlobals.Bodies != null ? FlightGlobals.Bodies.Count : 0;
            if (bodies == null || bodiesFor != n) { bodies = CraftReader.Bodies(); bodiesFor = n; }
            return bodies;
        }

        /// <summary>The game's events read the handler's owner, so the handler has to be an instance method, not a static one.</summary>
        sealed class EditorWatch { public void OnShipModified(ShipConstruct ship) { editorDirty = true; } }
        static EditorWatch watch;

        static void Hook()
        {
            if (hooked) return;
            hooked = true;
            try { watch = new EditorWatch(); GameEvents.onEditorShipModified.Add(watch.OnShipModified); }
            catch (Exception e) { Debug.LogWarning("[KerbalNews] Editor hook: " + e.Message); }
        }

        /// <summary>Forgets the cached craft sheet (the workshop has just changed the craft).</summary>
        public static void Invalidate() { cached = null; }

        static CraftSheet Sheet(IList<Part> parts, Part root, bool flying, string key, bool dirty, float maxAge)
        {
            if (cached != null && cachedKey == key && !dirty && Time.realtimeSinceStartup - cached.BuiltAt < maxAge) return cached;
            cached = Crumb.Run("parts sheet", () => CraftReader.Read(parts, root, flying));
            cachedKey = key;
            try
            {
                bool sph = !flying && EditorDriver.editorFacility == EditorFacility.SPH;
                object ship = !flying && EditorLogic.fetch != null ? EditorLogic.fetch.ship : null;
                CraftReader.Facts(cached, ship, sph);
            }
            catch (Exception e) { Debug.LogWarning("[KerbalNews] Craft facts: " + e.Message); }
            ModProbe.Fill(cached);
            return cached;
        }

        static void Editor(EngSnapshot s, bool sheet)
        {
            s.Scene = EditorDriver.editorFacility == EditorFacility.SPH ? "sph" : "vab";
            var ship = EditorLogic.fetch != null ? EditorLogic.fetch.ship : null;
            if (ship == null || ship.parts == null || ship.parts.Count == 0) { s.Situation = "nothing on the floor yet"; return; }
            s.Vessel = string.IsNullOrEmpty(ship.shipName) ? "Untitled craft" : ship.shipName;
            s.Situation = "being built in the " + (s.Scene == "sph" ? "SPH" : "VAB");
            s.Parts = ship.parts.Count;
            double mass = 0; int cap = 0;
            foreach (var p in ship.parts) { if (p == null) continue; mass += p.mass + p.GetResourceMass(); cap += p.CrewCapacity; }
            s.Mass = mass; s.CrewCapacity = cap;
            Parts(s, ship.parts);
            Home(s);
            Stages(s, ship.vesselDeltaV, false);
            if (sheet)
            {
                Hook();
                try
                {
                    s.Sheet = Sheet(ship.parts, ship.parts[0], false, "editor|" + ship.parts.Count, editorDirty, EditorMaxAge);
                    editorDirty = false;
                }
                catch (Exception e) { Debug.LogWarning("[KerbalNews] Craft sheet: " + e); }
            }
        }

        static void Home(EngSnapshot s)
        {
            var home = FlightGlobals.GetHomeBody();
            if (home != null) Body(s, home);
        }

        static void Body(EngSnapshot s, CelestialBody b)
        {
            s.Body = b.bodyName;
            s.BodyMu = b.gravParameter;
            s.BodyRadius = b.Radius;
            s.BodyGravity = b.GeeASL * 9.80665;
            s.BodyAtmosphere = b.atmosphere ? b.atmosphereDepth : 0;
            s.BodySoi = double.IsInfinity(b.sphereOfInfluence) ? 0 : b.sphereOfInfluence;
        }

        static void Flight(EngSnapshot s, Vessel v, bool sheet)
        {
            s.Scene = MapView.MapIsEnabled ? "map" : "flight";
            s.Vessel = Names.Of(v);
            s.VesselId = v.persistentId.ToString();   // the same id the event collector uses
            s.VerticalSpeed = v.verticalSpeed; s.GForce = v.geeForce;
            if (v.ctrlState != null) s.Throttle = v.ctrlState.mainThrottle;
            Parts(s, v.parts);
            s.Parts = v.parts != null ? v.parts.Count : 0;
            s.Mass = v.GetTotalMass();
            s.Crew = v.GetCrewCount(); s.CrewCapacity = v.GetCrewCapacity();
            s.CurrentStage = v.currentStage;
            s.Altitude = v.altitude;
            // Surface speed near the ground and in the air (orbital speed on the pad is just Kerbin's spin); orbital speed in space.
            bool atmo = v.mainBody != null && v.mainBody.atmosphere && v.altitude < v.mainBody.atmosphereDepth;
            s.Speed = atmo || v.situation == Vessel.Situations.LANDED || v.situation == Vessel.Situations.SPLASHED || v.situation == Vessel.Situations.PRELAUNCH ? v.srfSpeed : v.obt_speed;
            if (v.mainBody != null) { Body(s, v.mainBody); s.Situation = Situation(v); }
            try { ControlPoint(s, v); } catch { }
            try { MechJebProbe.Hook(); MechJebProbe.Read(s, v); } catch (Exception e) { Debug.LogWarning("[KerbalNews] MechJeb read: " + e.Message); }
            var o = v.orbit;
            if (o != null && v.situation != Vessel.Situations.LANDED && v.situation != Vessel.Situations.SPLASHED && v.situation != Vessel.Situations.PRELAUNCH)
            {
                s.HasOrbit = true;
                s.ApA = o.ApA; s.PeA = o.PeA; s.Inclination = o.inclination; s.Eccentricity = o.eccentricity;
                s.Period = o.eccentricity < 1 ? o.period : 0; s.Sma = o.semiMajorAxis;
            }
            Target(s, v);
            Stages(s, v.VesselDeltaV, true);
            Node(s, v);
            if (sheet && v.parts != null && v.parts.Count > 0)
            {
                try { s.Sheet = Sheet(v.parts, v.rootPart, true, "flight|" + v.persistentId + "|" + v.parts.Count + "|" + v.currentStage, false, FlightMaxAge); }
                catch (Exception e) { Debug.LogWarning("[KerbalNews] Craft sheet: " + e); }
                // Which part the craft is steered from can change with one click, so it is read every time.
                try { CraftReader.Control(s.Sheet, v.parts, v.rootPart, v); } catch { }
            }
        }

        /// <summary>
        /// The part the craft is steered from and how far it faces from the way the burning engines push (all engines when
        /// none is lit). Cheap enough for the flight recorder: no craft sheet is needed.
        /// </summary>
        static void ControlPoint(EngSnapshot s, Vessel v)
        {
            object rt = CraftReader.Get(v, "ReferenceTransform");
            var up = CraftReader.Vec(CraftReader.Get(rt, "up"));
            if (up == null || v.parts == null) return;
            double[] lit = new double[3], all = new double[3];
            foreach (var p in v.parts)
            {
                if (p == null || p.Modules == null) continue;
                foreach (PartModule m in p.Modules)
                {
                    if (m == null || CraftReader.KindOfType(m.GetType()) != "engine") continue;
                    var tts = CraftReader.Get(m, "thrustTransforms") as System.Collections.IEnumerable;
                    if (tts == null) continue;
                    double thrust = Math.Max(1, CraftReader.Num(m, "maxThrust"));
                    object on = CraftReader.Get(m, "EngineIgnited");
                    bool burning = on is bool && (bool)on;
                    foreach (var tt in tts)
                    {
                        var d = CraftReader.Vec(CraftReader.Get(tt, "forward"));
                        if (d == null) continue;
                        for (int i = 0; i < 3; i++) { all[i] -= d[i] * thrust; if (burning) lit[i] -= d[i] * thrust; }
                    }
                }
            }
            var f = lit[0] * lit[0] + lit[1] * lit[1] + lit[2] * lit[2] > 1e-6 ? lit : all;
            double fl = Math.Sqrt(f[0] * f[0] + f[1] * f[1] + f[2] * f[2]), ul = Math.Sqrt(up[0] * up[0] + up[1] * up[1] + up[2] * up[2]);
            if (fl < 1e-6 || ul < 1e-6) return;
            double dot = (f[0] * up[0] + f[1] * up[1] + f[2] * up[2]) / (fl * ul);
            s.ControlTilt = Math.Acos(Math.Max(-1, Math.Min(1, dot))) * 180 / Math.PI;
            var at = CraftReader.Call(v, "GetReferenceTransformPart") as Part;
            s.ControlFrom = at != null && at.partInfo != null ? CraftReader.Clean(at.partInfo.title) : "an unknown part";
        }

        /// <summary>Counts part modules and resource capacity for the design review.</summary>
        static void Parts(EngSnapshot s, List<Part> parts)
        {
            if (parts == null) return;
            foreach (var p in parts)
            {
                if (p == null) continue;
                if (p.Modules != null)
                    foreach (PartModule m in p.Modules)
                    {
                        if (m == null || string.IsNullOrEmpty(m.moduleName)) continue;
                        int c; s.Modules.TryGetValue(m.moduleName, out c); s.Modules[m.moduleName] = c + 1;
                    }
                if (p.Resources != null)
                    foreach (var r in p.Resources)
                    {
                        if (r == null || string.IsNullOrEmpty(r.resourceName)) continue;
                        double c; s.ResourceMax.TryGetValue(r.resourceName, out c); s.ResourceMax[r.resourceName] = c + r.maxAmount;
                    }
            }
        }

        static void Node(EngSnapshot s, Vessel v)
        {
            var solver = v.patchedConicSolver;
            if (solver == null || solver.maneuverNodes == null || solver.maneuverNodes.Count == 0) return;
            var n = solver.maneuverNodes[0];
            if (n == null) return;
            var dv = n.DeltaV;   // x radial (out), y normal, z prograde
            var e = new EngNode { Radial = dv.x, Normal = dv.y, Prograde = dv.z, Dv = dv.magnitude, TimeTo = n.UT - Planetarium.GetUniversalTime() };
            var after = n.nextPatch;
            if (after != null && after.referenceBody != null)
            {
                e.AfterBody = after.referenceBody.bodyName;
                e.AfterApA = after.ApA; e.AfterPeA = after.PeA; e.AfterInc = after.inclination;
                e.AfterEscape = after.eccentricity >= 1 || after.patchEndTransition == Orbit.PatchTransitionType.ESCAPE;
                // Follow the patches for an encounter (at most a few).
                var o = after;
                for (int i = 0; i < 4 && o != null; i++)
                {
                    if (o.patchEndTransition == Orbit.PatchTransitionType.ENCOUNTER && o.nextPatch != null && o.nextPatch.referenceBody != null)
                    {
                        e.EncounterBody = o.nextPatch.referenceBody.bodyName;
                        e.EncounterPeA = o.nextPatch.PeA;
                        break;
                    }
                    if (o.patchEndTransition != Orbit.PatchTransitionType.ESCAPE) break;
                    o = o.nextPatch;
                }
            }
            s.Node = e;
        }

        static string Situation(Vessel v)
        {
            string b = v.mainBody.bodyName;
            switch (v.situation)
            {
                case Vessel.Situations.PRELAUNCH: return "on the launch pad";
                case Vessel.Situations.LANDED: return "landed on " + b;
                case Vessel.Situations.SPLASHED: return "splashed down on " + b;
                case Vessel.Situations.FLYING: return "flying in " + b + "'s atmosphere";
                case Vessel.Situations.SUB_ORBITAL: return "suborbital over " + b;
                case Vessel.Situations.ORBITING: return "orbiting " + b;
                case Vessel.Situations.ESCAPING: return "escaping " + b;
                case Vessel.Situations.DOCKED: return "docked, orbiting " + b;
                default: return "near " + b;
            }
        }

        static void Target(EngSnapshot s, Vessel v)
        {
            var t = FlightGlobals.fetch != null ? FlightGlobals.fetch.VesselTarget : null;
            if (t == null || v.orbit == null) return;
            var to = t.GetOrbit();
            s.Target = t.GetName() ?? "";
            double ut = Planetarium.GetUniversalTime();
            var tb = t as CelestialBody;
            if (tb != null) s.Target = tb.bodyName;
            if (to == null) return;
            try { s.TargetDistance = (v.GetWorldPos3D() - to.getPositionAtUT(ut)).magnitude; } catch { }

            // Walk the craft's orbit up until it shares a parent with the target (Kerbin orbit to Mun, or Kerbin's orbit to Duna).
            var mine = v.orbit;
            int hops = 0;
            while (mine != null && to.referenceBody != mine.referenceBody && mine.referenceBody != null && mine.referenceBody.orbit != null && hops < 4)
            { mine = mine.referenceBody.orbit; hops++; }
            if (mine == null || mine.referenceBody != to.referenceBody) return;
            s.Interplanetary = hops > 0;
            s.TransferParent = to.referenceBody.bodyName;
            s.TransferMu = to.referenceBody.gravParameter;
            s.TransferR1 = mine.semiMajorAxis;
            s.TransferR2 = to.semiMajorAxis;
            s.RelInclination = Vector3d.Angle(mine.GetOrbitNormal(), to.GetOrbitNormal());
            s.PhaseAngle = Phase(mine, to, ut);
        }

        /// <summary>Phase angle with the target ahead, 0-360. The angle alone has no sign, so it checks a minute later whether
        /// the gap is closing (target ahead of a faster inner craft) or opening; that avoids any handedness confusion.</summary>
        internal static double Phase(Orbit mine, Orbit target, double ut)
        {
            double a0 = Vector3d.Angle(mine.getRelativePositionAtUT(ut), target.getRelativePositionAtUT(ut));
            double a1 = Vector3d.Angle(mine.getRelativePositionAtUT(ut + 60), target.getRelativePositionAtUT(ut + 60));
            bool inner = mine.semiMajorAxis < target.semiMajorAxis;
            bool closing = a1 < a0;
            // Inner craft: a closing gap means the target is ahead. Outer craft: a closing gap means it is behind.
            bool ahead = inner ? closing : !closing;
            return ahead ? a0 : 360 - a0;
        }

        static void Stages(EngSnapshot s, VesselDeltaV dv, bool flight)
        {
            if (dv == null || !dv.IsReady || dv.OperatingStageInfo == null) return;
            s.DeltaVReady = true;
            foreach (var st in dv.OperatingStageInfo)
            {
                if (st == null || (st.deltaVinVac < 0.5 && st.thrustVac <= 0)) continue;
                s.Stages.Add(new EngStage
                {
                    Stage = st.stage, DvVac = st.deltaVinVac, DvAsl = st.deltaVatASL, DvActual = st.deltaVActual,
                    TwrVac = st.TWRVac, TwrAsl = st.TWRASL, TwrActual = st.TWRActual,
                    StartMass = st.startMass, EndMass = st.endMass, BurnTime = st.stageBurnTime, ThrustVac = st.thrustVac, IspVac = st.ispVac,
                });
            }
            s.TotalDvVac = dv.TotalDeltaVVac; s.TotalDvAsl = dv.TotalDeltaVASL; s.TotalDvActual = flight ? dv.TotalDeltaVActual : dv.TotalDeltaVVac;
        }

        static void Fleet(EngSnapshot s)
        {
            Home(s);
            var fs = HighLogic.CurrentGame != null ? HighLogic.CurrentGame.flightState : null;
            if (fs == null || fs.protoVessels == null) return;
            foreach (var pv in fs.protoVessels)
            {
                if (pv == null) continue;
                var t = pv.vesselType;
                if (t == VesselType.Debris || t == VesselType.SpaceObject || t == VesselType.Flag || t == VesselType.EVA || t == VesselType.Unknown
                    || t == VesselType.DeployedScienceController || t == VesselType.DeployedSciencePart || t == VesselType.DroppedPart || t == VesselType.DeployedGroundPart) continue;
                string body = "";
                if (pv.orbitSnapShot != null && FlightGlobals.Bodies != null && pv.orbitSnapShot.ReferenceBodyIndex >= 0 && pv.orbitSnapShot.ReferenceBodyIndex < FlightGlobals.Bodies.Count)
                    body = FlightGlobals.Bodies[pv.orbitSnapShot.ReferenceBodyIndex].bodyName;
                var crew = pv.GetVesselCrew();
                s.Vessels.Add(Names.Of(pv.vesselName) + ": " + pv.situation.ToString().ToLowerInvariant().Replace('_', ' ') + (body != "" ? " at " + body : "") + (crew != null && crew.Count > 0 ? ", " + crew.Count + " crew" : ""));
                if (s.Vessels.Count >= 25) break;
            }
        }
    }
}
