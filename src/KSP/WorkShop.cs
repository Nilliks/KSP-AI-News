using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEngine;

namespace KerbalNews.KSP
{
    /// <summary>
    /// The engineering workshop: carries out a work order on the real craft (in the builder or in flight), reads the
    /// result back, and keeps what is needed to undo it. Everything it touches goes in the work log, which has its own
    /// file (PluginData/Logs/workorders.log). The game is reached by name so a game or mod update cannot break the build.
    /// </summary>
    public static class WorkShop
    {
        // ------------------------------------------------------------ the log file

        static readonly StringBuilder pending = new StringBuilder();
        static readonly object gate = new object();
        static string context = "start";
        const long MaxLogBytes = 2 * 1024 * 1024;
        static bool headed;

        static string LogDir { get { return Path.Combine(KSPUtil.ApplicationRootPath, "GameData/KerbalNews/PluginData/Logs"); } }
        public static string LogFile { get { return Path.Combine(LogDir, "workorders.log"); } }

        public static void Hook()
        {
            WorkLog.Sink = Line;
            WorkOrders.KosInstalled = CraftReader.FindType("kOS.Module.kOSProcessor") != null;
            if (headed) return;
            headed = true;
            WorkLog.Write("session", "===== game started " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + ", mod " + typeof(WorkShop).Assembly.GetName().Version
                + ", MechJeb " + (CraftReader.FindType("MuMech.MechJebCore") != null ? "found" : "not installed")
                + ", kOS " + (CraftReader.FindType("kOS.Module.kOSProcessor") != null ? "found" : "not installed") + " =====");
        }

        static void Line(string s)
        {
            lock (gate) pending.Append(DateTime.Now.ToString("MM-dd HH:mm:ss.fff")).Append(" {").Append(context).Append("} ").Append(s).Append('\n');
        }

        /// <summary>Writes what is waiting to the file. Called every frame (it does nothing when nothing is waiting) and when the game leaves a scene.</summary>
        public static void Flush()
        {
            string text;
            lock (gate) { if (pending.Length == 0) return; text = pending.ToString(); pending.Length = 0; }
            try
            {
                Directory.CreateDirectory(LogDir);
                var f = new FileInfo(LogFile);
                if (f.Exists && f.Length > MaxLogBytes)
                {
                    string old = Path.Combine(LogDir, "workorders.old.log");
                    if (File.Exists(old)) File.Delete(old);
                    File.Move(LogFile, old);
                }
                File.AppendAllText(LogFile, text);
            }
            catch (Exception e) { Debug.LogWarning("[KerbalNews] Work log: " + e.Message); }
        }

        /// <summary>Checks to make a moment after a change, once the game has caught up with it.</summary>
        static readonly List<Action> later = new List<Action>();
        static float laterAt;
        static float glowUntil, contextAt;
        static readonly List<Part> glowing = new List<Part>();

        public static void Tick()
        {
            try
            {
                if (Time.realtimeSinceStartup > contextAt)
                {
                    contextAt = Time.realtimeSinceStartup + 0.5f;
                    string scene = HighLogic.LoadedScene.ToString().ToLowerInvariant();
                    string ut = "";
                    try { if (HighLogic.LoadedSceneIsFlight || HighLogic.LoadedScene == GameScenes.EDITOR) ut = " UT " + Planetarium.GetUniversalTime().ToString("0"); } catch { }
                    context = scene + ut;
                }
                if (glowing.Count > 0 && Time.realtimeSinceStartup > glowUntil) Glow(null);
                if (later.Count > 0 && Time.realtimeSinceStartup > laterAt)
                {
                    var run = later.ToList(); later.Clear();
                    foreach (var a in run) try { a(); } catch (Exception e) { WorkLog.Write("workshop", "a follow-up check threw: " + e.Message); }
                }
            }
            catch { }
            Flush();
        }

        // ------------------------------------------------------------ reaching the game by name

        const System.Reflection.BindingFlags Any = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;

        /// <summary>Sets a field or property by name, turning a number into the enum or number type it needs. False when it is not there.</summary>
        public static bool Set(object o, string name, object value)
        {
            if (o == null) return false;
            try
            {
                for (var t = o.GetType(); t != null; t = t.BaseType)
                {
                    var f = t.GetField(name, Any);
                    if (f != null) { f.SetValue(o, Fit(value, f.FieldType)); return true; }
                    var p = t.GetProperty(name, Any);
                    if (p != null && p.CanWrite && p.GetIndexParameters().Length == 0) { p.SetValue(o, Fit(value, p.PropertyType), null); return true; }
                }
            }
            catch (Exception e) { WorkLog.Write("workshop", "could not set " + name + " on " + o.GetType().Name + ": " + e.Message); }
            return false;
        }

        public static object Fit(object value, Type want)
        {
            if (value == null || want.IsInstanceOfType(value)) return value;
            if (want.IsEnum) return value is string ? Enum.Parse(want, (string)value, true) : Enum.ToObject(want, Convert.ToInt64(value));
            return Convert.ChangeType(value, want, System.Globalization.CultureInfo.InvariantCulture);
        }

        static int Int(object o, string name, int def = -1)
        {
            object v = CraftReader.Get(o, name);
            try { return v == null ? def : Convert.ToInt32(v); } catch { return def; }
        }

        /// <summary>The craft's parts in the same order the craft sheet lists them.</summary>
        public static List<Part> Live(out bool editor)
        {
            editor = false;
            if (HighLogic.LoadedScene == GameScenes.EDITOR)
            {
                editor = true;
                var ship = EditorLogic.fetch != null ? EditorLogic.fetch.ship : null;
                return ship == null || ship.parts == null ? null : ship.parts.Where(p => p != null).ToList();
            }
            if (HighLogic.LoadedSceneIsFlight && FlightGlobals.ActiveVessel != null && FlightGlobals.ActiveVessel.parts != null)
                return FlightGlobals.ActiveVessel.parts.Where(p => p != null).ToList();
            return null;
        }

        internal static string NameOf(Part p)
        {
            try { return p.partInfo != null && !string.IsNullOrEmpty(p.partInfo.title) ? CraftReader.Clean(p.partInfo.title) : p.name; } catch { return "part"; }
        }

        // ------------------------------------------------------------ glow

        /// <summary>Lights up the parts a proposed work order would touch (and puts out the last lot). Null or empty puts them all out.</summary>
        public static void Glow(List<int> indexes)
        {
            foreach (var p in glowing)
                try { if (p != null) { CraftReader.Call(p, "SetHighlightDefault"); CraftReader.Call(p, "SetHighlight", false, false); } } catch { }
            glowing.Clear();
            if (indexes == null || indexes.Count == 0) return;
            bool editor;
            var parts = Live(out editor);
            if (parts == null) return;
            var colour = new Color(1f, 0.72f, 0.1f);
            var ht = CraftReader.FindType("Part+HighlightType");
            foreach (int i in indexes.Distinct())
            {
                if (i < 0 || i >= parts.Count) continue;
                var p = parts[i];
                try
                {
                    CraftReader.Call(p, "SetHighlightColor", colour);
                    if (ht != null) CraftReader.Call(p, "SetHighlightType", Enum.Parse(ht, "AlwaysOn"));
                    CraftReader.Call(p, "SetHighlight", true, false);
                    glowing.Add(p);
                }
                catch { }
            }
            glowUntil = Time.realtimeSinceStartup + 45;
            WorkLog.Write("workshop", "glow on " + glowing.Count + " part(s): " + string.Join(", ", glowing.Select(NameOf).Distinct().Take(8).ToArray()));
        }

        // ------------------------------------------------------------ apply and undo

        class Undo { public bool NamesOnly; public int Parts; public string Scene = ""; public List<Action> Steps = new List<Action>(); public bool Staging; public int RootId; public string BeforeCraft = ""; }

        static int RootId(List<Part> parts) { try { return parts != null && parts.Count > 0 && parts[0] != null ? parts[0].GetInstanceID() : 0; } catch { return 0; } }
        static readonly Dictionary<string, Undo> undos = new Dictionary<string, Undo>();

