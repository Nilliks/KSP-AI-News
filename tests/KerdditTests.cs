using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using KerbalNews;
using KerbalNews.Web;

/// <summary>Kerddit: the rename, the two communities, the posts people start on their own, votes, and the pages.</summary>
public static class KerdditTests
{
    const double Day = 21600;
    static void Assert(bool c, string m) { if (!c) throw new Exception("Assertion failed: " + m); }
    static void Eq<T>(T e, T a, string m) { if (!Equals(e, a)) throw new Exception(m + ": expected <" + e + "> got <" + a + ">"); }
    static string UserPrompt(HttpRequestSpec r) { return Json.Str(Json.Arr(Json.Get(Json.Parse(r.Body), "messages"))[0], "content"); }
    static HttpResult Anthropic(string text) { return new HttpResult { Status = 200, Body = Json.Write(new Dictionary<string, object> { { "content", new List<object> { new Dictionary<string, object> { { "type", "text" }, { "text", text } } } } }) }; }

    static Sites MakeSites(NewsEngine eng, double now)
    {
        var dir = Path.Combine(Directory.GetCurrentDirectory(), "GameData/KerbalNews/Sites");
        var sites = new Sites(eng, rel => { var p = Path.Combine(dir, rel); return File.Exists(p) ? File.ReadAllText(p) : null; });
        sites.Now = () => now;
        return sites;
    }

    /// <summary>A program with a little history: a crewed Mun landing, a second craft, a kerbonaut in flight, debris and a failure.</summary>
    static NewsEngine Busy(GlobalSettings g, IHttpTransport t)
    {
        var s = new NewsState();
        s.Profile.Name = "Kerbin Space Agency";
        var eng = new NewsEngine(s, g, t, new SimpleClock(Day));
        eng.WorldScan = ut => new List<WorldFact>();
        eng.Tick(0, 0, true);
        eng.TrackLaunch("v1", CoreTests.Craft(), 10);
        eng.Ingest(CoreTests.Ev(EventTypes.Launch, 10, "v1", "Kerbin", "Jebediah Kerman"));
        eng.Ingest(CoreTests.Ev(EventTypes.Landing, 2000, "v1", "Mun", "Jebediah Kerman"));
        eng.Ingest(CoreTests.Ev(EventTypes.Orbit, 3000, "v1", "Minmus", "Jebediah Kerman"));
        var fail = CoreTests.Ev(EventTypes.Failure, 4000, "v2", "Kerbin");
        fail.Detail = "the second stage broke up at 12 km";
        eng.TrackLaunch("v2", CoreTests.Craft(), 3900);
        eng.Ingest(fail);
        var dig = new WorldDigest { Satellites = 6, Stations = 1, Debris = 9, CrewInSpace = 1, CrewTotal = 4 };
        eng.Digest = () => dig;
        return eng;
    }

    public static void TestKerdditOldSavesAndLinksStillWork()
    {
        var g = new GlobalSettings { OfflineMode = true };
        var eng = Busy(g, null);
        eng.State.Forum.Add(new ForumThread { Id = "t900", Title = "Old thread from before the rename", Body = "As seen on Snackboard, at snackboard.kb.", Author = "MunGazer", UT = 5, Score = 12 });
        var back = NewsState.Load(Snapshot(eng.State));
        var old = back.Forum.First(x => x.Id == "t900");
        Eq(NewsEngine.SubAgency, old.Sub, "a thread saved before the communities existed lands in the agency's community");
        var sites = MakeSites(eng, Day);
        var page = sites.Render("snackboard.kb/t/t900");
        Assert(page.Html.Contains("Old thread from before the rename") && page.Title.EndsWith("Kerddit"), "the old address still opens the thread");
        Assert(!page.Html.Contains("Snackboard") && !page.Html.Contains("snackboard.kb") && page.Html.Contains("As seen on Kerddit"), "old text shows the new name");
        // A site switched off under its old name stays off.
        var set = new DataNode("S"); var sec = new DataNode("X");
        g.Save(set, sec);
        set.Values.RemoveAll(kv => kv.Key == "sitesOff");
        set.Add("sitesOff", "snackboard,kraken");
        var loaded = GlobalSettings.Load(set, sec);
        Assert(!loaded.SiteOn("kerddit") && !loaded.SiteOn("kraken"), "the old site id maps to the new one");
        Assert(!loaded.SiteOn("snackboard"), "code that still asks by the old id gets the same answer");
        Assert(SiteCatalog.Get("kerddit").Domain == "kerddit.kb" && SiteCatalog.Get("kerddit").Name == "Kerddit", "site list");
    }

