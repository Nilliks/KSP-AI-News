using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using KerbalNews.Web;
using UnityEngine;

namespace KerbalNews.KSP
{
    /// <summary>
    /// Self-test "switch" mode: can the workshop really change every setting? First an audit of every part in the
    /// install (which right-click controls can be reached at all), then real craft in the builder of a throwaway save:
    /// every setting of every kind of part is changed, read back and put back. The director's own drill request is
    /// run as a work order, and a right-click button is pressed. "drillask" also puts the request to the team in words.
    /// </summary>
    public partial class SelfTest
    {
        bool modeSwitch, drillAsk;
        int walkCrafts = 6;

        void SwitchMode(string mode)
        {
            modeSwitch = mode.Contains("switch");
            drillAsk = mode.Contains("drillask");
        }

        const string DrillQuestion = "can you change the drill to extract Platinoid Regolith?";

        IEnumerator SwitchRun(NewsSystem sys, bool quit)
        {
            // 1. Every part in the install.
            Switchers.AuditResult audit = null;
            try { audit = Switchers.Audit(); } catch (Exception e) { Check(false, "switch: the audit threw " + e); }
            if (audit != null)
            {
                try { File.WriteAllText(Path.Combine(outDir, "settings-audit.txt"), audit.Text); } catch (Exception e) { Log("  could not write the audit file: " + e.Message); }
                Check(audit.Parts > 50 && audit.Controls > 0, "switch: audit of " + audit.Parts + " parts: " + audit.Reached + " of " + audit.Controls + " right-click controls can be changed, " + audit.Buttons + " buttons can be pressed, " + audit.Kerbalism + " Kerbalism Configure modules, " + audit.B9 + " B9 part switches, " + audit.Tanks + " tanks");
                foreach (var kv in audit.Missing.OrderByDescending(x => x.Value)) Log("  switch: cannot be changed: " + kv.Value + " x " + kv.Key);
            }

            var own = GetComponent<Browser>();
            if (own != null) { Destroy(own); yield return null; }
            bool ok = false;
            yield return OpenTestVab("switch", x => ok = x);
            if (!ok) { Finish(quit); yield break; }

            // 2. Real craft: the stock Kerbal X, then the director's own most recent designs (read, never written).
            string kerbalX = Path.Combine(KSPUtil.ApplicationRootPath, "Ships/VAB/Kerbal X.craft");
            var crafts = new List<string>();
            if (File.Exists(kerbalX)) crafts.Add(kerbalX);
            string driller = null;
            try
            {
                string saves = Path.Combine(KSPUtil.ApplicationRootPath, "saves");
                var mine = new List<string>();
                foreach (var save in Directory.GetDirectories(saves))
                {
                    if (Path.GetFileName(save) == TestSave) continue;
                    foreach (var sub in new[] { "Ships/VAB", "Ships/SPH" })
                    {
                        string dir = Path.Combine(save, sub);
                        if (Directory.Exists(dir)) mine.AddRange(Directory.GetFiles(dir, "*.craft"));
                    }
                }
                mine = mine.OrderByDescending(f => File.GetLastWriteTimeUtc(f)).ToList();
                driller = mine.FirstOrDefault(f => Path.GetFileNameWithoutExtension(f) == "Test Driller");
                if (driller != null) crafts.Add(driller);
                crafts.AddRange(mine.Where(f => f != driller).Take(walkCrafts));
            }
            catch (Exception e) { Log("  switch: looking for the director's craft threw " + e.Message); }

            foreach (var craft in crafts)
            {
                IEnumerator one = WalkCraft(craft);
                while (true)
                {
                    bool more;
                    try { more = one.MoveNext(); }
                    catch (Exception e) { Check(false, "switch: walking " + Path.GetFileNameWithoutExtension(craft) + " threw " + e); break; }
                    if (!more) break;
                    yield return one.Current;
                }
            }
            Check(walkTried > 0 && walkKept >= walkTried * 0.9, "switch: " + walkKept + " of " + walkTried + " settings took a new value and read it back, on " + walkKinds + " kinds of part across " + crafts.Count + " craft (" + string.Join(", ", walkFamily.OrderBy(x => x.Key).Select(x => x.Key + " " + x.Value[1] + "/" + x.Value[0]).ToArray()) + ")");
            Check(walkTried > 0 && walkRestored >= walkCompared * 0.98, "switch: after putting everything back, " + walkRestored + " of " + walkCompared + " settings read as they did before");

            // 3. The director's drill, as a work order.
            if (driller == null) Check(false, "switch: the craft \"Test Driller\" was not found in any save, so the drill order was not run");
            else yield return DrillOrder(sys, driller);

            // 4. A right-click button.
            if (File.Exists(kerbalX)) yield return PressOrder(sys, kerbalX);

            Finish(quit);
        }

