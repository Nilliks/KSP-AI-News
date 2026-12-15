using System;
using System.Collections.Generic;
using System.Linq;

namespace KerbalNews
{
    /// <summary>
    /// A craft that was rolled out but has not left the ground. Until it does it is not a flight: no launch, no story,
    /// no entry on the tracked list, and recovering it is not a return from anywhere.
    /// </summary>
    public class GroundCraft
    {
        public string VesselId = "", Name = "", Body = "", Site = "";
        public double UT;
        /// <summary>Where it stood when first seen. Leaving is measured from here.</summary>
        public double Lat, Lon, Alt;

        public void Save(DataNode n)
        {
            n.Add("id", VesselId); n.AddText("name", Name); n.Add("body", Body); n.AddText("site", Site);
            n.Add("ut", UT); n.Add("lat", Lat); n.Add("lon", Lon); n.Add("alt", Alt);
        }

        public static GroundCraft Load(DataNode n)
        {
            return new GroundCraft
            {
                VesselId = n.Get("id", ""), Name = n.GetText("name"), Body = n.Get("body", ""), Site = n.GetText("site"),
                UT = n.GetDouble("ut"), Lat = n.GetDouble("lat"), Lon = n.GetDouble("lon"), Alt = n.GetDouble("alt"),
            };
        }
    }

    public static class GroundTests
    {
        /// <summary>Off the ground and this far above where it stood: it has lifted off. Lower than this is a hop or a part falling over.</summary>
        public const double ClimbMeters = 100;
        /// <summary>Off the ground and this far from where it stood: it has flown away (a plane leaving the runway low).</summary>
        public const double FlownMeters = 1000;
        /// <summary>On the ground this far from where it stood: it has driven, taxied or sailed off the space centre.</summary>
        public const double DrivenMeters = 5000;
        public const int MaxHeld = 60;
        /// <summary>Raise this when the cleanup of old saves learns something new: every save then goes through it once more.</summary>
        public const int CleanVersion = 2;

        public static bool OnGround(string situation) { return situation == "PRELAUNCH" || situation == "LANDED" || situation == "SPLASHED"; }

        /// <summary>
        /// Has the craft really left the place where it was rolled out? Staging on the pad, running an engine in the clamps,
        /// dropping parts, bouncing or rolling about the space centre do not count.
        /// </summary>
        public static bool HasLeft(GroundCraft g, string body, string situation, double lat, double lon, double alt, double bodyRadius)
        {
            if (g == null) return true;
            if (!string.IsNullOrEmpty(body) && g.Body != "" && body != g.Body) return true;
            if (situation == "ORBITING" || situation == "SUB_ORBITAL" || situation == "ESCAPING") return true;
            double far = Distance(g.Lat, g.Lon, lat, lon, bodyRadius);
            if (OnGround(situation)) return far >= DrivenMeters;
            return alt - g.Alt >= ClimbMeters || far >= FlownMeters;
        }

        /// <summary>Distance over the ground between two points, in metres.</summary>
        public static double Distance(double lat1, double lon1, double lat2, double lon2, double radius)
        {
            if (radius <= 0) return 0;
            const double rad = Math.PI / 180;
            double a = Math.Sin((lat2 - lat1) * rad / 2), b = Math.Sin((lon2 - lon1) * rad / 2);
            double h = a * a + Math.Cos(lat1 * rad) * Math.Cos(lat2 * rad) * b * b;
            return 2 * radius * Math.Asin(Math.Min(1, Math.Sqrt(Math.Max(0, h))));
        }

        /// <summary>What the trackers measured, for the writers: the press may not claim more than this.</summary>
        public static string FlightFacts(TrackedVessel t, Story story)
        {
            if (t == null || !t.Watched || story == null) return "";
            string name = t.Craft != null && t.Craft.VesselName != "" ? t.Craft.VesselName : "the craft";
            // Anything it did beyond the home world is told by its own events.
            if (t.Flags.Any(f => f.StartsWith("orbit:") || f.StartsWith("soi:"))) return "";
            if (t.Space)
                return story.HasEvent(EventTypes.Launch) ? "TRACKING DATA (fact): " + name + " climbed above the atmosphere into space on this flight. It did not reach orbit." : "";
            if (t.PeakAlt < 0) return "";
            double km = t.PeakAlt / 1000.0;
            string peak = km < 1 ? Math.Round(t.PeakAlt / 10) * 10 + " m" : km < 20 ? km.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " km" : Math.Round(km) + " km";
            return "TRACKING DATA (fact): " + name + " has NOT reached space or orbit. Its highest altitude so far was about " + peak
                + ". No article, comment or post may say or imply that it reached space, orbit or another world.";
        }
    }

