using System;
using System.Collections.Generic;
using System.Linq;
using KerbalNews;
using KerbalNews.Web;

/// <summary>Work orders: the team proposes changes from a fixed menu, the workshop checks them against the craft, the director applies.</summary>
public static class WorkOrderTests
{
    static void Assert(bool c, string m) { if (!c) throw new Exception("Assertion failed: " + m); }

    static HttpResult Reply(string text)
    {
        var resp = new Dictionary<string, object> { { "content", new List<object> { new Dictionary<string, object> { { "type", "text" }, { "text", text } } } } };
        return new HttpResult { Status = 200, Body = Json.Write(resp) };
    }
    static CraftAction Act(string name, string label, string groups = "") { return new CraftAction { Module = "ModuleLight", Name = name, Label = label, Groups = groups }; }

    /// <summary>A small rocket: core, tank, upper engine (stage 0), decoupler (1), fairing (2), two boosters with decouplers (3) and engines (4), four lights.</summary>
    public static EngSnapshot Rocket()
    {
        var snap = EngineeringToolsTests.Craft();
        var s = snap.Sheet;
        Func<string, string, int, string, CraftPart> add = (name, title, stage, kind) =>
        {
            var p = EngineeringToolsTests.Part(name, title, 0.1, 100); p.Stage = stage;
            if (kind != "") p.Modules.Add(new CraftModule { Name = "Module" + kind, Kind = kind, Staged = true });
            s.Parts.Add(p); return p;
        };
        add("decoupler1", "TD-12 Decoupler", 1, "decoupler");
        add("fairing", "AE-FF2 Fairing", 2, "fairing");
        for (int i = 0; i < 2; i++) { add("radialDecoupler", "TT-38K Radial Decoupler", 3, "decoupler"); add("solidBooster", "RT-10 Hammer", 4, "engine"); }
        for (int i = 0; i < 4; i++)
        {
            var l = add("spotLight1", "Illuminator Mk1", -1, "");
            l.Actions.Add(Act("ToggleLightAction", "Toggle Light", "Light")); l.Actions.Add(Act("LightOnAction", "Turn Light On")); l.Actions.Add(Act("LightOffAction", "Turn Light Off"));
        }
        s.Prepare();
        snap.Parts = s.Parts.Count; snap.Vessel = "Delta 10"; snap.VesselId = "";
        return snap;
    }

    public static void TestAWorkOrderIsCheckedAgainstTheCraft()
    {
        var snap = Rocket();
        var json = Json.Parse("{\"title\":\"Fairing and lights\",\"steps\":[" +
            "{\"do\":\"stage\",\"part\":\"AE-FF2 Fairing\",\"to\":3,\"new\":true}," +
            "{\"do\":\"group\",\"part\":\"illuminator mk1\",\"action\":\"turn light on\",\"group\":\"3\"}," +
            "{\"do\":\"group\",\"part\":\"Illuminator Mk1\",\"action\":\"Toggle Light\",\"group\":\"lights\",\"remove\":true}," +
            "{\"do\":\"stage\",\"part\":\"Mainsail\",\"to\":1}," +
            "{\"do\":\"stage\",\"part\":\"RT-10 Hammer\",\"to\":9}," +
            "{\"do\":\"group\",\"part\":\"Illuminator Mk1\",\"action\":\"Explode\",\"group\":\"1\"}," +
            "{\"do\":\"weld\",\"part\":\"RT-10 Hammer\"}," +
            "{\"do\":\"group\",\"part\":\"Illuminator Mk1\",\"action\":\"Toggle Light\",\"group\":\"abort\"}]}");
        var o = WorkOrders.Parse(json, snap.Sheet, snap.Vessel, "", "vab", 100);
        Assert(o != null && o.Steps.Count == 8 && o.PartCount == snap.Sheet.Parts.Count, "every step is read");
        Assert(o.Steps[0].Ok && o.Steps[0].Parts.Count == 1 && o.Steps[0].Text == "Move AE-FF2 Fairing from stage 2 to a new stage 3" && o.Steps[0].Detail.Contains("moves up by one"), "a move to a new stage: " + o.Steps[0].Text + " / " + o.Steps[0].Detail + o.Steps[0].Problem);
        Assert(o.Steps[1].Ok && o.Steps[1].Parts.Count == 4 && o.Steps[1].Text == "Put \"Turn Light On\" on 4× Illuminator Mk1 on action group 3 (key 3)" && o.Steps[1].Arg("actionname") == "LightOnAction", "an action goes on a key, the name is tidied to the game's own: " + o.Steps[1].Text);
        Assert(o.Steps[2].Ok && o.Steps[2].Text.StartsWith("Take \"Toggle Light\" on 4× Illuminator Mk1 off the Lights key"), "an action comes off a key: " + o.Steps[2].Text + o.Steps[2].Problem);
        Assert(!o.Steps[3].Ok && o.Steps[3].Problem.Contains("no part called \"Mainsail\""), "a part that is not there is refused");
        Assert(!o.Steps[4].Ok && o.Steps[4].Problem.Contains("stage 9 does not exist"), "a stage that is not there is refused: " + o.Steps[4].Problem);
        Assert(!o.Steps[5].Ok && o.Steps[5].Problem.Contains("no action called \"Explode\"") && o.Steps[5].Problem.Contains("Toggle Light"), "an action the part lacks is refused, with what it has: " + o.Steps[5].Problem);
        Assert(!o.Steps[6].Ok && o.Steps[6].Problem.Contains("not a change the workshop can make"), "only the menu is allowed");
        Assert(o.Steps[7].Ok && o.Steps[7].Flag, "an action on Abort is marked");
        Assert(o.Doable == 4, "four of eight can be done");

        // Narrowing by stage, and a loose name that fits two kinds of part.
        var one = new WorkStep { Do = "stage" }; one.Args["part"] = "Decoupler"; one.Args["to"] = "0";
        WorkOrders.Check(one, snap.Sheet);
        Assert(!one.Ok && one.Problem.Contains("fits more than one part"), "a loose name is not guessed: " + one.Problem);
        Assert(WorkOrders.GroupName("AG7") == "Custom07" && WorkOrders.GroupName("action group 10") == "Custom10" && WorkOrders.GroupName("Gear") == "Gear" && WorkOrders.GroupName("11") == "", "group names");
        Assert(WorkOrders.Wanted("program the lights to come on") && WorkOrders.Wanted("can you move the fairing to its own stage") && !WorkOrders.Wanted("how much delta-v do I have?"), "the menu is only sent for a change");
        string book = WorkOrders.Handbook(snap.Sheet);
        Assert(book.Contains("Illuminator Mk1 ×4: Toggle Light [Light], Turn Light On") && book.Contains("TT-38K Radial Decoupler ×2, stage 3") && !book.Contains("OX-STAT"), "the handbook lists staged parts and parts with actions: " + book);

        var n = new DataNode("W"); o.Save(n);
        var back = WorkOrder.Load(n);
        Assert(back.Steps.Count == 8 && back.Steps[1].Parts.Count == 4 && back.Steps[1].Arg("group") == "3" && back.Steps[3].Problem == o.Steps[3].Problem && back.Steps[7].Flag, "an order survives a save");
    }