        public static bool Apply(WorkOrder o)
        {
            bool editor;
            var parts = Live(out editor);
            var todo = o.Steps.Where(s => s.Ok && s.Result == "").ToList();
            // New names for craft anywhere in the save: these need no craft on the bench.
            var nameUndo = new List<Action>();
            var renames = todo.Where(s => s.Do == "rename").ToList();
            if (renames.Count > 0)
            {
                WorkLog.Write("workshop", "apply " + o.Id + ": " + renames.Count + " rename(s) in " + HighLogic.LoadedScene);
                foreach (var s in renames)
                {
                    string id = s.Arg("vesselid"), to = s.Arg("to"), was;
                    try
                    {
                        string problem = FleetNames.Rename(id, to, out was);
                        string now = FleetNames.NameOf(id);
                        if (problem == "" && now == to) { s.Result = "done"; string old = was; nameUndo.Add(() => { string x; FleetNames.Rename(id, old, out x); }); }
                        else s.Result = "failed: " + (problem != "" ? problem : "the game still calls it \"" + now + "\"");
                        WorkLog.Write("workshop", "  craft " + id + ": \"" + was + "\" -> \"" + now + "\" " + s.Result);
                    }
                    catch (Exception e) { s.Result = "failed: " + e.Message; WorkLog.Write("workshop", "RENAME THREW: " + e); }
                }
                todo = todo.Where(s => s.Do != "rename").ToList();
                if (todo.Count == 0)
                {
                    undos[o.Id] = new Undo { NamesOnly = true, Parts = -1, Scene = HighLogic.LoadedScene.ToString(), Steps = nameUndo };
                    EngineeringCapture.Invalidate();
                    return renames.Any(s => s.Result == "done");
                }
            }
            if (parts == null) { foreach (var s in todo) s.Result = "no craft is loaded"; WorkLog.Write("workshop", "apply " + o.Id + ": no craft is loaded"); return false; }
            if (parts.Count != o.PartCount)
            {
                foreach (var s in todo) s.Result = "the craft has " + parts.Count + " parts now, the order was written for " + o.PartCount;
                WorkLog.Write("workshop", "apply " + o.Id + ": part count " + parts.Count + " does not match the order's " + o.PartCount);
                return false;
            }
            var undo = new Undo { Parts = parts.Count, Scene = HighLogic.LoadedScene.ToString() };
            undo.Steps.AddRange(nameUndo);
            WorkLog.Write("workshop", "apply " + o.Id + " in " + (editor ? "the builder" : "flight") + " on " + parts.Count + " parts. Staging before: " + StagingLine(parts));
            // Swaps reload the craft in the builder, so they go first and everything else works on the reloaded parts.
            var swapSteps = todo.Where(s => s.Do == "swap").ToList();
            if (swapSteps.Count > 0)
            {
                try { if (SwapParts(o.Id, swapSteps, parts, editor, undo)) { parts = Live(out editor) ?? parts; } }
                catch (Exception e) { foreach (var s in swapSteps) if (s.Result == "") s.Result = "failed: " + e.Message; WorkLog.Write("workshop", "SWAP THREW: " + e); }
                if (parts.Count != o.PartCount)
                {
                    foreach (var s in todo.Where(x => x.Result == "")) s.Result = "failed: the craft came back from the swap with " + parts.Count + " parts instead of " + o.PartCount;
                    undos[o.Id] = undo; undo.RootId = RootId(parts);
                    return false;
                }
            }
            bool staged = false;
            // Staging is done in one go so that several moves in one order land together.
            var stageSteps = todo.Where(s => s.Do == "stage").ToList();
            if (stageSteps.Count > 0)
            {
                try { staged = Restage(stageSteps, parts, undo); }
                catch (Exception e) { foreach (var s in stageSteps) if (s.Result == "") s.Result = "failed: " + e.Message; WorkLog.Write("workshop", "STAGING THREW: " + e); }
            }
            foreach (var s in todo.Where(x => x.Do != "stage" && x.Do != "swap"))
            {
                try { s.Result = Do(s, parts, editor, undo); }
                catch (Exception e) { s.Result = "failed: " + e.Message; WorkLog.Write("workshop", "STEP THREW (" + s.Do + "): " + e); }
                WorkLog.Write("workshop", "  " + s.Do + " -> " + s.Result);
            }
            undo.Staging = staged;
            undo.RootId = RootId(parts);
            undos[o.Id] = undo;
            Changed(editor);
            WorkLog.Write("workshop", "apply " + o.Id + " finished. Staging after: " + StagingLine(parts));
            return todo.Any(s => s.Result.StartsWith("done"));
        }

        public static bool UndoOrder(WorkOrder o)
        {
            Undo u;
            bool editor;
            var parts = Live(out editor);
            if (!undos.TryGetValue(o.Id, out u)) { WorkLog.Write("workshop", "undo " + o.Id + ": no record (the game was restarted or the craft reloaded since)"); return false; }
            if (u.NamesOnly)
            {
                int bad = 0;
                foreach (var step in u.Steps) try { step(); } catch (Exception e) { bad++; WorkLog.Write("workshop", "undo rename threw: " + e.Message); }
                undos.Remove(o.Id);
                EngineeringCapture.Invalidate();
                WorkLog.Write("workshop", "undo " + o.Id + ": " + u.Steps.Count + " name(s) put back" + (bad > 0 ? ", " + bad + " FAILED" : ""));
                return bad == 0;
            }
            if (parts != null && editor && u.RootId != 0 && RootId(parts) != u.RootId)
            {
                WorkLog.Write("workshop", "undo " + o.Id + ": refused, the craft in the builder was reloaded or replaced since the order was applied");
                undos.Remove(o.Id);
                return false;
            }
            if (parts == null || parts.Count != u.Parts || u.Scene != HighLogic.LoadedScene.ToString())
            {
                WorkLog.Write("workshop", "undo " + o.Id + ": refused, the craft is not the one it was applied to (" + (parts == null ? "none" : parts.Count + " parts") + " now, " + u.Parts + " then, scene " + HighLogic.LoadedScene + " / " + u.Scene + ")");
                return false;
            }
            int failed = 0;
            for (int i = u.Steps.Count - 1; i >= 0; i--)
                try { u.Steps[i](); } catch (Exception e) { failed++; WorkLog.Write("workshop", "undo step threw: " + e.Message); }
            if (u.Staging) SortStaging(parts, null);
            if (u.BeforeCraft != "")
            {
                // A swap is undone by putting the craft back from the copy taken before it; that also undoes everything else in the order.
                try { Invoke(null, typeof(EditorLogic), "LoadShipFromFile", u.BeforeCraft); WorkLog.Write("workshop", "undo " + o.Id + ": craft reloaded from " + Path.GetFileName(u.BeforeCraft)); }
                catch (Exception e) { failed++; WorkLog.Write("workshop", "undo " + o.Id + ": RELOAD FAILED: " + e.Message); }
                parts = Live(out editor) ?? parts;
            }
            undos.Remove(o.Id);
            Changed(editor);
            WorkLog.Write("workshop", "undo " + o.Id + ": " + u.Steps.Count + " change(s) put back" + (failed > 0 ? ", " + failed + " FAILED" : "") + ". Staging now: " + StagingLine(parts));
            return failed == 0;
        }

        /// <summary>Tells the game and the craft sheet that the craft is no longer what it was.</summary>
        static void Changed(bool editor)
        {
            EngineeringCapture.Invalidate();
            try
            {
                if (editor && EditorLogic.fetch != null)
                {
                    CraftReader.Call(EditorLogic.fetch, "SetBackup");
                    object ev = CraftReader.Static(typeof(GameEvents), "onEditorShipModified");
                    if (ev != null) CraftReader.Call(ev, "Fire", EditorLogic.fetch.ship);
                }
            }
            catch (Exception e) { WorkLog.Write("workshop", "could not tell the builder the craft changed: " + e.Message); }
        }

        static string Do(WorkStep s, List<Part> parts, bool editor, Undo undo)
        {
            switch (s.Do)
            {
                case "group": return Group(s, parts, editor, undo);
                case "set": return Setting(s, parts, editor, undo);
                case "press": return Press(s, parts, editor);
                case "node": return Node(s, undo);
                case "script": return Script(s, parts, editor, undo);
                default: return "the workshop does not know how to \"" + s.Do + "\" yet";
            }
        }

        // ------------------------------------------------------------ staging

