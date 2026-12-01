using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using UnityEngine;

namespace KerbalNews.KSP
{
    /// <summary>
    /// The settings that do not sit on a plain slider, switch or list in the right-click window: what a mod keeps behind
    /// its own chooser window (Kerbalism's Configure, B9 part switch) and what is in the tanks. Each is offered to the
    /// workshop as an ordinary setting whose module name starts with "@", read here and written here, so a work order
    /// changes it with the same "set" step as anything else. Everything is reached by name: a missing mod is simply
    /// not found.
    /// </summary>
    static class Switchers
    {
        public const string Kerbalism = "@kerbalism", B9 = "@b9", Resource = "@resource";

        static object Get(object o, string name) { return CraftReader.Get(o, name); }
        static string Str(object o, string name) { return CraftReader.Str(o, name); }
        static bool Bool(object o, string name) { return CraftReader.Bool(o, name); }
        static string Shown(string s) { return CraftReader.Clean(Names.Of(s ?? "")); }

        static IEnumerable<PartModule> Mods(Part p, string typeName)
        {
            if (p == null || p.Modules == null) yield break;
            foreach (PartModule m in p.Modules) if (m != null && m.GetType().Name == typeName) yield return m;
        }

        static void Add(CraftPart c, CraftSetting set)
        {
            if (c.Settings.Count >= CraftReader.MaxSettings) return;
            if (c.Settings.Any(x => x.Label == set.Label)) set.Label += " (" + set.Name + ")";
            if (c.Settings.Any(x => x.Label == set.Label)) return;
            c.Settings.Add(set);
        }

        public static void Read(Part p, CraftPart c, bool flying)
        {
            try { ReadKerbalism(p, c, flying); } catch (Exception e) { WorkLog.Write("workshop", "reading Kerbalism's setups on " + c.Title + " threw " + e.Message); }
            try { ReadB9(p, c, flying); } catch (Exception e) { WorkLog.Write("workshop", "reading the part switch on " + c.Title + " threw " + e.Message); }
            try { ReadResources(p, c, flying); } catch (Exception e) { WorkLog.Write("workshop", "reading the tanks of " + c.Title + " threw " + e.Message); }
        }

        /// <summary>null when this part has no such setting; "" when it was written; otherwise why it could not be.</summary>
        public static string Write(Part p, string module, string name, string value, bool editor, out string was, out string now, out Action undo)
        {
            was = now = ""; undo = null;
            switch (module)
            {
                case Kerbalism: return WriteKerbalism(p, name, value, editor, out was, out now, out undo);
                case B9: return WriteB9(p, name, value, editor, out was, out now, out undo);
                case Resource: return WriteResource(p, name, value, editor, out was, out now, out undo);
                default: return null;
            }
        }

        // ------------------------------------------------------------ Kerbalism: the Configure window

        static bool IsKerbalism(PartModule m) { return m.GetType().Namespace == "KERBALISM"; }

        /// <summary>The setups the player may pick (unlocked in the tech tree), as name and shown title.</summary>
        static List<KeyValuePair<string, string>> Setups(PartModule m)
        {
            var list = new List<KeyValuePair<string, string>>();
            var all = CraftReader.Call(m, "GetUnlockedSetups") as IEnumerable;
            if (all == null) return list;
            foreach (var s in all)
            {
                string name = Str(s, "name"), title = Shown(Str(s, "title"));
                if (name == "") continue;
                list.Add(new KeyValuePair<string, string>(name, title != "" ? title : name));
            }
            return list;
        }

        /// <summary>In flight Kerbalism only lets a part be reconfigured when its config says so (and the crew can do it): it shows its button then.</summary>
        static bool KerbalismOpen(PartModule m, bool flying)
        {
            if (!flying) return true;
            var events = Get(m, "Events") as IEnumerable;
            if (events == null) return false;
            foreach (var e in events) if (e != null && Str(e, "name") == "ToggleWindow") return Bool(e, "active") && Bool(e, "guiActive");
            return false;
        }

        static string TitleOf(List<KeyValuePair<string, string>> setups, string name)
        {
            foreach (var kv in setups) if (kv.Key == name) return kv.Value;
            return name;
        }

