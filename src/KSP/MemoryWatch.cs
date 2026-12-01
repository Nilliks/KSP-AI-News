using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Profiling;
using KerbalNews;

namespace KerbalNews.KSP
{
    /// <summary>
    /// Watches the game's memory and, when it grows a lot, counts what is in it and says in the log who most likely owns
    /// the growth, whichever mod that is. Reading the total is nearly free and happens twice a minute. The count itself
    /// (every picture, shape, sound and script object) costs a short hitch, so it only runs once to set a baseline in
    /// each session and again when the total has grown by more than two gigabytes, one kind of object per frame.
    /// </summary>
    public static class MemoryWatch
    {
        const long MB = 1024L * 1024, GB = 1024L * MB;
        const float TotalEvery = 30, LineEvery = 300, SettleSeconds = 60, CensusGap = 120;
        const long GrowthForCensus = 2 * GB;

        static float nextTotal, lastLine, sceneSince, lastCensusAt = -1000;
        static GameScenes scene = (GameScenes)(-1);
        static long process, working;
        static MemSample last;            // the newest count
        static MemSample sceneBase;       // the first count in this scene
        static bool counting, skipScripts;
        static List<string> mods;
        static Dictionary<int, string> assetOwner;
        static int assetsMapped;
        static readonly Dictionary<Type, string> scriptDll = new Dictionary<Type, string>();

        /// <summary>The last census and growth report, for the self-test.</summary>
        public static readonly List<string> LastReport = new List<string>();
        public static double LastCensusMs { get; private set; }
        public static int Censuses { get; private set; }

        /// <summary>Called every frame; does nothing most of the time.</summary>
        public static void Tick(MonoBehaviour host, string ours)
        {
            float now = Time.realtimeSinceStartup;
            if (HighLogic.LoadedScene != scene) { scene = HighLogic.LoadedScene; sceneSince = now; sceneBase = null; }
            if (now < nextTotal) return;
            nextTotal = now + TotalEvery;
            ReadTotals();
            if (now - lastLine >= LineEvery)
            {
                lastLine = now;
                Debug.Log("[KerbalNews] Memory: the game holds " + MemoryLedger.Size(process) + " (" + MemoryLedger.Size(working) + " in active use), C# heap of all mods " + MemoryLedger.Size(Profiler.GetMonoHeapSizeLong())
                    + (last != null ? ", " + MemoryLedger.Size(Math.Abs(process - last.Process)) + (process >= last.Process ? " more" : " less") + " than at the last count (" + last.Clock + ")" : "") + ". Ours: " + ours + ".");
            }
            if (counting || host == null || process <= 0) return;
            if (now - sceneSince < SettleSeconds || now - lastCensusAt < CensusGap) return;
            // One baseline for the session (the count is a short hitch, so not one per scene); after that only growth triggers it.
            bool baseline = last == null && scene != GameScenes.LOADING && scene != GameScenes.MAINMENU;
            bool grew = last != null && process - last.Process >= GrowthForCensus;
            if (baseline || grew) host.StartCoroutine(Census(grew ? "memory grew " + MemoryLedger.Size(process - last.Process) + " since " + last.Clock : "first count in this scene"));
        }

        static void ReadTotals()
        {
            try
            {
                using (var p = System.Diagnostics.Process.GetCurrentProcess()) { process = p.PrivateMemorySize64; working = p.WorkingSet64; }
            }
            catch (Exception) { process = 0; }
            // Without the process figure, go by what the engine itself has reserved.
            if (process <= 0) { process = Profiler.GetTotalReservedMemoryLong() + Profiler.GetMonoHeapSizeLong(); working = process; }
        }