        static object StageManager { get { return CraftReader.Static(CraftReader.FindType("KSP.UI.Screens.StageManager"), "Instance"); } }

        /// <summary>The staging as the parts have it: "4:[RT-10 Hammer ×2] 3:[...]", highest (first to fire) first.</summary>
        public static string StagingLine(List<Part> parts)
        {
            try
            {
                var staged = parts.Where(p => p != null && CraftReader.Get(p, "stackIcon") != null && HasIcon(p)).ToList();
                return string.Join(" ", staged.GroupBy(p => p.inverseStage).OrderByDescending(g => g.Key)
                    .Select(g => g.Key + ":[" + string.Join(", ", g.GroupBy(NameOf).Select(n => n.Key + (n.Count() > 1 ? " ×" + n.Count() : "")).ToArray()) + "]").ToArray());
            }
            catch (Exception e) { return "(unreadable: " + e.Message + ")"; }
        }

        static object IconOf(Part p) { return CraftReader.Get(CraftReader.Get(p, "stackIcon"), "StageIcon"); }
        static bool HasIcon(Part p) { return IconOf(p) != null; }

        static bool Restage(List<WorkStep> steps, List<Part> parts, Undo undo)
        {
            var before = parts.Select(p => p.inverseStage).ToArray();
            var want = (int[])before.Clone();
            foreach (var s in steps)
            {
                int to = s.Int("to");
                if (s.Yes("new")) for (int i = 0; i < want.Length; i++) if (want[i] >= to) want[i]++;
                foreach (int i in s.Parts) if (i >= 0 && i < want.Length) want[i] = to;
            }
            var live = parts.ToArray();
            // The game keeps, per part, the stage the player chose by hand ("sqor" in a craft file, -1 when never moved).
            var manual = parts.Select(p => Int(p, "manualStageOffset", -1)).ToArray();
            undo.Steps.Add(() => { for (int i = 0; i < live.Length; i++) if (live[i] != null) { SetStage(live[i], before[i]); Set(live[i], "manualStageOffset", manual[i]); } });
            string how = SortStaging(parts, want);
            for (int i = 0; i < parts.Count; i++) if (parts[i].inverseStage != before[i]) Set(parts[i], "manualStageOffset", parts[i].inverseStage);
            // The game drops stages left empty, so the numbers can close up: judge each step by where its parts ended.
            foreach (var s in steps)
            {
                var ended = s.Parts.Where(i => i >= 0 && i < parts.Count).Select(i => parts[i].inverseStage).Distinct().ToList();
                // Numbers alone do not say: moving a lone part out of stage 0 closes that stage up and it reads 0 again. What it fires with does.
                var moved = s.Parts.Where(i => i >= 0 && i < parts.Count).Any(i => parts[i].inverseStage != before[i] || Mates(parts, before, i) != Mates(parts, null, i)) || s.Yes("new");
                int to = s.Int("to");
                if (ended.Count != 1) s.Result = "failed: the parts ended in stages " + string.Join(" and ", ended.Select(x => x.ToString()).ToArray());
                else if (!moved) s.Result = "failed: the game kept the part in stage " + ended[0];
                else s.Result = ended[0] == to ? "done" : "done (the game closed up an empty stage, so it is now stage " + ended[0] + ")";
                WorkLog.Write("workshop", "  stage -> " + s.Result + " [" + how + "]");
            }
            var v = FlightGlobals.ActiveVessel;
            if (HighLogic.LoadedSceneIsFlight && v != null)
                foreach (var s in steps.Where(x => x.Result.StartsWith("done")))
                {
                    int now = s.Parts.Count > 0 ? parts[s.Parts[0]].inverseStage : -1;
                    if (now >= v.currentStage) s.Result += " (note: stage " + now + " has already fired on this flight, so these will not fire by staging)";
                }
            return true;
        }

        /// <summary>Self-test only: puts parts in other stages without a work order, so the team finds the craft that way.</summary>
        internal static string TestRestage(Func<Part, int> to)
        {
            bool editor;
            var parts = Live(out editor);
            if (parts == null) return "no craft";
            string how = SortStaging(parts, parts.Select(to).ToArray());
            Changed(editor);
            WorkLog.Write("selftest", "staging scrambled on purpose [" + how + "]: " + StagingLine(parts));
            return StagingLine(parts);
        }

        /// <summary>The staged parts that share part i's stage (by the numbers given, or as the game has them now).</summary>
        static string Mates(List<Part> parts, int[] stages, int i)
        {
            var sb = new System.Text.StringBuilder();
            int mine = stages != null ? stages[i] : parts[i].inverseStage;
            for (int k = 0; k < parts.Count; k++) if (HasIcon(parts[k]) && (stages != null ? stages[k] : parts[k].inverseStage) == mine) sb.Append(k).Append(',');
            return sb.ToString();
        }

        static void SetStage(Part p, int stage)
        {
            p.inverseStage = stage;
        }

        /// <summary>
        /// Puts every part in the stage wanted (null: where the parts already say they are) and makes the staging list on
        /// screen agree. The game's own sort is tried first; any icon it leaves in the wrong stage is moved by hand.
        /// </summary>
        static string SortStaging(List<Part> parts, int[] want)
        {
            if (want == null) want = parts.Select(p => p.inverseStage).ToArray();
            object sm = StageManager;
            if (sm == null)
            {
                for (int i = 0; i < parts.Count; i++) SetStage(parts[i], want[i]);
                return "no staging list on screen, parts set directly";
            }
            int need = 0;
            for (int i = 0; i < parts.Count; i++) if (HasIcon(parts[i])) need = Math.Max(need, want[i] + 1);
            var stages = CraftReader.Get(sm, "Stages") as IList;
            int guard = 0;
            while (stages != null && stages.Count < need && guard++ < 40)
            {
                CraftReader.Call(sm, "AddStageAt", stages.Count);
                stages = CraftReader.Get(sm, "Stages") as IList;
            }
            for (int i = 0; i < parts.Count; i++) SetStage(parts[i], want[i]);
            CraftReader.Call(sm, "SortIcons", true);
            // Read back from the list on screen, and move by hand what the sort left behind. The game closes up empty
            // stages and renumbers the rest, so a stage wanted by number may not be there: stages are matched by their
            // order (lowest wanted to lowest on the list) and missing ones are added first.
            int byHand = 0;
            stages = CraftReader.Get(sm, "Stages") as IList;
            var wanted = new List<int>();
            for (int i = 0; i < parts.Count; i++) if (HasIcon(parts[i]) && !wanted.Contains(want[i])) wanted.Add(want[i]);
            wanted.Sort();
            guard = 0;
            while (stages != null && stages.Count < wanted.Count && guard++ < 40)
            {
                int had = stages.Count;
                CraftReader.Call(sm, "AddStageAt", had);
                stages = CraftReader.Get(sm, "Stages") as IList;
                if (stages != null && stages.Count == had && had > 0)
                {
                    try { CraftReader.Call(stages[had - 1], "AddStageAfter"); } catch (Exception e) { WorkLog.Write("workshop", "  AddStageAfter threw: " + e.Message); }
                    stages = CraftReader.Get(sm, "Stages") as IList;
                }
                if (stages == null || stages.Count == had) { WorkLog.Write("workshop", "  the game would not add a stage (" + had + " on the list, " + wanted.Count + " needed)"); break; }
                try { CraftReader.Call(sm, "UpdateStageGroups", true); } catch (Exception e) { WorkLog.Write("workshop", "  UpdateStageGroups threw: " + e.Message); }
                WorkLog.Write("workshop", "  stage added, the list now has " + stages.Count + ": " + string.Join(",", stages.Cast<object>().Select(x => Int(x, "inverseStageIndex").ToString()).ToArray()));
            }
            var ordered = stages == null ? new List<object>() : stages.Cast<object>().OrderBy(x => Int(x, "inverseStageIndex")).ToList();
            var final = (int[])want.Clone();
            for (int i = 0; i < parts.Count && stages != null; i++)
            {
                object icon = IconOf(parts[i]);
                if (icon == null) continue;
                object group = CraftReader.Get(icon, "Stage");
                int rank = wanted.IndexOf(want[i]);
                object target = rank >= 0 && rank < ordered.Count ? ordered[rank] : null;
                if (target == null) { WorkLog.Write("workshop", "  no stage for " + NameOf(parts[i]) + " (wanted " + want[i] + ", number " + (rank + 1) + " of " + wanted.Count + ", the list has " + ordered.Count + ")"); continue; }
                final[i] = Int(target, "inverseStageIndex");
                if (ReferenceEquals(group, target)) continue;
                if (group != null) CraftReader.Call(group, "RemoveIcon", icon, true);
                CraftReader.Call(target, "AddIcon", icon, true);
                byHand++;
            }
            want = final;
            if (byHand > 0)
            {
                foreach (var g in stages) CraftReader.Call(g, "SetPartIndices", true);
                for (int i = 0; i < parts.Count; i++) if (parts[i].inverseStage != want[i]) SetStage(parts[i], want[i]);
            }
            CraftReader.Call(sm, "DeleteEmptyStages");
            stages = CraftReader.Get(sm, "Stages") as IList;
            // Whatever the list now says is the truth the game will stage by.
            int differ = 0;
            for (int i = 0; i < parts.Count; i++)
            {
                object icon = IconOf(parts[i]);
                object group = icon != null ? CraftReader.Get(icon, "Stage") : null;
                if (group == null) continue;
                int shown = Int(group, "inverseStageIndex");
                if (shown >= 0 && shown != parts[i].inverseStage) { differ++; SetStage(parts[i], shown); }
            }
            return "game sort" + (byHand > 0 ? ", " + byHand + " icon(s) moved by hand" : "") + (differ > 0 ? ", " + differ + " part(s) renumbered to match the list" : "") + ", " + (stages != null ? stages.Count : 0) + " stages on the list";
        }

