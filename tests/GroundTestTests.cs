using System;
using System.Collections.Generic;
using System.Linq;
using KerbalNews;

/// <summary>A craft rolled out, poked at and taken back in is not a flight; and the press is told how far a real flight went.</summary>
public static class GroundTestTests
{
    static void Assert(bool c, string m) { if (!c) throw new Exception("Assertion failed: " + m); }
    const double Day = 21600, Kerbin = 600000;
    // The stock launch pad.
    const double PadLat = -0.0972, PadLon = -74.5577, PadAlt = 72;

    static GroundCraft Pad(string id = "v1") { return new GroundCraft { VesselId = id, Name = "Test Rig", Body = "Kerbin", Site = "the KSC launch pad", Lat = PadLat, Lon = PadLon, Alt = PadAlt, UT = 100 }; }

    static NewsEngine Engine(NewsState s) { return new NewsEngine(s, new GlobalSettings { OfflineMode = true, WorldFlavor = false }, new CoreTests.FakeTransport(), new SimpleClock(Day)); }

    public static void TestGroundCraftHasNotLeftUntilItReallyFlies()
    {
        var g = Pad();
        Func<string, double, double, bool> left = (sit, climb, east) => GroundTests.HasLeft(g, "Kerbin", sit, PadLat, PadLon + east / (Kerbin * Math.PI / 180), PadAlt + climb, Kerbin);
        Assert(!left("PRELAUNCH", 0, 0), "standing on the pad");
        Assert(!left("LANDED", 0, 0), "staged or nudged on the pad (the game stops calling it pre-launch)");
        Assert(!left("LANDED", -3, 40), "parts fallen over beside the pad");
        Assert(!left("FLYING", 15, 5), "a bounce or a dropped part in the air");
        Assert(!left("FLYING", 60, 300), "a short hop");
        Assert(!left("SPLASHED", -70, 2000), "rolled into the sea by the pad");
        Assert(!left("LANDED", 0, 2600), "a rover or plane driven the length of the runway");
        Assert(left("FLYING", 120, 0), "climbing off the pad");
        Assert(left("FLYING", 40, 1500), "a plane leaving the runway low");
        Assert(left("LANDED", 0, 6000), "driven off the space centre");
        Assert(left("SUB_ORBITAL", 0, 0) && left("ORBITING", 0, 0) && left("ESCAPING", 0, 0), "in space");
        Assert(GroundTests.HasLeft(g, "Mun", "LANDED", PadLat, PadLon, PadAlt, 200000), "at another world");
        Assert(Math.Abs(GroundTests.Distance(0, 0, 0, 90, Kerbin) - Kerbin * Math.PI / 2) < 1, "a quarter of the way round");
    }

    public static void TestGroundTestMakesNoNewsAndSurvivesASave()
    {
        var s = new NewsState();
        var eng = Engine(s);
        Assert(eng.HoldOnGround(Pad()), "held");
        Assert(!eng.HoldOnGround(Pad()), "held once");
        Assert(eng.IsGroundTest("v1") && !eng.IsTracked("v1"), "held craft are not on the tracked list");
        s.OwedFirstLaunch = true;

        var n = new DataNode("KN");
        s.Save(n);
        var back = NewsState.Load(n);
        Assert(back.Ground.ContainsKey("v1") && back.OwedFirstLaunch, "kept in the save, so a reload or a scene change does not turn it into a flight");
        var b = back.Ground["v1"];
        Assert(b.Name == "Test Rig" && b.Site == "the KSC launch pad" && Math.Abs(b.Lat - PadLat) < 1e-9 && Math.Abs(b.Lon - PadLon) < 1e-9 && b.Alt == PadAlt, "where it stood is kept");

        // Taken back in: gone, with nothing published and nobody's flight count touched.
        Assert(eng.DropGround("v1") && !eng.IsGroundTest("v1") && !eng.DropGround("v1"), "dropped once");
        Assert(s.Stories.Count == 0 && s.Tracked.Count == 0 && s.Crew.Values.All(c => c.Flights == 0), "no trace");

        // A craft already known as a flight is never pulled back to "on the ground".
        eng.TrackLaunch("v2", new CraftSnapshot { VesselName = "Flyer" }, 50);
        Assert(!eng.HoldOnGround(Pad("v2")), "a known flight stays a flight");

        // Held craft that vanished without a word do not pile up.
        for (int i = 0; i < GroundTests.MaxHeld + 20; i++) { var g = Pad("x" + i); g.UT = i; eng.HoldOnGround(g); }
        Assert(s.Ground.Count == GroundTests.MaxHeld && !s.Ground.ContainsKey("x0") && s.Ground.ContainsKey("x" + (GroundTests.MaxHeld + 19)), "oldest forgotten first");
    }

