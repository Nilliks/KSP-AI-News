using System;
using System.Collections.Generic;
using System.Linq;
using KerbalNews;

public static class FirstsTests
{
    static void Assert(bool c, string m) { if (!c) throw new Exception("Assertion failed: " + m); }
    const double Day = 21600;

    static string UserPrompt(HttpRequestSpec r) { return Json.Str(Json.Arr(Json.Get(Json.Parse(r.Body), "messages"))[0], "content"); }

    /// <summary>Reads the game's save-file text (name, braces, key = value) into a node, as the game hands it over.</summary>
    static DataNode Parse(string text)
    {
        var root = new DataNode("Progress");
        var stack = new Stack<DataNode>();
        stack.Push(root);
        string pending = null;
        foreach (var raw in text.Split('\n'))
        {
            string line = raw.Trim();
            if (line == "") continue;
            if (line == "{") { stack.Push(stack.Peek().AddNode(pending)); pending = null; continue; }
            if (line == "}") { stack.Pop(); continue; }
            int eq = line.IndexOf('=');
            if (eq > 0) stack.Peek().Add(line.Substring(0, eq).Trim(), line.Substring(eq + 1).Trim());
            else pending = line;
        }
        return root;
    }

    /// <summary>The progress records of a real career on 2026-11-29: probes have flown past, orbited, landed on and come home from the Mun; crews have only orbited Kerbin.</summary>
    const string RealProgress = @"
FirstLaunch
{
	completed = 649.77
}
FirstCrewToSurvive
{
	completed = 69433.82
	crew
	{
		crews = Jawise Kerman
	}
}
RecordsAltitude
{
	completed = 845.87
	record = 70000
}
ReachedSpace
{
	completed = 845.91
	vessel
	{
		name = Ligdon 1 Probe
		flag = KerbalizedFlagpack/Agencies/AgentLogos/KASA
	}
}
KSCLanding
{
	reached = 5000
}
Sun
{
	reached = 168182.16
	Flyby
	{
		completedUnmanned = 168182.16
	}
}
Kerbin
{
	reached = 998.11
	Orbit
	{
		completed = 998.11
		vessel
		{
			name = Ligdon 1 Probe
		}
	}
	Escape
	{
		completedUnmanned = 22894.76
	}
	Landing
	{
		completed = 66414.25
		vessel
		{
			name = Ligdon 1 Probe
		}
	}
	Splashdown
	{
		completed = 109976.84
	}
	Science
	{
		completedUnmanned = 107409.13
	}
	SurfaceEVA
	{
		completed = 543023.92
		crew
		{
			crews = Jawise Kerman
		}
	}
	ReturnFromOrbit
	{
		completed = 66414.25
		vessel
		{
			name = Ligdon 1 Probe
		}
	}
}
Mun
{
	reached = 22894.76
	Orbit
	{
		completedUnmanned = 138107.53
		vessel
		{
			name = Ligdon 1
		}
	}
	Escape
	{
		completedUnmanned = 34766.37
	}
	Landing
	{
		completedUnmanned = 138798.02
		vessel
		{
			name = Ligdon 1 Probe
		}
	}
	Science
	{
		completedUnmanned = 349758.64
	}
	ReturnFromOrbit
	{
		completed = 258695.72
		vessel
		{
			name = Ligdon 1
		}
	}
	Flyby
	{
		completedUnmanned = 22894.76
	}
	ReturnFromFlyBy
	{
		completed = 66414.25
		vessel
		{
			name = Ligdon 1 Probe
		}
	}
	ReturnFromSurface
	{
		completed = 258695.72
		vessel
		{
			name = Ligdon 1
		}
	}
}";

    static NewsEngine Online(NewsState s, CoreTests.FakeTransport t)
    {
        return new NewsEngine(s, CoreTests.OnlineSettings(), t, new SimpleClock(Day));
    }

    static NewsEvent Ev(string type, double ut, string vessel, string name, string body, params string[] crew)
    {
        var e = new NewsEvent { Type = type, UT = ut, VesselId = vessel, VesselName = name, Body = body };
        e.Crew.AddRange(crew);
        return e;
    }