        // ------------------------------------------------------------ action groups

        internal static IEnumerable<object> ActionsOf(Part p, string module)
        {
            if (module == "")
            {
                var list = CraftReader.Get(p, "Actions") as IEnumerable;
                if (list != null) foreach (var a in list) if (a != null) yield return a;
                yield break;
            }
            if (p.Modules == null) yield break;
            foreach (PartModule m in p.Modules)
            {
                if (m == null || m.GetType().Name != module) continue;
                var list = CraftReader.Get(m, "Actions") as IEnumerable;
                if (list != null) foreach (var a in list) if (a != null) yield return a;
            }
        }

        static string Group(WorkStep s, List<Part> parts, bool editor, Undo undo)
        {
            string module = s.Arg("module"), name = s.Arg("actionname"), label = s.Arg("action");
            string group = WorkOrders.GroupName(s.Arg("group"));
            bool remove = s.Yes("remove");
            var gt = CraftReader.FindType("KSPActionGroup");
            if (gt == null) return "failed: the game's action groups could not be found";
            int flag;
            try { flag = Convert.ToInt32(Enum.Parse(gt, group)); } catch { return "failed: the game has no action group called " + group; }
            int changed = 0, missing = 0;
            foreach (int i in s.Parts)
            {
                if (i < 0 || i >= parts.Count) { missing++; continue; }
                var p = parts[i];
                var acts = ActionsOf(p, module).Where(a => CraftReader.Str(a, "name") == name).ToList();
                if (acts.Count > 1) { var exact = acts.Where(a => CraftReader.Clean(CraftReader.Str(a, "guiName")) == label).ToList(); if (exact.Count > 0) acts = exact; }
                if (acts.Count == 0) { missing++; WorkLog.Write("workshop", "  " + NameOf(p) + " (part " + i + ") has no action " + module + "." + name); continue; }
                foreach (var a in acts)
                {
                    var act = a;
                    int old = Int(act, "actionGroup", 0), oldDef = Int(act, "defaultActionGroup", 0);
                    int now = remove ? old & ~flag : old | flag;
                    Set(act, "actionGroup", now);
                    if (editor) Set(act, "defaultActionGroup", remove ? oldDef & ~flag : oldDef | flag);
                    undo.Steps.Add(() => { Set(act, "actionGroup", old); Set(act, "defaultActionGroup", oldDef); });
                    int read = Int(act, "actionGroup", 0);
                    bool held = remove ? (read & flag) == 0 : (read & flag) != 0;
                    WorkLog.Write("workshop", "  " + NameOf(p) + " (part " + i + ") " + module + "." + name + ": groups " + old + " -> " + read + (held ? "" : " NOT KEPT"));
                    if (held) changed++;
                }
            }
            if (changed == 0) return "failed: no part kept the change";
            return missing > 0 ? "done on " + changed + ", " + missing + " part(s) did not have the action" : "done";
        }

        // ------------------------------------------------------------ part settings

        internal static IEnumerable<object> Hosts(Part p, string module)
        {
            if (module == "") { yield return p; yield break; }
            if (p.Modules == null) yield break;
            foreach (PartModule m in p.Modules) if (m != null && m.GetType().Name == module) yield return m;
        }

        internal static object FieldOf(object host, string name)
        {
            var list = CraftReader.Get(host, "Fields") as IEnumerable;
            if (list == null) return null;
            foreach (var f in list) if (f != null && CraftReader.Str(f, "name") == name) return f;
            return null;
        }

        /// <summary>Writes a right-click setting the way the game's own slider would: set the value, then tell the part it changed.</summary>
        internal static bool WriteField(object field, object host, object value, bool editor)
        {
            object old = CraftReader.Call(field, "GetValue", host);
            var info = CraftReader.Get(field, "FieldInfo") as System.Reflection.FieldInfo;
            object fitted = Fit(value, info != null ? info.FieldType : old != null ? old.GetType() : value.GetType());
            if (info != null) info.SetValue(host, fitted); else CraftReader.Call(field, "SetValue", fitted, host);
            try
            {
                object ui = CraftReader.Get(field, editor ? "uiControlEditor" : "uiControlFlight");
                var changed = CraftReader.Get(ui, "onFieldChanged") as Delegate;
                if (changed != null) changed.DynamicInvoke(field, old);
            }
            catch (Exception e) { WorkLog.Write("workshop", "  the part's own change handler threw: " + (e.InnerException ?? e).Message); }
            return true;
        }

        internal static string Shown(object v) { return v == null ? "null" : v is float || v is double ? Convert.ToDouble(v).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) : v.ToString(); }

        /// <summary>
        /// Writes one setting on one part, whatever sort it is: a right-click slider, switch or list, or one of the
        /// switchers whose module name starts with "@". Null when the part has no such setting, otherwise whether the
        /// new value was kept. line is what goes in the log; undo puts the old value back.
        /// </summary>
        internal static bool? WriteSetting(Part p, string module, string name, string kind, string value, bool editor, out string line, out Action undo)
        {
            line = ""; undo = null;
            if (module.StartsWith("@"))
            {
                string was, now;
                string problem = Switchers.Write(p, module, name, value, editor, out was, out now, out undo);
                if (problem == null) return null;
                if (problem != "") { line = module + " " + name + ": " + problem; return false; }
                bool kept = kind == "range" ? Math.Abs(double.Parse(now, System.Globalization.CultureInfo.InvariantCulture) - double.Parse(value, System.Globalization.CultureInfo.InvariantCulture)) <= 0.011 * Math.Max(1, Math.Abs(double.Parse(now, System.Globalization.CultureInfo.InvariantCulture))) : now == value;
                line = module + " " + name + ": " + was + " -> " + now + (kept ? "" : " NOT KEPT (wanted " + value + ")");
                return kept;
            }
            foreach (var h in Hosts(p, module))
            {
                var host = h;
                var field = FieldOf(host, name);
                if (field == null) continue;
                object old = CraftReader.Call(field, "GetValue", host);
                object want;
                if (kind == "range") want = double.Parse(value, System.Globalization.CultureInfo.InvariantCulture);
                else if (kind == "toggle") want = value == "on";
                else
                {
                    object ui = CraftReader.Get(field, editor ? "uiControlEditor" : "uiControlFlight");
                    string[] raw;
                    var shown = CraftReader.Choices(ui, host, out raw);
                    int at = shown == null ? -1 : Array.IndexOf(shown, value);
                    if (at < 0) { line = (module == "" ? "part" : module) + "." + name + " no longer offers \"" + value + "\""; return false; }
                    want = old is string && raw != null ? (object)raw[at] : at;
                }
                WriteField(field, host, want, editor);
                undo = () => WriteField(field, host, old, editor);
                object read = CraftReader.Call(field, "GetValue", host);
                bool held = kind == "range" ? Math.Abs(Convert.ToDouble(read) - (double)want) < 1e-3 * Math.Max(1, Math.Abs((double)want)) : read != null && read.Equals(Fit(want, read.GetType()));
                line = (module == "" ? "part" : module) + "." + name + ": " + Shown(old) + " -> " + Shown(read) + (held ? "" : " NOT KEPT (wanted " + Shown(want) + ")");
                return held;
            }
            return null;
        }

