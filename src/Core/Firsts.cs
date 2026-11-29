using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace KerbalNews
{
    /// <summary>
    /// One kind of achievement at one world ("landing" on "Mun"): when an uncrewed craft first did it, when a crew
    /// first did it, and how often it has been done since. This is the public's memory of what is new and what is routine.
    /// </summary>
    public class FirstRecord
    {
        public string Kind = "", Body = "";
        /// <summary>When it was first done without and with a crew; -1 for never. Kinds that do not care about crew use ProbeUT.</summary>
        public double ProbeUT = -1, CrewUT = -1;
        public string ProbeBy = "", CrewBy = "";
        /// <summary>The kerbals who did it first.</summary>
        public List<string> Crew = new List<string>();
        /// <summary>How many times it has been done, as far as the press knows.</summary>
        public int Times;
        /// <summary>Not saved: the game's own milestone reported this a moment ago, so the craft's event that follows is the same achievement.</summary>
        public bool ViaMilestone;

        public bool Done { get { return ProbeUT >= 0 || CrewUT >= 0; } }
        public double FirstUT { get { return ProbeUT < 0 ? CrewUT : CrewUT < 0 ? ProbeUT : Math.Min(ProbeUT, CrewUT); } }

        public void Save(DataNode n)
        {
            n.Add("kind", Kind);
            n.Add("body", Body);
            n.Add("probe", ProbeUT);
            n.Add("crew", CrewUT);
            if (ProbeBy != "") n.AddText("probeBy", ProbeBy);
            if (CrewBy != "") n.AddText("crewBy", CrewBy);
            foreach (var c in Crew) n.AddText("who", c);
            n.Add("times", Times);
        }

        public static FirstRecord Load(DataNode n)
        {
            var r = new FirstRecord
            {
                Kind = n.Get("kind", ""), Body = n.Get("body", ""),
                ProbeUT = n.GetDouble("probe", -1), CrewUT = n.GetDouble("crew", -1),
                ProbeBy = n.GetText("probeBy"), CrewBy = n.GetText("crewBy"), Times = n.GetInt("times"),
            };
            foreach (var c in n.GetAll("who")) r.Crew.Add(TextCodec.Decode(c));
            return r;
        }
    }

    /// <summary>What the record says about one event.</summary>
    public class FirstCall
    {
        /// <summary>"first crewed landing on the Mun", or "" when it has been done before.</summary>
        public string Phrase = "";
        public string Note = "";
        public double Score;
        /// <summary>The game's milestone for something the record already holds: nothing to report.</summary>
        public bool Drop;
    }

    /// <summary>
    /// The record of firsts: which worlds have been flown past, orbited, landed on, walked on and come home from,
    /// by probes and by crews. A first is scored on its own scale (a first crewed landing on another world is as big
    /// as news gets); a repeat falls back to the ordinary model, where it shrinks each time.
    /// </summary>
    public static class Firsts
    {
        /// <summary>A first at or above this is historic: wall-to-wall coverage, follow-ups for days, interview offers for the crew.</summary>
        public const double BigScore = 80;
        /// <summary>A first at or above this still gets one follow-up piece of analysis.</summary>
        public const double NotableScore = 60;
        public const string Home = "Kerbin";
        /// <summary>A first scoring this or less is not news (touching down at home): it is recorded and never announced.</summary>
        public const double Trivial = 8;
        /// <summary>Game seconds within which the game's milestone and the craft's own event are the same achievement.</summary>
        public const double SameMoment = 3600;

        static readonly HashSet<string> CrewSensitive = new HashSet<string> { "launch", "space", "orbit", "flyby", "landing", "splashdown", "return-flyby", "return-orbit", "return-surface" };
        static readonly HashSet<string> CrewOnly = new HashSet<string> { "walk", "flag", "spacewalk" };
        /// <summary>Kinds the mod sees for itself as they happen; for these the game's milestone is only a second opinion.</summary>
        static readonly HashSet<string> Direct = new HashSet<string> { "launch", "orbit", "flyby", "landing", "splashdown", "docking" };
        static readonly string[] KindOrder = { "space", "flyby", "orbit", "spacewalk", "rendezvous", "docking", "station", "landing", "splashdown", "walk", "flag", "base", "return-flyby", "return-orbit", "return-surface" };

        public static bool IsCrewSensitive(string kind) { return CrewSensitive.Contains(kind); }
        public static bool IsCrewOnly(string kind) { return CrewOnly.Contains(kind); }

        /// <summary>The firsts among these events, headline first: the arrival leads, the walk and the flag belong to it.</summary>
        public static List<NewsEvent> Ordered(IEnumerable<NewsEvent> events)
        {
            return events.Where(e => e.First != "").OrderByDescending(e => e.Significance - (e.First.Contains("walk on") || e.First.Contains("flag planted") ? 15 : 0)).ToList();
        }

        public static string The(string body) { return body == "Mun" || body == "Sun" ? "the " + body : body; }

        /// <summary>Which kind of achievement an event is, or null when it is not one the record keeps.</summary>
        public static string KindOf(NewsEvent e)
        {
            if (e == null) return null;
            switch (e.Type)
            {
                case EventTypes.Launch: return "launch";
                case EventTypes.Orbit: return "orbit";
                case EventTypes.Soi: return e.Body == Home || e.Body == "Sun" || e.Body == "Kerbol" ? null : "flyby";
                case EventTypes.Landing: return e.Body == Home ? null : "landing";
                case EventTypes.Splashdown: return e.Body == Home ? null : "splashdown";
                case EventTypes.Docking: return "docking";
                case EventTypes.Milestone: return KindOfMilestone(e.Detail);
                default: return null;
            }
        }

        static readonly KeyValuePair<string, string>[] MilestoneKinds =
        {
            new KeyValuePair<string, string>("first return from orbit of", "return-orbit"),
            new KeyValuePair<string, string>("first return from a flyby of", "return-flyby"),
            new KeyValuePair<string, string>("first return from the surface of", "return-surface"),
            new KeyValuePair<string, string>("first launch", "launch"),
            new KeyValuePair<string, string>("first flight to reach space", "space"),
            new KeyValuePair<string, string>("first orbital rendezvous", "rendezvous"),
            new KeyValuePair<string, string>("first orbit of", "orbit"),
            new KeyValuePair<string, string>("first landing on", "landing"),
            new KeyValuePair<string, string>("first splashdown on", "splashdown"),
            new KeyValuePair<string, string>("first flyby of", "flyby"),
            new KeyValuePair<string, string>("first escape from", "escape"),
            new KeyValuePair<string, string>("first craft to escape", "escape"),
            new KeyValuePair<string, string>("first flag planted on", "flag"),
            new KeyValuePair<string, string>("first kerbonaut to walk on", "walk"),
            new KeyValuePair<string, string>("first kerbal to walk on", "walk"),
            new KeyValuePair<string, string>("first spacewalk", "spacewalk"),
            new KeyValuePair<string, string>("first docking", "docking"),
            new KeyValuePair<string, string>("first surface base on", "base"),
            new KeyValuePair<string, string>("first space station around", "station"),
        };

        /// <summary>Reads the kind back out of a milestone's wording (the game's own, or this file's phrases).</summary>
        public static string KindOfMilestone(string detail)
        {
            string d = (detail ?? "").Trim().Replace("first crewed ", "first ");
            foreach (var kv in MilestoneKinds) if (d.StartsWith(kv.Key, StringComparison.OrdinalIgnoreCase)) return kv.Value;
            return null;
        }

        public static string Phrase(string kind, string body, bool crewed)
        {
            string c = crewed && CrewSensitive.Contains(kind) ? "crewed " : "";
            string b = The(body);
            bool home = body == Home || body == "";
            switch (kind)
            {
                case "launch": return "first " + c + "launch";
                case "space": return "first " + c + "flight to reach space";
                case "orbit": return "first " + c + "orbit of " + b;
                case "flyby":
                    if (body == "Sun" || body == "Kerbol") return crewed ? "first crew to leave Kerbin for an orbit of their own around the Sun" : "first craft to leave Kerbin for an orbit of its own around the Sun";
                    return "first " + c + "flyby of " + b;
                case "landing": return "first " + c + "landing on " + b;
                case "splashdown": return "first " + c + "splashdown on " + b;
                case "escape": return "first craft to escape " + b + "'s gravity";
                case "return-flyby": return "first " + c + "return from a flyby of " + b;
                case "return-orbit": return "first " + c + "return from orbit of " + b;
                case "return-surface": return "first " + c + "return from the surface of " + b;
                case "walk": return "first kerbal to walk on " + b;
                case "flag": return "first flag planted on " + b;
                case "spacewalk": return "first spacewalk" + (home ? "" : " near " + b);
                case "rendezvous": return "first orbital rendezvous" + (home ? "" : " around " + b);
                case "docking": return "first docking" + (home ? "" : " around " + b);
                case "station": return "first space station around " + b;
                case "base": return "first surface base on " + b;
                default: return "first " + kind + " at " + b;
            }
        }

        /// <summary>How big a first is, 0-100, before any repeats elsewhere are taken off.</summary>
        public static double BaseScore(string kind, string body, bool crewed)
        {
            bool home = body == Home || body == "";
            double b;
            switch (kind)
            {
                case "launch": b = 16; break;
                case "space": b = 34; break;
                case "orbit": b = home ? 62 : 56; break;
                case "flyby": b = 54; break;
                case "landing": b = home ? 8 : 66; break;
                case "splashdown": b = home ? 8 : 62; break;
                case "escape": b = home ? 30 : 20; break;
                case "return-flyby": b = 44; break;
                case "return-orbit": b = home ? 30 : 48; break;
                case "return-surface": b = 62; break;
                case "walk": b = home ? 8 : 80; break;
                case "flag": b = home ? 8 : 50; break;
                case "spacewalk": b = home ? 55 : 45; break;
                case "rendezvous": b = home ? 40 : 42; break;
                case "docking": b = 44; break;
                case "station": b = 50; break;
                case "base": b = home ? 8 : 60; break;
                default: b = 30; break;
            }
            if (b <= 8) return b;
            if (crewed && CrewSensitive.Contains(kind)) b += 18;
            if (!home) b += Significance.BodyBonus(body);
            return Math.Min(100, b);
        }

        /// <summary>The second and third worlds are a little less of a shock than the first one was.</summary>
        public static double Score(NewsState state, string kind, string body, bool crewed)
        {
            double b = BaseScore(kind, body, crewed);
            if (body == Home || body == "" || state == null) return b;
            int elsewhere = state.Firsts.Count(r => r.Kind == kind && r.Body != body && r.Body != Home && r.Body != "Sun" && r.Body != "Kerbol" && (crewed && CrewSensitive.Contains(kind) ? r.CrewUT >= 0 : r.Done));
            return b * Math.Max(0.85, 1 - 0.03 * elsewhere);
        }

        public static FirstRecord Find(NewsState state, string kind, string body)
        {
            return state.Firsts.FirstOrDefault(r => r.Kind == kind && r.Body == body);
        }

        static FirstRecord Get(NewsState state, string kind, string body)
        {
            var r = Find(state, kind, body);
            if (r == null) { r = new FirstRecord { Kind = kind, Body = body }; state.Firsts.Add(r); }
            return r;
        }

        static string BodyFor(string kind, NewsEvent e)
        {
            if (kind == "launch" || kind == "space") return Home;
            if (e.Body != "") return e.Body;
            return kind == "spacewalk" || kind == "rendezvous" || kind == "docking" ? Home : "";
        }

        /// <summary>
        /// Looks an event up in the record and writes it in. Returns null when the event is not an achievement the record
        /// keeps. With quiet set, the record is only filled in (used to rebuild it from old news), nothing is judged.
        /// </summary>
        public static FirstCall Note(NewsState state, NewsEvent e, IGameClock clock, bool quiet = false)
        {
            string kind = KindOf(e);
            if (kind == null) return null;
            string body = BodyFor(kind, e);
            if (body == "") return null;
            bool milestone = e.Type == EventTypes.Milestone;
            bool sensitive = CrewSensitive.Contains(kind);
            bool crewed = e.Crewed || CrewOnly.Contains(kind);
            var rec = Get(state, kind, body);
            var call = new FirstCall();

            bool done = sensitive ? (crewed ? rec.CrewUT >= 0 : rec.Done) : rec.Done;
            if (done)
            {
                double classUT = sensitive && crewed ? rec.CrewUT : rec.FirstUT;
                string classBy = sensitive && crewed ? rec.CrewBy : (rec.ProbeUT >= 0 ? rec.ProbeBy : rec.CrewBy);
                bool sameMoment = Math.Abs(e.UT - classUT) <= SameMoment;
                if (milestone)
                {
                    // The game's milestone for something already on the record adds nothing; where the mod does not see
                    // the thing for itself (a walk, a flag, a return), a later one is at least counted.
                    if (!sameMoment && !Direct.Contains(kind)) rec.Times++;
                    call.Drop = true;
                    return call;
                }
                if (rec.ViaMilestone && sameMoment && !quiet)
                {
                    // The milestone got here first; this is the craft's own report of the same achievement.
                    rec.ViaMilestone = false;
                    if (classBy == "" && e.VesselName != "") { if (sensitive && crewed) rec.CrewBy = e.VesselName; else if (rec.ProbeUT >= 0) rec.ProbeBy = e.VesselName; else rec.CrewBy = e.VesselName; }
                    bool everToo = !sensitive || !crewed || rec.ProbeUT < 0 || rec.ProbeUT >= rec.CrewUT;
                    call.Phrase = Phrase(kind, body, crewed);
                    call.Note = FirstNote(rec, kind, crewed, everToo, clock);
                    call.Score = Score(state, kind, body, crewed);
                    return call;
                }
                rec.Times++;
                if (sensitive && !crewed && rec.ProbeUT < 0) { rec.ProbeUT = e.UT; rec.ProbeBy = e.VesselName; }
                int before = Math.Max(1, rec.Times - 1);
                call.Note = "Not a first: the agency has done this " + (before == 1 ? "once" : before + " times") + " before"
                    + (clock != null ? ", first on " + clock.FormatDate(rec.FirstUT) : "")
                    + (FirstBy(rec) != "" ? " (" + FirstBy(rec) + ")" : "") + ".";
                if (sensitive && crewed && rec.ProbeUT >= 0 && rec.ProbeUT < rec.CrewUT)
                    call.Note += " The first crew to do it" + (rec.CrewBy != "" ? " flew " + rec.CrewBy : " did so") + (clock != null ? " on " + clock.FormatDate(rec.CrewUT) : "") + ".";
                return call;
            }

            // A first.
            bool ever = !rec.Done;
            call.Score = Score(state, kind, body, crewed);
            if (sensitive && crewed) { rec.CrewUT = e.UT; rec.CrewBy = e.VesselName; }
            else if (CrewOnly.Contains(kind)) { rec.CrewUT = e.UT; rec.CrewBy = e.VesselName; }
            else { rec.ProbeUT = e.UT; rec.ProbeBy = e.VesselName; }
            if (crewed && rec.Crew.Count == 0) rec.Crew.AddRange(e.Crew);
            rec.Times++;
            rec.ViaMilestone = milestone && !quiet;
            call.Phrase = Phrase(kind, body, crewed);
            call.Note = FirstNote(rec, kind, crewed, ever, clock);
            return call;
        }

        static string FirstBy(FirstRecord r)
        {
            if (r.ProbeUT >= 0 && (r.CrewUT < 0 || r.ProbeUT <= r.CrewUT)) return r.ProbeBy;
            return r.CrewBy;
        }

        static string FirstNote(FirstRecord rec, string kind, bool crewed, bool ever, IGameClock clock)
        {
            if (CrewSensitive.Contains(kind) && crewed && !ever)
                return "A FIRST: no crew had ever done this. An uncrewed craft did it first"
                    + (clock != null ? " on " + clock.FormatDate(rec.ProbeUT) : "") + (rec.ProbeBy != "" ? " (" + rec.ProbeBy + ")" : "") + "; this is the first time with kerbals aboard.";
            if (CrewSensitive.Contains(kind) && crewed)
                return "A FIRST: nothing, crewed or uncrewed, had ever done this before.";
            return "A FIRST: this had never been done before.";
        }

        /// <summary>
        /// A crew coming home after the game reported a return with nobody credited: the return was theirs.
        /// Returns the phrase and score when that turns an uncredited return into a crewed first.
        /// </summary>
        public static FirstCall ClaimReturn(NewsState state, NewsEvent e, IGameClock clock)
        {
            if (e == null || !e.Crewed || (e.Type != EventTypes.Recovery && e.Type != EventTypes.Splashdown && e.Type != EventTypes.Landing)) return null;
            FirstCall best = null;
            foreach (var rec in state.Firsts.Where(r => r.Kind.StartsWith("return-") && r.CrewUT < 0 && r.ProbeUT >= 0 && r.ProbeBy == "" && Math.Abs(e.UT - r.ProbeUT) <= SameMoment).ToList())
            {
                // Only a crew that could have been there: the same kind of visit must be on the record with a crew.
                string need = rec.Kind == "return-surface" ? "landing" : rec.Kind == "return-orbit" ? "orbit" : "flyby";
                var visit = Find(state, need, rec.Body);
                if (rec.Body != Home && (visit == null || visit.CrewUT < 0)) continue;
                bool ever = rec.Times <= 1;
                rec.CrewUT = rec.ProbeUT; rec.CrewBy = e.VesselName; rec.Crew.AddRange(e.Crew.Where(c => !rec.Crew.Contains(c)));
                if (ever) rec.ProbeUT = -1;
                var call = new FirstCall { Phrase = Phrase(rec.Kind, rec.Body, true), Score = BaseScore(rec.Kind, rec.Body, true), Note = FirstNote(rec, rec.Kind, true, ever, clock) };
                if (best == null || call.Score > best.Score) best = call;
            }
            return best;
        }

        // ------------------------------------------------------------------ rebuilding the record

        /// <summary>Fills the record from the news already in the save (stories and the old list of records). Judges nothing.</summary>
        public static void Absorb(NewsState state, IGameClock clock)
        {
            foreach (var e in state.Stories.SelectMany(s => s.Events).OrderBy(e => e.UT).ToList())
            {
                string kind = KindOf(e);
                if (kind == null) continue;
                string body = BodyFor(kind, e);
                if (body == "") continue;
                bool crewed = e.Crewed || CrewOnly.Contains(kind);
                Mark(state, kind, body, CrewSensitive.Contains(kind) || CrewOnly.Contains(kind) ? crewed : false, e.UT, e.VesselName, e.Crew, e.Type != EventTypes.Milestone);
            }
            state.FirstsSeeded = true;
        }

        /// <summary>Writes one known achievement into the record, keeping the earliest date. count adds one to the number of times done.</summary>
        public static void Mark(NewsState state, string kind, string body, bool crewed, double ut, string by, IEnumerable<string> crew, bool count = false)
        {
            if (string.IsNullOrEmpty(kind) || string.IsNullOrEmpty(body) || ut < 0) return;
            var rec = Get(state, kind, body);
            if (crewed)
            {
                if (rec.CrewUT < 0 || ut < rec.CrewUT)
                {
                    rec.CrewUT = ut;
                    if (!string.IsNullOrEmpty(by)) rec.CrewBy = by;
                    if (crew != null && crew.Any()) { rec.Crew.Clear(); rec.Crew.AddRange(crew); }
                }
                else if (rec.CrewBy == "" && !string.IsNullOrEmpty(by) && Math.Abs(ut - rec.CrewUT) <= SameMoment) rec.CrewBy = by;
                if (rec.Crew.Count == 0 && crew != null && Math.Abs(ut - rec.CrewUT) <= SameMoment) rec.Crew.AddRange(crew);
            }
            else
            {
                if (rec.ProbeUT < 0 || ut < rec.ProbeUT) { rec.ProbeUT = ut; if (!string.IsNullOrEmpty(by)) rec.ProbeBy = by; }
                else if (rec.ProbeBy == "" && !string.IsNullOrEmpty(by) && Math.Abs(ut - rec.ProbeUT) <= SameMoment) rec.ProbeBy = by;
            }
            if (count || rec.Times == 0) rec.Times++;
        }

        static readonly Dictionary<string, string> ProgressKinds = new Dictionary<string, string>
        {
            { "Flyby", "flyby" }, { "Orbit", "orbit" }, { "Landing", "landing" }, { "Splashdown", "splashdown" }, { "Escape", "escape" },
            { "ReturnFromFlyBy", "return-flyby" }, { "ReturnFromOrbit", "return-orbit" }, { "ReturnFromSurface", "return-surface" },
            { "SurfaceEVA", "walk" }, { "FlagPlant", "flag" }, { "Spacewalk", "spacewalk" }, { "Rendezvous", "rendezvous" }, { "Docking", "docking" },
            { "BaseConstruction", "base" }, { "StationConstruction", "station" },
        };

        static double Num(DataNode n, string key)
        {
            string v = n.Get(key);
            double d;
            return v != null && double.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out d) ? d : -1;
        }

        static string VesselOf(DataNode n)
        {
            var v = n.GetNode("vessel");
            return v != null ? (v.Get("name", "") ?? "").Trim() : "";
        }

        static List<string> CrewOf(DataNode n)
        {
            var list = new List<string>();
            var c = n.GetNode("crew");
            if (c == null) return list;
            foreach (var raw in c.GetAll("crews"))
                foreach (var name in raw.Split(','))
                    if (name.Trim() != "" && !list.Contains(name.Trim())) list.Add(name.Trim());
            return list;
        }

        /// <summary>
        /// Fills the record from the game's own progress tree (the "Progress" node the game saves): which worlds were
        /// reached, orbited, landed on and returned from before this mod was watching, crewed or not. Returns how many
        /// entries it added or moved earlier. Safe to run on every load: it only fills gaps.
        /// </summary>
        public static int Backfill(NewsState state, DataNode progress, IList<string> worlds = null)
        {
            if (progress == null) return 0;
            // Handed the whole saved scenario, or a tree wrapped in its own node: the achievements are one level down.
            if (progress.GetNode("Progress") != null && progress.GetNode("FirstLaunch") == null) progress = progress.GetNode("Progress");
            int before = Fingerprint(state);
            // Kinds first; returns afterwards, because whether a return was crewed is judged from the visit itself.
            var returns = new List<KeyValuePair<string, DataNode>>();
            foreach (var top in progress.Nodes)
            {
                if (top.Name == "FirstLaunch") { Mark(state, "launch", Home, false, Done(top), "", null); continue; }
                if (top.Name == "FirstCrewToSurvive") { Mark(state, "launch", Home, true, Done(top), "", CrewOf(top)); continue; }
                if (top.Name == "ReachedSpace") { Mark(state, "space", Home, false, Done(top), VesselOf(top), null); continue; }
                if (ProgressKinds.ContainsKey(top.Name) || top.Name.StartsWith("Records") || top.Name == "Science" || top.Name == "CrewRecovery" || top.Name == "TowerBuzz" || top.Name == "POIExploration") continue;
                // A world: it holds achievements of its own, or it is one of this game's bodies (the tree also holds
                // landmarks and other one-off nodes at this level).
                if (!top.Nodes.Any(n => ProgressKinds.ContainsKey(n.Name)) && (worlds == null || !worlds.Contains(top.Name))) continue;
                string body = top.Name;
                bool any = false;
                foreach (var n in top.Nodes)
                {
                    string kind;
                    if (!ProgressKinds.TryGetValue(n.Name, out kind)) continue;
                    if (kind.StartsWith("return-")) { returns.Add(new KeyValuePair<string, DataNode>(body, n)); continue; }
                    any |= BackfillNode(state, kind, body, n);
                }
                // A world that was entered but has no flyby on file was still reached.
                double reached = Num(top, "reached");
                if (body != Home && body != "Sun" && body != "Kerbol" && reached >= 0 && Find(state, "flyby", body) == null)
                    Mark(state, "flyby", body, false, reached, "", null);
            }
            foreach (var kv in returns)
            {
                var n = kv.Value;
                string kind = ProgressKinds[n.Name];
                double ut = Done(n);
                if (ut < 0) continue;
                string need = kind == "return-surface" ? "landing" : kind == "return-orbit" ? "orbit" : "flyby";
                var visit = Find(state, need, kv.Key);
                var crew = CrewOf(n);
                bool crewVisit = visit != null && visit.CrewUT >= 0 && visit.CrewUT <= ut;
                bool probeVisit = visit != null && visit.ProbeUT >= 0 && visit.ProbeUT <= ut;
                // The game keeps one date for a return. It was a crew's if only crews had been there by then (or the game names the crew).
                // When both had been, the date cannot say whose return it was: both are taken as done.
                bool crewed = crew.Count > 0 || (crewVisit && !probeVisit);
                Mark(state, kind, kv.Key, crewed, ut, VesselOf(n), crew);
                if (crew.Count == 0 && crewVisit && probeVisit) Mark(state, kind, kv.Key, true, ut, "", null);
            }
            // Reaching space with a crew is on file once a crew has orbited.
            var orbit = Find(state, "orbit", Home);
            var space = Find(state, "space", Home);
            if (orbit != null && orbit.CrewUT >= 0 && (space == null || space.CrewUT < 0)) Mark(state, "space", Home, true, orbit.CrewUT, orbit.CrewBy, orbit.Crew);
            state.Firsts.RemoveAll(r => !r.Done);
            return Math.Abs(Fingerprint(state) - before);
        }

        static int Fingerprint(NewsState state) { return state.Firsts.Sum(r => 1 + (r.ProbeUT >= 0 ? 1 : 0) + (r.CrewUT >= 0 ? 1 : 0)); }

        static double Done(DataNode n)
        {
            foreach (var key in new[] { "completed", "completedManned", "completedUnmanned" }) { double v = Num(n, key); if (v >= 0) return v; }
            return -1;
        }

        static bool BackfillNode(NewsState state, string kind, string body, DataNode n)
        {
            double both = Num(n, "completed"), manned = Num(n, "completedManned"), unmanned = Num(n, "completedUnmanned");
            string by = VesselOf(n);
            var crew = CrewOf(n);
            if (CrewOnly.Contains(kind))
            {
                double ut = both >= 0 ? both : manned;
                if (ut < 0) return false;
                Mark(state, kind, body, true, ut, by, crew);
                return true;
            }
            if (!CrewSensitive.Contains(kind))
            {
                double ut = both >= 0 ? both : manned >= 0 ? manned : unmanned;
                if (ut < 0) return false;
                Mark(state, kind, body, false, ut, by, null);
                return true;
            }
            // The game writes "completed" once both a crew and a probe have done it (one date, the earlier of the two),
            // and "completedManned" or "completedUnmanned" while only one has.
            if (both >= 0) { Mark(state, kind, body, false, both, by, null); Mark(state, kind, body, true, both, "", crew); return true; }
            if (manned >= 0) { Mark(state, kind, body, true, manned, by, crew); return true; }
            if (unmanned >= 0) { Mark(state, kind, body, false, unmanned, by, null); return true; }
            return false;
        }

        // ------------------------------------------------------------------ telling the press

        static string Label(string kind)
        {
            switch (kind)
            {
                case "space": return "reached space";
                case "orbit": return "orbit";
                case "flyby": return "flyby";
                case "landing": return "landing";
                case "splashdown": return "splashdown";
                case "walk": return "kerbals walked on the surface";
                case "flag": return "flag planted";
                case "return-flyby": return "came home from a flyby";
                case "return-orbit": return "came home from orbit";
                case "return-surface": return "came home from the surface";
                case "spacewalk": return "spacewalk";
                case "rendezvous": return "rendezvous";
                case "docking": return "docking";
                case "station": return "space station";
                case "base": return "surface base";
                default: return kind;
            }
        }

        /// <summary>
        /// The public record for a prompt: world by world, what has been done, by probes and by crews, and where nobody has been.
        /// Empty when nothing has been done yet. No AI call; a few hundred characters for a typical save.
        /// </summary>
        public static string RecordText(NewsState state, IGameClock clock, IList<string> worlds = null)
        {
            if (state == null) return "";
            var recs = state.Firsts.Where(r => r.Done && Array.IndexOf(KindOrder, r.Kind) >= 0 && BaseScore(r.Kind, r.Body, false) > 8).ToList();
            if (recs.Count == 0) return "";
            var order = new List<string> { Home };
            if (worlds != null) foreach (var w in worlds) if (!order.Contains(w)) order.Add(w);
            foreach (var r in recs) if (!order.Contains(r.Body)) order.Add(r.Body);
            var sb = new StringBuilder();
            sb.AppendLine("WHAT THE PROGRAM HAS DONE SO FAR (the public record, canon; the public knows all of it, and anything not listed here has never been done by anyone):");
            var noCrew = new List<string>();
            foreach (var body in order)
            {
                var mine = recs.Where(r => r.Body == body).OrderBy(r => Array.IndexOf(KindOrder, r.Kind)).ToList();
                if (mine.Count == 0) continue;
                var bits = new List<string>();
                foreach (var r in mine)
                {
                    string when;
                    if (CrewSensitive.Contains(r.Kind))
                    {
                        if (r.ProbeUT >= 0 && r.CrewUT >= 0)
                            when = Math.Abs(r.ProbeUT - r.CrewUT) < 1 ? "uncrewed and crewed, first " + clock.FormatDate(r.FirstUT)
                                : "uncrewed " + clock.FormatDate(r.ProbeUT) + "; crewed " + clock.FormatDate(r.CrewUT);
                        else if (r.CrewUT >= 0) when = "crewed " + clock.FormatDate(r.CrewUT);
                        else when = "uncrewed only, " + clock.FormatDate(r.ProbeUT);
                    }
                    else if (CrewOnly.Contains(r.Kind)) when = (r.Crew.Count > 0 ? string.Join(" and ", r.Crew.Take(3).ToArray()) + ", " : "") + clock.FormatDate(r.CrewUT);
                    else when = clock.FormatDate(r.FirstUT);
                    string times = r.Times > 1 ? ", " + r.Times + " times in all" : "";
                    bits.Add((r.Kind == "flyby" && (body == "Sun" || body == "Kerbol") ? "left Kerbin for solar orbit" : Label(r.Kind)) + " (" + when + times + ")");
                }
                sb.AppendLine("- " + body + ": " + string.Join("; ", bits.ToArray()) + ".");
                if (body != Home && body != "Sun" && body != "Kerbol" && !mine.Any(r => r.CrewUT >= 0)) noCrew.Add(The(body));
            }
            if (noCrew.Count > 0) sb.AppendLine("- No kerbal has yet been to: " + string.Join(", ", noCrew.ToArray()) + " (probes only).");
            if (worlds != null)
            {
                var never = worlds.Where(w => w != Home && w != "Sun" && w != "Kerbol" && !state.Firsts.Any(r => r.Body == w && r.Done)).Select(The).ToList();
                if (never.Count > 0) sb.AppendLine("- Never visited by any craft: " + string.Join(", ", never.Take(14).ToArray()) + (never.Count > 14 ? " and " + (never.Count - 14) + " more" : "") + ".");
            }
            sb.Append("Nobody else has ever sent anything beyond Kerbin orbit, so each of these was a first for all of Kerbin, and the next thing not on this list will be too. Something already on the list several times is routine.");
            return sb.ToString();
        }
    }
}
