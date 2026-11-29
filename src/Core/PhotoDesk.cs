using System;
using System.Collections.Generic;
using System.Linq;

namespace KerbalNews
{
    /// <summary>
    /// The agency's own pictures after they leave the building: the gallery's Trash, and what the press does with a
    /// released photo. How much happens scales with how newsworthy the picture is, the way real handout photos are
    /// treated: a routine pad shot gets shared by a fan, a picture from somewhere already seen rides in the next
    /// background roundup (no call of its own), and the first picture ever released from a world becomes a story.
    /// </summary>
    public partial class NewsEngine
    {
        /// <summary>The tag on articles that are about a photograph. The sites show them as "In pictures".</summary>
        public const string PhotoTag = "in pictures";

        /// <summary>Raised with the file name when a deleted picture's file can go, so the game can remove it.</summary>
        public event Action<string> ShotFileRemoved;

        /// <summary>A gallery picture that has not been deleted, or null.</summary>
        public GalleryShot LiveShot(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            var g = State.Gallery.FirstOrDefault(x => x.Id == id);
            return g != null && !g.Deleted ? g : null;
        }

        // ------------------------------------------------------------ trash

        /// <summary>How many published articles ran this picture.</summary>
        public int ShotArticles(GalleryShot g, double now)
        {
            string key = "gallery:" + g.File;
            return State.Articles.Count(a => a.Image == key && a.PublishedUT <= now);
        }

        /// <summary>True while an article, a Snackboard post or a TV segment still shows the picture.</summary>
        public bool ShotInUse(GalleryShot g)
        {
            string key = "gallery:" + g.File;
            return State.Articles.Any(a => a.Image == key) || State.Forum.Any(t => t.Image == g.File) || State.Tv.Any(t => t.Image == key);
        }

        /// <summary>
        /// Moves one of the agency's pictures to the Trash. The press stops using it for anything new and a story that
        /// was going to be about it is dropped; what was already printed keeps its picture. Press photographers'
        /// shots are theirs, so they can't be deleted.
        /// </summary>
        public bool DeleteShot(string id, double ut)
        {
            var g = LiveShot(id);
            if (g == null || g.IsPress) return false;
            g.Deleted = true;
            g.DeletedUT = ut;
            State.WorldPending.RemoveAll(f => f.Kind == "photo" && f.Shot == id);
            State.CommunityJobs.RemoveAll(j => j.Target == "g:" + id);
            foreach (var s in State.Stories.Where(x => x.Status == StoryStatus.Pending && x.Shots.Contains(id) && !IsInFlight(x)).ToList())
            {
                s.Shots.Remove(id);
                if (s.Shots.Count == 0) State.Stories.Remove(s);
                else PhotoStoryText(s, ut);
            }
            return true;
        }

        public bool RestoreShot(string id)
        {
            var g = State.Gallery.FirstOrDefault(x => x.Id == id);
            if (g == null || !g.Deleted || g.Purged) return false;
            g.Deleted = false;
            g.DeletedUT = 0;
            return true;
        }

        /// <summary>
        /// Deletes everything in the Trash for good; returns how many. A picture something still shows keeps its file,
        /// so no article ends up with a hole in it. A small stub of each record stays for photo credits and so an
        /// imported screenshot isn't imported twice.
        /// </summary>
        public int EmptyShotTrash()
        {
            int n = 0;
            foreach (var g in State.Gallery.Where(x => x.Deleted && !x.Purged).ToList())
            {
                g.Purged = true;
                g.Comments.Clear();
                g.Look = "";
                n++;
                if (!ShotInUse(g) && ShotFileRemoved != null) ShotFileRemoved(g.File);
            }
            return n;
        }

        // ------------------------------------------------------------ what a released picture is worth

        static bool OnSurface(GalleryShot g)
        {
            string s = (g.Situation ?? "").ToUpperInvariant();
            return s == "LANDED" || s == "SPLASHED" || s == "PRELAUNCH";
        }

