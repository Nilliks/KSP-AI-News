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
        Assert(s.Articles.Count == 1 && s.Articles[0].Id == "a2" && s.Social.Count == 0 && s.Forum.Count == 0, "its coverage goes with it");
        Assert(!s.Tracked.ContainsKey("pad") && s.Tracked.ContainsKey("real"), "off the tracked list");
        var bob = s.Crew["Bob Kerman"];
        Assert(bob.Flights == 0 && bob.FirstFlightUT < 0 && !bob.Log.Any(l => l.Contains("launched") || l.Contains("came home")), "Bob has not flown: " + string.Join(" | ", bob.Log.ToArray()));
        Assert(s.Crew["Jebediah Kerman"].Flights == 1, "Jeb keeps his flight");

        // Once only, and remembered in the save.
        var n = new DataNode("KN");
        s.Save(n);
        Assert(NewsState.Load(n).GroundCleaned && eng.CleanGroundTests() == 0, "done once per save");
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
