using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using KSP.UI.Screens;
using UnityEngine;

namespace KerbalNews.KSP
{
    /// <summary>
    /// Turns stock GameEvents into news events. Uses only stock events and patches nothing,
    /// so it coexists with other mods.
    /// </summary>
    public class EventCollector
    {
        readonly Func<NewsEngine> engine;
        bool sceneChanging;
        // Vessels that are leaving the world for reasons that are not disasters.
        readonly Dictionary<Guid, float> benignDestroy = new Dictionary<Guid, float>();
        readonly HashSet<string> killedReported = new HashSet<string>();

        public EventCollector(Func<NewsEngine> engine) { this.engine = engine; }

        static double UT { get { return Planetarium.GetUniversalTime(); } }
        static string Id(Vessel v) { return v.persistentId.ToString(); }

        public void Register()
        {
            GameEvents.onLaunch.Add(OnLaunch);
            GameEvents.onVesselSituationChange.Add(OnSituation);
            GameEvents.onVesselSOIChanged.Add(OnSoi);
            GameEvents.onPartCouple.Add(OnCouple);
            GameEvents.onCrewKilled.Add(OnCrewKilled);
            GameEvents.onVesselWillDestroy.Add(OnVesselWillDestroy);
            GameEvents.onPartDie.Add(OnPartDie);
            GameEvents.onJointBreak.Add(OnJointBreak);
            GameEvents.onPartDeCoupleNewVesselComplete.Add(OnDecoupled);
            GameEvents.onVesselsUndocking.Add(OnUndocked);
            GameEvents.onVesselRename.Add(OnRename);
            GameEvents.onVesselRecovered.Add(OnRecovered);
            GameEvents.onVesselRecoveryProcessing.Add(OnRecoveryProcessing);
            GameEvents.onVesselTerminated.Add(OnTerminated);
            GameEvents.OnProgressComplete.Add(OnProgress);
            GameEvents.OnScienceRecieved.Add(OnScience);
            GameEvents.Contract.onCompleted.Add(OnContractCompleted);
            GameEvents.Contract.onFailed.Add(OnContractFailed);
            GameEvents.Contract.onAccepted.Add(OnContractAccepted);
            GameEvents.Contract.onDeclined.Add(OnContractDeclined);
            GameEvents.Contract.onCancelled.Add(OnContractCancelled);
            GameEvents.onGameSceneLoadRequested.Add(OnSceneLoadRequested);
            GameEvents.onLevelWasLoadedGUIReady.Add(OnSceneLoaded);
        }

        public void Unregister()
        {
            GameEvents.onLaunch.Remove(OnLaunch);
            GameEvents.onVesselSituationChange.Remove(OnSituation);
            GameEvents.onVesselSOIChanged.Remove(OnSoi);
            GameEvents.onPartCouple.Remove(OnCouple);
            GameEvents.onCrewKilled.Remove(OnCrewKilled);
            GameEvents.onVesselWillDestroy.Remove(OnVesselWillDestroy);
            GameEvents.onPartDie.Remove(OnPartDie);
            GameEvents.onJointBreak.Remove(OnJointBreak);
            GameEvents.onPartDeCoupleNewVesselComplete.Remove(OnDecoupled);
            GameEvents.onVesselsUndocking.Remove(OnUndocked);
            GameEvents.onVesselRename.Remove(OnRename);
            GameEvents.onVesselRecovered.Remove(OnRecovered);
            GameEvents.onVesselRecoveryProcessing.Remove(OnRecoveryProcessing);
            GameEvents.onVesselTerminated.Remove(OnTerminated);
            GameEvents.OnProgressComplete.Remove(OnProgress);
            GameEvents.OnScienceRecieved.Remove(OnScience);
            GameEvents.Contract.onCompleted.Remove(OnContractCompleted);
            GameEvents.Contract.onFailed.Remove(OnContractFailed);
            GameEvents.Contract.onDeclined.Remove(OnContractDeclined);
            GameEvents.Contract.onCancelled.Remove(OnContractCancelled);
            GameEvents.Contract.onAccepted.Remove(OnContractAccepted);
            GameEvents.onGameSceneLoadRequested.Remove(OnSceneLoadRequested);
            GameEvents.onLevelWasLoadedGUIReady.Remove(OnSceneLoaded);
        }