    static DataNode Snapshot(NewsState s) { var n = new DataNode("K"); s.Save(n); return n; }

    public static void TestKerdditCommunityNameFollowsTheAgency()
    {
        var eng = Busy(new GlobalSettings { OfflineMode = true }, null);
        Eq("k/KerbinSpaceAgency", eng.SubName(NewsEngine.SubAgency), "named after the agency");
        Eq("k/space", eng.SubName(NewsEngine.SubSpace), "general community");
        var sites = MakeSites(eng, Day);
        Assert(sites.Render("kerddit.kb/k/KerbinSpaceAgency").Html.Contains("k/KerbinSpaceAgency"), "agency community page");
        eng.State.Profile.Name = "Duna Or Bust! Rocket Co.";
        Eq("k/DunaOrBustRocketCo", eng.SubName(NewsEngine.SubAgency), "follows a rename, punctuation dropped");
        Assert(sites.Render("kerddit.kb/k/KerbinSpaceAgency").Html.Contains("k/DunaOrBustRocketCo"), "the old link still opens the agency community");
        eng.State.Profile.Name = "The Extremely Long Winded Interplanetary Exploration Society of Kerbin"; eng.State.Profile.ShortName = "ELWIES";
        Eq("k/ELWIES", eng.SubName(NewsEngine.SubAgency), "a long name falls back to the short name");
        eng.State.Profile.Name = ""; eng.State.Profile.ShortName = "";
        Eq("k/TheAgency", eng.SubName(NewsEngine.SubAgency), "no name at all");
        Assert(sites.Render("kerddit.kb/k/nope!").Title.Contains("Not found") || !sites.Render("kerddit.kb/k/nope!").Html.Contains("boardhead"), "unknown community");
    }

    public static void TestKerdditPeoplePostOnTheirOwnOffline()
    {
        Phrases.ForgetRecent();
        var g = new GlobalSettings { OfflineMode = true, ForumPosts = 3 };
        var eng = Busy(g, null);
        var s = eng.State;
        int before = s.Forum.Count;
        Assert(s.Forum.Any(t => t.Origin == "launch" && t.Author == NewsEngine.BotHandle && t.Title.Contains("Test Rocket v1") && t.Comments[0].Author == NewsEngine.BotHandle), "a launch megathread from the bot");
        for (int d = 1; d <= 40; d++) eng.Tick(Day * d, d, true);
        var own = s.Forum.Where(t => t.Origin != "" && t.Origin != "launch" && t.Origin != "rules" && t.Origin != "story").ToList();
        Assert(own.Count >= 20, "posts keep coming: " + own.Count);
        Assert(own.Any(t => t.Sub == NewsEngine.SubSpace) && own.Any(t => t.Sub == NewsEngine.SubAgency), "both communities are alive");
        Eq(2, s.Forum.Count(t => t.Origin == "rules" && t.Locked && t.Author == NewsEngine.ModHandle), "one pinned welcome post per community");
        var kinds = own.Select(t => t.Origin).Distinct().ToList();
        foreach (string k in new[] { "wish", "land", "next", "craft", "armchair", "crew", "debris", "leak", "meme", "sighting", "beginner", "til", "rival", "conspiracy", "poll" })
            Assert(kinds.Contains(k), "kind seen: " + k + " (got " + string.Join(",", kinds.ToArray()) + ")");
        Assert(own.All(t => t.Title != "" && !t.Title.Contains("{") && !t.Body.Contains("{") && t.Comments.Count >= 2 && t.Comments.All(c => c.Text != "" && !c.Text.Contains("{") && c.Id != "")), "every post reads as finished text with a thread under it");
        // Wishes are about places the agency has not been; landings about places it has only orbited.
        Assert(own.Where(t => t.Origin == "wish").All(t => !t.Title.Contains("Mun") && !t.Title.Contains("Minmus")), "nobody wishes for a place already visited");
        Assert(own.Where(t => t.Origin == "land").All(t => t.Title.Contains("Minmus")), "landing wishes are for the orbited moon");
        // Dumb takes are voted down, and the reply that sets them straight wins.
        var tinfoil = own.Where(t => t.Origin == "conspiracy").ToList();
        Assert(tinfoil.All(t => t.Score < 0 && t.Comments[0].Likes > -t.Score), "conspiracy posts sit below zero under a well-voted correction");
        Assert(own.Where(t => t.Origin != "conspiracy" && t.Origin != "leak").All(t => t.Score > 0), "ordinary posts are voted up");
        Assert(own.SelectMany(t => t.Comments).Any(c => c.Likes < 0), "bad comments are voted down too");
        Assert(own.SelectMany(t => t.Comments).Any(c => c.Text == NewsEngine.DeletedText || c.Text == NewsEngine.RemovedText), "now and then a comment is gone");
        Assert(own.All(t => t.Comments.All(c => c.ReplyTo == "" || t.Comments.Any(x => x.Id == c.ReplyTo))), "every reply points at a comment in its own thread");
        Assert(own.Select(t => t.Title).Distinct().Count() >= own.Count - 3, "titles rarely repeat");
        Assert(own.Count(t => NewsEngine.Regular(t.Author) != null) > own.Count / 3, "regulars start many of the posts");
        // Rivals stay small.
        foreach (var t in own.Where(t => t.Origin == "rival")) Assert(!(t.Title + t.Body).Contains("Mun") && !(t.Title + t.Body).Contains("Duna"), "rival talk never leaves Kerbin");
        // Everything is in the save.
        var back = NewsState.Load(Snapshot(s));
        Eq(s.Forum.Count, back.Forum.Count, "threads saved");
        var a = own.First(t => t.Origin == "conspiracy"); var b = back.Forum.First(t => t.Id == a.Id);
        Assert(b.Sub == a.Sub && b.Origin == a.Origin && b.Score == a.Score && b.Locked == a.Locked && b.Comments.Count == a.Comments.Count && b.Comments[0].Likes == a.Comments[0].Likes, "community, kind, votes and lock survive a save");
        Assert(back.LastForumUT == s.LastForumUT, "posting clock saved");
        // Off means off.
        g.ForumPosts = 0;
        int n = s.Forum.Count(t => t.Origin != "story");
        for (int d = 41; d <= 60; d++) eng.Tick(Day * d, d, true);
        Eq(n, s.Forum.Count(t => t.Origin != "story"), "no posts with the setting off");
        Assert(before >= 1, "setup");
    }

