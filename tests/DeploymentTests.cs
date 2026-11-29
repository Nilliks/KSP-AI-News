using System;
using System.Collections.Generic;
using System.Linq;
using KerbalNews;

public static class DeploymentTests
{
    static void Assert(bool c, string m) { if (!c) throw new Exception("Assertion failed: " + m); }

    static NewsEngine Engine(NewsState s)
    {
        var t = new CoreTests.FakeTransport { Responder = r => CoreTests.AnthropicReply(r) };
        return new NewsEngine(s, CoreTests.OnlineSettings(), t, new SimpleClock(21600));
    }

    static SeparatedCraft Sat(string id, string name = "Delta 10 Relay", string type = "Relay", bool command = true)
    {
        return new SeparatedCraft { VesselId = id, Name = name, VesselType = type, Command = command, Relay = type == "Relay", MassTons = 0.4, Body = "Mun", Situation = "ORBITING", ApKm = 510.2, PeKm = 499.6, IncDeg = 1,
            Craft = new CraftSnapshot { VesselName = name, VesselType = type, Parts = 9, MassTons = 0.4 } };
    }

    static NewsEngine Launched(NewsState s, double launch)
    {
        var eng = Engine(s);
        eng.TrackLaunch("m", new CraftSnapshot { VesselName = "Delta 10", Parts = 120, MassTons = 40 }, launch);
        eng.Ingest(new NewsEvent { Type = EventTypes.Launch, UT = launch, VesselId = "m", VesselName = "Delta 10", Body = "Kerbin" });
        return eng;
    }

    public static void TestSatellitesReleasedTogetherAreOneDeploymentOnTheMotherShip()
    {
        var s = new NewsState();
        double launch = 500000, ut = launch + 3000;
        var eng = Launched(s, launch);
        for (int i = 0; i < 4; i++)
            Assert(eng.NoteSeparation("m", "Delta 10", 6, Sat("k" + i, "Delta 10 Relay " + (i + 1)), false, ut + i * 3) == "deployed", "a relay with its own probe core is a deployment");
        Assert(eng.NoteSeparation("m", "Delta 10", 6, Sat("junk", "Delta 10 Debris", "Debris", false), false, ut + 10) == "debris", "a spent stage is not");
        Assert(eng.PendingDeployments == 1 && !s.Stories.SelectMany(x => x.Events).Any(e => e.Type == EventTypes.Deployment), "nothing is told while craft are still coming off");
        eng.FlushDeployments(ut + 12);
        Assert(eng.PendingDeployments == 1, "still inside the settle time of the last release");
        eng.FlushDeployments(ut + 30);
        var evs = s.Stories.SelectMany(x => x.Events).Where(e => e.Type == EventTypes.Deployment).ToList();
        Assert(evs.Count == 1 && evs[0].VesselId == "m" && evs[0].VesselName == "Delta 10", "one event, on the mother ship");
        string told = PromptBuilder.Describe(evs[0]);
        Assert(told.StartsWith("\"Delta 10\" released four relay satellites (\"Delta 10 Relay 1\", ") && told.Contains("into a 500 x 510 km orbit of Mun") && told.Contains("not staging debris"), "told plainly: " + told);
        Assert(evs[0].Title == "Delta 10 deploys four relay satellites at Mun", "headline for the offline writer: " + evs[0].Title);
        Assert(s.Stories.Count(x => x.VesselId == "m") == 1, "it joins the mission's story");
        Assert(!s.Tracked.ContainsKey("junk") && s.Tracked.Count == 5, "debris is not tracked; the four relays are");
        var k = s.Tracked["k2"];
        Assert(k.ParentId == "m" && k.Role == "relay satellite" && k.LaunchUT == launch && k.Flags.Contains("orbit:Mun"), "each relay is its own craft, linked to its parent");
        Assert(eng.OriginText(k) == "relay satellite released from \"Delta 10\"", eng.OriginText(k));

        // What a released craft does the same day belongs in the mother ship's story; the assistant and engineers know the family.
        eng.Ingest(new NewsEvent { Type = EventTypes.Landing, UT = ut + 4000, VesselId = "k2", VesselName = "Delta 10 Relay 3", Body = "Mun" });
        Assert(s.Stories.Count == 1 && s.Stories[0].Events.Count == 3, "no second story for the relay");
        // A new launch under a released craft's id, or an event long after the release, starts its own story.
        eng.Ingest(new NewsEvent { Type = EventTypes.Launch, UT = ut + 4100, VesselId = "k3", VesselName = "Delta 10 Relay 4", Body = "Kerbin" });
        eng.Ingest(new NewsEvent { Type = EventTypes.Landing, UT = ut + 3 * 21600, VesselId = "k1", VesselName = "Delta 10 Relay 2", Body = "Mun" });
        Assert(s.Stories.Count == 3 && s.Stories[0].Events.Count == 3, "separate flights are never folded into the mother ship's story");
        s.Stories.RemoveRange(1, 2);
        string brief = eng.ProgramBrief(ut + 5000);
        Assert(brief.Contains("released four relay satellites") && brief.Contains("CRAFT RELEASED FROM A MOTHER SHIP") && brief.Contains("CRAFT (newest launch first): Delta 10 - "), "the assistant is told: " + brief);
        Assert(!brief.Contains("Delta 10 Relay 1 - still flying"), "relays are listed under their mother ship, not one by one");
        Assert(eng.ReleasedCraftText().Contains("\"Delta 10\" released four relay satellites into a 500 x 510 km orbit of Mun"), eng.ReleasedCraftText());
        string prompt = PromptBuilder.User(s.Stories[0], CoveragePlan.For(s.Stories[0]), s, new WorldDigest(), new SimpleClock(21600), ut + 5000);
        Assert(prompt.Contains("CRAFT THIS VESSEL HAS RELEASED") && prompt.Contains("\"Delta 10 Relay 4\" (relay satellite)"), "the press is told which craft came off");

        // A second batch half an orbit later is a second event; a save in between loses nothing.
        eng.NoteSeparation("m", "Delta 10", 5, Sat("k9", "Delta 10 Relay 5"), false, ut + 9000);
        eng.FlushDeployments(ut + 9001, true);
        Assert(s.Stories.SelectMany(x => x.Events).Count(e => e.Type == EventTypes.Deployment) == 2, "forced out when the game saves");
        var d = new DataNode("X"); s.Save(d);
        var back = NewsState.Load(d).Tracked["k9"];
        Assert(back.ParentId == "m" && back.ParentName == "Delta 10" && back.Role == "relay satellite" && back.ReleasedWhere.Contains("orbit of Mun") && Math.Abs(back.ReleasedUT - (ut + 9000)) < 1, "the link is in the save");
    }

