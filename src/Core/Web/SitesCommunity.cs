using System;
using System.Collections.Generic;
using System.Linq;

namespace KerbalNews.Web
{
    /// <summary>Comment sections, Kerddit (the community forum), and the image settings.</summary>
    public partial class Sites
    {
        public const string ForumHost = "kerddit.kb";
        /// <summary>What the forum was called before it became Kerddit. Old links and old settings still work.</summary>
        public const string OldForumHost = "snackboard.kb";

        /// <summary>Which comment the player is replying to, per discussion ("a:id" or "t:id").</summary>
        public readonly Dictionary<string, string> ReplyTarget = new Dictionary<string, string>();
        public string SubmitBoard = "general", SubmitSub = NewsEngine.SubAgency;
        public string ImageTestResult = "", ImageTestFile = "";
        public bool ImageTestOk;

        static readonly Dictionary<string, string> BoardInfo = new Dictionary<string, string>
        {
            { "general", "Anything about the space program" }, { "launches", "Launch day threads and pad sightings" },
            { "missions", "Ongoing missions, orbits and landings" }, { "science", "Data, papers and the people who read them" },
            { "policy", "Budgets, the Council and who pays for what" }, { "memes", "Low effort, high orbit" },
            { "ama", "Ask the agency (or anyone) anything" },
        };

        // ------------------------------------------------------------ comments

        List<object> CommentsModel(string target, List<Comment> list, bool forum = false)
        {
            Engine.EnsureIds(list);
            string replying;
            ReplyTarget.TryGetValue(target, out replying);
            return Comment.Threaded(list).Select(kv =>
            {
                var c = kv.Key;
                return (object)new Dictionary<string, object>
                {
                    { "id", c.Id }, { "author", c.Author }, { "text", c.Text }, { "html", Linked(c.Text) }, { "likes", c.Likes },
                    { "initial", c.Author == "[deleted]" ? "?" : c.Author.Length > 0 ? c.Author.Substring(0, 1).ToUpperInvariant() : "?" },
                    { "depth", kv.Value }, { "indent", (kv.Value * 26).ToString(Inv) + "px" }, { "isReply", kv.Value > 0 },
                    { "agency", c.Player && c.Agency }, { "mine", c.Player && !c.Agency },
                    { "up", c.Vote > 0 }, { "down", c.Vote < 0 },
                    { "replyUrl", "action:reply-to/" + target + "/" + c.Id },
                    { "upUrl", "action:vote/" + target + "/" + c.Id + "/up" }, { "downUrl", "action:vote/" + target + "/" + c.Id + "/down" },
                    { "replying", replying == c.Id },
                    // On Kerddit: a link to the member's page, the regular's flair, and a comment voted below zero is greyed out.
                    { "userUrl", forum && !c.Player ? UserUrl(c.Author) : "" }, { "flair", forum && !c.Player ? NewsEngine.UserFlair(c.Author) : "" },
                    { "low", c.Likes < 0 }, { "gone", c.Author == "[deleted]" },
                };
            }).ToList();
        }

        Dictionary<string, object> ReplyBox(string target, List<Comment> list)
        {
            string replying;
            ReplyTarget.TryGetValue(target, out replying);
            var to = replying != null ? list.FirstOrDefault(c => c.Id == replying) : null;
            bool waiting = State.CommunityJobs.Any(j => j.Target == target);
            return new Dictionary<string, object>
            {
                { "target", target }, { "replyingTo", to != null ? to.Author : "" }, { "cancelUrl", "action:reply-to/" + target + "/" },
                { "anonHandle", State.AnonHandle != "" ? State.AnonHandle : "orbital_onlooker" }, { "agencyName", Engine.AgencyName },
                { "agencyUrl", "action:comment/" + target + "/agency" }, { "anonUrl", "action:comment/" + target + "/anon" },
                { "status", waiting ? Engine.CommunityStatus : "" },
            };
        }

        // ------------------------------------------------------------ Kerddit

        /// <summary>The community a "k/name" address means, or null. The agency's community answers to its current name and to "agency".</summary>
        string SubOf(string name)
        {
            if (string.Equals(name, "space", StringComparison.OrdinalIgnoreCase)) return NewsEngine.SubSpace;
            if (string.Equals(name, "agency", StringComparison.OrdinalIgnoreCase) || string.Equals(name, Engine.AgencySub, StringComparison.OrdinalIgnoreCase)) return NewsEngine.SubAgency;
            // The agency was renamed since this link was made: there are only two communities, so it can only mean this one.
            return name != "" && NewsEngine.SubSlug(name) == name ? NewsEngine.SubAgency : null;
        }

