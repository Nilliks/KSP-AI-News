using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace KerbalNews
{
    /// <summary>
    /// The engine's side of the record of firsts: judging each event against it, and, after a big first, queueing
    /// the follow-up coverage real history gets (the world's reaction, what it means, how it will be remembered).
    /// Each follow-up is one batched call covering several outlets; a historic first costs three extra calls over
    /// about nine days, a notable one costs one. Nothing is queued when the AI is not writing the news.
    /// </summary>
    public partial class NewsEngine
    {
        /// <summary>Days after the first that each follow-up runs.</summary>
        public const double WaveReactionDays = 1.5, WaveMeaningDays = 4, WaveLegacyDays = 9, WaveFollowupDays = 2.5;
        /// <summary>One set of follow-ups per world within this many days (a landing, the walk and the trip home are one saga).</summary>
        public const double WaveQuietDays = 12;

        void EnsureFirsts()
        {
            if (!State.FirstsSeeded) Firsts.Absorb(State, Clock);
        }

        /// <summary>
        /// Fills the record of firsts from the game's own progress tree (see Firsts.Backfill), so a save with history
        /// knows what was already done before this mod was watching. Returns how many entries changed.
        /// </summary>
        public int BackfillFirsts(DataNode progress)
        {
            EnsureFirsts();
            return Firsts.Backfill(State, progress, WorldNames());
        }

        /// <summary>The worlds of this game in order, for "nobody has been there yet".</summary>
        public List<string> WorldNames()
        {
            List<BodyInfo> bodies = null;
            try { bodies = Bodies != null ? Bodies() : null; } catch (Exception) { bodies = null; }
            if (bodies == null || bodies.Count < 2) bodies = StockBodies();
            return bodies.Where(b => !b.Star).Select(b => b.Name).ToList();
        }

        /// <summary>Looks the event up in the record of firsts. Null: not an achievement. Drop: nothing to report.</summary>
        FirstCall JudgeFirst(NewsEvent e)
        {
            try
            {
                EnsureFirsts();
                var call = Firsts.Note(State, e, Clock) ?? Firsts.ClaimReturn(State, e, Clock);
                // Some firsts are not news at all (the first splashdown at home): they go on the record and nothing more.
                if (call != null && call.Phrase != "" && call.Score <= Firsts.Trivial)
                {
                    if (e.Type == EventTypes.Milestone) call.Drop = true;
                    call.Phrase = ""; call.Note = "";
                }
                return call;
            }
            catch (Exception) { return null; }
        }

        /// <summary>Writes a first onto its event: the phrase, the context for the press, its size, and a line in the records.</summary>
        void ApplyFirst(NewsEvent e, FirstCall call)
        {
            if (call == null) return;
            e.FirstNote = call.Note;
            if (call.Phrase == "") return;
            e.First = call.Phrase;
            // The game's milestone is only as big as the record says; a craft's own event is never made smaller by being a first.
            e.Significance = e.Type == EventTypes.Milestone ? Math.Min(100, call.Score) : Math.Max(e.Significance, Math.Min(100, call.Score));
            if (e.Type == EventTypes.Milestone) e.Detail = call.Phrase;
            else if (!State.Records.Any(r => r.StartsWith(call.Phrase + " (")))
                State.Records.Add(call.Phrase + (e.VesselName != "" ? " (" + e.VesselName + ", " + Clock.FormatDate(e.UT) + ")" : " (" + Clock.FormatDate(e.UT) + ")"));
        }

        // ------------------------------------------------------------------ the wave

        static bool IsWave(Story s) { return s != null && s.Kind == "tip" && s.Special == "wave"; }

        /// <summary>The world a wave's first happened at (through the story it follows), or "".</summary>
        string WaveBody(Story wave)
        {
            var src = State.Stories.FirstOrDefault(x => x.Id == wave.WaveOf);
            var lead = src != null ? src.Events.Where(e => e.First != "").OrderByDescending(e => e.Significance).FirstOrDefault() : null;
            return lead != null ? lead.Body : "";
        }

        /// <summary>After a story with a big first is published: queue the days of coverage that follow it.</summary>
        void QueueWave(Story story, GeneratedCoverage cov, double ut)
        {
            if (story == null || (story.Kind != "mission" && story.Kind != "milestone") || story.Silent) return;
            // Only when the AI wrote the story itself: follow-ups to a templated story would be templates too.
            if (cov == null || cov.Articles.Count == 0 || cov.Articles.All(x => x.Offline)) return;
            if (story.HasEvent(EventTypes.CrewKilled) || story.HasEvent(EventTypes.Failure)) return;
            if (!Settings.AiWritesTier("major")) return;
            var firsts = Firsts.Ordered(story.Events);
            if (firsts.Count == 0 || firsts.Max(e => e.Significance) < Firsts.NotableScore) return;
            var lead = firsts[0];
            if (State.Stories.Any(w => IsWave(w) && (w.WaveOf == story.Id || (w.CreatedUT > ut - WaveQuietDays * Day && WaveBody(w) == lead.Body)))) return;

            bool big = firsts.Max(e => e.Significance) >= Firsts.BigScore;
            bool crewed = firsts.Any(e => e.Crewed);
            bool away = lead.Body != "" && lead.Body != Firsts.Home;
            string facts = WaveFacts(story, firsts, cov);
            string what = "the " + lead.First;
            double at = lead.UT;
            if (!big)
            {
                AddWave(story, "followup", "observer:analysis," + (away ? "science:expert" : "herald:feature"), at + WaveFollowupDays * Day, ut, 42, facts, what, crewed);
                return;
            }
            bool council = cov.Articles.Any(a => a.Outlet == "council");
            AddWave(story, "reaction", "herald:news,kraken:rumor,kscwatch:opinion" + (council ? "" : ",council:statement"), at + WaveReactionDays * Day, ut, Math.Max(60, lead.Significance - 14), facts, what, crewed);
            // With the AI slider at "big stories only", the reaction is the whole wave.
            if (!Settings.AiWrites(GlobalSettings.AiMost)) return;
            AddWave(story, "meaning", "observer:analysis,science:expert,herald:opinion", at + WaveMeaningDays * Day, ut, 55, facts, what, crewed);
            AddWave(story, "legacy", "munmonthly:feature,inquirer:news", at + WaveLegacyDays * Day, ut, 50, facts, what, crewed);
        }

        void AddWave(Story src, string phase, string outlets, double when, double ut, double significance, string facts, string what, bool crewed)
        {
            // Written up long after the event (a long warp): the moment for this piece has passed.
            if (when < ut - Day) return;
            string on = string.Join(",", outlets.Split(',').Where(o => Settings.SiteOn(o.Split(':')[0])).ToArray());
            if (on == "") return;
            string agency = AgencyName;
            string head, body;
            switch (phase)
            {
                case "reaction":
                    head = "Kerbin is still celebrating " + what;
                    body = "Days after " + what + ", the celebrations have not stopped. Crowds gathered in town squares, schools paused lessons to follow the news, and messages of congratulation kept arriving at " + agency + ".";
                    break;
                case "meaning":
                    head = "What " + what + " means for the years ahead";
                    body = "With the cheering fading, attention turns to what " + what + " has proved, what was learned, and where " + agency + " goes next.";
                    break;
                case "legacy":
                    head = "How " + what + " will be remembered";
                    body = "More than a week on, " + what + " is already being written into the history of " + agency + (crewed ? ", and its crew are finding out what it means to be household names." : ".");
                    break;
                default:
                    head = "After " + what + ", what comes next";
                    body = "A few days on from " + what + ", engineers and scientists are weighing what it makes possible.";
                    break;
            }
            State.Stories.Add(new Story
            {
                Id = State.NewId("s"), Kind = "tip", Special = "wave", WaveOf = src.Id, VesselId = src.VesselId, Craft = src.Craft,
                TipKind = phase, FillerOutlet = on, Topic = facts, TipHeadline = Cap(head), TipBody = body,
                CreatedUT = ut, PublishUT = Math.Max(ut, when), Significance = significance,
            });
        }

        static string Cap(string s) { return s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s.Substring(1); }

        /// <summary>The facts every follow-up works from, fixed when the first is published.</summary>
        string WaveFacts(Story story, List<NewsEvent> firsts, GeneratedCoverage cov)
        {
            var lead = firsts[0];
            var sb = new StringBuilder();
            sb.Append("THE FIRST: the " + lead.First + ", on " + Clock.FormatDate(lead.UT));
            if (lead.VesselName != "") sb.Append(", by \"" + lead.VesselName + "\"");
            sb.AppendLine(lead.Crewed ? " (crew: " + string.Join(", ", lead.Crew.ToArray()) + ")." : " (uncrewed).");
            if (lead.FirstNote != "") sb.AppendLine(lead.FirstNote);
            var also = firsts.Skip(1).Select(e => "the " + e.First + (e.Crewed ? " (" + string.Join(", ", e.Crew.ToArray()) + ")" : "")).Distinct().ToList();
            if (also.Count > 0) sb.AppendLine("Also firsts on the same flight: " + string.Join("; ", also.ToArray()) + ".");
            sb.AppendLine("What happened (in order):");
            foreach (var e in story.Events.OrderBy(x => x.UT).Take(12)) sb.AppendLine("- " + Clock.FormatDate(e.UT) + ": " + PromptBuilder.Describe(e));
            var heads = cov.Articles.Where(a => a.Headline != "").Take(4).Select(a => "\"" + a.Headline + "\" (" + Outlets.NameOf(a.Outlet) + ")").ToList();
            if (heads.Count > 0) sb.Append("How it was reported at the time: " + string.Join("; ", heads.ToArray()) + ".");
            return sb.ToString().TrimEnd();
        }

        /// <summary>A follow-up is dropped when the story it celebrates has turned dark: the crew lost, or the craft destroyed.</summary>
        bool WaveSpoiled(Story wave)
        {
            var src = State.Stories.FirstOrDefault(x => x.Id == wave.WaveOf);
            if (src == null) return false;
            var crew = new HashSet<string>(src.Events.SelectMany(e => e.Crew));
            double since = src.Events.Count > 0 ? src.Events.Min(e => e.UT) : src.CreatedUT;
            foreach (var e in State.Stories.SelectMany(s => s.Events))
            {
                if (e.UT < since) continue;
                if (e.Type == EventTypes.CrewKilled && (e.Crew.Any(crew.Contains) || (e.VesselId != "" && e.VesselId == src.VesselId))) return true;
                if (e.Type == EventTypes.Failure && e.VesselId != "" && e.VesselId == src.VesselId) return true;
            }
            return false;
        }

        /// <summary>After a long warp, several follow-ups of one first may be due at once: only the biggest is written.</summary>
        void TrimWaves(List<Story> due)
        {
            foreach (var g in due.Where(IsWave).GroupBy(w => w.WaveOf).Where(g => g.Count() > 1).ToList())
                foreach (var w in g.OrderByDescending(x => x.Significance).Skip(1).ToList())
                {
                    State.Stories.Remove(w);
                    due.Remove(w);
                }
        }

        /// <summary>Roughly how many tokens a coverage reply needs, so a big story is not cut off mid-sentence.</summary>
        public static int EstimateTokens(CoveragePlan plan)
        {
            double words = plan.Outlets.Sum(o => o.Words + o.Comments * 32.0) + plan.SocialPosts * 38.0;
            if (plan.Forum && (plan.Tier == "major" || plan.Tier == "historic")) words += 420;
            else if (plan.Forum && plan.Tier == "story") words += 220;
            words += 450; // tv segment, image prompt, the story's emails, JSON keys
            return (int)(words * 1.55);
        }
    }

    public partial class CoveragePlan
    {
        /// <summary>
        /// Follow-up coverage of a big first: the outlets and kinds named on the story ("herald:news,kraken:rumor"),
        /// sized by which follow-up it is (the world's reaction is front-page; the later pieces are quieter).
        /// </summary>
        public static CoveragePlan ForWave(Story s)
        {
            bool reaction = s.TipKind == "reaction";
            var plan = new CoveragePlan { Tier = reaction ? "major" : "story", FrontPage = reaction, SocialPosts = reaction ? 10 : s.TipKind == "legacy" ? 3 : 4 };
            foreach (var item in (s.FillerOutlet ?? "").Split(','))
            {
                var bits = item.Trim().Split(':');
                var o = KerbalNews.Outlets.Get(bits[0]);
                if (o == null || plan.Outlets.Any(x => x.OutletId == o.Id)) continue;
                int words;
                switch (o.Id)
                {
                    case "kraken": words = 170; break;
                    case "council": words = 170; break;
                    case "inquirer": words = 200; break;
                    case "science": words = 260; break;
                    case "munmonthly": words = 520; break;
                    case "kscwatch": words = 240; break;
                    default: words = 300; break;
                }
                plan.Outlets.Add(new OutletAssignment
                {
                    OutletId = o.Id, Kind = bits.Length > 1 && bits[1] != "" ? bits[1] : o.DefaultKind, Words = words,
                    Comments = o.IsOfficial ? 3 : reaction ? 8 : 5, DelayDays = 0,
                });
            }
            return plan;
        }

        /// <summary>What each outlet is asked to write in a follow-up.</summary>
        public static string WaveAngle(string phase, string outlet, bool crewed)
        {
            switch (phase + "/" + outlet)
            {
                case "reaction/herald": return "the world reacts: crowds and watch parties, schools, towns, messages of congratulation, how ordinary kerbals spent the day and where they were when they heard";
                case "reaction/kraken": return "the inevitable doubters: a 'was it staged?' or 'what they are not telling us' rumor, recognizably shaky";
                case "reaction/kscwatch": return "the sober view: what it cost, what risks were run, and what the agency owes the public now";
                case "reaction/council": return "the Council's formal statement: congratulations" + (crewed ? " to the crew by name" : "") + " and to the agency, and a line on what this means for Kerbin";
                case "meaning/observer": return "engineering analysis: how the flight was done, what the hardware proved, what the hard parts were and what it makes possible";
                case "meaning/science": return "what has been learned or can now be learned; experts weigh in";
                case "meaning/herald": return "an editorial: where next, and what this first changes for the program and for Kerbin";
                case "legacy/munmonthly": return crewed ? "a long read: the crew and the people behind the flight, the days around it, and how it will be remembered" : "a long read: the machine and the team that built and flew it, and how the flight will be remembered";
                case "legacy/inquirer": return crewed ? "human interest: how life has changed for the crew, and the craze back home (souvenirs, babies named after them, playground games)" : "human interest: the craze back home (souvenirs, models in shop windows, children's drawings)";
                case "followup/observer": return "analysis: what this first makes possible and what the natural next step is";
                case "followup/science": return "what scientists hope to learn now that this has been done";
                case "followup/herald": return "a second-day piece: how the public took it, and what comes next";
                default: return "a follow-up from this outlet's usual angle";
            }
        }
    }
}