        int walkTried, walkKept, walkKinds, walkCompared, walkRestored, walkLines;
        readonly Dictionary<string, int[]> walkFamily = new Dictionary<string, int[]>();

        static string Family(CraftSetting s) { return s.Module.StartsWith("@") ? s.Module.Substring(1) : s.Kind; }

        /// <summary>Values to try for a setting, most different first. Never the value it has now.</summary>
        static List<string> NewValues(CraftSetting s)
        {
            var list = new List<string>();
            if (s.Kind == "toggle") list.Add(s.Value == "on" ? "off" : "on");
            else if (s.Kind == "option") list.AddRange(s.Options.Where(o => o != s.Value).Take(3));
            else
            {
                foreach (double part in new[] { 0.5, 0.25, 0.75 })
                {
                    double v = s.Min + (s.Max - s.Min) * part;
                    if (s.Step > 0) v = Math.Round((v - s.Min) / s.Step) * s.Step + s.Min;
                    if (CraftSetting.EngNum(v) != s.Value) list.Add(v.ToString("R", CultureInfo.InvariantCulture));
                }
            }
            return list;
        }

        static Dictionary<string, string> Values(CraftSheet sheet)
        {
            var d = new Dictionary<string, string>();
            for (int i = 0; i < sheet.Parts.Count; i++)
                foreach (var s in sheet.Parts[i].Settings) d[i + "|" + s.Module + "|" + s.Name] = s.Value;
            return d;
        }

        IEnumerator LoadCraft(string craft, Action<CraftSheet> got)
        {
            try { CallStatic("EditorLogic", "LoadShipFromFile", craft); }
            catch (Exception e) { Check(false, "switch: load " + Path.GetFileNameWithoutExtension(craft) + ": " + (e.InnerException ?? e).Message); got(null); yield break; }
            yield return new WaitForSeconds(6);
            EngineeringCapture.Invalidate();
            EngSnapshot s = null;
            try { s = EngineeringCapture.Snapshot(); } catch (Exception e) { Check(false, "switch: snapshot of " + Path.GetFileNameWithoutExtension(craft) + " threw " + e.Message); }
            if (s != null && s.Sheet != null) s.Sheet.NeedControls();
            got(s != null ? s.Sheet : null);
        }