        string SubUrl(string sub) { return ForumHost + "/k/" + (sub == NewsEngine.SubSpace ? "space" : Engine.AgencySub); }
        static string UserUrl(string handle) { return handle == "[deleted]" || handle == "" ? "" : ForumHost + "/u/" + Uri.EscapeDataString(handle); }

        PageResult Kerddit(string url, string path, Dictionary<string, string> query)
        {
            double now = Now();
            if (path.StartsWith("t/"))
            {
                var t = State.Forum.FirstOrDefault(x => x.Id == path.Substring(2));
                if (t == null) return NotFound(url);
                return Page(url, "kerddit", "thread.html", ThreadPage(t), t.Title + " - Kerddit", true);
            }
            if (path.StartsWith("u/")) return UserPage(url, Uri.UnescapeDataString(path.Substring(2)));
            if (path == "submit")
            {
                var m = SideModel(SubmitSub, SubmitBoard);
                m["anonHandle"] = State.AnonHandle != "" ? State.AnonHandle : "orbital_onlooker";
                m["setback"] = State.Mood.LastFailureSummary;
                m["agencyName"] = Engine.AgencyName;
                m["board"] = SubmitBoard;
                m["subName"] = Engine.SubName(SubmitSub);
                return Page(url, "kerddit", "submit.html", m, "New post - Kerddit", false);
            }
            string board = path.StartsWith("b/") ? path.Substring(2) : "";
            if (board != "" && !BoardInfo.ContainsKey(board)) return NotFound(url);
            string sub = "";
            if (path.StartsWith("k/"))
            {
                sub = SubOf(path.Substring(2));
                if (sub == null) return NotFound(url);
            }
            string sort = query.ContainsKey("sort") ? query["sort"] : "hot";
            var model = SideModel(sub, board);
            // The welcome posts live in their own community; everything else also shows on the front page.
            var threads = State.Forum.Where(t => t.UT <= now && (board == "" || t.Board == board) && (sub == "" ? t.Origin != "rules" : t.Sub == sub));
            threads = sort == "new" ? threads.OrderByDescending(t => t.UT)
                : sort == "top" ? threads.OrderByDescending(t => ShownScore(t, now))
                : threads.OrderByDescending(t => Hot(t, now));
            var list = threads.Take(60).ToList();
            // What the moderators pinned stays on top whatever the sorting.
            list = list.Where(t => Pinned(t, now)).Concat(list.Where(t => !Pinned(t, now))).ToList();
            model["threads"] = list.Select(t => (object)ThreadSummary(t)).ToList();
            model["empty"] = list.Count == 0;
            model["sort"] = sort;
            model["sortHot"] = sort == "hot"; model["sortNew"] = sort == "new"; model["sortTop"] = sort == "top";
            string title = sub != "" ? Engine.SubName(sub) : board != "" ? "Flair: " + board : "Front page";
            model["base"] = sub != "" ? SubUrl(sub) : board == "" ? ForumHost : ForumHost + "/b/" + board;
            model["boardTitle"] = title;
            model["boardAbout"] = sub != "" ? SubAbout(sub) : board == "" ? "The best of every community, all in one place." : BoardInfo[board];
            return Page(url, "kerddit", "index.html", model, (sub == "" && board == "" ? "Kerddit" : title + " - Kerddit"), true);
        }

        string SubAbout(string sub)
        {
            return sub == NewsEngine.SubSpace ? "Everything space: the night sky, how spaceflight works, and news from all over Kerbin."
                : "The unofficial home of everyone who follows " + Engine.AgencyName + ". Launches, craft, crews, guesses and complaints.";
        }

        double Hot(ForumThread t, double now)
        {
            // Score decays with age, like any busy forum's front page.
            double ageDays = Math.Max(0, (now - t.UT) / Clock.DaySeconds);
            return (ShownScore(t, now) + 2 * Seen(t, now).Count) / Math.Pow(ageDays + 1, 1.5);
        }

        /// <summary>A launch megathread is pinned for a day and a half; the welcome post stays pinned.</summary>
        bool Pinned(ForumThread t, double now) { return t.Origin == "rules" || (t.Origin == "launch" && now - t.UT < 1.5 * Clock.DaySeconds); }

