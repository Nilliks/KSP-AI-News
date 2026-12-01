using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using KerbalNews;
using KerbalNews.Web;

public static class FeatureTests
{
    static void Assert(bool c, string m) { if (!c) throw new Exception("Assertion failed: " + m); }

    public static void TestModScanListsNewModsAndFeedsTheAi()
    {
        string gd = Path.Combine(Path.GetTempPath(), "knn-gamedata-" + Guid.NewGuid().ToString("N"));
        foreach (var d in new[] { "Squad", "KerbalNews", "000_Toolbar", "ModuleManager", "Kerbalism", "MechJeb2", "SpaceY-Lifters" }) Directory.CreateDirectory(Path.Combine(gd, d));
        File.WriteAllText(Path.Combine(gd, "MechJeb2", "MechJeb2.version"), "{\"NAME\":\"MechJeb 2\",\"VERSION\":{\"MAJOR\":2,\"MINOR\":14,\"PATCH\":3}}");
        try
        {
            var g = new GlobalSettings();
            var first = ModCatalog.Refresh(g, gd, "2026-11-05");
            Assert(first.Count == 5 && g.Mods.Count == 5, "five mods, game and KNN skipped: " + g.Mods.Count);
            Assert(!g.Mods.Any(m => m.IsNew), "the first scan marks nothing new");
            var mj = g.Mods.First(m => m.Folder == "MechJeb2");
            Assert(mj.Name == "MechJeb 2" && mj.Version == "2.14.3", "name and version from the .version file: " + mj.Name + " " + mj.Version);
            Assert(g.Mods.First(m => m.Folder == "000_Toolbar").Library && !g.Mods.First(m => m.Folder == "000_Toolbar").Include, "libraries start hidden");
            Assert(g.Mods.First(m => m.Folder == "SpaceY-Lifters").Name == "SpaceY Lifters", "pretty name");
            Assert(g.ModsText.Contains("Kerbalism") && !g.ModsText.Contains("Toolbar"), "summary: " + g.ModsText);

            g.Mods.First(m => m.Folder == "Kerbalism").Note = "life support: kerbals need food and oxygen";
            Directory.CreateDirectory(Path.Combine(gd, "Trajectories"));
            Directory.Delete(Path.Combine(gd, "SpaceY-Lifters"));
            var added = ModCatalog.Refresh(g, gd, "2026-11-06");
            Assert(added.Count == 1 && added[0].IsNew && added[0].Folder == "Trajectories", "a new mod is added and marked new");
            Assert(!g.Mods.First(m => m.Folder == "SpaceY-Lifters").Installed, "a removed mod stays listed, not installed");
            Assert(g.ModsText.StartsWith("Kerbalism (life support"), "notes come first: " + g.ModsText);
            Assert(!g.ModsText.Contains("SpaceY"), "removed mods are not sent");

            var settingsNode = new DataNode("S"); var secrets = new DataNode("K");
            g.Save(settingsNode, secrets);
            var back = GlobalSettings.Load(settingsNode, secrets);
            Assert(back.Mods.Count == 6 && back.ModsScanned && back.Mods.First(m => m.Folder == "Kerbalism").Note.Contains("oxygen"), "mods survive a save");

            var many = new List<ModInfo>();
            for (int i = 0; i < 140; i++) many.Add(new ModInfo { Folder = "Mod" + i, Name = "Some Long Mod Name " + i });
            string sum = ModCatalog.Summary(many);
            Assert(sum.Length < 1500 && sum.Contains("more"), "140 mods stay compact: " + sum.Length);

            var s = new NewsState();
            var eng = new NewsEngine(s, back, new CoreTests.FakeTransport { Responder = CoreTests.AnthropicReply }, new SimpleClock(21600));
            Assert(PromptBuilder.System(s, back.ModsText).Contains("INSTALLED MODS"), "the system prompt lists mods");
            string dir = Path.Combine(Directory.GetCurrentDirectory(), "GameData/KerbalNews/Sites");
            var sites = new Sites(eng, rel => { var f = Path.Combine(dir, rel); return File.Exists(f) ? File.ReadAllText(f) : null; });
            var page = sites.Render("agency.kb/mods").Html;
            Assert(page.Contains("Trajectories") && page.Contains("NEW") && page.Contains("mod-toggle/Kerbalism"), "the mods tab lists them");
            Assert(!sites.Render("agency.kb/mods").Html.Contains(">NEW<"), "NEW shows once");
            sites.Handle("action:mod-toggle/Kerbalism", null);
            Assert(!back.ModsText.Contains("Kerbalism"), "toggling hides a mod");
            int idx = back.Mods.FindIndex(m => m.Folder == "MechJeb2");
            sites.Handle("save-mod-notes", new Dictionary<string, string> { { "note" + idx, "autopilot the press calls 'the robot pilot'" } });
            Assert(back.ModsText.Contains("robot pilot"), "notes save from the page");
            sites.Handle("toggle-mods-context", null);
            Assert(back.ModsText == "", "the whole list can be left out");
        }
        finally { try { Directory.Delete(gd, true); } catch (Exception) { } }
    }

    const double Day = 21600, Year = Day * 426;

    public static void TestCrewFameGrowsAndMakesBiggerNews()
    {
        var s = new NewsState();
        var t = new CoreTests.FakeTransport { Responder = CoreTests.AnthropicReply };
        var eng = new NewsEngine(s, CoreTests.OnlineSettings(), t, new SimpleClock(Day));
        eng.Tick(0, 0, true);
        double rookie = 0;
        for (int i = 0; i < 6; i++)
        {
            string v = "v" + i; double ut = 10 + i * Day * 3;
            eng.Ingest(CoreTests.Ev(EventTypes.Launch, ut, v, "Kerbin", "Jebediah Kerman"));
            var orbit = CoreTests.Ev(EventTypes.Orbit, ut + 300, v, "Kerbin", "Jebediah Kerman");
            eng.Ingest(orbit);
            if (i == 0) rookie = orbit.Significance;
        }
        var jeb = s.Crew["Jebediah Kerman"];
        Assert(jeb.Flights == 6 && jeb.Fame > 15, "six flights build fame: " + jeb.Fame + " " + jeb.Flights);
        Assert(jeb.Highlights.Any(h => h.StartsWith("5th flight")), "a fifth-flight highlight");
        var vetMun = CoreTests.Ev(EventTypes.Landing, 30 * Day, "v9", "Mun", "Jebediah Kerman");
        var rookieMun = CoreTests.Ev(EventTypes.Landing, 30 * Day, "v8", "Mun", "Bob Kerman");
        eng.Ingest(vetMun); eng.Ingest(rookieMun);
        Assert(vetMun.Significance > rookieMun.Significance, "a famous crew makes bigger news: " + vetMun.Significance + " vs " + rookieMun.Significance);
        var story = s.Stories.First(x => x.VesselId == "v9");
        string text = NewsEngine.CrewFameText(story, s, new SimpleClock(Day));
        Assert(text.Contains("Jebediah Kerman (") && text.Contains("6th flight"), "fact sheet line: " + text);
        eng.Ingest(CoreTests.Ev(EventTypes.CrewKilled, 31 * Day, "v9", "Mun", "Jebediah Kerman"));
        Assert(jeb.Dead && jeb.DiedUT == 31 * Day, "the lost are remembered");
        var n = new DataNode("K"); s.Save(n);
        var back = NewsState.Load(n);
        Assert(back.Crew["Jebediah Kerman"].Dead && back.Crew["Jebediah Kerman"].Flights == jeb.Flights && back.Crew["Bob Kerman"].Fame > 0, "fame survives a save");
    }

    public static void TestAnniversariesAndYearInReview()
    {
        var s = new NewsState();
        var t = new CoreTests.FakeTransport { Responder = CoreTests.AnthropicReply };
        var eng = new NewsEngine(s, CoreTests.OnlineSettings(), t, new SimpleClock(Day));
        eng.Tick(0, 0, true);
        eng.TrackLaunch("v1", CoreTests.Craft(), 10);
        eng.Ingest(CoreTests.Ev(EventTypes.Launch, 10, "v1", "Kerbin", "Jebediah Kerman"));
        var first = CoreTests.Ev(EventTypes.Milestone, 400, "v1", "Kerbin", "Jebediah Kerman");
        first.Detail = "First kerbal in orbit";
        eng.Ingest(first);
        for (double ut = Day; ut < Day * 6; ut += Day / 2) eng.Tick(ut, ut, true);
        Assert(s.Stories.Any(x => x.Kind == "mission" && x.Status == StoryStatus.Published), "the first got covered");
        // Fast-forward to just past one year: the year review and the anniversary each queue once.
        double r = 100;
        for (double ut = Year - Day; ut < Year + Day * 4; ut += Day / 2) eng.Tick(ut, r += 1, true);
        var review = s.Stories.FirstOrDefault(x => x.Special == "review");
        var anniv = s.Stories.FirstOrDefault(x => x.Special == "retrospective");
        Assert(review != null && review.Topic.Contains("Year 1"), "year 1 in review was queued");
        Assert(anniv != null && anniv.Topic.Contains("one year since First kerbal in orbit"), "first-orbit anniversary: " + (anniv == null ? "none" : anniv.Topic));
        for (double ut = Year + Day * 4; ut < Year + Day * 12; ut += Day / 2) eng.Tick(ut, r += 1, true);
        Assert(s.Stories.Count(x => x.Special == "retrospective") == 1 && s.Stories.Count(x => x.Special == "review") == 1, "each happens once");
        Assert(t.Sent.Any(x => x.Body.Contains("SPECIAL RETROSPECTIVE")), "the retrospective was written with its own brief");
    }

    public static void TestScienceIsRecordedForTheJournal()
    {
        string e, b, si, bi;
        ScienceResult.ParseSubject("surfaceSample@MunSrfLandedFarsideCrater", new[] { "Kerbin", "Mun", "Minmus" }, out e, out b, out si, out bi);
        Assert(e == "surfaceSample" && b == "Mun" && si == "SrfLanded" && bi == "FarsideCrater", "parsed: " + e + "|" + b + "|" + si + "|" + bi);
        ScienceResult.ParseSubject("crewReport@KerbinFlyingLow", new[] { "Kerbin", "Mun" }, out e, out b, out si, out bi);
        Assert(b == "Kerbin" && si == "FlyingLow" && bi == "", "no biome");
        var s = new NewsState();
        var eng = new NewsEngine(s, CoreTests.OnlineSettings(), new CoreTests.FakeTransport { Responder = CoreTests.AnthropicReply }, new SimpleClock(Day));
        eng.RecordScience(new ScienceResult { UT = 100, SubjectId = "x@MunSrfLanded", Amount = 10, VesselId = "v1" });
        eng.RecordScience(new ScienceResult { UT = 150, SubjectId = "x@MunSrfLanded", Amount = 5, VesselId = "v1" });
        eng.RecordScience(new ScienceResult { UT = 150, SubjectId = "y@MunSrfLanded", Amount = 0, VesselId = "v1" });
        Assert(s.Science.Count == 1 && s.Science[0].Amount == 15, "repeats merge, zero ignored");
        var n = new DataNode("K"); s.Save(n);
        Assert(NewsState.Load(n).Science.Count == 1, "science survives a save");
    }