    public static void TestBreakUpAndSilenceAndUndocking()
    {
        var s = new NewsState();
        double launch = 500000, ut = launch + 200;
        var eng = Launched(s, launch);
        // A payload torn off in a break-up is not a deployment and is not tracked; flight operations note it.
        Assert(eng.NoteSeparation("m", "Delta 10", 20, Sat("p", "Delta 10 Probe", "Probe"), true, ut) == "broke", "broke away");
        eng.NoteSeparation("m", "Delta 10", 20, Sat("j", "Delta 10 Debris", "Debris", false), true, ut + 1);
        eng.FlushDeployments(ut + 100);
        Assert(!s.Tracked.ContainsKey("p") && !s.Stories.SelectMany(x => x.Events).Any(e => e.Type == EventTypes.Deployment), "no deployment story from a break-up");
        string brief = eng.ProgramBrief(ut + 300);
        Assert(brief.Contains("\"Delta 10\" came apart: 2 pieces broke away, including \"Delta 10 Probe\" (probe)") && brief.Contains("not a planned release"), brief);

        // A silent mother ship: her satellites are silent too, and only a split seen in low Kerbin orbit is public.
        eng.TrackLaunch("q", new CraftSnapshot { VesselName = "Quiet One" }, launch);
        s.SetSilent("q", true);
        var far = Sat("q1", "Quiet One Relay");
        eng.NoteSeparation("q", "Quiet One", 5, far, false, ut);
        eng.FlushDeployments(ut + 100);
        Assert(s.IsSilent("q1") && !s.Stories.SelectMany(x => x.Events).Any(e => e.VesselId == "q"), "a release at the Mun stays secret");
        var near = Sat("q2", "Quiet One Relay"); near.Body = "Kerbin";
        eng.NoteSeparation("q", "Quiet One", 5, near, false, ut + 200);
        eng.FlushDeployments(ut + 400);
        var seen = s.Stories.SelectMany(x => x.Events).First(e => e.VesselId == "q");
        Assert(NewsEngine.VisibleFromGround(seen) && PromptBuilder.DescribeSilent(seen).Contains("new objects now share its orbit"), "trackers notice new objects over Kerbin");

        // A crewed lander leaving through a docking port reads as an undocking.
        var lander = Sat("l", "Mun Hopper", "Lander"); lander.Undocked = true; lander.Relay = false; lander.Crew.Add("Jebediah Kerman");
        eng.NoteSeparation("m", "Delta 10", 20, lander, false, ut + 500, new List<string> { "Valentina Kerman" });
        eng.FlushDeployments(ut + 600);
        var un = s.Stories.SelectMany(x => x.Events).Last(e => e.Type == EventTypes.Deployment && e.VesselId == "m");
        Assert(un.Detail.StartsWith("undocked one crewed lander (\"Mun Hopper\"), which left ") && un.Title.StartsWith("One crewed lander undocks from Delta 10") && un.Crew.Contains("Valentina Kerman"), un.Detail + " / " + un.Title);

        // The small piece keeps the name while the big stage leaves: told as a separation from the carrier.
        var stage = Sat("c", "Delta 10 Probe", "Probe"); stage.MassTons = 30; stage.Relay = false;
        eng.NoteSeparation("m", "Delta 10", 2, stage, false, ut + 5000);
        eng.FlushDeployments(ut + 5100);
        Assert(s.Stories.SelectMany(x => x.Events).Last(e => e.Type == EventTypes.Deployment && e.VesselId == "m").Detail.StartsWith("separated from its carrier, \"Delta 10 Probe\""), "carrier wording");
        Assert(Deployments.KindOf("Probe", false, false, 0) == "debris" && Deployments.KindOf("Ship", true, true, 0) == "relay satellite" && Deployments.KindsText(new[] { "probe", "relay satellite", "relay satellite" }) == "two relay satellites and one probe", "kinds");
    }