    public partial class NewsEngine
    {
        /// <summary>The craft, if it is being held as "rolled out, not flown".</summary>
        public GroundCraft Ground(string vesselId)
        {
            GroundCraft g;
            return vesselId != null && State.Ground.TryGetValue(vesselId, out g) ? g : null;
        }

        /// <summary>The craft has been rolled out and has not flown, so nothing about it is news yet.</summary>
        public bool IsGroundTest(string vesselId) { return Ground(vesselId) != null; }

        /// <summary>Start holding a craft as "on the ground". False when it is already a known flight or already held.</summary>
        public bool HoldOnGround(GroundCraft g)
        {
            if (g == null || string.IsNullOrEmpty(g.VesselId) || IsTracked(g.VesselId) || State.Ground.ContainsKey(g.VesselId)) return false;
            State.Ground[g.VesselId] = g;
            // Craft that vanished without the game saying so (another mod removing them) must not pile up.
            while (State.Ground.Count > GroundTests.MaxHeld)
                State.Ground.Remove(State.Ground.Values.OrderBy(x => x.UT).First().VesselId);
            return true;
        }

        /// <summary>The craft was recovered, scrapped or destroyed where it stood. It was never a flight.</summary>
        public bool DropGround(string vesselId) { return vesselId != null && State.Ground.Remove(vesselId); }

        /// <summary>The craft has really left the ground: from here on it is a flight like any other.</summary>
        public TrackedVessel ConfirmLaunch(string vesselId, CraftSnapshot craft, double ut)
        {
            if (string.IsNullOrEmpty(vesselId)) return null;
            DropGround(vesselId);
            TrackLaunch(vesselId, craft, ut);
            var t = Tracked(vesselId);
            if (t != null) t.Watched = true;
            try { PostPadShot(vesselId, ut); } catch (Exception) { }
            return t;
        }

        /// <summary>Where a followed flight is now. Keeps the highest point and whether it has been to space.</summary>
        public void NoteFlight(string vesselId, double altitude, bool onHomeWorld, bool inSpace)
        {
            var t = Tracked(vesselId);
            if (t == null || !t.Watched) return;
            if (onHomeWorld && altitude > t.PeakAlt) t.PeakAlt = altitude;
            if (inSpace) t.Space = true;
        }

        /// <summary>
        /// A story from a save made before craft were held on the ground: the craft "launched" and was recovered, and nothing
        /// in between says it was ever in the air (every real flight comes down as a landing, a splashdown or a loss first).
        /// </summary>
        public static bool WasGroundTest(Story s)
        {
            if (s == null || s.Kind != "mission" || string.IsNullOrEmpty(s.VesselId)) return false;
            if (!s.HasEvent(EventTypes.Launch) || !s.HasEvent(EventTypes.Recovery)) return false;
            return s.Events.All(e => e.Type == EventTypes.Launch || e.Type == EventTypes.Recovery || e.Type == EventTypes.Milestone && e.Detail == "first launch");
        }

        /// <summary>
        /// The same, where the old version only noted the recovery: the craft came from a launch site and the tracked list
        /// knows of nothing it ever did except being recovered (a real flight leaves "orbit", "landed", "splashed"... there).
        /// </summary>
        bool WasRecoveredOffThePad(Story s)
        {
            if (s == null || s.Kind != "mission" || string.IsNullOrEmpty(s.VesselId) || s.Events.Count == 0) return false;
            if (!s.Events.All(e => e.Type == EventTypes.Recovery)) return false;
            var t = Tracked(s.VesselId);
            return t != null && !t.Watched && t.Craft != null && t.Craft.LaunchSite != ""
                && t.Flags.Contains("recovered") && t.Flags.All(f => f == "recovered") && s.Events.All(e => e.UT >= t.LaunchUT);
        }

        /// <summary>A flight this version saw leave the ground is real, however short: never cleaned out when the cleanup runs again.</summary>
        bool WasWatched(Story s)
        {
            var t = Tracked(s.VesselId);
            return t != null && t.Watched && s.Events.Any(e => e.Type == EventTypes.Launch && Math.Abs(e.UT - t.LaunchUT) < Day);
        }