    public static void TestLiftoffTurnsAHeldCraftIntoAFlight()
    {
        var s = new NewsState();
        var eng = Engine(s);
        eng.HoldOnGround(Pad());
        var t = eng.ConfirmLaunch("v1", new CraftSnapshot { VesselName = "Test Rig", LaunchSite = "the KSC launch pad", Crew = { "Valentina Kerman" } }, 500);
        Assert(t != null && t.Watched && t.LaunchUT == 500 && !eng.IsGroundTest("v1") && eng.IsTracked("v1"), "now a flight, timed from liftoff");
        var story = eng.Ingest(new NewsEvent { Type = EventTypes.Launch, UT = 500, VesselId = "v1", VesselName = "Test Rig", Body = "Kerbin", Crew = { "Valentina Kerman" } });
        Assert(story != null && story.Kind == "mission", "the launch is a story");

        eng.NoteFlight("v1", 800, true, false);
        eng.NoteFlight("v1", 12400, true, false);
        eng.NoteFlight("v1", 300, true, false);
        Assert(t.PeakAlt == 12400 && !t.Space, "highest point kept");
        string prompt = PromptBuilder.User(story, CoveragePlan.For(story), s, null, new SimpleClock(Day), 600);
        Assert(prompt.Contains("has NOT reached space or orbit") && prompt.Contains("12.4 km"), "writers are told it stayed in the atmosphere: " + GroundTests.FlightFacts(t, story));

        var n = new DataNode("KN");
        s.Save(n);
        var back = NewsState.Load(n).Tracked["v1"];
        Assert(back.Watched && back.PeakAlt == 12400 && !back.Space, "flight facts are saved");

        eng.NoteFlight("v1", 71000, true, true);
        Assert(t.Space && GroundTests.FlightFacts(t, story).Contains("into space") && GroundTests.FlightFacts(t, story).Contains("did not reach orbit"), "space, not orbit");
        t.Flags.Add("orbit:Kerbin");
        Assert(GroundTests.FlightFacts(t, story) == "", "once in orbit its own events tell the story");

        // A craft the mod did not watch from the ground (an old save, a dropped stage) gets no claim either way.
        eng.TrackLaunch("old", new CraftSnapshot { VesselName = "Old Probe" }, 10);
        eng.NoteFlight("old", 50, true, false);
        var old = eng.Tracked("old");
        Assert(!old.Watched && old.PeakAlt < 0 && GroundTests.FlightFacts(old, story) == "", "nothing is said about flights that were not measured");
    }