        void OnSceneLoadRequested(GameScenes s) { sceneChanging = true; }
        void OnSceneLoaded(GameScenes s) { sceneChanging = false; benignDestroy.Clear(); roughAt.Clear(); seenKids.Clear(); adoptAt = Time.realtimeSinceStartup + 6; }

        // -------------------------------------------------------------- craft that come off a craft

        /// <summary>Vessels that had a joint snap or a part blow up, and when: a piece that leaves then broke off, it was not released.</summary>
        readonly Dictionary<Guid, float> roughAt = new Dictionary<Guid, float>();
        readonly HashSet<uint> seenKids = new HashSet<uint>();
        float adoptAt = -1;
        const float RoughSeconds = 4;

        void MarkRough(Vessel v) { if (v != null) roughAt[v.id] = Time.realtimeSinceStartup; }
        bool Rough(Vessel v) { float when; return v != null && roughAt.TryGetValue(v.id, out when) && Time.realtimeSinceStartup - when < RoughSeconds; }

        /// <summary>
        /// A joint snapped under load. (Not onPartJointBreak: the game fires that one for every decoupler too, when it removes the joint.)
        /// The game calls this just before it splits the vessel, so the piece that leaves next is known to have broken off.
        /// </summary>
        void OnJointBreak(EventReport r)
        {
            try { if (r != null && r.origin != null) MarkRough(r.origin.vessel); }
            catch (Exception) { }
        }

        void OnDecoupled(Vessel oldVessel, Vessel newVessel) { OnSeparated(oldVessel, newVessel, false); }
        void OnUndocked(Vessel oldVessel, Vessel newVessel) { OnSeparated(oldVessel, newVessel, true); }

        /// <summary>
        /// A decoupler fired, a docking port let go, or a joint broke, and the game made a new vessel of the piece that left.
        /// The engine decides what it was: a released craft (tracked from now on, one deployment event for the batch),
        /// a spent stage (nothing), or a break-up (a note for the director's staff).
        /// </summary>
        void OnSeparated(Vessel mother, Vessel kid, bool undocked)
        {
            Safe("separation", () =>
            {
                if (mother == null || kid == null || mother == kid || sceneChanging || !HighLogic.LoadedSceneIsFlight) return;
                if (!seenKids.Add(kid.persistentId)) return;
                if (!Newsworthy(mother)) return;   // a spent stage shedding pieces, a kerbal, a flag
                if (ModCompat.VesselMoverBusy(Id(mother))) return;
                var eng = engine();
                bool violent = Rough(mother) || Rough(kid);
                var c = Describe(kid, mother, undocked);
                if (c.Kind != "debris" && !violent && eng.Tracked(Id(mother)) == null)
                    eng.TrackLaunch(Id(mother), Snapshots.Craft(mother), UT);
                var crew = new List<string>();
                var aboard = mother.GetVesselCrew();
                if (aboard != null) foreach (var k in aboard) if (k != null) crew.Add(k.name);
                string made = eng.NoteSeparation(Id(mother), Names.Of(mother), mother.GetTotalMass(), c, violent, UT, crew);
                if (made == "deployed" || made == "broke")
                    Debug.Log("[KerbalNews] \"" + c.Name + "\" (" + c.Kind + ") " + (made == "broke" ? "broke away from" : undocked ? "undocked from" : "was released from") + " \"" + Names.Of(mother) + "\".");
            });
        }