        static void ReadKerbalism(Part p, CraftPart c, bool flying)
        {
            int k = -1;
            foreach (var m in Mods(p, "Configure"))
            {
                k++;
                if (!IsKerbalism(m) || !KerbalismOpen(m, flying)) continue;
                var selected = Get(m, "selected") as IList;
                var setups = Setups(m);
                if (selected == null || setups.Count < 2) continue;
                int slots = 1;
                try { slots = Convert.ToInt32(Get(m, "slots")); } catch { }
                string title = Shown(Str(m, "title"));
                if (title == "") title = "Part";
                for (int slot = 0; slot < slots && slot < selected.Count; slot++)
                {
                    var set = new CraftSetting { Module = Kerbalism, Name = k + ":" + slot, Kind = "option", Label = title + " setup" + (slots > 1 ? " slot " + (slot + 1) : "") };
                    set.Options.AddRange(setups.Select(x => x.Value).Distinct());
                    set.Value = TitleOf(setups, selected[slot] as string ?? "");
                    Add(c, set);
                }
            }
        }

        static string WriteKerbalism(Part p, string name, string value, bool editor, out string was, out string now, out Action undo)
        {
            was = now = ""; undo = null;
            var at = name.Split(':');
            int k, slot;
            if (at.Length != 2 || !int.TryParse(at[0], out k) || !int.TryParse(at[1], out slot)) return null;
            var m = Mods(p, "Configure").Skip(k).FirstOrDefault();
            if (m == null || !IsKerbalism(m)) return null;
            if (!KerbalismOpen(m, !editor)) return "Kerbalism does not allow this part to be reconfigured in flight";
            var selected = Get(m, "selected") as IList;
            var setups = Setups(m);
            if (selected == null || slot < 0 || slot >= selected.Count) return "the part has no setup slot " + (slot + 1);
            string old = selected[slot] as string ?? "";
            was = TitleOf(setups, old);
            string pick = null;
            foreach (var kv in setups) if (kv.Value == value) { pick = kv.Key; break; }
            if (pick == null) return "\"" + value + "\" is not a setup this part offers now";
            for (int i = 0; i < selected.Count; i++)
                if (i != slot && (selected[i] as string) == pick && pick != "None") return "\"" + value + "\" is already in slot " + (i + 1) + " of this part";
            var type = m.GetType();
            selected[slot] = pick;
            WorkShop.Invoke(m, type, "DoConfigure");
            now = TitleOf(setups, selected[slot] as string ?? "");
            undo = () => { var sel = Get(m, "selected") as IList; if (sel != null && slot < sel.Count) { sel[slot] = old; WorkShop.Invoke(m, type, "DoConfigure"); } };
            return "";
        }

        // ------------------------------------------------------------ B9 part switch: the subtype chooser

        static string SubTitle(object sub)
        {
            string t = Shown(Str(sub, "title"));
            return t != "" ? t : Str(sub, "Name");
        }

        static List<object> Subtypes(PartModule m, bool flying)
        {
            var list = new List<object>();
            var all = Get(m, "subtypes") as IEnumerable;
            if (all == null) return list;
            foreach (var s in all)
            {
                if (s == null) continue;
                object unlocked = CraftReader.Call(s, "IsUnlocked");
                if (unlocked is bool && !(bool)unlocked) continue;
                if (flying && !Bool(s, "allowSwitchInFlight")) continue;
                list.Add(s);
            }
            return list;
        }

        static bool B9Open(PartModule m, bool flying)
        {
            if (!flying) return true;
            if (!Bool(m, "switchInFlight")) return false;
            object cur = Get(m, "CurrentSubtype");
            return cur == null || Bool(cur, "allowSwitchFromInFlight");
        }

        static void ReadB9(Part p, CraftPart c, bool flying)
        {
            int k = -1;
            foreach (var m in Mods(p, "ModuleB9PartSwitch"))
            {
                k++;
                if (!B9Open(m, flying)) continue;
                var subs = Subtypes(m, flying);
                if (subs.Count < 2) continue;
                string label = Shown(Str(m, "switcherDescription"));
                if (label == "") label = "Subtype";
                var set = new CraftSetting { Module = B9, Name = k.ToString(), Kind = "option", Label = label };
                set.Options.AddRange(subs.Select(SubTitle).Distinct().Take(40));
                object cur = Get(m, "CurrentSubtype");
                set.Value = cur != null ? SubTitle(cur) : "";
                Add(c, set);
            }
        }

