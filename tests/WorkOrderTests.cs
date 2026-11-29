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