        /// <summary>The facts of a piece that just left its mother ship. It shares her orbit at that instant, so place and orbit are read from her.</summary>
        static SeparatedCraft Describe(Vessel kid, Vessel mother, bool undocked)
        {
            var c = new SeparatedCraft { VesselId = Id(kid), Name = Names.Of(kid), VesselType = kid.vesselType.ToString(), Undocked = undocked };
            try { c.MassTons = Math.Round(kid.GetTotalMass(), 2); } catch (Exception) { }
            c.Command = HasCommand(kid);
            c.Relay = HasRelay(kid);
            var crew = kid.GetVesselCrew();
            if (crew != null) foreach (var k in crew) if (k != null) c.Crew.Add(k.name);
            var at = mother ?? kid;
            c.Body = at.mainBody != null ? at.mainBody.bodyName : "";
            c.Situation = at.situation.ToString();
            c.AltKm = at.altitude / 1000.0;
            if (at.orbit != null) { c.ApKm = at.orbit.ApA / 1000.0; c.PeKm = at.orbit.PeA / 1000.0; c.IncDeg = at.orbit.inclination; }
            c.Craft = Snapshots.Craft(kid);
            return c;
        }

        static bool HasCommand(Vessel v)
        {
            try { return v.parts != null && v.parts.Any(p => p != null && p.FindModuleImplementing<ModuleCommand>() != null); }
            catch (Exception) { return v.vesselType != VesselType.Debris; }
        }

