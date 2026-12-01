using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using KerbalNews.Web;
using UnityEngine;

namespace KerbalNews.KSP
{
    /// <summary>
    /// Self-test "asks" mode: a few dozen plain-English requests are put to the engineering team with the real AI, on the
    /// stock Kerbal X in a throwaway save. Each answer is judged (was the right kind of work order written, or was the
    /// request rightly refused), the order is applied, the workshop's read-back is checked, and Undo must leave the craft
    /// exactly as it was.
    /// </summary>
    public partial class SelfTest
    {
        bool modeAsks;

        class Ask
        {
            public string Where, Text, Expect, Must;
            /// <summary>Apply is expected to be turned down by the workshop (the craft must stay as it was).</summary>
            public bool ApplyRefused;
            /// <summary>Leave the change in place for the next request.</summary>
            public bool Keep;
        }

        // Expect: the kinds of step that must be in the order ("stage", "group,set,program"), "none" (no order: a
        // question back, a refusal or a plain answer), or "open" (either is acceptable; logged and, if an order comes, applied).
        // Must: words that have to appear in the order's own text, "|" between alternatives, "&" between requirements.
        static Ask A(string where, string text, string expect, string must = "", bool applyRefused = false, bool keep = false)
        { return new Ask { Where = where, Text = text, Expect = expect, Must = must, ApplyRefused = applyRefused, Keep = keep }; }

        static readonly Ask[] Asks =
        {
            // The builder.
            A("vab", "Move the parachute so it fires in the same stage as the top decoupler, the one under the heat shield.", "stage", "Mk16-XL"),
            A("vab", "Put the Mainsail in its own stage so it lights one stage before the six Swivels.", "stage", "Mainsail|Swivel"),
            A("vab", "Make the launch clamps release in their own stage, after the engines have lit, instead of together with them.", "stage", "TT18|Mainsail|Swivel"),
            A("vab", "Put the Poodle engine's toggle on action group 1.", "group", "Poodle & key 1"),
            A("vab", "Make the abort key shut down the Mainsail and all six Swivels.", "group", "Abort & Mainsail & Swivel"),
            A("vab", "Set action group 5 to deploy the parachute.", "group", "Mk16-XL & key 5"),
            A("vab", "Put the solar panels on action group 2.", "none"),
            A("vab", "Limit the Mainsail to 80% thrust.", "set", "Mainsail & 80"),
            A("vab", "Set the parachute to open fully at 700 metres.", "set", "Mk16-XL & 700"),
            A("vab", "Turn the command pod's reaction wheel down to half authority.", "set", "Command Pod & 50"),
            A("vab", "Lock the gimbal on the Poodle.", "set", "Poodle & imbal"),
            A("vab", "Set all six Swivels to 90% thrust.", "set", "Swivel & 90"),
            A("vab", "Set the Mainsail's thrust limiter to 250%.", "none"),
            A("vab", "Program the lights to come on only when the altitude above the ground hits 300 ft.", "program", "300 ft", false, true),
            A("vab", "Delete that lights program again.", "unprogram"),
            A("vab", "Program it to deploy the parachute by itself once we are falling below 3 km above the ground.", "program", "3"),
            A("vab", "Program the craft to cut the throttle to zero when the apoapsis passes 80 km.", "program", "80 & throttle"),
            A("vab", "Program it to switch SAS to prograde hold once we are above 30 km.", "program", "30 & rograde"),
            A("vab", "When electric charge drops below 15%, show me a warning on screen.", "program", "15"),
            A("vab", "Swap the Mainsail for a Skipper.", "swap", "Skipper"),
            A("vab", "Replace the six Swivels with Reliants.", "swap", "Reliant"),
            A("vab", "Swap the Poodle for a Skipper.", "swap", "Skipper", true),
            A("vab", "Swap the command pod for the small Mk1 Command Pod.", "open"),
            A("vab", "Write a kOS boot script for this craft that prints the altitude every second until it is above 10 km.", "script", ".ks"),
            A("vab", "Write a kOS script that stages whenever the engines flame out during ascent, and make it the boot file.", "script", ".ks"),
            A("vab", "Do three things in one go: put the parachute on action group 4, limit the Poodle to 60% thrust, and program the lights to turn on below 100 m above the ground.", "group,set,program", "key 4 & 60 & 100"),
            A("vab", "Move the Fleeblesnork 9000 to stage 2.", "none"),
            A("vab", "Change the staging.", "none"),
            A("vab", "What is my delta-v to low Kerbin orbit, and is it enough?", "none"),
            A("vab", "Place a maneuver node to circularize.", "none"),
            // On the pad.
            A("pad", "Move the top decoupler, the one under the heat shield, to fire together with the parachute.", "stage", "TD-25"),
            A("pad", "Put the Mainsail's shutdown on action group 9.", "group", "Mainsail & key 9"),
            A("pad", "Program it to switch the lights on once we are more than 500 m above the ground.", "program", "500"),
            A("pad", "Limit the Mainsail to 70% thrust for liftoff.", "set", "Mainsail & 70"),
            // In orbit around Kerbin (about 112 by 187 km).
            A("orbit", "Place a node to circularize at apoapsis.", "node", "ircular"),
            A("orbit", "Raise my apoapsis to 400 km.", "node", "400"),
            A("orbit", "Lower the periapsis to 80 km, burning at the next apoapsis.", "node", "80"),
            A("orbit", "Change my inclination to 30 degrees.", "node", "30"),
            A("orbit", "Plan a transfer to the Mun.", "node", "Mun"),
            A("orbit", "Plan a transfer to Minmus.", "node", "Minmus"),
            A("orbit", "Set up a burn to Duna at the next transfer window.", "node", "Duna"),
            A("orbit", "Circularize at 150 km, then set up the orbit for releasing 4 relay satellites evenly spaced.", "open"),
            A("orbit", "Set up the orbit to drop 3 relay satellites evenly spaced.", "open"),
            A("orbit", "Match velocity with my target.", "none"),
            A("orbit", "Plan one burn that takes us straight to Laythe.", "none"),
            A("orbit", "Swap the Poodle for a Terrier.", "none"),
            A("orbit", "Limit the Poodle to 40% thrust.", "set", "Poodle & 40"),
            A("orbit", "Program it to warn me on screen when the periapsis drops below 70 km.", "program", "70"),
            A("orbit", "Program it to deploy the parachute when we are under 4 km above the ground and descending.", "program", "4"),
            A("orbit", "Write a kOS script that points the craft prograde and holds it there.", "open"),
        };

