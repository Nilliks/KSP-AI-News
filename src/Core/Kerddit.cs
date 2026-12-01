using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace KerbalNews
{
    /// <summary>The idea for one post an ordinary member starts on Kerddit, with the facts from the save it may use.</summary>
    public class ForumSeed
    {
        /// <summary>"agency" (the agency's own community) or "space" (general space talk).</summary>
        public string Sub = NewsEngine.SubAgency;
        public string Kind = "", Board = "general";
        /// <summary>What the AI may use. Nothing else is true.</summary>
        public string Facts = "";
        /// <summary>The same facts as words for the template writer.</summary>
        public Dictionary<string, string> Vars = new Dictionary<string, string>();
        /// <summary>A take the community votes down (a conspiracy theory, a made-up leak).</summary>
        public bool Dumb;
        /// <summary>How much attention it draws: 1 quiet, 3 busy.</summary>
        public int Heat = 1;
        /// <summary>A released photo shown with the post, or an article it links to.</summary>
        public string Image = "", Link = "";
    }

    /// <summary>One of Kerddit's regulars: a name people recognise from thread to thread.</summary>
    public class KerdditUser
    {
        public string Handle = "", Flair = "", Persona = "";
        /// <summary>The kinds of post this one tends to start.</summary>
        public string[] Starts = new string[0];
        /// <summary>The resident crank: the one whose takes get voted down.</summary>
        public bool Crank;
    }

    /// <summary>
    /// Kerddit has two communities: k/space for general space talk, and one named after the player's agency. People post in
    /// both on their own: wishes, guesses, craft and crew fandom, complaints, leaks, memes, questions, sightings. Every post
    /// starts from something real in the save. The posts ride in the background news call, so they cost no extra request.
    /// </summary>
    public partial class NewsEngine
    {
        public const string SubAgency = "agency", SubSpace = "space";

        /// <summary>The agency community's name, from the agency name the player chose: "Kerbal Space Center" gives "KerbalSpaceCenter".</summary>
        public string AgencySub
        {
            get
            {
                string s = SubSlug(State.Profile.Name);
                if (s.Length > 24 || s.Length < 2) { string shortName = SubSlug(State.Profile.ShortName); if (shortName.Length >= 2) s = shortName; }
                if (s.Length < 2) s = "TheAgency";
                return s.Length > 24 ? s.Substring(0, 24) : s;
            }
        }

        public static string SubSlug(string name)
        {
            var sb = new StringBuilder();
            bool up = true;
            foreach (char c in name ?? "")
            {
                if (char.IsLetterOrDigit(c)) { sb.Append(up ? char.ToUpperInvariant(c) : c); up = false; }
                else up = true;
            }
            return sb.ToString();
        }

        public string SubName(string sub) { return "k/" + (sub == SubSpace ? "space" : AgencySub); }

        /// <summary>Posts per batch for the "people posting on their own" setting (0 off, 1 a little, 2 normal, 3 lots).</summary>
        public int ForumBatch { get { return !Settings.SiteOn("kerddit") ? 0 : Settings.ForumPosts >= 3 ? 5 : Settings.ForumPosts == 2 ? 3 : Settings.ForumPosts == 1 ? 1 : 0; } }
        double ForumAloneDays { get { return Settings.ForumPosts >= 3 ? 1.5 : Settings.ForumPosts == 2 ? 3 : 6; } }

        public const string ModHandle = "KerdditMods", BotHandle = "LaunchBot";

        /// <summary>The regulars. The first ten also comment under news articles, so readers meet them everywhere.</summary>
        public static readonly List<KerdditUser> Regulars = new List<KerdditUser>
        {
            new KerdditUser { Handle = "RetiredRocketeer_Bob", Flair = "Retired KSC engineer", Persona = "retired KSC engineer, precise, nostalgic, corrects technical errors", Starts = new[] { "armchair", "craft" } },
            new KerdditUser { Handle = "JebFan4Ever", Flair = "Jeb superfan", Persona = "Jebediah superfan, all caps when excited", Starts = new[] { "crew", "craft" } },
            new KerdditUser { Handle = "TaxpayerTed", Flair = "Budget hawk", Persona = "budget hawk, asks what everything costs", Starts = new[] { "cost", "gap" } },
            new KerdditUser { Handle = "TruthOrbiter", Flair = "Just asking questions", Persona = "conspiracy theorist who thinks landings are staged in the SPH; always voted down", Starts = new[] { "conspiracy" }, Crank = true },
            new KerdditUser { Handle = "MunGazer", Flair = "Backyard astronomer", Persona = "amateur astronomer, tracks vessels with a backyard telescope", Starts = new[] { "sighting", "sky", "til" } },
            new KerdditUser { Handle = "SnackHatchSally", Flair = "KSC cafeteria", Persona = "KSC cafeteria worker, insider gossip, warm", Starts = new[] { "leak", "crew" } },
            new KerdditUser { Handle = "Dr_Linmy_Kerman", Flair = "Astrophysicist", Persona = "university astrophysicist, measured, cites data", Starts = new[] { "science", "til" } },
            new KerdditUser { Handle = "ConcernedMom_Kerbin", Flair = "Worried parent", Persona = "worried about crew safety and debris falling on houses", Starts = new[] { "stuck", "debris" } },
            new KerdditUser { Handle = "DebrisCounter", Flair = "Keeps the junk tally", Persona = "keeps a running tally of orbital junk, dry humor", Starts = new[] { "debris" } },
            new KerdditUser { Handle = "FirstTimeReader", Flair = "New here", Persona = "new to space news, asks simple questions", Starts = new[] { "beginner" } },
            new KerdditUser { Handle = "delta_v_dana", Flair = "Armchair engineer", Persona = "armchair engineer, sure of herself, loves a diagram, sometimes right", Starts = new[] { "armchair", "next", "mystery" } },
            new KerdditUser { Handle = "padcam_pete", Flair = "Pad photographer", Persona = "camps on the causeway with a long lens, knows every rollout", Starts = new[] { "photo", "craft", "gap" } },
            new KerdditUser { Handle = "munwalker88", Flair = "Go farther", Persona = "always wants the next destination, impatient, hopeful", Starts = new[] { "wish", "land", "poll" } },
            new KerdditUser { Handle = "staging_error", Flair = "Meme department", Persona = "posts jokes, never serious, calls out reposts", Starts = new[] { "meme", "roast" } },
            new KerdditUser { Handle = "kerbin_night_owl", Flair = "Night sky watcher", Persona = "stays up to watch satellites pass, shares viewing times", Starts = new[] { "sighting", "sky" } },
            new KerdditUser { Handle = "hohmann_helper", Flair = "Explains orbits", Persona = "patiently explains orbital mechanics in plain words to anyone who asks", Starts = new[] { "til", "science" } },
            new KerdditUser { Handle = "orbit_or_bust", Flair = "Rival watcher", Persona = "follows the small rival programs, admits they are far behind", Starts = new[] { "rival", "link" } },
            new KerdditUser { Handle = "eve_was_a_mistake", Flair = "Pessimist", Persona = "expects every mission to go wrong, grudgingly pleased when it doesn't", Starts = new[] { "roast", "cost", "gap" } },
            new KerdditUser { Handle = "not_a_ksc_intern", Flair = "Definitely not an intern", Persona = "hints at inside knowledge, never gives a source, right about half the time", Starts = new[] { "leak", "mystery", "next" } },
            new KerdditUser { Handle = "dres_is_real", Flair = "Dres believer", Persona = "running joke that nobody believes Dres exists; brings it up everywhere", Starts = new[] { "wish", "meme", "poll" } },
        };

        public static KerdditUser Regular(string handle) { return Regulars.FirstOrDefault(r => string.Equals(r.Handle, handle, StringComparison.OrdinalIgnoreCase)); }

        /// <summary>What shows next to a name: Moderator, Bot, or a regular's flair. "" for a passer-by.</summary>
        public static string UserFlair(string handle)
        {
            if (handle == ModHandle) return "Moderator";
            if (handle == BotHandle) return "Bot";
            var r = Regular(handle);
            return r != null ? r.Flair : "";
        }

        /// <summary>Karma: every vote on everything they ever posted, on top of what they had before the save began.</summary>
        public int Karma(string handle)
        {
            var r = Regular(handle);
            int h = Math.Abs(OfflineWriter.StableHash("karma" + handle));
            int k = r != null ? (r.Crank ? -400 - h % 900 : 1500 + h % 24000) : handle == ModHandle || handle == BotHandle ? 1 : h % 900;
            foreach (var t in State.Forum)
            {
                if (t.Author == handle && !t.Player) k += t.Score;
                foreach (var c in t.Comments) if (c.Author == handle && !c.Player) k += c.Likes;
            }
            return k;
        }

        /// <summary>
        /// How many people have joined a community. It grows with everything the agency does that makes the news,
        /// so a busy, successful program has a busy forum.
        /// </summary>
        public int SubMembers(string sub)
        {
            double fame = State.Stories.Where(s => s.Kind != "filler").Sum(s => Math.Max(0, s.Significance)) + State.Records.Count * 40;
            return sub == SubSpace ? 48200 + (int)(fame * 21) + State.Forum.Count * 3 : 2100 + (int)(fame * 34) + State.Forum.Count * 9;
        }

        /// <summary>People reading right now: a small, restless share of the members.</summary>
        public int SubOnline(string sub, double ut)
        {
            int h = Math.Abs(OfflineWriter.StableHash(sub + Math.Floor(ut / (Day / 6))));
            return Math.Max(3, (int)(SubMembers(sub) * (0.004 + (h % 100) / 100.0 * 0.011)));
        }

        static readonly string[] ForumHandles =
        {
            "apoapsis_andy", "delta_v_dana", "munwalker88", "boosterback", "kerbin_night_owl", "snacks_in_orbit", "padcam_pete", "gravity_turn_gus", "orbit_or_bust", "minmus_mint",
            "throttle_up", "staging_error", "launch_window_lou", "retrograde_ron", "hohmann_helper", "telescope_tess", "second_stage_sam", "ksc_local", "causeway_camper", "maxq_maggie",
            "not_a_ksc_intern", "probe_core_paul", "solar_panel_sue", "aerobrake_abby", "low_orbit_lars", "vab_tourist", "countdown_carl", "tiny_lander", "dres_is_real", "eve_was_a_mistake",
        };

        string ForumHandle(Random rng, ICollection<string> used)
        {
            for (int i = 0; i < 12; i++)
            {
                var cast = Regulars.Where(r => !r.Crank).ToList();
                string h = rng.Next(2) == 0 ? cast[rng.Next(cast.Count)].Handle : ForumHandles[rng.Next(ForumHandles.Length)];
                if (used == null || !used.Contains(h)) { if (used != null) used.Add(h); return h; }
            }
            return ForumHandles[rng.Next(ForumHandles.Length)];
        }

        // ------------------------------------------------------------ when

        /// <summary>With background news off there is no roundup to ride in, so the posts keep their own clock.</summary>
        void TickForum(double ut, bool allowCalls)
        {
            if (ForumBatch == 0 || WorldScan == null || InSide()) return;   // no game attached: nothing to post about
            if (Settings.WorldNews > 0) return;   // they ride in the roundup
            if (State.LastForumUT < 0) { State.LastForumUT = ut; return; }
            if (ut - State.LastForumUT < ForumAloneDays * Day || WorldBusy) return;
            if (Settings.CanCallAi && !allowCalls) return;
            var seeds = PickForum(ut);
            if (seeds.Count > 0) WriteWorld(new List<WorldFact>(), seeds, ut);
        }

        /// <summary>Writes a batch of community posts now (self-test and debugging).</summary>
        public bool ForumPostsNow(double ut)
        {
            if (WorldBusy) return false;
            var seeds = PickForum(ut);
            if (seeds.Count == 0) return false;
            WriteWorld(new List<WorldFact>(), seeds, ut);
            return true;
        }

        // ------------------------------------------------------------ what people post about

        /// <summary>Picks the next few posts: a mix of both communities, and not the same kind twice in a row.</summary>
        public List<ForumSeed> PickForum(double ut)
        {
            int n = ForumBatch;
            var pick = new List<ForumSeed>();
            if (n == 0) return pick;
            State.LastForumUT = ut;
            EnsureForumBasics(ut);
            var rng = new Random(OfflineWriter.StableHash("forum" + Math.Floor(ut / Day) + ":" + State.Forum.Count));
            var all = ForumIdeas(ut, rng).OrderBy(x => rng.Next()).ToList();
            Func<ForumSeed, bool> stale = s =>
            {
                double last;
                string v;
                return State.WorldMemo.TryGetValue("forum:" + s.Kind, out v) && double.TryParse(v, NumberStyles.Float, DInv, out last) && ut - last < 8 * Day && ut >= last;
            };
            var fresh = all.Where(s => !stale(s)).ToList();
            var pool = fresh.Concat(all.Where(s => !fresh.Contains(s))).ToList();
            // At least one from each community when there is room for two.
            if (n >= 2)
                foreach (string sub in new[] { SubAgency, SubSpace })
                {
                    var s = pool.FirstOrDefault(x => x.Sub == sub);
                    if (s != null) pick.Add(s);
                }
            foreach (var s in pool)
                if (pick.Count < n && !pick.Any(p => p.Kind == s.Kind)) pick.Add(s);
            foreach (var s in pick) State.WorldMemo["forum:" + s.Kind] = ut.ToString("R", DInv);
            return pick.OrderBy(x => rng.Next()).ToList();
        }

        static string List(IEnumerable<string> items) { return string.Join(", ", items.ToArray()); }

        /// <summary>Every post that the save can back up right now.</summary>
        public List<ForumSeed> ForumIdeas(double ut, Random rng)
        {
            var ideas = new List<ForumSeed>();
            string agency = AgencyName;
            List<BodyInfo> bodies = null;
            try { bodies = Bodies != null ? Bodies() : null; } catch (Exception) { bodies = null; }
            if (bodies == null || bodies.Count < 2) bodies = StockBodies();
            var home = bodies.FirstOrDefault(x => x.Name == "Kerbin") ?? bodies.FirstOrDefault(x => !x.Star && x.Parent != "" && bodies.Any(s => s.Star && s.Name == x.Parent));
            string homeName = home != null ? home.Name : "Kerbin";
            var reach = AgencyReach();
            reach[homeName] = "landed";
            var worlds = bodies.Where(x => !x.Star && x.Name != homeName).ToList();
            var never = worlds.Where(x => !reach.ContainsKey(x.Name)).ToList();
            var orbited = worlds.Where(x => reach.ContainsKey(x.Name) && reach[x.Name] == "visited" && x.Gravity > 0 && x.RadiusKm < 3000).ToList();
            var landed = worlds.Where(x => reach.ContainsKey(x.Name) && reach[x.Name] == "landed").ToList();
            var been = reach.Keys.Where(k => k != homeName).ToList();
            string reachText = been.Count > 0 ? agency + " has reached: " + List(been) + "." : agency + " has not yet gone beyond " + homeName + ".";
            string neverText = never.Count > 0 ? " It has never been to: " + List(never.Take(8).Select(x => x.Name)) + "." : "";
            var d = Digest();

            Func<string, string, string, string, ForumSeed> seed = (sub, kind, board, facts) =>
            {
                var s = new ForumSeed { Sub = sub, Kind = kind, Board = board, Facts = facts };
                s.Vars["agency"] = agency;
                s.Vars["home"] = homeName;
                ideas.Add(s);
                return s;
            };
            // Nearer worlds come up more often than the far edge of the system.
            Func<List<BodyInfo>, BodyInfo> near = list =>
            {
                if (list.Count == 0) return null;
                var close = list.Where(x => x.Parent == homeName || (home != null && x.Parent == home.Parent && Math.Abs(x.OrbitKm - home.OrbitKm) < home.OrbitKm * 0.6) || reach.ContainsKey(x.Parent)).ToList();
                var from = close.Count > 0 && rng.Next(3) > 0 ? close : list;
                return from[rng.Next(from.Count)];
            };

            // ---- the agency's own community ----
            var wish = near(never);
            if (wish != null)
            {
                var s = seed(SubAgency, "wish", "missions", "A fan wishes " + agency + " would go to " + wish.Name + ", which it has never visited. " + BodyLine(wish, bodies, homeName) + " " + reachText + " The agency has announced no such trip.");
                s.Vars["body"] = wish.Name; s.Heat = 2;
            }
            var land = near(orbited);
            if (land != null)
            {
                var s = seed(SubAgency, "land", "missions", "A fan asks when " + agency + " will land on " + land.Name + ". It has been there but never landed. " + BodyLine(land, bodies, homeName) + " The agency has announced no landing.");
                s.Vars["body"] = land.Name; s.Heat = 2;
            }
            var options = never.Concat(orbited).OrderBy(x => rng.Next()).Take(4).Select(x => x.Name).ToList();
            if (options.Count >= 2)
            {
                var s = seed(SubAgency, "poll", "general", "A member runs an informal vote on where " + agency + " should go next. The choices: " + List(options) + ". " + reachText + " Replies vote, argue and joke; nothing is official.");
                s.Vars["a"] = options[0]; s.Vars["b"] = options[1]; if (options.Count > 2) s.Vars["c"] = options[2];
                s.Heat = 2;
            }

            var flights = State.Stories.Where(x => x.Kind == "mission" && x.Craft != null && x.Craft.VesselName != "").OrderByDescending(x => x.CreatedUT).ToList();
            var lastFlight = flights.FirstOrDefault();
            var open = flights.Where(x => !x.Silent).Take(6).ToList();
            {
                var s = seed(SubAgency, "next", "general", "A member guesses what " + agency + " will launch next. " + reachText + neverText
                    + (lastFlight != null ? " Its most recent launch was " + lastFlight.Craft.VesselName + ", " + FmtDays(Math.Max(0, (ut - lastFlight.CreatedUT) / Day)) + " days ago." : " It has not launched anything yet.")
                    + " Nobody knows the real plan: these are guesses.");
                if (lastFlight != null) s.Vars["vessel"] = lastFlight.Craft.VesselName;
                s.Heat = 2;
            }
            if (open.Count > 0)
            {
                var f = open[rng.Next(open.Count)];
                bool roast = rng.Next(3) == 0;
                var s = seed(SubAgency, roast ? "roast" : "craft", "launches", (roast ? "A member gently roasts the look of " : "A fan shows appreciation for ") + CraftLine(f.Craft) + " Replies rate it, name their own favorites" + (open.Count > 1 ? " (other recent craft: " + List(open.Where(x => x != f).Select(x => x.Craft.VesselName).Distinct().Take(4)) + ")" : "") + " and argue about looks.");
                s.Vars["vessel"] = f.Craft.VesselName;
                if (f.Craft.Parts > 0) s.Vars["parts"] = f.Craft.Parts.ToString(DInv);
                if (f.Craft.HeightM > 0) s.Vars["height"] = Math.Round(f.Craft.HeightM).ToString(DInv);
                if (f.Craft.MassTons > 0) s.Vars["mass"] = Math.Round(f.Craft.MassTons).ToString(DInv);
            }
            var quiet = flights.FirstOrDefault(x => x.Silent && ut - x.CreatedUT < 40 * Day);
            if (quiet != null)
            {
                var s = seed(SubAgency, "mystery", "launches", "Members guess what " + quiet.Craft.VesselName + " was really for. " + agency + " launched it without sharing any details, so nobody outside knows its specs or its purpose. Every guess is only a guess, and replies should say so.");
                s.Vars["vessel"] = quiet.Craft.VesselName; s.Heat = 3;
            }
            var fail = State.Stories.Where(x => ut - x.CreatedUT < 40 * Day && x.Events.Any(e => e.Type == EventTypes.Failure)).OrderByDescending(x => x.CreatedUT).FirstOrDefault();
            if (fail != null)
            {
                var e = fail.Events.First(x => x.Type == EventTypes.Failure);
                string name = e.VesselName != "" ? e.VesselName : fail.Craft != null ? fail.Craft.VesselName : "the last flight";
                var s = seed(SubAgency, "armchair", "launches", "Armchair engineers argue about why " + name + " failed and how they would have built it. What is publicly known: " + (e.Detail != "" ? e.Detail : "it failed" + (e.Body != "" ? " at " + e.Body : "")) + "."
                    + (fail.Craft != null && !fail.Silent ? " The craft: " + CraftLine(fail.Craft) : "") + " None of them has inside knowledge; a retired engineer may correct the worst takes.");
                s.Vars["vessel"] = name; s.Heat = 3;
            }

            var crew = State.Crew.Values.Where(c => c.Name != "" && (c.OnRoster || c.Flights > 0)).ToList();
            var alive = crew.Where(c => !c.Dead).OrderByDescending(c => c.Flights).Take(8).ToList();
            if (alive.Count > 0)
            {
                var c = alive[rng.Next(alive.Count)];
                var s = seed(SubAgency, "crew", "general", "A fan thread about the kerbonaut " + c.Name + (c.Trait != "" ? ", a " + c.Trait.ToLowerInvariant() : "") + " with " + c.Flights + (c.Flights == 1 ? " flight" : " flights")
                    + (c.RosterStatus == "assigned" && c.VesselName != "" ? ", now aboard " + c.VesselName + (c.Where != "" ? " (" + c.Where + ")" : "") : ", now at the space center") + "." + (c.Highlights.Count > 0 ? " Known for: " + List(c.Highlights.Skip(Math.Max(0, c.Highlights.Count - 3))) + "." : "")
                    + " People name their own favorite kerbonauts" + (alive.Count > 1 ? " (others on the roster: " + List(alive.Where(x => x != c).Take(5).Select(x => x.Name)) + ")" : "") + ".");
                s.Vars["kerbal"] = c.Name; s.Vars["kerbal_first"] = c.Name.Split(' ')[0];
            }
            var away = crew.Where(c => !c.Dead && c.RosterStatus == "assigned" && c.VesselName != "" && c.Where != "" && c.Where.IndexOf(homeName, StringComparison.OrdinalIgnoreCase) < 0 && c.Where != "on the launch pad").ToList();
            if (away.Count > 0)
            {
                var c = away[rng.Next(away.Count)];
                var s = seed(SubAgency, "stuck", "missions", "A worried fan asks how " + c.Name + " is doing, far from home aboard " + c.VesselName + " (" + c.Where + "). Others reassure them or share the worry. Nobody knows more than that; do not invent an emergency or a return date.");
                s.Vars["kerbal"] = c.Name; s.Vars["kerbal_first"] = c.Name.Split(' ')[0]; s.Vars["vessel"] = c.VesselName; s.Vars["where"] = c.Where; s.Heat = 2;
            }
            var lost = crew.Where(c => c.Dead).ToList();
            if (lost.Count > 0)
            {
                var c = lost[rng.Next(lost.Count)];
                var s = seed(SubAgency, "memorial", "general", "A quiet memorial post for the kerbonaut " + c.Name + ", who died" + (c.DiedOn != "" ? " on " + c.DiedOn : "") + (c.DiedUT >= 0 ? " on " + Clock.FormatDate(c.DiedUT) : "") + " after " + c.Flights + (c.Flights == 1 ? " flight" : " flights") + ". Respectful and sad, no jokes. Do not invent how it happened.");
                s.Vars["kerbal"] = c.Name; s.Vars["kerbal_first"] = c.Name.Split(' ')[0]; s.Heat = 3;
            }

            if (d != null && d.Debris >= 4)
            {
                var s = seed(SubAgency, "debris", "policy", "A member complains about the junk " + agency + " leaves in space: trackers count " + d.Debris + " pieces of debris right now"
                    + (d.DebrisByBody.Count > 0 ? " (" + List(d.DebrisByBody.OrderByDescending(kv => kv.Value).Take(3).Select(kv => kv.Value + " around " + kv.Key)) + ")" : "") + ". Some agree, some say it is the price of flying.");
                s.Vars["n"] = d.Debris.ToString(DInv);
            }
            if (lastFlight != null && ut - lastFlight.CreatedUT > 12 * Day)
            {
                var s = seed(SubAgency, "gap", "general", "A member complains that " + agency + " has not launched anything in " + FmtDays((ut - lastFlight.CreatedUT) / Day) + " days (the last was " + lastFlight.Craft.VesselName + "). Others guess why. Nobody knows the reason.");
                s.Vars["days"] = Math.Round((ut - lastFlight.CreatedUT) / Day).ToString(DInv); s.Vars["vessel"] = lastFlight.Craft.VesselName;
            }
            if (flights.Count > 0)
            {
                var s = seed(SubAgency, "cost", "policy", "A member complains about what the space program costs and asks what Kerbin gets for it." + (d != null && d.Career != "" ? " Public figures: " + d.Career + "." : "") + " " + flights.Count + " recent launches are on record. Others defend the spending. Do not invent prices.");
                s.Vars["n"] = flights.Count.ToString(DInv);
            }
            {
                var about = near(never);
                var s = seed(SubAgency, "leak", "general", "A \"my cousin works at the space center\" post: an unverified leak claiming " + agency + " is quietly working on "
                    + (about != null ? "something to do with " + about.Name : "something big") + ". It has no proof and may be nonsense. Nobody confirms it. Replies ask for a source, mock it, or half believe it. " + reachText);
                if (about != null) s.Vars["body"] = about.Name;
                s.Dumb = rng.Next(2) == 0; s.Heat = 2;
            }
            {
                var s = seed(SubAgency, "meme", "memes", "A low-effort joke post about " + agency + (lastFlight != null ? ", for example about " + lastFlight.Craft.VesselName : "") + (alive.Count > 0 ? " or the kerbonaut " + alive[0].Name : "") + ". One line, forum humor, harmless. Since pictures can't be posted, the joke is all text.");
                if (lastFlight != null) s.Vars["vessel"] = lastFlight.Craft.VesselName;
                if (alive.Count > 0) s.Vars["kerbal_first"] = alive[rng.Next(alive.Count)].Name.Split(' ')[0];
            }

            // ---- general space talk ----
            if (d != null && d.Satellites + d.Stations > 0)
            {
                var s = seed(SubSpace, "sighting", "general", "Someone saw a bright point crossing the night sky and asks what it was. Others say it was likely one of " + agency + "'s craft: there are " + d.Satellites + " satellites and probes and " + d.Stations + " stations up there"
                    + (d.VesselsByBody.ContainsKey(homeName) ? ", " + d.VesselsByBody[homeName] + " of them around " + homeName : "") + ". People share viewing tips. Do not name a craft that is not in the facts.");
                s.Vars["sats"] = d.Satellites.ToString(DInv);
                if (d.Stations > 0) s.Vars["stations"] = d.Stations.ToString(DInv);
            }
            {
                var b = worlds.Count > 0 ? worlds[rng.Next(worlds.Count)] : null;
                var s = seed(SubSpace, "beginner", "science", "A beginner asks a basic spaceflight question (why rockets drop stages, why you cannot fly straight up to the Mun, what an orbit really is, what a transfer window is, why coming home is hot) and patient members answer correctly in plain words."
                    + (b != null ? " If a destination comes up: " + BodyLine(b, bodies, homeName) : ""));
                if (b != null) s.Vars["body"] = b.Name;
            }
            if (worlds.Count > 0)
            {
                var b = worlds[rng.Next(worlds.Count)];
                var s = seed(SubSpace, "til", "science", "A \"today I learned\" post about " + b.Name + ". " + BodyLine(b, bodies, homeName) + (reach.ContainsKey(b.Name) ? " " + agency + " has " + (reach[b.Name] == "landed" ? "landed there." : "been there but not landed.") : " Nobody has been there."));
                s.Vars["body"] = b.Name; s.Vars["g"] = b.Gravity.ToString("0.###", DInv); s.Vars["radius"] = Math.Round(b.RadiusKm).ToString(DInv);
            }
            if (Settings.WorldRivals)
            {
                string rival = Rivals[rng.Next(Rivals.Length)];
                bool orbit = AgencyReachedOrbit();
                var s = seed(SubSpace, "rival", "general", "Small talk about the rival program " + rival + ". " + (orbit ? "It only works in orbit around " + homeName + ", with small satellites, and is far behind " + agency + "." : "It has only flown small test rockets and has not reached space.")
                    + " Keep it vague: no specs, no dates, no firsts. Everyone agrees it lives in " + agency + "'s shadow.");
                s.Vars["rival"] = rival;
            }
            var photo = State.Gallery.Where(x => x.Public && !x.IsPress && x.File != "" && ut - x.ReleasedUT < 40 * Day && !State.Forum.Any(t => t.Image == x.File)).OrderByDescending(x => x.ReleasedUT).FirstOrDefault();
            if (photo != null)
            {
                var s = seed(SubAgency, "photo", "general", "A member shares a photo " + agency + " released" + (photo.VesselName != "" ? " from " + photo.VesselName : "") + (photo.Body != "" ? " at " + photo.Body : "") + ". The picture is shown with the post."
                    + (photo.Caption != "" ? " Its caption: \"" + photo.Caption + "\"." : "") + (photo.Look != "" ? " What it shows: " + photo.Look : "") + " People react to it. Do not describe details that are not given.");
                if (photo.VesselName != "") s.Vars["vessel"] = photo.VesselName;
                if (photo.Body != "") s.Vars["body"] = photo.Body;
                s.Image = photo.File; s.Heat = 2;
            }
            var shared = State.Articles.Where(a => !a.Removed && a.PublishedUT <= ut && ut - a.PublishedUT < 6 * Day && a.Significance >= 20 && !State.Forum.Any(t => t.Link == a.Id)).OrderByDescending(a => a.Significance).FirstOrDefault();
            if (shared != null)
            {
                bool world = shared.Tags.Contains("world");
                string outlet = Outlets.NameOf(shared.Outlet);
                var s = seed(world ? SubSpace : SubAgency, "link", "general", "A member shares a news article for discussion: \"" + shared.Headline + "\" from " + outlet + "." + (shared.Subhead != "" ? " It says: " + shared.Subhead : "")
                    + (shared.Outlet == "kraken" ? " The Daily Kraken is a rumor site that is usually wrong; most replies doubt it." : "") + " The title may simply be the headline. People discuss the article and the outlet. Do not add facts the article summary does not have.");
                s.Vars["outlet"] = outlet; s.Vars["headline"] = shared.Headline; s.Link = shared.Id;
            }
            if (been.Count > 0)
            {
                string b = been[rng.Next(been.Count)];
                var s = seed(SubSpace, "science", "science", "Science fans talk about what " + agency + "'s trips to " + b + " could teach us and what they would measure there. " + reachText + " Do not invent results or data.");
                s.Vars["body"] = b;
            }
            {
                var b = landed.Count > 0 ? landed[rng.Next(landed.Count)] : null;
                var s = seed(SubSpace, "conspiracy", "general", b != null
                    ? "A conspiracy post claiming " + agency + "'s landing on " + b.Name + " was faked. It is wrong: the landing was real. The community votes it down hard and the top replies take it apart with plain facts (trackers followed the craft, amateurs received its signal)."
                    : "A conspiracy post asking what " + agency + " is \"really hiding\" at the space center. It has no evidence. The community votes it down and the top replies take it apart or laugh at it.");
                if (b != null) s.Vars["body"] = b.Name;
                s.Dumb = true; s.Heat = 2;
            }
            var sky = State.WorldPending.Where(f => f.Kind == "sky" || f.Kind == "safety").OrderByDescending(f => f.UT).FirstOrDefault();
            if (sky != null)
            {
                var s = seed(SubSpace, "sky", "science", "Members talk about this real news: " + sky.Text + " Use only these facts.");
                s.Vars["headline"] = sky.Headline != "" ? sky.Headline : "the sky this week";
            }
            return ideas;
        }

        static string CraftLine(CraftSnapshot c)
        {
            var parts = new List<string>();
            if (c.HeightM > 0) parts.Add(Math.Round(c.HeightM) + " m tall");
            if (c.MassTons > 0) parts.Add(Math.Round(c.MassTons) + " tons");
            if (c.Parts > 0) parts.Add(c.Parts + " parts");
            if (c.Stages > 0) parts.Add(c.Stages + " stages");
            if (c.CrewCapacity > 0) parts.Add("room for " + c.CrewCapacity + " crew");
            return c.VesselName + (c.VesselType != "" ? ", a " + c.VesselType.ToLowerInvariant() : "") + (parts.Count > 0 ? " (" + string.Join(", ", parts.ToArray()) + ")" : "") + "." + (c.Engines != "" ? " Engines: " + c.Engines + "." : "");
        }

        static string BodyLine(BodyInfo b, List<BodyInfo> bodies, string home)
        {
            var parent = bodies.FirstOrDefault(x => x.Name == b.Parent);
            return b.Name + (parent == null ? "" : parent.Star ? " is a planet" : " is a moon of " + parent.Name) + ", " + Math.Round(b.RadiusKm) + " km in radius, with " + b.Gravity.ToString("0.###", DInv) + " g at the surface (" + home + " is 1 g)"
                + (b.Atmosphere ? " and an atmosphere" + (b.Ocean ? " and oceans." : ".") : " and no air.");
        }

        // ------------------------------------------------------------ writing them

        /// <summary>The part of the background news request that asks for the posts. Empty when there are none.</summary>
        string ForumAsk(List<ForumSeed> seeds, bool alone, out string items)
        {
            items = "";
            if (seeds.Count == 0) return "";
            var sb = new StringBuilder();
            sb.AppendLine(alone ? "You write posts for Kerddit, the community forum in the world of Kerbal Space Program (KSP1)." : "KERDDIT POSTS: the same reply also carries posts for Kerddit, the community forum.");
            if (alone) sb.AppendLine(PromptBuilder.SillinessText(State.Silliness));
            sb.AppendLine("Kerddit has two communities: k/space (general space talk by hobbyists and the curious) and " + SubName(SubAgency) + " (fans and critics of " + AgencyName + "). Ordinary members start these posts on their own; none of them speaks for the agency.");
            sb.AppendLine("- Each item names the community, the kind of post and the facts. Use ONLY those facts about the real world: do not invent missions, craft, crew, numbers, dates or plans. Opinions, wishes, guesses and jokes are welcome as long as they read as a member's own.");
            sb.AppendLine("- Never say " + AgencyName + " has planned, announced or confirmed anything that is not in the facts.");
            sb.AppendLine("- Write like a real forum: casual, varied voices, short. Titles the way people really title posts. Handles are lowercase forum names. Body: one to four sentences (a meme can be one line).");
            sb.AppendLine("- Each post gets 3 to 6 comments that read like a real thread: agreement, corrections, jokes, someone missing the point, short back-and-forth using reply_to.");
            sb.AppendLine("- REGULARS post and comment here again and again. Use them where they fit, in character, mixed with one-off handles: " + string.Join("; ", Regulars.Select(r => r.Handle + " (" + r.Persona + ")").ToArray()) + ".");
            sb.AppendLine("- Now and then a comment may be a complaint that a joke is a repost. Do not write deleted or removed comments; the moderators add those.");
            sb.AppendLine("- Votes must be believable. score is the post's net votes and likes a comment's net votes; both can be negative. Good, funny or informative posts and comments get tens to hundreds. Dumb, lazy, rude or plainly wrong ones are voted down below zero (for example -35), and the comment that corrects them is voted high. Items marked DOWNVOTED must end with a negative score.");
            if (alone)
            {
                sb.AppendLine("- Rival space programs (" + string.Join(", ", Rivals) + ") only ever work in orbit around Kerbin. They never fly beyond it, never beat the agency to anything, and stay small next to it.");
                sb.AppendLine("- Everyone in this world is a kerbal: say kerbal spaceflight, never human. Kerbal names end in Kerman.");
                string canon = PromptBuilder.ProfileText(State);
                if (canon != "") sb.AppendLine(canon);
            }
            string shape = "\"threads\":[{\"item\":1,\"title\":\"...\",\"body\":\"...\",\"author\":\"handle\",\"score\":120,\"replies\":[{\"author\":\"handle\",\"text\":\"...\",\"likes\":30,\"reply_to\":\"\"}]}]";
            sb.AppendLine(alone ? "Reply with JSON only: {" + shape + "} with one entry per item, in order. reply_to is \"\" for a top-level comment or \"r1\", \"r2\"... to answer an earlier comment in the same list."
                : "Add them to the same JSON object as a second field: " + shape + " with one entry per post item, in order. reply_to is \"\" for a top-level comment or \"r1\", \"r2\"... to answer an earlier comment in the same list.");
            var u = new StringBuilder();
            u.AppendLine(alone ? "Posts to write:" : "KERDDIT POST ITEMS:");
            for (int i = 0; i < seeds.Count; i++)
            {
                var s = seeds[i];
                u.AppendLine((i + 1) + ". In " + SubName(s.Sub) + " | kind: " + s.Kind + (s.Dumb ? " | DOWNVOTED" : "") + " | " + s.Facts);
            }
            items = u.ToString();
            return sb.ToString();
        }

        /// <summary>Files what came back; a post the AI skipped or mangled is written from templates.</summary>
        void ApplyForum(List<ForumSeed> seeds, object root, double ut)
        {
            var arr = root != null ? Json.Arr(Json.Get(root, "threads")) : null;
            for (int i = 0; i < seeds.Count; i++)
            {
                var s = seeds[i];
                var o = arr == null ? null : arr.FirstOrDefault(x => (int)Json.Num(x, "item", -1) == i + 1) ?? (i < arr.Count ? arr[i] : null);
                var t = o != null ? ResponseParser.ParseThread(o) : null;
                if (t != null && t.Comments.Count > 0)
                {
                    t.Score = (int)Math.Max(-9999, Math.Min(99999, Json.Num(o, "score", 10)));
                    if (s.Dumb && t.Score > 0) t.Score = -Math.Max(3, t.Score / 4);
                    FileForumPost(s, t, ut, i, seeds.Count);
                }
                else FileForumPost(s, OfflineForumPost(s, ut, i), ut, i, seeds.Count);
            }
        }

        /// <summary>A community post with no AI: a title, a line or two, and a short thread with believable votes.</summary>
        public ForumThread OfflineForumPost(ForumSeed s, double ut, int index)
        {
            var rng = new Random(OfflineWriter.StableHash("fp" + s.Kind + Math.Floor(ut) + ":" + index));
            var used = new HashSet<string>();
            var fits = Regulars.Where(r => r.Starts.Contains(s.Kind)).ToList();
            var t = new ForumThread { Author = s.Kind == "launch" ? BotHandle : fits.Count > 0 && rng.Next(4) > 0 ? fits[rng.Next(fits.Count)].Handle
                // A daft post from a passer-by, never from a regular who knows better.
                : s.Dumb ? ForumHandles[rng.Next(ForumHandles.Length)] : ForumHandle(rng, used) };
            used.Add(t.Author);
            for (int k = 0; k < 8; k++)
            {
                t.Title = Phrases.Fresh("k_" + s.Kind + "_t", s.Vars, rng);
                string title = t.Title;
                if (title != "" && !State.Forum.Any(x => x.Title == title)) break;
            }
            if (t.Title == "") t.Title = "Thoughts on " + AgencyName + "?";
            t.Body = Phrases.Rule("k_" + s.Kind + "_b", s.Vars, rng);
            int loud = s.Heat * s.Heat;
            t.Score = s.Dumb ? -rng.Next(4, 20 + 25 * s.Heat) : rng.Next(4, 30) * loud + rng.Next(0, 12);
            int n = 3 + rng.Next(2 + s.Heat);
            var seen = new HashSet<string>();
            for (int i = 0; i < n; i++)
            {
                // Now and then somebody says something daft, and the thread lets them know.
                bool bad = !s.Dumb && s.Kind != "memorial" && i > 0 && rng.Next(6) == 0;
                bool echo = s.Dumb && i > 1 && rng.Next(4) == 0;
                string text = "";
                for (int k = 0; k < 6 && (text == "" || seen.Contains(text)); k++)
                    text = bad ? Phrases.Rule("k_bad_r", s.Vars, rng) : echo ? Phrases.Rule("k_echo_r", s.Vars, rng) : Phrases.Rule("k_" + s.Kind + "_r", s.Vars, rng);
                if (text == "" || seen.Contains(text)) text = Phrases.Rule("k_any_r", s.Vars, rng);
                if (text == "" || !seen.Add(text)) continue;
                int likes = bad || echo ? -rng.Next(2, 30) : i == 0 ? rng.Next(8, 40) * loud : rng.Next(1, 25) * s.Heat;
                // The first answer under a bad post is the one that sets it straight, and it outscores the post.
                if (s.Dumb && i == 0) likes = Math.Abs(t.Score) * 3 + rng.Next(10, 60);
                var c = new Comment { Author = echo && !used.Contains("TruthOrbiter") ? "TruthOrbiter" : ForumHandle(rng, used), Text = text, Likes = likes };
                used.Add(c.Author);
                if ((bad || echo) && t.Comments.Count > 0)
                {
                    // Somebody answers the daft take, and wins the votes.
                    t.Comments.Add(c);
                    string back = Phrases.Rule("k_bad_back", s.Vars, rng);
                    if (back != "") t.Comments.Add(new Comment { Author = ForumHandle(rng, used), Text = back, Likes = rng.Next(10, 50), ReplyTo = "#" + (t.Comments.Count - 1) });
                    continue;
                }
                if (i > 1 && rng.Next(3) == 0) c.ReplyTo = "#" + rng.Next(t.Comments.Count);
                t.Comments.Add(c);
            }
            return t;
        }

        void FileForumPost(ForumSeed s, ForumThread t, double ut, int index, int count)
        {
            var rng = new Random(OfflineWriter.StableHash("ft" + s.Kind + Math.Floor(ut) + ":" + index));
            t.Id = State.NewId("t");
            t.Sub = s.Sub; t.Board = s.Board; t.Kind = "post"; t.Origin = s.Kind; t.Image = s.Image; t.Link = s.Link;
            // They trickle in over the next day or two instead of landing all at once.
            t.UT = ut + ((index + 0.15 + rng.NextDouble() * 0.7) / Math.Max(1, count)) * 2 * Day;
            Moderate(s, t, rng);
            NumberComments(t);
            State.Forum.Add(t);
            if (CommunityChanged != null) CommunityChanged();
        }

        public const string DeletedText = "[deleted]", RemovedText = "[removed by moderator]";

        /// <summary>The marks of a moderated forum: now and then a comment is gone, and a thread that turns ugly gets locked.</summary>
        void Moderate(ForumSeed s, ForumThread t, Random rng)
        {
            if (s.Kind == "memorial" || s.Kind == "launch" || t.Comments.Count < 2) return;
            if (rng.Next(s.Dumb ? 2 : 7) == 0)
            {
                bool removed = s.Dumb || rng.Next(2) == 0;
                int at = 1 + rng.Next(t.Comments.Count - 1);
                // Comments after this point may answer earlier ones by position ("#2"): keep those pointing at the same comment.
                foreach (var c in t.Comments)
                {
                    int k;
                    if (c.ReplyTo.StartsWith("#") && int.TryParse(c.ReplyTo.Substring(1), out k) && k >= at) c.ReplyTo = "#" + (k + 2);
                }
                t.Comments.Insert(at, new Comment { Author = "[deleted]", Text = removed ? RemovedText : DeletedText, Likes = removed ? -rng.Next(8, 60) : rng.Next(-3, 4) });
                string[] after = removed ? new[] { "What did it say?", "Thank you, mods.", "Yikes. Glad that's gone.", "I saw it before it went. You didn't miss anything." } : new[] { "What did they say?", "Aw, I wanted to read that.", "Deleted before I could reply. Typical." };
                var used = new HashSet<string>(t.Comments.Select(c => c.Author));
                t.Comments.Insert(at + 1, new Comment { Author = ForumHandle(rng, used), Text = after[rng.Next(after.Length)], Likes = rng.Next(2, 25), ReplyTo = "#" + at });
            }
            if (s.Dumb && t.Score < -25 && rng.Next(2) == 0)
            {
                t.Locked = true;
                t.Comments.Add(new Comment { Author = ModHandle, Text = "Locked. This one has run its course. Rule 2: claims need sources.", Likes = rng.Next(20, 90) });
            }
        }

        /// <summary>Each community starts with a pinned post from the moderators. Old saves get theirs the first time people post.</summary>
        void EnsureForumBasics(double ut)
        {
            if (State.WorldMemo.ContainsKey("forum:rules")) return;
            State.WorldMemo["forum:rules"] = ut.ToString("R", DInv);
            foreach (string sub in new[] { SubSpace, SubAgency })
            {
                var t = new ForumThread
                {
                    Id = State.NewId("t"), Sub = sub, Board = "general", Origin = "rules", Author = ModHandle, UT = ut, Locked = true, Score = 40 + Math.Abs(OfflineWriter.StableHash(sub)) % 200,
                    Title = "Welcome to " + SubName(sub) + ". Read this before you post",
                    Body = (sub == SubSpace ? "This is the place for general space talk: the night sky, how spaceflight works, news from anywhere on Kerbin."
                        : "This is the community for everyone who follows " + AgencyName + ": launches, craft, crews, guesses and complaints. It is run by fans, not by the agency. Posts from the agency's verified account carry the OFFICIAL flair.")
                        + "\n\n" + string.Join("\n", ForumRules.Select((r, i) => (i + 1) + ". " + r).ToArray()),
                };
                State.Forum.Add(t);
            }
        }

        public static readonly string[] ForumRules =
        {
            "Be kind. Crews and their families read this.",
            "Claims need sources. \"My cousin works there\" is a rumor, so flair it as one.",
            "Launch talk goes in the pinned megathread on launch day.",
            "No reposts. We have all seen the struts one.",
            "Memes are welcome, but not in memorial threads.",
        };

        /// <summary>Gives a new thread's comments their ids and turns "#2" (the third comment) into that comment's id.</summary>
        void NumberComments(ForumThread t)
        {
            // Comments arrive over the day and a half after the post, in order, the way a thread fills up.
            bool spread = t.Origin != "" && t.Origin != "rules";
            for (int i = 0; i < t.Comments.Count; i++)
            {
                var c = t.Comments[i];
                c.Id = State.NewId("c");
                c.UT = spread ? t.UT + ForumCommentDelay(i, t.Comments.Count, t.Origin == "launch") * Day : t.UT;
            }
            for (int i = 0; i < t.Comments.Count; i++)
            {
                var c = t.Comments[i];
                int k;
                if (c.ReplyTo.StartsWith("#")) c.ReplyTo = int.TryParse(c.ReplyTo.Substring(1), out k) && k >= 0 && k < i ? t.Comments[k].Id : "";
            }
        }

        /// <summary>Days after the post that its n-th comment arrives: the first ones within minutes, the last after a day or so (hours for a launch thread).</summary>
        static double ForumCommentDelay(int i, int count, bool live)
        {
            double x = (i + 1.0) / (count + 1.0);
            return (live ? 0.12 : 1.4) * x * x + 0.004 * (i + 1);
        }

        // ------------------------------------------------------------ launch threads

        /// <summary>A live reaction thread for a launch anyone can see. Written from templates, so it costs nothing.</summary>
        void LaunchThread(NewsEvent e)
        {
            if (ForumBatch == 0 || e == null || string.IsNullOrEmpty(e.VesselName) || InSide()) return;
            string key = "forum:launch:" + e.VesselId;
            if (State.WorldMemo.ContainsKey(key)) return;
            State.WorldMemo[key] = e.UT.ToString("R", DInv);
            var s = new ForumSeed { Sub = SubAgency, Kind = "launch", Board = "launches", Heat = 2 };
            s.Vars["agency"] = AgencyName; s.Vars["vessel"] = e.VesselName;
            if (e.Crew.Count > 0) { s.Vars["kerbal"] = e.Crew[0]; s.Vars["kerbal_first"] = e.Crew[0].Split(' ')[0]; }
            EnsureForumBasics(e.UT);
            var t = OfflineForumPost(s, e.UT, 0);
            t.Score += 60;
            t.Comments.Insert(0, new Comment { Author = BotHandle, Text = "I am a bot. Liftoff of " + e.VesselName + " confirmed on " + Clock.FormatDate(e.UT) + (e.Crew.Count > 0 ? ". Crew: " + List(e.Crew) : ". No crew aboard") + ". This thread is pinned for the day.", Likes = 12 });
            foreach (var c in t.Comments.Skip(1)) { int k; if (c.ReplyTo.StartsWith("#") && int.TryParse(c.ReplyTo.Substring(1), out k)) c.ReplyTo = "#" + (k + 1); }
            t.Id = State.NewId("t");
            t.Sub = s.Sub; t.Board = s.Board; t.Origin = "launch"; t.UT = e.UT;
            NumberComments(t);
            State.Forum.Add(t);
        }
    }
}