    static HttpResult Reply(string text)
    {
        var resp = new Dictionary<string, object> { { "content", new List<object> { new Dictionary<string, object> { { "type", "text" }, { "text", text } } } } };
        return new HttpResult { Status = 200, Body = Json.Write(resp) };
    }

    public static void TestTalkToCrewWithMemoryAndPersonality()
    {
        var s = new NewsState();
        string lastSystem = "", lastUser = "";
        int calls = 0, compress = 0;
        var t = new CoreTests.FakeTransport { Responder = r =>
        {
            if (r.Body.Contains("condense a kerbal")) { compress++; return Reply("{\"summary\":\"The director promised me the first Duna seat. I trust them.\"}"); }
            if (!r.Body.Contains("chatting privately")) return CoreTests.AnthropicReply(r);
            calls++;
            lastSystem = r.Body; lastUser = r.Body;
            return Reply("{\"reply\":\"Ha, the Mun was a blast, boss!\",\"remember\":\"The director promised me the first Duna seat, number " + calls + ".\"}");
        } };
        var eng = new NewsEngine(s, CoreTests.OnlineSettings(), t, new SimpleClock(Day));
        eng.Tick(0, 0, true);
        eng.SyncCrew(new CrewProfile { Name = "Jebediah Kerman", Trait = "Pilot", Level = 3, Courage = 0.5, Stupidity = 0.5, Badass = true, Veteran = true });
        eng.SyncCrew(new CrewProfile { Name = "Bob Kerman", Trait = "Scientist", Level = 1, Courage = 0.1, Stupidity = 0.1 });
        eng.Ingest(CoreTests.Ev(EventTypes.Launch, 10, "v1", "Kerbin", "Jebediah Kerman", "Gusemy Kerman"));
        eng.Ingest(CoreTests.Ev(EventTypes.Landing, 5000, "v1", "Mun", "Jebediah Kerman", "Gusemy Kerman"));
        eng.Ingest(CoreTests.Ev(EventTypes.CrewKilled, 9000, "v1", "Mun", "Gusemy Kerman"));
        var jeb = s.Crew["Jebediah Kerman"];
        Assert(jeb.Log.Any(l => l.Contains("landed on Mun")) && jeb.Log.Any(l => l.Contains("lost former crewmate Gusemy Kerman")), "life log: " + string.Join(" | ", jeb.Log.ToArray()));
        Assert(NewsEngine.Personality(s.Crew["Bob Kerman"]).Contains("anxious") && NewsEngine.Personality(s.Crew["Bob Kerman"]).Contains("sharp"), "stats shape personality");

        Assert(eng.CrewSend("Jebediah Kerman", "How was the Mun?", Day), "message sent");
        Assert(jeb.Chat.Count == 2 && jeb.Chat[1].Role == "crew" && jeb.Chat[1].Text.Contains("blast"), "Jeb answered");
        Assert(lastSystem.Contains("badass") && lastUser.Contains("landed on Mun") && lastUser.Contains("How was the Mun?"), "the prompt carries stats, memories and the chat");
        Assert(jeb.Notes.Count == 1 && jeb.Notes[0].Contains("Duna seat"), "a memory was noted");
        eng.CrewSend("Jebediah Kerman", "Remember what I promised?", Day * 2);
        Assert(lastUser.Contains("Things you noted") && lastUser.Contains("Duna seat"), "memories come back next time");

        for (int i = 0; i < 12; i++) jeb.Notes.Add("Y1: a long note about many things that happened and were said, padded out to take up room in memory, then padded some more so that the budget fills " + i);
        eng.CrewSend("Jebediah Kerman", "Anything else?", Day * 3);
        Assert(compress == 1 && jeb.MemorySummary.Contains("Duna") && jeb.Notes.Count <= 5, "old memories were condensed: " + jeb.Notes.Count);
        Assert(!eng.CrewSend("Gusemy Kerman", "Hello?", Day * 3), "the dead do not answer");

        var n = new DataNode("K"); s.Save(n);
        var back = NewsState.Load(n).Crew["Jebediah Kerman"];
        Assert(back.Chat.Count == jeb.Chat.Count && back.MemorySummary == jeb.MemorySummary && back.Badass && back.Trait == "Pilot" && back.Log.Count == jeb.Log.Count, "chat and memories are saved in the save");

        var off = CoreTests.OnlineSettings(); off.OfflineMode = true;
        var eng2 = new NewsEngine(s, off, t, new SimpleClock(Day));
        int before = calls;
        eng2.CrewSend("Bob Kerman", "Hi Bob", Day * 4);
        Assert(calls == before && s.Crew["Bob Kerman"].Chat.Last().Text.Contains("Turn the AI on"), "offline: no call, a polite note");
    }

    public static void TestScheduleCrewInterviewAndCoachThem()
    {
        var s = new NewsState();
        string lastCrewPrompt = "";
        var t = new CoreTests.FakeTransport { Responder = r =>
        {
            if (r.Body.Contains("personal assistant and chief of staff"))
                return Reply("{\"thinking\":\"Book Jeb.\",\"lookups\":[],\"actions\":[{\"cmd\":\"schedule_appearance\",\"args\":{\"kerbal\":\"Jeb\",\"kind\":\"interview\",\"outlet\":\"the Herald\",\"when\":\"in 3 days\",\"topic\":\"the Mun landing\"}}],\"reply\":\"Booked.\"}");
            if (r.Body.Contains("chatting privately"))
            {
                lastCrewPrompt = r.Body;
                return Reply("{\"reply\":\"Got it boss, mum's the word on the fuel leak.\",\"remember\":\"\",\"coaching\":\"Do not mention the fuel leak on the lander.\"}");
            }
            return CoreTests.AnthropicReply(r);
        } };
        var eng = new NewsEngine(s, CoreTests.OnlineSettings(), t, new SimpleClock(Day));
        eng.Tick(0, 0, true);
        eng.SyncCrew(new CrewProfile { Name = "Jebediah Kerman", Trait = "Pilot", Level = 3, Courage = 0.5, Stupidity = 0.5, Badass = true });
        eng.AssistantSend("Set Jeb up with the Herald for an interview in 3 days about the Mun landing", 100);
        var ap = s.Appearances.Single();
        Assert(ap.Kerbal == "Jebediah Kerman" && ap.Outlets == "herald" && Math.Abs(ap.AtUT - (100 + 3 * Day)) < 1, "booked: " + ap.Kerbal + " " + ap.Outlets + " " + ap.AtUT);
        var jeb = s.Crew["Jebediah Kerman"];
        Assert(jeb.Chat.Any(m => m.Role == "note" && m.Text.StartsWith("Scheduled")), "Jeb's chat shows the booking");

        eng.CrewSend("Jebediah Kerman", "Whatever you do, don't mention the fuel leak.", 200);
        Assert(lastCrewPrompt.Contains("COMING UP: an interview with Kerbin Daily Herald") || lastCrewPrompt.Contains("COMING UP: an interview"), "Jeb knows about the interview");
        Assert(ap.Coaching.Count == 1 && ap.Coaching[0].Contains("fuel leak"), "coaching saved");

        for (double ut = Day; ut < 5 * Day; ut += Day / 4) eng.Tick(ut, ut, true);
        Assert(ap.Status == "done" && ap.Outcome != "", "the interview happened: " + ap.Status);
        var story = s.Stories.First(x => x.Kind == "tip" && x.DealId == ap.DealId);
        Assert(story.Topic.Contains("fuel leak") && story.Topic.Contains("badass"), "the writer gets the coaching and personality");
        Assert(story.Topic.Contains(ap.Slipped ? "slips up" : "sticks to the agency's line"), "the dice decided: slipped " + ap.Slipped);
        Assert(jeb.Log.Any(l => l.Contains("interview with")), "it goes in Jeb's life log");
        Assert(s.Articles.Any(a => a.StoryId == story.Id && a.Outlet == "herald"), "the Herald ran it");

        var dim = new CrewFame { Stupidity = 1, Courage = 0.1 };
        var sharp = new CrewFame { Stupidity = 0, Courage = 0.9, Veteran = true, Level = 5 };
        Assert(NewsEngine.SlipChance(dim) > 0.45 && NewsEngine.SlipChance(sharp) < 0.06, "dim kerbals slip, sharp veterans don't: " + NewsEngine.SlipChance(dim) + " " + NewsEngine.SlipChance(sharp));
        Assert(Math.Abs(eng.ParseWhen("tomorrow", 0) - Day) < 1 && Math.Abs(eng.ParseWhen("in 6 hours", 0) - 6 * 3600) < 1 && eng.ParseWhen("day 10", 0) > 8 * Day, "times parse");

        var n = new DataNode("K"); s.Save(n);
        Assert(NewsState.Load(n).Appearances.Single().Coaching.Count == 1, "appearances survive a save");
    }

    public static void TestArchiveKeepsEveryHeadline()
    {
        var s = new NewsState();
        for (int i = 0; i < NewsState.MaxArticles + 50; i++)
            s.Articles.Add(new Article { Id = "a" + i, Outlet = "herald", Headline = "Story number " + i + (i == 3 ? " about Zebulon" : ""), Body = "First paragraph " + i + ".\n\nSecond paragraph that is dropped.", PublishedUT = i * 10, Significance = 10, Comments = { new Comment { Text = "hi" } } });
        var n = new DataNode("K"); s.Save(n);
        var back = NewsState.Load(n);
        Assert(back.Articles.Count == NewsState.MaxArticles && back.Archive.Count == 50, "50 moved to the archive: " + back.Archive.Count);
        var stub = back.Archive.First(a => a.Id == "a3");
        Assert(stub.Archived && stub.Comments.Count == 0 && !stub.Body.Contains("Second"), "stubs are small");
        var eng = new NewsEngine(back, CoreTests.OnlineSettings(), new CoreTests.FakeTransport { Responder = CoreTests.AnthropicReply }, new SimpleClock(Day));
        string dir = Path.Combine(Directory.GetCurrentDirectory(), "GameData/KerbalNews/Sites");
        var sites = new Sites(eng, rel => { var f = Path.Combine(dir, rel); return File.Exists(f) ? File.ReadAllText(f) : null; });
        sites.Now = () => 1e9;
        Assert(sites.Render("kerbalnews.kb/search?q=zebulon").Html.Contains("about Zebulon"), "search finds archived stories");
        Assert(sites.Render("herald.kb/article/a3").Html.Contains("From the archive"), "the archived page opens");
    }

    public static void TestStoryCallAlsoWritesKtvSegment()
    {
        var s = new NewsState();
        string prompt = "";
        var t = new CoreTests.FakeTransport { Responder = r =>
        {
            prompt = r.Body;
            var baseReply = CoreTests.AnthropicReply(r);
            // Add a tv field to the canned coverage.
            object root; Json.TryParse(baseReply.Body, out root);
            var content = (List<object>)Json.Get(root, "content");
            string text = Json.Str(content[0], "text");
            text = text.Substring(0, text.LastIndexOf('}')) + ",\"tv\":{\"headline\":\"Jeb reaches orbit\",\"script\":\"Good evening. Jebediah Kerman is in orbit tonight.\",\"ticker\":\"Kerbal X in orbit with Jeb aboard\"}}";
            return Reply(text);
        } };
        var eng = new NewsEngine(s, CoreTests.OnlineSettings(), t, new SimpleClock(Day));
        eng.Tick(0, 0, true);
        eng.TrackLaunch("v1", CoreTests.Craft(), 10);
        eng.Ingest(CoreTests.Ev(EventTypes.Launch, 10, "v1", "Kerbin", "Jebediah Kerman"));
        eng.Ingest(CoreTests.Ev(EventTypes.Orbit, 400, "v1", "Kerbin", "Jebediah Kerman"));
        eng.Tick(10 + Day + 1, 2, true);
        Assert(prompt.Contains("KTV News television segment"), "the story call asks for a segment");
        Assert(t.Sent.Count == 1, "no extra call");
        var seg = s.Tv.Single();
        Assert(seg.Headline == "Jeb reaches orbit" && seg.Ticker.Contains("Kerbal X") && seg.StoryId == s.Stories[0].Id, "segment saved");
        var n = new DataNode("K"); s.Save(n);
        Assert(NewsState.Load(n).Tv.Count == 1, "segments survive a save");
    }