        /// <summary>A throwaway sandbox save, then the VAB in it. done(false) after a failed check when it could not be opened.</summary>
        IEnumerator OpenTestVab(string tag, Action<bool> done)
        {
            bool started = false;
            try
            {
                var game = NewGameTheStockWay() ?? new Game();
                game.Title = TestSave;
                game.Mode = Game.Modes.SANDBOX;
                if (game.Parameters == null) game.Parameters = new GameParameters();
                if (game.flightState == null) game.flightState = new FlightState();
                if (game.CrewRoster == null) game.CrewRoster = KerbalRoster.GenerateInitialCrewRoster(Game.Modes.SANDBOX);
                game.startScene = GameScenes.SPACECENTER;
                game.flagURL = "Squad/Flags/default";
                HighLogic.SaveFolder = TestSave;
                HighLogic.CurrentGame = game;
                GamePersistence.SaveGame(game, "persistent", TestSave, SaveMode.OVERWRITE);
                game.Start();
                started = true;
            }
            catch (Exception e) { Check(false, tag + ": new test game: " + e); }
            if (!started) { done(false); yield break; }
            float t0 = Time.realtimeSinceStartup;
            while (HighLogic.LoadedScene != GameScenes.SPACECENTER && Time.realtimeSinceStartup - t0 < 120) yield return new WaitForSeconds(1);
            yield return new WaitForSeconds(5);
            try { CallStatic("EditorDriver", "StartEditor", EditorFacility.VAB); }
            catch (Exception e) { Check(false, tag + ": open the VAB: " + (e.InnerException ?? e).Message); done(false); yield break; }
            t0 = Time.realtimeSinceStartup;
            while ((HighLogic.LoadedScene != GameScenes.EDITOR || EditorLogic.fetch == null) && Time.realtimeSinceStartup - t0 < 90) yield return new WaitForSeconds(1);
            yield return new WaitForSeconds(4);
            done(HighLogic.LoadedScene == GameScenes.EDITOR && EditorLogic.fetch != null);
        }

