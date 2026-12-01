using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace KerbalNews
{
    /// <summary>Something a part can be told to do (a right-click action that can sit in an action group).</summary>
    public class CraftAction
    {
        public string Module = "", Name = "", Label = "";
        /// <summary>The action groups it is in now, by the game's names ("Light, Custom01"); empty when in none.</summary>
        public string Groups = "";
    }

    /// <summary>A setting in a part's right-click window that can be changed: a slider, a switch or a choice.</summary>
    public class CraftSetting
    {
        public string Module = "", Name = "", Label = "";
        /// <summary>range, toggle or option.</summary>
        public string Kind = "";
        public double Min, Max, Step;
        public List<string> Options = new List<string>();
        /// <summary>What it is set to now: a number, "on"/"off", or the chosen option.</summary>
        public string Value = "";
        public string Units = "";

        public string Range { get { return Kind == "range" ? EngNum(Min) + " to " + EngNum(Max) + Units : Kind == "toggle" ? (Options.Count == 2 ? "on = " + Options[1] + " / off = " + Options[0] : "on/off") : string.Join("|", Options.Take(Module.StartsWith("@") ? 20 : 8).ToArray()) + (Options.Count > (Module.StartsWith("@") ? 20 : 8) ? "|..." : ""); } }
        public static string EngNum(double v) { return Math.Abs(v - Math.Round(v)) < 1e-6 ? Math.Round(v).ToString("0", CultureInfo.InvariantCulture) : v.ToString("0.##", CultureInfo.InvariantCulture); }
    }

    /// <summary>One change on a work order. The team fills in Do and Args; everything else is worked out here from the real craft.</summary>
    public class WorkStep
    {
        public string Do = "";
        public Dictionary<string, string> Args = new Dictionary<string, string>();
        /// <summary>The parts it touches, as indexes into the craft sheet it was checked against.</summary>
        public List<int> Parts = new List<int>();
        /// <summary>What it does in plain words, a smaller line of consequences, and why it cannot be done (empty when it can).</summary>
        public string Text = "", Detail = "", Problem = "";
        /// <summary>After Apply: what happened ("done", or what went wrong).</summary>
        public string Result = "";
        /// <summary>A change that can stage the craft or light an engine: shown marked.</summary>
        public bool Flag;
        public bool Skip;

        public string Arg(string key, string def = "") { string v; return Args.TryGetValue(key, out v) && v != null ? v : def; }
        public int Int(string key, int def = -1)
        {
            double d;
            return double.TryParse(Arg(key), NumberStyles.Float, CultureInfo.InvariantCulture, out d) ? (int)Math.Round(d) : def;
        }
        public bool Yes(string key) { string v = Arg(key).ToLowerInvariant(); return v == "true" || v == "yes" || v == "1"; }
        public bool Ok { get { return Problem == "" && !Skip; } }

        public void Save(DataNode n)
        {
            n.Add("do", Do); n.AddText("text", Text); n.AddText("detail", Detail); n.AddText("problem", Problem); n.AddText("result", Result);
            n.Add("flag", Flag ? "1" : "0"); n.Add("skip", Skip ? "1" : "0");
            n.Add("parts", string.Join(",", Parts.Select(p => p.ToString(CultureInfo.InvariantCulture)).ToArray()));
            foreach (var kv in Args) { var a = n.AddNode("ARG"); a.Add("k", kv.Key); a.AddText("v", kv.Value); }
        }

        public static WorkStep Load(DataNode n)
        {
            var s = new WorkStep { Do = n.Get("do"), Text = n.GetText("text"), Detail = n.GetText("detail"), Problem = n.GetText("problem"), Result = n.GetText("result"), Flag = n.Get("flag") == "1", Skip = n.Get("skip") == "1" };
            foreach (var p in (n.Get("parts") ?? "").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries)) { int i; if (int.TryParse(p, out i)) s.Parts.Add(i); }
            foreach (var a in n.GetNodes("ARG")) s.Args[a.Get("k")] = a.GetText("v");
            return s;
        }
    }

    /// <summary>A list of changes to a craft that the team proposes and the director applies.</summary>
    public class WorkOrder
    {
        public string Id = "", Craft = "", VesselId = "", Title = "", Scene = "";
        /// <summary>proposed, applied, undone, cancelled, or stale (the craft changed before it was applied).</summary>
        public string Status = "proposed";
        public double UT, AppliedUT;
        /// <summary>How many parts the craft had when the order was checked: an order is only applied to the craft it was written for.</summary>
        public int PartCount;
        public List<WorkStep> Steps = new List<WorkStep>();
        /// <summary>One line on the craft before and after ("4,210 m/s in 5 stages"), filled in on Apply.</summary>
        public string Before = "", After = "";
        public List<string> Warnings = new List<string>();

        public int Doable { get { return Steps.Count(s => s.Ok); } }

        public void Save(DataNode n)
        {
            n.Add("id", Id); n.AddText("craft", Craft); n.Add("vessel", VesselId); n.AddText("title", Title); n.Add("scene", Scene); n.Add("status", Status);
            n.Add("ut", UT); n.Add("applied", AppliedUT); n.Add("parts", PartCount); n.AddText("before", Before); n.AddText("after", After);
            foreach (var w in Warnings) n.AddText("warn", w);
            foreach (var s in Steps) s.Save(n.AddNode("STEP"));
        }

        public static WorkOrder Load(DataNode n)
        {
            var o = new WorkOrder
            {
                Id = n.Get("id"), Craft = n.GetText("craft"), VesselId = n.Get("vessel") ?? "", Title = n.GetText("title"), Scene = n.Get("scene") ?? "", Status = n.Get("status") ?? "proposed",
                UT = n.GetDouble("ut"), AppliedUT = n.GetDouble("applied"), PartCount = (int)n.GetDouble("parts"), Before = n.GetText("before"), After = n.GetText("after"),
            };
            foreach (var w in n.GetAll("warn")) o.Warnings.Add(TextCodec.Decode(w));
            foreach (var s in n.GetNodes("STEP")) o.Steps.Add(WorkStep.Load(s));
            return o;
        }
    }

    /// <summary>
    /// Turns what the team asked for into checked changes. The team never touches the craft: it names parts and picks from
    /// a fixed menu of changes, and everything here is tested against the craft sheet read from the game. A step that
    /// cannot be done keeps its reason and is left out when the order is applied.
    /// </summary>
    public static class WorkOrders
    {
        public const int MaxSteps = 12, MaxScript = 6000, MaxRenames = 80;
        /// <summary>Whether kOS is in the game (set by the game layer at start).</summary>
        public static bool KosInstalled;
        public static readonly string[] Kinds = { "stage", "group", "set", "program", "unprogram", "node", "swap", "script", "press", "rename" };

        /// <summary>The game's action groups: its own name, what the director calls it, and the words the team may use for it.</summary>
        static readonly string[][] Groups =
        {
            new[] { "Stage", "staging (Space)", "stage", "staging", "space" }, new[] { "Gear", "the Gear key (G)", "gear", "g", "landing gear" }, new[] { "Light", "the Lights key (U)", "light", "lights", "u" },
            new[] { "RCS", "the RCS key (R)", "rcs", "r" }, new[] { "SAS", "the SAS key (T)", "sas", "t" }, new[] { "Brakes", "the Brakes key (B)", "brakes", "brake", "b" }, new[] { "Abort", "the Abort key (Backspace)", "abort", "backspace" },
        };

        /// <summary>The game's name for an action group from whatever the team wrote ("3", "AG3", "custom 3", "lights"), or "".</summary>
        public static string GroupName(string said)
        {
            string s = (said ?? "").Trim().ToLowerInvariant().Replace("action group", "").Replace("group", "").Replace("custom", "").Replace("ag", "").Replace("key", "").Replace(" ", "");
            int n;
            if (int.TryParse(s, out n) && n >= 1 && n <= 10) return "Custom" + n.ToString("00");
            string raw = (said ?? "").Trim().ToLowerInvariant();
            foreach (var g in Groups) if (g.Skip(2).Contains(raw) || g[0].ToLowerInvariant() == raw) return g[0];
            return "";
        }

        public static string GroupWords(string name)
        {
            if (name.StartsWith("Custom")) { int n; return int.TryParse(name.Substring(6), out n) ? "action group " + n + " (key " + (n == 10 ? 0 : n) + ")" : name; }
            foreach (var g in Groups) if (g[0] == name) return g[1];
            return name;
        }

        static string Norm(string s) { return (s ?? "").Trim().ToLowerInvariant(); }

        /// <summary>The parts a step names: by title or internal name, narrowed by stage ("in") and by what they are attached to ("on").</summary>
        public static List<int> Find(CraftSheet sheet, WorkStep step, out string problem)
        {
            problem = "";
            string want = Norm(step.Arg("part"));
            var found = new List<int>();
            if (sheet == null || want == "") { problem = "no part was named"; return found; }
            Func<Func<CraftPart, bool>, List<int>> pick = f => sheet.Parts.Select((p, i) => new { p, i }).Where(x => f(x.p)).Select(x => x.i).ToList();
            found = pick(p => Norm(p.Title) == want || Norm(p.Name) == want);
            if (found.Count == 0 && want.EndsWith("s")) { string one = want.Substring(0, want.Length - 1); found = pick(p => Norm(p.Title) == one); }
            if (found.Count == 0) found = pick(p => Norm(p.Title).Contains(want) || Norm(p.Name).Contains(want));
            if (found.Count == 0) { problem = "there is no part called \"" + step.Arg("part") + "\" on this craft"; return found; }
            // More than one kind of part matching a loose name is a guess: make the team say which.
            var titles = found.Select(i => sheet.Parts[i].Title).Distinct().ToList();
            if (titles.Count > 1) { problem = "\"" + step.Arg("part") + "\" fits more than one part (" + string.Join(", ", titles.Take(4).ToArray()) + "): name one exactly"; return new List<int>(); }
            int stage = step.Int("in");
            if (step.Arg("in") != "")
            {
                var inStage = found.Where(i => sheet.Parts[i].Stage == stage).ToList();
                if (inStage.Count == 0) { problem = "no " + titles[0] + " is in stage " + stage + " (they are in stage " + string.Join(", ", found.Select(i => sheet.Parts[i].Stage).Distinct().OrderBy(x => x).Select(x => x.ToString()).ToArray()) + ")"; return new List<int>(); }
                found = inStage;
            }
            string on = Norm(step.Arg("on"));
            if (on != "")
            {
                var onIt = found.Where(i => { int p = sheet.Parts[i].Parent; return p >= 0 && p < sheet.Parts.Count && Norm(sheet.Parts[p].Title).Contains(on); }).ToList();
                if (onIt.Count == 0) { problem = "no " + titles[0] + " is attached to \"" + step.Arg("on") + "\""; return new List<int>(); }
                found = onIt;
            }
            return found;
        }

        public static string Named(CraftSheet sheet, List<int> parts)
        {
            if (parts.Count == 0) return "nothing";
            string title = sheet.Parts[parts[0]].Title;
            return parts.Count == 1 ? title : parts.Count + "× " + title;
        }

        /// <summary>Reads the team's "order" object and checks every step against the craft. Null when there is nothing in it.</summary>
        public static WorkOrder Parse(object json, CraftSheet sheet, string craft, string vesselId, string scene, double ut, IEnumerable<CraftProgram> programs = null, EngSnapshot snap = null, Func<List<CraftPart>> catalog = null)
        {
            var o = Json.Obj(json);
            if (o == null || sheet == null && snap == null) return null;
            var steps = Json.Arr(o.ContainsKey("steps") ? o["steps"] : null);
            if (steps == null || steps.Count == 0) return null;
            var order = new WorkOrder { Id = "w" + Guid.NewGuid().ToString("N").Substring(0, 8), Craft = craft ?? "", VesselId = vesselId ?? "", Scene = scene ?? "", UT = ut, PartCount = sheet != null ? sheet.Parts.Count : 0, Title = ResponseParser.Clip(Json.Str(o, "title", "").Trim(), 80) };
            int others = 0, renames = 0;
            foreach (var raw in steps)
            {
                var so = Json.Obj(raw);
                if (so == null) continue;
                // A fleet can be renamed in one order: renames have their own, larger limit.
                bool rename = Norm(Json.Str(so, "do", "")) == "rename";
                if (rename ? ++renames > MaxRenames : ++others > MaxSteps) continue;
                var step = new WorkStep();
                foreach (var kv in so)
                {
                    if (kv.Value == null) continue;
                    // A list or an object (a program's tests and actions) is kept as written, to be read by the check.
                    if (kv.Value is Dictionary<string, object> || kv.Value is List<object>) { string j = Json.Write(kv.Value); if (j.Length <= 2400) step.Args[kv.Key.ToLowerInvariant()] = j; continue; }
                    string v = kv.Value is bool ? ((bool)kv.Value ? "true" : "false") : Convert.ToString(kv.Value, CultureInfo.InvariantCulture);
                    if (kv.Key == "do") step.Do = Norm(v);
                    else if (kv.Key.ToLowerInvariant() == "code") step.Args["code"] = v.Length > MaxScript + 1 ? v.Substring(0, MaxScript + 1) : v;   // a script is kept whole; too long is refused by the check
                    else step.Args[kv.Key.ToLowerInvariant()] = ResponseParser.Clip(v.Trim(), 200);
                }
                order.Steps.Add(step);
            }
            CheckAll(order.Steps, sheet, programs, snap, catalog);
            return order.Steps.Count == 0 ? null : order;
        }

        /// <summary>Checks one step against the craft and writes its plain-words lines. Safe to call again on a fresh sheet.</summary>
        /// <summary>What the earlier steps of the order being checked will have done: stages they add, and the orbit they leave.</summary>
        public static int StagesAdded;
        /// <summary>Altitude of the circular orbit an earlier circularize step leaves (-1: none; -2: an earlier burn changes the orbit some other way).</summary>
        public static double CircularAt = -1;

        /// <summary>Checks the steps in order, each against the craft as the steps before it will have left it.</summary>
        public static void CheckAll(IEnumerable<WorkStep> steps, CraftSheet sheet, IEnumerable<CraftProgram> programs = null, EngSnapshot snap = null, Func<List<CraftPart>> catalog = null)
        {
            StagesAdded = 0; CircularAt = -1;
            double ap = snap != null ? snap.ApA : 0, pe = snap != null ? snap.PeA : 0;
            bool known = true;
            try
            {
                var given = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var step in steps.ToList())
                {
                    Check(step, sheet, programs, snap, catalog);
                    // Two craft given the same name in one order: the second is refused, so every craft ends up told apart.
                    if (step.Do == "rename" && step.Problem == "" && !given.Add(step.Arg("to"))) step.Problem = "an earlier step of this order already gives another craft the name \"" + step.Arg("to") + "\"";
                    if (!step.Ok) continue;
                    if (step.Do == "stage" && step.Yes("new")) StagesAdded++;
                    if (step.Do == "node" && snap != null)
                    {
                        // Follow the orbit through the burns so far, as far as plain arithmetic can.
                        double alt;
                        string type = step.Arg("type"), at = step.Arg("at");
                        bool has = double.TryParse(step.Arg("altitude"), NumberStyles.Float, CultureInfo.InvariantCulture, out alt);
                        if (type == "circularize")
                        {
                            double atAlt;
                            if (at == "periapsis") CircularAt = pe;
                            else if (at == "altitude" && double.TryParse(step.Arg("ataltitude"), NumberStyles.Float, CultureInfo.InvariantCulture, out atAlt)) CircularAt = atAlt;
                            else CircularAt = ap;
                            if (known) { ap = pe = CircularAt; } else CircularAt = -2;
                        }
                        else if (type == "apoapsis" && has) { ap = alt; if (ap < pe) { double t = ap; ap = pe; pe = t; } CircularAt = -2; }
                        else if (type == "periapsis" && has) { pe = alt; if (ap < pe) { double t = ap; ap = pe; pe = t; } CircularAt = -2; }
                        else if (type != "relays") { known = false; CircularAt = -2; }
                    }
                }
            }
            finally { StagesAdded = 0; CircularAt = -1; }
        }

        public static void Check(WorkStep step, CraftSheet sheet, IEnumerable<CraftProgram> programs = null, EngSnapshot snap = null, Func<List<CraftPart>> catalog = null)
        {
            step.Problem = ""; step.Text = ""; step.Detail = ""; step.Flag = false; step.Parts.Clear();
            if (step.Do == "rename") { CheckRename(step, snap); return; }
            if (sheet == null) { step.Problem = "there is no craft on the bench here: open it in the builder or fly it first"; step.Text = (step.Do == "" ? "Change" : char.ToUpperInvariant(step.Do[0]) + step.Do.Substring(1)) + (step.Arg("part") != "" ? " " + step.Arg("part") : ""); return; }
            sheet.NeedControls();
            switch (step.Do)
            {
                case "stage": CheckStage(step, sheet); break;
                case "group": CheckGroup(step, sheet); break;
                case "set": CheckSet(step, sheet); break;
                case "program": CheckProgram(step, sheet); break;
                case "unprogram": CheckUnprogram(step, programs); break;
                case "node": WorkNodes.Check(step, snap); break;
                case "swap": CheckSwap(step, sheet, catalog); break;
                case "script": CheckScript(step, sheet); break;
                case "press": CheckPress(step, sheet); break;
                default: step.Problem = "\"" + step.Do + "\" is not a change the workshop can make"; break;
            }
            if (step.Text == "") step.Text = (step.Do == "" ? "Change" : char.ToUpperInvariant(step.Do[0]) + step.Do.Substring(1)) + (step.Arg("part") != "" ? " " + step.Arg("part") : "");
        }

        static void CheckStage(WorkStep step, CraftSheet sheet)
        {
            string problem;
            var parts = Find(sheet, step, out problem);
            int to = step.Int("to");
            bool fresh = step.Yes("new");
            if (problem == "" && step.Arg("to") == "") problem = "no stage number was given";
            int max = sheet.MaxStage + StagesAdded;
            if (problem == "" && (to < 0 || to > max + (fresh ? 1 : 0))) problem = "stage " + to + " does not exist (the craft has stages 0 to " + max + ")";
            if (problem == "" && !fresh && parts.All(i => sheet.Parts[i].Stage == to)) problem = Named(sheet, parts) + (parts.Count == 1 ? " is" : " are") + " already in stage " + to;
            if (parts.Count > 0)
            {
                var from = parts.Select(i => sheet.Parts[i].Stage).Distinct().OrderBy(x => x).Select(x => x.ToString()).ToArray();
                step.Text = "Move " + Named(sheet, parts) + " from stage " + string.Join(" and ", from) + " to " + (fresh ? "a new stage " : "stage ") + to;
                if (fresh) step.Detail = "Everything now in stage " + to + " and above moves up by one. The highest stage fires first.";
                else
                {
                    var with = sheet.Parts.Where((p, i) => p.Stage == to && !parts.Contains(i) && p.Modules.Any(m => m.Staged)).Select(p => p.Title).Distinct().Take(3).ToArray();
                    step.Detail = with.Length > 0 ? "It will fire together with " + string.Join(", ", with) + "." : "Nothing else fires in stage " + to + ".";
                }
                // Moving a part that does nothing when staged is harmless but pointless: say so rather than refuse.
                if (parts.All(i => !sheet.Parts[i].Modules.Any(m => m.Staged))) step.Detail += " Note: this part does nothing when staged.";
            }
            step.Parts = problem == "" ? parts : new List<int>();
            step.Problem = problem;
        }

        public static CraftAction FindAction(CraftPart p, string said)
        {
            string want = Norm(said);
            if (want == "") return null;
            return p.Actions.FirstOrDefault(a => Norm(a.Label) == want || Norm(a.Name) == want)
                ?? p.Actions.FirstOrDefault(a => Norm(a.Label).Contains(want) || want.Contains(Norm(a.Label)) && a.Label.Length > 3);
        }

        static void CheckGroup(WorkStep step, CraftSheet sheet)
        {
            string problem;
            var parts = Find(sheet, step, out problem);
            string group = GroupName(step.Arg("group"));
            bool remove = step.Yes("remove");
            if (problem == "" && group == "") problem = "\"" + step.Arg("group") + "\" is not an action group (use 1 to 10, or gear, lights, brakes, rcs, sas, abort, stage)";
            string label = step.Arg("action");
            if (parts.Count > 0)
            {
                var first = sheet.Parts[parts[0]];
                var act = FindAction(first, label);
                if (act == null && problem == "")
                    problem = first.Title + " has no action called \"" + label + "\"" + (first.Actions.Count > 0 ? " (it has: " + string.Join(", ", first.Actions.Select(a => a.Label).Distinct().Take(8).ToArray()) + ")" : " (it has no actions at all)");
                if (act != null)
                {
                    label = act.Label;
                    step.Args["action"] = act.Label; step.Args["actionname"] = act.Name; step.Args["module"] = act.Module;
                    parts = parts.Where(i => FindAction(sheet.Parts[i], act.Label) != null).ToList();
                    bool already = parts.All(i => { var a = FindAction(sheet.Parts[i], act.Label); return a.Groups.Split(',').Select(x => x.Trim()).Contains(group); });
                    if (problem == "" && group != "" && !remove && already) problem = "\"" + label + "\" on " + Named(sheet, parts) + " is already in " + GroupWords(group);
                    if (problem == "" && group != "" && remove && !parts.Any(i => FindAction(sheet.Parts[i], act.Label).Groups.Split(',').Select(x => x.Trim()).Contains(group))) problem = "\"" + label + "\" on " + Named(sheet, parts) + " is not in " + GroupWords(group);
                }
                step.Text = remove ? "Take \"" + label + "\" on " + Named(sheet, parts) + " off " + GroupWords(group == "" ? step.Arg("group") : group)
                    : "Put \"" + label + "\" on " + Named(sheet, parts) + " on " + GroupWords(group == "" ? step.Arg("group") : group);
                if (group != "" && !remove)
                {
                    var others = sheet.Parts.Where((p, i) => !parts.Contains(i)).SelectMany(p => p.Actions.Where(a => a.Groups.Split(',').Select(x => x.Trim()).Contains(group)).Select(a => a.Label + " on " + p.Title)).Distinct().Take(3).ToArray();
                    step.Detail = others.Length > 0 ? "That key already does: " + string.Join("; ", others) + "." : "That key does nothing else on this craft.";
                    if (group == "Stage" || group == "Abort") { step.Flag = true; step.Detail += " It will fire with " + (group == "Stage" ? "every staging" : "Abort") + "."; }
                }
            }
            step.Parts = problem == "" ? parts : new List<int>();
            step.Problem = problem;
        }

        // ------------------------------------------------------------ craft names

        static readonly string[] RenameWords = { "rename", "renam", "naming", "nameing", "nomenclature", "name them", "name it", "name the", "names", "call it", "call them", "call the", "called", "designation", "callsign", "call sign" };
        /// <summary>Whether the director's words are about what craft are called (so the fleet list is worth its tokens).</summary>
        public static bool RenameWanted(string question) { string q = Norm(question); return RenameWords.Any(w => q.Contains(w)); }

        /// <summary>What the team needs to rename craft: the step, and every craft in the save with a number to pick it by.</summary>
        public static string FleetHandbook(EngSnapshot snap)
        {
            if (snap == null || snap.Fleet.Count == 0) return "";
            var sb = new StringBuilder();
            sb.AppendLine("RENAMING CRAFT. The workshop can rename any craft in the save. Add \"order\": {\"title\": \"...\", \"steps\": [...]} to the JSON with one step per craft: {\"do\": \"rename\", \"id\": <its number on the list below>, \"to\": \"<new name>\"}. Up to " + MaxRenames + " renames in one order. Nothing is renamed until the director presses Apply, and Undo puts the old names back, so write the reply as a proposal. Give every craft a different name. Pick craft by their number, never by guessing: several can share a name. Work out which craft belong together (the same relay network, the same body) from the type, place and orbit shown.");
            sb.AppendLine("CRAFT IN THE SAVE (number, name, type, where):");
            int n = 0;
            foreach (var v in snap.Fleet)
            {
                n++;
                if (sb.Length > 9000) { sb.AppendLine("(" + (snap.Fleet.Count - n + 1) + " more craft not listed)"); break; }
                sb.AppendLine(n + ". " + v.Name + " | " + v.Type + (v.Where != "" ? " | " + v.Where : "") + (v.Current ? " | THE CRAFT ON THE BENCH NOW" : ""));
            }
            return sb.ToString().TrimEnd();
        }

        static readonly char[] BadNameChars = { '\n', '\r', '\t', '{', '}', '=' };

        /// <summary>A craft given a new name. The craft is found by its number on the fleet list (kept as the game's own id), or by its name when only one has it.</summary>
        static void CheckRename(WorkStep step, EngSnapshot snap)
        {
            string to = step.Arg("to").Trim();
            if (to == "") to = step.Arg("name").Trim();
            string said = step.Arg("craft") != "" ? step.Arg("craft") : step.Arg("from");
            step.Text = "Rename " + (said != "" ? "\"" + said + "\"" : "a craft") + (to != "" ? " to \"" + to + "\"" : "");
            if (snap == null || snap.Fleet.Count == 0) { step.Problem = "the list of craft in the save could not be read here"; return; }
            EngVessel v = null;
            string kept = step.Arg("vesselid");
            if (kept != "") v = snap.Fleet.FirstOrDefault(x => x.Id == kept);
            if (v == null && kept != "") { step.Problem = "that craft is no longer in the save" + (said != "" ? " (\"" + said + "\")" : ""); return; }
            int n;
            if (v == null && int.TryParse(step.Arg("id"), NumberStyles.Integer, CultureInfo.InvariantCulture, out n))
            {
                if (n < 1 || n > snap.Fleet.Count) { step.Problem = "there is no craft number " + n + " on the list (it has " + snap.Fleet.Count + ")"; return; }
                v = snap.Fleet[n - 1];
            }
            if (v == null && said != "")
            {
                string want = Norm(said);
                var named = snap.Fleet.Where(x => Norm(x.Name) == want).ToList();
                if (named.Count == 0 && (want == "this craft" || want == "current" || want == "this")) named = snap.Fleet.Where(x => x.Current).ToList();
                if (named.Count == 0) { step.Problem = "no craft in the save is called \"" + said + "\""; return; }
                if (named.Count > 1) { step.Problem = named.Count + " craft are called \"" + said + "\": pick each by its number on the list"; return; }
                v = named[0];
            }
            if (v == null) { step.Problem = "the step does not say which craft to rename"; return; }
            step.Args["vesselid"] = v.Id; step.Args["craft"] = v.Name; step.Args.Remove("id");
            step.Text = "Rename \"" + v.Name + "\" to \"" + to + "\"";
            step.Detail = Cap1(v.Type) + (v.Where != "" ? ", " + v.Where : "") + (v.Current ? " (the craft on the bench now)" : "") + ".";
            if (to == "") step.Problem = "no new name was given for \"" + v.Name + "\"";
            else if (to.Length > 60) step.Problem = "\"" + to + "\" is too long for a craft name (60 characters at most)";
            else if (to.IndexOfAny(BadNameChars) >= 0) step.Problem = "a craft name cannot hold braces, an equals sign or a line break";
            else if (to == v.Name) step.Problem = "\"" + v.Name + "\" is already called that";
            step.Args["to"] = to;
        }

        static string Cap1(string s) { return string.IsNullOrEmpty(s) ? "Craft" : char.ToUpperInvariant(s[0]) + s.Substring(1); }

        public static CraftAction FindButton(CraftPart p, string said)
        {
            string want = Norm(said);
            if (want == "") return null;
            return p.Buttons.FirstOrDefault(a => Norm(a.Label) == want || Norm(a.Name) == want)
                ?? p.Buttons.FirstOrDefault(a => Norm(a.Label).Contains(want) || want.Contains(Norm(a.Label)) && a.Label.Length > 3);
        }

        /// <summary>Buttons that set something off rather than switch a setting: shown marked on the card.</summary>
        static readonly string[] HotButtons = { "decouple", "jettison", "stage", "activate engine", "ignite", "deploy", "destroy", "detonate", "eject", "launch", "release", "cut", "self", "undock", "disarm", "arm", "fire", "transmit", "reset", "delete", "dump", "vent" };

        /// <summary>One press of a button in the part's right-click window: whatever a mod put there that is not a slider, switch or list.</summary>
        static void CheckPress(WorkStep step, CraftSheet sheet)
        {
            string problem;
            var parts = Find(sheet, step, out problem);
            string label = step.Arg("button") != "" ? step.Arg("button") : step.Arg("action");
            if (parts.Count > 0)
            {
                var first = sheet.Parts[parts[0]];
                var b = FindButton(first, label);
                // Asked to open what is already open (or close what is closed): the part only offers the way back.
                string want = label.Trim().ToLowerInvariant();
                bool open = want.StartsWith("extend") || want.StartsWith("deploy"), close = want.StartsWith("retract");
                var back = b != null || !open && !close ? null : first.Buttons.FirstOrDefault(a => a.Label.ToLowerInvariant().StartsWith(open ? "retract" : "extend") || close && a.Label.ToLowerInvariant().StartsWith("deploy"));
                if (back != null && problem == "")
                    problem = first.Title + " is already " + (open ? "extended" : "retracted") + ": its window offers only \"" + back.Label + "\", so there is nothing to press. Do not call this a fault; tell the director it is already " + (open ? "out" : "in");
                if (b == null && problem == "")
                    problem = first.Title + " has no button called \"" + label + "\" where the craft is now" + (first.Buttons.Count > 0 ? " (it has: " + string.Join(", ", first.Buttons.Select(a => a.Label).Distinct().Take(10).ToArray()) + ")" : " (it has no buttons)");
                if (b != null)
                {
                    label = b.Label;
                    step.Args["button"] = b.Label; step.Args["buttonname"] = b.Name; step.Args["module"] = b.Module;
                    parts = parts.Where(i => FindButton(sheet.Parts[i], b.Label) != null).ToList();
                    string l = b.Label.ToLowerInvariant();
                    step.Flag = HotButtons.Any(w => l.Contains(w));
                }
                step.Text = "Press \"" + label + "\" on " + Named(sheet, parts);
                step.Detail = "A button in the part's right-click window, pressed once" + (parts.Count > 1 ? " on each" : "") + ". The workshop cannot take a button press back with Undo: if it switches something, the same or the opposite button switches it back.";
            }
            step.Parts = problem == "" ? parts : new List<int>();
            step.Problem = problem;
        }

        static CraftSetting FindSetting(CraftPart p, string said)
        {
            string want = Norm(said);
            if (want == "") return null;
            return p.Settings.FirstOrDefault(a => Norm(a.Label) == want || Norm(a.Name) == want)
                ?? p.Settings.FirstOrDefault(a => Norm(a.Label).Contains(want) || want.Contains(Norm(a.Label)) && a.Label.Length > 3);
        }

        static readonly string[] SwapKinds = { "engine", "command", "decoupler", "chute", "solar", "wheel", "antenna", "sas", "rcs", "fairing", "dock", "light", "generator", "radiator", "leg", "intake", "science", "converter", "drill" };

        /// <summary>
        /// One kind of part exchanged for another of the same sort and size, in the builder. Here: is it the same sort of
        /// part and the same size class. Whether it attaches by the same nodes is checked on the real parts when applied.
        /// </summary>
        static void CheckSwap(WorkStep step, CraftSheet sheet, Func<List<CraftPart>> catalog)
        {
            string problem;
            var parts = Find(sheet, step, out problem);
            string with = Norm(step.Arg("with"));
            step.Text = "Swap " + (parts.Count > 0 ? Named(sheet, parts) : step.Arg("part")) + " for " + step.Arg("with");
            if (problem == "" && sheet.Flying) problem = "parts can only be swapped in the builder, not in flight";
            if (problem == "" && with == "") problem = "the part to put in its place was not named (\"with\")";
            List<CraftPart> all = null;
            if (problem == "") { try { all = catalog != null ? catalog() : null; } catch { } if (all == null || all.Count == 0) problem = "the list of unlocked parts could not be read"; }
            if (problem == "")
            {
                var old = sheet.Parts[parts[0]];
                var fits = all.Where(p => Norm(p.Title) == with || Norm(p.Name) == with).ToList();
                if (fits.Count == 0) fits = all.Where(p => Norm(p.Title).Contains(with)).ToList();
                var titles = fits.Select(p => p.Title).Distinct().ToList();
                if (fits.Count == 0) problem = "there is no unlocked part called \"" + step.Arg("with") + "\"";
                else if (titles.Count > 1) problem = "\"" + step.Arg("with") + "\" fits more than one part (" + string.Join(", ", titles.Take(4).ToArray()) + "): name one exactly";
                else
                {
                    var nw = fits[0];
                    step.Args["with"] = nw.Title; step.Args["newname"] = nw.Name;
                    step.Text = "Swap " + Named(sheet, parts) + " for " + nw.Title;
                    var oldKinds = old.Modules.Select(m => m.Kind).Where(k => SwapKinds.Contains(k)).Distinct().ToList();
                    var newKinds = nw.Modules.Select(m => m.Kind).Where(k => SwapKinds.Contains(k)).Distinct().ToList();
                    var oldRes = old.Res.Select(r => r.Name).Distinct().ToList(); var newRes = nw.Res.Select(r => r.Name).Distinct().ToList();
                    Func<string, string[]> profiles = b => (b ?? "").Split(',').Select(x => x.Trim().ToLowerInvariant()).Where(x => x != "" && x != "srf").ToArray();
                    if (nw.Name == old.Name) problem = "that is the same part";
                    else if (oldKinds.Count > 0 && !oldKinds.Any(k => newKinds.Contains(k))) problem = old.Title + " is " + Article(oldKinds[0]) + " and " + nw.Title + " is not, so this is not a like-for-like swap";
                    else if (oldKinds.Count == 0 && oldRes.Count > 0 && !oldRes.All(r => newRes.Contains(r))) problem = old.Title + " holds " + string.Join(" and ", oldRes.ToArray()) + " and " + nw.Title + " does not, so this is not a like-for-like swap";
                    else if (oldKinds.Count == 0 && oldRes.Count == 0 && (newKinds.Count > 0 || newRes.Count > 0)) problem = old.Title + " is a structural part and " + nw.Title + " is not, so this is not a like-for-like swap";
                    else if (profiles(old.Bulkhead).Length > 0 && profiles(nw.Bulkhead).Length > 0 && !profiles(old.Bulkhead).Any(x => profiles(nw.Bulkhead).Contains(x))) problem = nw.Title + " is a different size (" + nw.Bulkhead + ") from " + old.Title + " (" + old.Bulkhead + ")";
                    double dm = (nw.DryMass + nw.ResMass) - (old.DryMass + old.ResMass), dc = nw.Cost - old.Cost;
                    step.Detail = "Each one: " + (dm >= 0 ? "+" : "-") + Math.Abs(dm).ToString("0.###", CultureInfo.InvariantCulture) + " t, " + (dc >= 0 ? "+" : "-") + Math.Abs(dc).ToString("#,0", CultureInfo.InvariantCulture) + " funds"
                        + (parts.Count > 1 ? " (" + (dm * parts.Count >= 0 ? "+" : "-") + Math.Abs(dm * parts.Count).ToString("0.###", CultureInfo.InvariantCulture) + " t and " + (dc * parts.Count >= 0 ? "+" : "-") + Math.Abs(dc * parts.Count).ToString("#,0", CultureInfo.InvariantCulture) + " funds in all)" : "")
                        + ". The new part goes exactly where the old one was and gets its own default settings, so tweaks and action groups on the old part are lost. The workshop checks on the real parts that it attaches by the same nodes; a part of a different length is only swapped when it sits at the end of a stack. The craft is reloaded in the builder to make the change.";
                }
            }
            step.Parts = problem == "" ? parts : new List<int>();
            step.Problem = problem;
        }

        /// <summary>The file name a script is saved under: the team's name made safe, with the mod's own prefix so it never overwrites the director's files.</summary>
        public static string ScriptFile(string name)
        {
            var sb = new StringBuilder();
            string raw = (name ?? "").Trim().ToLowerInvariant();
            if (raw.EndsWith(".ks")) raw = raw.Substring(0, raw.Length - 3);
            foreach (char c in raw) if (c >= 'a' && c <= 'z' || c >= '0' && c <= '9') sb.Append(c); else if ((c == ' ' || c == '_' || c == '-') && sb.Length > 0 && sb[sb.Length - 1] != '_') sb.Append('_');
            string s = sb.ToString().Trim('_');
            if (s.Length > 32) s = s.Substring(0, 32);
            return "kn_" + (s == "" ? "script" : s) + ".ks";
        }

        /// <summary>A kOS script written by the team. The workshop cannot run or prove it, so the card shows every line for the director to read.</summary>
        static void CheckScript(WorkStep step, CraftSheet sheet)
        {
            string code = (step.Arg("code") ?? "").Replace("\r", "").Trim('\n', ' ');
            string file = ScriptFile(step.Arg("name"));
            bool boot = step.Arg("boot") == "" || step.Yes("boot");
            int lines = code == "" ? 0 : code.Split('\n').Length;
            step.Text = "kOS script \"" + file + "\"";
            string problem = "";
            if (!KosInstalled) problem = "kOS is not installed in this game";
            else if (code == "") problem = "the script is empty";
            else if (code.Length > MaxScript) problem = "the script is longer than " + MaxScript + " characters: make it shorter";
            else
            {
                int depth = 0, quotes = 0; bool under = false;
                foreach (var line in code.Split('\n'))
                {
                    string l = line; int cut = l.IndexOf("//"); if (cut >= 0) l = l.Substring(0, cut);
                    bool inText = false;
                    foreach (char c in l) { if (c == '"') { inText = !inText; quotes++; } else if (!inText) { if (c == '{') depth++; else if (c == '}') { depth--; if (depth < 0) under = true; } } }
                    if (inText) { problem = "a text in quotes is not closed on the line: " + ResponseParser.Clip(line.Trim(), 80); break; }
                }
                if (problem == "" && (depth != 0 || under)) problem = "the script's curly brackets do not match (" + (depth > 0 ? depth + " left open" : "one closed too many") + ")";
            }
            var procs = new List<int>();
            if (problem == "")
            {
                Func<int, bool> hasKos = i => sheet.Parts[i].Modules.Any(m => m.Name == "kOSProcessor");
                if (step.Arg("part") != "") { procs = Find(sheet, step, out problem).Where(hasKos).ToList(); if (problem == "" && procs.Count == 0) problem = "\"" + step.Arg("part") + "\" has no kOS processor"; }
                else procs = Enumerable.Range(0, sheet.Parts.Count).Where(hasKos).ToList();
                if (problem == "" && procs.Count == 0) problem = "no part on this craft has a kOS processor to run it";
                if (procs.Count > 1 && !step.Yes("all")) procs = procs.Take(1).ToList();
            }
            if (problem == "")
            {
                step.Args["file"] = file; step.Args["code"] = code; step.Args["boot"] = boot ? "true" : "false";
                step.Text = "kOS script \"" + file + "\" (" + lines + (lines == 1 ? " line" : " lines") + ")" + (boot ? ", set as the boot file on " + Named(sheet, procs) : ", saved for you to run");
                step.Detail = (boot ? (sheet.Flying ? "kOS runs a boot file when its processor starts, so switch the processor off and on (or reload the craft) to start it." : "kOS runs it by itself every time this craft is put on the pad.")
                                    : "Run it from the kOS terminal with: runpath(\"0:/" + file + "\").")
                    + " The workshop cannot run or prove a script: read it here, and try it on the pad before trusting it with a flight.";
                string low = code.ToLowerInvariant();
                if (low.Contains("stage.") || low.Contains("throttle") || low.Contains("abort")) { step.Flag = true; step.Detail += " It can stage, use the throttle or abort by itself."; }
            }
            step.Parts = problem == "" ? procs : new List<int>();
            step.Problem = problem;
        }

        /// <summary>How the team writes a kOS script, sent only when kOS is installed and the director asks for one.</summary>
        public static string KosHandbook(CraftSheet sheet)
        {
            if (!KosInstalled || sheet == null) return "";
            var procs = sheet.Parts.Where(p => p.Modules.Any(m => m.Name == "kOSProcessor")).Select(p => p.Title).Distinct().Take(6).ToArray();
            return "KOS SCRIPTS. kOS is installed. For a sequence a program cannot express (timed steps, loops, flying a profile) a work-order step can carry a kerboscript: {\"do\": \"script\", \"name\": \"<short name>\", \"code\": \"<the whole script, lines separated by \\n>\", \"boot\": true|false}. "
                + "\"boot\": true makes it the craft's boot file (kOS runs it when the craft goes on the pad); false saves it for the director to run by hand. Keep it short and plain kerboscript: wait until, when ... then, lock steering, lock throttle, stage, ag1 on, lights on, print. Every statement ends with a full stop. Use no libraries and no files that are not there; MechJeb is reachable as addons:mj only if the director asks for that. "
                + "Prefer a program step when one test and a few actions do the job. The workshop cannot run or prove a script and says so on the card, so do not claim it is tested. At most " + MaxScript + " characters. "
                + (procs.Length > 0 ? "Parts with a kOS processor on this craft: " + string.Join(", ", procs) + "." : "No part on this craft has a kOS processor yet, so a script step will be refused: say so.");
        }

        static string Article(string kind) { return ("aeiou".IndexOf(kind[0]) >= 0 ? "an " : "a ") + kind; }

        /// <summary>A rule the craft follows by itself in flight. Nothing on the craft changes when it is applied: the rule is put on file.</summary>
        static void CheckProgram(WorkStep step, CraftSheet sheet)
        {
            string problem;
            var p = Programs.Parse(step, sheet, out problem);
            if (problem == "")
            {
                string rule = p.Rule;
                step.Text = "Program \"" + p.Name + "\": " + char.ToLowerInvariant(rule[0]) + rule.Substring(1);
                step.Detail = (sheet != null && sheet.Flying ? "Starts now, on this craft only." : "Kept with this design: every launch of it gets the program.")
                    + " It is checked four times a second while you fly the craft. It waits during on-rails time warp and is looked at again when the warp ends, so a test can be passed over while warping.";
                if (p.Flagged) { step.Flag = true; step.Detail += " It can fire a stage, cut or raise the throttle, or trigger Abort by itself."; }
            }
            else step.Text = "Program \"" + p.Name + "\"";
            step.Problem = problem;
        }

        static void CheckUnprogram(WorkStep step, IEnumerable<CraftProgram> programs)
        {
            string name = step.Arg("name").Trim();
            step.Text = "Remove the program \"" + name + "\"";
            if (name == "") step.Problem = "no program was named";
            else if (programs != null && !programs.Any(p => Norm(p.Name) == Norm(name))) step.Problem = "there is no program called \"" + name + "\" on this craft" + (programs.Any() ? " (it has: " + string.Join(", ", programs.Select(p => p.Name).Distinct().Take(8).ToArray()) + ")" : "");
        }

        static readonly string[] OnWords = { "on", "true", "yes", "1", "enabled", "enable", "open", "active" };
        static readonly string[] OffWords = { "off", "false", "no", "0", "disabled", "disable", "closed", "inactive" };

        /// <summary>A part setting: a slider within its range, a switch, or one of the choices the game offers.</summary>
        public static void CheckSet(WorkStep step, CraftSheet sheet, bool forProgram = false)
        {
            string problem;
            var parts = Find(sheet, step, out problem);
            string said = step.Arg("setting"), value = step.Arg("value").Trim();
            if (parts.Count > 0)
            {
                var first = sheet.Parts[parts[0]];
                var set = FindSetting(first, said);
                if (set == null && problem == "")
                    problem = first.Title + " has no setting called \"" + said + "\"" + (first.Settings.Count > 0 ? " (it has: " + string.Join(", ", first.Settings.Select(a => a.Label).Distinct().Take(10).ToArray()) + ")" : " (it has no settings the workshop can change)");
                if (problem == "" && value == "") problem = "no value was given for " + set.Label;
                if (set != null)
                {
                    step.Args["setting"] = set.Label; step.Args["field"] = set.Name; step.Args["module"] = set.Module; step.Args["kind"] = set.Kind;
                    parts = parts.Where(i => FindSetting(sheet.Parts[i], set.Label) != null).ToList();
                    string shown = value;
                    if (problem == "" && set.Kind == "range")
                    {
                        double v;
                        string num = value.Replace("%", "").Replace(set.Units.Trim() == "" ? "\u0001" : set.Units.Trim(), "").Trim();
                        if (!double.TryParse(num, NumberStyles.Float, CultureInfo.InvariantCulture, out v)) problem = set.Label + " takes a number from " + set.Range + ", not \"" + value + "\"";
                        else if (v < set.Min - 1e-6 || v > set.Max + 1e-6) problem = set.Label + " on " + first.Title + " goes from " + set.Range + ", so " + CraftSetting.EngNum(v) + " is out of range";
                        else { if (set.Step > 0) v = Math.Round((v - set.Min) / set.Step) * set.Step + set.Min; shown = CraftSetting.EngNum(v); step.Args["value"] = v.ToString("R", CultureInfo.InvariantCulture); }
                    }
                    else if (problem == "" && set.Kind == "toggle")
                    {
                        string v = Norm(value);
                        if (OnWords.Contains(v) || set.Options.Count == 2 && Norm(set.Options[1]) == v) shown = "on"; else if (OffWords.Contains(v) || set.Options.Count == 2 && Norm(set.Options[0]) == v) shown = "off";
                        else problem = set.Label + " is a switch: say on or off, not \"" + value + "\"";
                        if (problem == "") step.Args["value"] = shown;
                    }
                    else if (problem == "" && set.Kind == "option")
                    {
                        string v = Norm(value);
                        string pick = set.Options.FirstOrDefault(x => Norm(x) == v) ?? set.Options.FirstOrDefault(x => Norm(x).Contains(v));
                        if (pick == null) problem = set.Label + " on " + first.Title + " can be " + string.Join(", ", set.Options.Take(10).ToArray()) + ", not \"" + value + "\"";
                        else { shown = pick; step.Args["value"] = pick; }
                    }
                    if (problem == "")
                    {
                        var now = parts.Select(i => FindSetting(sheet.Parts[i], set.Label).Value).Distinct().ToList();
                        if (!forProgram && now.Count == 1 && Norm(now[0]) == Norm(shown)) problem = set.Label + " on " + Named(sheet, parts) + " is already " + shown;
                        step.Text = "Set " + set.Label + " on " + Named(sheet, parts) + " to " + shown + (set.Kind == "range" ? set.Units : set.Kind == "toggle" && set.Options.Count == 2 ? " (\"" + set.Options[shown == "on" ? 1 : 0] + "\")" : "");
                        step.Detail = "Now " + string.Join(" and ", now.Take(3).ToArray()) + (set.Kind == "range" ? set.Units + " (range " + set.Range + ")" : "") + ".";
                        if (set.Module == "@kerbalism") step.Detail += " Kerbalism reconfigures the part: what it does, holds, weighs and costs can change with the setup.";
                        else if (set.Module == "@b9") step.Detail += " The part switch can change the part's tanks, mass, cost and looks.";
                        else if (set.Label == "Variant") step.Detail += " A variant changes the part's looks, and for some parts its mass and where things attach.";
                    }
                }
            }
            step.Parts = problem == "" ? parts : new List<int>();
            step.Problem = problem;
        }

        /// <summary>
        /// What the team needs to write a work order for this craft: the menu of changes, and every kind of part with
        /// where it sits and what it can be told to do. Only sent when the director's words ask for a change.
        /// </summary>
        static readonly string[] Clutter = { "same vessel", "autostrut", "scale children", "match node size", "show key prompts", "show stats", "part info", "rigid attachment", "aim camera", "reset camera" };
        static bool IsClutter(string label) { string l = label.ToLowerInvariant(); return Clutter.Any(c => l.Contains(c)); }

        /// <summary>How much of a part the director's words are about: its name, or one of its actions or settings.</summary>
        static int Relevance(CraftPart p, List<string> words)
        {
            if (words.Count == 0) return 0;
            string title = p.Title.ToLowerInvariant();
            int n = words.Count(w => title.Contains(w)) * 3;
            n += words.Count(w => p.Settings.Any(x => x.Label.ToLowerInvariant().Contains(w) || x.Options.Any(o => o.ToLowerInvariant().Contains(w))) || p.Actions.Any(x => x.Label.ToLowerInvariant().Contains(w)) || p.Buttons.Any(x => x.Label.ToLowerInvariant().Contains(w)));
            if (p.Modules.Any(m => m.Kind == "chute") && words.Any(w => w.StartsWith("chute") || w.StartsWith("parachute"))) n += 3;
            if (p.Modules.Any(m => m.Kind == "command") && words.Any(w => w == "pod" || w == "capsule" || w == "probe" || w == "cockpit")) n += 3;
            return n;
        }

        /// <summary>Words about a subject, and the kinds of part the subject is about, so "why did it overheat" finds the radiators.</summary>
        static readonly KeyValuePair<string[], string[]>[] StatusTopics =
        {
            new KeyValuePair<string[], string[]>(new[] { "heat", "hot", "overheat", "temperature", "thermal", "cool", "radiator", "reactor", "loop", "meltdown", "shut down", "shutdown" }, new[] { "radiator", "reactor", "heat", "fission", "converter", "drill", "harvester" }),
            new KeyValuePair<string[], string[]>(new[] { "power", "electric", "battery", "charge", "solar", "generator", "ec " }, new[] { "solar", "generator", "battery", "reactor", "fuelcell", "fuel cell", "rtg" }),
            new KeyValuePair<string[], string[]>(new[] { "drill", "mine", "mining", "ore", "harvest", "convert", "refin", "smelt", "isru" }, new[] { "drill", "harvester", "converter", "smelter", "isru", "refinery" }),
            new KeyValuePair<string[], string[]>(new[] { "signal", "antenna", "comms", "relay", "connection", "transmit", "science", "experiment" }, new[] { "antenna", "transmitter", "science", "experiment" }),
            new KeyValuePair<string[], string[]>(new[] { "engine", "thrust", "flameout", "flame out", "ignit", "fuel" }, new[] { "engine" }),
            new KeyValuePair<string[], string[]>(new[] { "status", "working", "broken", "wrong", "why", "what happened", "happening", "check", "fail" }, new string[0]),
        };

        /// <summary>Whether the director's words are about how parts are doing (so their status lines are worth the tokens in the builder).</summary>
        public static bool StatusWanted(string question) { string q = Norm(question); return StatusTopics.Any(t => t.Key.Any(w => q.Contains(w))); }

        /// <summary>
        /// What each part's right-click window says right now: every read-only line the game or an add-on shows there.
        /// Parts the director is talking about come first and in full; the rest follow, shortest first, until the room runs out.
        /// </summary>
        public static string StatusBook(CraftSheet sheet, string question, int maxChars = 2600)
        {
            if (sheet == null || sheet.Parts.Count == 0) return "";
            sheet.NeedControls();
            if (!sheet.Parts.Any(p => p.Status.Count > 0)) return "";
            string q = Norm(question);
            var words = q.Split(new[] { ' ', ',', '.', '?', '!', ':', ';', '\'', '"', '(', ')' }, StringSplitOptions.RemoveEmptyEntries).Where(w => w.Length >= 3 && w != "the" && w != "and" && w != "all" && w != "for" && w != "with").Distinct().ToList();
            var kinds = StatusTopics.Where(t => t.Key.Any(w => q.Contains(w))).SelectMany(t => t.Value).Distinct().ToList();
            Func<CraftPart, int> score = p =>
            {
                int n = Relevance(p, words);
                string about = (p.Title + " " + p.Name + " " + string.Join(" ", p.Modules.Select(m => m.Kind + " " + m.Name).ToArray())).ToLowerInvariant();
                n += kinds.Count(k => about.Contains(k)) * 2;
                n += words.Count(w => p.Status.Any(x => x.ToLowerInvariant().Contains(w)));
                return n;
            };
            var sb = new StringBuilder();
            sb.AppendLine("LIVE PART STATUS (read this second from each part's right-click window, add-on parts included; these are the game's own words and numbers). This is what IS, and it outranks anything worked out from part descriptions: before you say a part is folded, off, idle, cold, hot, empty or broken, find its line here. A part offering \"Retract\" is extended. If the status you need is not listed, say you cannot see it; do not guess it.");
            int listed = 0, left = 0;
            foreach (var g in sheet.Parts.Where(p => p.Status.Count > 0).GroupBy(p => p.Title + "|" + string.Join(";", p.Status.ToArray())).OrderByDescending(g => score(g.First())).ThenBy(g => g.First().Status.Count))
            {
                var first = g.First();
                bool relevant = score(first) > 0;
                if (sb.Length > maxChars || !relevant && listed >= 6 && sb.Length > maxChars / 2) { left++; continue; }
                var lines = first.Status.Where(x => !IsClutter(x)).Take(relevant ? 16 : 5).ToArray();
                if (lines.Length == 0) continue;
                string fold = first.Deployed == 1 ? " [extended]" : first.Deployed == 0 ? " [folded]" : "";
                sb.AppendLine("- " + first.Title + (g.Count() > 1 ? " ×" + g.Count() : "") + fold + ": " + string.Join("; ", lines) + (first.Status.Count > lines.Length ? "; (" + (first.Status.Count - lines.Length) + " more lines)" : ""));
                listed++;
            }
            if (left > 0) sb.AppendLine("(" + left + " more kinds of part have status lines; ask about them by name to see them)");
            return listed == 0 ? "" : sb.ToString().TrimEnd();
        }

        public static string Handbook(CraftSheet sheet, int maxChars = 5200, string question = "")
        {
            if (sheet == null || sheet.Parts.Count == 0) return "";
            sheet.NeedControls();
            var sb = new StringBuilder();
            sb.AppendLine("WORK ORDERS. When the director asks the team to CHANGE the craft (not to advise), irma writes a work order: add \"order\": {\"title\": \"...\", \"steps\": [...]} to the JSON. The workshop checks each step against the real craft, shows the director the list, and makes the changes only when the director presses Apply, so write the reply as a proposal (\"Here is the work order\"), never as if it were already done. Name parts exactly as on the list below. Steps you can use:");
            sb.AppendLine("- {\"do\": \"stage\", \"part\": \"<part name>\", \"to\": <stage number>, \"new\": true|false}: move those parts to that stage. \"new\": true makes a new stage at that number and pushes the ones there upward. Stage numbers are the game's: the highest fires first, stage 0 last.");
            sb.AppendLine("- {\"do\": \"group\", \"part\": \"<part name>\", \"action\": \"<action name from the list>\", \"group\": \"1\"..\"10\" or gear|lights|brakes|rcs|sas|abort|stage, \"remove\": true|false}: put that action on an action group key, or take it off.");
            sb.AppendLine("- {\"do\": \"set\", \"part\": \"<part name>\", \"setting\": \"<setting name from the list>\", \"value\": <number, on/off, or one of the choices>}: change a setting in the part's right-click window (thrust limiter, gimbal, control authority, deploy limits and so on). Only settings on the list, only values inside the range shown.");
            if (!sheet.Flying) sb.AppendLine("- {\"do\": \"swap\", \"part\": \"<part on the craft>\", \"with\": \"<exact name of an unlocked part>\"}: exchange a part for another of the same sort and size (engine for engine, tank for tank). Builder only. The new part takes the old one's place; its settings start at their defaults. Only propose parts you have been told are unlocked.");
            sb.AppendLine("- {\"do\": \"press\", \"part\": \"<part name>\", \"button\": \"<button name from the list>\"}: press a button in the part's right-click window once (what add-ons use for things that are not a slider or a switch). Use a setting when there is one; a press cannot be undone by the workshop.");
            sb.AppendLine("Settings include what add-ons put on a part: its variant, its B9 or Kerbalism Configure choice (what a drill mines, what a converter makes, what a slot holds), its scale, what its tanks hold and whether each resource may flow. They are all changed with \"set\".");
            sb.AppendLine("A step covers every part with that name. To pick some of them add \"in\": <the stage they are in now> or \"on\": \"<name of the part they are attached to>\". At most " + MaxSteps + " steps. Only write steps for what the director asked; if what they want is not on this menu, say so plainly and leave \"order\" out. Never put an action on stage or abort unless the director said so.");
            sb.AppendLine("PARTS AND WHAT THEY CAN DO (name ×count, stage now, actions with the key each is on, settings with their range and value now, then buttons). \"Also\" names further settings on that part that can be set the same way:");
            // The parts the director is talking about come first, so they are never the ones cut off; add-on clutter comes last.
            var words = Norm(question).Split(new[] { ' ', ',', '.', '?', '!', ':', ';', '\'', '"', '(', ')' }, StringSplitOptions.RemoveEmptyEntries).Where(w => w.Length >= 3 && w != "the" && w != "and" && w != "all" && w != "for" && w != "with").Select(w => w.EndsWith("s") && w.Length > 4 ? w.Substring(0, w.Length - 1) : w).Distinct().ToList();
            foreach (var g in sheet.Parts.GroupBy(p => p.Title).OrderByDescending(g => Relevance(g.First(), words)).ThenByDescending(g => g.Any(p => p.Modules.Any(m => m.Staged))).ThenBy(g => g.Key))
            {
                if (sb.Length > maxChars) { sb.AppendLine("(more parts on the craft sheet)"); break; }
                var first = g.First();
                bool staged = g.Any(p => p.Modules.Any(m => m.Staged));
                if (!staged && first.Actions.Count == 0 && first.Settings.Count == 0 && first.Buttons.Count == 0) continue;
                string stages = string.Join("/", g.Select(p => p.Stage).Distinct().OrderByDescending(x => x).Select(x => x.ToString()).ToArray());
                string acts = string.Join(", ", first.Actions.OrderBy(a => IsClutter(a.Label)).GroupBy(a => a.Label).Select(a => a.Key + (a.First().Groups != "" ? " [" + a.First().Groups + "]" : "")).Take(8).ToArray());
                // A part the director named gets its whole list; the rest get the most useful few and the names of the others.
                // What the director named first, then what a part is switched to (a mod's chooser), then the ordinary settings, then the tanks, then clutter.
                var ordered = first.Settings.OrderBy(x => IsClutter(x.Label) ? 4 : words.Any(w => x.Label.ToLowerInvariant().Contains(w) || x.Options.Any(o => o.ToLowerInvariant().Contains(w))) ? 0 : x.Module == "@resource" ? 3 : x.Module.StartsWith("@") ? 1 : 2).ToList();
                int full = Relevance(first, words) > 0 ? 16 : 6;
                string sets = string.Join(", ", ordered.Take(full).Select(x => x.Label + " (" + x.Range + ", now " + x.Value + ")").ToArray());
                var rest = ordered.Skip(full).Where(x => !IsClutter(x.Label)).Select(x => x.Label).Take(14).ToArray();
                if (rest.Length > 0) sets += ". Also: " + string.Join(", ", rest);
                string buttons = string.Join(", ", first.Buttons.Where(b => !IsClutter(b.Label)).Select(b => b.Label).Distinct().Take(Relevance(first, words) > 0 ? 12 : 5).ToArray());
                sb.AppendLine("- " + g.Key + (g.Count() > 1 ? " ×" + g.Count() : "") + (staged ? ", stage " + stages : "") + (acts != "" ? ": " + acts : "") + (sets != "" ? ". Settings: " + sets : "") + (buttons != "" ? ". Buttons: " + buttons : ""));
            }
            return sb.ToString().TrimEnd();
        }

        /// <summary>Words that ask for a burn to be planned; they only count in flight.</summary>
        static readonly string[] FlightWords = { "maneuver", "manoeuvre", "circulari", "transfer", "plan a", "plot", "burn", "relay", "constellation", "rendezvous", "intercept", "match plane", "inclination", "apoapsis", "periapsis", "get me to", "take me to" };
        static readonly string[] ChangeWords =
        {
            "program", "action group", "staging", "restage", "re-stage", "rearrange", "reorder", "move the", "put the", "assign", "set up", "set the", "swap", "replace", "change the", "make the", "bind", "wire", "work order",
            "toggle", "kos", "script", "automatic", "by itself", "whenever", "come on", "turn on", "turn off", "switch on", "switch off", "limiter", "thrust limit", "gimbal", "authority", "turn down", "turn up", "fix the stag", "fix my stag", "can you set", "can you make", "can you put", "can you move", "node", "configure", "harvest", "mine ", "drill", "variant", "switch", "convert", "resource", "scale", "press", "button", "mode", "tank", "fill", "empty", "drain", "rename", "naming",
        };
        static readonly string[] Verbs = { "limit", "set", "lock", "unlock", "put", "move", "make", "turn", "switch", "program", "swap", "replace", "write", "delete", "remove", "add", "assign", "bind", "change", "fix", "reduce", "increase", "lower", "raise", "enable", "disable", "toggle", "deploy", "when", "if", "do", "have", "give", "take", "map", "stage", "restage", "arm", "warn", "show", "automate", "exchange", "tune", "adjust", "cap", "throttle" };
        /// <summary>Whether the director's words ask for a change to the craft (so the menu is worth its tokens).</summary>
        public static bool Wanted(string question, bool flying = false)
        {
            string q = Norm(question);
            // An instruction ("Limit the Mainsail to 80%") is a request for a change even when none of the usual words are in it.
            string firstWord = q.Split(new[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
            if (firstWord == "please" || firstWord == "ok" || firstWord == "okay" || firstWord == "now") firstWord = q.Split(new[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries).Skip(1).FirstOrDefault() ?? "";
            if (Verbs.Contains(firstWord)) return true;
            if (Verbs.Any(v => q.Contains("can you " + v + " ") || q.Contains("could you " + v + " ") || q.Contains("please " + v + " ") || q.Contains("want you to " + v + " "))) return true;
            return ChangeWords.Any(w => q.Contains(w)) || flying && FlightWords.Any(w => q.Contains(w));
        }

        /// <summary>The order as the team's own words would list it, for the chat history sent back to the model.</summary>
        public static string Summary(WorkOrder o)
        {
            return "[work order, " + o.Status + ": " + string.Join("; ", o.Steps.Select(s => s.Text + (s.Problem != "" ? " (NOT POSSIBLE: " + s.Problem + ")" : s.Result != "" ? " (" + s.Result + ")" : "")).ToArray()) + "]";
        }
    }
}
