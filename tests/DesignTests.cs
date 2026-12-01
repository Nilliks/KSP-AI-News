using System;
using System.Collections.Generic;
using System.Linq;
using KerbalNews;

/// <summary>The assistant's view of craft saved in the VAB: the list, loose names, and what changed between saves.</summary>
public static class DesignTests
{
    static void Assert(bool c, string m) { if (!c) throw new Exception("Assertion failed: " + m); }

    static HttpResult Reply(string text)
    {
        var resp = new Dictionary<string, object> { { "content", new List<object> { new Dictionary<string, object> { { "type", "text" }, { "text", text } } } } };
        return new HttpResult { Status = 200, Body = Json.Write(resp) };
    }

    static EngSnapshot Craft(string name, int drills, int tanks, bool legs)
    {
        var sheet = new CraftSheet();
        Action<string, int, double, string, double> add = (title, stage, mass, res, max) =>
        {
            var p = new CraftPart { Name = title.Replace(" ", ""), Title = title, Stage = stage, Parent = sheet.Parts.Count == 0 ? -1 : 0, DryMass = mass, Cost = 500 };
            if (res != "") p.Res.Add(new CraftRes { Name = res, Amount = max, Max = max });
            sheet.Parts.Add(p);
        };
        add("Probodobodyne OKTO", 0, 0.1, "ElectricCharge", 10);
        for (int i = 0; i < drills; i++) add("Drill-O-Matic Junior", 0, 0.25, "", 0);
        for (int i = 0; i < tanks; i++) add("FL-T400 Fuel Tank", 1, 0.25, "LiquidFuel", 180);
        if (legs) for (int i = 0; i < 4; i++) add("LT-1 Landing Struts", 0, 0.05, "", 0);
        sheet.Root = 0;
        sheet.Prepare();
        return new EngSnapshot { Scene = "vab", Vessel = name, Sheet = sheet, Parts = sheet.Parts.Count, Mass = sheet.Parts.Sum(p => p.Mass) };
    }

    class Hangar
    {
        public Dictionary<string, EngSnapshot> Files = new Dictionary<string, EngSnapshot>();
        public Dictionary<string, long> Saved = new Dictionary<string, long>();
        public int Reads;
        long clock = 1000;
        public void Save(string name, EngSnapshot s) { Files[name] = s; Saved[name] = ++clock; }
        public void Hook(NewsEngine eng)
        {
            eng.EngineeringSaved = () => Saved.OrderByDescending(x => x.Value).Select(x => new[] { x.Key, "VAB", "/ships/" + x.Key + ".craft", x.Value.ToString() }).ToList();
            eng.EngineeringLoadSaved = path => { Reads++; return Files[path.Substring(7, path.Length - 13)]; };
        }
    }

    public static void TestLooseCraftNamesMatch()
    {
        Assert(NewsEngine.NameMatch("the driller", "Ligdon 2 Test Driller") > 0.45, "the driller");
        Assert(NewsEngine.NameMatch("test dilling mission", "Ligdon 2 Test Driller") > 0.45, "a typo and a different ending still match");
        Assert(NewsEngine.NameMatch("the new saved craft", "Ligdon 2 Test Driller") == 0, "filler words match nothing");
        Assert(NewsEngine.NameMatch("relay", "Ligdon 2 Test Driller") == 0, "another craft does not match");
        Assert(NewsEngine.NameMatch("Delta 10", "Delta 9") < NewsEngine.NameMatch("Delta 10", "Delta 10"), "numbers are not treated as typos");
        Assert(NewsEngine.NameMatch("test driller", "Test Driller") > NewsEngine.NameMatch("test driller", "Ligdon 1 Test Driller Mk2"), "the closer name wins");
    }