    public static void TestFirstsBackfillFromTheGamesProgress()
    {
        var s = new NewsState();
        var eng = Online(s, new CoreTests.FakeTransport());
        int n = eng.BackfillFirsts(Parse(RealProgress));
        Assert(n > 0 && s.FirstsSeeded, "filled: " + n);
        var landing = Firsts.Find(s, "landing", "Mun");
        Assert(landing != null && landing.ProbeUT > 0 && landing.CrewUT < 0 && landing.ProbeBy == "Ligdon 1 Probe", "a probe has landed on the Mun, no crew has");
        var orbit = Firsts.Find(s, "orbit", "Kerbin");
        Assert(orbit.ProbeUT >= 0 && orbit.CrewUT >= 0, "Kerbin orbit: both a probe and a crew");
        var back = Firsts.Find(s, "return-surface", "Mun");
        Assert(back != null && back.ProbeUT > 0 && back.CrewUT < 0, "the return from the Mun's surface was a probe's (no crew had landed)");
        Assert(Firsts.Find(s, "flyby", "KSCLanding") == null && !s.Firsts.Any(r => r.Body.StartsWith("Records")), "landmarks and records are not worlds");
        Assert(Firsts.Find(s, "launch", "Kerbin").Crew.Contains("Jawise Kerman"), "first crew on file");
        // The same records wrapped the way the save file holds them read the same.
        var wrapped = new DataNode("SCENARIO");
        wrapped.Nodes.Add(Parse(RealProgress));
        var s0 = new NewsState();
        Assert(Firsts.Backfill(s0, wrapped) > 0 && s0.Firsts.Count == s.Firsts.Count, "wrapped records");
        // Running it again on the next load changes nothing.
        int count = s.Firsts.Count;
        Assert(eng.BackfillFirsts(Parse(RealProgress)) == 0 && s.Firsts.Count == count, "idempotent");

        string rec = Firsts.RecordText(s, new SimpleClock(Day), eng.WorldNames());
        Assert(rec.Contains("- Mun: flyby (uncrewed only") && rec.Contains("landing (uncrewed only"), "the record lists the Mun: " + rec);
        Assert(rec.Contains("No kerbal has yet been to: the Mun"), "nobody has been to the Mun: " + rec);
        Assert(rec.Contains("Never visited by any craft: Moho, Eve, Gilly, Minmus"), "unvisited worlds: " + rec);
        Assert(rec.Length < 1400, "compact: " + rec.Length);

        // It survives a save and a load.
        var d = new DataNode("X");
        s.Save(d);
        var again = NewsState.Load(d);
        Assert(again.FirstsSeeded && again.Firsts.Count == s.Firsts.Count && Firsts.Find(again, "landing", "Mun").ProbeBy == "Ligdon 1 Probe", "saved");
    }