        IEnumerator WalkCraft(string craft)
        {
            string name = Path.GetFileNameWithoutExtension(craft);
            CraftSheet sheet = null;
            yield return LoadCraft(craft, x => sheet = x);
            bool editor;
            var live = WorkShop.Live(out editor);
            if (sheet == null || live == null || live.Count != sheet.Parts.Count) { Log("  switch: " + name + " could not be read in the builder, skipped"); yield break; }
            var before = Values(sheet);
            int tried = 0, kept = 0, buttons = 0;
            var seen = new HashSet<string>();
            WorkLog.Write("selftest", "switch: walking " + name + " (" + live.Count + " parts)");
            for (int i = 0; i < sheet.Parts.Count; i++)
            {
                var part = sheet.Parts[i];
                if (!seen.Add(part.Title)) continue;
                walkKinds++;
                buttons += part.Buttons.Count;
                foreach (var set in part.Settings)
                {
                    string family = Family(set), line = "", used = "";
                    bool held = false; Action back = null;
                    foreach (var value in NewValues(set))
                    {
                        used = value;
                        try
                        {
                            bool? r = WorkShop.WriteSetting(live[i], set.Module, set.Name, set.Kind, value, true, out line, out back);
                            held = r == true;
                            if (r == null) line = "the part no longer has it";
                        }
                        catch (Exception e) { line = "threw " + (e.InnerException ?? e).Message; }
                        if (back != null) try { back(); } catch (Exception e) { line += " (putting it back threw " + e.Message + ")"; }
                        if (held) break;
                    }
                    if (used == "") continue;
                    tried++; if (held) kept++;
                    int[] n;
                    if (!walkFamily.TryGetValue(family, out n)) walkFamily[family] = n = new int[2];
                    n[0]++; if (held) n[1]++;
                    WorkLog.Write("selftest", "  " + part.Title + " / " + set.Label + " [" + family + "] " + line);
                    if (!held && walkLines++ < 60) Log("    switch: NOT CHANGED on " + name + ": " + part.Title + " / " + set.Label + " [" + family + ", " + set.Range + ", was " + set.Value + ", tried " + used + "]: " + line);
                }
                yield return null;
            }
            walkTried += tried; walkKept += kept;
            yield return new WaitForSeconds(1);
            EngineeringCapture.Invalidate();
            EngSnapshot aft = null;
            try { aft = EngineeringCapture.Snapshot(); } catch (Exception e) { Log("  switch: snapshot after " + name + " threw " + e.Message); }
            int same = 0, compared = 0;
            if (aft != null && aft.Sheet != null)
            {
                aft.Sheet.NeedControls();
                var after = Values(aft.Sheet);
                foreach (var kv in before)
                {
                    compared++;
                    string now;
                    if (after.TryGetValue(kv.Key, out now) && now == kv.Value) same++;
                    else if (walkLines++ < 60) Log("    switch: NOT PUT BACK on " + name + ": " + kv.Key + " was " + kv.Value + ", now " + (now ?? "gone"));
                }
            }
            walkCompared += compared; walkRestored += same;
            Log("  switch: " + name + " (" + live.Count + " parts, " + seen.Count + " kinds): " + kept + " of " + tried + " settings changed and read back, " + same + " of " + compared + " as before afterwards, " + buttons + " buttons on show");
        }