    public static void TestPartSettingsAreKeptInsideTheirRange()
    {
        var snap = Rocket();
        foreach (var p in snap.Sheet.Parts.Where(x => x.Title == "RT-10 Hammer"))
        {
            p.Settings.Add(new CraftSetting { Module = "ModuleEngines", Name = "thrustPercentage", Label = "Thrust Limiter", Kind = "range", Min = 0, Max = 100, Step = 0.5, Value = "100", Units = "%" });
            p.Settings.Add(new CraftSetting { Module = "ModuleGimbal", Name = "gimbalLock", Label = "Gimbal", Kind = "toggle", Value = "off" });
            p.Settings.Add(new CraftSetting { Module = "ModuleB9PartSwitch", Name = "currentSubtype", Label = "Nozzle", Kind = "option", Value = "Short", Options = new List<string> { "Short", "Vacuum bell" } });
        }
        Func<string, string, WorkStep> set = (setting, value) => { var st = new WorkStep { Do = "set" }; st.Args["part"] = "RT-10 Hammer"; st.Args["setting"] = setting; st.Args["value"] = value; WorkOrders.Check(st, snap.Sheet); return st; };
        var a = set("thrust limiter", "60.2%");
        Assert(a.Ok && a.Parts.Count == 2 && a.Text == "Set Thrust Limiter on 2× RT-10 Hammer to 60%" && a.Arg("field") == "thrustPercentage" && a.Arg("value") == "60" && a.Detail.Contains("Now 100% (range 0 to 100%)"), "a slider is set inside its range and on its step: " + a.Text + " / " + a.Detail + a.Problem);
        Assert(set("Thrust Limiter", "140").Problem.Contains("out of range") && set("Thrust Limiter", "full").Problem.Contains("takes a number") && set("Thrust Limiter", "100").Problem.Contains("already 100"), "out of range, not a number, and no change are refused");
        var b = set("gimbal", "ON");
        Assert(b.Ok && b.Arg("value") == "on" && b.Text == "Set Gimbal on 2× RT-10 Hammer to on" && set("Gimbal", "maybe").Problem.Contains("say on or off"), "a switch: " + b.Text + b.Problem);
        var c = set("Nozzle", "vacuum");
        Assert(c.Ok && c.Arg("value") == "Vacuum bell" && set("Nozzle", "Aerospike").Problem.Contains("can be Short, Vacuum bell"), "a choice: " + c.Text + c.Problem);
        Assert(set("Colour", "red").Problem.Contains("has no setting called \"Colour\" (it has: Thrust Limiter, Gimbal, Nozzle)"), "a setting the part lacks is refused with what it has");
        Assert(WorkOrders.Handbook(snap.Sheet).Contains("Settings: Thrust Limiter (0 to 100%, now 100), Gimbal (on/off, now off), Nozzle (Short|Vacuum bell, now Short)"), "the handbook lists the settings: " + WorkOrders.Handbook(snap.Sheet));
    }