    public static void TestCraftAlreadyInTheSaveJoinTheListUnderTheirMotherShip()
    {
        // David's save: seven relays released before this was built; only the two he had switched to were ever registered.
        var s = new NewsState();
        var eng = Launched(s, 580000);
        s.Tracked["m"].Craft.VesselName = "Delta 10 relay sat setup";
        for (int i = 0; i < 5; i++)
            Assert(eng.AdoptCraft("r" + i, new CraftSnapshot { VesselName = "Delta 10 relay sat setup Relay", VesselType = "Relay" }, 0, "relay satellite"), "added");
        Assert(!eng.AdoptCraft("r1", new CraftSnapshot { VesselName = "x" }, 0, ""), "never twice");
        Assert(eng.AdoptCraft("old", new CraftSnapshot { VesselName = "Minmus Station", VesselType = "Station" }, 1000, "station module"), "a craft from before the mod joins too");
        Assert(s.Tracked["r3"].ParentId == "m" && s.Tracked["r3"].LaunchUT == 580000 && s.Tracked["old"].ParentId == "", "the game's own naming links a relay to its mother ship");
        var sites = new KerbalNews.Web.Sites(eng, f => "{{#vessels}}[{{name}}|{{origin}}]{{/vessels}}");
        sites.ActiveVesselId = () => null;
        sites.VesselExists = id => true;
        string page = sites.Render("telemetry.kb").Html;
        Assert(System.Text.RegularExpressions.Regex.Matches(page, "relay satellite released from Delta 10 relay sat setup").Count == 5 && page.Contains("[Minmus Station|]"), "the telemetry page lists all of them: " + page);
        Assert(!s.Stories.SelectMany(x => x.Events).Any(e => e.Type == EventTypes.Deployment), "and no news is made up for them");
    }