        static string WriteB9(Part p, string name, string value, bool editor, out string was, out string now, out Action undo)
        {
            was = now = ""; undo = null;
            int k;
            if (!int.TryParse(name, out k)) return null;
            var m = Mods(p, "ModuleB9PartSwitch").Skip(k).FirstOrDefault();
            if (m == null) return null;
            if (!B9Open(m, !editor)) return "this part cannot be switched in flight";
            object cur = Get(m, "CurrentSubtype");
            string oldName = cur != null ? Str(cur, "Name") : "";
            was = cur != null ? SubTitle(cur) : "";
            object pick = Subtypes(m, !editor).FirstOrDefault(s => SubTitle(s) == value);
            if (pick == null) return "\"" + value + "\" is not a choice this part offers now";
            var type = m.GetType();
            WorkShop.Invoke(m, type, "SwitchSubtype", Str(pick, "Name"));
            cur = Get(m, "CurrentSubtype");
            now = cur != null ? SubTitle(cur) : "";
            if (oldName != "") undo = () => WorkShop.Invoke(m, type, "SwitchSubtype", oldName);
            return "";
        }

        // ------------------------------------------------------------ tanks: how full, and whether they flow

        static string ResTitle(object res)
        {
            string t = Shown(Str(Get(res, "info"), "displayName"));
            return t != "" ? t : Str(res, "resourceName");
        }

        static void ReadResources(Part p, CraftPart c, bool flying)
        {
            if (p.Resources == null) return;
            foreach (var res in p.Resources)
            {
                if (res == null || !Bool(res, "isVisible")) continue;
                string id = Str(res, "resourceName"), title = ResTitle(res);
                if (id == "") continue;
                double max = CraftReader.Num(res, "maxAmount");
                if (!flying && Bool(res, "isTweakable") && max > 0)
                    Add(c, new CraftSetting { Module = Resource, Name = id + ".amount", Kind = "range", Label = title + " amount", Min = 0, Max = max, Value = CraftSetting.EngNum(CraftReader.Num(res, "amount")) });
                if (!Bool(res, "hideFlow"))
                {
                    var flow = new CraftSetting { Module = Resource, Name = id + ".flow", Kind = "toggle", Label = title + " flow", Value = Bool(res, "flowState") ? "on" : "off" };
                    flow.Options.Add("Locked"); flow.Options.Add("Flowing");
                    Add(c, flow);
                }
            }
        }

        static string WriteResource(Part p, string name, string value, bool editor, out string was, out string now, out Action undo)
        {
            was = now = ""; undo = null;
            int dot = name.LastIndexOf('.');
            if (dot < 1 || p.Resources == null) return null;
            string id = name.Substring(0, dot), what = name.Substring(dot + 1);
            object res = null;
            foreach (var r in p.Resources) if (r != null && Str(r, "resourceName") == id) { res = r; break; }
            if (res == null) return null;
            if (what == "flow")
            {
                bool old = Bool(res, "flowState"), want = value == "on";
                was = old ? "on" : "off";
                WorkShop.Set(res, "flowState", want);
                now = Bool(res, "flowState") ? "on" : "off";
                undo = () => WorkShop.Set(res, "flowState", old);
                return "";
            }
            if (what == "amount")
            {
                if (!editor) return "what is in a tank can only be set in the builder";
                double old = CraftReader.Num(res, "amount"), max = CraftReader.Num(res, "maxAmount");
                double want;
                if (!double.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out want)) return "\"" + value + "\" is not a number";
                want = Math.Max(0, Math.Min(max, want));
                was = CraftSetting.EngNum(old);
                WorkShop.Set(res, "amount", want);
                now = CraftSetting.EngNum(CraftReader.Num(res, "amount"));
                undo = () => WorkShop.Set(res, "amount", old);
                return "";
            }
            return null;
        }

        // ------------------------------------------------------------ the audit: every part in the install

        /// <summary>A control that only shows something.</summary>
        static readonly string[] DisplayOnly = { "UI_Label", "UI_ProgressBar", "UI_Group" };

        public class AuditResult
        {
            public int Parts, Controls, Reached, Buttons, Kerbalism, B9, Tanks;
            public string Text = "";
            /// <summary>The control types the workshop cannot drive, with how many part settings use each.</summary>
            public Dictionary<string, int> Missing = new Dictionary<string, int>();
        }

        static string ModOf(Type t)
        {
            string a = t.Assembly.GetName().Name;
            return a == "Assembly-CSharp" ? "stock" : a;
        }

