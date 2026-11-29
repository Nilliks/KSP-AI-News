using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace KerbalNews
{
    /// <summary>One kind of thing in memory with one owner: "textures" of "Parallax", "render textures" named "unnamed 2048x2048".</summary>
    public class MemGroup { public string Kind = "", Owner = ""; public int Count; public long Bytes; }

    /// <summary>What the game held at one moment. Sizes in bytes; zero where a figure could not be read.</summary>
    public class MemSample
    {
        public double Minutes;          // real time since the game started
        public string Clock = "", Scene = "";
        public long Process, WorkingSet, Unity, UnityReserved, Managed, ManagedHeap, Graphics;
        public int Vessels, Parts;
        /// <summary>The graphics card's own memory, 0 when unknown.</summary>
        public long VideoCard;
        public readonly Dictionary<string, MemGroup> Groups = new Dictionary<string, MemGroup>();
        /// <summary>Live script objects by the DLL they come from (a count, not a size).</summary>
        public readonly Dictionary<string, int> Scripts = new Dictionary<string, int>();

        public void Add(string kind, string owner, long bytes)
        {
            string key = kind + "|" + owner;
            MemGroup g;
            if (!Groups.TryGetValue(key, out g)) Groups[key] = g = new MemGroup { Kind = kind, Owner = owner };
            g.Count++; g.Bytes += bytes;
        }

        public long Of(string kind) { return Groups.Values.Where(g => g.Kind == kind).Sum(g => g.Bytes); }
    }

    /// <summary>
    /// Works out, from two counts of what the game holds, where memory growth went and who most likely owns it. The game
    /// side does the counting; this side is plain arithmetic and wording so it can be tested.
    /// </summary>
    public static class MemoryLedger
    {
        const long MB = 1024L * 1024, GB = 1024L * MB;

        public static string Size(long bytes)
        {
            double a = Math.Abs((double)bytes);
            string s = a >= GB ? (a / GB).ToString("0.0", CultureInfo.InvariantCulture) + " GB" : (a / MB).ToString("0", CultureInfo.InvariantCulture) + " MB";
            return (bytes < 0 ? "-" : "") + s;
        }
        static string Signed(long bytes) { return (bytes >= 0 ? "+" : "") + Size(bytes); }

        /// <summary>
        /// Who a named object most likely belongs to: the GameData folder at the front of its path, else a mod whose name
        /// the object's name contains, else the name itself with its numbers taken out (so "Scatter 12" and "Scatter 13"
        /// count together).
        /// </summary>
        public static string Owner(string name, ICollection<string> mods, string unnamed)
        {
            if (string.IsNullOrEmpty(name)) return unnamed;
            string n = name.Replace('\\', '/');
            int slash = n.IndexOf('/');
            if (slash > 0)
            {
                string first = n.Substring(0, slash);
                foreach (var m in mods) if (string.Equals(m, first, StringComparison.OrdinalIgnoreCase)) return m;
            }
            string best = null;
            foreach (var m in mods)
                if (m.Length >= 5 && (best == null || m.Length > best.Length) && n.IndexOf(m, StringComparison.OrdinalIgnoreCase) >= 0) best = m;
            if (best != null) return best;
            var sb = new System.Text.StringBuilder();
            foreach (char c in n) { if (char.IsDigit(c)) { if (sb.Length == 0 || sb[sb.Length - 1] != '#') sb.Append('#'); } else sb.Append(c); }
            string stem = sb.ToString().Trim();
            if (stem.Length > 48) stem = stem.Substring(0, 48) + "...";
            return stem == "" || stem == "#" ? unnamed : "\"" + stem + "\"";
        }

        /// <summary>The standing picture: the biggest holders right now.</summary>
        public static List<string> Holders(MemSample s, int top = 8)
        {
            var lines = new List<string>();
            long video = s.Of("textures") + s.Of("render textures") + s.Of("meshes");
            lines.Add("Memory census at " + s.Clock + " (" + s.Scene + ", " + s.Vessels + " craft, " + s.Parts + " loaded parts): the game holds " + Size(s.Process) + " of system memory. "
                + "Loaded for the graphics card: pictures " + Size(s.Of("textures")) + ", render targets " + Size(s.Of("render textures")) + ", 3D shapes " + Size(s.Of("meshes"))
                + " (these live mostly on the graphics card, so they do not add up to the system figure). Sounds " + Size(s.Of("sounds")) + ", C# heap of all mods " + Size(s.ManagedHeap)
                + (s.Graphics > 0 ? ", graphics driver " + Size(s.Graphics) : "") + (Outside(s) > 0 ? ", outside the game engine " + Size(Outside(s)) : "") + ".");
            if (s.VideoCard > 0 && video > s.VideoCard)
                lines.Add("The graphics card has " + Size(s.VideoCard) + " but " + Size(video) + " of pictures and shapes are loaded for it. What does not fit spills into system memory and is swapped in and out, which costs speed and makes the game's memory climb as you visit new places.");
            var big = s.Groups.Values.OrderByDescending(g => g.Bytes).Take(top).Where(g => g.Bytes >= 50 * MB).ToList();
            if (big.Count > 0) lines.Add("Biggest holders: " + string.Join("; ", big.Select(g => g.Owner + " " + g.Kind + " " + Size(g.Bytes) + " (" + g.Count + ")").ToArray()) + ".");
            return lines;
        }

        /// <summary>Memory the game engine does not know about: native code in mods, the graphics driver's own share, DLLs.</summary>
        public static long Outside(MemSample s) { return s.Process > 0 && s.UnityReserved > 0 ? Math.Max(0, s.Process - s.UnityReserved - s.ManagedHeap) : 0; }

        /// <summary>What grew between two counts and who most likely owns it, in plain words. Empty when little changed.</summary>
        public static List<string> Growth(MemSample before, MemSample now, long worthSaying = 500 * MB)
        {
            var lines = new List<string>();
            if (before == null || now == null) return lines;
            long grew = now.Process - before.Process;
            if (grew < worthSaying) return lines;
            int mins = (int)Math.Max(1, Math.Round(now.Minutes - before.Minutes));
            bool sameScene = before.Scene == now.Scene;
            lines.Add("Memory grew " + Size(grew) + " in " + mins + " min, from " + Size(before.Process) + " at " + before.Clock + " (" + before.Scene + ") to " + Size(now.Process) + " at " + now.Clock + " (" + now.Scene + "). "
                + (sameScene ? "The scene did not change, so this is something building up or loading as you play." : "Part of this is " + now.Scene + " loading; what matters is whether it keeps growing after that.")
                + (now.Parts != before.Parts ? " Loaded parts went from " + before.Parts + " to " + now.Parts + "." : ""));

            // Where the growth sits, by kind.
            var where = new List<KeyValuePair<string, long>>();
            foreach (var kind in new[] { "textures", "render textures", "meshes", "sounds" }) where.Add(new KeyValuePair<string, long>(Plain(kind), now.Of(kind) - before.Of(kind)));
            where.Add(new KeyValuePair<string, long>("C# heap (all mods' own data)", now.ManagedHeap - before.ManagedHeap));
            where.Add(new KeyValuePair<string, long>("graphics driver", now.Graphics - before.Graphics));
            where.Add(new KeyValuePair<string, long>("outside the game engine (native code in a mod, the graphics driver or an overlay)", Outside(now) - Outside(before)));
            var shown = where.Where(w => Math.Abs(w.Value) >= 50 * MB).OrderByDescending(w => w.Value).ToList();
            if (shown.Count > 0) lines.Add("Where it went: " + string.Join("; ", shown.Select(w => w.Key + " " + Signed(w.Value)).ToArray()) + ".");

            // Who grew.
            var growers = new List<MemGroup>();
            foreach (var g in now.Groups.Values)
            {
                MemGroup was;
                before.Groups.TryGetValue(g.Kind + "|" + g.Owner, out was);
                long d = g.Bytes - (was != null ? was.Bytes : 0);
                if (d >= 50 * MB) growers.Add(new MemGroup { Kind = g.Kind, Owner = g.Owner, Bytes = d, Count = g.Count - (was != null ? was.Count : 0) });
            }
            growers = growers.OrderByDescending(g => g.Bytes).Take(6).ToList();
            if (growers.Count > 0)
                lines.Add("Who grew: " + string.Join("; ", growers.Select(g => g.Owner + " " + Plain(g.Kind) + " " + Signed(g.Bytes) + " (" + (g.Count >= 0 ? "+" : "") + g.Count + " objects)").ToArray()) + ".");

            var scripts = new List<KeyValuePair<string, int>>();
            foreach (var kv in now.Scripts)
            {
                int was; before.Scripts.TryGetValue(kv.Key, out was);
                if (kv.Value - was >= 2000 && kv.Value > was * 1.5) scripts.Add(new KeyValuePair<string, int>(kv.Key, kv.Value - was));
            }
            if (scripts.Count > 0)
                lines.Add("Script objects piling up: " + string.Join("; ", scripts.OrderByDescending(k => k.Value).Take(4).Select(k => k.Key + ".dll +" + k.Value).ToArray()) + ".");

            // The verdict, in one sentence.
            long named = growers.Sum(g => g.Bytes);
            long heap = now.ManagedHeap - before.ManagedHeap, outside = Outside(now) - Outside(before), gfx = now.Graphics - before.Graphics;
            string verdict;
            if (growers.Count > 0 && growers[0].Bytes >= grew * 0.3)
                verdict = "Most likely cause: " + growers[0].Owner + " (" + Plain(growers[0].Kind) + ", " + Signed(growers[0].Bytes) + ")"
                    + (growers.Count > 1 && growers[1].Bytes >= grew * 0.2 ? ", then " + growers[1].Owner + " (" + Signed(growers[1].Bytes) + ")" : "") + ".";
            else if (heap >= grew * 0.4)
                verdict = "Most likely cause: a mod's own C# data (" + Signed(heap) + "). This cannot be pinned on one mod from inside the game" + (scripts.Count > 0 ? "; the script counts above are the best lead" : "") + ".";
            else if (outside >= grew * 0.4)
                verdict = "Most likely cause: memory taken outside the game engine (" + Signed(outside) + "): native code in a mod (terrain, clouds and scatter mods do this), the graphics driver, or an overlay. It has no name the game can see"
                    + (gfx >= grew * 0.2 ? "; the graphics driver's share grew " + Signed(gfx) : "") + ".";
            else if (named > 0)
                verdict = "No single cause stands out; the named growers above add up to " + Size(named) + " of the " + Size(grew) + ".";
            else verdict = "No cause could be named: the growth is not in pictures, shapes, sounds or C# data that the game can count.";
            bool ours = growers.Any(g => g.Owner == "KerbalNews" && g.Bytes >= grew * 0.2);
            lines.Add(verdict + (ours ? " KerbalNews itself is among the growers." : " KerbalNews is not among the growers."));
            return lines;
        }

        static string Plain(string kind) { return kind == "textures" ? "pictures (textures)" : kind == "meshes" ? "3D shapes (meshes)" : kind == "render textures" ? "render targets (camera pictures)" : kind; }
    }
}