    public static void TestRenamedCraftIsFollowedFromThenOn()
    {
        var s = new NewsState();
        double launch = 500000, ut = launch + 3000;
        var eng = Launched(s, launch);
        // An earlier flight of the mother ship is already in print and in Kerbopedia.
        var old = new Article { Id = "a1", Outlet = "herald", Headline = "Delta 10 lifts off", Body = "Delta 10 left the pad.", PublishedUT = launch + 10, StoryId = s.Stories[0].Id };
        s.Articles.Add(old);
        for (int i = 0; i < 2; i++) eng.NoteSeparation("m", "Delta 10", 6, Sat("k" + i), false, ut + i);
        eng.FlushDeployments(ut + 60);
        var dep = s.Stories.SelectMany(x => x.Events).First(e => e.Type == EventTypes.Deployment);
        Assert(dep.Detail.Contains("each named \"Delta 10 Relay\""), dep.Detail);

        // He renames one relay: the story still to be written uses the new name.
        Assert(eng.RenameCraft("k1", "Mun Relay Bravo", "Relay", "relay satellite", ut + 100), "renamed");
        Assert(dep.Detail.Contains("(\"Delta 10 Relay\", \"Mun Relay Bravo\")"), "the unwritten deployment story follows: " + dep.Detail);
        Assert(s.Tracked["k1"].Name == "Mun Relay Bravo" && s.Tracked["k1"].Craft.FormerName == "Delta 10 Relay" && s.Tracked["k0"].Name == "Delta 10 Relay", "only that craft");
        Assert(!eng.RenameCraft("k1", "Mun Relay Bravo", "Relay", "relay satellite", ut + 101) && !eng.RenameCraft("nobody", "X", "", "", ut), "same name or unknown craft: nothing happens");

        // Then the mother ship, which has a Kerbopedia page and a printed article.
        var page = new WikiPage { Slug = "delta_10", Kind = "craft", Title = "Delta 10", Lead = "Delta 10 is a carrier.", Facts = { "Year 1: Delta 10 launched" } };
        page.Flights.Add(new WikiFlight { VesselId = "m", VesselName = "Delta 10" });
        s.Wiki["delta_10"] = page;
        s.Wiki["mun"] = new WikiPage { Slug = "mun", Kind = "place", Title = "Mun", Facts = { "Year 1: Delta 10 arrived at Mun and released Delta 10 Relay" } };
        s.OpsNotes.Add(new OpsNote { UT = ut, Kind = "parts", Vessel = "Delta 10", Count = 1 });
        Assert(eng.RenameCraft("m", "Munlink Carrier", "Ship", "spacecraft", ut + 200), "renamed");
        Assert(old.Headline == "Delta 10 lifts off" && old.Body.Contains("Delta 10"), "what is already printed stays as printed");
        Assert(dep.VesselName == "Munlink Carrier" && s.Stories[0].Events.All(e => e.VesselName == "Munlink Carrier"), "unpublished events follow");
        Assert(s.Tracked["k0"].ParentName == "Munlink Carrier" && eng.OriginText(s.Tracked["k0"]).Contains("Munlink Carrier") && s.OpsNotes[0].Vessel == "Munlink Carrier", "children and notes follow");
        Assert(!s.Wiki.ContainsKey("delta_10") && s.Wiki["munlink_carrier"] == page && page.Title == "Munlink Carrier" && page.Lead == "Munlink Carrier is a carrier.", "Kerbopedia moves the page");
        Assert(page.Facts.Any(f => f.Contains("renamed \"Delta 10\" to \"Munlink Carrier\"")) && page.Flights[0].VesselName == "Munlink Carrier" && s.Wiki["mun"].Facts[0] == "Year 1: Munlink Carrier arrived at Mun and released Delta 10 Relay", "with the rename on record, and other pages follow");
        Assert(eng.WikiGet("Delta 10") == page && eng.WikiGet("delta_10") == page, "the old name still finds it");
        Assert(PromptBuilder.CraftText(s.Tracked["m"].Craft).Contains("earlier coverage called it \"Delta 10\""), "later stories can connect the two names");
        Assert(eng.ProgramBrief(ut + 300).Contains("Munlink Carrier (renamed; was \"Delta 10\")"), "the assistant knows");
        var d = new DataNode("X"); s.Save(d);
        var back = NewsState.Load(d);
        Assert(back.Tracked["m"].Craft.FormerName == "Delta 10" && back.Wiki["munlink_carrier"].Former.Contains("Delta 10"), "saved");

        // Two relays share a page; renaming one moves only its flight.
        var shared = new WikiPage { Slug = "delta_10_relay", Kind = "craft", Title = "Delta 10 Relay" };
        shared.Flights.Add(new WikiFlight { VesselId = "k0", VesselName = "Delta 10 Relay" });
        shared.Flights.Add(new WikiFlight { VesselId = "k9", VesselName = "Delta 10 Relay" });
        s.Wiki["delta_10_relay"] = shared;
        eng.RenameCraft("k0", "Mun Relay Alpha", "Relay", "relay satellite", ut + 400);
        Assert(s.Wiki.ContainsKey("delta_10_relay") && shared.Flights.Count == 1 && s.Wiki["mun_relay_alpha"].Flights.Single().VesselId == "k0", "a shared page is split, not moved");
    }
}