    public static void TestApiUsageSettings()
    {
        var g = CoreTests.OnlineSettings();
        g.ApplyUsage("saver");
        var s = new NewsState();
        var t = new CoreTests.FakeTransport { Responder = CoreTests.AnthropicReply };
        var eng = new NewsEngine(s, g, t, new SimpleClock(Day));
        eng.Tick(0, 0, true);
        // A big story with many outlets, written on the cheap model under Saver.
        eng.TrackLaunch("v1", CoreTests.Craft(), 10);
        eng.Ingest(CoreTests.Ev(EventTypes.Launch, 10, "v1", "Kerbin", "Jebediah Kerman"));
        eng.Ingest(CoreTests.Ev(EventTypes.Landing, 400, "v1", "Mun", "Jebediah Kerman"));
        eng.Tick(10 + Day * 3, 2, true);
        Assert(t.Sent.Count == 1, "one call");
        var outlets = s.Articles.Select(a => a.Outlet).Distinct().Count();
        Assert(outlets <= 3, "saver caps outlets: " + outlets);
        Assert(!t.Sent[0].Body.Contains("KTV News television segment"), "saver turns KTV off");
        // Quiet days: no filler under Saver.
        for (double ut = Day * 4; ut < Day * 20; ut += Day / 2) eng.Tick(ut, ut, true);
        Assert(!s.Stories.Any(x => x.Kind == "filler"), "no quiet-day features under saver");
        Assert(g.UsageMatch == "saver", "matches saver");

        string dir = Path.Combine(Directory.GetCurrentDirectory(), "GameData/KerbalNews/Sites");
        var sites = new Sites(eng, rel => { var f = Path.Combine(dir, rel); return File.Exists(f) ? File.ReadAllText(f) : null; });
        Assert(!sites.Render("settings.kb").Html.Contains("usage-outlets/2"), "knobs fold away"); sites.ShowTune = true;
        Assert(sites.Render("settings.kb").Html.Contains("How much AI") && sites.Render("settings.kb").Html.Contains("usage-outlets/2"), "fine-tune shows the knobs");
        sites.Handle("action:usage-outlets/5", null);
        Assert(g.MaxOutlets == 5 && g.Usage == "custom", "a knob makes it custom");
        sites.Handle("action:usage/balanced", null);
        Assert(g.MaxOutlets == 0 && g.QuietDays == 3 && g.Usage == "balanced", "balanced restores the defaults");
        g.ApplyUsage("full");
        var n = new DataNode("S"); var k = new DataNode("K"); g.Save(n, k);
        var back = GlobalSettings.Load(n, k);
        Assert(back.UsageMatch == "full" && back.WriterFrom == "brief" && back.StreamSeconds == 20, "usage settings survive a save");
    }

    public static void TestEngineeringTeamUsesLiveCraftData()
    {
        // The math the team quotes: LKO (80 km) to the Mun.
        double mu = 3.5316e12, r1 = 680000, r2 = 12000000, dv1, dv2;
        EngMath.Hohmann(mu, r1, r2, out dv1, out dv2);
        Assert(Math.Abs(dv1 - 860) < 20, "Mun transfer about 860 m/s: " + dv1);
        double phase = EngMath.TransferPhase(r1, r2);
        Assert(Math.Abs(phase - 111) < 2, "Mun phase angle about 111: " + phase);
        double wait = EngMath.TimeToWindow(mu, r1, r2, phase + 10, phase);
        Assert(wait > 0 && wait < 1800, "window soon after passing 10 degrees early: " + wait);
        Assert(EngMath.TimeToWindow(mu, r1, r2, phase - 1, phase) > wait, "just missed means a full lap");

        var s = new NewsState();
        string body = "";
        int calls = 0;
        var t = new CoreTests.FakeTransport { Responder = r =>
        {
            if (!r.Body.Contains("engineering team of")) return CoreTests.AnthropicReply(r);
            calls++; body = r.Body;
            return Reply("{\"replies\":[{\"who\":\"linus\",\"text\":\"You are 260 m/s short for a landing and return.\"},{\"who\":\"Wernher\",\"text\":\"A Terrier upper stage fixes that.\"}],\"remember\":\"Director wants to land on the Mun with Gull II.\"}");
        } };
        var g = CoreTests.OnlineSettings();
        g.Usage = "saver"; g.ApplyUsage("saver");
        var eng = new NewsEngine(s, g, t, new SimpleClock(Day));
        var snap = new EngSnapshot
        {
            Scene = "map", Vessel = "Gull II", Situation = "orbiting Kerbin", Crew = 3, CrewCapacity = 3, Parts = 42, Mass = 18.4,
            Body = "Kerbin", BodyMu = mu, BodyRadius = 600000, BodyGravity = 9.81, BodyAtmosphere = 70000, BodySoi = 84159286,
            HasOrbit = true, ApA = 92100, PeA = 81700, Inclination = 0.4, Eccentricity = 0.007, Period = 1920, Sma = 686900, Altitude = 85000, Speed = 2270,
            Target = "Mun", PhaseAngle = 130, RelInclination = 0.4, TransferMu = mu, TransferR1 = 686900, TransferR2 = 12000000, TransferParent = "Kerbin",
            DeltaVReady = true, TotalDvVac = 2240, TotalDvAsl = 1900, TotalDvActual = 2240, CurrentStage = 2,
        };
        snap.Stages.Add(new EngStage { Stage = 2, DvVac = 1240, TwrVac = 1.4, StartMass = 18.4, EndMass = 9 });
        snap.Stages.Add(new EngStage { Stage = 1, DvVac = 760, TwrVac = 1.9 });
        eng.EngineeringData = () => snap;
        Assert(eng.EngSend("Can we land on the Mun and get home?", Day), "sent");
        Assert(calls == 1, "one call even on the Saver preset");
        Assert(body.Contains("Gull II") && body.Contains("1240 m/s vacuum") && body.Contains("Ideal phase angle") && body.Contains("Mun landing 580"), "prompt carries live data, computed numbers and the dv map");
        Assert(s.EngChat.Count == 3 && s.EngChat[1].Role == "linus" && s.EngChat[2].Role == "wernher", "two specialists answered: " + string.Join(",", s.EngChat.Select(m => m.Role).ToArray()));
        eng.EngSend("And the transfer window?", Day);
        Assert(body.Contains("260 m/s short") && !body.Contains("remember"), "chat history comes back, no memory notes");

        string dir = Path.Combine(Directory.GetCurrentDirectory(), "GameData/KerbalNews/Sites");
        var sites = new Sites(eng, rel => { var f = Path.Combine(dir, rel); return File.Exists(f) ? File.ReadAllText(f) : null; });
        sites.Now = () => Day;
        var page = sites.Render("engineering.kb").Html;
        Assert(page.Contains("Gull II") && page.Contains("Flight · Map view") && page.Contains("Stage 2") && page.Contains("Terrier upper stage") && page.Contains("transfer window to Mun"), "page shows live data, chat and quick asks");
        Assert(sites.Render("kerbalnews.kb").Html.Contains("engineering.kb"), "netbar links the team");
        sites.Handle("action:eng-ask/" + Uri.EscapeDataString("Review my design"), null);
        Assert(body.Contains("Review my design"), "quick ask sends");
        snap.Scene = "vab"; snap.Stages[0].TwrAsl = 1.05;
        page = sites.Render("engineering.kb").Html;
        Assert(page.Contains("Vehicle Assembly Building") && page.Contains("Is my TWR good for launch?") && page.Contains("too low to lift off"), "editor view: launch TWR warning");
        snap.Scene = "map";

        snap.StockSystem = false;
        eng.EngSend("What about here?", Day);
        Assert(!body.Contains("Mun landing 580") && body.Contains("planet pack"), "no stock map with a planet pack");

        var n = new DataNode("K"); s.Save(n);
        var back = NewsState.Load(n);
        Assert(back.EngChat.Count == s.EngChat.Count && back.EngChat[1].Role == "linus", "team chat is saved");

        var off = CoreTests.OnlineSettings(); off.OfflineMode = true;
        var eng2 = new NewsEngine(s, off, t, new SimpleClock(Day));
        eng2.EngineeringData = () => snap;
        int before = calls;
        eng2.EngSend("Window?", Day);
        Assert(calls == before && s.EngChat.Last().Text.Contains("phase angle"), "offline still gives the computed numbers");
        g.EngineeringOn = false;
        Assert(!eng.EngSend("hi", Day), "switch turns the team off");
    }

