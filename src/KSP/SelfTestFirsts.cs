using System;
using System.Linq;
using UnityEngine;

namespace KerbalNews.KSP
{
    public partial class SelfTest
    {
        /// <summary>
        /// The record of firsts, against the game itself: the game's progress records can be read, they fill a record,
        /// and a made-up landing is judged against it. Works on a scratch copy, so neither the demo news nor the save changes.
        /// </summary>
        void FirstsCheck(NewsSystem sys)
        {
            try
            {
                var pt = ProgressTracking.Instance;
                if (pt == null || pt.achievementTree == null) { Log("SKIP firsts: the game's progress records are not loaded in this scene"); return; }
                var node = new ConfigNode("Progress");
                pt.achievementTree.Save(node);
                var data = ConfigBridge.ToData(node);
                Check(data != null && data.Nodes.Count > 0, "firsts: the game's progress records can be read (" + (data != null ? data.Nodes.Count : 0) + " entries)");
                var scratch = new NewsState();
                var clock = new KspClock();
                var worlds = sys.Engine.WorldNames();
                int n = Firsts.Backfill(scratch, data, worlds);
                Check(Firsts.Backfill(scratch, data, worlds) == 0, "firsts: reading the records twice changes nothing (" + n + " filled the first time, " + scratch.Firsts.Count + " achievements on file)");
                string rec = Firsts.RecordText(scratch, clock, worlds);
                Log("firsts: " + (rec == "" ? "(nothing done yet in this save)" : rec.Replace("\n", " | ")));
                // A world nobody has landed a crew on, if there is one: a crewed landing there must be called a first, and a second one must not.
                string target = worlds.FirstOrDefault(w => w != Firsts.Home && (Firsts.Find(scratch, "landing", w) == null || Firsts.Find(scratch, "landing", w).CrewUT < 0));
                if (target == null) { Log("SKIP firsts: crews have landed everywhere in this save"); return; }
                double ut = Planetarium.GetUniversalTime();
                var e = new NewsEvent { Type = EventTypes.Landing, UT = ut, VesselId = "selftest", VesselName = "Self-test Lander", Body = target, Crew = { "Selftest Kerman" } };
                var call = Firsts.Note(scratch, e, clock);
                Check(call != null && call.Phrase == "first crewed landing on " + Firsts.The(target) && call.Score >= Firsts.BigScore, "firsts: a first crewed landing on " + Firsts.The(target) + " is historic (" + (call != null ? call.Phrase + ", " + call.Score.ToString("0") : "none") + ")");
                var again = Firsts.Note(scratch, new NewsEvent { Type = EventTypes.Landing, UT = ut + 90000, VesselId = "selftest2", VesselName = "Self-test Lander 2", Body = target, Crew = { "Selftest Kerman" } }, clock);
                Check(again != null && again.Phrase == "" && again.Note.StartsWith("Not a first"), "firsts: the second landing there is not a first");
            }
            catch (Exception ex) { Check(false, "firsts: " + ex); }
        }
    }
}
