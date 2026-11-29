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

        static float glowUntil;
        static readonly List<Part> glowing = new List<Part>();

        public static void Tick()
        {
            try
            {
                string scene = HighLogic.LoadedScene.ToString().ToLowerInvariant();
                string ut = "";
                try { if (HighLogic.LoadedSceneIsFlight || HighLogic.LoadedScene == GameScenes.EDITOR) ut = " UT " + Planetarium.GetUniversalTime().ToString("0"); } catch { }
                context = scene + ut;
                if (glowing.Count > 0 && Time.realtimeSinceStartup > glowUntil) Glow(null);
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

        class Undo { public int Parts; public string Scene = ""; public List<Action> Steps = new List<Action>(); public bool Staging; }
        static readonly Dictionary<string, Undo> undos = new Dictionary<string, Undo>();

        public static bool Apply(WorkOrder o)
        {
            bool editor;
            var parts = Live(out editor);
            var todo = o.Steps.Where(s => s.Ok && s.Result == "").ToList();
            if (parts == null) { foreach (var s in todo) s.Result = "no craft is loaded"; WorkLog.Write("workshop", "apply " + o.Id + ": no craft is loaded"); return false; }
            if (parts.Count != o.PartCount)
            {
                foreach (var s in todo) s.Result = "the craft has " + parts.Count + " parts now, the order was written for " + o.PartCount;
                WorkLog.Write("workshop", "apply " + o.Id + ": part count " + parts.Count + " does not match the order's " + o.PartCount);
                return false;
            }
            var undo = new Undo { Parts = parts.Count, Scene = HighLogic.LoadedScene.ToString() };
            WorkLog.Write("workshop", "apply " + o.Id + " in " + (editor ? "the builder" : "flight") + " on " + parts.Count + " parts. Staging before: " + StagingLine(parts));
            bool staged = false;
            // Staging is done in one go so that several moves in one order land together.
            var stageSteps = todo.Where(s => s.Do == "stage").ToList();
            if (stageSteps.Count > 0)
            {
                try { staged = Restage(stageSteps, parts, undo); }
                catch (Exception e) { foreach (var s in stageSteps) if (s.Result == "") s.Result = "failed: " + e.Message; WorkLog.Write("workshop", "STAGING THREW: " + e); }
            }
            foreach (var s in todo.Where(x => x.Do != "stage"))
            {
                try { s.Result = Do(s, parts, editor, undo); }
                catch (Exception e) { s.Result = "failed: " + e.Message; WorkLog.Write("workshop", "STEP THREW (" + s.Do + "): " + e); }
                WorkLog.Write("workshop", "  " + s.Do + " -> " + s.Result);
            }
            undo.Staging = staged;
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
            if (parts == null || parts.Count != u.Parts || u.Scene != HighLogic.LoadedScene.ToString())
            {
                WorkLog.Write("workshop", "undo " + o.Id + ": refused, the craft is not the one it was applied to (" + (parts == null ? "none" : parts.Count + " parts") + " now, " + u.Parts + " then, scene " + HighLogic.LoadedScene + " / " + u.Scene + ")");
                return false;
            }
            int failed = 0;
            for (int i = u.Steps.Count - 1; i >= 0; i--)
                try { u.Steps[i](); } catch (Exception e) { failed++; WorkLog.Write("workshop", "undo step threw: " + e.Message); }
            if (u.Staging) SortStaging(parts, null);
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
            undo.Steps.Add(() => { for (int i = 0; i < live.Length; i++) if (live[i] != null) SetStage(live[i], before[i]); });
            string how = SortStaging(parts, want);
            // The game drops stages left empty, so the numbers can close up: judge each step by where its parts ended.
            foreach (var s in steps)
            {
                var ended = s.Parts.Where(i => i >= 0 && i < parts.Count).Select(i => parts[i].inverseStage).Distinct().ToList();
                var moved = s.Parts.Where(i => i >= 0 && i < parts.Count).Any(i => parts[i].inverseStage != before[i]) || s.Yes("new");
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

        static void SetStage(Part p, int stage)
        {
            p.inverseStage = stage;
            Set(p, "originalStage", stage);
            int def = Int(p, "defaultInverseStage", stage);
            Set(p, "manualStageOffset", stage - def);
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
            // Read back from the list on screen, and move by hand what the sort left behind.
            int byHand = 0;
            stages = CraftReader.Get(sm, "Stages") as IList;
            for (int i = 0; i < parts.Count && stages != null; i++)
            {
                object icon = IconOf(parts[i]);
                if (icon == null) continue;
                object group = CraftReader.Get(icon, "Stage");
                if (group != null && Int(group, "inverseStageIndex") == want[i]) continue;
                object target = null;
                foreach (var g in stages) if (Int(g, "inverseStageIndex") == want[i]) { target = g; break; }
                if (target == null) { WorkLog.Write("workshop", "  no stage " + want[i] + " on the list for " + NameOf(parts[i])); continue; }
                if (group != null) CraftReader.Call(group, "RemoveIcon", icon, true);
                CraftReader.Call(target, "AddIcon", icon, true);
                byHand++;
            }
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

        static string Setting(WorkStep s, List<Part> parts, bool editor, Undo undo)
        {
            string module = s.Arg("module"), name = s.Arg("field"), kind = s.Arg("kind"), value = s.Arg("value");
            int changed = 0, missing = 0;
            foreach (int i in s.Parts)
            {
                if (i < 0 || i >= parts.Count) { missing++; continue; }
                var p = parts[i];
                bool any = false;
                foreach (var h in Hosts(p, module))
                {
                    var host = h;
                    var field = FieldOf(host, name);
                    if (field == null) continue;
                    any = true;
                    object old = CraftReader.Call(field, "GetValue", host);
                    object want;
                    if (kind == "range") want = double.Parse(value, System.Globalization.CultureInfo.InvariantCulture);
                    else if (kind == "toggle") want = value == "on";
                    else
                    {
                        object ui = CraftReader.Get(field, editor ? "uiControlEditor" : "uiControlFlight");
                        var options = CraftReader.Get(ui, "options") as string[]; var display = CraftReader.Get(ui, "display") as string[];
                        var shown = display != null && options != null && display.Length == options.Length ? display : options;
                        int at = shown == null ? -1 : Array.FindIndex(shown, x => CraftReader.Clean(x) == value);
                        if (at < 0) { WorkLog.Write("workshop", "  " + NameOf(p) + " no longer offers \"" + value + "\" for " + name); continue; }
                        want = old is int ? (object)at : options[at];
                    }
                    WriteField(field, host, want, editor);
                    undo.Steps.Add(() => WriteField(field, host, old, editor));
                    object read = CraftReader.Call(field, "GetValue", host);
                    bool held = kind == "range" ? Math.Abs(Convert.ToDouble(read) - (double)want) < 1e-3 * Math.Max(1, Math.Abs((double)want)) : read != null && read.Equals(Fit(want, read.GetType()));
                    WorkLog.Write("workshop", "  " + NameOf(p) + " (part " + i + ") " + (module == "" ? "part" : module) + "." + name + ": " + Shown(old) + " -> " + Shown(read) + (held ? "" : " NOT KEPT (wanted " + Shown(want) + ")"));
                    if (held) changed++;
                    break;
                }
                if (!any) { missing++; WorkLog.Write("workshop", "  " + NameOf(p) + " (part " + i + ") has no setting " + module + "." + name); }
            }
            if (changed == 0) return "failed: no part kept the new value";
            return missing > 0 ? "done on " + changed + ", " + missing + " part(s) did not have the setting" : "done";
        }
    }
}