    public static void TestKerdditPostsRideInTheBackgroundNewsCall()
    {
        var t = new CoreTests.FakeTransport { Responder = CoreTests.AnthropicReply };
        var g = CoreTests.OnlineSettings();
        var eng = Busy(g, t);
        var s = eng.State;
        eng.Tick(Day * 1, 1, true);
        int sent = t.Sent.Count;
        HttpRequestSpec ask = null;
        t.Responder = req =>
        {
            string u = UserPrompt(req);
            if (!u.Contains("KERDDIT POST ITEMS")) return CoreTests.AnthropicReply(req);
            ask = req;
            return Anthropic("{\"stories\":[{\"item\":1,\"headline\":\"Quiet skies over the space center\",\"subhead\":\"Calm.\",\"body\":\"Nothing much.\"}],\"threads\":["
                + "{\"item\":1,\"title\":\"ok hear me out\",\"body\":\"A thought.\",\"author\":\"delta_v_dana\",\"score\":212,\"replies\":[{\"author\":\"TruthOrbiter\",\"text\":\"it is all staged\",\"likes\":-31,\"reply_to\":\"\"},{\"author\":\"RetiredRocketeer_Bob\",\"text\":\"It is not.\",\"likes\":140,\"reply_to\":\"r1\"}]},"
                + "{\"item\":2,\"title\":\"second one\",\"body\":\"\",\"author\":\"staging_error\",\"score\":-44,\"replies\":[{\"author\":\"MunGazer\",\"text\":\"no\",\"likes\":90,\"reply_to\":\"\"}]}]}");
        };
        eng.Tick(Day * 4, 2, true);
        Assert(ask != null, "the roundup asks for the posts");
        Eq(1, t.Sent.Skip(sent).Count(r => UserPrompt(r).Contains("KERDDIT POST ITEMS") || UserPrompt(r).Contains("Posts to write:")), "one request carries news and posts together");
        string sys = Json.Str(Json.Parse(ask.Body), "system", "") + ask.Body, user = UserPrompt(ask);
        Assert(sys.Contains("k/KerbinSpaceAgency") && sys.Contains("k/space") && sys.Contains("can be negative") && sys.Contains("TruthOrbiter") && sys.Contains("only ever work in orbit around Kerbin"), "communities, voting, regulars and the rival rule are in the instructions");
        Assert(user.Contains("In k/space") && user.Contains("In k/KerbinSpaceAgency") && user.Contains("kind: "), "each post names its community and kind");
        var mine = s.Forum.Where(x => x.Origin != "" && x.Origin != "launch" && x.Origin != "rules" && x.Origin != "story").ToList();
        Eq(3, mine.Count, "three posts at the normal setting");
        var first = mine.First(x => x.Title == "ok hear me out");
        Assert(first.Score == 212 && first.Comments.Count >= 2 && first.Comments.Any(c => c.Likes == -31) && first.Comments.First(c => c.Likes == 140).ReplyTo == first.Comments.First(c => c.Likes == -31).Id, "the AI's votes and reply chain are kept, negative ones included");
        Assert(mine.Any(x => x.Title == "second one" && x.Score == -44), "a post can end below zero");
        Assert(mine.Count(x => x.Title != "ok hear me out" && x.Title != "second one") == 1, "the post the AI skipped is written from templates");
        Assert(s.Articles.Any(a => a.Headline == "Quiet skies over the space center"), "the news in the same reply still lands");
        // With background news off the posts keep their own clock, and still go out as one request.
        g.WorldNews = 0;
        int n = t.Sent.Count;
        for (int d = 5; d <= 9; d++) eng.Tick(Day * d, d, true);
        var alone = t.Sent.Skip(n).Where(r => UserPrompt(r).Contains("Posts to write:")).ToList();
        Assert(alone.Count >= 1 && alone.Count <= 2 && alone[0].Feature == "Kerddit posts", "posts on their own clock: " + alone.Count);
        // AI amount below "most": templates, no request.
        g.WorldNews = 2; g.ApplyAiAmount(GlobalSettings.AiBig);
        n = t.Sent.Count; int had = s.Forum.Count;
        for (int d = 10; d <= 30; d++) eng.Tick(Day * d, d, true);
        Assert(!t.Sent.Skip(n).Any(r => UserPrompt(r).Contains("KERDDIT") || UserPrompt(r).Contains("Posts to write:")) && s.Forum.Count > had, "at 'big news only' the posts come from templates");
    }

