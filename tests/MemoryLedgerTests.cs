using System;
using System.Collections.Generic;
using System.Linq;
using KerbalNews;

public static class MemoryLedgerTests
{
    static void Assert(bool ok, string what) { if (!ok) throw new Exception(what); }
    const long MB = 1024L * 1024, GB = 1024 * MB;

    static MemSample Sample(double min, string scene, long process)
    {
        return new MemSample { Minutes = min, Clock = "23:" + ((int)min).ToString("00"), Scene = scene, Process = process, WorkingSet = process / 2, UnityReserved = process / 2, ManagedHeap = 2 * GB, Parts = 100 };
    }
    static void Put(MemSample s, string kind, string owner, int count, long each) { for (int i = 0; i < count; i++) s.Add(kind, owner, each); }

    public static void TestMemoryGrowthIsPinnedOnItsOwner()
    {
        var mods = new List<string> { "Squad", "Parallax", "KerbalNews", "EnvironmentalVisualEnhancements" };
        Assert(MemoryLedger.Owner("Parallax/Textures/rock", mods, "x") == "Parallax", "a path names its folder");
        Assert(MemoryLedger.Owner("ParallaxScatterBuffer 12", mods, "x") == "Parallax", "a mod's name inside the object's name");
        Assert(MemoryLedger.Owner("TempBuffer 12", mods, "x") == MemoryLedger.Owner("TempBuffer 993", mods, "x"), "numbered objects count together");
        Assert(MemoryLedger.Owner("", mods, "unnamed 512x512") == "unnamed 512x512", "nameless objects go by their size");

        var a = Sample(0, "flight", 10 * GB); var b = Sample(20, "flight", 30 * GB);
        Put(a, "textures", "Squad", 100, 10 * MB); Put(b, "textures", "Squad", 100, 10 * MB);
        Put(a, "render textures", "Parallax", 10, 20 * MB); Put(b, "render textures", "Parallax", 700, 20 * MB);
        Put(b, "textures", "KerbalNews", 5, 6 * MB);
        var lines = MemoryLedger.Growth(a, b);
        string all = string.Join("\n", lines.ToArray());
        Assert(lines.Count >= 3 && all.Contains("grew 20.0 GB in 20 min") && all.Contains("The scene did not change"), "the growth is stated: " + all);
        Assert(all.Contains("Most likely cause: Parallax") && all.Contains("+690 objects") && all.Contains("KerbalNews is not among the growers"), "the owner is named: " + all);

        // Growth nobody can name: outside the engine.
        var c = Sample(0, "flight", 10 * GB); var d = Sample(20, "flight", 30 * GB); d.UnityReserved = c.UnityReserved;
        string un = string.Join("\n", MemoryLedger.Growth(c, d).ToArray());
        Assert(un.Contains("outside the game engine") && un.Contains("no name the game can see"), "unnamed native growth is said to be so: " + un);

        // C# heap growth with a script pile-up as the lead.
        var e = Sample(0, "flight", 10 * GB); var f = Sample(20, "flight", 14 * GB); f.ManagedHeap = 5 * GB; f.UnityReserved = e.UnityReserved + GB;
        e.Scripts["SomeMod"] = 100; f.Scripts["SomeMod"] = 90000;
        string heap = string.Join("\n", MemoryLedger.Growth(e, f).ToArray());
        Assert(heap.Contains("C# data") && heap.Contains("SomeMod.dll +89900"), "heap growth points at the script pile-up: " + heap);

        b.VideoCard = 8 * GB;
        Assert(MemoryLedger.Holders(b).Any(l => l.Contains("The graphics card has 8.0 GB") && l.Contains("spills into system memory")), "more pictures than the card holds is called out");
        b.VideoCard = 0;
        Assert(MemoryLedger.Growth(a, Sample(5, "flight", 10 * GB + 100 * MB)).Count == 0, "small changes say nothing");
        Assert(MemoryLedger.Holders(b)[0].Contains("30.0 GB of system memory") && MemoryLedger.Holders(b)[1].Contains("Parallax render textures 13.7 GB (700)"), "the standing picture lists the biggest holders: " + string.Join(" / ", MemoryLedger.Holders(b).ToArray()));
    }
}