    public static void TestSwitchersAndButtonsAreOnTheMenu()
    {
        var snap = Rocket();
        foreach (var p in snap.Sheet.Parts.Where(x => x.Title == "RT-10 Hammer"))
        {
            p.Settings.Add(new CraftSetting { Module = "ModuleEngines", Name = "thrustPercentage", Label = "Thrust Limiter", Kind = "range", Min = 0, Max = 100, Step = 0.5, Value = "100", Units = "%" });
            p.Settings.Add(new CraftSetting { Module = "@resource", Name = "SolidFuel.amount", Label = "Solid Fuel amount", Kind = "range", Min = 0, Max = 375, Value = "375" });
            p.Settings.Add(new CraftSetting { Module = "@resource", Name = "SolidFuel.flow", Label = "Solid Fuel flow", Kind = "toggle", Value = "on", Options = new List<string> { "Locked", "Flowing" } });
            p.Settings.Add(new CraftSetting { Module = "@kerbalism", Name = "0:0", Label = "Drill setup", Kind = "option", Value = "Water Extraction", Options = new List<string> { "Water Extraction", "Ore Extraction", "Platinoid Regolith Extraction" } });
            p.Buttons.Add(new CraftAction { Module = "ModuleEngines", Name = "Activate", Label = "Activate Engine" });
            p.Buttons.Add(new CraftAction { Module = "ModuleDecouple", Name = "ToggleStaging", Label = "Disable Staging" });
        }
        Func<string, string, WorkStep> set = (setting, value) => { var st = new WorkStep { Do = "set" }; st.Args["part"] = "RT-10 Hammer"; st.Args["setting"] = setting; st.Args["value"] = value; WorkOrders.Check(st, snap.Sheet); return st; };
        var a = set("drill setup", "platinoid regolith");
        Assert(a.Ok && a.Arg("module") == "@kerbalism" && a.Arg("field") == "0:0" && a.Arg("value") == "Platinoid Regolith Extraction" && a.Text == "Set Drill setup on 2× RT-10 Hammer to Platinoid Regolith Extraction" && a.Detail.Contains("Kerbalism reconfigures"), "a Kerbalism setup is a setting like any other: " + a.Text + " / " + a.Detail + a.Problem);
        Assert(set("drill", "Uraninite").Problem.Contains("can be Water Extraction, Ore Extraction, Platinoid Regolith Extraction"), "a setup the part does not offer is refused with what it does");
        var b = set("solid fuel amount", "200");
        Assert(b.Ok && b.Arg("module") == "@resource" && b.Arg("field") == "SolidFuel.amount" && b.Arg("value") == "200", "what a tank holds: " + b.Text + b.Problem);
        var c = set("Solid Fuel flow", "locked");
        Assert(c.Ok && c.Arg("value") == "off" && c.Text.Contains("(\"Locked\")"), "resource flow by the game's own word: " + c.Text + c.Problem);

        Func<string, WorkStep> press = button => { var st = new WorkStep { Do = "press" }; st.Args["part"] = "RT-10 Hammer"; st.Args["button"] = button; WorkOrders.Check(st, snap.Sheet); return st; };
        var d = press("disable staging");
        Assert(d.Ok && !d.Flag && d.Parts.Count == 2 && d.Arg("buttonname") == "ToggleStaging" && d.Arg("module") == "ModuleDecouple" && d.Text == "Press \"Disable Staging\" on 2× RT-10 Hammer" && d.Detail.Contains("cannot take a button press back"), "a button press: " + d.Text + " / " + d.Detail + d.Problem);
        Assert(press("Activate Engine").Flag, "a button that sets something off is marked");
        Assert(press("Explode").Problem.Contains("has no button called \"Explode\"") && press("Explode").Problem.Contains("Activate Engine, Disable Staging"), "a button the part lacks is refused with what it has: " + press("Explode").Problem);

        string book = WorkOrders.Handbook(snap.Sheet, 5200, "can you change the drill to extract Platinoid Regolith?");
        Assert(book.Contains("\"do\": \"press\"") && book.Contains("Settings: Drill setup (Water Extraction|Ore Extraction|Platinoid Regolith Extraction, now Water Extraction), Thrust Limiter") && book.Contains("Buttons: Activate Engine, Disable Staging"), "the handbook puts the setup the director asked about first and lists the buttons: " + book);
        Assert(WorkOrders.Wanted("can you change the drill to extract Platinoid Regolith?"), "the director's own drill request brings the menu");
    }