    public static void TestFirstCrewedMunLandingIsHistoric()
    {
        var s = new NewsState();
        var t = new CoreTests.FakeTransport { Responder = CoreTests.AnthropicReply };
        var eng = Online(s, t);
        eng.BackfillFirsts(Parse(RealProgress));
        eng.Tick(Day * 30, 0, true);
        double t0 = Day * 30;
        eng.TrackLaunch("e1", CoreTests.Craft(), t0);

        // Things done many times before are not firsts.
        var launch = Ev(EventTypes.Launch, t0, "e1", "Eagle", "Kerbin", "Jebediah Kerman", "Bill Kerman");
        eng.Ingest(launch);
        Assert(launch.First == "" && launch.FirstNote.StartsWith("Not a first"), "a crewed launch has been done: " + launch.FirstNote);
        // A crew reaching the Mun at all is a first, though probes have been.
        var flyby = Ev(EventTypes.Soi, t0 + 5000, "e1", "Eagle", "Mun", "Jebediah Kerman", "Bill Kerman");
        eng.Ingest(flyby);
        Assert(flyby.First == "first crewed flyby of the Mun" && flyby.Significance >= 80, "crewed flyby: " + flyby.First + " " + flyby.Significance);
        Assert(flyby.FirstNote.Contains("An uncrewed craft did it first"), "the note knows the probe came first: " + flyby.FirstNote);

        var landing = Ev(EventTypes.Landing, t0 + 9000, "e1", "Eagle", "Mun", "Jebediah Kerman", "Bill Kerman");
        var story = eng.Ingest(landing);
        Assert(landing.First == "first crewed landing on the Mun" && landing.Significance >= 95, "landing: " + landing.First + " " + landing.Significance);
        Assert(PromptBuilder.Describe(landing).EndsWith("This was the first crewed landing on the Mun."), "anything that describes the event says it was a first (roundups, the assistant's brief): " + PromptBuilder.Describe(landing));
        // The game's own milestone for the same landing adds nothing; its walk and flag milestones do.
        Assert(eng.Ingest(new NewsEvent { Type = EventTypes.Milestone, UT = t0 + 9001, VesselId = "e1", VesselName = "Eagle", Body = "Mun", Detail = "first landing on Mun", Crew = { "Jebediah Kerman", "Bill Kerman" } }) == null, "duplicate milestone dropped");
        var walk = new NewsEvent { Type = EventTypes.Milestone, UT = t0 + 9300, VesselId = "k1", VesselName = "Bill Kerman", Body = "Mun", Detail = "first kerbonaut to walk on Mun", Crew = { "Bill Kerman" } };
        Assert(eng.Ingest(walk) == story, "the walk joins the landing's story");
        Assert(walk.First == "first kerbal to walk on the Mun" && walk.Detail == walk.First && walk.Significance >= 90, "walk: " + walk.Detail + " " + walk.Significance);

        // What the interview offers read.
        Assert(story.FirstWhat == "the first crewed landing on the Mun", "what: " + story.FirstWhat);
        Assert(string.Join(",", story.FirstCrew.ToArray()) == "Bill Kerman,Jebediah Kerman", "who, walker first: " + string.Join(",", story.FirstCrew.ToArray()));
        Assert(s.Records.Any(r => r.StartsWith("first crewed landing on the Mun (Eagle,")) && s.Records.Count(r => r.Contains("landing on")) == 1, "one line in the records");
        Assert(s.Crew["Bill Kerman"].Highlights.Any(h => h.Contains("first kerbal to walk on the Mun")), "it is part of the crew's story");

        // Coverage: breaking within hours, the whole front page, told as history.
        var plan = CoveragePlan.For(story);
        Assert(plan.Tier == "historic" && plan.FrontPage && plan.SocialPosts >= 18, "tier " + plan.Tier);
        Assert(plan.Outlets.Any(o => o.OutletId == "council") && !plan.Outlets.Any(o => o.OutletId == "munmonthly"), "the Council speaks at once; the magazine waits for the long read");
        Assert(story.PublishUT - story.CreatedUT < Day * 0.25, "breaking news: " + (story.PublishUT - story.CreatedUT) / Day + " days");
        Assert(NewsEngine.EstimateTokens(plan) < 8000, "one call can hold it: " + NewsEngine.EstimateTokens(plan));
        eng.Tick(story.PublishUT + 1, 10, true);
        string prompt = UserPrompt(t.Sent.Last(r => r.Body.Contains("newsroom")));
        Assert(prompt.Contains("A HISTORIC FIRST: the first crewed landing on the Mun"), "the assignment says what it is");
        Assert(prompt.Contains(">>> A FIRST: no crew had ever done this.") && prompt.Contains("WHAT THE PROGRAM HAS DONE SO FAR"), "the fact sheet carries the record");
        Assert(prompt.Contains("landing (uncrewed " + new SimpleClock(Day).FormatDate(138798.02) + "; crewed "), "the record already shows the new landing beside the probe's");
        Assert(!prompt.Contains("Agency records and firsts:"), "the old short list is not sent twice");

        // The second crew to land is not history.
        eng.TrackLaunch("e2", CoreTests.Craft(), t0 + Day * 40);
        var second = Ev(EventTypes.Landing, t0 + Day * 41, "e2", "Intrepid", "Mun", "Valentina Kerman");
        var story2 = eng.Ingest(second);
        Assert(second.First == "" && second.FirstNote.Contains("done this 2 times before") && second.FirstNote.Contains("The first crew to do it flew Eagle") && second.Significance < 70, "a repeat: " + second.FirstNote + " " + second.Significance);
        Assert(story2.FirstWhat == "" && story2.FirstCrew.Count == 0, "no offers for a repeat");
        for (int i = 0; i < 6; i++) eng.Tick(story2.PublishUT + 1 + i, 400 + i * 60, true);   // the first landing's follow-ups are due too
        Assert(UserPrompt(t.Sent.Last(r => r.Body.Contains("Intrepid"))).Contains("NOT A FIRST"), "the press is told it is a repeat");
    }