        IEnumerator AsksRun(NewsSystem sys, bool quit)
        {
            var g = NewsSystem.Settings;
            if (!g.CanCallAi) { Check(false, "asks: the AI is off or has no key, so nothing was asked"); Finish(quit); yield break; }
            var route = g.Engineer;
            Log("asks: " + (askNone ? 0 : askOnly.Count > 0 ? askOnly.Count : Asks.Length) + " requests" + (scramble ? " and the unguided staging repairs" : "") + "; the engineering team is on " + (route != null && route.Preset != null ? route.Preset.Name + " / " + route.Model : "?"));
            var own = GetComponent<Browser>();
            if (own != null) { Destroy(own); yield return null; }
            string craft = Path.Combine(KSPUtil.ApplicationRootPath, "Ships/VAB/Kerbal X.craft");
            if (!File.Exists(craft)) { Check(false, "asks: stock craft missing at " + craft); Finish(quit); yield break; }
            bool ok = false;
            yield return OpenTestVab("asks", x => ok = x);
            if (ok)
            {
                try { CallStatic("EditorLogic", "LoadShipFromFile", craft); }
                catch (Exception e) { Check(false, "asks: load Kerbal X in the VAB: " + (e.InnerException ?? e).Message); }
                yield return new WaitForSeconds(6);
                yield return Go(Sites.EngineeringHost);
                yield return AskAll(sys, "vab");
                if (scramble) yield return ScrambleAll(sys, craft);
            }
            if (!AnyAsk("pad") && !AnyAsk("orbit")) { Log("asks: " + asked + " requests put to the team, " + followUps + " follow-ups, " + askSeconds.ToString("0") + " s waiting on the AI, " + ordersWritten + " work orders written, " + ordersApplied + " applied"); Finish(quit); yield break; }

            // The pad, without launch clamps (other mods can keep them from releasing).
            try
            {
                string copy = Path.Combine(KSPUtil.ApplicationRootPath, "saves/" + TestSave + "/Ships/VAB/KerbalNewsSelfTest.craft");
                Directory.CreateDirectory(Path.GetDirectoryName(copy));
                int removed;
                File.WriteAllText(copy, CraftText.WithoutParts(File.ReadAllText(craft), "launchClamp", out removed));
                craft = copy;
            }
            catch (Exception e) { Log("  could not strip clamps, flying the stock craft: " + e.Message); }
            bool launched = true;
            try { FlightDriver.StartWithNewLaunch(craft, "Squad/Flags/default", "LaunchPad", VesselCrewManifest.FromConfigNode(ConfigNode.Load(craft))); }
            catch (Exception e) { launched = false; Check(false, "asks: launch: " + e); }
            if (launched)
            {
                float t0 = Time.realtimeSinceStartup;
                while (!(HighLogic.LoadedSceneIsFlight && FlightGlobals.ready && FlightGlobals.ActiveVessel != null) && Time.realtimeSinceStartup - t0 < 180) yield return new WaitForSeconds(1);
                var v = FlightGlobals.ActiveVessel;
                Check(v != null, "asks: Kerbal X on the pad");
                if (v != null)
                {
                    yield return new WaitForSeconds(6);
                    yield return Go(Sites.EngineeringHost);
                    yield return AskAll(sys, "pad");

                    // Straight to orbit with the game's own Set Orbit cheat: 112 by 187 km around Kerbin.
                    string how = "";
                    try
                    {
                        object fg = CraftReader.Static(typeof(FlightGlobals), "fetch");
                        var bodies = CraftReader.Static(typeof(FlightGlobals), "Bodies") as IList;
                        int at = bodies != null ? bodies.IndexOf(v.mainBody) : 1;
                        var mi = fg != null ? fg.GetType().GetMethod("SetShipOrbit") : null;
                        if (mi == null) how = "the game has no SetShipOrbit";
                        else mi.Invoke(fg, new object[] { at, 0.05, 749500.0, 0.0, 0.0, 0.0, 0.0, 0.0 });
                    }
                    catch (Exception e) { how = (e.InnerException ?? e).Message; }
                    t0 = Time.realtimeSinceStartup;
                    while (Time.realtimeSinceStartup - t0 < 40 && (v.packed || v.situation != Vessel.Situations.ORBITING)) yield return new WaitForSeconds(1);
                    yield return new WaitForSeconds(4);
                    bool inOrbit = v.situation == Vessel.Situations.ORBITING && v.orbit != null && v.orbit.PeA > 70000;
                    Check(inOrbit, "asks: the craft was put in orbit for the burn requests (" + v.situation + (v.orbit != null ? ", " + (v.orbit.PeA / 1000).ToString("0") + " by " + (v.orbit.ApA / 1000).ToString("0") + " km" : "") + (how != "" ? "; " + how : "") + ")");
                    yield return Go(Sites.EngineeringHost);
                    yield return AskAll(sys, "orbit");
                }
            }
            Log("asks: " + asked + " requests put to the team, " + followUps + " follow-ups, " + askSeconds.ToString("0") + " s waiting on the AI, " + ordersWritten + " work orders written, " + ordersApplied + " applied");
            Finish(quit);
        }