    public static void TestOldPadTestStoriesAreCleanedOutOnce()
    {
        var s = new NewsState();
        var eng = Engine(s);
        // As an older version recorded it: a pad test "launched" and "recovered", and a real flight that splashed down.
        eng.TrackLaunch("pad", new CraftSnapshot { VesselName = "Test Rig", Crew = { "Bob Kerman" } }, 1000);
        eng.Ingest(new NewsEvent { Type = EventTypes.Launch, UT = 1000, VesselId = "pad", VesselName = "Test Rig", Body = "Kerbin", Crew = { "Bob Kerman" } });
        eng.Tracked("pad").Flags.Add("recovered");
        var padStory = eng.Ingest(new NewsEvent { Type = EventTypes.Recovery, UT = 1300, VesselId = "pad", VesselName = "Test Rig", Body = "Kerbin", Crew = { "Bob Kerman" } });
        eng.TrackLaunch("real", new CraftSnapshot { VesselName = "Hopper", Crew = { "Jebediah Kerman" } }, 2000);
        eng.Ingest(new NewsEvent { Type = EventTypes.Launch, UT = 2000, VesselId = "real", VesselName = "Hopper", Body = "Kerbin", Crew = { "Jebediah Kerman" } });
        eng.Ingest(new NewsEvent { Type = EventTypes.Splashdown, UT = 2600, VesselId = "real", VesselName = "Hopper", Body = "Kerbin", Crew = { "Jebediah Kerman" } });
        eng.Tracked("real").Flags.Add("recovered");
        var realStory = eng.Ingest(new NewsEvent { Type = EventTypes.Recovery, UT = 2700, VesselId = "real", VesselName = "Hopper", Body = "Kerbin", Crew = { "Jebediah Kerman" } });
        Assert(NewsEngine.WasGroundTest(padStory) && !NewsEngine.WasGroundTest(realStory), "a flight that came down from the air is real");
        s.Articles.Add(new Article { Id = "a1", StoryId = padStory.Id, Outlet = "herald", Headline = "Test Rig reaches space" });
        s.Articles.Add(new Article { Id = "a2", StoryId = realStory.Id, Outlet = "herald", Headline = "Hopper splashes down" });
        s.Social.Add(new SocialPost { StoryId = padStory.Id, Handle = "@x", Text = "wow" });
        s.Forum.Add(new ForumThread { Id = "t1", StoryId = padStory.Id, Title = "Test Rig!" });
        Assert(s.Crew["Bob Kerman"].Flights == 1 && s.Crew["Jebediah Kerman"].Flights == 1, "both were counted as flown");

        Assert(eng.CleanGroundTests() == 1, "one pad test found");
        Assert(!s.Stories.Contains(padStory) && s.Stories.Contains(realStory), "only the pad test story goes");
        Assert(s.Articles.Count == 1 && s.Articles[0].Id == "a2" && s.Social.Count == 0 && !s.Forum.Any(t => t.StoryId == padStory.Id || t.Title.Contains("Test Rig")), "its coverage goes with it");
        Assert(!s.Tracked.ContainsKey("pad") && s.Tracked.ContainsKey("real"), "off the tracked list");
        var bob = s.Crew["Bob Kerman"];
        Assert(bob.Flights == 0 && bob.FirstFlightUT < 0 && !bob.Log.Any(l => l.Contains("launched") || l.Contains("came home")), "Bob has not flown: " + string.Join(" | ", bob.Log.ToArray()));
        Assert(s.Crew["Jebediah Kerman"].Flights == 1, "Jeb keeps his flight");

        // Once only, and remembered in the save.
        var n = new DataNode("KN");
        s.Save(n);
        Assert(NewsState.Load(n).GroundCleaned && eng.CleanGroundTests() == 0, "done once per save");
    }

    public static void TestOldPadTestsKnownOnlyByTheirRecoveryAreCleanedOut()
    {
        var s = new NewsState();
        var eng = Engine(s);
        Func<string, CraftSnapshot> craft = name => new CraftSnapshot { VesselName = name, LaunchSite = "the KSC launch pad", Crew = { "Bob Kerman" } };
        eng.TrackLaunch("pad", craft("Test Rig"), 1000);
        eng.Tracked("pad").Flags.Add("recovered");
        var pad = eng.Ingest(new NewsEvent { Type = EventTypes.Recovery, UT = 1300, VesselId = "pad", VesselName = "Test Rig", Body = "Kerbin", Crew = { "Bob Kerman" } });
        s.Articles.Add(new Article { Id = "a1", StoryId = pad.Id, Outlet = "herald", Headline = "Test Rig reached space" });
        eng.TrackLaunch("real", craft("Hopper"), 2000);
        eng.Tracked("real").Flags.AddRange(new[] { "splashed:Kerbin", "recovered" });
        var real = eng.Ingest(new NewsEvent { Type = EventTypes.Recovery, UT = 2700, VesselId = "real", VesselName = "Hopper", Body = "Kerbin" });
        eng.TrackLaunch("idle", craft("On The Pad"), 3000);

        Assert(eng.CleanGroundTests() == 1, "one pad test found");
        Assert(!s.Stories.Contains(pad) && s.Stories.Contains(real) && s.Articles.Count == 0, "only the pad test goes");
        Assert(!s.Tracked.ContainsKey("pad") && s.Tracked.ContainsKey("real"), "off the tracked list");
        Assert(!s.Crew["Bob Kerman"].Log.Any(l => l.Contains("came home aboard Test Rig")), "Bob did not come home from anywhere");
        Assert(!s.Tracked.ContainsKey("idle") && eng.IsGroundTest("idle"), "the craft still on the pad is held, not a flight");
    }