    public static void TestTheTeamRenamesCraftAcrossTheSave()
    {
        var st = new NewsState();
        var t = new CoreTests.FakeTransport();
        t.Responder = r => Reply("{\"replies\":[{\"who\":\"irma\",\"text\":\"Here is the work order.\"}],\"learned\":[\"Naming system: relays are named <body letter>R-<slot>, K for Kerbin, M for the Mun, slots counted from 1 in orbit order, for example KR-1.\"],\"order\":{\"title\":\"Relay names\",\"steps\":[" +
            "{\"do\":\"rename\",\"id\":1,\"to\":\"KR-1\"},{\"do\":\"rename\",\"id\":2,\"to\":\"KR-2\"},{\"do\":\"rename\",\"id\":3,\"to\":\"KR-2\"},{\"do\":\"rename\",\"craft\":\"Relay Sat\",\"to\":\"KR-9\"},{\"do\":\"rename\",\"craft\":\"Mun Lander\",\"to\":\"Mun Lander\"},{\"do\":\"rename\",\"id\":9,\"to\":\"X\"},{\"do\":\"stage\",\"part\":\"Decoupler\",\"to\":0}]}}");
        var eng = new NewsEngine(st, CoreTests.OnlineSettings(), t, new SimpleClock(100000));
        // At the space center: no craft on the bench, four craft in the save, three of them with the same name.
        var snap = new EngSnapshot { Scene = "spacecenter" };
        snap.Fleet.Add(new EngVessel { Id = "101", Name = "Relay Sat", Type = "relay", Where = "orbiting Kerbin, 2863 by 2863 km, inclined 0°" });
        snap.Fleet.Add(new EngVessel { Id = "102", Name = "Relay Sat", Type = "relay", Where = "orbiting Kerbin, 2863 by 2863 km, inclined 0°" });
        snap.Fleet.Add(new EngVessel { Id = "103", Name = "Relay Sat", Type = "relay", Where = "orbiting Kerbin, 2863 by 2863 km, inclined 0°" });
        snap.Fleet.Add(new EngVessel { Id = "104", Name = "Mun Lander", Type = "lander", Where = "landed on Mun" });
        eng.EngineeringData = () => snap;
        var names = snap.Fleet.ToDictionary(v => v.Id, v => v.Name);
        eng.EngineeringApply = wo => { foreach (var s in wo.Steps.Where(x => x.Ok)) { names[s.Arg("vesselid")] = s.Arg("to"); s.Result = "done"; } return true; };
        eng.EngineeringUndo = wo => true;
        Assert(WorkOrders.RenameWanted("hey rename all the relays to the agreed upon naming system") && !WorkOrders.RenameWanted("how much delta-v do I have?"), "the fleet list goes out when names are the subject");
        eng.EngSend("rename all the relays to the agreed upon naming system", 100000);
        Assert(t.Sent.Any(r => r.Body.Contains("RENAMING CRAFT") && r.Body.Contains("1. Relay Sat | relay | orbiting Kerbin") && r.Body.Contains("4. Mun Lander | lander | landed on Mun")), "the team is shown every craft with a number");
        var o = st.EngOrders.Single();
        Assert(o.Steps.Count == 7 && o.Steps[0].Ok && o.Steps[0].Text == "Rename \"Relay Sat\" to \"KR-1\"" && o.Steps[0].Arg("vesselid") == "101" && o.Steps[0].Detail.StartsWith("Relay, orbiting Kerbin"), "a craft is picked by its number and kept by the game's id: " + o.Steps[0].Text + " / " + o.Steps[0].Detail + o.Steps[0].Problem);
        Assert(o.Steps[1].Ok && o.Steps[1].Arg("vesselid") == "102", "the second relay");
        Assert(o.Steps[2].Problem.Contains("already gives another craft the name \"KR-2\""), "the same name twice in one order is refused: " + o.Steps[2].Problem);
        Assert(o.Steps[3].Problem.Contains("3 craft are called \"Relay Sat\""), "a name three craft share is not guessed: " + o.Steps[3].Problem);
        Assert(o.Steps[4].Problem.Contains("already called that") && o.Steps[5].Problem.Contains("no craft number 9"), "no change and a number off the list are refused");
        Assert(o.Steps[6].Problem.Contains("no craft on the bench"), "a craft change is refused where no craft is open: " + o.Steps[6].Problem);
        Assert(st.EngNotes.Any(n => n.Kind == "preference" && n.Text.StartsWith("Naming system:") && n.Text.EndsWith("KR-1.")), "the agreed naming system goes on file whole");
        Assert(eng.EngOrderApply(o.Id, 100001) || o.Status == "applied", "an order of names applies with no craft on the bench: " + o.Status);
        Assert(names["101"] == "KR-1" && names["102"] == "KR-2" && names["103"] == "Relay Sat" && st.EngChat.Last().Text.StartsWith("Done: 2 craft renamed."), "two renamed, the refused ones untouched: " + st.EngChat.Last().Text);
        eng.EngOrderUndo(o.Id, 100002);
        Assert(st.EngChat.Last().Text == "Undone: the old names are back.", "undo says what it did: " + st.EngChat.Last().Text);

        // Many craft in one order.
        var big = new EngSnapshot { Scene = "tracking" };
        for (int i = 0; i < 30; i++) big.Fleet.Add(new EngVessel { Id = (200 + i).ToString(), Name = "Probe", Type = "probe" });
        var steps = string.Join(",", Enumerable.Range(1, 30).Select(i => "{\"do\":\"rename\",\"id\":" + i + ",\"to\":\"P-" + i + "\"}").ToArray());
        var many = WorkOrders.Parse(Json.Parse("{\"title\":\"All\",\"steps\":[" + steps + "]}"), null, "", "", "tracking", 1, null, big);
        Assert(many != null && many.Steps.Count == 30 && many.Doable == 30, "thirty renames fit in one order");
    }

    public static void TestAYesToARenameOfferGetsTheFleetListAndNoFalseDone()
    {
        // The director's own conversation: a naming pattern typed bare, then the one-click "Yes, write the work order".
        var st = new NewsState();
        var t = new CoreTests.FakeTransport();
        t.Responder = r => Reply("{\"replies\":[{\"who\":\"irma\",\"text\":\"Shall I go ahead and write the workshop order to rename them to Mun Commsat-1 through Mun Commsat-6?\"}],\"ask\":{\"question\":\"Shall I write the work order?\",\"options\":[\"Yes, write the work order\",\"No\"]}}");
        var eng = new NewsEngine(st, CoreTests.OnlineSettings(), t, new SimpleClock(100000));
        var snap = new EngSnapshot { Scene = "tracking" };
        for (int i = 0; i < 7; i++) snap.Fleet.Add(new EngVessel { Id = (300 + i).ToString(), Name = "Delta 10 relay sat setup Relay", Type = "relay", Where = i == 0 ? "orbiting Kerbin" : "orbiting Mun" });
        eng.EngineeringData = () => snap;
        eng.EngSend("[Body] Commsat-[ID] (e.g. Mun Commsat-1)", 100000);
        // The model claims it is done and sends no order.
        t.Responder = r => Reply("{\"replies\":[{\"who\":\"irma\",\"text\":\"Work order submitted! The active relays have been renamed.\"}]}");
        eng.EngSend("Yes, write the work order", 100010);
        var sent = t.Sent.Last().Body;
        Assert(sent.Contains("RENAMING CRAFT") && sent.Contains("7. Delta 10 relay sat setup Relay"), "a bare yes still gets the fleet list, because the team's offer was about names");
        Assert(sent.Contains("NOTHING IS CHANGED UNTIL THE DIRECTOR PRESSES APPLY"), "the team is told it cannot claim a change");
        Assert(st.EngOrders.Count == 0 && st.EngChat.Last().Text.StartsWith("Correction: no work order came out of that answer"), "a claimed rename with no order is corrected: " + st.EngChat.Last().Text);
        // And when the order does come, no correction.
        t.Responder = r => Reply("{\"replies\":[{\"who\":\"irma\",\"text\":\"Here is the work order, press Apply.\"}],\"order\":{\"title\":\"Relay names\",\"steps\":[{\"do\":\"rename\",\"id\":1,\"to\":\"Kerbin Commsat-1\"},{\"do\":\"rename\",\"id\":2,\"to\":\"Mun Commsat-1\"}]}}");
        eng.EngSend("Yes, write the work order", 100020);
        Assert(st.EngOrders.Count == 1 && st.EngOrders[0].Doable == 2 && !st.EngChat.Last().Text.StartsWith("Correction"), "the order arrives as a card: " + st.EngChat.Last().Text);
    }