    public static void TestProbeFlybyOfANewWorldIsABigDeal()
    {
        var s = new NewsState();
        var eng = Online(s, new CoreTests.FakeTransport());
        eng.BackfillFirsts(Parse(RealProgress));
        eng.TrackLaunch("p1", CoreTests.Craft(), Day * 50);
        var e = Ev(EventTypes.Soi, Day * 52, "p1", "Minmus Scout", "Minmus");
        var story = eng.Ingest(e);
        Assert(e.First == "first flyby of Minmus" && e.Significance >= 55 && e.Significance < 80, "a probe's first look: " + e.First + " " + e.Significance);
        var plan = CoveragePlan.For(story);
        Assert(plan.Tier == "major" && plan.FrontPage, "front page: " + plan.Tier);
        // The milestone arriving first, then the craft's own report: one achievement, both told as the first.
        var m = new NewsEvent { Type = EventTypes.Milestone, UT = Day * 53, VesselId = "p1", VesselName = "Minmus Scout", Body = "Minmus", Detail = "first orbit of Minmus" };
        eng.Ingest(m);
        var o = Ev(EventTypes.Orbit, Day * 53 + 2, "p1", "Minmus Scout", "Minmus");
        eng.Ingest(o);
        Assert(m.First == "first orbit of Minmus" && o.First == "first orbit of Minmus" && Firsts.Find(s, "orbit", "Minmus").Times == 1, "one orbit, counted once");
        // The next probe past Minmus is routine, and smaller each time.
        var again = Ev(EventTypes.Soi, Day * 90, "p2", "Minmus Scout 2", "Minmus");
        eng.Ingest(again);
        Assert(again.First == "" && again.Significance < e.Significance - 5, "a repeat is smaller: " + again.Significance + " vs " + e.Significance);
        // Things that are not news at home.
        var home = new NewsEvent { Type = EventTypes.Milestone, UT = Day * 91, Body = "Kerbin", Detail = "first surface base on Kerbin" };
        Assert(eng.Ingest(home) == null && Firsts.Find(s, "base", "Kerbin") != null, "a trivial first is recorded, not announced");
    }

    public static void TestFirstsOnAFreshSaveAndFromOldNews()
    {
        // A brand new program: the first orbit is history; nothing needs the game's records.
        var s = new NewsState();
        var eng = Online(s, new CoreTests.FakeTransport());
        eng.TrackLaunch("a", CoreTests.Craft(), 10);
        var orbit = Ev(EventTypes.Orbit, 400, "a", "Stayputnik 1", "Kerbin");
        eng.Ingest(orbit);
        Assert(orbit.First == "first orbit of Kerbin" && orbit.Significance >= 60, "first satellite: " + orbit.Significance);
        var crewed = Ev(EventTypes.Orbit, Day * 20, "b", "Vostok", "Kerbin", "Valentina Kerman");
        eng.Ingest(crewed);
        Assert(crewed.First == "first crewed orbit of Kerbin" && crewed.Significance >= 80, "first kerbal in orbit: " + crewed.Significance);

        // A save from before the record existed: it is rebuilt from the news already in it, so old feats are not firsts again.
        var old = new NewsState();
        old.Stories.Add(new Story { Id = "s1", Status = StoryStatus.Published, Events = { Ev(EventTypes.Landing, 500, "x", "Lander 1", "Minmus", "Bob Kerman") } });
        var eng2 = Online(old, new CoreTests.FakeTransport());
        var repeat = Ev(EventTypes.Landing, Day * 9, "y", "Lander 2", "Minmus", "Bob Kerman");
        eng2.Ingest(repeat);
        Assert(old.FirstsSeeded && repeat.First == "" && Firsts.Find(old, "landing", "Minmus").CrewBy == "Lander 1", "rebuilt from old news");
    }