    public static void TestAssistantSeesSavedCraftAndWhatChanged()
    {
        var s = new NewsState();
        var hangar = new Hangar();
        hangar.Save("Kerbal X", Craft("Kerbal X", 0, 6, false));
        hangar.Save("Ligdon Test Driller", Craft("Ligdon Test Driller", 2, 2, false));
        var eng = new NewsEngine(s, CoreTests.OnlineSettings(), new CoreTests.FakeTransport(), new SimpleClock(21600));
        hangar.Hook(eng);
        // The launched driller is on the registry under a slightly different name.
        s.Tracked["v1"] = new TrackedVessel { VesselId = "v1", LaunchUT = 50, Craft = new CraftSnapshot { VesselName = "Ligdon 1 test driller", Parts = 5, MassTons = 1.4, Stages = 2, DeltaV = 900, Engines = "1 x Terrier" }, History = new List<string> { "destroyed on the Mun" } };

        // A scene loads: every file is read once, one per call, and the versions settle.
        Assert(eng.DesignsScan(100, 0) == 2 && hangar.Reads == 0, "a count costs no reads");
        Assert(eng.DesignsScan(100, 1) == 1 && eng.DesignsScan(100, 1) == 0 && hangar.Reads == 2, "one file per call");
        eng.DesignsSettle();
        Assert(eng.DesignsScan(100, 5) == 0 && hangar.Reads == 2, "unchanged files are not read again");
        Assert(s.Designs["VAB/Ligdon Test Driller"].Before == null, "no earlier version yet");

        // The director reworks the driller in the VAB, saving twice in one visit.
        hangar.Save("Ligdon Test Driller", Craft("Ligdon Test Driller", 3, 2, true));
        eng.DesignsScan(200, 5);
        hangar.Save("Ligdon Test Driller", Craft("Ligdon Test Driller", 4, 3, true));
        eng.DesignsScan(200, 5);
        var rec = s.Designs["VAB/Ligdon Test Driller"];
        Assert(rec.Before != null && rec.Before.Parts == 5 && rec.Now.Parts == 12, "two saves in one visit are one new version against the one before the visit: " + (rec.Before == null ? "none" : rec.Before.Parts + " -> " + rec.Now.Parts));
        string diff = NewsEngine.DesignDiff(rec.Before, rec.Now);
        Assert(diff.Contains("Added: 4 x LT-1 Landing Struts") && diff.Contains("Drill-O-Matic Junior 2 -> 4") && diff.Contains("FL-T400 Fuel Tank 2 -> 3") && diff.Contains("LiquidFuel 360 -> 540") && diff.Contains("parts 5 -> 12"), "the diff names parts, counts, tanks and numbers: " + diff);

        // It survives the save file, and a reload does not read anything again.
        var node = new DataNode("KERBALNEWS"); s.Save(node);
        var s2 = NewsState.Load(node);
        Assert(s2.Designs.Count == 2 && s2.Designs["VAB/Ligdon Test Driller"].Before.Parts == 5 && s2.Designs["VAB/Ligdon Test Driller"].Now.Sig == rec.Now.Sig, "versions are kept in the save");

        // Petra: the newest save is in every request, and a loose, misspelt name finds the craft.
        var replies = new Queue<string>();
        replies.Enqueue("{\"lookups\":[{\"cmd\":\"designs\",\"args\":{\"craft\":\"test dilling mission\"}}],\"actions\":[],\"reply\":\"\"}");
        replies.Enqueue("{\"lookups\":[],\"actions\":[],\"reply\":\"Two more drills, a third tank and landing struts.\"}");
        var users = new List<string>();
        var t = new CoreTests.FakeTransport { Responder = r =>
        {
            if (!r.Body.Contains("personal assistant")) return CoreTests.AnthropicReply(r);
            users.Add(r.Body);
            return Reply(replies.Count > 0 ? replies.Dequeue() : "{\"reply\":\"ok\"}");
        } };
        var eng2 = new NewsEngine(s2, CoreTests.OnlineSettings(), t, new SimpleClock(21600));
        hangar.Hook(eng2);
        int before = hangar.Reads;
        Assert(eng2.AssistantSend("can you see what updats we did to the test dilling mission?", 300), "sent");
        Assert(users.Count == 2, "one lookup step and one answer, got " + users.Count);
        Assert(hangar.Reads == before, "nothing changed on disk, so no file was read for this");
        Assert(users[0].Contains("MOST RECENTLY SAVED CRAFT FILES") && users[0].Contains("Ligdon Test Driller") && users[0].Contains("designs {craft?}"), "the first request names the newest saves and the lookup");
        Assert(users[0].IndexOf("Ligdon Test Driller", users[0].IndexOf("MOST RECENTLY SAVED")) < users[0].IndexOf("Kerbal X", users[0].IndexOf("MOST RECENTLY SAVED")), "the newest save leads");
        string u = users[1];
        Assert(u.Contains("SAVED CRAFT \\\"Ligdon Test Driller\\\"") && u.Contains("CHANGES FROM THE PREVIOUS SAVED VERSION") && u.Contains("Added: 4 x LT-1 Landing Struts"), "the lookup result carries the changes");
        Assert(u.Contains("LAST LAUNCH UNDER A MATCHING NAME: \\\"Ligdon 1 test driller\\\"") && u.Contains("destroyed on the Mun") && u.Contains("+7 parts"), "and the comparison with the craft that flew");
        Assert(s2.AssistantChat.Last().Text.Contains("landing struts"), "she answers");

        // With no name the newest save is given in full; an unknown name gets the list.
        string newest = (string)typeof(NewsEngine).GetMethod("DesignsLookup", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).Invoke(eng2, new object[] { "", 300.0 });
        Assert(newest.Contains("SAVED CRAFT, most recently saved first (2)") && newest.Contains("SAVED CRAFT \"Ligdon Test Driller\""), "no name: the newest in full: " + newest);
        string none = (string)typeof(NewsEngine).GetMethod("DesignsLookup", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).Invoke(eng2, new object[] { "space plane", 300.0 });
        Assert(none.Contains("No saved craft has a name like") && none.Contains("- Kerbal X") && !none.Contains("Now:"), "unknown name: the list only");

        // A first save under a new name is compared with the similar saved craft it grew from.
        hangar.Save("Ligdon Test Driller 2", Craft("Ligdon Test Driller 2", 4, 4, true));
        string fresh = (string)typeof(NewsEngine).GetMethod("DesignsLookup", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).Invoke(eng2, new object[] { "", 400.0 });
        Assert(fresh.Contains("SAVED CRAFT \"Ligdon Test Driller 2\"") && fresh.Contains("No earlier saved version") && fresh.Contains("COMPARED WITH THE SAVED CRAFT \"Ligdon Test Driller\"") && fresh.Contains("FL-T400 Fuel Tank 3 -> 4"), "a new file is compared with its sibling: " + fresh);

        // A deleted file is forgotten.
        hangar.Saved.Remove("Kerbal X");
        eng2.DesignsScan(500, 1);
        Assert(!s2.Designs.ContainsKey("VAB/Kerbal X"), "deleted craft are dropped");

        // With the AI off the same lookup answers a typed command.
        var off = CoreTests.OnlineSettings(); off.OfflineMode = true;
        var eng3 = new NewsEngine(s2, off, new CoreTests.FakeTransport(), new SimpleClock(21600));
        hangar.Hook(eng3);
        eng3.AssistantSend("designs driller", 600);
        Assert(s2.AssistantChat.Last().Text.Contains("SAVED CRAFT \"Ligdon Test Driller"), "works offline: " + s2.AssistantChat.Last().Text);
    }
}