        /// <summary>
        /// Votes come in over the two days after a post goes up, so a fresh post shows a small number that climbs
        /// (or sinks) toward its final score. The player's own vote counts at once.
        /// </summary>
        public int ShownScore(ForumThread t, double now)
        {
            if (t.Player || t.Origin == "" || t.Origin == "rules") return t.Score;
            double age = Math.Max(0, (now - t.UT) / Clock.DaySeconds);
            int final = t.Score - t.Vote;
            int grown = (int)Math.Round(final * (0.08 + 0.92 * (1 - Math.Exp(-age * 2.2))));
            if (grown == 0 && final != 0) grown = Math.Sign(final);
            return grown + t.Vote;
        }

        /// <summary>The comments that have arrived by now. A thread fills up over the day after it is posted.</summary>
        static List<Comment> Seen(ForumThread t, double now) { return t.Comments.Where(c => c.Player || c.UT <= now).ToList(); }

        /// <summary>"94% upvoted": high for a well-liked post, low for one voted into the ground. Steady per post.</summary>
        static int UpvotePercent(ForumThread t, int score)
        {
            int h = Math.Abs(OfflineWriter.StableHash("ratio" + t.Id)) % 7;
            if (score < 0) return Math.Max(6, 41 - Math.Min(28, -score / 3) - h);
            return score >= 400 ? 93 + h : score >= 60 ? 87 + h : score >= 10 ? 78 + h * 2 : 62 + h * 3;
        }

        /// <summary>A few awards on the posts that blow up, more when the post is about big news.</summary>
        int Awards(ForumThread t, int score)
        {
            if (score < 250 || t.Origin == "rules") return 0;
            var story = t.StoryId != "" ? State.Articles.Where(a => a.StoryId == t.StoryId).OrderByDescending(a => a.Significance).FirstOrDefault() : null;
            return Math.Min(9, 1 + score / 900 + (story != null && story.Significance >= 60 ? 2 : 0));
        }

        /// <summary>The tag on a post: what kind of post it is, the way members and moderators would mark it.</summary>
        public static string FlairOf(ForumThread t)
        {
            if (t.Kind == "ama") return "AMA";
            if (t.Kind == "townhall") return "TOWN HALL";
            if (t.Player && t.Agency) return "Official";
            switch (t.Origin)
            {
                case "rules": return "Moderator post";
                case "launch": return "Launch megathread";
                case "wish": case "land": case "next": case "mystery": return "Speculation";
                case "leak": return "Rumor";
                case "meme": case "roast": return "Meme";
                case "poll": return "Poll";
                case "craft": return "Craft";
                case "crew": case "stuck": return "Crew";
                case "memorial": return "In memory";
                case "armchair": return "Armchair engineering";
                case "debris": case "gap": case "cost": return "Complaint";
                case "photo": return "Photo";
                case "link": return "News";
                case "sighting": return "Sighting";
                case "beginner": return "Question";
                case "til": case "science": case "sky": return "Science";
                case "rival": return "Rival programs";
                case "conspiracy": return "Tinfoil";
            }
            if (t.Image != "") return "Photo";
            switch (t.Board)
            {
                case "launches": return "Launch";
                case "missions": return "Mission";
                case "science": return "Science";
                case "policy": return "Policy";
                case "memes": return "Meme";
                case "ama": return "AMA";
            }
            return "Discussion";
        }

        static string FlairClass(string flair)
        {
            switch (flair)
            {
                case "Official": case "Moderator post": case "Launch megathread": return "f-mod";
                case "Rumor": case "Tinfoil": case "Complaint": return "f-warn";
                case "Meme": case "Poll": return "f-fun";
                case "In memory": return "f-dark";
                case "TOWN HALL": return "town";
                case "Speculation": case "Armchair engineering": return "f-spec";
            }
            return "f-plain";
        }

        static string Plural(int n, string word) { return n + " " + word + (n == 1 ? "" : "s"); }