        static string Setting(WorkStep s, List<Part> parts, bool editor, Undo undo)
        {
            string module = s.Arg("module"), name = s.Arg("field"), kind = s.Arg("kind"), value = s.Arg("value");
            int changed = 0, missing = 0;
            string why = "";
            foreach (int i in s.Parts)
            {
                if (i < 0 || i >= parts.Count) { missing++; continue; }
                var p = parts[i];
                string line; Action back;
                bool? held;
                try { held = WriteSetting(p, module, name, kind, value, editor, out line, out back); }
                catch (Exception e) { held = false; back = null; line = module + " " + name + " threw: " + e.Message; WorkLog.Write("workshop", "SETTING THREW on " + NameOf(p) + ": " + e); }
                if (back != null) undo.Steps.Add(back);
                if (held == null) { missing++; WorkLog.Write("workshop", "  " + NameOf(p) + " (part " + i + ") has no setting " + module + "." + name); continue; }
                WorkLog.Write("workshop", "  " + NameOf(p) + " (part " + i + ") " + line);
                if (held == true) changed++; else if (why == "") why = line;
            }
            if (changed == 0) return "failed: no part kept the new value" + (why != "" ? " (" + why + ")" : "");
            return missing > 0 ? "done on " + changed + ", " + missing + " part(s) did not have the setting" : "done";
        }

        /// <summary>One press of a right-click button on each part of the step. The game runs whatever the button does; there is nothing to read back.</summary>
        static string Press(WorkStep s, List<Part> parts, bool editor)
        {
            string module = s.Arg("module"), name = s.Arg("buttonname");
            int pressed = 0, missing = 0;
            string why = "";
            foreach (int i in s.Parts)
            {
                if (i < 0 || i >= parts.Count) { missing++; continue; }
                var p = parts[i];
                object button = null;
                foreach (var host in Hosts(p, module))
                {
                    var list = CraftReader.Get(host, "Events") as IEnumerable;
                    if (list == null) continue;
                    foreach (var e in list)
                        if (e != null && CraftReader.Str(e, "name") == name && CraftReader.Bool(e, "active") && CraftReader.Bool(e, editor ? "guiActiveEditor" : "guiActive")) { button = e; break; }
                    if (button != null) break;
                }
                if (button == null) { missing++; WorkLog.Write("workshop", "  " + NameOf(p) + " (part " + i + ") does not show the button " + module + "." + name + " now"); continue; }
                try
                {
                    Invoke(button, button.GetType(), "Invoke");
                    pressed++;
                    WorkLog.Write("workshop", "  " + NameOf(p) + " (part " + i + ") pressed " + (module == "" ? "part" : module) + "." + name + " (\"" + CraftReader.Clean(Names.Of(CraftReader.Str(button, "guiName"))) + "\" after the press)");
                }
                catch (Exception e) { if (why == "") why = e.Message; WorkLog.Write("workshop", "  " + NameOf(p) + " (part " + i + ") the button threw: " + e); }
            }
            if (pressed == 0) return "failed: " + (why != "" ? "the button threw: " + why : "no part shows that button now");
            return "done: pressed on " + pressed + (missing > 0 ? ", " + missing + " part(s) did not show the button" : "");
        }

        // ------------------------------------------------------------ maneuver nodes, through MechJeb's planner

        const System.Reflection.BindingFlags Every = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.DeclaredOnly;

        /// <summary>Calls a method by name and lets what it throws come out, so the log and the director see the real reason.</summary>
        internal static object Invoke(object target, Type type, string name, params object[] args)
        {
            for (var at = type ?? target.GetType(); at != null; at = at.BaseType)
                foreach (var mi in at.GetMethods(Every))
                {
                    if (mi.Name != name || mi.IsGenericMethodDefinition) continue;
                    var ps = mi.GetParameters();
                    if (ps.Length < args.Length) continue;
                    bool fits = true;
                    for (int i = 0; i < ps.Length && fits; i++)
                        fits = i >= args.Length ? ps[i].IsOptional : args[i] == null ? !ps[i].ParameterType.IsValueType : ps[i].ParameterType.IsInstanceOfType(args[i]);
                    if (!fits) continue;
                    var full = new object[ps.Length];
                    for (int i = 0; i < ps.Length; i++) full[i] = i < args.Length ? args[i] : ps[i].DefaultValue;
                    try { return mi.Invoke(mi.IsStatic ? null : target, full); }
                    catch (System.Reflection.TargetInvocationException e) { throw e.InnerException ?? e; }
                }
            throw new MissingMethodException((type ?? target.GetType()).Name + "." + name + " was not found (a different MechJeb version?)");
        }

        /// <summary>A field or property by name, static or not, private or not, from the type or its parents.</summary>
        internal static object Member(object target, Type type, string name)
        {
            for (var at = type ?? target.GetType(); at != null; at = at.BaseType)
            {
                var f = at.GetField(name, Every);
                if (f != null) return f.GetValue(f.IsStatic ? null : target);
                var p = at.GetProperty(name, Every);
                if (p != null && p.CanRead && p.GetIndexParameters().Length == 0) return p.GetValue(target, null);
            }
            return null;
        }

        static void SetVal(object op, string field, double value)
        {
            object e = Member(op, null, field);
            if (e == null) throw new MissingFieldException("MechJeb's " + op.GetType().Name + " has no " + field);
            if (!Set(e, "Val", value)) throw new MissingFieldException(field + ".Val could not be set");
        }

        static double D(WorkStep s, string key) { double v; return double.TryParse(s.Arg(key), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out v) ? v : 0; }

        internal static object MechJebCore(Vessel v, out string problem)
        {
            problem = "";
            var ext = CraftReader.FindType("MuMech.VesselExtensions");
            if (ext == null) { problem = "MechJeb is not installed"; return null; }
            object core = Invoke(null, ext, "GetMasterMechJeb", v);
            if (core == null) problem = "there is no working MechJeb unit on this craft";
            return core;
        }

        static object FindTarget(string name, Vessel me)
        {
            if (FlightGlobals.Bodies != null)
                foreach (var b in FlightGlobals.Bodies) if (b != null && string.Equals(CraftReader.Str(b, "bodyName"), name, StringComparison.OrdinalIgnoreCase)) return b;
            if (FlightGlobals.Vessels != null)
            {
                foreach (var o in FlightGlobals.Vessels) if (o != null && o != me && string.Equals(o.vesselName, name, StringComparison.OrdinalIgnoreCase)) return o;
                foreach (var o in FlightGlobals.Vessels) if (o != null && o != me && o.vesselName != null && o.vesselName.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0) return o;
            }
            return null;
        }

        static string[] TimeNames(string at, bool relative)
        {
            switch (at)
            {
                case "best": return new[] { "COMPUTED" };
                case "apoapsis": return new[] { "APOAPSIS" };
                case "periapsis": return new[] { "PERIAPSIS" };
                case "now": return new[] { "X_FROM_NOW" };
                case "altitude": return new[] { "ALTITUDE" };
                case "closest": return new[] { "CLOSEST_APPROACH" };
                case "an": return relative ? new[] { "REL_ASCENDING", "EQ_ASCENDING" } : new[] { "EQ_ASCENDING", "REL_ASCENDING" };
                case "dn": return relative ? new[] { "REL_DESCENDING", "EQ_DESCENDING" } : new[] { "EQ_DESCENDING", "REL_DESCENDING" };
                case "nearestnode": return relative ? new[] { "REL_NEAREST_AD", "EQ_NEAREST_AD" } : new[] { "EQ_NEAREST_AD", "REL_NEAREST_AD" };
                case "highestnode": return relative ? new[] { "REL_HIGHEST_AD", "EQ_HIGHEST_AD" } : new[] { "EQ_HIGHEST_AD", "REL_HIGHEST_AD" };
                default: return new string[0];
            }
        }