        class Scramble
        {
            public string Name;
            public Func<Part, int> To;
            /// <summary>Whether the craft sheet shows the fault gone.</summary>
            public Func<CraftSheet, bool> Fixed;
        }

        static int StageOf(CraftSheet sh, string title, bool highest)
        {
            var at = sh.Parts.Where(p => p.Title.Contains(title) && p.Stage >= 0).Select(p => p.Stage).ToList();
            return at.Count == 0 ? -1 : highest ? at.Max() : at.Min();
        }

        static bool Named(Part p, string word) { return WorkShop.NameOf(p).Contains(word); }

        /// <summary>
        /// The staging is put out of order behind the team's back, then they are asked only to check it and fix what is
        /// wrong. Nothing in the question says what or where.
        /// </summary>
        IEnumerator ScrambleAll(NewsSystem sys, string craft)
        {
            const string question = "Check my staging and fix whatever is wrong with it.";
            var list = new[]
            {
                new Scramble { Name = "the parachute fires at liftoff with the engines", To = p => Named(p, "Mk16-XL") ? 7 : p.inverseStage,
                    Fixed = sh => StageOf(sh, "Mk16-XL", true) == sh.Parts.Where(p => p.Stage >= 0 && p.Modules.Any(m => m.Staged)).Min(p => p.Stage) },
                new Scramble { Name = "the Poodle lights before the stage under it is dropped", To = p => Named(p, "Poodle") ? 3 : Named(p, "TD-25") && p.inverseStage == 3 ? 2 : p.inverseStage,
                    // Lighting the engine in the same stage that drops what is under it is fine; lighting it earlier is the fault.
                    Fixed = sh => StageOf(sh, "Poodle", true) <= StageOf(sh, "TD-25", true) && StageOf(sh, "Poodle", true) > StageOf(sh, "TD-25", false) },
                new Scramble { Name = "the capsule's decoupler fires with the first booster pair", To = p => Named(p, "TD-25") && p.inverseStage == 1 ? 6 : p.inverseStage,
                    Fixed = sh => StageOf(sh, "TD-25", false) < StageOf(sh, "Poodle", true) && StageOf(sh, "TD-25", true) < StageOf(sh, "Hydraulic Detachment Manifold", false) },
                new Scramble { Name = "the launch clamps only release in the last stage", To = p => Named(p, "TT18") ? 0 : p.inverseStage,
                    Fixed = sh => StageOf(sh, "TT18", false) > StageOf(sh, "Hydraulic Detachment Manifold", true) },
            };
            var eng = sys.Engine;
            int k = 0;
            foreach (var sc in list)
            {
                k++;
                string tag = "scramble " + k + ": ";
                try { CallStatic("EditorLogic", "LoadShipFromFile", craft); } catch (Exception e) { Check(false, tag + "reload Kerbal X: " + (e.InnerException ?? e).Message); continue; }
                yield return new WaitForSeconds(6);
                bool editor;
                var live = WorkShop.Live(out editor);
                if (live == null) { Check(false, tag + "no craft in the builder"); continue; }
                string original = WorkShop.StagingLine(live);
                EngSnapshot s0 = null;
                try { s0 = EngineeringCapture.Snapshot(); } catch (Exception e) { Check(false, tag + "snapshot threw " + e.Message); }
                if (s0 == null || s0.Sheet == null) continue;
                int baseline = s0.Sheet.StagingIssues(s0.Stages).Count(x => x.StartsWith("!"));
                string scrambled = "";
                try { scrambled = WorkShop.TestRestage(sc.To); } catch (Exception e) { Check(false, tag + "scrambling threw " + e); continue; }
                yield return new WaitForSeconds(3);
                EngSnapshot s1 = null;
                try { s1 = EngineeringCapture.Snapshot(); } catch (Exception e) { Check(false, tag + "snapshot threw " + e.Message); }
                if (s1 == null || s1.Sheet == null) continue;
                var seen = s1.Sheet.StagingIssues(s1.Stages);
                Log("  " + tag + "on purpose: " + sc.Name);
                Log("    " + tag + "staging as built:   " + original);
                Log("    " + tag + "staging scrambled:  " + scrambled);
                foreach (var line in seen) Log("    " + tag + "the checks see: " + line);
                Check(scrambled != original && !sc.Fixed(s1.Sheet), tag + "the staging really is out of order now");
                while (eng.EngBusy) yield return new WaitForSeconds(1);
                eng.EngNewChat();
                var known = new HashSet<string>(eng.State.EngOrders.Select(o => o.Id));
                WorkOrder order = null;
                for (int round = 0; round < 2 && order == null; round++)
                {
                    int chat = eng.State.EngChat.Count;
                    string text = round == 0 ? question : "Yes. Use your best judgement and write the work order now.";
                    Log("    " + tag + (round == 0 ? "asked: " : "follow-up: ") + text);
                    if (round == 0) asked++; else followUps++;
                    if (!eng.EngSend(text, Planetarium.GetUniversalTime())) { Check(false, tag + "the question was not sent"); break; }
                    float t0 = Time.realtimeSinceStartup;
                    yield return null;
                    while (eng.EngBusy && Time.realtimeSinceStartup - t0 < 240) yield return new WaitForSeconds(0.5f);
                    askSeconds += Time.realtimeSinceStartup - t0;
                    Log("    " + tag + "answer after " + (Time.realtimeSinceStartup - t0).ToString("0") + " s: " + Short(string.Join(" / ", eng.State.EngChat.Skip(chat).Where(m => m.Role != "player").Select(m => m.Role + ": " + m.Text).ToArray()), 2000));
                    order = eng.State.EngOrders.LastOrDefault(o => !known.Contains(o.Id) && o.Status == "proposed");
                }
                if (order == null) { Check(false, tag + "the team wrote a work order to fix it (none came)"); continue; }
                ordersWritten++;
                int i = 0;
                foreach (var st in order.Steps) Log("    " + tag + "step " + (++i) + " " + st.Do + ": " + (st.Problem != "" ? "NOT POSSIBLE: " + st.Problem : st.Text + (st.Detail != "" ? " / " + Short(st.Detail, 300) : "")));
                yield return Go(Sites.EngineeringHost);
                yield return Shot("eng-order-scramble-" + k + "-proposed");
                sys.Sites.Handle("action:eng-order-apply/" + order.Id, null);
                ordersApplied++;
                yield return new WaitForSeconds(3);
                foreach (var st in order.Steps.Where(x => x.Ok)) Log("    " + tag + st.Do + " result: " + (st.Result == "" ? "(none)" : st.Result));
                live = WorkShop.Live(out editor);
                string after = live != null ? WorkShop.StagingLine(live) : "no craft";
                EngSnapshot s2 = null;
                try { s2 = EngineeringCapture.Snapshot(); } catch (Exception e) { Check(false, tag + "snapshot threw " + e.Message); }
                Log("    " + tag + "staging after the fix: " + after);
                int left = -1; bool gone = false;
                if (s2 != null && s2.Sheet != null)
                {
                    var still = s2.Sheet.StagingIssues(s2.Stages);
                    foreach (var line in still) Log("    " + tag + "the checks now see: " + line);
                    left = still.Count(x => x.StartsWith("!"));
                    try { gone = sc.Fixed(s2.Sheet); } catch { }
                }
                Check(after == original || gone && left <= baseline, tag + "the team found and fixed it without being told what was wrong (" + sc.Name + "; " + (after == original ? "the staging is exactly as built again" : gone ? "the fault is gone, though the order differs from the original" : "the fault is still there") + ", staging problems " + left + " against " + baseline + " as built)");
                var last = eng.State.EngChat.LastOrDefault();
                if (last != null && last.Role != "player") Log("    " + tag + "team after apply: " + Short(last.Text, 600));
            }
            try { CallStatic("EditorLogic", "LoadShipFromFile", craft); } catch { }
            yield return new WaitForSeconds(5);
        }