    public static void TestAProgramTurnsTheLightsOnBelowThreeHundredFeet()
    {
        var st = new NewsState();
        var t = new CoreTests.FakeTransport();
        t.Responder = r => Reply("{\"replies\":[{\"who\":\"irma\",\"text\":\"Here is the work order.\"}],\"order\":{\"title\":\"Landing lights\",\"steps\":[" +
            "{\"do\":\"program\",\"name\":\"Landing lights\",\"when\":[{\"reading\":\"radar altitude\",\"below\":300,\"unit\":\"ft\"}],\"then\":[{\"do\":\"group\",\"group\":\"lights\",\"state\":\"on\"}],\"otherwise\":[{\"do\":\"group\",\"group\":\"lights\",\"state\":\"off\"}]}," +
            "{\"do\":\"program\",\"name\":\"Drop\",\"when\":[{\"reading\":\"LiquidFuel\",\"below\":\"5%\"},{\"reading\":\"situation\",\"is\":\"flying\"}],\"then\":[{\"do\":\"stage\"},{\"do\":\"action\",\"part\":\"Illuminator Mk1\",\"action\":\"turn light off\"}],\"repeat\":false}," +
            "{\"do\":\"program\",\"name\":\"Bad\",\"when\":[{\"reading\":\"mood\",\"below\":3}],\"then\":[{\"do\":\"stage\"}]}]}}");
        var eng = new NewsEngine(st, CoreTests.OnlineSettings(), t, new SimpleClock(100000));
        var snap = Rocket();
        snap.Sheet.Parts[1].Res.Add(new CraftRes { Name = "LiquidFuel", Amount = 180, Max = 180 });
        eng.EngineeringData = () => snap;
        eng.EngineeringApply = wo => false;
        WorkLog.Recent.Clear();
        eng.EngSend("Program the lights to come on only when altitude hits 300ft", 100000);
        Assert(t.Sent.Any(r => r.Body.Contains("PROGRAMS. A work-order step can also set up a rule")), "the program menu was sent with the question");
        var o = st.EngOrders.Single();
        Assert(o.Steps[0].Ok && !o.Steps[0].Flag && o.Steps[0].Text == "Program \"Landing lights\": when height above the ground is below 91 m (300 ft): switch the Lights key (U) on. When that stops being true: switch the Lights key (U) off", "the rule in plain words, feet turned to metres: " + o.Steps[0].Text + o.Steps[0].Problem);
        Assert(o.Steps[0].Detail.StartsWith("Kept with this design"), "a program made in the builder goes with the design");
        Assert(o.Steps[1].Ok && o.Steps[1].Flag && o.Steps[1].Text.Contains("LiquidFuel is below 5% and the craft is flying: fire the next stage, \"Turn Light Off\" on 4× Illuminator Mk1 (once only)"), "a staging program is marked: " + o.Steps[1].Text + o.Steps[1].Problem);
        Assert(!o.Steps[2].Ok && o.Steps[2].Problem.Contains("\"mood\" is not a reading"), "an unknown reading is refused");
        eng.EngOrderApply(o.Id, 100000);
        Assert(st.EngPrograms.Count == 2 && st.EngPrograms.All(p => p.IsDesign && p.Craft == "Delta 10") && o.Steps[0].Result == "done", "applied programs are on file with the design");

        // On the pad the launched craft gets its own copies; they fire on the readings.
        var words = new Dictionary<string, string> { { "situation", "prelaunch" }, { "body", "Kerbin" } };
        Func<double, double, List<ProgFiring>> look = (radar, fuel) => eng.EngProgramsTick("77", "Delta 10", words["situation"] == "prelaunch", new Dictionary<string, double> { { "radar", radar }, { "res:LiquidFuel", fuel } }, words, 100010);
        Assert(eng.EngProgramsWanted("77", "Delta 10") && !eng.EngProgramsWanted("78", "Other"), "only a craft with programs is looked at");
        var f = look(12, 100);
        Assert(st.EngPrograms.Count == 4 && f.Count == 1 && f[0].Rising && f[0].Actions[0].Arg("group") == "Light" && f[0].Actions[0].Arg("state") == "on", "on the pad (below 300 ft) the lights come on at once");
        words["situation"] = "flying";
        Assert(look(60, 90).Count == 0, "nothing new while it still holds");
        Assert(look(92, 90).Count == 0, "just over the line it does not flicker");
        f = look(120, 90);
        Assert(f.Count == 1 && !f[0].Rising && f[0].Actions[0].Arg("state") == "off", "above 300 ft the lights go off");
        f = look(5000, 4);
        Assert(f.Count == 1 && f[0].Program.Name == "Drop" && f[0].Actions.Count == 2 && f[0].Actions[1].Arg("actionname") == "LightOffAction" && !f[0].Program.On, "the once-only program fires at 5% fuel and is finished");
        Assert(look(5000, 3).Count == 0, "and does not fire again");
        f = look(80, 3);
        Assert(f.Count == 1 && f[0].Rising && f[0].Program.Fired == 2, "coming back down, the lights come on again");
        string log = string.Join("\n", WorkLog.Recent.ToArray());
        Assert(log.Contains("ON FILE for the design \"Delta 10\"") && log.Contains("given to vessel 77") && log.Contains("FIRED at UT") && log.Contains("radar=12 (below 91.44)") && log.Contains("STOPPED HOLDING"), "the work log has the program's life: " + log);

        // The save keeps them; the page lists them; Undo takes the design's programs (and their copies) off file.
        var n = new DataNode("S"); st.Save(n);
        var back = NewsState.Load(n);
        Assert(back.EngPrograms.Count == 4 && back.EngPrograms.First(p => p.VesselId == "77" && p.Name == "Landing lights").Fired == 2 && back.EngProgramBound.Contains("77"), "programs survive a save");
        string dir = System.IO.Path.Combine(System.IO.Directory.GetCurrentDirectory(), "GameData/KerbalNews/Sites");
        var sites = new Sites(eng, rel => { var file = System.IO.Path.Combine(dir, rel); return System.IO.File.Exists(file) ? System.IO.File.ReadAllText(file) : null; });
        sites.Now = () => 100000;
        sites.Handle("action:eng-tab/programs", null);
        string page = sites.Render("engineering.kb").Html;
        Assert(page.Contains("Landing lights") && page.Contains("Starts on the next launch of this design") && page.Contains("can stage or throttle") && page.Contains("On other craft"), "the Programs tab lists them");
        sites.Handle("action:eng-prog-pause", null);
        Assert(!eng.EngProgramsWanted("77", "Delta 10") && look(500, 3).Count == 0, "Pause all stops everything");
        sites.Handle("action:eng-prog-pause", null);
        eng.EngOrderUndo(o.Id, 100020);
        Assert(st.EngPrograms.Count == 0 && o.Status == "undone", "Undo takes the programs off file: " + st.EngPrograms.Count);
    }