        /// <summary>What every Kerddit page shares: the communities, the sidebar numbers, the rules and the flairs.</summary>
        Dictionary<string, object> SideModel(string sub, string board)
        {
            var m = M();
            double now = Now();
            m["subs"] = new[] { NewsEngine.SubAgency, NewsEngine.SubSpace }.Select(id => (object)new Dictionary<string, object>
            {
                { "name", Engine.SubName(id) }, { "url", SubUrl(id) }, { "on", id == sub }, { "about", SubAbout(id) },
                { "members", Compact(Engine.SubMembers(id)) }, { "online", Compact(Engine.SubOnline(id, now)) }, { "pickUrl", "action:submit-sub/" + id },
            }).ToList();
            m["boards"] = BoardInfo.Select(kv => (object)new Dictionary<string, object>
            {
                { "name", kv.Key }, { "about", kv.Value }, { "url", ForumHost + "/b/" + kv.Key }, { "on", kv.Key == board },
                { "count", State.Forum.Count(t => t.Board == kv.Key) }, { "pickUrl", "action:submit-board/" + kv.Key },
            }).ToList();
            m["current"] = board;
            m["inSub"] = sub != "";
            if (sub != "")
            {
                m["subName"] = Engine.SubName(sub);
                m["subAbout"] = SubAbout(sub);
                m["members"] = Compact(Engine.SubMembers(sub));
                m["online"] = Compact(Engine.SubOnline(sub, now));
                m["memberWord"] = sub == NewsEngine.SubSpace ? "stargazers" : "members";
            }
            m["rules"] = NewsEngine.ForumRules.Select((r, i) => (object)new Dictionary<string, object> { { "n", i + 1 }, { "text", r } }).ToList();
            m["nextLaunch"] = NextLaunchLine(now);
            m["liveNow"] = Engine.Stream != null && Engine.Settings.SiteOn("live");
            // The names you keep seeing: the regulars with the most (and the least) karma.
            var ranked = NewsEngine.Regulars.Select(r => new { r, k = Engine.Karma(r.Handle) }).OrderByDescending(x => x.k).ToList();
            m["regulars"] = ranked.Take(5).Concat(ranked.Skip(Math.Max(5, ranked.Count - 1))).Select(x => (object)new Dictionary<string, object>
            {
                { "handle", x.r.Handle }, { "url", UserUrl(x.r.Handle) }, { "flair", x.r.Flair }, { "karma", Compact(x.k) }, { "low", x.k < 0 },
            }).ToList();
            return m;
        }

        /// <summary>What the sidebar says about the next launch: only what an outsider could know.</summary>
        string NextLaunchLine(double now)
        {
            var st = Engine.Stream;
            if (st != null && st.VesselName != "") return st.Countdown == "counting" ? st.VesselName + " is counting down right now." : st.VesselName + " is live right now.";
            var onPad = State.Gallery.Where(g => g.IsPress && g.Kind == "pad" && now - g.UT < 0.5 * Clock.DaySeconds && g.UT <= now).OrderByDescending(g => g.UT).FirstOrDefault();
            if (onPad != null && !State.Gallery.Any(g => g.IsPress && g.Kind == "liftoff" && g.VesselId == onPad.VesselId))
                return (onPad.VesselName != "" && !State.IsSilent(onPad.VesselId) ? onPad.VesselName : "Something") + " was seen on the pad " + Date(onPad.UT) + ". No launch time given.";
            var last = State.Stories.Where(s => s.Kind == "mission" && s.Craft != null && s.Craft.VesselName != "" && s.CreatedUT <= now).OrderByDescending(s => s.CreatedUT).FirstOrDefault();
            if (last == null) return "Nothing announced yet. Watch the pad.";
            int days = (int)Math.Floor((now - last.CreatedUT) / Clock.DaySeconds);
            return "Nothing announced. Last launch: " + last.Craft.VesselName + ", " + (days <= 0 ? "today" : days == 1 ? "yesterday" : days + " days ago") + ".";
        }