        static string Node(WorkStep s, Undo undo)
        {
            var v = FlightGlobals.ActiveVessel;
            if (!HighLogic.LoadedSceneIsFlight || v == null) return "failed: no craft is being flown";
            string problem;
            object core = MechJebCore(v, out problem);
            if (core == null) return "failed: " + problem;
            var ext = CraftReader.FindType("MuMech.VesselExtensions");
            object solver = CraftReader.Get(v, "patchedConicSolver");
            object unlocked = Invoke(null, ext, "patchedConicsUnlocked", v);
            if (solver == null || unlocked is bool && !(bool)unlocked) return "failed: maneuver nodes are not available on this craft in this save (the Tracking Station and Mission Control need their first upgrade)";
            string type = s.Arg("type"), at = s.Arg("at");

            if (s.Yes("clear"))
            {
                var old = (CraftReader.Get(solver, "maneuverNodes") as IEnumerable ?? new object[0]).Cast<object>().Select(n => new[] { CraftReader.Get(n, "UT"), CraftReader.Get(n, "DeltaV") }).ToList();
                Invoke(null, ext, "RemoveAllManeuverNodes", v);
                WorkLog.Write("workshop", "  cleared " + old.Count + " node(s) from the plan");
                undo.Steps.Add(() =>
                {
                    foreach (var o in old) { object n = Invoke(solver, null, "AddManeuverNode", o[0]); Set(n, "DeltaV", o[1]); }
                    CraftReader.Call(solver, "UpdateFlightPlan");
                });
            }

            object targetCtl = Member(core, null, "Target") ?? CraftReader.Call(core, "GetComputerModule", "MechJebModuleTargetController");
            bool vesselTarget = false;
            if (s.Arg("target") != "")
            {
                object t = FindTarget(s.Arg("target"), v);
                if (t == null) return "failed: there is no planet, moon or vessel called \"" + s.Arg("target") + "\"";
                vesselTarget = t is Vessel;
                try { Invoke(targetCtl, null, "Set", t); }
                catch (Exception e) { WorkLog.Write("workshop", "  MechJeb's target could not be set directly (" + e.Message + "), setting the game's target"); CraftReader.Call(FlightGlobals.fetch, "SetVesselTarget", t, false); }
                WorkLog.Write("workshop", "  target set to " + (vesselTarget ? ((Vessel)t).vesselName : CraftReader.Str(t, "bodyName")));
            }
            else vesselTarget = CraftReader.Get(targetCtl, "Target") is Vessel;

            string cls = s.Arg("op") != "" ? s.Arg("op") : WorkNodes.OperationClass(type);
            var opType = CraftReader.FindType("MuMech." + cls);
            if (opType == null) return "failed: this MechJeb has no " + cls;
            object op = Activator.CreateInstance(opType);
            switch (type)
            {
                case "apoapsis": SetVal(op, "NewApA", D(s, "altitude")); break;
                case "periapsis": SetVal(op, "NewPeA", D(s, "altitude")); break;
                case "ellipticize": SetVal(op, "NewApA", D(s, "ap")); SetVal(op, "NewPeA", D(s, "pe")); break;
                case "inclination": SetVal(op, "NewInc", D(s, "inclination")); break;
                case "semimajor": SetVal(op, "NewSma", D(s, "sma")); break;
                case "return": SetVal(op, "MoonReturnAltitude", D(s, "altitude")); break;
                case "resonant": case "relays": SetVal(op, "ResonanceNumerator", D(s, "num")); SetVal(op, "ResonanceDenominator", D(s, "den")); break;
                case "course": if (s.Arg("pe") != "") SetVal(op, "CourseCorrectFinalPeA", D(s, "pe")); break;
                case "transfer":
                    if (cls == "OperationGeneric") { Set(op, "Capture", vesselTarget || s.Yes("capture")); Set(op, "PlanCapture", s.Yes("capture")); Set(op, "Rendezvous", vesselTarget); }
                    else Set(op, "WaitForPhaseAngle", at == "best");
                    break;
            }

            // When to burn: MechJeb's own time selector for this kind of burn, put back afterwards (its planner window shares it).
            string note = "";
            object ts = Member(op, null, "_timeSelector");
            int prevRef = -1; double prevLead = 0, prevAlt = 0;
            if (ts != null)
            {
                var allowed = (Member(ts, null, "_allowedTimeRef") as Array ?? new object[0]).Cast<object>().Select(x => x.ToString()).ToList();
                bool relative = type == "plane" || type == "matchvelocity" || type == "transfer";
                int idx = -1;
                foreach (var name in TimeNames(at, relative)) { idx = allowed.IndexOf(name); if (idx >= 0) break; }
                prevRef = Int(ts, "_currentTimeRef", 0);
                prevLead = CraftReader.Num(Member(ts, null, "LeadTime"), "Val"); prevAlt = CraftReader.Num(Member(ts, null, "CircularizeAltitude"), "Val");
                if (idx < 0)
                {
                    idx = Math.Max(0, Math.Min(prevRef, allowed.Count - 1));
                    note = " (MechJeb does not offer \"" + at + "\" for this burn; it offers " + string.Join(", ", allowed.ToArray()).ToLowerInvariant() + ", and " + (allowed.Count > 0 ? allowed[idx].ToLowerInvariant() : "its default") + " was used)";
                }
                Set(ts, "_currentTimeRef", idx);
                if (at == "now") Set(Member(ts, null, "LeadTime"), "Val", D(s, "lead"));
                if (at == "altitude") Set(Member(ts, null, "CircularizeAltitude"), "Val", D(s, "ataltitude"));
                WorkLog.Write("workshop", "  " + cls + " time: " + (allowed.Count > 0 ? allowed[idx] : "?") + " of [" + string.Join(", ", allowed.ToArray()) + "]");
            }

            try
            {
                // Each node is planned from where the plan already ends, as MechJeb's own planner does.
                var have = (CraftReader.Get(solver, "maneuverNodes") as IEnumerable ?? new object[0]).Cast<object>().ToList();
                object orbit = have.Count > 0 ? CraftReader.Get(have[have.Count - 1], "nextPatch") : v.orbit;
                double ut = have.Count > 0 ? CraftReader.Num(have[have.Count - 1], "UT") : Planetarium.GetUniversalTime();
                if (orbit == null) return "failed: the flight plan after the last node could not be read";
                WorkLog.Write("workshop", "  planning " + cls + " from " + (have.Count > 0 ? "after node " + have.Count : "the present orbit") + " at UT " + ut.ToString("0") + ": Ap " + CraftReader.Num(orbit, "ApA").ToString("0") + " m, Pe " + CraftReader.Num(orbit, "PeA").ToString("0") + " m, inc " + CraftReader.Num(orbit, "inclination").ToString("0.00"));
                var made = Invoke(op, null, "MakeNodes", orbit, ut, targetCtl) as IEnumerable;
                string err = CraftReader.Clean(Convert.ToString(Invoke(op, null, "GetErrorMessage")));
                if (made == null || err != "") return "failed: MechJeb's planner says: " + (err != "" ? err : "it could not find a burn");
                var placed = new List<object>();
                double total = 0, first = -1;
                foreach (var mp in made)
                {
                    object dv = CraftReader.Get(mp, "dV"); double when = CraftReader.Num(mp, "UT");
                    object node = Invoke(null, ext, "PlaceManeuverNode", v, orbit, dv, when);
                    placed.Add(node);
                    double mag = CraftReader.Num(dv, "magnitude");
                    total += mag; if (first < 0) first = when;
                    WorkLog.Write("workshop", "  node placed at UT " + when.ToString("0.0") + " (in " + (when - Planetarium.GetUniversalTime()).ToString("0") + " s), " + mag.ToString("0.0") + " m/s, world dV " + dv + ", node dV " + CraftReader.Get(node, "DeltaV"));
                }
                if (placed.Count == 0) return "failed: MechJeb's planner returned no burn";
                undo.Steps.Add(() => { foreach (var n in placed) if (n != null) CraftReader.Call(n, "RemoveSelf"); });
                return "done: " + (placed.Count == 1 ? "one node" : placed.Count + " nodes") + ", " + total.ToString("0") + " m/s" + (placed.Count > 1 ? " in all" : "") + ", " + (placed.Count > 1 ? "first " : "") + "burn in " + EngMath.Dur(Math.Max(0, first - Planetarium.GetUniversalTime())) + note;
            }
            finally
            {
                if (ts != null && prevRef >= 0)
                {
                    Set(ts, "_currentTimeRef", prevRef);
                    Set(Member(ts, null, "LeadTime"), "Val", prevLead); Set(Member(ts, null, "CircularizeAltitude"), "Val", prevAlt);
                }
            }
        }