        /// <summary>
        /// Walks every part the game has loaded and sorts each right-click control into "the workshop can change it" or
        /// not, by the kind of control it is. Read from the parts list, so nothing has to be built.
        /// </summary>
        public static AuditResult Audit()
        {
            var r = new AuditResult();
            var loaded = PartLoader.LoadedPartsList;
            if (loaded == null) return r;
            var reached = new Dictionary<string, int>();
            var missing = new Dictionary<string, int>();
            var missingExample = new Dictionary<string, string>();
            var buttons = new Dictionary<string, int>();
            foreach (var ap in loaded)
            {
                var prefab = Get(ap, "partPrefab") as Part;
                if (prefab == null) continue;
                r.Parts++;
                var hosts = new List<object> { prefab };
                if (prefab.Modules != null) foreach (PartModule m in prefab.Modules) if (m != null) hosts.Add(m);
                foreach (var host in hosts)
                {
                    string mod = ModOf(host.GetType()), module = host is Part ? "Part" : host.GetType().Name;
                    try
                    {
                        var fields = Get(host, "Fields") as IEnumerable;
                        if (fields != null)
                            foreach (var f in fields)
                            {
                                if (f == null) continue;
                                object ui = Get(f, "uiControlEditor"), ui2 = Get(f, "uiControlFlight");
                                string type = ui != null ? ui.GetType().Name : "", type2 = ui2 != null ? ui2.GetType().Name : "";
                                if (type == "" || DisplayOnly.Contains(type)) { ui = ui2; type = type2; }
                                if (ui == null || DisplayOnly.Contains(type)) continue;
                                r.Controls++;
                                string kind = CraftReader.UiKind(ui);
                                bool ok = kind != "" || type == "UI_SubtypeSelector";
                                int n;
                                if (ok) { r.Reached++; string key = mod + ": " + type; reached.TryGetValue(key, out n); reached[key] = n + 1; }
                                else
                                {
                                    string key = type + " on " + mod + " " + module + "." + Str(f, "name") + " (\"" + Shown(Str(f, "guiName")) + "\")";
                                    missing.TryGetValue(key, out n); missing[key] = n + 1;
                                    if (!missingExample.ContainsKey(key)) missingExample[key] = ap.name;
                                    r.Missing.TryGetValue(type, out n); r.Missing[type] = n + 1;
                                }
                            }
                        var events = Get(host, "Events") as IEnumerable;
                        if (events != null)
                            foreach (var e in events)
                            {
                                if (e == null || !(Bool(e, "guiActive") || Bool(e, "guiActiveEditor")) || Shown(Str(e, "guiName")) == "") continue;
                                r.Buttons++;
                                int n; buttons.TryGetValue(mod, out n); buttons[mod] = n + 1;
                            }
                        if (module == "Configure") r.Kerbalism++;
                        if (module == "ModuleB9PartSwitch") r.B9++;
                    }
                    catch (Exception e) { int n; string key = "could not be read: " + mod + " " + module + " (" + e.GetType().Name + ")"; missing.TryGetValue(key, out n); missing[key] = n + 1; if (!missingExample.ContainsKey(key)) missingExample[key] = ap.name; }
                }
                try { if (prefab.Resources != null) foreach (var res in prefab.Resources) if (res != null) r.Tanks++; } catch { }
            }
            var sb = new StringBuilder();
            sb.AppendLine("Settings audit: " + r.Parts + " parts in this install.");
            sb.AppendLine("Right-click controls (sliders, switches, lists): " + r.Controls + ", of which the workshop can change " + r.Reached + ".");
            sb.AppendLine("Right-click buttons the workshop can press: " + r.Buttons + ".");
            sb.AppendLine("Kerbalism Configure modules: " + r.Kerbalism + ". B9 part switches: " + r.B9 + ". Tanks (resources on parts): " + r.Tanks + ".");
            sb.AppendLine();
            sb.AppendLine("CANNOT BE CHANGED (" + (r.Controls - r.Reached) + " controls):");
            foreach (var kv in missing.OrderByDescending(x => x.Value)) sb.AppendLine("  " + kv.Value + " x " + kv.Key + ", e.g. part " + missingExample[kv.Key]);
            if (missing.Count == 0) sb.AppendLine("  none");
            sb.AppendLine();
            sb.AppendLine("CAN BE CHANGED, by mod and kind of control:");
            foreach (var kv in reached.OrderBy(x => x.Key)) sb.AppendLine("  " + kv.Value + " x " + kv.Key);
            sb.AppendLine();
            sb.AppendLine("BUTTONS, by mod:");
            foreach (var kv in buttons.OrderByDescending(x => x.Value)) sb.AppendLine("  " + kv.Value + " x " + kv.Key);
            r.Text = sb.ToString();
            return r;
        }
    }
}