    public static void TestBurnsArePlannedInWordsAndRelaysAreSpaced()
    {
        var snap = Rocket();
        snap.Scene = "flight"; snap.Sheet.Flying = true; snap.VesselId = "9"; snap.HasOrbit = true; snap.Body = "Kerbin"; snap.BodyMu = 3.5316e12; snap.BodyRadius = 600000; snap.BodyAtmosphere = 70000; snap.BodySoi = 84159286;
        snap.ApA = 1000000; snap.PeA = 1000000; snap.Sma = 1600000; snap.Period = 2 * Math.PI * Math.Sqrt(Math.Pow(1600000, 3) / 3.5316e12); snap.Inclination = 0.2; snap.Situation = "orbiting Kerbin";
        snap.Modules["MechJebCore"] = 1;
        Func<string, WorkStep> node = json => { var o = WorkOrders.Parse(Json.Parse("{\"steps\":[" + json + "]}"), snap.Sheet, "Delta 10", "9", "flight", 0, null, snap); return o.Steps[0]; };
        var a = node("{\"do\":\"node\",\"type\":\"periapsis\",\"altitude\":\"80km\"}");
        Assert(a.Ok && a.Text == "Place a maneuver node: lower the periapsis to 80 km (now 1,000 km), burning at the next apoapsis" && a.Arg("altitude") == "80000" && a.Detail.Contains("Nothing fires"), "a periapsis change: " + a.Text + a.Problem);
        Assert(node("{\"do\":\"node\",\"type\":\"periapsis\",\"altitude\":\"30km\"}").Detail.Contains("inside Kerbin's atmosphere"), "a periapsis in the air is pointed out");
        var t = node("{\"do\":\"node\",\"type\":\"transfer\",\"target\":\"mun\",\"capture\":true}");
        Assert(t.Ok && t.Arg("op") == "OperationGeneric" && t.Text == "Place a maneuver node: transfer to Mun, burning at the next transfer window" && t.Detail.Contains("capture burn"), "a transfer to a moon: " + t.Text + t.Problem);
        var d = node("{\"do\":\"node\",\"type\":\"hohmann\",\"target\":\"Duna\"}");
        Assert(d.Ok && d.Arg("op") == "OperationInterplanetaryTransfer" && d.Detail.Contains("ejection burn only"), "a transfer to a planet is the ejection burn: " + d.Text + d.Problem);
        Assert(node("{\"do\":\"node\",\"type\":\"transfer\"}").Problem.Contains("no target") && node("{\"do\":\"node\",\"type\":\"warp\"}").Problem.Contains("not a kind of burn") && node("{\"do\":\"node\",\"type\":\"circularize\",\"at\":\"teatime\"}").Problem.Contains("not a time"), "nonsense is refused");
        var r = node("{\"do\":\"node\",\"type\":\"relays\",\"count\":4}");
        // Four relays at 1,000 km: the carrier's period is 5/4, so a = r (5/4)^(2/3) and the far end is 2a - r.
        double sma = 1600000 * Math.Pow(1.25, 2.0 / 3.0), far = 2 * sma - 1600000 - 600000;
        double dv = Math.Sqrt(3.5316e12 * (2 / 1600000.0 - 1 / sma)) - Math.Sqrt(3.5316e12 / 1600000.0);
        Assert(r.Ok && r.Arg("num") == "5" && r.Arg("den") == "4" && r.Text.Contains("5/4 resonant orbit") && r.Detail.Contains("burns " + dv.ToString("0") + " m/s prograde") && r.Detail.Contains((far / 1000).ToString("#,0.#") + " km") && r.Detail.Contains("clearing Kerbin's atmosphere"), "the relay plan: " + r.Text + " / " + r.Detail + r.Problem);
        Assert(node("{\"do\":\"node\",\"type\":\"relays\",\"count\":3,\"dive\":\"down\"}").Arg("num") == "2", "diving down uses (N-1)/N");
        snap.PeA = 200000; snap.Eccentricity = 0.3;
        Assert(node("{\"do\":\"node\",\"type\":\"relays\",\"count\":4}").Problem.Contains("not circular yet"), "relays need a circular orbit first");
        snap.Modules.Clear();
        Assert(node("{\"do\":\"node\",\"type\":\"circularize\"}").Problem.Contains("no MechJeb unit"), "no MechJeb, no node");
        Assert(WorkNodes.Handbook(snap).Contains("MANEUVER NODES") && WorkOrders.Wanted("plan a transfer to the Mun", true) && !WorkOrders.Wanted("what is a transfer window?", false), "the burn menu is sent in flight when a burn is asked for");
    }