        static readonly object ExecUser = new object();

        /// <summary>Whether MechJeb's node executor can be reached on the craft being flown, without touching it (for the self-test and the log).</summary>
        public static string NodeExecProbe()
        {
            try
            {
                string problem;
                object core = MechJebCore(FlightGlobals.ActiveVessel, out problem);
                if (core == null) return "not reachable: " + problem;
                object exe = Member(core, null, "Node") ?? CraftReader.Call(core, "GetComputerModule", "MechJebModuleNodeExecutor");
                if (exe == null) return "not reachable: no node executor module";
                bool one = exe.GetType().GetMethod("ExecuteOneNode") != null, abort = exe.GetType().GetMethod("Abort") != null;
                return (one && abort ? "reachable" : "not reachable: methods missing") + " (" + exe.GetType().Name + ", state " + CraftReader.Get(exe, "State") + ", autowarp " + CraftReader.Bool(exe, "Autowarp") + ")";
            }
            catch (Exception e) { return "not reachable: " + e.Message; }
        }

        /// <summary>Hands the node(s) on the plan to MechJeb's node executor ("one", "all"), or stops it ("abort").</summary>
        public static string NodeExec(string what)
        {
            try
            {
                var v = FlightGlobals.ActiveVessel;
                if (!HighLogic.LoadedSceneIsFlight || v == null) return "No craft is being flown.";
                string problem;
                object core = MechJebCore(v, out problem);
                if (core == null) return "MechJeb cannot fly the node: " + problem + ".";
                object exe = Member(core, null, "Node") ?? CraftReader.Call(core, "GetComputerModule", "MechJebModuleNodeExecutor");
                if (exe == null) return "MechJeb's node executor could not be found on this craft.";
                int nodes = ((CraftReader.Get(CraftReader.Get(v, "patchedConicSolver"), "maneuverNodes") as IEnumerable) ?? new object[0]).Cast<object>().Count();
                if (what == "abort") { Invoke(exe, null, "Abort"); WorkLog.Write("workshop", "MechJeb node executor: Abort"); return "MechJeb has been told to stop. The node is still on the plan."; }
                if (nodes == 0) return "There is no maneuver node on the plan to execute.";
                Invoke(exe, null, what == "all" ? "ExecuteAllNodes" : "ExecuteOneNode", ExecUser);
                bool warp = CraftReader.Bool(exe, "Autowarp");
                WorkLog.Write("workshop", "MechJeb node executor: " + (what == "all" ? "ExecuteAllNodes" : "ExecuteOneNode") + ", " + nodes + " node(s) on the plan, autowarp " + warp + ", state " + CraftReader.Get(exe, "State"));
                return "MechJeb is flying " + (what == "all" && nodes > 1 ? "all " + nodes + " nodes" : "the next node") + ". " + (warp ? "It will warp to the burn by itself." : "Auto-warp is off in MechJeb, so warp to the burn yourself.") + " Press Stop MechJeb here, or touch the throttle controls in MechJeb, to take over.";
            }
            catch (Exception e) { WorkLog.Write("workshop", "NODE EXECUTOR THREW: " + e); return "MechJeb could not take the node: " + e.Message; }
        }

        // ------------------------------------------------------------ like-for-like part swaps (builder only)

        static double[] V3(string s)
        {
            var b = (s ?? "").Split(',');
            var v = new double[b.Length];
            for (int i = 0; i < b.Length; i++) double.TryParse(b[i].Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out v[i]);
            return v;
        }

        /// <summary>Turns a vector by a rotation written x,y,z,w.</summary>
        static double[] Rotate(double[] q, double[] v)
        {
            double x = q[0], y = q[1], z = q[2], w = q[3];
            double cx = y * v[2] - z * v[1], cy = z * v[0] - x * v[2], cz = x * v[1] - y * v[0];
            double dx = y * cz - z * cy, dy = z * cx - x * cz, dz = x * cy - y * cx;
            return new[] { v[0] + 2 * (w * cx + dx), v[1] + 2 * (w * cy + dy), v[2] + 2 * (w * cz + dz) };
        }

        /// <summary>
        /// Whether the new part can take the old one's place: every attach node in use must exist on it, and be in the same
        /// spot unless the part hangs by a single node (then the part is moved so that node meets). Empty when it fits.
        /// </summary>
        static string SwapFit(Part old, object prefab, bool isRoot, out double[] shift)
        {
            shift = null;
            var newNodes = (CraftReader.Get(prefab, "attachNodes") as IEnumerable ?? new object[0]).Cast<object>().ToList();
            var used = (CraftReader.Get(old, "attachNodes") as IEnumerable ?? new object[0]).Cast<object>().Where(n => CraftReader.Get(n, "attachedPart") as Part != null).ToList();
            bool onSurface = CraftReader.Get(CraftReader.Get(old, "srfAttachNode"), "attachedPart") as Part != null;
            if (onSurface && !CraftReader.Bool(CraftReader.Get(prefab, "attachRules"), "srfAttach")) return "the new part cannot be attached to a surface, and the old one is";
            double worst = 0; string worstId = ""; double[] off = null;
            foreach (var n in used)
            {
                string id = CraftReader.Str(n, "id");
                var m = newNodes.FirstOrDefault(x => CraftReader.Str(x, "id") == id);
                if (m == null) return "the new part has no \"" + id + "\" attach node, so " + NameOf((Part)CraftReader.Get(n, "attachedPart")) + " would be left hanging";
                var a = CraftReader.Vec(CraftReader.Get(n, "position")); var b = CraftReader.Vec(CraftReader.Get(m, "position"));
                double d = Math.Sqrt((a[0] - b[0]) * (a[0] - b[0]) + (a[1] - b[1]) * (a[1] - b[1]) + (a[2] - b[2]) * (a[2] - b[2]));
                if (d > worst) { worst = d; worstId = id; off = new[] { a[0] - b[0], a[1] - b[1], a[2] - b[2] }; }
            }
            if (worst <= 0.02) return "";
            if (used.Count == 1 && !onSurface && !isRoot) { shift = off; return ""; }
            return "it is a different length (" + worst.ToString("0.00") + " m at the \"" + worstId + "\" node), so the parts beyond it would have to move: swap this one by hand";
        }