    public static void TestSpotterPostsAboutPadTestsAreCleanedOut()
    {
        var s = new NewsState();
        var eng = Engine(s);
        Action<string, string, string, double> post = (id, name, kind, ut) =>
        {
            string file = id + kind + ".jpg";
            s.Gallery.Add(new GalleryShot { Id = "g" + file, File = file, UT = ut, VesselId = id, VesselName = name, Source = "press", Kind = kind });
            s.Forum.Add(new ForumThread { Id = "t" + file, Image = file, Title = id + " " + kind, UT = ut });
            s.CommunityJobs.Add(new CommunityJob { Target = "t:t" + file, Mode = "react", Count = 3, UT = ut });
        };
        Func<string, CraftSnapshot> craft = name => new CraftSnapshot { VesselName = name, LaunchSite = "the KSC launch pad" };
        eng.TrackLaunch("pad", craft("Test Rig"), 1000);
        eng.Tracked("pad").Flags.Add("recovered");
        eng.Ingest(new NewsEvent { Type = EventTypes.Recovery, UT = 1300, VesselId = "pad", VesselName = "Test Rig", Body = "Kerbin" });
        post("pad", "Test Rig", "pad", 990);
        post("walker", "Bob Kerman", "liftoff", 1100);
        eng.TrackLaunch("real", craft("Hopper"), 2000);
        eng.Tracked("real").Flags.Add("orbit:Kerbin");
        post("real", "Hopper", "pad", 1990);
        post("real", "Hopper", "liftoff", 2003);
        post("mine", "Other Rig", "pad", 2500);
        s.Forum.Last().Comments.Add(new Comment { Author = "me", Text = "hello", Player = true });
        // A short hop this version watched leave the pad: launch and recovery only, but real.
        eng.ConfirmLaunch("hop", craft("Flea"), 60000);
        eng.Ingest(new NewsEvent { Type = EventTypes.Launch, UT = 60000, VesselId = "hop", VesselName = "Flea", Body = "Kerbin" });
        eng.Tracked("hop").Flags.Add("recovered");
        var hop = eng.Ingest(new NewsEvent { Type = EventTypes.Recovery, UT = 60020, VesselId = "hop", VesselName = "Flea", Body = "Kerbin" });

        // A save the first cleanup has been through only says "cleaned": it goes through this one too.
        var n = new DataNode("KN");
        s.Save(n);
        var old = n.GetNode("GROUND");
        old.Values.RemoveAll(v => v.Key == "cleaned" || v.Key == "cleanVersion");
        old.Add("cleaned", true);
        Assert(!NewsState.Load(n).GroundCleaned, "the newer cleanup is still owed");

        eng.CleanGroundTests();
        var left = s.Forum.Where(t => t.Image != "").Select(t => t.Title).ToArray();
        Assert(string.Join(",", left) == "real pad,real liftoff,mine pad", "posts about real flights stay, and one the director joined: " + string.Join(",", left));
        Assert(s.CommunityJobs.All(j => !j.Target.Contains("walker")) && s.Gallery.Count == 5, "no replies are written for a removed post, and the pictures stay");
        Assert(s.Stories.Contains(hop) && s.Tracked.ContainsKey("hop"), "a watched hop is a flight");
        Assert(eng.CleanGroundTests() == 0 && s.GroundCleaned, "once");
    }

    public static void TestSpottersWaitForARealLaunch()
    {
        var s = new NewsState();
        var eng = Engine(s);
        eng.HoldOnGround(Pad());
        eng.AddPressShot("pad.jpg", 200, "v1", "Test Rig", "Kerbin", "PRELAUNCH", "pad", "Shot from the causeway");
        eng.AddPressShot("lift.jpg", 260, "v1", "Test Rig", "Kerbin", "LANDED", "liftoff", "");
        Assert(s.Forum.Count == 0, "nobody posts about a craft that is still on the ground");
        Assert(s.Gallery.Count == 2, "the pictures are kept");

        eng.ConfirmLaunch("v1", new CraftSnapshot { VesselName = "Test Rig" }, 400);
        Assert(s.Forum.Count == 1 && s.Forum[0].Image == "pad.jpg" && s.Forum[0].UT == 200, "once it has launched, the pad picture is posted");
        eng.AddPressShot("lift2.jpg", 410, "v1", "Test Rig", "Kerbin", "FLYING", "liftoff", "");
        Assert(s.Forum.Count == 2 && s.Forum[1].Title.Contains("Liftoff"), "and a real liftoff gets its post");

        // After it is recovered, the next craft with the same id (the game reuses them) starts on the ground again.
        eng.Tracked("v1").Flags.Add("recovered");
        s.Forum.Clear();
        eng.AddPressShot("pad3.jpg", 900000, "v1", "Test Rig", "Kerbin", "PRELAUNCH", "pad", "");
        Assert(s.Forum.Count == 0, "a recovered flight is not a flight under way");
    }
}