    public static void TestSwapsMustBeLikeForLike()
    {
        var snap = Rocket();
        var catalog = new List<CraftPart>();
        var spark = EngineeringToolsTests.Part("spark", "48-7S Spark", 0.13, 240); spark.Modules.Add(EngineeringToolsTests.Engine(20, 320, 265)); catalog.Add(spark);
        var big = EngineeringToolsTests.Part("poodle", "RE-L10 Poodle", 1.75, 1300); big.Bulkhead = "size2"; big.Modules.Add(EngineeringToolsTests.Engine(250, 350, 90)); catalog.Add(big);
        var tank = EngineeringToolsTests.Part("tank2", "FL-T200 Fuel Tank", 0.125, 275); tank.Res.Add(new CraftRes { Name = "LiquidFuel", Amount = 90, Max = 90 }); catalog.Add(tank);
        Func<string, string, WorkStep> swap = (part, with) => { var st = new WorkStep { Do = "swap" }; st.Args["part"] = part; st.Args["with"] = with; WorkOrders.Check(st, snap.Sheet, null, null, () => catalog); return st; };
        var a = swap("LV-909 Terrier", "48-7s spark");
        Assert(a.Ok && a.Text == "Swap LV-909 Terrier for 48-7S Spark" && a.Arg("newname") == "spark" && a.Detail.StartsWith("Each one: -0.37 t, -150 funds"), "an engine for an engine of the same size: " + a.Text + " / " + a.Detail + a.Problem);
        Assert(swap("LV-909 Terrier", "RE-L10 Poodle").Problem.Contains("different size"), "a different size is refused");
        Assert(swap("LV-909 Terrier", "FL-T200 Fuel Tank").Problem.Contains("is an engine and FL-T200 Fuel Tank is not"), "an engine for a tank is refused");
        Assert(swap("LV-909 Terrier", "Warp Drive").Problem.Contains("no unlocked part called"), "a part that is not unlocked is refused");
        snap.Sheet.Flying = true;
        Assert(swap("LV-909 Terrier", "48-7S Spark").Problem.Contains("only be swapped in the builder"), "no swaps in flight");
    }

    public static void TestKosScriptsAreShownAndChecked()
    {
        var snap = Rocket();
        snap.Sheet.Parts[0].Modules.Add(new CraftModule { Name = "kOSProcessor", Kind = "" });
        Func<string, WorkStep> script = json => WorkOrders.Parse(Json.Parse("{\"steps\":[" + json + "]}"), snap.Sheet, "Delta 10", "", "vab", 0).Steps[0];
        WorkOrders.KosInstalled = false;
        Assert(script("{\"do\":\"script\",\"name\":\"x\",\"code\":\"print 1.\"}").Problem.Contains("kOS is not installed") && WorkOrders.KosHandbook(snap.Sheet) == "", "no kOS, no scripts");
        WorkOrders.KosInstalled = true;
        try
        {
            string code = "wait until altitude > 70000.\\nwhen ship:electriccharge < 20 then {\\n  lights off.\\n}\\nlock throttle to 0. // \\\"quoted { in a comment\\nstage.";
            var a = script("{\"do\":\"script\",\"name\":\"Deploy Sequence!.ks\",\"code\":\"" + code + "\"}");
            Assert(a.Ok && a.Flag && a.Arg("file") == "kn_deploy_sequence.ks" && a.Text == "kOS script \"kn_deploy_sequence.ks\" (6 lines), set as the boot file on Probodobodyne OKTO" && a.Parts.Count == 1 && a.Detail.Contains("cannot run or prove") && a.Detail.Contains("can stage"), "a script is named safely, put on the processor, and marked: " + a.Text + " / " + a.Detail + a.Problem);
            Assert(WorkOrders.ScriptFile("../../evil") == "kn_evil.ks" && WorkOrders.ScriptFile("") == "kn_script.ks", "the file name cannot leave the script folder");
            Assert(script("{\"do\":\"script\",\"name\":\"x\",\"code\":\"when x then { print 1.\"}").Problem.Contains("1 left open") && script("{\"do\":\"script\",\"name\":\"x\",\"code\":\"print \\\"oops.\"}").Problem.Contains("not closed") && script("{\"do\":\"script\",\"name\":\"x\",\"code\":\"\"}").Problem.Contains("empty"), "broken scripts are refused");
            var b = script("{\"do\":\"script\",\"name\":\"notes\",\"boot\":false,\"code\":\"print 1.\"}");
            Assert(b.Ok && !b.Flag && b.Text.EndsWith("saved for you to run") && b.Detail.Contains("runpath(\"0:/kn_notes.ks\")"), "a script that is only saved says how to run it");
            snap.Sheet.Parts[0].Modules.RemoveAll(m => m.Name == "kOSProcessor");
            Assert(script("{\"do\":\"script\",\"name\":\"x\",\"code\":\"print 1.\"}").Problem.Contains("no part on this craft has a kOS processor") && WorkOrders.KosHandbook(snap.Sheet).Contains("will be refused"), "no processor, no script");
        }
        finally { WorkOrders.KosInstalled = false; }
    }