        /// <summary>Counts everything now (for the self-test and for a request from the player).</summary>
        public static IEnumerator Census(string why)
        {
            if (counting) yield break;
            counting = true;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            double worst = 0, t0;
            var s = new MemSample { Minutes = Time.realtimeSinceStartup / 60.0, Clock = DateTime.Now.ToString("HH:mm:ss"), Scene = SceneName() };
            bool failed = false;
            try
            {
                ReadTotals();
                s.Process = process; s.WorkingSet = working;
                s.Unity = Profiler.GetTotalAllocatedMemoryLong(); s.UnityReserved = Profiler.GetTotalReservedMemoryLong();
                s.Managed = Profiler.GetMonoUsedSizeLong(); s.ManagedHeap = Profiler.GetMonoHeapSizeLong();
                try { s.Graphics = Profiler.GetAllocatedMemoryForGraphicsDriver(); } catch (Exception) { }
                try { s.VideoCard = (long)SystemInfo.graphicsMemorySize * MB; } catch (Exception) { }
                Craft(s);
                double o0 = watch.Elapsed.TotalMilliseconds;
                Owners();
                worst = Math.Max(worst, watch.Elapsed.TotalMilliseconds - o0);
            }
            catch (Exception e) { failed = true; Debug.LogWarning("[KerbalNews] Memory count: " + e.Message); }
            if (failed) { counting = false; yield break; }

            // Each kind: one call to list the objects (a single pause we cannot split), then the sizing in slices of a
            // few milliseconds a frame so the game keeps running.
            var timing = new System.Text.StringBuilder();
            Texture[] textures = null; Mesh[] meshes = null; AudioClip[] clips = null; MonoBehaviour[] scripts = null;

            t0 = watch.Elapsed.TotalMilliseconds;
            try { textures = Resources.FindObjectsOfTypeAll<Texture>(); } catch (Exception e) { Debug.LogWarning("[KerbalNews] Memory count (pictures): " + e.Message); }
            worst = Math.Max(worst, Note(timing, "list pictures", textures != null ? textures.Length : 0, watch.Elapsed.TotalMilliseconds - t0));
            yield return null;
            for (int i = 0; textures != null && i < textures.Length; )
            {
                t0 = watch.Elapsed.TotalMilliseconds;
                try
                {
                    for (; i < textures.Length && watch.Elapsed.TotalMilliseconds - t0 < SliceMs; i++)
                    {
                        var t = textures[i];
                        if (t == null) continue;
                        long bytes = Profiler.GetRuntimeMemorySizeLong(t);
                        if (bytes <= 0) bytes = (long)t.width * t.height * 4;
                        s.Add(t is RenderTexture ? "render textures" : "textures", OwnerOf(t, "unnamed " + t.width + "x" + t.height), bytes);
                    }
                }
                catch (Exception e) { Debug.LogWarning("[KerbalNews] Memory count (pictures): " + e.Message); i++; }
                worst = Math.Max(worst, watch.Elapsed.TotalMilliseconds - t0);
                yield return null;
            }
            textures = null;

            t0 = watch.Elapsed.TotalMilliseconds;
            try { meshes = Resources.FindObjectsOfTypeAll<Mesh>(); } catch (Exception e) { Debug.LogWarning("[KerbalNews] Memory count (shapes): " + e.Message); }
            worst = Math.Max(worst, Note(timing, "list shapes", meshes != null ? meshes.Length : 0, watch.Elapsed.TotalMilliseconds - t0));
            yield return null;
            for (int i = 0; meshes != null && i < meshes.Length; )
            {
                t0 = watch.Elapsed.TotalMilliseconds;
                try
                {
                    for (; i < meshes.Length && watch.Elapsed.TotalMilliseconds - t0 < SliceMs; i++)
                        if (meshes[i] != null) s.Add("meshes", OwnerOf(meshes[i], "unnamed"), Profiler.GetRuntimeMemorySizeLong(meshes[i]));
                }
                catch (Exception e) { Debug.LogWarning("[KerbalNews] Memory count (shapes): " + e.Message); i++; }
                worst = Math.Max(worst, watch.Elapsed.TotalMilliseconds - t0);
                yield return null;
            }
            meshes = null;

            t0 = watch.Elapsed.TotalMilliseconds;
            try { clips = Resources.FindObjectsOfTypeAll<AudioClip>(); } catch (Exception e) { Debug.LogWarning("[KerbalNews] Memory count (sounds): " + e.Message); }
            worst = Math.Max(worst, Note(timing, "list sounds", clips != null ? clips.Length : 0, watch.Elapsed.TotalMilliseconds - t0));
            yield return null;
            for (int i = 0; clips != null && i < clips.Length; )
            {
                t0 = watch.Elapsed.TotalMilliseconds;
                try
                {
                    for (; i < clips.Length && watch.Elapsed.TotalMilliseconds - t0 < SliceMs; i++)
                        if (clips[i] != null) s.Add("sounds", OwnerOf(clips[i], "unnamed"), Profiler.GetRuntimeMemorySizeLong(clips[i]));
                }
                catch (Exception e) { Debug.LogWarning("[KerbalNews] Memory count (sounds): " + e.Message); i++; }
                worst = Math.Max(worst, watch.Elapsed.TotalMilliseconds - t0);
                yield return null;
            }
            clips = null;

            if (!skipScripts)
            {
                t0 = watch.Elapsed.TotalMilliseconds;
                try { scripts = Resources.FindObjectsOfTypeAll<MonoBehaviour>(); } catch (Exception e) { Debug.LogWarning("[KerbalNews] Memory count (scripts): " + e.Message); }
                double took = Note(timing, "list scripts", scripts != null ? scripts.Length : 0, watch.Elapsed.TotalMilliseconds - t0);
                worst = Math.Max(worst, took);
                // Listing every script object is one pause that cannot be split; if it shows, leave it out from now on.
                if (took > 150) skipScripts = true;
                yield return null;
                for (int i = 0; scripts != null && i < scripts.Length; )
                {
                    t0 = watch.Elapsed.TotalMilliseconds;
                    try
                    {
                        for (; i < scripts.Length && watch.Elapsed.TotalMilliseconds - t0 < SliceMs; i++)
                        {
                            var b = scripts[i];
                            if (b == null) continue;
                            var type = b.GetType();
                            string dll;
                            if (!scriptDll.TryGetValue(type, out dll)) scriptDll[type] = dll = type.Assembly.GetName().Name;
                            int n; s.Scripts.TryGetValue(dll, out n); s.Scripts[dll] = n + 1;
                        }
                    }
                    catch (Exception e) { Debug.LogWarning("[KerbalNews] Memory count (scripts): " + e.Message); i++; }
                    worst = Math.Max(worst, watch.Elapsed.TotalMilliseconds - t0);
                    yield return null;
                }
                scripts = null;
            }
            LastTiming = timing.ToString();

            try
            {
                LastCensusMs = worst;
                Censuses++;
                LastReport.Clear();
                var lines = MemoryLedger.Holders(s);
                lines[0] += " Counted because: " + why + " (the count's longest pause was " + worst.ToString("0") + " ms: " + LastTiming + ").";
                // Growth since the last count, and since this scene's first count when that is a different one.
                lines.AddRange(MemoryLedger.Growth(last, s));
                if (sceneBase != null && sceneBase != last)
                {
                    var whole = MemoryLedger.Growth(sceneBase, s, 2 * GB);
                    if (whole.Count > 0) { lines.Add("Since this scene's first count:"); lines.AddRange(whole); }
                }
                foreach (var line in lines) { LastReport.Add(line); Debug.Log("[KerbalNews] " + (line.StartsWith("Memory") ? "" : "Memory: ") + line); }
                last = s;
                if (sceneBase == null) sceneBase = s;
                lastCensusAt = Time.realtimeSinceStartup;
            }
            catch (Exception e) { Debug.LogWarning("[KerbalNews] Memory report: " + e.Message); }
            counting = false;
        }