        Dictionary<string, object> ThreadSummary(ForumThread t)
        {
            double now = Now();
            var story = t.StoryId != "" ? State.Articles.FirstOrDefault(a => a.StoryId == t.StoryId) : null;
            var link = t.Link != "" ? State.Articles.FirstOrDefault(a => a.Id == t.Link && !a.Removed) : null;
            int score = ShownScore(t, now);
            string flair = FlairOf(t);
            int awards = Awards(t, score);
            return new Dictionary<string, object>
            {
                { "id", t.Id }, { "title", t.Title }, { "url", ForumHost + "/t/" + t.Id }, { "board", t.Board }, { "boardUrl", ForumHost + "/b/" + t.Board },
                { "sub", Engine.SubName(t.Sub) }, { "subUrl", SubUrl(t.Sub) }, { "flair", flair }, { "flairClass", FlairClass(flair) },
                { "author", t.Author }, { "authorUrl", UserUrl(t.Author) }, { "authorFlair", t.Player ? "" : NewsEngine.UserFlair(t.Author) },
                { "agency", t.Player && t.Agency }, { "ama", t.Kind == "ama" }, { "townhall", t.Kind == "townhall" }, { "score", Compact(score) }, { "low", score < 0 },
                { "pinned", Pinned(t, now) }, { "locked", t.Locked }, { "ratio", UpvotePercent(t, score) }, { "awards", awards }, { "awardText", awards == 0 ? "" : Plural(awards, "award") },
                { "comments", Seen(t, now).Count }, { "commentsText", Plural(Seen(t, now).Count, "comment") }, { "date", Date(t.UT) }, { "up", t.Vote > 0 }, { "down", t.Vote < 0 },
                { "upUrl", "action:vote/t:" + t.Id + "//up" }, { "downUrl", "action:vote/t:" + t.Id + "//down" },
                { "news", link != null ? link.Headline : story != null ? story.Headline : "" }, { "newsUrl", link != null ? ArticleUrl(link) : story != null ? ArticleUrl(story) : "" },
                { "newsSite", link != null ? DomainOf(link.Outlet) : "" },
                { "excerpt", Clip(Unlinked(State, t.Body).Replace("\n", " "), 200) },
                { "image", t.Image != "" ? "kbshot:" + t.Image : "" },
            };
        }

        Dictionary<string, object> ThreadPage(ForumThread t)
        {
            var m = SideModel(t.Sub, "");
            var seen = Seen(t, Now());
            m["thread"] = ThreadSummary(t);
            m["paragraphs"] = t.Body.Split(new[] { "\n\n", "\n" }, StringSplitOptions.RemoveEmptyEntries).Select(p => (object)new Dictionary<string, object> { { "text", p.Trim() }, { "html", Linked(p.Trim()) } }).ToList();
            m["comments"] = CommentsModel("t:" + t.Id, seen, true);
            m["reply"] = ReplyBox("t:" + t.Id, seen);
            m["commentCount"] = seen.Count;
            m["commentsText"] = Plural(seen.Count, "comment");
            m["locked"] = t.Locked;
            m["ama"] = (t.Kind == "ama" || t.Kind == "townhall") && t.Player;
            m["townhall"] = t.Kind == "townhall";
            m["unanswered"] = t.Kind == "ama" || t.Kind == "townhall" ? t.Comments.Count(c => !c.Player && c.ReplyTo == "" && !t.Comments.Any(r => r.Player && r.ReplyTo == c.Id)) : 0;
            return m;
        }

        /// <summary>A member's page: flair, karma, and what they posted.</summary>
        PageResult UserPage(string url, string handle)
        {
            double now = Now();
            var posts = State.Forum.Where(t => t.Author == handle && t.UT <= now).OrderByDescending(t => t.UT).Take(20).ToList();
            var said = State.Forum.Where(t => t.UT <= now).SelectMany(t => Seen(t, now).Where(c => c.Author == handle).Select(c => new { t, c })).OrderByDescending(x => x.c.UT).Take(20).ToList();
            var reg = NewsEngine.Regular(handle);
            if (posts.Count == 0 && said.Count == 0 && reg == null && handle != NewsEngine.ModHandle && handle != NewsEngine.BotHandle) return NotFound(url);
            var m = SideModel("", "");
            int karma = Engine.Karma(handle);
            m["handle"] = handle;
            m["flair"] = NewsEngine.UserFlair(handle);
            m["karma"] = Compact(karma);
            m["karmaLow"] = karma < 0;
            m["initial"] = handle.Length > 0 ? handle.Substring(0, 1).ToUpperInvariant() : "?";
            m["postCount"] = Plural(posts.Count, "post");
            m["commentCount"] = Plural(said.Count, "comment");
            m["threads"] = posts.Select(t => (object)ThreadSummary(t)).ToList();
            m["said"] = said.Select(x => (object)new Dictionary<string, object>
            {
                { "text", Clip(Unlinked(State, x.c.Text), 240) }, { "likes", x.c.Likes }, { "low", x.c.Likes < 0 }, { "title", x.t.Title }, { "url", ForumHost + "/t/" + x.t.Id }, { "date", Date(x.c.UT) },
            }).ToList();
            m["quiet"] = posts.Count == 0 && said.Count == 0;
            return Page(url, "kerddit", "user.html", m, "u/" + handle + " - Kerddit", true);
        }