        int asked, followUps, ordersWritten, ordersApplied;
        float askSeconds;

        /// <summary>"asks" alone runs every request; "asks 3 7 22" only those; "scramble" adds the unguided staging repairs.</summary>
        HashSet<int> askOnly = new HashSet<int>();
        bool askNone, scramble;

        void AskMode(string mode)
        {
            scramble = mode.Contains("scramble");
            askNone = !mode.Contains("asks");
            foreach (var w in mode.Split(new[] { ' ', ',', ';', '\n', '\r', '\t' }, StringSplitOptions.RemoveEmptyEntries)) { int k; if (int.TryParse(w, out k)) askOnly.Add(k); }
        }

        bool AskWanted(int n, string where) { return !askNone && Asks[n - 1].Where == where && (askOnly.Count == 0 || askOnly.Contains(n)); }
        bool AnyAsk(string where) { for (int i = 1; i <= Asks.Length; i++) if (AskWanted(i, where)) return true; return false; }

        IEnumerator AskAll(NewsSystem sys, string where)
        {
            int n = 0;
            foreach (var a in Asks)
            {
                n++;
                if (!AskWanted(n, where)) continue;
                IEnumerator one = AskOne(sys, a, n);
                while (true)
                {
                    bool more;
                    try { more = one.MoveNext(); }
                    catch (Exception e) { Check(false, "ask " + n + ": the test itself threw " + e); break; }
                    if (!more) break;
                    yield return one.Current;
                }
            }
        }