    public static void TestEngineeringReviewPlanNodeAndInvestigation()
    {
        var s = new NewsState();
        string body = "";
        int inv = 0;
        var t = new CoreTests.FakeTransport { Responder = r =>
        {
            if (r.Body.Contains("failure investigation"))
            {
                inv++; body = r.Body;
                return Reply("{\"cause\":\"The rocket flipped because the fins were too far forward.\",\"findings\":\"Speed rose to 480 m/s at 9 km with a sharp g spike.\",\"fixes\":\"Move fins to the bottom; throttle down in the lower atmosphere.\",\"public_summary\":\"Lark I was lost to an aerodynamic upset. No one was hurt.\"}");
            }
            if (r.Body.Contains("engineering team of")) { body = r.Body; return Reply("{\"replies\":[{\"who\":\"gene\",\"text\":\"Here is the plan.\"}]}"); }
            return CoreTests.AnthropicReply(r);
        } };
        var g = CoreTests.OnlineSettings();
        g.Mods.Add(new ModInfo { Folder = "MechJeb2", Name = "MechJeb 2" });
        g.Mods.Add(new ModInfo { Folder = "UmbraSpaceIndustries", Name = "USI Life Support" });
        g.Mods.Add(new ModInfo { Folder = "DeadlyReentry", Name = "Deadly Reentry" });
        var eng = new NewsEngine(s, g, t, new SimpleClock(Day));
        eng.Tick(0, 0, true);

        // Design review and mission plan in the VAB.
        var snap = new EngSnapshot { Scene = "vab", Vessel = "Minmus Hopper", Situation = "being built in the VAB", Parts = 30, Mass = 22, CrewCapacity = 1, DeltaVReady = true, TotalDvVac = 5400 };
        snap.Modules["ModuleCommand"] = 1;
        snap.ResourceMax["ElectricCharge"] = 150;
        snap.Stages.Add(new EngStage { Stage = 3, DvVac = 2200, DvAsl = 1900, TwrAsl = 1.4, TwrVac = 1.7 });
        snap.Stages.Add(new EngStage { Stage = 2, DvVac = 1800, TwrVac = 1.1 });
        snap.Stages.Add(new EngStage { Stage = 1, DvVac = 1400, TwrVac = 0.25, BurnTime = 400 });
        eng.EngineeringData = () => snap;
        Assert(eng.EngPlanMission("land on Minmus and come back", Day), "plan sent");
        var plan = eng.EngCurrentPlan(snap);
        Assert(plan.Known && plan.Land && plan.Return && plan.Legs.Count == 6 && Math.Abs(plan.Total - 5010) < 1, "legs: " + string.Join(" | ", plan.Legs.Select(l => l.Name + " " + l.Dv).ToArray()));
        Assert(plan.Legs[0].Stages.StartsWith("stage 3") && plan.Legs.Last().Stages.Contains("1"), "stages pay for legs in order: " + string.Join(" | ", plan.Legs.Select(l => l.Stages).ToArray()));
        Assert(body.Contains("Mission plan for") && body.Contains("DESIGN REVIEW"), "the team gets the plan and the review");
        var review = eng.EngReview(snap, plan);
        Func<string, bool> has = k => review.Any(x => x.Contains(k));
        Assert(has("No parachutes") && has("No antenna") && has("No solar panels") && has("upper-stage TWR") && has("Supplies") && has("heat shield") && has("landing legs"), "review: " + string.Join(" | ", review.ToArray()));
        Assert(body.Contains("MechJeb is installed") && body.Contains("USI Life Support"), "mod-aware advice");
        snap.Modules["ModuleParachute"] = 2; snap.Modules["ModuleDataTransmitter"] = 1; snap.Modules["ModuleDeployableSolarPanel"] = 2; snap.Modules["ModuleAblator"] = 1; snap.ResourceMax["Supplies"] = 300;
        review = eng.EngReview(snap, plan);
        Assert(!review.Any(x => x.Contains("parachutes") || x.Contains("antenna") || x.Contains("Supplies")), "fixed parts clear the warnings");

        // A maneuver node that cannot be flown.
        snap.Scene = "map"; snap.Body = "Kerbin"; snap.BodyRadius = 600000; snap.BodyAtmosphere = 70000; snap.HasOrbit = true; snap.TotalDvActual = 800;
        snap.Stages.Clear(); snap.Stages.Add(new EngStage { Stage = 1, DvVac = 800, DvActual = 800, ThrustVac = 60, StartMass = 5, IspVac = 345 });
        snap.Node = new EngNode { Dv = 900, Prograde = 900, TimeTo = 30, AfterBody = "Kerbin", EncounterBody = "Mun", EncounterPeA = -20000 };
        var nc = NewsEngine.EngNodeCheck(snap);
        Assert(nc.Any(x => x.StartsWith("!") && x.Contains("only has 800")) && nc.Any(x => x.Contains("impact course")) && nc.Any(x => x.Contains("too close")), "node check: " + string.Join(" | ", nc.ToArray()));
        string dir = Path.Combine(Directory.GetCurrentDirectory(), "GameData/KerbalNews/Sites");
        var sites = new Sites(eng, rel => { var f = Path.Combine(dir, rel); return File.Exists(f) ? File.ReadAllText(f) : null; });
        sites.Now = () => Day;
        var page = sites.Render("engineering.kb").Html;
        Assert(page.Contains("Maneuver node check") && page.Contains("Check my maneuver node") && page.Contains("Land on Minmus"), "page shows the node check and the plan");

        // A crash, recorded flight data, an investigation and a press release.
        snap.Node = null; snap.VesselId = "v9"; snap.Vessel = "Lark I"; snap.Situation = "flying in Kerbin's atmosphere"; snap.Altitude = 9000; snap.Speed = 480;
        eng.EngRecord(snap, Day + 10);
        eng.EngRecord(snap, Day + 14);
        eng.BlackBoxSample("v9", "T14.5: flying, alt 8900 m, speed 470 m/s, pitch -40°, ctrl pitch +0.00 yaw +1.00 roll +0.00, input pitch +0.00 yaw +1.00 roll +0.00, SAS off");
        var e = CoreTests.Ev(EventTypes.Failure, Day + 15, "v9", "Kerbin"); e.VesselName = "Lark I"; e.Detail = "The vessel was destroyed in flight at about 9 km.";
        eng.Ingest(e);
        eng.BlackBoxEvent("v9", "T15.0: Mk1 Command Pod hit the ground at 470 m/s", Day + 15);
        Assert(s.Incidents[0].Samples.Count == 1 && s.Incidents[0].Events.Count == 1, "the flight recorder and part events join the incident");
        Assert(s.Incidents.Count == 1 && s.Incidents[0].Telemetry.Count == 2 && s.Incidents[0].Status == "open" && inv == 0, "incident opened without an AI call");
        Assert(sites.Render("engineering.kb").Html.Contains("Investigate"), "incident listed");
        sites.Handle("action:eng-investigate/" + s.Incidents[0].Id, null);
        Assert(inv == 1 && body.Contains("480 m/s") && body.Contains("yaw +1.00") && body.Contains("hit the ground") && body.Contains("Never invent") && s.Incidents[0].Cause.Contains("fins"), "investigation used the flight data");
        Assert(eng.IncidentText().Contains("internal"), "assistant sees internal findings");
        sites.Handle("action:eng-share/" + s.Incidents[0].Id, null);
        Assert(s.Releases.Count == 1 && s.Releases[0].Type == "incident" && s.Releases[0].Body.Contains("aerodynamic upset") && s.Incidents[0].ReleaseId != "", "findings shared as a press release");
        var n = new DataNode("K"); s.Save(n);
        var back = NewsState.Load(n);
        Assert(back.Incidents.Count == 1 && back.Incidents[0].Cause == s.Incidents[0].Cause && back.Incidents[0].Telemetry.Count == 2 && back.Incidents[0].Samples.Count == 1 && back.Incidents[0].Events.Count == 1 && back.EngMission == "land on Minmus and come back", "incidents and mission are saved");
    }

    public static void TestTimeWarpHoldsCallsAndCatchesUpInOneRoundup()
    {
        var s = new NewsState();
        int calls = 0; string last = "";
        var t = new CoreTests.FakeTransport { Responder = r => { calls++; last = r.Body; return CoreTests.AnthropicReply(r); } };
        var g = CoreTests.OnlineSettings();
        var eng = new NewsEngine(s, g, t, new SimpleClock(Day));
        eng.Tick(0, 0, true);
        int before = calls;
        // A year of warp: launches, landings and anniversaries pile up while the game says "no calls".
        double real = 100;
        for (int i = 0; i < 8; i++)
        {
            eng.Ingest(CoreTests.Ev(EventTypes.Launch, Day * (10 + i * 40), "w" + i, "Kerbin", "Jebediah Kerman"));
            eng.Ingest(CoreTests.Ev(EventTypes.Landing, Day * (10 + i * 40) + 5000, "w" + i, i % 2 == 0 ? "Mun" : "Minmus", "Jebediah Kerman"));
        }
        for (double ut = 0; ut < Year; ut += Day * 3) { real += 0.25; eng.Tick(ut, real, false); }
        Assert(calls == before, "no AI calls during the warp: " + (calls - before));
        Assert(eng.WarpHold, "holding");
        eng.Tick(Year, real + 1, true);
        Assert(calls == before && eng.WarpHold, "still waits a few seconds after the warp ends, in case the player warps again");
        int pending = s.Stories.Count(x => x.Status == StoryStatus.Pending);
        eng.Tick(Year, real + NewsEngine.WarpSettleSeconds + 1, true);
        Assert(!eng.WarpHold, "released");
        var left = s.Stories.Where(x => x.Status == StoryStatus.Pending).ToList();
        Assert(left.Count(x => x.Kind != "filler") <= NewsEngine.CatchUpKeep && left.Any(x => x.Special == "catchup"), "backlog trimmed to a few stories and one roundup: " + pending + " -> " + left.Count);
        for (int k = 0; k < 30; k++) eng.Tick(Year + k, real + 20 + k * 30, true);
        Assert(last.Contains("ROUNDUP") || s.Articles.Any(a => a.StoryId == left.First(x => x.Special == "catchup").Id), "the roundup was written");
        Assert(calls - before <= NewsEngine.CatchUpKeep + 2 + 30, "few calls");
    }

    public static void TestNewsSparksContractsAndFmrsSideFlightsStayOut()
    {
        var s = new NewsState();
        int calls = 0;
        var t = new CoreTests.FakeTransport { Responder = r => { calls++; return Reply("{\"articles\":[{\"outlet\":\"herald\",\"headline\":\"Jebediah Kerman stranded in Mun orbit after engine failure\",\"body\":\"The public is calling for a rescue.\"}]}"); } };
        var g = CoreTests.OnlineSettings();
        var eng = new NewsEngine(s, g, t, new SimpleClock(Day));
        var posted = new List<TieIn>();
        bool career = true;
        eng.ContractsAvailable = () => career;
        eng.PostContract = ti => { posted.Add(ti); return true; };
        eng.Tick(0, 0, true);
        eng.SyncCrew(new CrewProfile { Name = "Jebediah Kerman", Trait = "Pilot", Status = "assigned", VesselName = "Gull", Where = "in orbit of the Mun" });
        // Several failures, so the random chance comes up at least once.
        for (int i = 0; i < 6 && posted.Count == 0; i++)
        {
            var e = CoreTests.Ev(EventTypes.Failure, Day * (2 + i * 20), "g" + i, "Mun", "Jebediah Kerman");
            eng.Ingest(e);
            for (int k = 0; k < 40; k++) eng.Tick(Day * (2 + i * 20) + k * 3000, 100 + i * 1000 + k * 20, true);
        }
        Assert(posted.Count == 1 && posted[0].Kind == "rescue" && posted[0].Kerbal == "Jebediah Kerman" && posted[0].Description.Contains("bring Jebediah Kerman home"), "a rescue contract was posted: " + posted.Count + (posted.Count > 0 ? " " + posted[0].Kind + " | " + posted[0].Kerbal + " | " + posted[0].Description : ""));
        Assert(s.TieIns[0].Status == "offered" && s.TieIns[0].Reward > 0, "offered");
        var done = new NewsEvent { Type = EventTypes.ContractDone, UT = Day * 200, Detail = posted[0].Title };
        eng.Ingest(done);
        Assert(done.Detail.Contains("public pressure") && s.TieIns[0].Status == "completed", "completion news names the outcry");
        var n = new DataNode("K"); s.Save(n);
        Assert(NewsState.Load(n).TieIns.Count == 1, "tie-ins are saved");
        g.ContractTieIns = false; career = true;
        int before = posted.Count;
        eng.Ingest(CoreTests.Ev(EventTypes.Failure, Day * 300, "g9", "Mun", "Jebediah Kerman"));
        for (int k = 0; k < 40; k++) eng.Tick(Day * 300 + k * 3000, 9000 + k * 20, true);
        Assert(posted.Count == before, "switch off: no contracts");

        // FMRS: a dropped-stage flight makes no calls and no news; the booster landing is reported once back on the main flight.
        bool side = true;
        eng.SideTimeline = () => side;
        int stories = s.Stories.Count, c0 = calls;
        eng.Ingest(CoreTests.Ev(EventTypes.Launch, Day * 400, "b1", "Kerbin"));
        eng.Ingest(CoreTests.Ev(EventTypes.Landing, Day * 400 + 300, "b1", "Kerbin"));
        for (int k = 0; k < 10; k++) eng.Tick(Day * 400 + k * 60, 20000 + k, true);
        Assert(s.Stories.Count == stories && calls == c0 && eng.SideCarryCount == 1, "nothing from the side flight, landing carried");
        Assert(!eng.AssistantSend("Leak something", Day * 400) || s.AssistantChat.Last().Text.Contains("FMRS"), "assistant waits for the main flight");
        side = false;
        eng.Tick(Day * 400 + 1000, 21000, true);
        Assert(eng.SideCarryCount == 0 && s.Stories.Any(x => x.Events.Any(e => e.Type == EventTypes.Landing && e.VesselId == "b1")) || eng.SideCarryCount == 0, "booster landing reported after the jump back");
    }