        static bool SwapParts(string orderId, List<WorkStep> steps, List<Part> parts, bool editor, Undo undo)
        {
            if (!editor || EditorLogic.fetch == null || EditorLogic.fetch.ship == null) { foreach (var s in steps) s.Result = "failed: parts can only be swapped in the builder"; return false; }
            var before = CraftReader.Call(EditorLogic.fetch.ship, "SaveShip") as ConfigNode;
            if (before == null) { foreach (var s in steps) s.Result = "failed: the craft could not be written out"; return false; }
            var craft = before.CreateCopy();
            var nodes = craft.GetNodes("PART");
            if (nodes.Length != parts.Count) { foreach (var s in steps) s.Result = "failed: the craft file lists " + nodes.Length + " parts and the builder " + parts.Count; return false; }
            var renames = new Dictionary<string, string>();
            int swapped = 0;
            foreach (var s in steps)
            {
                string newName = s.Arg("newname");
                object info = Invoke(null, typeof(PartLoader), "getPartInfoByName", newName);
                object prefab = CraftReader.Get(info, "partPrefab");
                if (prefab == null) { s.Result = "failed: the game has no part called " + newName; continue; }
                var shifts = new Dictionary<int, double[]>();
                string problem = "";
                foreach (int i in s.Parts)
                {
                    double[] shift;
                    problem = SwapFit(parts[i], prefab, i == 0 || parts[i] == EditorLogic.fetch.ship.parts[0], out shift);
                    if (problem != "") { problem = NameOf(parts[i]) + " (part " + i + "): " + problem; break; }
                    if (shift != null) shifts[i] = shift;
                }
                if (problem != "") { s.Result = "failed: " + problem; WorkLog.Write("workshop", "  swap refused: " + problem); continue; }
                foreach (int i in s.Parts)
                {
                    var n = nodes[i];
                    string oldRef = n.GetValue("part") ?? "";
                    int cut = oldRef.LastIndexOf('_');
                    if (cut < 0) { s.Result = "failed: the craft file names part " + i + " oddly (" + oldRef + ")"; break; }
                    string newRef = newName + oldRef.Substring(cut);
                    renames[oldRef] = newRef;
                    n.RemoveNodes("MODULE"); n.RemoveNodes("RESOURCE");
                    n.SetValue("modCost", "0"); n.SetValue("modMass", "0"); n.SetValue("modSize", "0,0,0");
                    double[] shift;
                    if (shifts.TryGetValue(i, out shift))
                    {
                        var pos = V3(n.GetValue("pos")); var rot = V3(n.GetValue("rot"));
                        if (pos.Length == 3 && rot.Length == 4)
                        {
                            var w = Rotate(rot, shift);
                            n.SetValue("pos", (pos[0] + w[0]).ToString("G9", System.Globalization.CultureInfo.InvariantCulture) + "," + (pos[1] + w[1]).ToString("G9", System.Globalization.CultureInfo.InvariantCulture) + "," + (pos[2] + w[2]).ToString("G9", System.Globalization.CultureInfo.InvariantCulture));
                            n.SetValue("attPos0", n.GetValue("pos"));
                        }
                    }
                    WorkLog.Write("workshop", "  swap part " + i + ": " + oldRef + " -> " + newRef + (shifts.ContainsKey(i) ? ", moved " + Math.Sqrt(shift[0] * shift[0] + shift[1] * shift[1] + shift[2] * shift[2]).ToString("0.00") + " m so its one attach node meets" : ""));
                    swapped++;
                }
                if (s.Result == "") s.Result = "pending";
            }
            if (swapped == 0) { foreach (var s in steps) if (s.Result == "pending") s.Result = "failed: nothing to swap"; return false; }
            // Every mention of a swapped part elsewhere in the file (links, attach nodes, symmetry) follows its new name.
            foreach (var n in nodes)
                foreach (ConfigNode.Value val in n.values)
                    if (val.name == "part" || val.name == "link" || val.name == "attN" || val.name == "srfN" || val.name == "sym")
                        foreach (var kv in renames) if (val.value != null && val.value.EndsWith(kv.Key)) val.value = val.value.Substring(0, val.value.Length - kv.Key.Length) + kv.Value;
            Directory.CreateDirectory(LogDir);
            string beforeFile = Path.Combine(LogDir, "before-" + orderId + ".craft"), afterFile = Path.Combine(LogDir, "swap-" + orderId + ".craft");
            before.Save(beforeFile); craft.Save(afterFile);
            foreach (var old in Directory.GetFiles(LogDir, "*.craft").OrderByDescending(f => File.GetLastWriteTimeUtc(f)).Skip(12)) try { File.Delete(old); } catch { }
            undo.BeforeCraft = beforeFile;
            Invoke(null, typeof(EditorLogic), "LoadShipFromFile", afterFile);
            bool ed;
            var now = Live(out ed);
            foreach (var s in steps.Where(x => x.Result == "pending"))
            {
                bool there = now != null && now.Count == parts.Count && s.Parts.All(i => now[i] != null && now[i].partInfo != null && now[i].partInfo.name == s.Arg("newname"));
                s.Result = there ? "done" : "failed: after the reload the builder does not show the new part there (" + (now == null ? "no craft" : now.Count + " parts") + ")";
                WorkLog.Write("workshop", "  swap -> " + s.Result);
            }
            return true;
        }

        // ------------------------------------------------------------ kOS scripts

        static string ScriptDir { get { return Path.Combine(KSPUtil.ApplicationRootPath, "Ships/Script"); } }

        /// <summary>The boot files kOS offers on this processor right now (its own list), for the log and the self-test.</summary>
        public static string[] BootOptions(object proc)
        {
            object field = FieldOf(proc, "bootFile");
            object ui = CraftReader.Get(field, HighLogic.LoadedScene == GameScenes.EDITOR ? "uiControlEditor" : "uiControlFlight") ?? CraftReader.Get(field, "uiControlEditor");
            return CraftReader.Get(ui, "options") as string[] ?? new string[0];
        }

        public static List<object> KosProcessors(Part p)
        {
            var list = new List<object>();
            if (p != null && p.Modules != null) foreach (PartModule m in p.Modules) if (m != null && m.GetType().Name == "kOSProcessor") list.Add(m);
            return list;
        }

        static string Script(WorkStep s, List<Part> parts, bool editor, Undo undo)
        {
            var kos = CraftReader.FindType("kOS.Module.kOSProcessor");
            if (kos == null) return "failed: kOS is not installed";
            string file = WorkOrders.ScriptFile(s.Arg("name")), code = s.Arg("code");
            bool boot = s.Yes("boot");
            string dir = boot ? Path.Combine(ScriptDir, "boot") : ScriptDir, path = Path.Combine(dir, file);
            // The name is made from letters, digits and underscores only, so the file cannot land anywhere but the kOS script folder.
            if (Path.GetFileName(path) != file || !Path.GetFullPath(path).StartsWith(Path.GetFullPath(ScriptDir), StringComparison.OrdinalIgnoreCase)) return "failed: the file name is not safe";
            Directory.CreateDirectory(dir);
            string oldText = File.Exists(path) ? File.ReadAllText(path) : null;
            File.WriteAllText(path, code.Replace("\r", "").Replace("\n", Environment.NewLine) + Environment.NewLine);
            WorkLog.Write("workshop", "  script written: " + path + " (" + code.Length + " characters" + (oldText != null ? ", replacing an older file of that name" : "") + ")");
            undo.Steps.Add(() => { try { if (oldText != null) File.WriteAllText(path, oldText); else if (File.Exists(path)) File.Delete(path); } catch (Exception e) { WorkLog.Write("workshop", "could not put the script file back: " + e.Message); } });
            if (!boot) return "done";

            try { Invoke(null, kos, "SetBootListDirty"); } catch (Exception e) { WorkLog.Write("workshop", "  kOS boot list could not be refreshed: " + e.Message); }
            string value = "/boot/" + file;
            int set = 0;
            foreach (int i in s.Parts)
            {
                if (i < 0 || i >= parts.Count) continue;
                foreach (var m in KosProcessors(parts[i]))
                {
                    var proc = m;
                    object was = CraftReader.Get(proc, "bootFile");
                    if (!Set(proc, "bootFile", value)) continue;
                    undo.Steps.Add(() => Set(proc, "bootFile", was));
                    set++;
                    WorkLog.Write("workshop", "  " + NameOf(parts[i]) + " (part " + i + ") kOS boot file: " + was + " -> " + value);
                    // kOS rebuilds its list of boot files on its next update. If it names our file differently, follow its spelling.
                    later.Add(() =>
                    {
                        var options = BootOptions(proc);
                        string now = Convert.ToString(CraftReader.Get(proc, "bootFile"));
                        string match = options.FirstOrDefault(o => o == now) ?? options.FirstOrDefault(o => o != null && o.Replace('\\', '/').EndsWith("/" + file, StringComparison.OrdinalIgnoreCase)) ?? options.FirstOrDefault(o => o != null && o.EndsWith(file, StringComparison.OrdinalIgnoreCase));
                        if (match != null && match != now) { Set(proc, "bootFile", match); WorkLog.Write("workshop", "  kOS lists the boot file as \"" + match + "\": using that spelling"); }
                        else WorkLog.Write("workshop", "  kOS boot list now: [" + string.Join(", ", options) + "], processor has \"" + now + "\"" + (match == null ? " (NOT ON THE LIST)" : ""));
                    });
                }
            }
            laterAt = Time.realtimeSinceStartup + 0.7f;
            if (set == 0) return "failed: the script was written, but no kOS processor on the craft took it as its boot file";
            return editor ? "done" : "done (it starts the next time the kOS processor boots: switch it off and on, or reload the craft)";
        }
    }
}