    public static void TestBigFirstBringsDaysOfCoverage()
    {
        var s = new NewsState();
        var t = new CoreTests.FakeTransport { Responder = CoreTests.AnthropicReply };
        var eng = Online(s, t);
        eng.BackfillFirsts(Parse(RealProgress));
        double t0 = Day * 30;
        eng.Tick(t0, 0, true);
        eng.TrackLaunch("e1", CoreTests.Craft(), t0);
        var story = eng.Ingest(Ev(EventTypes.Landing, t0 + 100, "e1", "Eagle", "Mun", "Jebediah Kerman", "Bill Kerman"));
        eng.Tick(story.PublishUT + 1, 1, true);
        Assert(story.Status == StoryStatus.Published, "the landing is out");
        var waves = s.Stories.Where(x => x.Special == "wave").OrderBy(x => x.PublishUT).ToList();
        Assert(waves.Count == 3 && string.Join(",", waves.Select(w => w.TipKind).ToArray()) == "reaction,meaning,legacy", "three follow-ups: " + waves.Count);
        Assert(waves.All(w => w.FirstWhat == "" && w.FirstCrew.Count == 0 && w.WaveOf == story.Id), "follow-ups are not firsts themselves");
        Assert(!waves[0].FillerOutlet.Contains("council"), "the Council already spoke on the day");
        // They survive a save and a load.
        var d = new DataNode("X");
        s.Save(d);
        Assert(NewsState.Load(d).Stories.Count(x => x.Special == "wave" && x.WaveOf == story.Id) == 3, "saved");

        int calls = t.Sent.Count(r => r.Body.Contains("newsroom"));
        double real = 10;
        for (double ut = story.PublishUT + Day * 0.2; ut < t0 + Day * 11; ut += Day * 0.2) { real += 60; eng.Tick(ut, real, true); }
        var follow = t.Sent.Where(r => r.Body.Contains("FOLLOW-UP COVERAGE")).Select(UserPrompt).ToList();
        Assert(follow.Count == 3, "three more calls over the days, no more: " + follow.Count);
        Assert(follow[0].Contains("the world reacts") && follow[0].Contains("THE FIRST: the first crewed landing on the Mun") && follow[0].Contains("crew: Jebediah Kerman, Bill Kerman"), "the reaction knows the facts");
        Assert(follow[1].Contains("engineering analysis") && follow[2].Contains("a long read: the crew"), "then the analysis and the long read");
        Assert(follow.All(f => f.Contains("WHAT THE PROGRAM HAS DONE SO FAR") && f.Contains("Rival programs have done nothing like it")), "each follow-up carries the record");
        var mag = s.Articles.FirstOrDefault(a => a.Outlet == "munmonthly");
        Assert(mag != null && mag.PublishedUT > t0 + Day * 8.5, "the magazine piece comes about nine days on");
        var reaction = s.Articles.Where(a => a.StoryId == waves[0].Id).ToList();
        Assert(reaction.Count == 3 && reaction.All(a => a.PublishedUT > t0 + Day * 1.4 && a.PublishedUT < t0 + Day * 2.2), "the reaction runs a day or two after");

        // The walk reported after the landing went to press is a story of its own, but not a second wave.
        var walk = new NewsEvent { Type = EventTypes.Milestone, UT = t0 + Day * 0.5, VesselId = "k1", VesselName = "Bill Kerman", Body = "Mun", Detail = "first kerbonaut to walk on Mun", Crew = { "Bill Kerman" } };
        var s2 = eng.Ingest(walk);
        eng.Tick(t0 + Day * 12, real + 100, true);
        Assert(s2 != story && s.Stories.Count(x => x.Special == "wave") == 3, "one wave for one saga");

        // A probe's first gets one follow-up; with the AI off there are none.
        eng.TrackLaunch("p1", CoreTests.Craft(), Day * 60);
        var fly = eng.Ingest(Ev(EventTypes.Soi, Day * 61, "p1", "Minmus Scout", "Minmus"));
        eng.Tick(fly.PublishUT + 1, real + 200, true);
        var one = s.Stories.Where(x => x.Special == "wave" && x.WaveOf == fly.Id).ToList();
        Assert(one.Count == 1 && one[0].TipKind == "followup" && one[0].FillerOutlet == "observer:analysis,science:expert", "one follow-up for a notable first: " + one.Count);

        var off = new NewsState();
        var engOff = new NewsEngine(off, new GlobalSettings { OfflineMode = true }, new CoreTests.FakeTransport(), new SimpleClock(Day));
        engOff.TrackLaunch("e1", CoreTests.Craft(), 10);
        var st = engOff.Ingest(Ev(EventTypes.Landing, 100, "e1", "Eagle", "Mun", "Jebediah Kerman"));
        engOff.Tick(st.PublishUT + 1, 1, true);
        Assert(st.Status == StoryStatus.Published && off.Articles.Count > 0 && !off.Stories.Any(x => x.Special == "wave"), "no follow-ups without the AI");
    }