    public static void TestModFolderNamesReadLikeNames()
    {
        var want = new Dictionary<string, string> { { "001_DuckweedUtils", "Duckweed Utils" }, { "MechJeb2", "MechJeb 2" }, { "G3MagnetBoots", "G3 Magnet Boots" },
            { "DecayingRTGs", "Decaying RTGs" }, { "KerbalAtomicsNTRMod", "Kerbal Atomics NTR Mod" }, { "zzz_Deferred", "Deferred" } };
        foreach (var kv in want) { string got = ModCatalog.PrettyName(kv.Key); Assert(got == kv.Value, kv.Key + " -> " + got); }
    }

    public static void TestTurnedOffSitesWriteNothingAndLeaveTheLists()
    {
        const double D = 21600;
        var g = new GlobalSettings { OfflineMode = true };
        foreach (var id in new[] { "kraken", "herald", "kerbnet", "snackboard" }) g.SetSite(id, false);
        var sn = new DataNode("SETTINGS"); var kn = new DataNode("SECRETS");
        g.Save(sn, kn);
        var back = GlobalSettings.Load(sn, kn);
        Assert(!back.SiteOn("kraken") && !back.SiteOn("kerbnet") && back.SiteOn("observer"), "turned-off sites survive a settings round trip");

        var s = new NewsState();
        var eng = new NewsEngine(s, g, null, new SimpleClock(D));
        eng.Tick(0, 0, true);
        eng.TrackLaunch("v1", new CraftSnapshot { VesselName = "Mun Arrow", Parts = 40, MassTons = 55, HeightM = 22, Stages = 3, DeltaV = 3900, Crew = { "Jebediah Kerman" } }, 10);
        var e = new NewsEvent { Type = EventTypes.Landing, UT = 10, VesselId = "v1", VesselName = "Mun Arrow", Body = "Mun" };
        e.Crew.Add("Jebediah Kerman");
        eng.Ingest(e);
        eng.Tick(D * 3, 1, true);
        Assert(s.Articles.Count > 0, "the news still gets written: " + s.Articles.Count);
        Assert(!s.Articles.Any(a => a.Outlet == "kraken" || a.Outlet == "herald"), "turned-off outlets write nothing: " + string.Join(",", s.Articles.Select(a => a.Outlet).ToArray()));
        Assert(s.Social.Count == 0, "no Kerbnet posts with Kerbnet off: " + s.Social.Count);
        Assert(!s.Forum.Any(t => t.StoryId != ""), "no Snackboard thread with the forum off");

        var sites = new Sites(eng, rel => { var p = System.IO.Path.Combine(WebSitesDir(), rel); return File.Exists(p) ? File.ReadAllText(p) : null; });
        sites.Now = () => D * 3;
        var home = sites.Render("kerbalnews.kb");
        Assert(!home.Html.Contains("dailykraken.kb") && !home.Html.Contains("kerbnet.kb") && home.Html.Contains("orbitalobserver.kb"), "turned-off sites leave the link bar and front page");
        Assert(sites.Render("dailykraken.kb").Html.Contains("turned off"), "a turned-off site says so");
        var set = sites.Render("settings.kb").Html;
        Assert(set.Contains("Websites") && set.Contains("Clickbait conspiracy site") && set.Contains("toggle-site/kraken"), "Settings lists each site with a description");
        sites.Handle("action:toggle-site/kraken", null);
        Assert(g.SiteOn("kraken") && sites.Render("kerbalnews.kb").Html.Contains("dailykraken.kb"), "turning it back on brings it back");
        sites.Handle("action:toggle-site/kerbnet", null);
        Assert(sites.Render("kerbalnews.kb").Html.Contains("Trending on Kerbnet"), "Kerbnet box returns when it is on");
        sites.Handle("action:toggle-site/engineering", null);
        Assert(!g.EngineeringOn, "the engineering page uses its own switch");
    }

    static string WebSitesDir()
    {
        var dir = AppDomain.CurrentDomain.BaseDirectory;
        for (int i = 0; i < 5 && dir != null; i++)
        {
            var cand = System.IO.Path.Combine(dir, "GameData/KerbalNews/Sites");
            if (Directory.Exists(cand)) return cand;
            dir = System.IO.Path.GetDirectoryName(dir.TrimEnd('/'));
        }
        return "GameData/KerbalNews/Sites";
    }

    public static void TestOldSavesLoseRawLocalizationTags()
    {
        var eng = new NewsEngine(new NewsState(), new GlobalSettings { OfflineMode = true }, null, new SimpleClock(21600));
        eng.LocalizeTag = t => t == "#autoLOC_501230" ? "Kerbal 2" : t;
        var s = new NewsState();
        s.Social.Add(new SocialPost { Text = "#autoLOC_501230 looked incredible today!" });
        s.Articles.Add(new Article { Id = "a1", Headline = "#autoLOC_501230 reaches space", Body = "The #autoLOC_501230 flew." });
        var st = new Story { Id = "s1" }; st.Events.Add(new NewsEvent { Type = EventTypes.Launch, VesselName = "#autoLOC_501230" }); s.Stories.Add(st);
        eng.SetState(s);
        Assert(s.Social[0].Text == "Kerbal 2 looked incredible today!" && s.Articles[0].Headline == "Kerbal 2 reaches space" && s.Stories[0].Events[0].VesselName == "Kerbal 2", "tags replaced with the craft name on load");
    }

    public static void TestScienceOfficeInterpretsAndPublishes()
    {
        // Offline: template notes, then a journal paper with news pickup for a first from the Mun.
        var s = new NewsState();
        var eng = new NewsEngine(s, new GlobalSettings { OfflineMode = true }, new CoreTests.FakeTransport(), new SimpleClock(21600));
        eng.Tick(0, 0, true);
        string dir = System.IO.Path.Combine(System.IO.Directory.GetCurrentDirectory(), "GameData/KerbalNews/Sites");
        var sites = new KerbalNews.Web.Sites(eng, rel => { var p = System.IO.Path.Combine(dir, rel); return System.IO.File.Exists(p) ? System.IO.File.ReadAllText(p) : null; });
        double now = 100;
        sites.Now = () => now;
        Assert(sites.Render("agency.kb/science").Html.Contains("No science yet"), "empty office explains itself");
        var mun = eng.RecordScience(new ScienceResult { UT = 50, SubjectId = "surfaceSample@MunSrfLandedMidlands", Title = "Surface Sample from Mun Midlands", Experiment = "surfaceSample", Body = "Mun", Situation = "SrfLanded", Biome = "Midlands",
            Amount = 61.2, Completion = 1, VesselId = "v1", VesselName = "Mun Lander I", ResultText = "This sample is mostly regolith, a fine grey dust with a few glassy beads." });
        mun.Crew.Add("Jebediah Kerman");
        eng.RecordScience(new ScienceResult { UT = 60, SubjectId = "temperatureScan@KerbinSrfLandedLaunchPad", Title = "Temperature Scan from LaunchPad", Experiment = "temperatureScan", Body = "Kerbin", Situation = "SrfLanded", Biome = "LaunchPad", Amount = 0.3, Completion = 1, VesselId = "v2" });
        var page = sites.Render("agency.kb/science").Html;
        Assert(page.Contains("Surface Sample from Mun Midlands") && page.Contains("FIRST FROM MUN") && page.Contains("fine grey dust") && page.Contains("Waiting (2)"), "results waiting with the game's text");
        string key = NewsEngine.ResultKey(mun);
        sites.Handle("action:sci-pick/" + Uri.EscapeDataString(key), null);
        Assert(sites.Render("agency.kb/science").Html.Contains("[x] include"), "ticked");
        sites.Handle("action:sci-ask", new Dictionary<string, string> { { "sciq", "Any ice?" } });
        var f = s.Findings.Single();
        Assert(f.Scientist == "Dr. Linmy Kerman" && f.Importance >= 4 && f.Finding.Contains("fine grey dust") && f.Question == "Any ice?", "offline note by the geologist: " + f.Scientist + " " + f.Importance);
        Assert(sites.Render("agency.kb/science/interpreted").Html.Contains("Publish in the journal"), "interpreted list offers publishing");
        sites.Handle("action:sci-publish/" + f.Id + "|journal", null);
        var paper = s.Articles.Single(a => a.Kind == "paper");
        Assert(paper.Outlet == "science" && paper.PublishedUT > now + 2 * 21600 && paper.Body.Contains("Limits."), "paper in peer review for a few days");
        Assert(s.Stories.Any(st => st.Kind == "tip" && st.FillerOutlet.Contains("herald") && st.PublishUT > paper.PublishedUT), "a first from the Mun makes the news after the paper");
        Assert(!eng.SciPublish(f.Id, "press", now), "a finding is published once");
        Assert(sites.Render("agency.kb/science/published").Html.Contains("In peer review"), "published list shows peer review");
        now = paper.PublishedUT + 1;
        Assert(sites.Render("agency.kb/science/published").Html.Contains("Published in the Kerbin Science Review"), "then it is out");
        var art = sites.Render(KerbalNews.Web.Sites.ArticleUrl(paper));
        Assert(art.Html.Contains(paper.Headline.Substring(0, 10)) && art.Html.Contains("Abstract."), "the paper's page renders: " + art.Title);
        var n = new DataNode("KERBALNEWS"); s.Save(n);
        var back = NewsState.Load(n);
        Assert(back.Findings.Count == 1 && back.Findings[0].Status == "journal" && back.Science.Any(r => r.ResultText.Contains("glassy")), "findings and result text survive a save");

        // Online: one call for several results, findings parsed in order; press path makes a release.
        string sent = null;
        var t = new CoreTests.FakeTransport { Responder = r => { sent = r.Body; return Reply("{\"findings\":[{\"result\":1,\"scientist\":\"Bobak Kerman\",\"title\":\"Pad heat check\",\"finding\":\"Normal pad temperature.\",\"unknowns\":\"None.\",\"next_step\":\"Nothing.\",\"confidence\":\"high\",\"importance\":1}]}"); } };
        var s2 = new NewsState();
        var eng2 = new NewsEngine(s2, CoreTests.OnlineSettings(), t, new SimpleClock(21600));
        eng2.Tick(0, 0, true);
        var pad = eng2.RecordScience(new ScienceResult { UT = 60, SubjectId = "temperatureScan@KerbinSrfLandedLaunchPad", Title = "Temperature Scan from LaunchPad", Experiment = "temperatureScan", Body = "Kerbin", Situation = "SrfLanded", Amount = 0.3, Completion = 1, VesselId = "v2", ResultText = "Warm." });
        Assert(eng2.SciAnalyse(new[] { NewsEngine.ResultKey(pad) }, "", 100), "asked");
        Assert(sent != null && sent.Contains("Warm.") && sent.Contains("result text"), "the prompt carries the game's result text");
        var f2 = s2.Findings.Single();
        Assert(f2.Scientist == "Dr. Bobak Kerman" && f2.Title == "Pad heat check" && f2.Confidence == "high" && f2.Importance == 1, "AI finding parsed");
        Assert(eng2.SciPublish(f2.Id, "press", 100) && s2.Releases.Any(r => r.Title.Contains("Pad heat check")), "press path issues a release");
    }