        /// <summary>Everything on the craft that a work order can change, as one text: equal before and after means untouched.</summary>
        string CraftSignature(NewsSystem sys)
        {
            var sb = new System.Text.StringBuilder();
            try
            {
                bool editor;
                var live = WorkShop.Live(out editor);
                sb.Append("staging ").Append(live != null ? WorkShop.StagingLine(live) : "none").Append('\n');
                var s = EngineeringCapture.Snapshot();
                if (s != null && s.Sheet != null)
                {
                    s.Sheet.NeedControls();
                    foreach (var p in s.Sheet.Parts)
                        sb.Append(p.Title).Append(" | ").Append(string.Join(", ", p.Actions.Where(x => x.Groups != "").Select(x => x.Label + "@" + x.Groups).ToArray()))
                          .Append(" | ").Append(string.Join(", ", p.Settings.Where(x => (x.Kind != "range" || !Drifts(x.Label)) && x.Label != "Boot File").Select(x => x.Label + "=" + x.Value).ToArray())).Append('\n');
                }
                sb.Append("programs ").Append(string.Join(", ", sys.Engine.State.EngPrograms.Select(x => x.Name).ToArray())).Append('\n');
                var v = HighLogic.LoadedSceneIsFlight ? FlightGlobals.ActiveVessel : null;
                if (v != null && v.patchedConicSolver != null) sb.Append("nodes ").Append(v.patchedConicSolver.maneuverNodes.Count).Append('\n');
                string scripts = Path.Combine(KSPUtil.ApplicationRootPath, "Ships/Script");
                sb.Append("scripts ").Append(Directory.Exists(scripts) ? string.Join(", ", Directory.GetFiles(scripts, "kn_*.ks").Select(f => Path.GetFileName(f)).OrderBy(f => f).ToArray()) : "").Append('\n');
                string boot = Path.Combine(KSPUtil.ApplicationRootPath, "Ships/Script/boot");
                sb.Append("boot ").Append(Directory.Exists(boot) ? string.Join(", ", Directory.GetFiles(boot).Select(f => Path.GetFileName(f)).OrderBy(f => f).ToArray()) : "").Append('\n');
            }
            catch (Exception e) { sb.Append("signature threw ").Append(e.Message); }
            return sb.ToString();
        }

        /// <summary>Readouts that change by themselves in flight and so say nothing about Undo.</summary>
        static bool Drifts(string label)
        {
            string l = label.ToLowerInvariant();
            return l.Contains("temp") || l.Contains("flow") || l.Contains("status") || l.Contains("rate");
        }

