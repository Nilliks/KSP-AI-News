using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace KerbalNews
{
    /// <summary>
    /// Maneuver nodes on a work order. The team picks a kind of burn and when; the numbers are worked out in the game by
    /// MechJeb's Maneuver Planner when the director presses Apply, so the team never does orbital arithmetic in its head.
    /// Here the request is checked for sense and put in plain words.
    /// </summary>
    public static class WorkNodes
    {
        /// <summary>Kinds of burn: key, MechJeb's operation class, plain words, then other names the team may use.</summary>
        public static readonly string[][] Types =
        {
            new[] { "circularize", "OperationCircularize", "circularize", "circularise", "circular" },
            new[] { "apoapsis", "OperationApoapsis", "change the apoapsis", "ap", "raiseapoapsis", "lowerapoapsis" },
            new[] { "periapsis", "OperationPeriapsis", "change the periapsis", "pe", "raiseperiapsis", "lowerperiapsis" },
            new[] { "ellipticize", "OperationEllipticize", "change both apoapsis and periapsis", "both", "apandpe" },
            new[] { "inclination", "OperationInclination", "change the inclination", "inc" },
            new[] { "plane", "OperationPlane", "match planes with the target", "matchplanes", "matchplane" },
            new[] { "transfer", "OperationGeneric", "transfer to the target", "hohmann", "intercept", "rendezvous", "goto" },
            new[] { "course", "OperationCourseCorrection", "fine-tune the closest approach to the target", "coursecorrection", "correction", "finetune" },
            new[] { "return", "OperationMoonReturn", "return from this moon", "moonreturn" },
            new[] { "resonant", "OperationResonantOrbit", "go to a resonant orbit", "resonance", "resonantorbit" },
            new[] { "relays", "OperationResonantOrbit", "set up the orbit for dropping relay satellites", "constellation", "relay", "relaynetwork" },
            new[] { "semimajor", "OperationSemiMajor", "change the semi-major axis", "sma" },
            new[] { "matchvelocity", "OperationKillRelVel", "match velocity with the target", "killrelvel", "matchspeed", "matchvelocities" },
        };
        /// <summary>When to burn: key, plain words, then other names.</summary>
        static readonly string[][] Times =
        {
            new[] { "best", "at the best time", "computed", "optimal", "optimum", "window", "nextwindow", "auto" },
            new[] { "apoapsis", "at the next apoapsis", "ap", "nextapoapsis" },
            new[] { "periapsis", "at the next periapsis", "pe", "nextperiapsis" },
            new[] { "now", "after a fixed time", "in", "fromnow", "asap" },
            new[] { "altitude", "at a set altitude", "ataltitude" },
            new[] { "an", "at the ascending node", "ascending", "ascendingnode" },
            new[] { "dn", "at the descending node", "descending", "descendingnode" },
            new[] { "nearestnode", "at the nearest ascending or descending node", "nearest", "nearestad", "node" },
            new[] { "highestnode", "at the cheaper (higher) of the two nodes", "highest", "cheapest", "highestad" },
            new[] { "closest", "at closest approach to the target", "closestapproach", "ca" },
        };
        static readonly Dictionary<string, string> DefaultTime = new Dictionary<string, string>
        {
            { "circularize", "apoapsis" }, { "apoapsis", "periapsis" }, { "periapsis", "apoapsis" }, { "ellipticize", "now" }, { "inclination", "nearestnode" }, { "plane", "nearestnode" },
            { "transfer", "best" }, { "course", "best" }, { "return", "best" }, { "resonant", "periapsis" }, { "relays", "now" }, { "semimajor", "apoapsis" }, { "matchvelocity", "closest" },
        };

        static string Norm(string s) { return (s ?? "").Trim().ToLowerInvariant().Replace(" ", "").Replace("_", "").Replace("-", ""); }
        static string Key(string[][] table, string said) { string w = Norm(said); foreach (var r in table) if (r[0] == w || r.Skip(2).Any(x => Norm(x) == w)) return r[0]; return ""; }
        public static string OperationClass(string type) { var r = Types.FirstOrDefault(x => x[0] == type); return r != null ? r[1] : ""; }
        static string Km(double m) { return Math.Abs(m) >= 10000 ? (m / 1000).ToString("#,0.#", CultureInfo.InvariantCulture) + " km" : m.ToString("#,0", CultureInfo.InvariantCulture) + " m"; }

        /// <summary>A length the team wrote: metres as a bare number, or with a unit ("250km", or "unit": "km").</summary>
        static bool Length(WorkStep step, string key, out double metres)
        {
            metres = 0;
            string raw = step.Arg(key);
            if (raw == "") return false;
            return Programs.Quantity(raw, step.Arg("unit"), out metres);
        }

        public static void Check(WorkStep step, EngSnapshot snap)
        {
            string type = Key(Types, step.Arg("type"));
            step.Text = "Place a maneuver node";
            if (type == "") { step.Problem = "\"" + step.Arg("type") + "\" is not a kind of burn the workshop plans (use " + string.Join(", ", Types.Select(t => t[0]).ToArray()) + ")"; return; }
            step.Args["type"] = type;
            string words = Types.First(t => t[0] == type)[2];
            step.Text = "Place a maneuver node: " + words;
            if (snap == null || !(snap.Scene == "flight" || snap.Scene == "map")) { step.Problem = "maneuver nodes can only be placed in flight"; return; }
            if (!snap.HasOrbit) { step.Problem = "the craft is not on an orbit or trajectory yet (it is " + snap.Situation + ")"; return; }
            if (!snap.Modules.Keys.Any(k => k.StartsWith("MechJeb"))) { step.Problem = "this craft has no MechJeb unit, and the workshop plans its nodes with MechJeb's Maneuver Planner"; return; }

            string at = step.Arg("at") == "" ? DefaultTime[type] : Key(Times, step.Arg("at"));
            if (at == "") { step.Problem = "\"" + step.Arg("at") + "\" is not a time the planner knows (use " + string.Join(", ", Times.Select(t => t[0]).ToArray()) + ")"; return; }
            double lead = 0;
            if (at == "now")
            {
                if (step.Arg("in") != "" && !Programs.Quantity(step.Arg("in"), "", out lead)) { step.Problem = "\"" + step.Arg("in") + "\" is not a time (seconds, or 5min)"; return; }
                if (lead < 0) lead = 0;
                step.Args["lead"] = lead.ToString("R", CultureInfo.InvariantCulture);
            }
            double atAlt = 0;
            if (at == "altitude")
            {
                if (!Length(step, "ataltitude", out atAlt)) { step.Problem = "burning at a set altitude needs \"ataltitude\""; return; }
                if (atAlt < snap.PeA - 1 || atAlt > snap.ApA + 1 && snap.Eccentricity < 1) { step.Problem = "the orbit never passes " + Km(atAlt) + " (it runs from " + Km(snap.PeA) + " to " + Km(snap.ApA) + ")"; return; }
                step.Args["ataltitude"] = atAlt.ToString("R", CultureInfo.InvariantCulture);
            }
            step.Args["at"] = at;
            string when = at == "now" ? (lead < 1 ? "as soon as possible" : "in " + EngMath.Dur(lead)) : at == "altitude" ? "when passing " + Km(atAlt) : Times.First(t => t[0] == at)[1];

            string target = step.Arg("target").Trim();
            bool needsTarget = type == "plane" || type == "transfer" || type == "course" || type == "matchvelocity";
            if (needsTarget && target == "" && snap.Target == "") { step.Problem = "no target was named and none is set in the game"; return; }
            if (target != "")
            {
                var body = snap.Bodies.FirstOrDefault(b => string.Equals(b.Name, target, StringComparison.OrdinalIgnoreCase));
                if (body != null)
                {
                    step.Args["target"] = body.Name; target = body.Name;
                    if (body.Name == snap.Body) { step.Problem = "the craft is already at " + body.Name; return; }
                    var here = snap.Bodies.FirstOrDefault(b => b.Name == snap.Body);
                    if (type == "transfer")
                    {
                        // Around the same parent: an ordinary transfer. One level up: an interplanetary ejection. Anything else is two burns away.
                        if (body.Parent == snap.Body) step.Args["op"] = "OperationGeneric";
                        else if (here != null && body.Parent == here.Parent && !here.IsStar) step.Args["op"] = "OperationInterplanetaryTransfer";
                        else if (here != null && here.Parent == body.Name) { step.Problem = "to go back to " + body.Name + " from its moon use {\"type\": \"return\"}"; return; }
                        else { step.Problem = body.Name + " cannot be reached with one burn from an orbit of " + snap.Body + ": leave " + snap.Body + " first"; return; }
                    }
                }
                // Anything else is taken as a vessel's name and looked up when the order is applied.
            }
            else target = snap.Target;

            string detail = "";
            double a, b2;
            switch (type)
            {
                case "apoapsis":
                case "periapsis":
                    if (!Length(step, "altitude", out a)) { step.Problem = "the new " + type + " altitude is missing (\"altitude\", in metres or with km)"; return; }
                    if (type == "periapsis" && snap.BodyAtmosphere > 0 && a < snap.BodyAtmosphere) detail = " That periapsis is inside " + snap.Body + "'s atmosphere (top at " + Km(snap.BodyAtmosphere) + ").";
                    if (type == "periapsis" && a < 0) detail = " That periapsis is below the surface.";
                    if (snap.BodySoi > 0 && a + snap.BodyRadius > snap.BodySoi) { step.Problem = Km(a) + " is outside " + snap.Body + "'s sphere of influence"; return; }
                    step.Args["altitude"] = a.ToString("R", CultureInfo.InvariantCulture);
                    step.Text = "Place a maneuver node: " + (a > (type == "apoapsis" ? snap.ApA : snap.PeA) ? "raise" : "lower") + " the " + type + " to " + Km(a) + " (now " + Km(type == "apoapsis" ? snap.ApA : snap.PeA) + "), burning " + when;
                    break;
                case "ellipticize":
                    if (!Length(step, "ap", out a) || !Length(step, "pe", out b2)) { step.Problem = "both \"ap\" and \"pe\" altitudes are needed"; return; }
                    if (b2 > a) { double t = a; a = b2; b2 = t; }
                    step.Args["ap"] = a.ToString("R", CultureInfo.InvariantCulture); step.Args["pe"] = b2.ToString("R", CultureInfo.InvariantCulture);
                    step.Text = "Place a maneuver node: change the orbit to " + Km(b2) + " by " + Km(a) + " (now " + Km(snap.PeA) + " by " + Km(snap.ApA) + "), burning " + when;
                    break;
                case "inclination":
                    if (!double.TryParse(step.Arg("inclination").Replace("°", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out a) || a < -180 || a > 180) { step.Problem = "the new inclination in degrees is missing (\"inclination\")"; return; }
                    step.Args["inclination"] = a.ToString("R", CultureInfo.InvariantCulture);
                    step.Text = "Place a maneuver node: change the inclination to " + a.ToString("0.#", CultureInfo.InvariantCulture) + "° (now " + snap.Inclination.ToString("0.#", CultureInfo.InvariantCulture) + "°), burning " + when;
                    break;
                case "semimajor":
                    if (!Length(step, "sma", out a) || a <= snap.BodyRadius) { step.Problem = "the new semi-major axis is missing or inside the planet (\"sma\", from the planet's centre)"; return; }
                    step.Args["sma"] = a.ToString("R", CultureInfo.InvariantCulture);
                    step.Text = "Place a maneuver node: change the semi-major axis to " + Km(a) + ", burning " + when;
                    break;
                case "return":
                    if (!Length(step, "altitude", out a)) a = 100000;
                    step.Args["altitude"] = a.ToString("R", CultureInfo.InvariantCulture);
                    var moon = snap.Bodies.FirstOrDefault(x => x.Name == snap.Body);
                    var parent = moon != null ? snap.Bodies.FirstOrDefault(x => x.Name == moon.Parent) : null;
                    if (moon == null || parent == null || parent.IsStar) { step.Problem = snap.Body + " is not a moon, so there is nothing to return to with this burn"; return; }
                    step.Text = "Place a maneuver node: leave " + snap.Body + " for a " + Km(a) + " periapsis at " + parent.Name;
                    break;
                case "resonant":
                case "relays":
                {
                    int num = step.Int("num", 0), den = step.Int("den", 0), count = step.Int("count", 0);
                    if (type == "relays")
                    {
                        if (count < 2 || count > 12) { step.Problem = "the number of satellites (\"count\", 2 to 12) is missing"; return; }
                        bool down = Norm(step.Arg("dive")) == "down" || Norm(step.Arg("dive")) == "low";
                        num = down ? count - 1 : count + 1; den = count;
                        double circ = WorkOrders.CircularAt;
                        if (circ == -2) { step.Problem = "an earlier burn in this order changes the orbit, and it is not a circularize: put the circularize step directly before this one"; return; }
                        if (circ < 0 && snap.Eccentricity > 0.02) { step.Problem = "the carrier's orbit is not circular yet (" + Km(snap.PeA) + " by " + Km(snap.ApA) + "): put a circularize step first, at the altitude the relays should sit at"; return; }
                        double rr = circ >= 0 ? snap.BodyRadius + circ : snap.Sma > 0 ? snap.Sma : snap.BodyRadius + snap.ApA;
                        // Diving down from a low orbit would take the carrier into the air or the ground: go up instead.
                        if (down && 2 * rr * Math.Pow((count - 1.0) / count, 2.0 / 3.0) - rr - snap.BodyRadius < snap.BodyAtmosphere + 5000)
                        {
                            down = false; num = count + 1; step.Args["dive"] = "up";
                            detail = " (Diving down from this altitude would take the carrier too close to " + snap.Body + ", so it goes up instead.)";
                        }
                        detail += " " + RelayPlan(snap, count, down, circ >= 0 ? snap.BodyRadius + circ : 0);
                    }
                    if (num < 1 || den < 1 || num > 40 || den > 40 || num == den) { step.Problem = "a resonant orbit needs two different whole numbers, \"num\" and \"den\" (the new period is num/den of the current one)"; return; }
                    step.Args["num"] = num.ToString(); step.Args["den"] = den.ToString();
                    double period = snap.Period * num / den;
                    step.Text = "Place a maneuver node: go to a " + num + "/" + den + " resonant orbit (period " + EngMath.Dur(period) + ", now " + EngMath.Dur(snap.Period) + "), burning " + when;
                    break;
                }
                case "transfer":
                    step.Text = "Place a maneuver node: transfer to " + target + ", burning " + (at == "best" ? "at the next transfer window" : when);
                    if (step.Yes("capture")) detail = " A second node for the capture burn is planned as well.";
                    if (step.Arg("op") == "OperationInterplanetaryTransfer") detail += " This is the ejection burn only; plan the course correction and capture once the craft is on its way.";
                    break;
                case "course":
                    if (Length(step, "pe", out a)) step.Args["pe"] = a.ToString("R", CultureInfo.InvariantCulture);
                    step.Text = "Place a maneuver node: fine-tune the approach to " + target + (step.Arg("pe") != "" ? " for a " + Km(a) + " periapsis there" : "");
                    break;
                case "plane": step.Text = "Place a maneuver node: match planes with " + target + ", burning " + when; break;
                case "matchvelocity": step.Text = "Place a maneuver node: match velocity with " + target + ", burning " + when; break;
                default: step.Text = "Place a maneuver node: " + words + ", burning " + when; break;
            }
            if (step.Yes("clear")) detail = " The nodes already on the flight plan are removed first." + detail;
            step.Detail = "MechJeb's Maneuver Planner works out the burn when you press Apply. Nothing fires: the node appears on the map, and you can fly it yourself or press Execute with MechJeb." + detail;
        }

        /// <summary>
        /// Dropping N relays evenly round one orbit from one carrier: the carrier takes an orbit whose period is (N+1)/N (or
        /// (N-1)/N) of the relays', so each time it comes back to the release point it is one N-th of a lap from the last one.
        /// </summary>
        public static string RelayPlan(EngSnapshot s, int count, bool down, double radius = 0)
        {
            double r = radius > 0 ? radius : s.Sma > 0 ? s.Sma : s.BodyRadius + s.ApA, mu = s.BodyMu;
            if (r <= 0 || mu <= 0) return "";
            double f = (down ? count - 1.0 : count + 1.0) / count;
            double a = r * Math.Pow(f, 2.0 / 3.0);
            double other = 2 * a - r;                                   // the far end of the carrier's orbit (apoapsis going up, periapsis going down)
            double vCirc = Math.Sqrt(mu / r), vHere = Math.Sqrt(mu * (2 / r - 1 / a));
            double dv = Math.Abs(vHere - vCirc);
            double gap = 2 * r * Math.Sin(Math.PI / count), clear = r * Math.Cos(Math.PI / count) - s.BodyRadius - s.BodyAtmosphere;
            var parts = new List<string>();
            parts.Add("For " + count + " relays evenly spaced at " + Km(r - s.BodyRadius) + ": the carrier burns " + dv.ToString("0") + " m/s " + (down ? "retrograde" : "prograde") + " here, onto an orbit that reaches " + (down ? "down" : "up") + " to " + Km(other - s.BodyRadius) + " and comes back to this point every " + EngMath.Dur(s.Period * f) + ".");
            parts.Add("Each time it is back here, release one satellite and have that satellite circularize on the spot (" + dv.ToString("0") + " m/s " + (down ? "prograde" : "retrograde") + " each, with its own engine and its own MechJeb). After " + count + " passes the ring is complete.");
            parts.Add("Neighbours end up " + Km(gap) + " apart" + (count >= 3 ? (clear > 0 ? ", with the line between them clearing " + s.Body + (s.BodyAtmosphere > 0 ? "'s atmosphere" : "") + " by " + Km(clear) + "." : ", but the line between them is BLOCKED by " + s.Body + " at this altitude: go higher or use more satellites.") : "."));
            if (down && other - s.BodyRadius < s.BodyAtmosphere + 5000) parts.Add("WARNING: diving down takes the carrier to " + Km(other - s.BodyRadius) + ", too close to " + s.Body + ": use \"dive\": \"up\".");
            return string.Join(" ", parts.ToArray());
        }

        /// <summary>The menu of burns, sent only in flight when the director asks for a change or a burn.</summary>
        public static string Handbook(EngSnapshot snap)
        {
            if (snap == null || !(snap.Scene == "flight" || snap.Scene == "map") || !snap.HasOrbit) return "";
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("MANEUVER NODES. A work-order step can place a maneuver node on the flight plan. You choose the KIND of burn and WHEN; MechJeb's Maneuver Planner computes the delta-v in the game when the director presses Apply, so do not work the numbers out yourself and do not promise a delta-v figure for the node:");
            sb.AppendLine("- {\"do\": \"node\", \"type\": \"<kind>\", \"at\": \"<when>\", ...}. Kinds: circularize; apoapsis or periapsis (\"altitude\": new altitude); ellipticize (\"ap\", \"pe\"); inclination (\"inclination\": degrees); plane (match planes with \"target\"); transfer (\"target\": a moon, a planet or a vessel; \"capture\": true also plans the arrival burn for a moon or vessel); course (fine-tune the approach to \"target\", optional \"pe\" at the target body); return (from a moon to its planet, \"altitude\": periapsis there); resonant (\"num\", \"den\": new period = num/den of now); relays (\"count\": N satellites to drop evenly round the present circular orbit, \"dive\": up|down); semimajor (\"sma\"); matchvelocity (with \"target\").");
            sb.AppendLine("When (\"at\"): best (the planner picks: transfer windows, course corrections), apoapsis, periapsis, now (with \"in\": seconds from now), altitude (with \"ataltitude\"), an, dn, nearestnode, highestnode, closest. Leave \"at\" out for the usual choice. Lengths are metres, or write the unit: \"250km\". Steps are planned in order, each after the node before it, so a transfer followed by a circularize is two steps. \"clear\": true on the first step removes the nodes already there.");
            sb.AppendLine("Nothing burns when a node is placed. The director then flies it or presses Execute with MechJeb. Now: " + snap.Body + ", " + Km(snap.PeA) + " by " + Km(snap.ApA) + ", inclination " + snap.Inclination.ToString("0.#", CultureInfo.InvariantCulture) + "°" + (snap.Target != "" ? ", target " + snap.Target : ", no target set") + (snap.Node != null ? ", a node is already on the plan" : "") + ".");
            return sb.ToString().TrimEnd();
        }
    }
}
