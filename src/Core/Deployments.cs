using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace KerbalNews
{
    /// <summary>One piece that came off a craft in flight, as the KSP layer saw it the moment it separated.</summary>
    public class SeparatedCraft
    {
        public string VesselId = "", Name = "";
        /// <summary>The game's vessel type name ("Relay", "Probe", "Debris", ...).</summary>
        public string VesselType = "";
        /// <summary>It can be flown: it has a probe core or a crewed pod.</summary>
        public bool Command;
        /// <summary>It carries an antenna that can relay other craft's signals.</summary>
        public bool Relay;
        /// <summary>It left through a docking port (a craft that was docked, not one built on).</summary>
        public bool Undocked;
        public List<string> Crew = new List<string>();
        public double MassTons;
        public string Body = "", Situation = "";
        public double ApKm, PeKm, IncDeg, AltKm;
        public CraftSnapshot Craft;

        /// <summary>What it is in plain words; "debris" for anything that cannot be flown.</summary>
        public string Kind { get { return Deployments.KindOf(VesselType, Command, Relay, Crew.Count); } }
        public string Where { get { return Deployments.WhereText(Situation, Body, ApKm, PeKm, IncDeg, AltKm); } }
    }

    public static class Deployments
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        public static string KindOf(string vesselType, bool command, bool relay, int crew)
        {
            string t = vesselType ?? "";
            if (!command || t == "Debris" || t == "DroppedPart") return "debris";
            if (crew > 0) return t == "Lander" ? "crewed lander" : t == "Rover" ? "crewed rover" : t == "Station" ? "crewed station module" : t == "Plane" ? "crewed aircraft" : "crewed craft";
            if (relay || t == "Relay") return "relay satellite";
            switch (t)
            {
                case "Lander": return "lander";
                case "Rover": return "rover";
                case "Plane": return "aircraft";
                case "Station": return "station module";
                case "Base": return "base module";
                case "Probe": return "probe";
                default: return "spacecraft";
            }
        }

        public static string Plural(string kind, int n)
        {
            if (n == 1) return kind;
            if (kind.EndsWith("craft") || kind == "debris") return kind;
            return kind + "s";
        }

        static string Km(double km) { return km >= 100 ? Math.Round(km).ToString("N0", Inv) : Math.Round(km, 1).ToString("0.#", Inv); }

        /// <summary>Where a craft was let go, ready to follow a verb: "into a 500 x 510 km orbit of Mun".</summary>
        public static string WhereText(string situation, string body, double apKm, double peKm, double incDeg, double altKm)
        {
            string b = string.IsNullOrEmpty(body) ? "Kerbin" : body;
            switch (situation ?? "")
            {
                case "ORBITING":
                    return "into a " + Km(Math.Min(peKm, apKm)) + " x " + Km(Math.Max(peKm, apKm)) + " km orbit of " + b + (Math.Abs(incDeg) >= 5 ? ", inclined " + Math.Round(Math.Abs(incDeg)).ToString(Inv) + " degrees" : "");
                case "ESCAPING": return "on an escape path from " + b;
                case "SUB_ORBITAL": return "on a suborbital path over " + b + (apKm > 0 ? ", peaking near " + Km(apKm) + " km" : "");
                case "FLYING": return "in flight over " + b + (altKm > 0 ? " at about " + Km(altKm) + " km" : "");
                case "LANDED": case "PRELAUNCH": return "on the surface of " + b;
                case "SPLASHED": return "on the water at " + b;
                default: return "near " + b;
            }
        }

        public static string Count(int n)
        {
            string[] w = { "no", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten", "eleven", "twelve" };
            return n >= 0 && n < w.Length ? w[n] : n.ToString(Inv);
        }

        /// <summary>"four relay satellites and one lander".</summary>
        public static string KindsText(IEnumerable<string> kinds)
        {
            var groups = kinds.GroupBy(k => k).OrderByDescending(g => g.Count()).Select(g => Count(g.Count()) + " " + Plural(g.Key, g.Count())).ToList();
            if (groups.Count == 0) return "nothing";
            if (groups.Count == 1) return groups[0];
            return string.Join(", ", groups.Take(groups.Count - 1).ToArray()) + " and " + groups[groups.Count - 1];
        }
    }

    /// <summary>
    /// Craft that come off a craft in flight. A deliberate release (satellites off a carrier, a lander undocking) becomes one
    /// "deployment" event on the mother ship, and each released craft is tracked as its own craft, linked to its parent.
    /// Spent stages make no event (that is what staging is), and pieces that come off in a break-up are noted for the
    /// assistant and the engineers, never told as a deployment. Releases a few seconds apart are one event. No AI calls here.
    /// </summary>
    public partial class NewsEngine
    {
        /// <summary>Releases from one craft this close together (seconds of game time) are told as one deployment.</summary>
        public const double DeploySettle = 12, DeployMaxWindow = 180;

        class PendingDeploy
        {
            public string ParentId = "", ParentName = "", Body = "", Situation = "";
            public double FirstUT, LastUT;
            public List<string> Kids = new List<string>();
            public List<string> Crew = new List<string>();
        }

        readonly Dictionary<string, PendingDeploy> pendingDeploys = new Dictionary<string, PendingDeploy>();
        public int PendingDeployments { get { return pendingDeploys.Count; } }

        /// <summary>
        /// A piece separated from a craft. violent: it broke off (a joint failed or parts were exploding), so it is not a deployment.
        /// parentCrew is who is aboard the mother ship. Returns what was made of it: "deployed", "debris", "broke" or "".
        /// </summary>
        public string NoteSeparation(string parentId, string parentName, double parentMassTons, SeparatedCraft c, bool violent, double ut, List<string> parentCrew = null)
        {
            if (c == null || string.IsNullOrEmpty(c.VesselId) || InSide()) return "";
            string kind = c.Kind;
            if (violent)
            {
                // PR 15's notes list the parts that blew up; this one names the pieces that are now loose craft of their own.
                var n = State.OpsNotes.LastOrDefault(x => x.Kind == "broke" && x.Vessel == parentName && Math.Abs(ut - x.UT) < 300);
                if (n == null) { n = new OpsNote { UT = ut, Kind = "broke", Vessel = parentName ?? "" }; AddOpsNote(n); }
                n.Count++;
                if (kind != "debris" && n.Count <= 8) n.Text = (n.Text == "" ? "" : n.Text + ", ") + "\"" + c.Name + "\" (" + kind + ")";
                return "broke";
            }
            if (kind == "debris") return "debris";
            if (State.Tracked.ContainsKey(c.VesselId)) return "";

            var parent = Tracked(parentId);
            var t = new TrackedVessel
            {
                VesselId = c.VesselId, LaunchUT = parent != null ? parent.LaunchUT : ut, Craft = c.Craft ?? new CraftSnapshot { VesselName = c.Name, VesselType = c.VesselType, MassTons = c.MassTons },
                ParentId = parentId ?? "", ParentName = parentName ?? "", Role = kind, ReleasedUT = ut, ReleasedWhere = c.Where,
            };
            if (t.Craft.VesselName == "") t.Craft.VesselName = c.Name;
            t.Craft.Crew = new List<string>(c.Crew);
            if (c.Undocked) t.Flags.Add("undocked");
            // A small craft that keeps the name while the bulk of the ship leaves it: the "released" piece is really the carrier.
            if (!c.Undocked && parentMassTons > 0 && c.MassTons > parentMassTons * 2) t.Flags.Add("carrier");
            if (c.Situation == "ORBITING") t.Flags.Add("orbit:" + c.Body);
            State.Tracked[c.VesselId] = t;
            // Telemetry sharing follows the mother ship's setting.
            if (!string.IsNullOrEmpty(parentId))
            {
                if (State.SilentVessels.Contains(parentId)) State.SilentVessels.Add(c.VesselId);
                else if (State.SharedVessels.Contains(parentId)) State.SharedVessels.Add(c.VesselId);
            }

            PendingDeploy p;
            if (!pendingDeploys.TryGetValue(parentId ?? "", out p))
            {
                p = new PendingDeploy { ParentId = parentId ?? "", ParentName = parentName ?? "", FirstUT = ut, Body = c.Body, Situation = c.Situation };
                pendingDeploys[p.ParentId] = p;
            }
            p.LastUT = ut;
            p.Kids.Add(c.VesselId);
            if (parentCrew != null) p.Crew = new List<string>(parentCrew);
            return "deployed";
        }

        /// <summary>Turns releases that have settled into deployment events. force: do it now (the game is being saved).</summary>
        public void FlushDeployments(double ut, bool force = false)
        {
            if (pendingDeploys.Count == 0) return;
            foreach (var p in pendingDeploys.Values.ToList())
            {
                if (!force && ut - p.LastUT < DeploySettle && ut - p.FirstUT < DeployMaxWindow && ut >= p.LastUT) continue;
                pendingDeploys.Remove(p.ParentId);
                var kids = p.Kids.Select(Tracked).Where(k => k != null && !k.Flags.Contains("destroyed")).ToList();
                if (kids.Count == 0 || string.IsNullOrEmpty(p.ParentId)) continue;
                foreach (var k in kids) k.ReleasedUT = p.FirstUT;
                var parent = Tracked(p.ParentId);
                var e = new NewsEvent { Type = EventTypes.Deployment, UT = p.FirstUT, VesselId = p.ParentId, VesselName = parent != null ? parent.Name : p.ParentName, Body = p.Body, Situation = p.Situation };
                e.Crew.AddRange(p.Crew);
                FillDeployment(e, kids);
                Ingest(e);
            }
        }

        /// <summary>The craft released in the deployment this event tells of.</summary>
        List<TrackedVessel> DeployedIn(NewsEvent e)
        {
            return State.Tracked.Values.Where(k => k.ParentId == e.VesselId && e.VesselId != "" && Math.Abs(k.ReleasedUT - e.UT) < 0.5).ToList();
        }

        /// <summary>Writes the event's facts from the released craft as they are named now (so a rename before the story is written shows).</summary>
        void FillDeployment(NewsEvent e, List<TrackedVessel> kids)
        {
            if (kids.Count == 0) return;
            bool undocked = kids.All(k => k.Flags.Contains("undocked"));
            string where = kids[0].ReleasedWhere;
            string what = Deployments.KindsText(kids.Select(k => k.Role));
            var names = kids.Select(k => k.Name).ToList();
            string named = names.Distinct().Count() == 1 && names.Count > 1 ? ", each named \"" + names[0] + "\"" : " (" + string.Join(", ", names.Take(8).Select(n => "\"" + n + "\"").ToArray()) + (names.Count > 8 ? " and " + (names.Count - 8) + " more" : "") + ")";
            string at = e.Body != "" ? " at " + e.Body : "";
            if (kids.Count == 1 && kids[0].Flags.Contains("carrier"))
            {
                e.Detail = "separated from its carrier, \"" + names[0] + "\" (" + kids[0].Role + "), " + where + ". Both now fly as separate craft.";
                e.Title = e.VesselName + " separates from its carrier" + at;
                return;
            }
            e.Detail = (undocked ? "undocked " : "released ") + what + named + (undocked ? ", which left " : " ") + where + ". "
                + (kids.Count == 1 ? "It now flies as its own craft." : "Each now flies as its own craft.");
            e.Title = undocked ? Capital(what) + " " + (kids.Count == 1 ? "undocks" : "undock") + " from " + e.VesselName + at : e.VesselName + " deploys " + what + at;
        }

        static string Capital(string s) { return string.IsNullOrEmpty(s) ? s : char.ToUpperInvariant(s[0]) + s.Substring(1); }

        /// <summary>
        /// A craft that is in the save but was never registered (released before this was built, or launched before the mod).
        /// It joins the tracked list with no news event. If its name is a tracked craft's name plus the game's suffix
        /// ("X" and "X Relay"), that craft is taken as its parent. Returns true if it was added.
        /// </summary>
        public bool AdoptCraft(string vesselId, CraftSnapshot craft, double launchUT, string role)
        {
            if (string.IsNullOrEmpty(vesselId) || craft == null || State.Tracked.ContainsKey(vesselId) || InSide()) return false;
            var t = new TrackedVessel { VesselId = vesselId, LaunchUT = launchUT, Craft = craft, Role = role ?? "" };
            t.Flags.Add("adopted");
            var parent = State.Tracked.Values.Where(p => p.Craft != null && p.Craft.VesselName.Length >= 3 && craft.VesselName.StartsWith(p.Craft.VesselName + " ", StringComparison.Ordinal) && p.ParentId == "")
                .OrderByDescending(p => p.Craft.VesselName.Length).ThenByDescending(p => p.LaunchUT).FirstOrDefault();
            if (parent != null)
            {
                t.ParentId = parent.VesselId; t.ParentName = parent.Name;
                if (launchUT <= 0 || launchUT < parent.LaunchUT) t.LaunchUT = parent.LaunchUT;
                if (State.SilentVessels.Contains(parent.VesselId)) State.SilentVessels.Add(vesselId);
                else if (State.SharedVessels.Contains(parent.VesselId)) State.SharedVessels.Add(vesselId);
            }
            State.Tracked[vesselId] = t;
            return true;
        }

        /// <summary>The name of the craft this one came off, as it is called now.</summary>
        public string ParentNameOf(TrackedVessel t)
        {
            if (t == null) return "";
            var p = Tracked(t.ParentId);
            return p != null ? p.Name : t.ParentName;
        }

        /// <summary>"relay satellite released from "Delta 10"", or "" for a craft with no parent.</summary>
        public string OriginText(TrackedVessel t)
        {
            string parent = ParentNameOf(t);
            if (parent == "") return "";
            return (t.Role != "" ? t.Role + " " : "") + (t.Flags.Contains("undocked") ? "undocked from \"" : t.Flags.Contains("carrier") ? "carrier left behind by \"" : "released from \"") + parent + "\"";
        }

        /// <summary>Mother ships and what they released, newest first, for the assistant and the engineers. Empty if nothing was released.</summary>
        public string ReleasedCraftText(int maxParents = 4)
        {
            var groups = State.Tracked.Values.Where(t => t.ParentId != "" || t.ParentName != "").GroupBy(t => t.ParentId != "" ? t.ParentId : t.ParentName)
                .OrderByDescending(g => g.Max(t => Math.Max(t.ReleasedUT, t.LaunchUT))).Take(maxParents).ToList();
            if (groups.Count == 0) return "";
            var sb = new StringBuilder();
            foreach (var g in groups)
            {
                var kids = g.ToList();
                string where = kids.Select(k => k.ReleasedWhere).FirstOrDefault(w => w != "") ?? "";
                var lost = kids.Where(k => k.Flags.Contains("destroyed")).ToList();
                var names = kids.Select(k => k.Name).ToList();
                sb.AppendLine("- \"" + ParentNameOf(kids[0]) + "\" released " + Deployments.KindsText(kids.Select(k => k.Role != "" ? k.Role : "spacecraft")) + (where != "" ? " " + where : "")
                    + (kids[0].ReleasedUT >= 0 ? " on " + Clock.FormatDate(kids[0].ReleasedUT) : "") + ": "
                    + (names.Distinct().Count() == 1 && names.Count > 1 ? "all named \"" + names[0] + "\"" : string.Join(", ", names.Take(10).Select(n => "\"" + n + "\"").ToArray()) + (names.Count > 10 ? " and " + (names.Count - 10) + " more" : ""))
                    + ". Each is a separate craft with its own controls" + (lost.Count > 0 ? "; " + lost.Count + " of them since lost" : "") + ".");
            }
            return sb.ToString().TrimEnd();
        }

        // ------------------------------------------------------------------ renames

        /// <summary>
        /// The director renamed a craft (or changed its type) after launch. Everything written from now on uses the new name:
        /// stories not yet published, the telemetry list, the assistant, the engineers. Published articles keep what they printed.
        /// Kerbopedia moves the craft's page to the new name. Returns true if the name changed.
        /// </summary>
        public bool RenameCraft(string vesselId, string newName, string newType, string newRole, double ut)
        {
            var t = Tracked(vesselId);
            if (t == null || InSide()) return false;
            if (t.Craft == null) t.Craft = new CraftSnapshot();
            if (!string.IsNullOrEmpty(newType)) t.Craft.VesselType = newType;
            if (!string.IsNullOrEmpty(newRole) && (t.Role != "" || t.ParentId != "")) t.Role = newRole;
            newName = (newName ?? "").Trim();
            string old = t.Craft.VesselName;
            bool changed = newName != "" && newName != old;
            if (changed)
            {
                bool unique = !State.Tracked.Values.Any(x => x != t && x.Craft != null && x.Craft.VesselName == old);
                t.Craft.FormerName = old;
                t.Craft.VesselName = newName;
                foreach (var k in State.Tracked.Values.Where(k => k.ParentId == vesselId)) k.ParentName = newName;
                foreach (var s in State.Stories.Where(s => s.Status != StoryStatus.Published))
                {
                    if (s.VesselId == vesselId && s.Craft != null && s.Craft != t.Craft) { s.Craft.FormerName = old; s.Craft.VesselName = newName; }
                    foreach (var e in s.Events.Where(e => e.VesselId == vesselId)) e.VesselName = newName;
                }
                foreach (var i in State.Incidents.Where(i => i.VesselId == vesselId)) i.VesselName = newName;
                if (unique) foreach (var n in State.OpsNotes.Where(n => n.Vessel == old)) n.Vessel = newName;
                if (Stream != null && Stream.VesselId == vesselId) Stream.VesselName = newName;
                if (old != "")
                {
                    t.History.Add(Clock.FormatDate(ut) + ": renamed from \"" + old + "\" to \"" + newName + "\"");
                    WikiRename(t, old, newName, unique, ut);
                }
            }
            // Deployment facts name the released craft and what they are: write them again for stories still to come.
            foreach (var s in State.Stories.Where(s => s.Status != StoryStatus.Published))
                foreach (var e in s.Events.Where(e => e.Type == EventTypes.Deployment && (e.VesselId == vesselId || e.VesselId == t.ParentId)))
                    FillDeployment(e, DeployedIn(e));
            return changed;
        }

        /// <summary>Replaces a name in text, leaving the longer names in keep (which contain it) untouched.</summary>
        public static string SwapName(string text, string old, string newName, List<string> keep)
        {
            if (string.IsNullOrEmpty(text) || text.IndexOf(old, StringComparison.Ordinal) < 0) return text;
            for (int i = 0; i < keep.Count; i++) text = text.Replace(keep[i], "\u0001" + i + "\u0002");
            text = text.Replace(old, newName);
            for (int i = keep.Count - 1; i >= 0; i--) text = text.Replace("\u0001" + i + "\u0002", keep[i]);
            return text;
        }

        /// <summary>Moves a craft's Kerbopedia page to its new name. If other craft share the old page, only this craft's flight moves.</summary>
        void WikiRename(TrackedVessel t, string old, string newName, bool unique, double ut)
        {
            WikiPage p;
            string oldSlug = WikiSlug(old), newSlug = WikiSlug(newName);
            if (oldSlug == "" || newSlug == "" || oldSlug == newSlug || !State.Wiki.TryGetValue(oldSlug, out p) || p.Kind != "craft") return;
            string line = Clock.FormatDate(ut) + ": the agency renamed \"" + old + "\" to \"" + newName + "\"";
            bool shared = p.Flights.Any(f => f.VesselId != t.VesselId && f.VesselId != "");
            WikiPage existing;
            State.Wiki.TryGetValue(newSlug, out existing);
            if (shared || existing != null)
            {
                // Other craft still go by the old name (or the new name already has a page): move this craft's flight only.
                var np = existing ?? WikiEnsure("craft", newName, ut);
                if (np == null) return;
                foreach (var f in p.Flights.Where(f => f.VesselId == t.VesselId).ToList())
                {
                    p.Flights.Remove(f);
                    f.VesselName = newName;
                    if (!np.Flights.Any(x => x.VesselId == f.VesselId)) np.Flights.Add(f);
                }
                if (np.Craft == null) np.Craft = t.Craft;
                if (!np.Former.Contains(old) && !shared) np.Former.Add(old);
                AddFact(np, line);
                np.Revise(ut, "Kerbopedia", "Craft renamed from " + old);
                if (!shared) State.Wiki.Remove(oldSlug);
                return;
            }
            State.Wiki.Remove(oldSlug);
            p.Slug = newSlug;
            p.Title = newName;
            if (!p.Former.Contains(old)) p.Former.Add(old);
            p.Former.Remove(newName);
            foreach (var f in p.Flights) f.VesselName = newName;
            if (p.Craft != null && p.Craft != t.Craft) p.Craft.VesselName = newName;
            // Prose and facts follow, unless another craft's name contains the old one (then a blind swap could rename the wrong craft).
            // Prose and facts follow, on crew, place and agency pages too. Longer names that contain the old one
            // ("Delta 10 Relay" when "Delta 10" is renamed) belong to other craft and are left alone.
            if (unique && old.Length >= 3)
            {
                var keep = State.Tracked.Values.Where(x => x != t && x.Craft != null).Select(x => x.Craft.VesselName)
                    .Concat(State.Wiki.Values.Where(x => x != p).Select(x => x.Title)).Where(n => n != old && n.Contains(old)).Distinct().OrderByDescending(n => n.Length).ToList();
                foreach (var q in State.Wiki.Values.Concat(new[] { p }).Distinct().ToList())
                {
                    q.Lead = SwapName(q.Lead, old, newName, keep);
                    foreach (var sec in q.Sections) { sec.Heading = SwapName(sec.Heading, old, newName, keep); sec.Text = SwapName(sec.Text, old, newName, keep); }
                    for (int i = 0; i < q.Facts.Count; i++) q.Facts[i] = SwapName(q.Facts[i], old, newName, keep);
                }
            }
            AddFact(p, line);
            p.Revise(ut, "Kerbopedia", "Page moved from \"" + old + "\" to \"" + newName + "\"");
            State.Wiki[newSlug] = p;
        }
    }
}