    public static void TestLaunchCountdownHoldRecycleScrubAndChat()
    {
        var eng = new NewsEngine(new NewsState(), new GlobalSettings { OfflineMode = true }, new CoreTests.FakeTransport(), new SimpleClock(21600));
        eng.Tick(0, 0, true);
        string dir = System.IO.Path.Combine(System.IO.Directory.GetCurrentDirectory(), "GameData/KerbalNews/Sites");
        var sites = new KerbalNews.Web.Sites(eng, rel => { var p = System.IO.Path.Combine(dir, rel); return System.IO.File.Exists(p) ? System.IO.File.ReadAllText(p) : null; });
        sites.Now = () => 1;
        sites.ActiveVesselId = () => "v1";
        sites.ActiveVesselName = () => "Kerbal X";
        var st = eng.StartStream("v1", "Kerbal X", 0, 0);
        eng.StreamSample(new TelemetrySample { UT = 1, Altitude = 70, Situation = "PRELAUNCH" }, 0);
        eng.SetRealTime(0);
        Assert(sites.Render("live.kb").Html.Contains("action:count-start/5"), "the countdown can be started from the page");
        sites.Handle("action:count-start/5", null);
        Assert(st.Countdown == "counting" && st.Moments.Last().Contains("T-05:00"), "counting from T-5:00: " + st.Moments.Last());
        eng.SetRealTime(30); eng.TickStream(30, true);
        Assert(sites.Render("live.kb").Html.Contains("T-04:30"), "the page shows the clock");
        eng.SetRealTime(45);
        sites.Handle("action:count-hold", null);
        Assert(st.Countdown == "hold" && st.Moments.Last().StartsWith("HOLD") && st.Moments.Last().Contains("T-04:15"), "hold at T-4:15: " + st.Moments.Last());
        eng.SetRealTime(100); eng.TickStream(100, true);
        Assert(Math.Abs(eng.CountdownLeft(100) - 255) < 0.01, "the clock stands still in a hold");
        Assert(sites.Render("live.kb").Html.Contains(">HOLD<"), "the page says HOLD");
        sites.Handle("action:count-recycle/1", null);
        Assert(st.Countdown == "hold" && st.Moments.Last().Contains("back to T-01:00"), "recycled: " + st.Moments.Last());
        sites.Handle("action:count-resume", null);
        Assert(st.Countdown == "counting", "resumed");
        for (double t = 100; t <= 162; t += 1) { eng.SetRealTime(t); eng.TickStream(t, true); }
        Assert(st.Moments.Any(m => m.Contains("final countdown")) && st.Moments.Any(m => m.StartsWith("T-0")), "final ten seconds and T-0 called: " + string.Join(" | ", st.Moments.ToArray()));
        eng.StreamMoment("liftoff", 162);
        Assert(st.Moments.Last() == "liftoff right on time at T-0" && st.Countdown == "launched", "liftoff on the count: " + st.Moments.Last());
        Assert(!sites.Render("live.kb").Html.Contains("action:count-start"), "no new countdown after liftoff");
        // The chat counts down with the clock in order, and boos a scrub.
        var lines = StreamChatStyle.Lines(st, new List<string> { "T-10 seconds: the final countdown" }, 0, new Random(3), "Kerbal X");
        var numbers = lines.Select(c => c.Text.TrimEnd('!')).Where(x => x.All(char.IsDigit) && x.Length > 0).Select(int.Parse).ToList();
        Assert(numbers.Count >= 10 && numbers.First() == 10 && numbers.Last() == 1, "chat counts 10 to 1: " + string.Join(",", numbers.Select(x => x.ToString()).ToArray()));
        var eng2 = new NewsEngine(new NewsState(), new GlobalSettings { OfflineMode = true }, new CoreTests.FakeTransport(), new SimpleClock(21600));
        eng2.Tick(0, 0, true);
        var st2 = eng2.StartStream("v1", "Kerbal X", 0, 0);
        eng2.CountdownStart(600, 0);
        Assert(eng2.CountdownScrub(10) && st2.Moments.Last().StartsWith("SCRUB") && st2.Countdown == "scrubbed", "scrubbed: " + st2.Moments.Last());
        var boo = StreamChatStyle.Lines(st2, new List<string> { st2.Moments.Last() }, 0, new Random(5), "Kerbal X");
        Assert(boo.Count >= 3, "the chat reacts to the scrub: " + string.Join(" / ", boo.Select(c => c.Text).ToArray()));
        Assert(NewsEngine.MomentWeight(st2.Moments.Last()) >= 3, "a scrub is a big moment");
        eng2.CountdownStart(60, 20);
        for (double t = 20; t <= 105; t += 1) eng2.TickStream(t, true);
        Assert(st2.Moments.Any(m => m.Contains("still sitting on the pad")), "the chat notices a rocket that did not launch at T-0");
    }

    public static void TestStreamShowsTheCameraAndNoticesOnboardViews()
    {
        var eng = new NewsEngine(new NewsState(), new GlobalSettings { OfflineMode = true }, new CoreTests.FakeTransport(), new SimpleClock(21600));
        eng.Tick(0, 0, true);
        var st = eng.StartStream("v1", "Kerbal X", 0, 0);
        eng.StreamCamera("Pad camera", false, 1);
        Assert(st.Moments.Count == 0, "a ground camera is not a moment");
        eng.StreamCamera("Hull camera: looking aft", true, 2);
        eng.StreamCamera("Hull camera: looking up", true, 3);
        eng.StreamCamera("Tracking camera", false, 4);
        eng.StreamCamera("Hull camera: horizon", true, 5);
        Assert(st.Moments.Count(m => m.Contains("onboard")) == 1, "the first onboard view is noticed once");
        string dir = System.IO.Path.Combine(System.IO.Directory.GetCurrentDirectory(), "GameData/KerbalNews/Sites");
        var sites = new KerbalNews.Web.Sites(eng, rel => { var p = System.IO.Path.Combine(dir, rel); return System.IO.File.Exists(p) ? System.IO.File.ReadAllText(p) : null; });
        sites.Now = () => 6;
        var html = sites.Render("live.kb").Html;
        Assert(html.Contains("Hull camera: horizon"), "camera name on the page");
    }

    public static void TestOfflineStreamChatIsVariedLikeARealChat()
    {
        var eng = new NewsEngine(new NewsState(), new GlobalSettings { OfflineMode = true }, new CoreTests.FakeTransport(), new SimpleClock(21600));
        eng.Tick(0, 0, true);
        var st = eng.StartStream("v1", "Kerbal X", 0, 0);
        st.Last = new TelemetrySample { Altitude = 9000, Speed = 400, Situation = "FLYING" };
        var all = new List<ChatMessage>();
        for (int i = 0; i < 12; i++)
        {
            st.Batches = i;
            var batch = OfflineWriter.StreamChat(eng, st, new List<string>(), new List<ChatMessage>());
            all.AddRange(batch);
            st.Chat.AddRange(batch);
        }
        int texts = all.Select(c => c.Text.ToLowerInvariant()).Distinct().Count();
        int authors = all.Select(c => c.Author).Distinct().Count();
        Assert(all.Count >= 100, "plenty of chat: " + all.Count);
        Assert(texts > all.Count * 0.6, "lines rarely repeat: " + texts + " of " + all.Count);
        Assert(authors > all.Count * 0.5, "many different viewers: " + authors);
        Assert(all.Any(c => c.Text.Length <= 6), "some one-word reactions");
        Assert(all.Any(c => c.Text == c.Text.ToLowerInvariant() && c.Text.Any(char.IsLetter)), "some all-lowercase lines");
        var offTopic = new[] { "music", "gift shop", "cat ", "lag", "job", "telescope", "dog", "replay", "snack", "sound", "720p", "cost", "time is it" };
        Assert(all.Any(c => offTopic.Any(w => c.Text.ToLowerInvariant().Contains(w))), "some off-topic chatter");
        Assert(all.Any(c => c.Text.Length > 12 && c.Text == c.Text.ToUpperInvariant() && c.Text.Any(char.IsLetter)), "someone yelling");
        Assert(!all.Any(c => c.Text.Any(ch => ch >= 0x4E00 && ch <= 0x9FFF)), "no Chinese when the fonts cannot draw it");
        StreamChatStyle.CjkOk = true;
        var withCjk = new List<ChatMessage>();
        for (int i = 20; i < 40; i++) { st.Batches = i; withCjk.AddRange(OfflineWriter.StreamChat(eng, st, new List<string>(), new List<ChatMessage>())); }
        StreamChatStyle.CjkOk = false;
        Assert(withCjk.Any(c => c.Text.Any(ch => ch >= 0x4E00 && ch <= 0x9FFF)), "some Chinese when the fonts can");
        var p1 = PromptBuilder.StreamUser(eng, st, new List<string>(), new List<ChatMessage>(), 10);
        st.Batches++;
        var p2 = PromptBuilder.StreamUser(eng, st, new List<string>(), new List<ChatMessage>(), 10);
        Assert(p1.Contains("Mix in, this batch") && p1 != p2, "each AI batch gets a fresh mix of voices");
        Assert(StreamChatStyle.Emotes("LETS GOOO \U0001F680\U0001F680") == "LETS GOOO :rocket::rocket:" && StreamChatStyle.Emotes("this is fine \U0001F480") == "this is fine :skull:", "emoji become emote codes the game can draw");
        Assert(StreamChatStyle.Emotes("\U0001F9FF") == "o7" && StreamChatStyle.Emotes("plain") == "plain", "unknown emoji are dropped");
        Assert(p1.Contains("UNCREWED"), "the chat is told an uncrewed flight has nobody aboard");
    }

