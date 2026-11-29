using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace KerbalNews
{
    /// <summary>Something flight operations saw that is not a news event: an untracked craft lost, or parts breaking off a craft in flight.</summary>
    public class OpsNote
    {
        public double UT;
        /// <summary>"lost" (a craft was destroyed) or "parts" (parts of a craft were destroyed in flight).</summary>
        public string Kind = "";
        public string Vessel = "";
        public string Text = "";
        public int Count;

        public void Save(DataNode n)
        {
            n.Add("ut", UT); n.Add("kind", Kind); n.AddText("vessel", Vessel); n.AddText("text", Text); n.Add("count", Count);
        }

        public static OpsNote Load(DataNode n)
        {
            return new OpsNote { UT = n.GetDouble("ut"), Kind = n.Get("kind", ""), Vessel = n.GetText("vessel"), Text = n.GetText("text"), Count = n.GetInt("count") };
        }
    }

    /// <summary>
    /// What the assistant is told about the program before every request, with no AI call: the press only learns of a flight
    /// when its story comes out (often a day later), but the director's own aide knows the moment a craft is lost.
    /// Recent events are listed one per line; older ones are squeezed into a count, so the block stays short.
    /// </summary>
    public partial class NewsEngine
    {
        public const int MaxOpsNotes = 24;
        const int BriefRecentLines = 10, BriefLossLines = 5;

        /// <summary>The craft being flown right now, in one line; empty outside flight. Set by the KSP layer.</summary>
        public Func<string> FlightNow = () => "";

        /// <summary>A craft the press was not following (a payload that separated, a probe) was destroyed.</summary>
        public void NoteCraftLost(string vessel, string where, double ut)
        {
            if (string.IsNullOrEmpty(vessel) || InSide()) return;
            if (State.OpsNotes.Any(n => n.Kind == "lost" && n.Vessel == vessel && Math.Abs(n.UT - ut) < 60)) return;
            AddOpsNote(new OpsNote { UT = ut, Kind = "lost", Vessel = vessel, Text = (where ?? "").Trim(), Count = 1 });
        }

        /// <summary>A part of a craft was destroyed in flight. Losses on the same craft within five minutes are one note.</summary>
        public void NotePartLost(string vessel, string part, double ut)
        {
            if (string.IsNullOrEmpty(vessel) || InSide()) return;
            var n = State.OpsNotes.LastOrDefault(x => x.Kind == "parts" && x.Vessel == vessel && Math.Abs(ut - x.UT) < 300);
            if (n == null) { n = new OpsNote { UT = ut, Kind = "parts", Vessel = vessel }; AddOpsNote(n); }
            n.Count++;
            if (!string.IsNullOrEmpty(part) && n.Count <= 6) n.Text = n.Text == "" ? part : n.Text + ", " + part;
        }

        void AddOpsNote(OpsNote n)
        {
            State.OpsNotes.Add(n);
            if (State.OpsNotes.Count > MaxOpsNotes) State.OpsNotes.RemoveRange(0, State.OpsNotes.Count - MaxOpsNotes);
        }

        static bool IsLoss(NewsEvent e) { return e.Type == EventTypes.Failure || e.Type == EventTypes.CrewKilled; }

        string Ago(double ut, double now)
        {
            double d = Math.Max(0, now - ut);
            if (d < 90) return "moments ago";
            if (d < 3600) return Math.Round(d / 60) + " minutes ago";
            if (d < Day) { double h = Math.Round(d / 3600); return h + (h == 1 ? " hour ago" : " hours ago"); }
            double days = Math.Round(d / Day);
            return days + (days == 1 ? " day ago" : " days ago");
        }

        /// <summary>Whether the public has read about this event yet, and if not, when the story is due.</summary>
        string PressKnows(Story s, double ut)
        {
            if (s.Status == StoryStatus.Published && s.PublishUT <= ut) return "the press has reported it";
            double wait = s.PublishUT - ut;
            return "NOT in the press yet; " + (wait <= 0 ? "stories are being written now" : wait < 3600 ? "stories are due within the hour" : wait < Day ? "stories are due in about " + Math.Round(wait / 3600) + " hours" : "stories are due in about " + Math.Round(wait / Day) + " days");
        }

        /// <summary>The state of the program for the assistant: losses first, then recent events, then what is flying. Plain text, a few hundred tokens.</summary>
        public string ProgramBrief(double ut)
        {
            var sb = new StringBuilder();
            double month = 30 * Day, recent = 3 * Day;
            var all = new List<KeyValuePair<NewsEvent, Story>>();
            foreach (var s in State.Stories)
                foreach (var e in s.Events)
                    if (e.UT <= ut + 1 && ut - e.UT < month && e.Type != EventTypes.PressRelease && e.Type != EventTypes.Livestream)
                        all.Add(new KeyValuePair<NewsEvent, Story>(e, s));
            all = all.OrderByDescending(x => x.Key.UT).ToList();

            // 1. Losses, whether or not anyone has written about them.
            var lossLines = new List<string>();
            foreach (var x in all.Where(x => IsLoss(x.Key)).Take(BriefLossLines))
            {
                var inc = State.Incidents.LastOrDefault(i => i.VesselId == x.Key.VesselId && x.Key.VesselId != "" && Math.Abs(i.UT - x.Key.UT) < 120);
                lossLines.Add("- " + Clock.FormatDate(x.Key.UT) + " (" + Ago(x.Key.UT, ut) + "): " + PromptBuilder.Describe(x.Key) + " [" + PressKnows(x.Value, ut)
                    + (inc != null ? inc.Status == "done" ? "; engineering has investigated" : "; engineering has not investigated yet" : "") + "]");
            }
            foreach (var n in State.OpsNotes.Where(n => n.UT <= ut + 1 && ut - n.UT < month).OrderByDescending(n => n.UT).Take(BriefLossLines))
            {
                // A break-up that ended in a recorded loss of the same craft is already listed above.
                if (n.Kind == "lost")
                    lossLines.Add("- " + Clock.FormatDate(n.UT) + " (" + Ago(n.UT, ut) + "): \"" + n.Vessel + "\" was destroyed" + (n.Text != "" ? " " + n.Text : "") + ". [seen by flight operations; not a press story of its own]");
                else if (n.Kind == "broke")
                {
                    if (ut - n.UT < recent)
                        lossLines.Add("- " + Clock.FormatDate(n.UT) + " (" + Ago(n.UT, ut) + "): \"" + n.Vessel + "\" came apart: " + n.Count + (n.Count == 1 ? " piece" : " pieces") + " broke away"
                            + (n.Text != "" ? ", including " + n.Text : "") + ". [flight recorder; a break-up, not a planned release]");
                }
                else if (ut - n.UT < recent)
                    lossLines.Add("- " + Clock.FormatDate(n.UT) + " (" + Ago(n.UT, ut) + "): \"" + n.Vessel + "\" had " + n.Count + (n.Count == 1 ? " part" : " parts") + " destroyed in flight"
                        + (n.Text != "" ? " (" + n.Text + (n.Count > 6 ? ", and more" : "") + ")" : "") + ". [flight recorder; the craft may be damaged or lost]");
            }
            var dead = State.Crew.Values.Where(c => c.Dead && c.DiedUT >= 0 && ut - c.DiedUT < month && ut >= c.DiedUT).OrderByDescending(c => c.DiedUT).ToList();
            if (lossLines.Count > 0 || dead.Count > 0)
            {
                sb.AppendLine("LOSSES AND FAILURES IN THE LAST 30 DAYS (newest first):");
                foreach (var l in lossLines.Take(BriefLossLines + 3)) sb.AppendLine(l);
                if (dead.Count > 0) sb.AppendLine("- Crew who died: " + string.Join(", ", dead.Take(8).Select(c => c.Name + " (" + Ago(c.DiedUT, ut) + (c.DiedOn != "" ? ", " + c.DiedOn : "") + ")").ToArray()) + ".");
            }
            else sb.AppendLine("LOSSES AND FAILURES IN THE LAST 30 DAYS: none.");

            // 2. Everything else that happened lately, newest first; older events become a count.
            // A "splashdown" or "landing" in the same seconds as the craft's destruction was the impact, not a safe arrival.
            var others = all.Where(x => !IsLoss(x.Key) && !((x.Key.Type == EventTypes.Splashdown || x.Key.Type == EventTypes.Landing)
                && all.Any(l => l.Key.Type == EventTypes.Failure && l.Key.VesselId == x.Key.VesselId && x.Key.VesselId != "" && Math.Abs(l.Key.UT - x.Key.UT) < 10))).ToList();
            var shown = others.Where(x => ut - x.Key.UT < recent).Take(BriefRecentLines).ToList();
            if (shown.Count > 0)
            {
                sb.AppendLine("OTHER RECENT EVENTS (newest first):");
                foreach (var x in shown)
                    sb.AppendLine("- " + Clock.FormatDate(x.Key.UT) + " (" + Ago(x.Key.UT, ut) + "): " + ResponseParser.Clip(PromptBuilder.Describe(x.Key), 220) + " [" + PressKnows(x.Value, ut) + "]");
            }
            var rest = others.Skip(shown.Count).ToList();
            if (rest.Count > 0)
                sb.AppendLine("EARLIER THIS MONTH: " + string.Join(", ", rest.GroupBy(x => x.Key.Type).OrderByDescending(g => g.Count()).Select(g => g.Count() + " " + g.Key).ToArray()) + " (use the news lookup for details).");

            // 3. The craft the press follows, and what became of each.
            // Craft released from a mother ship are listed under it, so a batch of satellites does not crowd out the rest.
            var craft = State.Tracked.Values.Where(t => t.Craft != null && ParentNameOf(t) == "").OrderByDescending(t => t.LaunchUT).Take(8).ToList();
            if (craft.Count > 0)
                sb.AppendLine("CRAFT (newest launch first): " + string.Join("; ", craft.Select(t => t.Craft.VesselName + FormerText(t) + " - " + CraftFate(t)).ToArray()) + ".");
            string released = ReleasedCraftText();
            if (released != "") sb.AppendLine("CRAFT RELEASED FROM A MOTHER SHIP (planned deployments; each one is its own craft now):\n" + released);

            string live = "";
            try { live = FlightNow() ?? ""; } catch (Exception) { }
            if (live != "") sb.AppendLine("IN FLIGHT RIGHT NOW: " + live);
            return sb.ToString().TrimEnd();
        }

        static string FormerText(TrackedVessel t) { return t.Craft != null && t.Craft.FormerName != "" ? " (renamed; was \"" + t.Craft.FormerName + "\")" : ""; }

        /// <summary>One word on a tracked craft for the assistant: lost, recovered, or where it last was.</summary>
        string CraftFate(TrackedVessel t)
        {
            if (t.Flags.Contains("destroyed")) return "LOST (destroyed)";
            if (t.Flags.Contains("recovered")) return "recovered";
            var last = State.Stories.Where(s => s.VesselId == t.VesselId).SelectMany(s => s.Events).OrderByDescending(e => e.UT).FirstOrDefault();
            if (last == null) return "launched " + Clock.FormatDate(t.LaunchUT);
            return "still flying, last event " + last.Type + (last.Body != "" ? " at " + last.Body : "") + " on " + Clock.FormatDate(last.UT);
        }
    }
}