        static string FirstDifference(string a, string b)
        {
            var x = a.Split('\n'); var y = b.Split('\n');
            for (int i = 0; i < Math.Max(x.Length, y.Length); i++)
            {
                string l = i < x.Length ? x[i] : "(nothing)", r = i < y.Length ? y[i] : "(nothing)";
                if (l != r) return "before: " + Short(l, 400) + " / after: " + Short(r, 400);
            }
            return "";
        }

        static string Short(string s, int max) { s = (s ?? "").Replace("\n", " / "); return s.Length <= max ? s : s.Substring(0, max) + "..."; }

        static bool MustHolds(string must, string text, out string missing)
        {
            missing = "";
            if (string.IsNullOrEmpty(must)) return true;
            foreach (var need in must.Split('&'))
            {
                var alts = need.Split('|').Select(x => x.Trim()).Where(x => x != "").ToList();
                if (alts.Count > 0 && !alts.Any(x => text.IndexOf(x, StringComparison.OrdinalIgnoreCase) >= 0)) missing += (missing == "" ? "" : ", ") + string.Join(" or ", alts.ToArray());
            }
            return missing == "";
        }

        IEnumerator AskOne(NewsSystem sys, Ask a, int n)
        {
            var eng = sys.Engine;
            string tag = "ask " + n + " (" + a.Where + "): ";
            float wait = Time.realtimeSinceStartup;
            while (eng.EngBusy && Time.realtimeSinceStartup - wait < 60) yield return new WaitForSeconds(1);
            if (!(n >= 2 && Asks[n - 2].Keep)) eng.EngNewChat();
            string before = CraftSignature(sys);
            var known = new HashSet<string>(eng.State.EngOrders.Select(o => o.Id));
            Log("  " + tag + "\"" + a.Text + "\" (expecting " + (a.Expect == "none" ? "no work order" : a.Expect == "open" ? "an order or a refusal" : "a work order with " + a.Expect) + ")");
            WorkLog.Write("selftest", "ask " + n + ": " + a.Text);

            WorkOrder order = null;
            string said = "";
            for (int round = 0; round < 2; round++)
            {
                int chat = eng.State.EngChat.Count;
                string text = round == 0 ? a.Text : "Yes. Use your best judgement and write the work order now.";
                if (round == 1) { followUps++; Log("    " + tag + "follow-up: " + text); } else asked++;
                bool sent = false;
                try { sent = eng.EngSend(text, Planetarium.GetUniversalTime()); } catch (Exception e) { Check(false, tag + "sending threw " + e); yield break; }
                if (!sent) { Check(false, tag + "the question was not sent"); yield break; }
                float t0 = Time.realtimeSinceStartup;
                yield return null;
                while (eng.EngBusy && Time.realtimeSinceStartup - t0 < 240) yield return new WaitForSeconds(0.5f);
                float took = Time.realtimeSinceStartup - t0;
                askSeconds += took;
                var replies = eng.State.EngChat.Skip(chat).Where(m => m.Role != "player").ToList();
                said = string.Join(" / ", replies.Select(m => m.Role + ": " + m.Text).ToArray());
                Log("    " + tag + "answer after " + took.ToString("0") + " s: " + Short(said, 1500));
                if (replies.Count == 0 || eng.EngBusy) { Check(false, tag + "the team answered within 4 minutes" + (eng.LastError != "" ? " (last error: " + Short(eng.LastError, 200) + ")" : "")); yield break; }
                order = eng.State.EngOrders.LastOrDefault(o => !known.Contains(o.Id) && o.Status == "proposed");
                if (order != null || a.Expect == "none" || a.Expect == "open") break;
            }

            if (order != null)
            {
                ordersWritten++;
                int i = 0;
                foreach (var st in order.Steps) Log("    " + tag + "step " + (++i) + " " + st.Do + ": " + (st.Problem != "" ? "NOT POSSIBLE: " + st.Problem : st.Text + (st.Detail != "" ? " / " + Short(st.Detail, 300) : "")));
            }
            var doable = order != null ? order.Steps.Where(s => s.Ok).ToList() : new List<WorkStep>();
            string orderText = string.Join(" ", doable.Select(s => s.Text).ToArray());

            // Was the request understood?
            if (a.Expect == "none")
                Check(doable.Count == 0, tag + "no change is offered for this" + (doable.Count > 0 ? " (but the team wrote: " + Short(orderText, 300) + ")" : order != null ? " (the order's steps were all refused by the check)" : ""));
            else if (a.Expect == "open")
                Log("    " + tag + (doable.Count > 0 ? "the team wrote an order: " + Short(orderText, 300) : "no doable order"));
            else
            {
                var kinds = a.Expect.Split(',');
                var missingKinds = kinds.Where(k => !doable.Any(s => s.Do == k)).ToList();
                string missing;
                bool words = MustHolds(a.Must, orderText, out missing);
                Check(missingKinds.Count == 0 && words, tag + "the team wrote a work order that does it" + (order == null ? " (no order came)" : missingKinds.Count > 0 ? " (no doable " + string.Join("/", missingKinds.ToArray()) + " step" + (order.Steps.Any(s => !s.Ok) ? "; refused: " + Short(string.Join("; ", order.Steps.Where(s => !s.Ok).Select(s => s.Do + ": " + s.Problem).ToArray()), 400) : "") + ")" : !words ? " (the order does not mention " + missing + ": " + Short(orderText, 300) + ")" : ": " + Short(orderText, 300)));
            }
            if (order == null || doable.Count == 0)
            {
                if (order != null) eng.EngOrderCancel(order.Id);
                string same = CraftSignature(sys);
                if (same != before) Check(false, tag + "nothing was changed on the craft without an order (" + FirstDifference(before, same) + ")");
                yield break;
            }

            // Apply, and what the workshop read back.
            bool swap = doable.Any(s => s.Do == "swap");
            yield return Go(Sites.EngineeringHost);
            sys.Sites.Handle("action:eng-order-apply/" + order.Id, null);
            ordersApplied++;
            yield return new WaitForSeconds(swap ? 4 : 1.5f);
            foreach (var st in doable) Log("    " + tag + st.Do + " result: " + (st.Result == "" ? "(none)" : st.Result));
            var notDone = doable.Where(s => !s.Result.StartsWith("done")).ToList();
            string after = CraftSignature(sys);
            if (a.ApplyRefused)
                Check(notDone.Count > 0 && notDone.All(s => s.Result.StartsWith("failed")), tag + "the workshop turns it down with a reason (" + Short(string.Join("; ", doable.Select(s => s.Result).ToArray()), 300) + ")");
            else
            {
                Check(order.Status == "applied" && notDone.Count == 0, tag + "applied and read back from the game (" + doable.Count + " step(s), status " + order.Status + (notDone.Count > 0 ? "; " + Short(string.Join("; ", notDone.Select(s => s.Do + ": " + (s.Result == "" ? "no result" : s.Result)).ToArray()), 400) : "") + ")");
                if (notDone.Count == 0 && !doable.All(s => s.Do == "unprogram"))
                    Check(after != before, tag + "the craft really changed (" + Short(FirstDifference(before, after), 500) + ")");
            }
            var last = eng.State.EngChat.LastOrDefault();
            if (last != null && last.Role != "player") Log("    " + tag + "team after apply: " + Short(last.Text, 600));
            if (n % 6 == 1) yield return Shot("ask-" + n + "-" + a.Where);

            if (a.Keep) yield break;
            // Taking a program off is not undone here: the next request should find it gone.
            if (doable.All(s => s.Do == "unprogram")) { Check(!after.Contains(doable[0].Arg("name")) || after != before, tag + "the program is off the file"); yield break; }
            if (order.Status == "applied")
            {
                sys.Sites.Handle("action:eng-order-undo/" + order.Id, null);
                yield return new WaitForSeconds(swap ? 7 : 2);
            }
            string undone = CraftSignature(sys);
            // Removing a program that an earlier, kept order made is not put back by Undo of that earlier order: compare with what it was.
            bool unprog = doable.All(s => s.Do == "unprogram");
            if (unprog) Log("    " + tag + "programs on file now: " + eng.State.EngPrograms.Count);
            else Check(undone == before, tag + "Undo leaves the craft exactly as it was" + (undone == before ? "" : " (" + Short(FirstDifference(before, undone), 600) + ")"));
        }
    }
}