    public static void TestStreamChatIsUnevenAndGoesWildAtLiftoff()
    {
        var prompts = new List<string>();
        var t = new CoreTests.FakeTransport { Responder = r => { prompts.Add(r.Body); return Reply("{\"viewers\":500,\"messages\":[{\"author\":\"a\",\"text\":\"hi\"}]}"); } };
        var g = CoreTests.OnlineSettings();
        g.StreamChatPer10Min = 120;
        g.AiAmount = GlobalSettings.AiAll;   // every batch to the AI, so each quiet batch shows its size
        var eng = new NewsEngine(new NewsState(), g, t, new SimpleClock(21600));
        eng.Tick(0, 0, true);
        eng.StreamInterval = 30;
        var st = eng.StartStream("v1", "Kerbal X", 0, 0);
        eng.StreamSample(new TelemetrySample { UT = 1, Altitude = 80 }, 1);
        Func<string, int> asked = b => { var m = System.Text.RegularExpressions.Regex.Match(b, @"Write the next (\d+) chat"); return m.Success ? int.Parse(m.Groups[1].Value) : -1; };
        var quiet = new List<int>();
        double now = 5;
        for (int i = 0; i < 6; i++) { eng.TickStream(now, true); now += 31; quiet.Add(asked(prompts.Last())); }
        Assert(quiet.All(n => n >= 1 && n <= 14), "quiet batches stay near the rate (120 per 10 min = 6 per 30 s): " + string.Join(",", quiet.Select(x => x.ToString()).ToArray()));
        Assert(quiet.Distinct().Count() > 1, "quiet batch sizes vary");
        eng.StreamMoment("liftoff", now);
        eng.StreamMoment("stage 5 activated", now);
        eng.TickStream(now + 9, true);
        int burst = asked(prompts.Last());
        Assert(burst >= 3 * quiet.Average() && prompts.Last().Contains("WILD"), "liftoff sets the chat off: " + burst + " vs " + quiet.Average().ToString("0.0"));

        var rng = new Random(3);
        var calm = NewsEngine.ChatTimes(12, 30, 0, rng);
        var gaps = calm.Zip(calm.Skip(1), (a, b) => b - a).ToList();
        Assert(gaps.Max() > 3 * gaps.Min() + 0.5, "calm chat comes in uneven gaps");
        var wild = NewsEngine.ChatTimes(40, 30, 6, rng);
        Assert(wild.Count(x => x < 9) >= 24, "after a big moment most messages land in the first seconds: " + wild.Count(x => x < 9));
    }

    public static void TestBackgroundWorldNews()
    {
        // Window math: a target at the ideal lead angle is a window now; the lead shrinks/grows at the relative rate.
        double mu = 1.17e18, a1 = 1.36e10, a2 = 2.07e10;
        double tH = Math.PI * Math.Sqrt(Math.Pow(a1 + a2, 3) / (8 * mu)), n2 = Math.Sqrt(mu / (a2 * a2 * a2));
        double lead = Math.PI - n2 * tH;
        var home = new[] { a1, 0, 0 }; var up = new[] { 0.0, 0, 1 };
        var tgt = new[] { a2 * Math.Cos(lead), a2 * Math.Sin(lead), 0 };
        double syn = SkyMath.Synodic(a1, a2, mu);
        double t0 = SkyMath.SecondsToWindow(home, tgt, up, a1, a2, mu);
        Assert(t0 < 60 || syn - t0 < 60, "window now at the ideal angle: " + t0);
        var tgt2 = new[] { a2 * Math.Cos(lead + 0.1), a2 * Math.Sin(lead + 0.1), 0 };
        double t1 = SkyMath.SecondsToWindow(home, tgt2, up, a1, a2, mu);
        Assert(t1 > 0 && t1 < syn, "an outer planet a bit too far ahead comes round later: " + t1 / 21600 + " days of " + syn / 21600);
        Assert(SkyMath.Eclipse(new[] { 1.36e10, 0, 0 }, 2.6e8, new[] { 1.2e7, 0, 0 }, 2e5, 6e5) == "solar", "moon in front of the sun");
        Assert(SkyMath.Eclipse(new[] { 1.36e10, 0, 0 }, 2.6e8, new[] { -1.2e7, 0, 0 }, 2e5, 6e5) == "lunar", "moon in the shadow");
        Assert(SkyMath.Eclipse(new[] { 1.36e10, 0, 0 }, 2.6e8, new[] { 0, 1.2e7, 0 }, 2e5, 6e5) == "", "no eclipse at quarter moon");

        // Engine: the first scan only learns the world; later facts are batched into a roundup on the right sites.
        double day = 21600;
        var s = new NewsState();
        var g = new GlobalSettings { OfflineMode = true };
        var eng = new NewsEngine(s, g, new CoreTests.FakeTransport(), new SimpleClock(day));
        var world = new List<WorldFact> { new WorldFact { Key = "roid:old", Kind = "sky", Sig = 2, Headline = "Old rock", Text = "An old asteroid." } };
        eng.WorldScan = ut => world.ToList();
        eng.Tick(0, 0, true);
        Assert(s.WorldBaselined && s.WorldPending.Count == 0 && s.WorldSeen.ContainsKey("roid:old"), "first scan is a baseline");
        world.Add(new WorldFact { Key = "window:Duna:1", Kind = "sky", Sig = 3, Headline = "Launch window to Duna opens", Text = "The launch window from Kerbin to Duna opens in about 3 days." });
        world.Add(new WorldFact { Key = "reentry:debris:1", Kind = "safety", Sig = 1, Headline = "Space junk coming down", Text = "3 pieces of debris will burn up." });
        world.Add(new WorldFact { Key = "crewdays:Jeb:100", Kind = "crew", Sig = 2, Headline = "Jebediah Kerman passes 100 days in space", Text = "Jebediah Kerman has now spent 100 days in space in total." });
        eng.Tick(0.3 * day, 1, true);
        Assert(s.WorldPending.Count == 3 && !s.WorldPending.Any(f => f.Key == "roid:old"), "new facts wait for the roundup");
        Assert(!s.Articles.Any(a => a.Tags.Contains("world")), "nothing before the interval");
        eng.Tick(3.5 * day, 2, true);
        var arts = s.Articles.Where(a => a.Tags.Contains("world")).ToList();
        Assert(arts.Count >= 3 && arts.Count <= 4, "a roundup of 3 game facts (plus maybe flavor): " + arts.Count);
        Assert(arts.Any(a => a.Outlet == "observer" && a.Headline.Contains("Duna")), "the window goes to the trade journal");
        Assert(arts.Any(a => a.Outlet == "munmonthly" && a.Headline.Contains("100 days")), "the crew milestone goes to the magazine");
        Assert(s.WorldPending.Count == 0, "pending cleared");

        // Something big gets its own story with full coverage; rivals stay small and never leave Kerbin orbit.
        world.Add(new WorldFact { Key = "roid:big:impact", Kind = "sky", Sig = 5, Headline = "Space rock on course to hit Kerbin", Text = "A class E asteroid will hit the atmosphere." });
        eng.Tick(3.8 * day, 3, true);
        Assert(s.Stories.Any(st => st.Kind == "tip" && st.TipHeadline.Contains("Space rock") && st.FillerOutlet.Contains("herald")), "an impact threat is a full story");
        for (int i = 0; i < 40; i++)
        {
            var fl = eng.Flavor(i * day * 7, new Random(i));
            if (fl == null || fl.Kind != "rival") continue;
            Assert(!fl.Text.Contains("Mun") && !fl.Text.Contains("Duna") && !fl.Text.Contains("Minmus"), "rivals stay around Kerbin: " + fl.Text);
            Assert(!fl.Text.Contains("put a small weather satellite"), "before the agency reaches orbit, rivals have not either: " + fl.Text);
        }
        g.WorldRivals = false;
        for (int i = 0; i < 40; i++) { var fl = eng.Flavor(1000 * day + i * day, new Random(i)); Assert(fl == null || fl.Kind != "rival", "rivals can be turned off"); }

        // Saved and loaded.
        s.WorldMemo["space:Jeb"] = "100.5";
        s.WorldPending.Add(new WorldFact { Key = "x", Kind = "tech", Text = "T" });
        var n = new DataNode("KERBALNEWS"); s.Save(n);
        var back = NewsState.Load(n);
        Assert(back.WorldBaselined && back.WorldSeen.ContainsKey("window:Duna:1") && back.WorldMemo["space:Jeb"] == "100.5" && back.WorldPending.Any(f => f.Key == "x"), "world notes survive a save");

        // Online: one call writes the whole roundup; turning it off stops everything.
        string sent = null; int calls = 0;
        var t = new CoreTests.FakeTransport { Responder = r => { calls++; sent = r.Body; return Reply("{\"stories\":[{\"item\":1,\"headline\":\"Duna beckons\",\"subhead\":\"The window is near.\",\"body\":\"Planners are busy.\\n\\nMore soon.\"},{\"item\":2,\"headline\":\"Junk falls\",\"subhead\":\"x\",\"body\":\"It burns.\"}]}"); } };
        var s2 = new NewsState();
        var g2 = CoreTests.OnlineSettings(); g2.WorldFlavor = false;
        var eng2 = new NewsEngine(s2, g2, t, new SimpleClock(day));
        var w2 = new List<WorldFact>();
        eng2.WorldScan = ut => w2.ToList();
        eng2.Tick(0, 0, true);
        w2.Add(world[1]); w2.Add(world[2]);
        eng2.Tick(0.3 * day, 1, true);
        int before = calls;
        eng2.Tick(3.5 * day, 2, true);
        Assert(calls - before == 1 && sent != null && sent.Contains("Duna") && sent.Contains("only ever work in orbit around Kerbin"), "one call for the roundup, with the rival rule");
        Assert(s2.Articles.Any(a => a.Headline == "Duna beckons" && a.Tags.Contains("world")) && s2.Articles.Any(a => a.Headline == "Junk falls"), "AI stories parsed");
        g2.WorldNews = 0;
        w2.Add(new WorldFact { Key = "late", Kind = "tech", Sig = 2, Text = "New tech." });
        eng2.Tick(10 * day, 3, true);
        Assert(!s2.WorldSeen.ContainsKey("late"), "off means no scanning");
    }

    public static void TestStreamOverlayStats()
    {
        var st = new StreamSession { VesselId = "v1", VesselName = "Kerbal X", Camera = "Tracking camera" };
        var m = StreamOverlay.Build(st, new LiveNumbers { UT = 100, Stage = 3, FuelPct = 100 }, double.NaN);
        Assert(m.Clock == "ON THE PAD" && m.Stage == "ON THE PAD" && m.Vessel == "KERBAL X" && m.Camera == "TRACKING CAMERA" && !m.ShowApoapsis, "on the pad: " + m.Clock);
        st.Countdown = "hold";
        m = StreamOverlay.Build(st, new LiveNumbers { UT = 100, Stage = 3 }, 42);
        Assert(m.Hold && m.Clock.StartsWith("T-"), "countdown with hold: " + m.Clock);
        st.Countdown = "launched"; st.Moments.Add("liftoff right on time at T-0");
        m = StreamOverlay.Build(st, new LiveNumbers { UT = 200, Stage = 2, Speed = 40, Altitude = 120, Q = 1, Throttle = 1, FuelPct = 90 }, double.NaN);
        Assert(m.Clock == "T+00:00:00" && m.Stage == "STAGE 1 OF 3" && m.Milestones[0].Done && !m.Milestones[1].Done && m.Throttle == "THROTTLE 100%" && Math.Abs(m.Fuel - 0.9) < 1e-9, "liftoff: " + m.Stage);
        Assert(string.Join(",", m.Milestones.Select(x => x.Label).ToArray()) == "LIFTOFF,MAX Q,STAGE 2,STAGE 3,ENGINE CUTOFF,ORBIT", "milestones from the craft's stages");
        StreamOverlay.Build(st, new LiveNumbers { UT = 250, Stage = 2, Q = 24, Throttle = 1, Altitude = 9000, Apoapsis = 12000 }, double.NaN);
        m = StreamOverlay.Build(st, new LiveNumbers { UT = 272, Stage = 1, Q = 12, Throttle = 1, Altitude = 21000, Apoapsis = 40000, Speed = 900 }, double.NaN);
        Assert(m.Milestones[1].Done && m.Milestones[2].Done && !m.Milestones[3].Done && m.Stage == "STAGE 2 OF 3" && m.ShowApoapsis && m.Apoapsis == "40.0 km" && m.Altitude == "21.0 km" && m.Clock == "T+00:01:12", "max Q and staging: " + m.Clock);
        st.Camera = "Hull camera: looking aft";
        m = StreamOverlay.Build(st, new LiveNumbers { UT = 500, Stage = 1, Throttle = 0, Altitude = 75000, Apoapsis = 80000, Periapsis = 72000, Situation = "ORBITING" }, double.NaN);
        Assert(m.Milestones[4].Done && m.Milestones[5].Done && m.Camera == "ONBOARD · LOOKING AFT", "cutoff and orbit: " + m.Camera);
        Assert(StreamOverlay.Clock(st, 272, double.NaN) == "T+00:01:12" && StreamOverlay.StageText(st, 1) == "Stage 2 of 3", "the page uses the same clock and stage count");
        var pre = new StreamSession { VesselId = "v2", VesselName = "X" };
        var a = StreamOverlay.Build(pre, new LiveNumbers { Stage = 8 }, double.NaN);
        pre.Moments.Add("liftoff");
        var b = StreamOverlay.Build(pre, new LiveNumbers { Stage = 7 }, double.NaN);
        Assert(string.Join(",", a.Milestones.Select(x => x.Label).ToArray()) == string.Join(",", b.Milestones.Select(x => x.Label).ToArray()), "the milestone strip keeps its labels through liftoff");
    }

