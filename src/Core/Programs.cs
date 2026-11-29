using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace KerbalNews
{
    /// <summary>One test in a program: a reading compared with a number ("height above the ground below 91 m") or with a word ("situation is landed").</summary>
    public class ProgCond
    {
        public string Reading = "", Op = "below", Word = "", Said = "";
        public double Value;

        public void Save(DataNode n) { n.Add("reading", Reading); n.Add("op", Op); n.Add("value", Value); n.AddText("word", Word); n.AddText("said", Said); }
        public static ProgCond Load(DataNode n) { return new ProgCond { Reading = n.Get("reading") ?? "", Op = n.Get("op") ?? "below", Value = n.GetDouble("value"), Word = n.GetText("word"), Said = n.GetText("said") }; }
    }

    /// <summary>One thing a program does when it fires. Parts are named, not numbered, so a program survives the craft being rebuilt or staged.</summary>
    public class ProgAction
    {
        public string Do = "", Text = "";
        public bool Flag;
        public Dictionary<string, string> Args = new Dictionary<string, string>();
        public string Arg(string key, string def = "") { string v; return Args.TryGetValue(key, out v) && v != null ? v : def; }

        public void Save(DataNode n)
        {
            n.Add("do", Do); n.AddText("text", Text); n.Add("flag", Flag ? "1" : "0");
            foreach (var kv in Args) { var a = n.AddNode("ARG"); a.Add("k", kv.Key); a.AddText("v", kv.Value); }
        }
        public static ProgAction Load(DataNode n)
        {
            var a = new ProgAction { Do = n.Get("do") ?? "", Text = n.GetText("text"), Flag = n.Get("flag") == "1" };
            foreach (var x in n.GetNodes("ARG")) a.Args[x.Get("k")] = x.GetText("v");
            return a;
        }
    }

    /// <summary>
    /// A rule the engineering team has set up on a craft: when every test holds, do these things; optionally do other
    /// things when the tests stop holding. A program made in the builder belongs to the design (VesselId is empty) and
    /// each launch of that design gets its own running copy.
    /// </summary>
    public class CraftProgram
    {
        public string Id = "", Name = "", Craft = "", VesselId = "", TemplateId = "";
        public bool On = true, Repeat = true;
        public List<ProgCond> When = new List<ProgCond>();
        public List<ProgAction> Then = new List<ProgAction>(), Otherwise = new List<ProgAction>();
        /// <summary>Whether the tests held the last time they were looked at, and whether they have been looked at at all.</summary>
        public bool Held, Seen;
        public int Fired;
        public double CreatedUT, LastUT;
        public string LastNote = "";

        public bool IsDesign { get { return VesselId == ""; } }
        public bool Flagged { get { return Then.Concat(Otherwise).Any(a => a.Flag); } }

        /// <summary>The rule in plain words.</summary>
        public string Rule
        {
            get
            {
                string s = "When " + string.Join(" and ", When.Select(Programs.Words).ToArray()) + ": " + string.Join(", ", Then.Select(a => a.Text).ToArray());
                if (Otherwise.Count > 0) s += ". When that stops being true: " + string.Join(", ", Otherwise.Select(a => a.Text).ToArray());
                return s + (Repeat ? "" : " (once only)");
            }
        }

        public void Save(DataNode n)
        {
            n.Add("id", Id); n.AddText("name", Name); n.AddText("craft", Craft); n.Add("vessel", VesselId); n.Add("template", TemplateId);
            n.Add("on", On ? "1" : "0"); n.Add("repeat", Repeat ? "1" : "0"); n.Add("held", Held ? "1" : "0"); n.Add("seen", Seen ? "1" : "0");
            n.Add("fired", Fired); n.Add("created", CreatedUT); n.Add("last", LastUT); n.AddText("note", LastNote);
            foreach (var c in When) c.Save(n.AddNode("WHEN"));
            foreach (var a in Then) a.Save(n.AddNode("THEN"));
            foreach (var a in Otherwise) a.Save(n.AddNode("ELSE"));
        }

        public static CraftProgram Load(DataNode n)
        {
            var p = new CraftProgram
            {
                Id = n.Get("id") ?? "", Name = n.GetText("name"), Craft = n.GetText("craft"), VesselId = n.Get("vessel") ?? "", TemplateId = n.Get("template") ?? "",
                On = n.Get("on") != "0", Repeat = n.Get("repeat") != "0", Held = n.Get("held") == "1", Seen = n.Get("seen") == "1",
                Fired = (int)n.GetDouble("fired"), CreatedUT = n.GetDouble("created"), LastUT = n.GetDouble("last"), LastNote = n.GetText("note"),
            };
            foreach (var c in n.GetNodes("WHEN")) p.When.Add(ProgCond.Load(c));
            foreach (var a in n.GetNodes("THEN")) p.Then.Add(ProgAction.Load(a));
            foreach (var a in n.GetNodes("ELSE")) p.Otherwise.Add(ProgAction.Load(a));
            return p;
        }

        public CraftProgram CopyFor(string vesselId)
        {
            var n = new DataNode("P"); Save(n);
            var c = Load(n);
            c.Id = "p" + Guid.NewGuid().ToString("N").Substring(0, 8); c.TemplateId = Id; c.VesselId = vesselId; c.Held = false; c.Seen = false; c.Fired = 0; c.LastUT = 0; c.LastNote = "";
            return c;
        }
    }

    /// <summary>What a program did on one look: which program, whether its tests started or stopped holding, and the actions to carry out.</summary>
    public class ProgFiring
    {
        public CraftProgram Program;
        public bool Rising;
        public List<ProgAction> Actions;
        public string Why = "";
    }

    /// <summary>The team's own small rule engine: fixed readings, fixed actions, checked a few times a second in flight.</summary>
    public static class Programs
    {
        public const int MaxPrograms = 60, MaxConds = 4, MaxActions = 6;

        /// <summary>Readings a test can use: key, plain words, unit shown, then other names the team may use.</summary>
        static readonly string[][] ReadingTable =
        {
            new[] { "radar", "height above the ground", "m", "radaraltitude", "agl", "height", "heightaboveground", "terrain" },
            new[] { "altitude", "altitude above sea level", "m", "alt", "asl", "sealevel" },
            new[] { "speed", "surface speed", "m/s", "surfacespeed", "velocity", "srfspeed" },
            new[] { "orbitspeed", "orbital speed", "m/s", "orbitalspeed", "orbitvelocity" },
            new[] { "vspeed", "vertical speed", "m/s", "verticalspeed", "climbrate", "sinkrate" },
            new[] { "apoapsis", "apoapsis", "m", "ap", "apa" },
            new[] { "periapsis", "periapsis", "m", "pe", "pea" },
            new[] { "timetoap", "time to apoapsis", "s", "timetoapoapsis", "eta_ap" },
            new[] { "timetope", "time to periapsis", "s", "timetoperiapsis", "eta_pe" },
            new[] { "missiontime", "mission time", "s", "met", "time" },
            new[] { "gforce", "g-force", "g", "g", "gee" },
            new[] { "q", "dynamic pressure", "kPa", "dynamicpressure", "dynpressure" },
            new[] { "throttle", "throttle", "%" },
            new[] { "stage", "the current stage number", "" , "currentstage" },
            new[] { "ec", "electric charge", "%", "electriccharge", "battery", "power" },
            new[] { "situation", "the craft", "", "state" },
            new[] { "body", "the body it is at", "", "planet", "soi" },
        };
        public static readonly string[] Situations = { "prelaunch", "landed", "splashed", "flying", "suborbital", "orbiting", "escaping" };
        static readonly Dictionary<string, double> Units = new Dictionary<string, double>
        {
            { "m", 1 }, { "meter", 1 }, { "meters", 1 }, { "metre", 1 }, { "metres", 1 }, { "km", 1000 }, { "ft", 0.3048 }, { "feet", 0.3048 }, { "foot", 0.3048 }, { "mi", 1609.344 }, { "miles", 1609.344 },
            { "m/s", 1 }, { "km/h", 1 / 3.6 }, { "kph", 1 / 3.6 }, { "mph", 0.44704 }, { "kn", 0.514444 }, { "knots", 0.514444 }, { "km/s", 1000 },
            { "s", 1 }, { "sec", 1 }, { "seconds", 1 }, { "min", 60 }, { "minutes", 60 }, { "h", 3600 }, { "hours", 3600 }, { "%", 1 }, { "percent", 1 }, { "g", 1 }, { "kpa", 1 }, { "", 1 },
        };

        static string Norm(string s) { return (s ?? "").Trim().ToLowerInvariant().Replace(" ", "").Replace("_", "").Replace("-", ""); }

        /// <summary>The key of a reading from whatever the team called it. A resource on the craft is read as "res:Name" (percent full).</summary>
        public static string ReadingKey(string said, CraftSheet sheet)
        {
            string want = Norm(said);
            if (want == "") return "";
            foreach (var r in ReadingTable) if (r[0] == want || Norm(r[1]) == want || r.Skip(3).Contains(want)) return r[0];
            if (want.StartsWith("res:") || want.StartsWith("resource:")) want = want.Substring(want.IndexOf(':') + 1);
            if (want == "fuel") want = "liquidfuel";
            if (sheet != null)
                foreach (var name in sheet.Parts.SelectMany(p => p.Res).Select(r => r.Name).Distinct())
                    if (Norm(name) == want) return "res:" + name;
            return "";
        }

        /// <summary>A number the team wrote with or without a unit ("300 ft", "250km", "5min", or a bare number with the unit beside it), in metres, m/s or seconds.</summary>
        public static bool Quantity(string raw, string unit, out double value)
        {
            value = 0;
            raw = (raw ?? "").Trim(); unit = (unit ?? "").Trim().ToLowerInvariant();
            int cut = raw.Length;
            while (cut > 0 && !(char.IsDigit(raw[cut - 1]) || raw[cut - 1] == '.')) cut--;
            if (cut < raw.Length) unit = raw.Substring(cut).Trim().ToLowerInvariant();
            double v, k;
            if (!double.TryParse(raw.Substring(0, cut).Replace(",", "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out v)) return false;
            if (!Units.TryGetValue(unit, out k)) return false;
            value = v * k;
            return true;
        }

        static string[] Row(string key) { return ReadingTable.FirstOrDefault(r => r[0] == key); }
        static string Num(double v) { return Math.Abs(v) >= 20 || Math.Abs(v - Math.Round(v)) < 1e-6 ? Math.Round(v).ToString("#,0", CultureInfo.InvariantCulture) : v.ToString("0.##", CultureInfo.InvariantCulture); }

        /// <summary>A test in plain words.</summary>
        public static string Words(ProgCond c)
        {
            if (c.Reading.StartsWith("res:")) return c.Reading.Substring(4) + " is " + c.Op + " " + Num(c.Value) + "%";
            var row = Row(c.Reading);
            string label = row != null ? row[1] : c.Reading, unit = row != null ? row[2] : "";
            if (c.Op == "is") return label + " is " + c.Word;
            string said = c.Said != "" && Norm(c.Said) != Norm(Num(c.Value) + unit) ? " (" + c.Said + ")" : "";
            return label + " is " + c.Op + " " + Num(c.Value) + (unit == "%" || unit == "" ? unit : " " + unit) + said;
        }

        static List<Dictionary<string, object>> Objects(string json)
        {
            var list = new List<Dictionary<string, object>>();
            if (string.IsNullOrEmpty(json)) return list;
            object root;
            try { root = Json.Parse(json); } catch { return list; }
            var arr = Json.Arr(root);
            if (arr != null) { foreach (var x in arr) { var o = Json.Obj(x); if (o != null) list.Add(o); } }
            else { var one = Json.Obj(root); if (one != null) list.Add(one); }
            return list;
        }

        static string Str(Dictionary<string, object> o, string key)
        {
            object v;
            if (!o.TryGetValue(key, out v) || v == null) return "";
            return v is bool ? ((bool)v ? "true" : "false") : Convert.ToString(v, CultureInfo.InvariantCulture).Trim();
        }

        /// <summary>
        /// Builds a program from a work-order step ({"do":"program","name":..,"when":[..],"then":[..],"otherwise":[..],"repeat":..})
        /// and checks every part of it against the craft. The reason it cannot be built comes back in problem.
        /// </summary>
        public static CraftProgram Parse(WorkStep step, CraftSheet sheet, out string problem)
        {
            problem = "";
            if (sheet != null) sheet.NeedControls();
            var p = new CraftProgram { Id = "p" + Guid.NewGuid().ToString("N").Substring(0, 8), Name = ResponseParser.Clip(step.Arg("name", "Program").Trim(), 50) };
            if (p.Name == "") p.Name = "Program";
            p.Repeat = step.Arg("repeat") == "" || step.Yes("repeat");
            if (step.Yes("once")) p.Repeat = false;
            foreach (var o in Objects(step.Arg("when")).Take(MaxConds))
            {
                string key = ReadingKey(Str(o, "reading"), sheet);
                if (key == "") { problem = "\"" + Str(o, "reading") + "\" is not a reading a program can test (use " + string.Join(", ", ReadingTable.Select(r => r[0]).ToArray()) + ", or a resource on the craft)"; return p; }
                var c = new ProgCond { Reading = key };
                if (key == "situation" || key == "body")
                {
                    c.Op = "is"; c.Word = Str(o, "is");
                    if (c.Word == "") { problem = "the test on " + key + " needs \"is\""; return p; }
                    if (key == "situation")
                    {
                        string w = Norm(c.Word);
                        if (w == "inorbit" || w == "orbit") w = "orbiting"; else if (w == "inflight" || w == "flight" || w == "atmosphere") w = "flying"; else if (w == "onthepad" || w == "pad") w = "prelaunch"; else if (w == "suborbit") w = "suborbital"; else if (w == "splasheddown") w = "splashed";
                        if (!Situations.Contains(w)) { problem = "the craft's situation can be " + string.Join(", ", Situations) + ", not \"" + c.Word + "\""; return p; }
                        c.Word = w;
                    }
                }
                else
                {
                    string op = o.ContainsKey("below") ? "below" : o.ContainsKey("above") ? "above" : "";
                    if (op == "") { problem = "the test on " + key + " needs \"below\" or \"above\""; return p; }
                    string raw = Str(o, op), unit = Str(o, "unit").ToLowerInvariant();
                    // "300 ft" written as one value.
                    int cut = raw.Length;
                    while (cut > 0 && !(char.IsDigit(raw[cut - 1]) || raw[cut - 1] == '.')) cut--;
                    if (unit == "" && cut < raw.Length) unit = raw.Substring(cut).Trim().ToLowerInvariant();
                    double v, k;
                    if (!double.TryParse(raw.Substring(0, cut).Replace(",", "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out v)) { problem = "\"" + raw + "\" is not a number for the test on " + key; return p; }
                    if (!Units.TryGetValue(unit, out k)) { problem = "\"" + unit + "\" is not a unit the workshop knows (m, km, ft, m/s, km/h, mph, s, min, %)"; return p; }
                    c.Op = op; c.Value = v * k;
                    if (k != 1) c.Said = Num(v) + " " + unit;
                }
                p.When.Add(c);
            }
            if (p.When.Count == 0) { problem = "the program has no \"when\" test"; return p; }
            foreach (var pair in new[] { new KeyValuePair<string, List<ProgAction>>("then", p.Then), new KeyValuePair<string, List<ProgAction>>("otherwise", p.Otherwise) })
                foreach (var o in Objects(step.Arg(pair.Key)).Take(MaxActions))
                {
                    var a = Action(o, sheet, out problem);
                    if (problem != "") return p;
                    pair.Value.Add(a);
                }
            if (p.Then.Count == 0) problem = "the program has nothing to do in \"then\"";
            return p;
        }

        static readonly string[] SasModes = { "StabilityAssist", "Prograde", "Retrograde", "Normal", "Antinormal", "RadialIn", "RadialOut", "Target", "AntiTarget", "Maneuver" };

        static ProgAction Action(Dictionary<string, object> o, CraftSheet sheet, out string problem)
        {
            problem = "";
            var a = new ProgAction { Do = Norm(Str(o, "do")) };
            string state = Norm(Str(o, "state"));
            if (state == "") state = "on";
            switch (a.Do)
            {
                case "group":
                {
                    string g = WorkOrders.GroupName(Str(o, "group"));
                    if (g == "") { problem = "\"" + Str(o, "group") + "\" is not an action group"; return a; }
                    if (state != "on" && state != "off" && state != "toggle") { problem = "a group can be switched on, off or toggle, not \"" + state + "\""; return a; }
                    if (g == "Stage") { a.Do = "stage"; a.Text = "fire the next stage"; a.Flag = true; return a; }
                    a.Args["group"] = g; a.Args["state"] = state;
                    a.Text = (state == "toggle" ? "toggle " : "switch ") + WorkOrders.GroupWords(g) + (state == "toggle" ? "" : " " + state);
                    a.Flag = g == "Abort";
                    return a;
                }
                case "action":
                case "set":
                {
                    var step = new WorkStep { Do = a.Do == "action" ? "group" : "set" };
                    foreach (var kv in o) if (kv.Value != null && !(kv.Value is Dictionary<string, object>) && !(kv.Value is List<object>)) step.Args[kv.Key.ToLowerInvariant()] = Str(o, kv.Key);
                    var parts = WorkOrders.Find(sheet, step, out problem);
                    if (problem != "") return a;
                    var first = sheet.Parts[parts[0]];
                    a.Args["part"] = first.Title;
                    if (a.Do == "action")
                    {
                        var act = WorkOrders.FindAction(first, step.Arg("action"));
                        if (act == null) { problem = first.Title + " has no action called \"" + step.Arg("action") + "\"" + (first.Actions.Count > 0 ? " (it has: " + string.Join(", ", first.Actions.Select(x => x.Label).Distinct().Take(8).ToArray()) + ")" : ""); return a; }
                        a.Args["action"] = act.Label; a.Args["actionname"] = act.Name; a.Args["module"] = act.Module; a.Args["state"] = state == "off" ? "off" : "on";
                        a.Text = "\"" + act.Label + "\" on " + WorkOrders.Named(sheet, parts);
                    }
                    else
                    {
                        WorkOrders.CheckSet(step, sheet, true);
                        if (step.Problem != "") { problem = step.Problem; return a; }
                        foreach (var k in new[] { "setting", "field", "module", "kind", "value" }) a.Args[k] = step.Arg(k);
                        a.Text = char.ToLowerInvariant(step.Text[0]) + step.Text.Substring(1);
                    }
                    return a;
                }
                case "throttle":
                {
                    double v;
                    if (!double.TryParse(Str(o, "value").Replace("%", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out v) || v < 0 || v > 100) { problem = "throttle takes 0 to 100"; return a; }
                    a.Args["value"] = v.ToString("R", CultureInfo.InvariantCulture); a.Text = "set the throttle to " + Num(v) + "%"; a.Flag = true;
                    return a;
                }
                case "stage": a.Text = "fire the next stage"; a.Flag = true; return a;
                case "sas":
                {
                    string m = Norm(Str(o, "mode"));
                    if (m == "" || m == "hold" || m == "stability") m = "stabilityassist";
                    string mode = SasModes.FirstOrDefault(x => x.ToLowerInvariant() == m);
                    if (mode == null) { problem = "SAS can hold " + string.Join(", ", SasModes) + ", not \"" + Str(o, "mode") + "\""; return a; }
                    a.Args["mode"] = mode; a.Text = "point SAS " + (mode == "StabilityAssist" ? "to hold steady" : mode.ToLowerInvariant());
                    return a;
                }
                case "message":
                {
                    string t = ResponseParser.Clip(Str(o, "text"), 120);
                    if (t == "") { problem = "the message has no text"; return a; }
                    a.Args["text"] = t; a.Text = "show \"" + t + "\" on screen";
                    return a;
                }
                default: problem = "\"" + Str(o, "do") + "\" is not something a program can do (group, action, set, throttle, stage, sas, message)"; return a;
            }
        }

        /// <summary>Whether the tests hold on these readings. Null when a reading it needs is missing.</summary>
        public static bool? Holds(CraftProgram p, Dictionary<string, double> readings, Dictionary<string, string> words)
        {
            foreach (var c in p.When)
            {
                if (c.Op == "is")
                {
                    string w;
                    if (words == null || !words.TryGetValue(c.Reading, out w)) return null;
                    if (!string.Equals(w, c.Word, StringComparison.OrdinalIgnoreCase)) return false;
                    continue;
                }
                double v;
                if (readings == null || !readings.TryGetValue(c.Reading, out v) || double.IsNaN(v)) return null;
                // Once it holds it keeps holding until the reading is clear of the line by 2%, so a craft sitting on the line does not flicker.
                double band = p.Held ? Math.Max(Math.Abs(c.Value) * 0.02, 0.01) : 0;
                if (c.Op == "below" ? !(v < c.Value + band) : !(v > c.Value - band)) return false;
            }
            return true;
        }

        /// <summary>The readings a program's tests use, with their values, for the log.</summary>
        public static string Readout(CraftProgram p, Dictionary<string, double> readings, Dictionary<string, string> words)
        {
            return string.Join(", ", p.When.Select(c =>
            {
                double v; string w;
                if (c.Op == "is") return c.Reading + "=" + (words != null && words.TryGetValue(c.Reading, out w) ? w : "?");
                return c.Reading + "=" + (readings != null && readings.TryGetValue(c.Reading, out v) ? v.ToString("0.##", CultureInfo.InvariantCulture) : "?") + " (" + c.Op + " " + c.Value.ToString("0.##", CultureInfo.InvariantCulture) + ")";
            }).ToArray());
        }

        /// <summary>One look at a vessel's programs. Returns what should be carried out now.</summary>
        public static List<ProgFiring> Tick(IEnumerable<CraftProgram> programs, Dictionary<string, double> readings, Dictionary<string, string> words, double ut)
        {
            var fired = new List<ProgFiring>();
            foreach (var p in programs)
            {
                if (!p.On) continue;
                bool? holds = Holds(p, readings, words);
                if (holds == null) { if (p.LastNote != "a reading is missing") { p.LastNote = "a reading is missing"; WorkLog.Write("program " + p.Id, "\"" + p.Name + "\" cannot be checked, a reading is missing: " + Readout(p, readings, words)); } continue; }
                bool was = p.Held, first = !p.Seen;
                p.Seen = true; p.Held = holds.Value;
                if (holds.Value && (!was || first))
                {
                    p.Fired++; p.LastUT = ut; p.LastNote = "fired";
                    fired.Add(new ProgFiring { Program = p, Rising = true, Actions = p.Then, Why = Readout(p, readings, words) });
                    if (!p.Repeat && p.Otherwise.Count == 0) { p.On = false; p.LastNote = "fired once, finished"; }
                }
                else if (!holds.Value && was && !first)
                {
                    p.LastUT = ut; p.LastNote = "stopped holding";
                    if (p.Otherwise.Count > 0) fired.Add(new ProgFiring { Program = p, Rising = false, Actions = p.Otherwise, Why = Readout(p, readings, words) });
                    if (!p.Repeat) { p.On = false; p.LastNote = "ran once, finished"; }
                }
            }
            return fired;
        }

        /// <summary>The menu the team writes programs from, and the programs already on this craft.</summary>
        public static string Handbook(CraftSheet sheet, IEnumerable<CraftProgram> existing)
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("PROGRAMS. A work-order step can also set up a rule the craft follows by itself in flight:");
            sb.AppendLine("- {\"do\": \"program\", \"name\": \"<short name>\", \"when\": [{\"reading\": \"<reading>\", \"below\"|\"above\": <number>, \"unit\": \"<unit>\"} or {\"reading\": \"situation\"|\"body\", \"is\": \"<word>\"}], \"then\": [<actions>], \"otherwise\": [<actions when it stops being true>], \"repeat\": true|false}");
            sb.AppendLine("Readings: " + string.Join(", ", ReadingTable.Select(r => r[0] + " (" + r[1] + (r[2] != "" ? ", " + r[2] : "") + ")").ToArray()) + ", or the name of a resource on the craft (percent full). Situation is one of " + string.Join("|", Situations) + ". Give the number in the director's own unit with \"unit\" (ft, km, km/h and so on): the workshop converts it. All tests in \"when\" must hold together (at most " + MaxConds + ").");
            sb.AppendLine("Actions (at most " + MaxActions + "): {\"do\": \"group\", \"group\": \"lights|gear|brakes|rcs|sas|abort|1..10\", \"state\": \"on|off|toggle\"}; {\"do\": \"action\", \"part\": \"<part name>\", \"action\": \"<action name>\"}; {\"do\": \"set\", \"part\": \"<part name>\", \"setting\": \"<setting>\", \"value\": <value>}; {\"do\": \"sas\", \"mode\": \"prograde|retrograde|normal|antinormal|radialin|radialout|target|maneuver|stabilityassist\"}; {\"do\": \"message\", \"text\": \"<shown on screen>\"}; {\"do\": \"throttle\", \"value\": 0-100}; {\"do\": \"stage\"}.");
            sb.AppendLine("Use throttle and stage in a program ONLY when the director asked for exactly that in words: they are marked as dangerous on the card. \"repeat\": true (the default) fires every time the tests start to hold; false fires once. The program runs only while the director is flying that craft, is checked four times a second, and waits during on-rails time warp (it is looked at again when the warp ends): say so when it matters. To remove one: {\"do\": \"unprogram\", \"name\": \"<its name>\"}.");
            var list = existing == null ? new List<CraftProgram>() : existing.ToList();
            if (list.Count > 0)
            {
                sb.AppendLine("PROGRAMS ALREADY ON THIS CRAFT:");
                foreach (var p in list.Take(12)) sb.AppendLine("- \"" + p.Name + "\"" + (p.On ? "" : " (switched off)") + ": " + p.Rule + (p.Fired > 0 ? " [fired " + p.Fired + "×]" : ""));
            }
            return sb.ToString().TrimEnd();
        }
    }
}
