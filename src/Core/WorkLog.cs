using System;
using System.Collections.Generic;

namespace KerbalNews
{
    /// <summary>
    /// The engineering workshop's own log: every request for a change, what the team sent back, how each step checked out
    /// against the craft, what was applied to which parts, the read-back afterwards, programs firing, nodes placed. It is
    /// written to its own file by the game layer so a problem can be traced afterwards without flooding the game's log.
    /// Nothing secret goes in it: prompts and keys are never passed here.
    /// </summary>
    public static class WorkLog
    {
        /// <summary>Where lines go (the game layer writes them to a file). Null drops them.</summary>
        public static Action<string> Sink;
        /// <summary>The newest lines, kept in memory for tests and for the page.</summary>
        public static readonly List<string> Recent = new List<string>();
        const int Keep = 400;

        public static void Write(string area, string text)
        {
            string line = "[" + area + "] " + (text ?? "").Replace("\r", "").Replace("\n", " / ");
            if (line.Length > 4000) line = line.Substring(0, 4000) + "... (cut)";
            lock (Recent) { Recent.Add(line); if (Recent.Count > Keep) Recent.RemoveRange(0, Recent.Count - Keep); }
            var sink = Sink;
            if (sink == null) return;
            try { sink(line); } catch (Exception) { }
        }

        public static void Order(WorkOrder o, string what)
        {
            if (o == null) return;
            Write("order " + o.Id, what + ": \"" + o.Title + "\" for " + (o.Craft == "" ? "(unnamed craft)" : o.Craft) + " in " + o.Scene + ", " + o.PartCount + " parts, status " + o.Status + ", " + o.Steps.Count + " steps");
            for (int i = 0; i < o.Steps.Count; i++) Step(o, i);
        }

        public static void Step(WorkOrder o, int i)
        {
            var s = o.Steps[i];
            var args = new List<string>();
            foreach (var kv in s.Args) args.Add(kv.Key + "=" + kv.Value);
            Write("order " + o.Id, "  step " + (i + 1) + " " + s.Do + " {" + string.Join(", ", args.ToArray()) + "} -> " + (s.Skip ? "LEFT OUT by the director; " : "")
                + (s.Problem != "" ? "NOT POSSIBLE: " + s.Problem : "ok, parts [" + string.Join(",", s.Parts.ConvertAll(p => p.ToString()).ToArray()) + "]: " + s.Text + (s.Flag ? " (FLAGGED)" : ""))
                + (s.Result != "" ? " | result: " + s.Result : ""));
        }
    }
}