        /// <summary>"Switch the drill to Platinoid Regolith": the order the team could not write before.</summary>
        IEnumerator DrillOrder(NewsSystem sys, string craft)
        {
            const string tag = "switch drill: ";
            var eng = sys.Engine;
            CraftSheet sheet = null;
            yield return LoadCraft(craft, x => sheet = x);
            if (sheet == null) { Check(false, tag + "Test Driller could not be read"); yield break; }
            // The director's heat question: his radiators sit on the reactor's loop and must be counted there.
            try
            {
                var heat = ModKnowledge.Heat(sheet);
                foreach (var l in heat.Lines) Log("  switch heat: " + l.Text);
                var rad = sheet.Parts.FirstOrDefault(p => p.Title.Contains("GR-25"));
                var loopSet = rad != null ? rad.Settings.FirstOrDefault(x => x.Label.Contains("Loop")) : null;
                if (rad != null)
                {
                    Check(!heat.Lines.Any(l => l.Text.Contains("no radiator")) && heat.Lines.Any(l => l.Text.StartsWith("On Loop") && l.Text.Contains("GR-25")), "switch heat: the GR-25 radiators are counted on the loop they are on (rating " + heat.Rating + ")");
                    Check(loopSet != null, "switch heat: Loop ID is a setting the workshop can change on the radiators" + (loopSet != null ? " (\"" + loopSet.Label + "\": " + loopSet.Range + ", now " + loopSet.Value + ")" : " (settings: " + string.Join(", ", rad.Settings.Select(x => x.Label).ToArray()) + ")"));
                }
                else Log("  switch heat: no GR-25 radiator on this craft, heat check not judged");
            }
            catch (Exception e) { Check(false, "switch heat: threw " + e); }
            var drill = sheet.Parts.FirstOrDefault(p => p.Title.Contains("Drill-O-Matic Junior")) ?? sheet.Parts.FirstOrDefault(p => p.Settings.Any(s => s.Options.Any(o => o.Contains("Platinoid"))));
            if (drill == null) { Check(false, tag + "no drill on Test Driller (" + string.Join(", ", sheet.Parts.Select(p => p.Title).Distinct().Take(30).ToArray()) + ")"); yield break; }
            Log("  " + tag + drill.Title + " settings: " + string.Join("; ", drill.Settings.Select(s => s.Label + " (" + s.Range + ", now " + s.Value + ")").ToArray()));
            Log("  " + tag + drill.Title + " buttons: " + string.Join(", ", drill.Buttons.Select(b => b.Label).ToArray()));
            var set = drill.Settings.FirstOrDefault(s => s.Kind == "option" && s.Options.Any(o => o.Contains("Platinoid")));
            Check(set != null, tag + "the drill's resource is on the menu as a setting the workshop can change" + (set != null ? " (\"" + set.Label + "\": " + string.Join(" | ", set.Options.ToArray()) + ")" : ""));
            if (set == null) yield break;
            string want = set.Value.Contains("Platinoid") ? "Water" : "Platinoid Regolith";
            string resBefore = string.Join(", ", drill.Res.Select(r => r.Name + " " + r.Max.ToString("0.#")).ToArray());

            if (drillAsk && NewsSystem.Settings.CanCallAi)
            {
                // The saved craft may already be on Platinoid Regolith: put it on water first, as it was when the director asked.
                if (set.Value.Contains("Platinoid"))
                {
                    bool ed; var liveParts = WorkShop.Live(out ed);
                    int di = sheet.Parts.IndexOf(drill);
                    string line; Action back;
                    string water = set.Options.FirstOrDefault(x => x.Contains("Water")) ?? set.Options.First(x => !x.Contains("Platinoid"));
                    bool? held = null;
                    try { held = WorkShop.WriteSetting(liveParts[di], set.Module, set.Name, set.Kind, water, true, out line, out back); } catch (Exception e) { line = e.Message; }
                    Log("  " + tag + "the drill was put on " + water + " before asking: " + line);
                    yield return new WaitForSeconds(1);
                    EngineeringCapture.Invalidate();
                }
                // In the director's own words, with the real AI.
                while (eng.EngBusy) yield return new WaitForSeconds(1);
                eng.EngNewChat();
                var known = new HashSet<string>(eng.State.EngOrders.Select(o => o.Id));
                WorkOrder asked = null;
                yield return Go(Sites.EngineeringHost);
                for (int round = 0; round < 2 && asked == null; round++)
                {
                    int chat = eng.State.EngChat.Count;
                    string text = round == 0 ? DrillQuestion : "Yes, write the work order.";
                    Log("  " + tag + (round == 0 ? "asked: " : "follow-up: ") + text);
                    if (!eng.EngSend(text, Planetarium.GetUniversalTime())) { Check(false, tag + "the question was not sent"); break; }
                    float t0 = Time.realtimeSinceStartup;
                    yield return null;
                    while (eng.EngBusy && Time.realtimeSinceStartup - t0 < 240) yield return new WaitForSeconds(0.5f);
                    Log("  " + tag + "answer after " + (Time.realtimeSinceStartup - t0).ToString("0") + " s: " + Short(string.Join(" / ", eng.State.EngChat.Skip(chat).Where(m => m.Role != "player").Select(m => m.Role + ": " + m.Text).ToArray()), 2000));
                    asked = eng.State.EngOrders.LastOrDefault(o => !known.Contains(o.Id) && o.Status == "proposed");
                }
                bool right = asked != null && asked.Steps.Any(s => s.Ok && s.Do == "set" && s.Text.Contains("Platinoid"));
                Check(right, tag + "asked in words, the team wrote a work order that switches the drill" + (asked != null ? " (" + string.Join(" / ", asked.Steps.Select(s => s.Problem != "" ? "NOT POSSIBLE: " + s.Problem : s.Text).ToArray()) + ")" : " (no order came)"));
                yield return Go(Sites.EngineeringHost);
                yield return Shot("eng-order-drill-asked");
                if (right)
                {
                    sys.Sites.Handle("action:eng-order-apply/" + asked.Id, null);
                    yield return new WaitForSeconds(2);
                    EngineeringCapture.Invalidate();
                    var s1 = EngineeringCapture.Snapshot();
                    s1.Sheet.NeedControls();
                    var d1 = s1.Sheet.Parts.FirstOrDefault(p => p.Title == drill.Title);
                    var v1 = d1 != null ? d1.Settings.FirstOrDefault(s => s.Label == set.Label) : null;
                    Check(v1 != null && v1.Value.Contains("Platinoid"), tag + "the team's order applied: the drill now reads " + (v1 != null ? v1.Value : "?") + " (" + string.Join(" / ", asked.Steps.Select(s => s.Result).ToArray()) + ")");
                    yield return Go(Sites.EngineeringHost);
                    yield return Shot("eng-order-drill-applied");
                    sys.Sites.Handle("action:eng-order-undo/" + asked.Id, null);
                    yield return new WaitForSeconds(2);
                }
            }

            if (drillAsk)
            {
                EngineeringCapture.Invalidate();
                var fresh = EngineeringCapture.Snapshot(); fresh.Sheet.NeedControls();
                var d2 = fresh.Sheet.Parts.FirstOrDefault(p => p.Title == drill.Title);
                var s2 = d2 != null ? d2.Settings.FirstOrDefault(x => x.Label == set.Label) : null;
                if (s2 != null) { drill = d2; set = s2; want = set.Value.Contains("Platinoid") ? "Water" : "Platinoid Regolith"; resBefore = string.Join(", ", drill.Res.Select(r => r.Name + " " + r.Max.ToString("0.#")).ToArray()); }
            }
            string json = "{\"title\":\"Self-test drill\",\"steps\":[{\"do\":\"set\",\"part\":" + Quote(drill.Title) + ",\"setting\":" + Quote(set.Label) + ",\"value\":" + Quote(want) + "}]}";
            Log("  " + tag + "order: " + json);
            WorkOrder order = null;
            try { order = eng.EngOrderPropose(json, Planetarium.GetUniversalTime()); } catch (Exception e) { Check(false, tag + "filing the order threw " + e); }
            if (order == null) { Check(false, tag + "the order was not filed"); yield break; }
            var st = order.Steps[0];
            Check(st.Ok, tag + "the order passes the check: " + (st.Problem != "" ? "NOT POSSIBLE: " + st.Problem : st.Text + " / " + st.Detail));
            if (!st.Ok) yield break;
            yield return Go(Sites.EngineeringHost);
            yield return new WaitForSeconds(0.5f);
            yield return Shot("eng-order-drill-proposed");
            sys.Sites.Handle("action:eng-order-apply/" + order.Id, null);
            yield return new WaitForSeconds(2);
            EngineeringCapture.Invalidate();
            EngSnapshot aft = null;
            try { aft = EngineeringCapture.Snapshot(); } catch (Exception e) { Check(false, tag + "snapshot after apply threw " + e.Message); }
            if (aft == null || aft.Sheet == null) yield break;
            aft.Sheet.NeedControls();
            var now = aft.Sheet.Parts.FirstOrDefault(p => p.Title == drill.Title);
            var val = now != null ? now.Settings.FirstOrDefault(s => s.Label == set.Label) : null;
            string resAfter = now != null ? string.Join(", ", now.Res.Select(r => r.Name + " " + r.Max.ToString("0.#")).ToArray()) : "";
            Check(st.Result.StartsWith("done") && val != null && val.Value.Contains(want.Split(' ')[0]), tag + st.Text + ": the game now reads " + (val != null ? val.Value : "?") + " (was " + set.Value + "; " + st.Result + "; the drill held " + (resBefore == "" ? "nothing" : resBefore) + ", now " + (resAfter == "" ? "nothing" : resAfter) + ")");
            yield return Go(Sites.EngineeringHost);
            yield return new WaitForSeconds(0.5f);
            yield return Shot("eng-order-drill-applied-direct");
            sys.Sites.Handle("action:eng-order-undo/" + order.Id, null);
            yield return new WaitForSeconds(2);
            EngineeringCapture.Invalidate();
            try { aft = EngineeringCapture.Snapshot(); } catch (Exception e) { Check(false, tag + "snapshot after undo threw " + e.Message); yield break; }
            aft.Sheet.NeedControls();
            now = aft.Sheet.Parts.FirstOrDefault(p => p.Title == drill.Title);
            val = now != null ? now.Settings.FirstOrDefault(s => s.Label == set.Label) : null;
            Check(val != null && val.Value == set.Value, tag + "Undo puts the drill back on " + set.Value + " (the game reads " + (val != null ? val.Value : "?") + ")");
        }