        /// <summary>
        /// Takes out the spotters' pad and liftoff posts about things that never flew: the outings just removed, and craft (or
        /// kerbals walking about on the pad) the press has no flight and no mission story of. A craft still waiting on the pad
        /// gets its post when it really launches. The pictures stay in the gallery, and so does a thread the director took part in.
        /// </summary>
        void CleanSpotterThreads(List<KeyValuePair<string, double>> outings)
        {
            foreach (var t in State.Forum.Where(x => x.Image != "").ToList())
            {
                var g = State.Gallery.FirstOrDefault(x => x.IsPress && x.File == t.Image && (x.Kind == "pad" || x.Kind == "liftoff"));
                if (g == null || g.VesselId == "") continue;
                bool test = outings.Any(o => o.Key == g.VesselId && Math.Abs(g.UT - o.Value) < Day);
                bool neverFlew = !IsTracked(g.VesselId) && !State.Stories.Any(s => s.Kind == "mission" && (s.VesselId == g.VesselId || s.Events.Any(e => e.VesselId == g.VesselId)));
                if (!test && !neverFlew) continue;
                if (t.Player || t.Agency || t.Vote != 0 || t.Comments.Any(c => c.Player || c.Agency || c.Vote != 0)) continue;
                State.Forum.Remove(t);
                State.CommunityJobs.RemoveAll(j => j.Target == "t:" + t.Id);
            }
        }

        /// <summary>
        /// A craft the old version listed as a flight though it has done nothing at all since it was rolled out to the launch pad:
        /// back to "on the ground". If it did leave, the ground watch sees that at once and reports the launch.
        /// </summary>
        void HoldIdlePadCraft()
        {
            foreach (var t in State.Tracked.Values.Where(x => !x.Watched && x.Flags.Count == 0 && x.History.Count == 0 && x.Craft != null && x.Craft.LaunchSite == "the KSC launch pad").ToList())
            {
                if (State.Stories.Any(s => s.VesselId == t.VesselId)) continue;
                State.Tracked.Remove(t.VesselId);
                HoldOnGround(new GroundCraft { VesselId = t.VesselId, Name = t.Craft.VesselName, Body = "Kerbin", Site = t.Craft.LaunchSite, UT = t.LaunchUT, Lat = -0.0972, Lon = -74.5577, Alt = 72 });
            }
        }

        /// <summary>
        /// Once per save: takes out what earlier versions published about craft that never left the pad. The coverage, posts,
        /// threads and mail go; the kerbals lose the flight that was not one; the craft leaves the tracked list and its Kerbopedia flights.
        /// Returns how many such stories were removed.
        /// </summary>
        public int CleanGroundTests()
        {
            if (State.GroundCleaned) return 0;
            State.GroundCleanVersion = GroundTests.CleanVersion;
            var outings = new List<KeyValuePair<string, double>>();
            int n = 0;
            foreach (var story in State.Stories.Where(s => WasGroundTest(s) && !WasWatched(s) || WasRecoveredOffThePad(s)).ToList())
            {
                if (story == inFlight) continue;
                n++;
                string id = story.Id, vessel = story.VesselId;
                var launches = story.Events.Where(e => e.Type == EventTypes.Launch).ToList();
                double launched = launches.Count > 0 ? launches.Min(e => e.UT) : Tracked(vessel).LaunchUT;
                outings.Add(new KeyValuePair<string, double>(vessel, launched));
                State.Stories.Remove(story);
                State.Articles.RemoveAll(a => a.StoryId == id);
                State.Archive.RemoveAll(a => a.StoryId == id);
                State.Social.RemoveAll(p => p.StoryId == id);
                State.Forum.RemoveAll(t => t.StoryId == id);
                State.Tv.RemoveAll(t => t.StoryId == id);
                State.Mail.RemoveAll(m => m.StoryId == id);
                var tv = Tracked(vessel);
                // Only the entry of that outing: the game reuses a craft's id, so a later real flight may hold it now.
                if (tv != null && tv.Flags.Contains("recovered") && Math.Abs(tv.LaunchUT - launched) < Day) State.Tracked.Remove(vessel);
                foreach (var page in State.Wiki.Values)
                    page.Flights.RemoveAll(f => f.VesselId == vessel && Math.Abs(f.LaunchUT - launched) < Day);
                foreach (var e in story.Events)
                {
                    if (e.Type == EventTypes.Milestone)
                    {
                        if (State.Records.RemoveAll(r => r.StartsWith("first launch (")) > 0) State.OwedFirstLaunch = true;
                        continue;
                    }
                    string when = Clock.FormatDate(e.UT) + ": ";
                    foreach (var name in e.Crew)
                    {
                        CrewFame c;
                        if (!State.Crew.TryGetValue(name, out c)) continue;
                        if (e.Type == EventTypes.Launch)
                        {
                            c.Log.RemoveAll(l => l.StartsWith(when) && l.Contains("launched"));
                            if (!c.Vessels.Remove(vessel) || c.Flights <= 0) continue;
                            c.Flights--;
                            if (c.Flights == 0) { c.FirstFlightUT = -1; c.LastFlightUT = -1; }
                        }
                        else c.Log.RemoveAll(l => l.StartsWith(when + "came home"));
                    }
                }
            }
            HoldIdlePadCraft();
            CleanSpotterThreads(outings);
            return n;
        }
    }
}