        const double SliceMs = 4;
        /// <summary>What each listing call cost in the last count ("list pictures 31000 in 80 ms; ...").</summary>
        public static string LastTiming { get; private set; }
        static double Note(System.Text.StringBuilder sb, string what, int count, double ms)
        {
            if (sb.Length > 0) sb.Append("; ");
            sb.Append(what).Append(' ').Append(count).Append(" in ").Append(ms.ToString("0")).Append(" ms");
            return ms;
        }

        static string SceneName()
        {
            switch (HighLogic.LoadedScene)
            {
                case GameScenes.FLIGHT: return "flight";
                case GameScenes.EDITOR: return "the editor";
                case GameScenes.SPACECENTER: return "the space centre";
                case GameScenes.TRACKSTATION: return "the tracking station";
                case GameScenes.MAINMENU: return "the main menu";
                case GameScenes.LOADING: return "the loading screen";
                default: return HighLogic.LoadedScene.ToString().ToLowerInvariant();
            }
        }

        static void Craft(MemSample s)
        {
            if (!HighLogic.LoadedSceneIsFlight || FlightGlobals.Vessels == null) return;
            foreach (var v in FlightGlobals.Vessels)
            {
                if (v == null) continue;
                s.Vessels++;
                if (v.loaded && v.parts != null) s.Parts += v.parts.Count;
            }
        }

        /// <summary>Which mod folder each picture and sound file was loaded from (the game keeps the file path of each).</summary>
        static void Owners()
        {
            if (mods == null)
            {
                mods = new List<string>();
                try
                {
                    foreach (var d in System.IO.Directory.GetDirectories(System.IO.Path.Combine(KSPUtil.ApplicationRootPath, "GameData")))
                        mods.Add(System.IO.Path.GetFileName(d));
                }
                catch (Exception) { }
            }
            var textures = CraftReader.Get(GameDatabase.Instance, "databaseTexture") as ICollection;
            var sounds = CraftReader.Get(GameDatabase.Instance, "databaseAudio") as ICollection;
            int total = (textures != null ? textures.Count : 0) + (sounds != null ? sounds.Count : 0);
            if (assetOwner != null && total == assetsMapped) return;
            assetOwner = new Dictionary<int, string>();
            assetsMapped = total;
            if (textures != null)
                foreach (var ti in textures)
                {
                    var tex = CraftReader.Get(ti, "texture") as UnityEngine.Object;
                    string name = CraftReader.Str(ti, "name");
                    if (tex != null && name != "") assetOwner[tex.GetInstanceID()] = Folder(name);
                }
            if (sounds != null)
                foreach (var a in sounds)
                {
                    var clip = a as UnityEngine.Object;
                    if (clip != null && !string.IsNullOrEmpty(clip.name)) assetOwner[clip.GetInstanceID()] = Folder(clip.name);
                }
        }

        static string Folder(string url) { int i = url.IndexOf('/'); return i > 0 ? url.Substring(0, i) : url; }

        static string OwnerOf(UnityEngine.Object o, string unnamed)
        {
            string owner;
            if (assetOwner != null && assetOwner.TryGetValue(o.GetInstanceID(), out owner)) return owner;
            return MemoryLedger.Owner(o.name, mods, unnamed);
        }
    }
}