        static string PhotoKey(GalleryShot g) { return "photo:" + g.Body + ":" + (OnSurface(g) ? "surface" : "space"); }

        static string PhotoPlace(GalleryShot g)
        {
            return OnSurface(g) ? "the surface of " + g.Body : g.Body == "Kerbin" ? "Kerbin orbit" : "space near " + g.Body;
        }

        /// <summary>
        /// 0 routine (the pad, a climb, somewhere shown many times), 1 notable (another view of a world already shown,
        /// or the first picture from Kerbin orbit), 2 real news (the first picture ever released from a world, or from
        /// its surface). Remembers the place as shown.
        /// </summary>
        public int PhotoMagnitude(GalleryShot g, double ut)
        {
            if (g == null || g.IsPress || g.Body == "") return 0;
            bool home = g.Body == "Kerbin";
            string sit = (g.Situation ?? "").ToUpperInvariant();
            if (home && (OnSurface(g) || sit == "FLYING" || sit == "SUB_ORBITAL")) return 0;
            string key = PhotoKey(g);
            int before = State.Gallery.Count(x => x != g && x.Public && !x.IsPress && x.Body != "" && PhotoKey(x) == key);
            bool first = before == 0 && !State.WorldSeen.ContainsKey(key);
            State.WorldSeen[key] = ut;
            if (home) return first ? 1 : 0;
            if (first) return 2;
            return before < 3 ? 1 : 0;
        }

        static readonly string[] PhotoFans = { "MunGazer", "OrbitNerd42", "CausewayCam", "PadWatcherPete", "WallpaperHunter" };

        /// <summary>Files a newly released picture where its size puts it.</summary>
        void PhotoNews(GalleryShot g, double ut)
        {
            if (InSide()) return;
            int mag = PhotoMagnitude(g, ut);
            if (mag >= 2 && PhotoStory(g, ut) == null) mag = 1;   // no outlet to write it: the roundup takes it
            if (mag == 1 && Settings.WorldNews > 0)
            {
                State.WorldPending.RemoveAll(f => f.Key == "photo:" + g.Id);
                State.WorldPending.Add(new WorldFact
                {
                    Key = "photo:" + g.Id, Kind = "photo", Shot = g.Id, Body = g.Body, Sig = 2, UT = ut,
                    Headline = "In pictures: " + (g.Caption != "" ? g.Caption : "a new view from " + PhotoPlace(g)),
                    Text = PhotoFacts(g, ut, false),
                });
            }
            // Fans share the good ones every time, the routine ones now and then, and not twice a day for one craft.
            bool share = mag >= 1 || Math.Abs(OfflineWriter.StableHash("share" + g.Id)) % 2 == 0;
            if (share && Settings.SiteOn("snackboard") && !State.Forum.Any(t => t.Kind == "photo" && ut - t.UT < Day && State.Gallery.Any(x => x.File == t.Image && x.VesselId == g.VesselId)))
                FanThread(g, mag, ut);
        }

        /// <summary>What the press is told about a picture: only what the game knows about it.</summary>
        string PhotoFacts(GalleryShot g, double ut, bool first)
        {
            string s = AgencyName + " released a photograph to the public on " + Clock.FormatDate(ut) + (g.Caption != "" ? ", captioned \"" + g.Caption + "\"" : ", without a caption") + ".";
            s += " It was taken on " + Clock.FormatDate(g.UT) + (g.VesselName != "" ? " on the " + g.VesselName + " mission" : "") + (g.Body != "" ? ", from " + PhotoPlace(g) : "") + ".";
            if (first) s += " It is the first picture the agency has ever released from " + PhotoPlace(g) + ".";
            return s;
        }

        /// <summary>What the photo desk saw in a roundup item's picture, for the writer. "" until someone has looked.</summary>
        string PhotoFactLook(WorldFact f)
        {
            var g = f.Kind == "photo" ? LiveShot(f.Shot) : null;
            return g != null && g.Look != "" ? " What the picture shows: " + g.Look : "";
        }