        /// <summary>An antenna that can pass on other craft's signals (stock CommNet's RELAY type; read by name so antenna mods count too).</summary>
        static bool HasRelay(Vessel v)
        {
            try
            {
                if (v.parts == null) return false;
                foreach (var p in v.parts)
                {
                    if (p == null || p.Modules == null) continue;
                    foreach (object m in p.Modules)
                    {
                        if (m == null) continue;
                        var f = m.GetType().GetField("antennaType", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                        if (f == null) continue;
                        var val = f.GetValue(m);
                        if (val != null && val.ToString() == "RELAY") return true;
                    }
                }
            }
            catch (Exception) { }
            return false;
        }

        static string RoleOf(Vessel v)
        {
            int crew = 0;
            try { crew = WorldScanner.CrewOf(v).Count; } catch (Exception) { }
            return Deployments.KindOf(v.vesselType.ToString(), !v.loaded || HasCommand(v), v.loaded && HasRelay(v), crew);
        }

        /// <summary>The director renamed a craft or changed its type in the game: the news world follows from here on.</summary>
        void OnRename(GameEvents.HostedFromToAction<Vessel, string> d)
        {
            Safe("rename", () =>
            {
                var v = d.host;
                if (v == null || engine().Tracked(Id(v)) == null) return;
                string name = Names.Of(v);
                if (engine().RenameCraft(Id(v), name, v.vesselType.ToString(), RoleOf(v), UT))
                    Debug.Log("[KerbalNews] Craft renamed: \"" + Names.Of(d.from ?? "") + "\" is now \"" + name + "\".");
            });
        }

        /// <summary>Called a few times a second. Once per scene, a few seconds in: craft in the save that were never registered join the list.</summary>
        public void Update()
        {
            if (adoptAt < 0 || Time.realtimeSinceStartup < adoptAt) return;
            adoptAt = -1;
            Safe("adopt craft", () =>
            {
                if (sceneChanging || FlightGlobals.Vessels == null) return;
                if (HighLogic.LoadedScene != GameScenes.FLIGHT && HighLogic.LoadedScene != GameScenes.SPACECENTER && HighLogic.LoadedScene != GameScenes.TRACKSTATION) return;
                var eng = engine();
                int n = 0;
                // Shorter names first, so "X" is on the list before "X Relay" looks for its mother ship.
                foreach (var v in FlightGlobals.Vessels.Where(x => x != null).OrderBy(x => (x.vesselName ?? "").Length).ToList())
                {
                    if (!WorldScanner.Agency(v) || v.situation == Vessel.Situations.PRELAUNCH || eng.Tracked(Id(v)) != null) continue;
                    if (ModCompat.VesselMoverBusy(Id(v))) continue;
                    // Stranded kerbals waiting for a rescue contract are not the agency's craft.
                    var crew = v.loaded ? v.GetVesselCrew() : (v.protoVessel != null ? v.protoVessel.GetVesselCrew() : null);
                    if (crew != null && crew.Any(k => k != null && k.type == ProtoCrewMember.KerbalType.Unowned)) continue;
                    CraftSnapshot craft;
                    if (v.loaded && v.parts != null && v.parts.Count > 0) craft = Snapshots.Craft(v);
                    else craft = new CraftSnapshot { VesselName = Names.Of(v), VesselType = v.vesselType.ToString(), Parts = v.protoVessel != null && v.protoVessel.protoPartSnapshots != null ? v.protoVessel.protoPartSnapshots.Count : 0 };
                    if (craft.VesselName == "") continue;
                    if (crew != null) craft.Crew = crew.Where(k => k != null).Select(k => k.name).ToList();
                    double launched = v.launchTime > 0 && v.launchTime <= UT ? v.launchTime : UT;
                    if (eng.AdoptCraft(Id(v), craft, launched, RoleOf(v))) n++;
                }
                if (n > 0) Debug.Log("[KerbalNews] " + n + " craft already in the save joined the tracked list.");
            });
        }

        void Safe(string what, Action a)
        {
            try
            {
                if (engine() == null || HighLogic.CurrentGame == null) return;
                a();
            }
            catch (Exception e) { Debug.LogError("[KerbalNews] " + what + " failed: " + e); }
        }

        NewsEvent Make(string type, Vessel v)
        {
            var e = new NewsEvent { Type = type, UT = UT };
            if (v != null)
            {
                e.VesselId = Id(v);
                e.VesselName = Names.Of(v);
                e.Body = v.mainBody != null ? v.mainBody.bodyName : "";
                e.Situation = v.situation.ToString();
                foreach (var c in v.GetVesselCrew()) e.Crew.Add(c.name);
            }
            return e;
        }

        static bool Newsworthy(Vessel v)
        {
            return v != null && v.vesselType != VesselType.Debris && v.vesselType != VesselType.EVA && v.vesselType != VesselType.Flag
                && v.vesselType != VesselType.SpaceObject && v.vesselType != VesselType.Unknown && v.vesselType != VesselType.DeployedScienceController
                && v.vesselType != VesselType.DeployedSciencePart;
        }

        /// <summary>FMRS: the dropped stage being flown counts even when the game files it as debris (no probe core, only parachutes).</summary>
        static bool Covered(Vessel v)
        {
            return Newsworthy(v) || v != null && v.vesselType == VesselType.Debris && StreamDriver.SideBoosterId != "" && v.persistentId.ToString() == StreamDriver.SideBoosterId;
        }

        /// <summary>
        /// The press follows the active vessel even if its launch predates the mod or it was born
        /// from a docking or undocking, so start tracking it lazily.
        /// </summary>
        TrackedVessel Track(Vessel v)
        {
            var eng = engine();
            var t = eng.Tracked(Id(v));
            if (t != null) return t;
            if (v != FlightGlobals.ActiveVessel || !Covered(v)) return null;
            eng.TrackLaunch(Id(v), Snapshots.Craft(v), UT);
            return eng.Tracked(Id(v));
        }

        static bool Flag(TrackedVessel t, string flag)
        {
            if (t.Flags.Contains(flag)) return false;
            t.Flags.Add(flag);
            return true;
        }

        // -------------------------------------------------------------- handlers

        void OnLaunch(EventReport r)
        {
            Safe("launch", () =>
            {
                var v = FlightGlobals.ActiveVessel;
                if (!Newsworthy(v)) return;
                var craft = Snapshots.Craft(v);
                engine().TrackLaunch(Id(v), craft, UT);
                var e = Make(EventTypes.Launch, v);
                e.Detail = craft.LaunchSite;
                engine().Ingest(e);
            });
        }

        void OnSituation(GameEvents.HostedFromToAction<Vessel, Vessel.Situations> d)
        {
            Safe("situation", () =>
            {
                var v = d.host;
                if (!Covered(v)) return;
                var from = d.from;
                var to = d.to;
                if (from == Vessel.Situations.PRELAUNCH) return; // launch is reported by onLaunch
                var t = Track(v);
                if (t == null) return;
                string body = v.mainBody != null ? v.mainBody.bodyName : "";
                if (to == Vessel.Situations.ORBITING)
                {
                    t.Flags.RemoveAll(f => f.StartsWith("landed:") || f.StartsWith("splashed:"));
                    if (Flag(t, "orbit:" + body)) engine().Ingest(Make(EventTypes.Orbit, v));
                }
                else if (to == Vessel.Situations.LANDED && (from == Vessel.Situations.FLYING || from == Vessel.Situations.SUB_ORBITAL))
                {
                    if (UT - t.LaunchUT < 30) return; // hop off the pad
                    if (Flag(t, "landed:" + body))
                    {
                        var e = Make(EventTypes.Landing, v);
                        e.Detail = v.horizontalSrfSpeed > 30 ? "The craft was moving fast at touchdown." : "";
                        engine().Ingest(e);
                    }
                }
                else if (to == Vessel.Situations.SPLASHED && (from == Vessel.Situations.FLYING || from == Vessel.Situations.SUB_ORBITAL))
                {
                    if (Flag(t, "splashed:" + body)) engine().Ingest(Make(EventTypes.Splashdown, v));
                }
            });
        }

        void OnSoi(GameEvents.HostedFromToAction<Vessel, CelestialBody> d)
        {
            Safe("soi", () =>
            {
                var v = d.host;
                if (!Newsworthy(v) || d.to == null) return;
                var t = Track(v);
                if (t == null) return;
                // Leaving a moon back into Kerbin's SOI is not news; arriving somewhere new is.
                if (d.to.bodyName == "Kerbin" || d.to == Planetarium.fetch.Sun) return;
                if (!Flag(t, "soi:" + d.to.bodyName)) return;
                var e = Make(EventTypes.Soi, v);
                e.Body = d.to.bodyName;
                engine().Ingest(e);
            });
        }

        void OnCouple(GameEvents.FromToAction<Part, Part> d)
        {
            Safe("docking", () =>
            {
                if (d.from == null || d.to == null || d.from.vessel == null || d.to.vessel == null) return;
                var a = d.from.vessel;
                var b = d.to.vessel;
                benignDestroy[a.id] = Time.realtimeSinceStartup;
                benignDestroy[b.id] = Time.realtimeSinceStartup;
                if (!Newsworthy(a) || !Newsworthy(b)) return; // claw grabbing debris etc. is not a docking story
                var tracked = engine().Tracked(Id(b)) != null ? b : engine().Tracked(Id(a)) != null ? a : FlightGlobals.ActiveVessel;
                if (tracked == null) return;
                var other = tracked == a ? b : a;
                if (Track(tracked) == null && engine().Tracked(Id(tracked)) == null) return;
                var e = Make(EventTypes.Docking, tracked);
                e.Detail = Names.Of(other);
                engine().Ingest(e);
            });
        }

        void OnCrewKilled(EventReport r)
        {
            Safe("crew killed", () =>
            {
                string name = r.sender;
                if (string.IsNullOrEmpty(name) || !killedReported.Add(name + "@" + Math.Floor(UT))) return;
                var v = r.origin != null ? r.origin.vessel : FlightGlobals.ActiveVessel;
                var e = Make(EventTypes.CrewKilled, v);
                e.Crew.Clear();
                e.Crew.Add(name);
                if (v != null && engine().Tracked(Id(v)) == null)
                {
                    var t = Track(v);
                    if (t == null) e.VesselId = "";
                }
                engine().Ingest(e);
            });
        }

        void OnRecoveryProcessing(ProtoVessel pv, MissionRecoveryDialog dialog, float f)
        {
            if (pv != null) benignDestroy[pv.vesselID] = Time.realtimeSinceStartup;
        }

        void OnTerminated(ProtoVessel pv)
        {
            if (pv != null) benignDestroy[pv.vesselID] = Time.realtimeSinceStartup;
        }

        /// <summary>Science reaching Kerbin, transmitted or recovered. Kept for the journal; it makes no story by itself.</summary>
        void OnScience(float amount, ScienceSubject subject, ProtoVessel pv, bool reverseEngineered)
        {
            Safe("science", () =>
            {
                if (subject == null || amount <= 0 || reverseEngineered) return;
                string exp, body, sit, biome;
                ScienceResult.ParseSubject(subject.id, FlightGlobals.Bodies != null ? FlightGlobals.Bodies.Select(b => b.bodyName) : null, out exp, out body, out sit, out biome);
                var r = new ScienceResult
                {
                    UT = UT, SubjectId = subject.id ?? "", Title = subject.title ?? "", Experiment = exp, Body = body, Situation = sit, Biome = biome,
                    Amount = amount, Completion = subject.scienceCap > 0 ? Math.Min(1, subject.science / subject.scienceCap) : 0,
                };
                // The game's flavour text for this result (stock ScienceDefs and Kerbalism's both feed this table).
                try { r.ResultText = Names.Of(ResearchAndDevelopment.GetResults(subject.id) ?? ""); } catch (Exception) { }
                if (pv != null)
                {
                    r.VesselId = pv.persistentId.ToString();
                    r.VesselName = Names.Of(pv.vesselName);
                    var crew = pv.GetVesselCrew();
                    if (crew != null) foreach (var c in crew) r.Crew.Add(c.name);
                }
                else if (HighLogic.LoadedSceneIsFlight && FlightGlobals.ActiveVessel != null)
                {
                    // Transmissions come with no ProtoVessel: credit the craft in flight.
                    r.Transmitted = true;
                    r.VesselId = Id(FlightGlobals.ActiveVessel);
                    r.VesselName = Names.Of(FlightGlobals.ActiveVessel);
                }
                engine().RecordScience(r);
            });
        }

        void OnRecovered(ProtoVessel pv, bool quick)
        {
            Safe("recovery", () =>
            {
                if (pv == null) return;
                benignDestroy[pv.vesselID] = Time.realtimeSinceStartup;
                string id = pv.persistentId.ToString();
                var t = engine().Tracked(id);
                MiningLink.NoteRecovery(pv, t);   // any ore aboard reaches the warehouse a moment later
                if (t == null) return;
                if (!Flag(t, "recovered")) return;
                var e = new NewsEvent { Type = EventTypes.Recovery, UT = UT, VesselId = id, VesselName = Names.Of(pv.vesselName), Body = "Kerbin" };
                foreach (var c in pv.GetVesselCrew()) e.Crew.Add(c.name);
                engine().Ingest(e);
            });
        }

        void OnVesselWillDestroy(Vessel v)
        {
            Safe("vessel destroyed", () =>
            {
                if (v == null || sceneChanging || !HighLogic.LoadedSceneIsFlight) return;
                float when;
                if (benignDestroy.TryGetValue(v.id, out when) && Time.realtimeSinceStartup - when < 10) return;
                var t = engine().Tracked(Id(v));
                if (t == null)
                {
                    // Not a craft the press follows (a payload that separated, say), so no story; but the director's staff saw it go.
                    if (Newsworthy(v) && v.situation != Vessel.Situations.PRELAUNCH)
                        engine().NoteCraftLost(Names.Of(v), (DescribeWhere(v) + (v.mainBody != null ? " at " + v.mainBody.bodyName : "")).Trim(), UT);
                    return;
                }
                if (v.situation == Vessel.Situations.PRELAUNCH) return; // rolled out and scrapped
                if (!Flag(t, "destroyed")) return;
                // An uncrewed piece that was released and then lost while nobody was flying it (a carrier stage burning up, say)
                // is no headline; the director's staff still hear of it.
                if (t.ParentId != "" && v != FlightGlobals.ActiveVessel && v.GetCrewCount() == 0 && (t.Flags.Contains("carrier") || t.Craft == null || t.Craft.Crew.Count == 0))
                {
                    engine().NoteCraftLost(Names.Of(v), (DescribeWhere(v) + (v.mainBody != null ? " at " + v.mainBody.bodyName : "")).Trim(), UT);
                    return;
                }
                var e = Make(EventTypes.Failure, v);
                e.Crew.Clear();
                if (t.Craft != null) e.Crew.AddRange(t.Craft.Crew); // the public knows who was aboard at launch
                e.Detail = "The vessel was destroyed" + (v.mainBody != null ? " " + DescribeWhere(v) : "") + ".";
                string ore = MiningLink.CargoLossText(v);
                if (ore != "") e.Detail += " " + ore;
                engine().Ingest(e);
            });
        }

        /// <summary>
        /// Parts blowing up on a craft in flight, noted for the assistant at once: the "vessel destroyed" event only comes when
        /// the last piece is gone, which can be minutes after a break-up. Dropped stages count only when they come apart in mid-air
        /// (hitting the ground is what dropped stages do).
        /// </summary>
        void OnPartDie(Part p)
        {
            Safe("part destroyed", () =>
            {
                if (p == null || p.vessel == null || sceneChanging || !HighLogic.LoadedSceneIsFlight) return;
                var v = p.vessel;
                if (!v.loaded || v.packed) return;
                MarkRough(v);
                float when;
                if (benignDestroy.TryGetValue(v.id, out when) && Time.realtimeSinceStartup - when < 10) return;
                bool debris = v.vesselType == VesselType.Debris;
                if (!debris && !Newsworthy(v)) return;
                if (debris && v.radarAltitude < 300) return;
                engine().NotePartLost(Names.Of(v), p.partInfo != null ? Names.Of(p.partInfo.title) : "", UT);
            });
        }

        /// <summary>The craft being flown, in one line, for the assistant. Empty outside flight.</summary>
        public static string FlightNowText(NewsEngine eng)
        {
            if (!HighLogic.LoadedSceneIsFlight || eng == null) return "";
            var v = FlightGlobals.ActiveVessel;
            if (v == null) return "";
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            var sb = new System.Text.StringBuilder();
            sb.Append("\"" + Names.Of(v) + "\"" + (v.vesselType == VesselType.Debris ? " (a piece of debris)" : "") + ", ");
            string where = DescribeWhere(v);
            sb.Append(where != "" ? where : v.situation.ToString().ToLowerInvariant().Replace('_', ' '));
            if (v.mainBody != null) sb.Append(", " + v.mainBody.bodyName);
            if (v.situation == Vessel.Situations.FLYING || v.situation == Vessel.Situations.SUB_ORBITAL)
                sb.Append(", speed " + Math.Round(v.srfSpeed).ToString(inv) + " m/s, " + (v.verticalSpeed < -5 ? "falling at " + Math.Round(-v.verticalSpeed).ToString(inv) + " m/s" : v.verticalSpeed > 5 ? "climbing" : "level"));
            var crew = v.GetVesselCrew();
            sb.Append(crew != null && crew.Count > 0 ? ", crew aboard: " + string.Join(", ", crew.Select(c => c.name).ToArray()) : ", no crew aboard");
            int parts = v.parts != null ? v.parts.Count : 0;
            var t = eng.Tracked(Id(v));
            sb.Append(", " + parts + " parts" + (t != null && t.Craft != null && t.Craft.Parts > parts ? " (" + t.Craft.Parts + " at launch; staging accounts for some of the difference)" : ""));
            return sb.ToString() + ".";
        }

        static string DescribeWhere(Vessel v)
        {
            switch (v.situation)
            {
                case Vessel.Situations.FLYING: return "in flight at about " + Math.Round(v.altitude / 1000.0, 1) + " km altitude";
                case Vessel.Situations.SUB_ORBITAL: return "on a suborbital trajectory";
                case Vessel.Situations.ORBITING: return "in orbit";
                case Vessel.Situations.LANDED: return "on the surface";
                case Vessel.Situations.SPLASHED: return "on the water";
                default: return "";
            }
        }

        void OnProgress(ProgressNode node)
        {
            Safe("milestone", () =>
            {
                if (node == null) return;
                string body = BodyOf(node);
                string detail = MilestoneText(node.Id, body);
                if (detail == null) return;
                var v = HighLogic.LoadedSceneIsFlight ? FlightGlobals.ActiveVessel : null;
                var e = Make(EventTypes.Milestone, v);
                e.Detail = detail;
                if (body != "") e.Body = body;
                engine().Ingest(e);
            });
        }

        /// <summary>Body-specific progress nodes carry their body in a field; read it without depending on its exact type.</summary>
        static string BodyOf(ProgressNode node)
        {
            for (var t = node.GetType(); t != null && t != typeof(object); t = t.BaseType)
            {
                var f = t.GetField("body", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (f != null && typeof(CelestialBody).IsAssignableFrom(f.FieldType))
                {
                    var b = f.GetValue(node) as CelestialBody;
                    if (b != null) return b.bodyName;
                }
            }
            return "";
        }

        static string MilestoneText(string id, string body)
        {
            string at = body != "" ? " " + body : "";
            switch (id)
            {
                case "FirstLaunch": return "first launch";
                case "ReachedSpace": return "first flight to reach space";
                case "Orbit": return body == "Kerbin" ? "first orbit of Kerbin" : "first orbit of" + at;
                case "Landing": return "first landing on" + at;
                case "Splashdown": return "first splashdown on" + at;
                case "Flyby": return "first flyby of" + at;
                case "Escape": return "first escape from" + at + "'s gravity";
                case "FlagPlant": return "first flag planted on" + at;
                case "SurfaceEVA": return "first kerbonaut to walk on" + at;
                case "Spacewalk": return "first spacewalk" + (body != "" && body != "Kerbin" ? " near" + at : "");
                case "Rendezvous": return "first orbital rendezvous" + (body != "" && body != "Kerbin" ? " around" + at : "");
                case "Docking": return "first docking" + (body != "" && body != "Kerbin" ? " around" + at : "");
                case "Science": return null; // too frequent
                case "ReturnFromOrbit": return "first return from orbit of" + at;
                case "ReturnFromFlyBy": return "first return from a flyby of" + at;
                case "ReturnFromSurface": return "first return from the surface of" + at;
                case "CrewRecovery": return null;
                case "BaseConstruction": return "first surface base on" + at;
                case "StationConstruction": return "first space station around" + at;
                case "POIExploration": return null;
                default:
                    if (id != null && id.StartsWith("Records")) return null; // altitude/speed records tick constantly
                    return null;
            }
        }

        void OnContractCompleted(Contracts.Contract c) { Safe("contract", () => engine().Ingest(new NewsEvent { Type = EventTypes.ContractDone, UT = UT, Detail = c.Title })); }
        void OnContractFailed(Contracts.Contract c) { Safe("contract", () => engine().Ingest(new NewsEvent { Type = EventTypes.ContractFailed, UT = UT, Detail = c.Title })); }
        void OnContractDeclined(Contracts.Contract c) { var k = c as KnnContract; if (k != null) Safe("contract", () => engine().TieInChanged(k.TieId, "declined")); }
        void OnContractCancelled(Contracts.Contract c) { var k = c as KnnContract; if (k != null) Safe("contract", () => engine().TieInChanged(k.TieId, "cancelled")); }
        void OnContractAccepted(Contracts.Contract c) { Safe("contract", () => engine().Ingest(new NewsEvent { Type = EventTypes.ContractAccepted, UT = UT, Detail = c.Title })); }
    }
}
