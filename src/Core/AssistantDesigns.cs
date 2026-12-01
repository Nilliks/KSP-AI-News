using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace KerbalNews
{
    /// <summary>The facts of one saved version of a craft file, small enough to keep in the save.</summary>
    public class DesignVersion
    {
        /// <summary>Game time when this version was first seen.</summary>
        public double UT;
        public int Parts, Stages, Crew;
        public double Mass, Cost, Dv;   // tonnes, funds, m/s in vacuum (estimate)
        /// <summary>Part title and how many.</summary>
        public List<KeyValuePair<string, int>> Items = new List<KeyValuePair<string, int>>();
        /// <summary>Resource and how much the craft holds when full.</summary>
        public List<KeyValuePair<string, double>> Res = new List<KeyValuePair<string, double>>();
        /// <summary>Parts per stage ("3:4,2:10"), so a staging change shows even when the parts are the same.</summary>
        public string Staging = "";

        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        /// <summary>Two versions with the same signature are the same design.</summary>
        public string Sig
        {
            get
            {
                return string.Join(";", Items.OrderBy(i => i.Key, StringComparer.Ordinal).Select(i => i.Key + "=" + i.Value).ToArray())
                    + "|" + string.Join(";", Res.OrderBy(r => r.Key, StringComparer.Ordinal).Select(r => r.Key + "=" + Math.Round(r.Value, 1).ToString(Inv)).ToArray()) + "|" + Staging;
            }
        }

        public static DesignVersion From(EngSnapshot s, double ut)
        {
            if (s == null || s.Sheet == null || s.Sheet.Parts.Count == 0) return null;
            var v = new DesignVersion { UT = ut, Parts = s.Sheet.Parts.Count, Mass = s.Mass, Crew = s.CrewCapacity, Stages = s.Sheet.MaxStage + 1 };
            v.Cost = s.Sheet.Parts.Sum(p => p.Cost);
            try { var dv = s.Stages.Count > 0 ? s.Stages : SheetDv.Solve(s.Sheet); v.Dv = dv.Sum(x => x.DvVac); } catch { }
            foreach (var g in s.Sheet.Parts.GroupBy(p => p.Title != "" ? p.Title : p.Name)) v.Items.Add(new KeyValuePair<string, int>(g.Key.Replace("|", "/"), g.Count()));
            foreach (var g in s.Sheet.Parts.SelectMany(p => p.Res).Where(r => !CraftSheet.Hidden(r.Name) && r.Max > 0).GroupBy(r => r.Name))
                v.Res.Add(new KeyValuePair<string, double>(g.Key, g.Sum(r => r.Max)));
            v.Staging = string.Join(",", s.Sheet.Parts.Where(p => p.Stage >= 0).GroupBy(p => p.Stage).OrderByDescending(g => g.Key).Select(g => g.Key + ":" + g.Count()).ToArray());
            return v;
        }

        public void Save(DataNode n)
        {
            n.Add("ut", UT); n.Add("parts", Parts); n.Add("stages", Stages); n.Add("crew", Crew);
            n.Add("mass", Mass); n.Add("cost", Cost); n.Add("dv", Dv); n.Add("staging", Staging);
            foreach (var i in Items) n.AddText("item", i.Value + "|" + i.Key);
            foreach (var r in Res) n.AddText("res", r.Value.ToString("R", Inv) + "|" + r.Key);
        }

        public static DesignVersion Load(DataNode n)
        {
            if (n == null) return null;
            var v = new DesignVersion { UT = n.GetDouble("ut"), Parts = n.GetInt("parts"), Stages = n.GetInt("stages"), Crew = n.GetInt("crew"), Mass = n.GetDouble("mass"), Cost = n.GetDouble("cost"), Dv = n.GetDouble("dv"), Staging = n.Get("staging", "") };
            foreach (string raw in n.GetAll("item"))
            {
                string t = TextCodec.Decode(raw); int cut = t.IndexOf('|'); int c;
                if (cut > 0 && int.TryParse(t.Substring(0, cut), out c)) v.Items.Add(new KeyValuePair<string, int>(t.Substring(cut + 1), c));
            }
            foreach (string raw in n.GetAll("res"))
            {
                string t = TextCodec.Decode(raw); int cut = t.IndexOf('|'); double d;
                if (cut > 0 && double.TryParse(t.Substring(0, cut), NumberStyles.Float, Inv, out d)) v.Res.Add(new KeyValuePair<string, double>(t.Substring(cut + 1), d));
            }
            return v;
        }
    }

    /// <summary>
    /// One craft file of this save as the assistant knows it. The game overwrites the file on every save, so the facts of
    /// the version before the latest change are kept here; that is what "what changed" is answered from.
    /// </summary>
    public class DesignRecord
    {
        public string Name = "", Where = "VAB";
        /// <summary>The file's write time when it was last read; a different one means the craft was saved again.</summary>
        public string Stamp = "";
        public DesignVersion Now, Before;
        /// <summary>False while the director is still working on it: saves made in one visit to the builder count as one new
        /// version, so the version before the visit stays the one to compare with.</summary>
        public bool Settled = true;
        public string Key { get { return Where + "/" + Name; } }

        public void Save(DataNode n)
        {
            n.AddText("name", Name); n.Add("where", Where); n.Add("stamp", Stamp);
            if (Now != null) Now.Save(n.AddNode("NOW"));
            if (Before != null) Before.Save(n.AddNode("BEFORE"));
        }

        public static DesignRecord Load(DataNode n)
        {
            return new DesignRecord { Name = n.GetText("name"), Where = n.Get("where", "VAB"), Stamp = n.Get("stamp", ""), Now = DesignVersion.Load(n.GetNode("NOW")), Before = DesignVersion.Load(n.GetNode("BEFORE")) };
        }
    }

    /// <summary>
    /// The assistant's view of craft saved in the VAB and SPH: which exist, which were saved lately, and what changed.
    /// Files are read with the engineering team's reader. Nothing here calls the AI.
    /// </summary>
    public partial class NewsEngine
    {
        /// <summary>
        /// Reads craft files that are new or were saved again, at most <paramref name="budget"/> of them (a read takes a moment),
        /// the newest first, or only the one named by <paramref name="onlyKey"/>. Returns how many still wait.
        /// </summary>
        public int DesignsScan(double ut, int budget, string onlyKey = null)
        {
            List<string[]> saved = null;
            try { saved = EngineeringSaved(); } catch (Exception e) { LastError = "Saved craft: " + e.Message; }
            if (saved == null || saved.Count == 0) return 0;
            var seen = new HashSet<string>();
            int waiting = 0;
            foreach (var e in saved)
            {
                if (e == null || e.Length < 3) continue;
                string key = e[1] + "/" + e[0], stamp = e.Length > 3 ? e[3] : "";
                seen.Add(key);
                DesignRecord rec;
                State.Designs.TryGetValue(key, out rec);
                if (rec != null && rec.Stamp == stamp && rec.Now != null) continue;
                if (budget <= 0 || (onlyKey != null && onlyKey != key)) { waiting++; continue; }
                budget--;
                DesignVersion v = null;
                try { v = DesignVersion.From(EngineeringLoadSaved(e[2]), ut); } catch (Exception ex) { LastError = "Saved craft: " + ex.Message; }
                if (rec == null) { rec = new DesignRecord { Name = e[0], Where = e[1] }; State.Designs[key] = rec; }
                rec.Stamp = stamp;
                if (v == null) continue; // unreadable: do not try again until it is saved again
                if (rec.Now == null) rec.Now = v;
                else if (rec.Now.Sig != v.Sig)
                {
                    if (rec.Settled) { rec.Before = rec.Now; rec.Settled = false; }
                    rec.Now = v;
                }
            }
            foreach (string gone in State.Designs.Keys.Where(k => !seen.Contains(k)).ToList()) State.Designs.Remove(gone);
            return waiting;
        }

        /// <summary>Called when the director moves to another scene: the next change to a craft starts a new version.</summary>
        public void DesignsSettle() { foreach (var r in State.Designs.Values) r.Settled = true; }

        // ------------------------------------------------------------------ loose names

        static readonly string[] DesignFiller = { "the", "new", "newly", "saved", "craft", "ship", "rocket", "design", "mission", "our", "latest", "updated", "version", "one", "that", "this", "just", "and", "for" };

        static string Stem(string w)
        {
            foreach (string end in new[] { "ings", "ing", "ers", "er", "ed", "es", "s" })
                if (w.Length > end.Length + 2 && w.EndsWith(end, StringComparison.Ordinal)) return w.Substring(0, w.Length - end.Length);
            return w;
        }

        static List<string> NameWords(string s)
        {
            var list = new List<string>();
            var sb = new StringBuilder();
            foreach (char c in (s ?? "").ToLowerInvariant() + " ")
            {
                if (char.IsLetterOrDigit(c)) { sb.Append(c); continue; }
                if (sb.Length > 0) { string w = sb.ToString(); sb.Length = 0; if (!DesignFiller.Contains(w)) list.Add(Stem(w)); }
            }
            return list;
        }

        static int EditDistance(string a, string b)
        {
            var d = new int[a.Length + 1, b.Length + 1];
            for (int i = 0; i <= a.Length; i++) d[i, 0] = i;
            for (int j = 0; j <= b.Length; j++) d[0, j] = j;
            for (int i = 1; i <= a.Length; i++)
                for (int j = 1; j <= b.Length; j++)
                    d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            return d[a.Length, b.Length];
        }

        static bool WordsAlike(string a, string b)
        {
            if (a == b) return true;
            bool digits = a.All(char.IsDigit) || b.All(char.IsDigit);
            if (digits || a.Length < 4 || b.Length < 4) return false;
            return a.StartsWith(b, StringComparison.Ordinal) || b.StartsWith(a, StringComparison.Ordinal) || EditDistance(a, b) <= 1;
        }

        /// <summary>How well a loosely typed name ("the driller", "test dilling mission") fits a craft name: 0 to 1, typos forgiven.</summary>
        public static double NameMatch(string asked, string name)
        {
            if (string.IsNullOrEmpty(asked) || string.IsNullOrEmpty(name)) return 0;
            if (string.Equals(asked.Trim(), name.Trim(), StringComparison.OrdinalIgnoreCase)) return 1;
            var q = NameWords(asked); var n = NameWords(name);
            if (q.Count == 0 || n.Count == 0) return 0;
            int hit = q.Count(w => n.Any(x => WordsAlike(w, x)));
            if (hit == 0) return 0;
            // Mostly "how much of what was asked is in the name", a little "how much of the name was asked for".
            return 0.8 * hit / q.Count + 0.19 * n.Count(x => q.Any(w => WordsAlike(w, x))) / n.Count;
        }

        // ------------------------------------------------------------------ what the assistant reads

        static string Tons(double t) { return t.ToString(t >= 100 ? "0" : "0.0", AInv) + " t"; }
        static string Signed(double d, string format) { return (d >= 0 ? "+" : "-") + Math.Abs(d).ToString(format, AInv); }

        static string DesignLine(DesignVersion v)
        {
            return v.Parts + " parts, " + Tons(v.Mass) + ", " + v.Stages + " stage" + (v.Stages == 1 ? "" : "s")
                + (v.Dv > 1 ? ", about " + Money(v.Dv) + " m/s of delta-v in vacuum (estimate)" : "") + (v.Crew > 0 ? ", seats " + v.Crew : ", no crew seats") + (v.Cost > 0 ? ", parts cost √" + Money(v.Cost) : "");
        }

        /// <summary>What is different between two versions, in a few lines; "" when nothing is.</summary>
        public static string DesignDiff(DesignVersion was, DesignVersion now)
        {
            if (was == null || now == null) return "";
            var sb = new StringBuilder();
            var a = was.Items.GroupBy(i => i.Key).ToDictionary(g => g.Key, g => g.Sum(x => x.Value));
            var b = now.Items.GroupBy(i => i.Key).ToDictionary(g => g.Key, g => g.Sum(x => x.Value));
            var added = b.Where(x => !a.ContainsKey(x.Key)).Select(x => x.Value + " x " + x.Key).ToList();
            var removed = a.Where(x => !b.ContainsKey(x.Key)).Select(x => x.Value + " x " + x.Key).ToList();
            var count = b.Where(x => a.ContainsKey(x.Key) && a[x.Key] != x.Value).Select(x => x.Key + " " + a[x.Key] + " -> " + x.Value).ToList();
            Action<string, List<string>> list = (label, items) =>
            {
                if (items.Count == 0) return;
                sb.AppendLine(label + ": " + string.Join("; ", items.Take(14).ToArray()) + (items.Count > 14 ? "; and " + (items.Count - 14) + " more" : ""));
            };
            list("Added", added); list("Removed", removed); list("Count changed", count);
            var ra = was.Res.GroupBy(r => r.Key).ToDictionary(g => g.Key, g => g.Sum(x => x.Value));
            var rb = now.Res.GroupBy(r => r.Key).ToDictionary(g => g.Key, g => g.Sum(x => x.Value));
            var res = new List<string>();
            foreach (string k in ra.Keys.Union(rb.Keys))
            {
                double x = ra.ContainsKey(k) ? ra[k] : 0, y = rb.ContainsKey(k) ? rb[k] : 0;
                if (Math.Abs(x - y) > 0.05 + 0.005 * Math.Max(x, y)) res.Add(CraftSheet.Short(k) + " " + Money(x) + " -> " + Money(y));
            }
            list("Capacity", res);
            var nums = new List<string>();
            if (now.Parts != was.Parts) nums.Add("parts " + was.Parts + " -> " + now.Parts);
            if (Math.Abs(now.Mass - was.Mass) >= 0.05) nums.Add("mass " + Tons(was.Mass) + " -> " + Tons(now.Mass) + " (" + Signed(now.Mass - was.Mass, "0.0") + ")");
            if (now.Stages != was.Stages) nums.Add("stages " + was.Stages + " -> " + now.Stages);
            if (Math.Abs(now.Dv - was.Dv) >= 10) nums.Add("delta-v " + Money(was.Dv) + " -> " + Money(now.Dv) + " m/s (" + Signed(now.Dv - was.Dv, "#,0") + ")");
            if (now.Crew != was.Crew) nums.Add("crew seats " + was.Crew + " -> " + now.Crew);
            if (Math.Abs(now.Cost - was.Cost) >= 1) nums.Add("parts cost √" + Money(was.Cost) + " -> √" + Money(now.Cost));
            list("Numbers", nums);
            if (sb.Length == 0 && was.Staging != now.Staging) sb.AppendLine("Same parts, but the staging order was rearranged.");
            return sb.ToString();
        }

        DesignRecord FindDesign(string asked)
        {
            DesignRecord best = null; double score = 0.45;
            foreach (var r in DesignsNewestFirst())
            {
                double m = NameMatch(asked, r.Name);
                if (m > score) { score = m; best = r; }
            }
            return best;
        }

        TrackedVessel LaunchedLike(string name)
        {
            TrackedVessel best = null; double score = 0.45;
            foreach (var t in State.Tracked.Values.Where(t => t.Craft != null).OrderByDescending(t => t.LaunchUT))
            {
                double m = Math.Max(NameMatch(name, t.Craft.VesselName), NameMatch(t.Craft.VesselName, name));
                if (m > score) { score = m; best = t; }
            }
            return best;
        }

        static long StampOf(DesignRecord r) { long t; return long.TryParse(r.Stamp, NumberStyles.Integer, AInv, out t) ? t : 0; }

        /// <summary>By the file's own save time, so the newest save leads even among craft first seen on the same day.</summary>
        IEnumerable<DesignRecord> DesignsNewestFirst() { return State.Designs.Values.Where(r => r.Now != null).OrderByDescending(r => StampOf(r)).ThenByDescending(r => r.Now.UT).ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase); }

        string DesignRow(DesignRecord r, double ut)
        {
            return r.Name + " | " + r.Where + " | " + (r.Before != null ? "changed, " : "") + "last save seen " + Clock.FormatDate(r.Now.UT) + " | " + r.Now.Parts + " parts, " + Tons(r.Now.Mass)
                + (LaunchedLike(r.Name) == null ? " | nothing launched under this name" : "");
        }

        /// <summary>One craft in full: what it is now, what changed from the version before, and how it compares with what flew.</summary>
        string DesignDetail(DesignRecord r, double ut)
        {
            var sb = new StringBuilder();
            var v = r.Now;
            sb.AppendLine("SAVED CRAFT \"" + r.Name + "\" (" + r.Where + " file, not on the pad; this version first seen " + Clock.FormatDate(v.UT) + ")");
            sb.AppendLine("Now: " + DesignLine(v));
            var items = v.Items.OrderByDescending(i => i.Value).ToList();
            sb.AppendLine("Parts: " + string.Join("; ", items.Take(30).Select(i => i.Value + " x " + i.Key).ToArray()) + (items.Count > 30 ? "; and " + (items.Count - 30) + " more kinds" : ""));
            if (v.Res.Count > 0) sb.AppendLine("Holds: " + string.Join(", ", v.Res.OrderByDescending(x => x.Value).Take(10).Select(x => CraftSheet.Short(x.Key) + " " + Money(x.Value)).ToArray()));
            if (r.Before != null)
            {
                string diff = DesignDiff(r.Before, v);
                sb.AppendLine("CHANGES FROM THE PREVIOUS SAVED VERSION (the one from " + Clock.FormatDate(r.Before.UT) + "):");
                sb.Append(diff != "" ? diff : "No difference in parts or numbers.\n");
            }
            else
            {
                sb.AppendLine("No earlier saved version of this file is on record, so its own change history starts now (later saves will be compared with this one).");
                var kin = State.Designs.Values.Where(o => o != r && o.Now != null).Select(o => new { o, m = Math.Max(NameMatch(r.Name, o.Name), NameMatch(o.Name, r.Name)) }).Where(x => x.m > 0.45).OrderByDescending(x => x.m).Select(x => x.o).FirstOrDefault();
                if (kin != null)
                {
                    string diff = DesignDiff(kin.Now, v);
                    sb.AppendLine("COMPARED WITH THE SAVED CRAFT \"" + kin.Name + "\" (similar name, possibly the earlier design):");
                    sb.Append(diff != "" ? diff : "No difference in parts or numbers.\n");
                }
            }
            var flown = LaunchedLike(r.Name);
            if (flown != null)
            {
                var c = flown.Craft;
                sb.AppendLine("LAST LAUNCH UNDER A MATCHING NAME: \"" + c.VesselName + "\", launched " + Clock.FormatDate(flown.LaunchUT) + ": " + c.Parts + " parts, " + Tons(c.MassTons) + ", " + c.Stages + " stages"
                    + (c.DeltaV > 1 ? ", " + Money(c.DeltaV) + " m/s" : "") + (c.Engines != "" ? ", engines: " + c.Engines : "") + (flown.History.Count > 0 ? ". Latest: " + flown.History.Last() : "") + ".");
                var nums = new List<string>();
                if (v.Parts != c.Parts) nums.Add(Signed(v.Parts - c.Parts, "0") + " parts");
                if (Math.Abs(v.Mass - c.MassTons) >= 0.05) nums.Add(Signed(v.Mass - c.MassTons, "0.0") + " t");
                if (v.Stages != c.Stages) nums.Add(Signed(v.Stages - c.Stages, "0") + " stages");
                if (v.Dv > 1 && c.DeltaV > 1 && Math.Abs(v.Dv - c.DeltaV) >= 10) nums.Add(Signed(v.Dv - c.DeltaV, "#,0") + " m/s (the saved figure is an estimate)");
                sb.AppendLine("The saved craft against that launch: " + (nums.Count > 0 ? string.Join(", ", nums.ToArray()) : "the same part count, mass and stages") + ". The launch record has no part list, so say which parts differ only from the lines above.");
            }
            else sb.AppendLine("Nothing has been launched under a matching name.");
            sb.AppendLine("Only parts, tanks, staging and these numbers are compared; changed part settings (fuel levels, action groups, tweakables) do not show. Do not invent changes that are not listed.");
            return sb.ToString();
        }

        /// <summary>The "designs" lookup: the list of saved craft, and one of them in full (the one asked for, else the newest).</summary>
        string DesignsLookup(string asked, double ut)
        {
            // New files and new saves are read now, so the answer is never a save behind.
            DesignsScan(ut, 6);
            var all = DesignsNewestFirst().ToList();
            if (all.Count == 0) return "No craft are saved in the VAB or SPH of this save" + (State.Designs.Count > 0 ? " that could be read." : ".");
            var sb = new StringBuilder();
            DesignRecord pick = asked != "" ? FindDesign(asked) : all[0];
            if (asked != "" && pick == null) sb.AppendLine("No saved craft has a name like \"" + asked + "\". Pick from the list (a loose name is fine) or ask the director which one.");
            sb.AppendLine("SAVED CRAFT, most recently saved first (" + all.Count + "):");
            foreach (var r in all.Take(12)) sb.AppendLine("- " + DesignRow(r, ut));
            if (all.Count > 12) sb.AppendLine("- and " + (all.Count - 12) + " older ones");
            if (pick != null) { sb.AppendLine(); sb.Append(DesignDetail(pick, ut)); }
            return sb.ToString();
        }

        /// <summary>One line for every assistant request: the saved craft the director most likely means by "the new one".</summary>
        string DesignsHint(double ut)
        {
            var all = DesignsNewestFirst().Take(3).ToList();
            if (all.Count == 0) return "";
            return "MOST RECENTLY SAVED CRAFT FILES (VAB/SPH, newest first; a craft the director just built or reworked is here, details and changes via the designs lookup): "
                + string.Join("; ", all.Select(r => "\"" + r.Name + "\" (" + r.Where + (r.Before != null ? ", changed" : "") + ", seen " + Clock.FormatDate(r.Now.UT) + ")").ToArray()) + ".";
        }
    }
}