        /// <summary>
        /// A story about the photograph itself. Pictures released close together share one story (one call); the
        /// picture is described by the AI inside that same call when it can see. Null when no outlet would run it.
        /// </summary>
        Story PhotoStory(GalleryShot g, double ut)
        {
            double sig = Math.Min(70, 20 + Significance.BodyBonus(g.Body) + (OnSurface(g) ? 10 : 0));
            var open = State.Stories.FirstOrDefault(s => s.Status == StoryStatus.Pending && s.Kind == "tip" && s.Shots.Count > 0 && !IsInFlight(s));
            if (open != null)
            {
                open.Shots.Add(g.Id);
                open.Significance = Math.Max(open.Significance, sig);
                PhotoStoryText(open, ut);
                return open;
            }
            var desks = new[] { "observer", "munmonthly", "herald", "science", "inquirer" }.Where(o => Settings.SiteOn(o)).Take(sig >= 50 ? 3 : 2).ToArray();
            if (desks.Length == 0) return null;
            var story = Tip(string.Join(",", desks), "", "", "", sig, ut + 0.4 * Day, "feature");
            story.Shots.Add(g.Id);
            story.VesselId = "";
            PhotoStoryText(story, ut);
            return story;
        }

        /// <summary>(Re)writes a photo story's brief from the pictures it still has.</summary>
        void PhotoStoryText(Story s, double ut)
        {
            var shots = s.Shots.Select(id => LiveShot(id)).Where(g => g != null).ToList();
            if (shots.Count == 0) return;
            var lead = shots[0];
            var places = shots.Select(PhotoPlace).Distinct().ToList();
            string brief = string.Join(" ", shots.Select(g => PhotoFacts(g, g.ReleasedUT > 0 ? g.ReleasedUT : ut, places.Count == 1 ? g == lead : shots.First(x => PhotoPlace(x) == PhotoPlace(g)) == g)).ToArray());
            s.Topic = brief + " This piece is about the photograph" + (shots.Count > 1 ? "s themselves" : " itself") + ": what can be seen, why a first picture from there matters, and how people are reacting to it. Do not invent mission events, crew or findings beyond this brief and the fact sheet.";
            s.TipHeadline = "First picture" + (shots.Count > 1 ? "s" : "") + " from " + string.Join(" and ", places.ToArray());
            s.TipBody = brief + (lead.Look != "" ? "\n\n" + lead.Look : "") + "\n\nNobody outside the agency had seen this view before today.";
        }

        void FanThread(GalleryShot g, int mag, double ut)
        {
            var rng = new Random(OfflineWriter.StableHash("fan" + g.Id));
            string who = PhotoFans[rng.Next(PhotoFans.Length)];
            string what = g.VesselName != "" ? g.VesselName : g.Body != "" && g.Body != "Kerbin" ? g.Body : "the space center";
            string[] titles = mag >= 2
                ? new[] { "First ever picture from " + PhotoPlace(g) + ". " + AgencyName + " just released it", "Stop what you're doing: " + AgencyName + " put out a picture from " + PhotoPlace(g) }
                : new[] { AgencyName + " just released a new photo of " + what, "New official " + what + " picture is out", "This new " + AgencyName + " photo is going straight on my wall" };
            var t = new ForumThread
            {
                Id = State.NewId("t"), Board = "launches", Kind = "photo", Title = titles[rng.Next(titles.Length)], Author = who, UT = ut + (0.02 + rng.NextDouble() * 0.1) * Day, Image = g.File,
                Body = (g.Caption != "" ? "\"" + g.Caption + "\". " : "") + "Photo: " + AgencyName + " handout.",
                Score = 30 + rng.Next(120) + mag * 150,
            };
            State.Forum.Add(t);
            // Replies cost a call, so only the pictures people would really talk about get them unprompted.
            if (mag >= 1) Queue(new CommunityJob { Target = "t:" + t.Id, Mode = "react", Count = 3, UT = ut });
            if (CommunityChanged != null) CommunityChanged();
        }
    }
}