        // ------------------------------------------------------------ image settings

        void AddImageSettings(Dictionary<string, object> m, GlobalSettings g)
        {
            var p = g.ImagePreset;
            m["imagesOn"] = g.ImagesOn;
            m["imageOff"] = p == null;
            if (p != null) m["image"] = new Dictionary<string, object> { { "name", p.Name }, { "model", g.ImageModel }, { "ready", g.ImagesOn } };
            m["imageTiers"] = new[] { "story", "major", "historic" }.Select(t => (object)new Dictionary<string, object>
            {
                { "id", t }, { "on", g.ImageMinTier == t }, { "label", t == "story" ? "Every real story" : t == "major" ? "Major news" : "Historic firsts only" },
            }).ToList();
            m["imageStatus"] = Engine.ImageStatus;
            m["imageTestResult"] = ImageTestResult;
            m["imageTestOk"] = ImageTestOk;
            m["imageTest"] = ImageTestFile != "" ? "kbimg:" + ImageTestFile : "";
        }

        // ------------------------------------------------------------ actions

        /// <summary>Community and image actions. Returns null when the verb isn't one of these.</summary>
        ActionResult HandleCommunity(string verb, string arg, IDictionary<string, string> form)
        {
            var r = new ActionResult();
            var g = Engine.Settings;
            switch (verb)
            {
                case "comment":
                {
                    // arg: <target>/agency|anon
                    int s = arg.LastIndexOf('/');
                    if (s <= 0) return r;
                    string target = arg.Substring(0, s);
                    bool agency = arg.Substring(s + 1) == "agency";
                    string replyTo;
                    ReplyTarget.TryGetValue(target, out replyTo);
                    if (Engine.PlayerComment(target, Get(form, "comment"), agency, Get(form, "handle"), replyTo ?? "", Now()) != null)
                        ReplyTarget.Remove(target);
                    return r;
                }
                case "reply-to":
                {
                    int s = arg.LastIndexOf('/');
                    if (s <= 0) return r;
                    string target = arg.Substring(0, s), id = arg.Substring(s + 1);
                    if (id == "") ReplyTarget.Remove(target); else ReplyTarget[target] = id;
                    return r;
                }
                case "vote":
                {
                    // arg: <target>/<commentId or empty>/up|down
                    var parts = arg.Split('/');
                    if (parts.Length < 3) return r;
                    Engine.Vote(parts[0], parts[1], parts[2] == "up" ? 1 : -1);
                    return r;
                }
                case "submit-board":
                    if (BoardInfo.ContainsKey(arg)) SubmitBoard = arg;
                    return r;
                case "submit-sub":
                    SubmitSub = arg == NewsEngine.SubSpace ? NewsEngine.SubSpace : NewsEngine.SubAgency;
                    return r;
                case "post-thread":
                {
                    bool agency = arg == "agency" || arg == "ama" || arg == "townhall";
                    int q;
                    if (!int.TryParse(Get(form, "questions", "5").Trim(), out q)) q = 5;
                    var t = arg == "townhall" ? Engine.TownHall(Get(form, "title"), Get(form, "body"), q, Now()) : Engine.PlayerThread(arg == "ama" ? "ama" : SubmitBoard, Get(form, "title"), Get(form, "body"), agency, Get(form, "handle"), arg == "ama", q, Now(), arg == "ama" ? NewsEngine.SubAgency : SubmitSub);
                    if (t != null) r.Navigate = ForumHost + "/t/" + t.Id;
                    return r;
                }
                case "img-tier":
                    if (arg == "story" || arg == "major" || arg == "historic") { g.ImageMinTier = arg; SaveSettings(); }
                    return r;
                case "test-image":
                {
                    if (Busy) return r;
                    Busy = true;
                    ImageTestResult = "Generating a sample photo (this can take up to a minute)...";
                    ImageTestOk = true;
                    string imgService = g.ImagePreset != null ? Services.ForImage(g.ImagePreset.Id) : "";
                    Engine.TestImage((ok, msg, file) =>
                    {
                        Busy = false; ImageTestOk = ok; ImageTestResult = msg;
                        if (ok) { ImageTestFile = file; if (imgService != "") g.Status[imgService] = new ServiceStatus { Ok = true, Message = "It drew a test photo." }; }
                        Changed();
                    });
                    return r;
                }
            }
            return null;
        }
    }
}