    public static void TestKerdditPagesLookLikeAForum()
    {
        Phrases.ForgetRecent();
        var g = new GlobalSettings { OfflineMode = true, ForumPosts = 3 };
        var eng = Busy(g, null);
        var s = eng.State;
        for (int d = 1; d <= 12; d++) eng.Tick(Day * d, d, true);
        double now = Day * 12.6;
        var sites = MakeSites(eng, now);
        var urls = new List<string> { "kerddit.kb", "kerddit.kb?sort=new", "kerddit.kb?sort=top", "kerddit.kb/k/space", "kerddit.kb/k/KerbinSpaceAgency", "kerddit.kb/k/agency", "kerddit.kb/b/memes", "kerddit.kb/submit", "kerddit.kb/u/TruthOrbiter", "kerddit.kb/u/KerdditMods", "kerddit.kb/u/LaunchBot" };
        urls.AddRange(s.Forum.Select(x => "kerddit.kb/t/" + x.Id));
        foreach (var u in urls)
        {
            var p = sites.Render(u);
            Assert(!p.Html.Contains("{{") && !p.Title.Contains("Not found") && p.Html.Contains("icon-kerddit.png"), "page renders: " + u);
            var root = Html.Parse(p.Html);
            Css.Apply(root, Css.Parse(p.Css));
        }
        string front = sites.Render("kerddit.kb").Html, space = sites.Render("kerddit.kb/k/space").Html, mine = sites.Render("kerddit.kb/k/KerbinSpaceAgency").Html;
        Assert(front.Contains("k/space") && front.Contains("k/KerbinSpaceAgency") && front.Contains("% upvoted") && front.Contains("Next launch") && front.Contains("Rules") && front.Contains("Regulars"), "front page: communities, ratio, sidebar");
        Assert(space.Contains("kerbals online") && space.Contains("stargazers") && space.Contains("PINNED") && space.Contains("Welcome to k/space"), "community page: members, online, pinned welcome");
        Assert(!front.Contains("Welcome to k/space"), "welcome posts stay in their own community");
        Assert(mine.Contains("Welcome to k/KerbinSpaceAgency") && !mine.Contains("Welcome to k/space"), "each community lists only its own posts");
        Assert(front.Contains("Speculation") || mine.Contains("Speculation") || front.Contains("Rumor") || front.Contains("Meme"), "post flair");
        // Scores and comment counts grow after a post goes up.
        var post = s.Forum.Where(x => x.Origin != "" && x.Origin != "rules" && x.Origin != "launch" && x.Score > 40 && x.Comments.Count >= 3).OrderByDescending(x => x.UT).First();
        var early = MakeSites(eng, post.UT + 60);
        var late = MakeSites(eng, post.UT + Day * 5);
        Assert(Math.Abs(early.ShownScore(post, post.UT + 60)) < Math.Abs(post.Score) / 3 && late.ShownScore(post, post.UT + Day * 5) == post.Score, "votes build up to the final score");
        string e = early.Render("kerddit.kb/t/" + post.Id).Html, l = late.Render("kerddit.kb/t/" + post.Id).Html;
        Assert(!e.Contains(">" + post.Comments.Count + " comments<") && l.Contains(">" + post.Comments.Count + " comments<"), "comments arrive over time");
        Assert(!MakeSites(eng, post.UT - 10).Render("kerddit.kb").Html.Contains(Html.Escape(post.Title)), "a post is not listed before it is made");
        // A dumb post shows below zero.
        var bad = s.Forum.FirstOrDefault(x => x.Origin == "conspiracy");
        if (bad != null)
        {
            string b = MakeSites(eng, bad.UT + Day * 5).Render("kerddit.kb/t/" + bad.Id).Html;
            Assert(b.Contains("class=\"neg\">-") && b.Contains("Tinfoil") && b.Contains("comment") && b.Contains(" low"), "negative score, flair and greyed-out comments on a conspiracy post");
        }
        // The launch megathread is pinned for the day, then lets go.
        var mega = s.Forum.First(x => x.Origin == "launch");
        Assert(MakeSites(eng, mega.UT + Day * 0.5).Render("kerddit.kb").Html.Contains("PINNED") && !sites.Render("kerddit.kb").Html.Contains("PINNED"), "megathread pinned for a day and a half");
        // Locked threads take no comments.
        var rules = s.Forum.First(x => x.Origin == "rules");
        Assert(eng.PlayerComment("t:" + rules.Id, "hello", true, "", "", now) == null && sites.Render("kerddit.kb/t/" + rules.Id).Html.Contains("locked by the moderators"), "locked");
        // The player picks a community when posting.
        sites.Handle("action:submit-sub/space", null);
        var r = sites.Handle("action:post-thread/anon", new Dictionary<string, string> { { "title", "Best beginner telescope?" }, { "body", "Asking for me." }, { "handle", "me" } });
        var made = s.Forum.Last();
        Assert(r.Navigate == "kerddit.kb/t/" + made.Id && made.Sub == NewsEngine.SubSpace && made.Player, "player post lands in the chosen community");
        // Member pages and karma.
        string crank = sites.Render("kerddit.kb/u/TruthOrbiter").Html;
        Assert(crank.Contains("u/TruthOrbiter") && crank.Contains("Just asking questions") && eng.Karma("TruthOrbiter") < 0 && eng.Karma("RetiredRocketeer_Bob") > 1000, "the crank has negative karma, the engineer plenty");
        Assert(eng.SubMembers(NewsEngine.SubSpace) > eng.SubMembers(NewsEngine.SubAgency) && eng.SubOnline(NewsEngine.SubAgency, now) > 0, "member counts");
        int was = eng.SubMembers(NewsEngine.SubAgency);
        eng.Ingest(CoreTests.Ev(EventTypes.Landing, now, "v1", "Duna", "Jebediah Kerman"));
        Assert(eng.SubMembers(NewsEngine.SubAgency) > was, "a big success brings new members");

        string dump = Environment.GetEnvironmentVariable("KERDDIT_PREVIEW");
        if (!string.IsNullOrEmpty(dump))
        {
            var top = s.Forum.Where(x => x.Origin != "rules" && x.Comments.Count >= 4).OrderByDescending(x => x.Comments.Count).First();
            var view = MakeSites(eng, mega.UT + Day * 11);
            foreach (var kv in new Dictionary<string, string> { { "front", "kerddit.kb" }, { "agency", "kerddit.kb/k/agency" }, { "space", "kerddit.kb/k/space" }, { "thread", "kerddit.kb/t/" + (bad ?? top).Id }, { "user", "kerddit.kb/u/TruthOrbiter" } })
            {
                var p = view.Render(kv.Value);
                File.WriteAllText(Path.Combine(dump, kv.Key + ".html"), "<style>" + p.Css + "</style>" + p.Html);
            }
        }
    }
}