    public static void TestTheDirectorAppliesAndUndoesAWorkOrder()
    {
        var st = new NewsState();
        var t = new CoreTests.FakeTransport();
        t.Responder = r => Reply("{\"replies\":[{\"who\":\"irma\",\"text\":\"Here is the work order.\"}],\"order\":{\"title\":\"Fairing\",\"steps\":[{\"do\":\"stage\",\"part\":\"AE-FF2 Fairing\",\"to\":3,\"new\":true},{\"do\":\"stage\",\"part\":\"Mainsail\",\"to\":1}]}}");
        var eng = new NewsEngine(st, CoreTests.OnlineSettings(), t, new SimpleClock(100000));
        var snap = Rocket();
        eng.EngineeringData = () => snap;
        var glow = new List<int>(); int applied = 0, undone = 0;
        eng.EngineeringGlow = parts => { glow = parts; };
        eng.EngineeringApply = o =>
        {
            applied++;
            foreach (var s in o.Steps.Where(x => x.Ok)) { foreach (int i in s.Parts) snap.Sheet.Parts[i].Stage = s.Int("to"); s.Result = "done"; }
            return true;
        };
        eng.EngineeringUndo = o => { undone++; return true; };
        string dir = System.IO.Path.Combine(System.IO.Directory.GetCurrentDirectory(), "GameData/KerbalNews/Sites");
        var sites = new Sites(eng, rel => { var f = System.IO.Path.Combine(dir, rel); return System.IO.File.Exists(f) ? System.IO.File.ReadAllText(f) : null; });
        sites.Now = () => 100000;
        WorkLog.Recent.Clear();

        eng.EngSend("Can you move the fairing to its own stage after the boosters drop?", 100000);
        Assert(t.Sent.Any(r => r.Body.Contains("WORK ORDERS.")), "the menu of changes was sent with the question");
        Assert(st.EngOrders.Count == 1 && st.EngOrders[0].Status == "proposed" && st.EngChat.Last().Actions == "order:" + st.EngOrders[0].Id, "the order is filed under the team's reply");
        Assert(glow.Count == 1, "the part it touches glows");
        string page = sites.Render("engineering.kb").Html;
        string id = st.EngOrders[0].Id;
        Assert(page.Contains("Move AE-FF2 Fairing from stage 2 to a new stage 3") && page.Contains("Cannot be done: there is no part called") && page.Contains("action:eng-order-apply/" + id) && page.Contains("Apply the 1 that can be done"), "the card shows what can and cannot be done");
        Assert(applied == 0, "nothing is changed before Apply");

        sites.Handle("action:eng-order-apply/" + id, null);
        Assert(applied == 1 && st.EngOrders[0].Status == "applied" && st.EngChat.Last().Text.StartsWith("Done: 1 change applied") && glow.Count == 0, "Apply carries it out and reports: " + st.EngChat.Last().Text);
        page = sites.Render("engineering.kb").Html;
        Assert(page.Contains("action:eng-order-undo/" + id) && !page.Contains("action:eng-order-apply/" + id), "after Apply the card offers Undo, not Apply");
        Assert(st.EngNotes.Any(n => n.Kind == "order" && n.Text.Contains("AE-FF2 Fairing")), "the change is on the team's file");
        sites.Handle("action:eng-order-undo/" + id, null);
        Assert(undone == 1 && st.EngOrders[0].Status == "undone", "Undo puts it back");

        string log = string.Join("\n", WorkLog.Recent.ToArray());
        Assert(log.Contains("director: \"Can you move the fairing") && log.Contains("NOT POSSIBLE: there is no part called") && log.Contains("applying") && log.Contains("result: done") && log.Contains("undone"), "the work log has the request, the checks, the apply and the undo: " + log);

        // An order written for a craft that has since changed is not applied.
        eng.EngSend("Now put the fairing in stage 1 please, set the staging", 100000);
        var second = st.EngOrders.Last();
        snap.Sheet.Parts.RemoveAt(snap.Sheet.Parts.Count - 1);
        int before = applied;
        sites.Handle("action:eng-order-apply/" + second.Id, null);
        Assert(applied == before && second.Status == "stale" && st.EngChat.Last().Text.Contains("the craft has changed"), "a changed craft refuses the order");
    }
}