        /// <summary>A button in a right-click window, pressed by a work order: staging on a decoupler switched off and on again.</summary>
        IEnumerator PressOrder(NewsSystem sys, string craft)
        {
            const string tag = "switch press: ";
            var eng = sys.Engine;
            CraftSheet sheet = null;
            yield return LoadCraft(craft, x => sheet = x);
            if (sheet == null) { Check(false, tag + "Kerbal X could not be read"); yield break; }
            int withButtons = sheet.Parts.Count(p => p.Buttons.Count > 0);
            Log("  " + tag + withButtons + " parts show buttons, e.g. " + string.Join("; ", sheet.Parts.Where(p => p.Buttons.Count > 0).GroupBy(p => p.Title).Take(8).Select(g => g.Key + ": " + string.Join(", ", g.First().Buttons.Select(b => b.Label).ToArray())).ToArray()));
            var part = sheet.Parts.FirstOrDefault(p => p.Buttons.Any(b => b.Label.EndsWith("Disable Staging")));
            if (part == null) { Check(false, tag + "buttons are read, but Kerbal X shows no \"Disable Staging\" to try a press on"); yield break; }
            string off = part.Buttons.First(b => b.Label.EndsWith("Disable Staging")).Label, on = off.Replace("Disable Staging", "Enable Staging");
            for (int round = 0; round < 2; round++)
            {
                string label = round == 0 ? off : on, other = round == 0 ? on : off;
                string json = "{\"title\":\"Self-test press\",\"steps\":[{\"do\":\"press\",\"part\":" + Quote(part.Title) + ",\"button\":" + Quote(label) + "}]}";
                WorkOrder o = null;
                try { o = eng.EngOrderPropose(json, Planetarium.GetUniversalTime()); } catch (Exception e) { Check(false, tag + "filing the order threw " + e); }
                if (o == null) { Check(false, tag + "the order was not filed"); yield break; }
                var st = o.Steps[0];
                if (!st.Ok) { Check(false, tag + "NOT POSSIBLE: " + st.Problem); yield break; }
                if (round == 0) { yield return Go(Sites.EngineeringHost); yield return new WaitForSeconds(0.5f); yield return Shot("eng-order-press-proposed"); }
                sys.Sites.Handle("action:eng-order-apply/" + o.Id, null);
                yield return new WaitForSeconds(2);
                EngineeringCapture.Invalidate();
                EngSnapshot aft = null;
                try { aft = EngineeringCapture.Snapshot(); } catch (Exception e) { Check(false, tag + "snapshot after the press threw " + e.Message); yield break; }
                aft.Sheet.NeedControls();
                bool flipped = st.Parts.Count > 0 && st.Parts.All(i => aft.Sheet.Parts[i].Buttons.Any(b => b.Label == other) && !aft.Sheet.Parts[i].Buttons.Any(b => b.Label == label));
                Check(st.Result.StartsWith("done") && flipped, tag + st.Text + " (" + st.Result + "; the button now reads \"" + (flipped ? other : label) + "\")");
            }
        }
    }
}