    public static void TestFollowUpsStopWhenTheStoryTurnsDark()
    {
        var s = new NewsState();
        var t = new CoreTests.FakeTransport { Responder = CoreTests.AnthropicReply };
        var eng = Online(s, t);
        eng.BackfillFirsts(Parse(RealProgress));
        double t0 = Day * 30;
        eng.Tick(t0, 0, true);
        eng.TrackLaunch("e1", CoreTests.Craft(), t0);
        var story = eng.Ingest(Ev(EventTypes.Landing, t0 + 100, "e1", "Eagle", "Mun", "Jebediah Kerman", "Bill Kerman"));
        eng.Tick(story.PublishUT + 1, 1, true);
        Assert(s.Stories.Count(x => x.Special == "wave") == 3, "queued");
        // The crew is lost on the way home.
        eng.Ingest(Ev(EventTypes.CrewKilled, t0 + Day * 0.8, "e1", "Eagle", "Kerbin", "Jebediah Kerman"));
        double real = 10;
        for (double ut = t0 + Day; ut < t0 + Day * 11; ut += Day * 0.2) { real += 60; eng.Tick(ut, real, true); }
        Assert(!t.Sent.Any(r => r.Body.Contains("FOLLOW-UP COVERAGE")), "no celebration pieces after a loss");
        Assert(s.Stories.Where(x => x.Special == "wave").All(x => x.Status == StoryStatus.Published) && !s.Articles.Any(a => s.Stories.Any(x => x.Special == "wave" && x.Id == a.StoryId)), "the follow-ups were dropped");

        // A year of warp: follow-ups whose moment has long passed are not written at all.
        var s2 = new NewsState();
        var t2 = new CoreTests.FakeTransport { Responder = CoreTests.AnthropicReply };
        var eng2 = Online(s2, t2);
        eng2.Tick(0, 0, true);
        eng2.TrackLaunch("e1", CoreTests.Craft(), 10);
        var st = eng2.Ingest(Ev(EventTypes.Landing, 100, "e1", "Eagle", "Mun", "Jebediah Kerman"));
        eng2.Tick(Day * 200, 100, true);
        Assert(st.Status == StoryStatus.Published && !s2.Stories.Any(x => x.Special == "wave"), "too late for follow-ups");
    }
}