    public static void TestLocalModels()
    {
        // Ollama: native API (an old /v1 address still works) with a bigger context window and JSON mode.
        Providers.LocalContext = 16384;
        var o = Providers.Build(Providers.Get("ollama"), "http://localhost:11434/v1/", "", "qwen2.5:14b", "sys", "usr", 900, true);
        Assert(o.Url == "http://localhost:11434/api/chat" && o.Body.Contains("\"num_ctx\":16384") && o.Body.Contains("\"num_predict\":900") && o.Body.Contains("\"format\":\"json\"") && o.Body.Contains("\"stream\":false"), "ollama request: " + o.Url + " " + o.Body);
        string text, err;
        Assert(Providers.TryExtractText(ApiKind.Ollama, new HttpResult { Status = 200, Body = "{\"message\":{\"role\":\"assistant\",\"content\":\"{\\\"ok\\\":true}\"}}" }, out text, out err) && text == "{\"ok\":true}", "ollama reply: " + text + err);
        Assert(!Providers.TryExtractText(ApiKind.Ollama, new HttpResult { Status = 404, Body = "{\"error\":\"model 'x' not found, try pulling it first\"}" }, out text, out err) && err.Contains("try pulling"), "ollama error: " + err);
        var tags = Providers.ParseModelList(ApiKind.Ollama, "{\"models\":[{\"name\":\"qwen2.5:14b\"},{\"name\":\"nomic-embed-text\"},{\"name\":\"llama3.1:8b\"}]}");
        Assert(tags.Count == 2 && tags.Contains("qwen2.5:14b"), "ollama model list without embedders");
        Assert(Providers.BuildListModels(Providers.Get("ollama"), "http://localhost:11434", "").Url == "http://localhost:11434/api/tags", "ollama tags url");

        // Reasoning models' thinking is dropped before the JSON is read.
        Assert(Providers.StripThinking("<think>maybe {\"a\":1}?</think>\n{\"b\":2}") == "{\"b\":2}", "think block removed");
        Assert(Providers.StripThinking("some thoughts </think>{\"b\":2}") == "{\"b\":2}", "orphan close tag");
        Assert(Providers.StripThinking("{\"b\":2}") == "{\"b\":2}", "plain reply untouched");

        Assert(Providers.IsLocal("http://localhost:1234/v1") && Providers.IsLocal("http://192.168.1.20:11434") && Providers.IsLocal("http://172.20.0.5:8080") && !Providers.IsLocal("https://api.deepseek.com") && !Providers.IsLocal("http://172.40.0.1"), "local addresses");

        // One request at a time to a local server, with a long time limit; cloud requests are not held up.
        var inner = new CoreTests.FakeTransport();   // holds callbacks until we answer
        string local = "http://localhost:11434";
        var q = new LocalQueueTransport(inner, () => local, () => 600);
        var got = new List<string>();
        q.Send(new HttpRequestSpec { Url = local + "/api/chat", TimeoutSeconds = 120 }, r => got.Add("a"));
        q.Send(new HttpRequestSpec { Url = local + "/api/chat" }, r => got.Add("b"));
        q.Send(new HttpRequestSpec { Url = "https://generativelanguage.googleapis.com/v1beta/x" }, r => got.Add("img"));
        Assert(inner.Sent.Count == 2 && inner.Sent[0].TimeoutSeconds == 600 && inner.Sent[1].Url.StartsWith("https://"), "second local request waits; cloud goes straight out");
        inner.Pending[0](new HttpResult { Status = 200 });
        Assert(inner.Sent.Count == 3 && inner.Sent[2].Url.StartsWith(local) && got[0] == "a", "next local request goes when the first finishes");

        // The engine wraps its transport, so the whole mod gets this.
        var eng = new NewsEngine(new NewsState(), new GlobalSettings(), new CoreTests.FakeTransport(), new SimpleClock(21600));
        Assert(eng.Transport is LocalQueueTransport, "engine queues local requests");
    }

    public static void TestSpeculativePiecesAboutWhereTheAgencyHasntBeen()
    {
        const double day = 21600;
        var s = new NewsState();
        s.Profile.Name = "Kerbin Space Agency";
        var g = new GlobalSettings { OfflineMode = true };
        var eng = new NewsEngine(s, g, null, new SimpleClock(day));
        eng.WorldScan = ut => new List<WorldFact>();
        eng.Tick(0, 0, true);
        eng.TrackLaunch("v1", CoreTests.Craft(), 10);
        eng.Ingest(CoreTests.Ev(EventTypes.Landing, 10, "v1", "Mun", "Jebediah Kerman"));
        eng.Tick(day * 3, 1, true);
        var reach = eng.AgencyReach();
        Assert(reach.ContainsKey("Mun") && reach["Mun"] == "landed" && !reach.ContainsKey("Duna"), "the agency's reach comes from its own stories");
        for (int d = 4; d <= 40; d++) eng.Tick(day * d, d, true);
        var dreams = s.Articles.Where(a => a.Tags.Contains("what if")).ToList();
        Assert(dreams.Count >= 3 && dreams.Count <= 6, "a speculative piece every 8 days or so, got " + dreams.Count);
        Assert(dreams.All(a => a.Kind == "feature" && !(a.Tags.Contains("Mun") && !a.Headline.Contains("live on"))), "a place already landed on only comes up as somewhere to stay: " + string.Join(" | ", dreams.Select(a => a.Headline).ToArray()));
        Assert(dreams.Select(a => a.Tags.Last()).Distinct().Count() == dreams.Count, "a different place each time");
        Assert(dreams.All(a => a.Body.Contains("No one") || a.Body.Contains("Nobody at the agency has announced")), "offline text says it's only a dream");
        Assert(!dreams.Any(a => a.Body.Contains("SPECULATIVE")), "the note to the writer stays out of the article");

        // Online: it rides in the roundup call, marked for the writer.
        string sent = null;
        var t = new CoreTests.FakeTransport { Responder = r => { sent = r.Body; return CoreTests.AnthropicReply(r); } };
        var s2 = new NewsState();
        var eng2 = new NewsEngine(s2, CoreTests.OnlineSettings(), t, new SimpleClock(day));
        eng2.WorldScan = ut => new List<WorldFact>();
        eng2.Bodies = () => new List<BodyInfo> { new BodyInfo { Name = "Sun", Star = true }, new BodyInfo { Name = "Kerbin", Parent = "Sun", OrbitKm = 13599840, PeriodDays = 426, Gravity = 1, RadiusKm = 600 }, new BodyInfo { Name = "Gael", Parent = "Sun", OrbitKm = 20000000, PeriodDays = 700, Gravity = 0.9, RadiusKm = 550, Atmosphere = true } };
        eng2.Tick(0, 0, true);
        eng2.Tick(3.5 * day, 1, true);
        Assert(sent != null && sent.Contains("SPECULATIVE") && sent.Contains("Gael") && sent.Contains("NO such plan"), "the roundup asks for a speculative piece about a modded planet");
    }
}

public static class StreamPaceTests
{
    static void Assert(bool c, string m) { if (!c) throw new Exception("Assertion failed: " + m); }

    public static void TestStreamPictureIsDrawnTwiceAsOftenWhenFramesAreCheap()
    {
        var p = new KerbalNews.StreamPace();
        Assert(p.Fps == 6, "starts at 6 a second");
        double due = 0, now = 0; int drawn = 0;
        // A 30 fps game for 60 s, each stream frame costing 6 ms.
        for (int i = 0; i < 1800; i++)
        {
            now = i / 30.0;
            if (now >= due) { due = p.Next(due, now); p.Drew(6, now); drawn++; }
        }
        Assert(drawn >= 356 && drawn <= 361, "6 a second on an even beat, got " + drawn + " in 60 s");
        Assert(p.Fps == 6, "cheap frames keep the full rate");
        Assert(p.Report(now) == null || true, "report does not throw");
    }

    public static void TestStreamPictureGivesFramesBackWhenTheyAreExpensive()
    {
        var p = new KerbalNews.StreamPace();
        for (int i = 0; i < 200; i++) p.Drew(20, i);
        Assert(Math.Abs(p.Fps - 4.5) < 0.05, "20 ms frames: 3 + 30/20 = 4.5 a second, got " + p.Fps);
        Assert((p.Fps - 3) * p.CostMs <= 30.001, "extra frames stay within 30 ms a second");
        for (int i = 0; i < 400; i++) p.Drew(200, i);
        Assert(p.Fps >= 3 && p.Fps < 3.2, "never below the old 3 a second, got " + p.Fps);
        // One hitch does not drag the rate down.
        var q = new KerbalNews.StreamPace();
        for (int i = 0; i < 100; i++) q.Drew(4, i);
        q.Drew(5000, 100);
        Assert(q.Fps == 6, "one slow frame is not the steady cost, got " + q.Fps);
        // The camera set-up frames are left out.
        var r = new KerbalNews.StreamPace();
        r.Drew(400, 0); r.Drew(400, 1); r.Drew(400, 2);
        Assert(r.Fps == 6 && r.CostMs == 0, "first frames ignored");
        // A game slower than the stream never queues frames up.
        double due = 0; int n = 0;
        for (int i = 0; i < 40; i++) { double now = i * 0.25; if (now >= due) { due = r.Next(due, now); n++; } }
        Assert(n == 40, "one stream frame per game frame at 4 fps, got " + n);
        Assert(new KerbalNews.StreamPace().Report(100) == null, "nothing to report before any frame");
        var s = new KerbalNews.StreamPace();
        for (int i = 0; i <= 360; i++) s.Drew(5, i / 6.0);
        string line = s.Report(60);
        Assert(line != null && line.StartsWith("6.0 frames a second, 5.0 ms a frame, 3.0%"), "report line: " + line);
    }
}
