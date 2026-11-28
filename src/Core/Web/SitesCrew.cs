using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace KerbalNews.Web
{
    /// <summary>crewline.kb: the director's private chat with each kerbal, and with the whole crew of a craft.</summary>
    public partial class Sites
    {
        public const string CrewHost = "crewline.kb";

        public static string CrewUrl(string kerbal) { return CrewHost + "/k/" + Uri.EscapeDataString(kerbal ?? ""); }
        public static string CrewGroupUrl(string vessel) { return CrewHost + "/g/" + Uri.EscapeDataString(vessel ?? ""); }

        static string TraitClass(string trait)
        {
            switch ((trait ?? "").ToLowerInvariant()) { case "pilot": return "p"; case "engineer": return "e"; case "scientist": return "s"; default: return "x"; }
        }

        static string First(string name) { int i = (name ?? "").IndexOf(' '); return i > 0 ? name.Substring(0, i) : name ?? ""; }

        static string[] CrewQuick(CrewFame c)
        {
            if (c.RosterStatus == "assigned") return new[] { "How are you holding up?", "How is the craft doing?", "What can you see out of the window?", "What do you make of the press lately?" };
            return new[] { "How are you doing?", "Tell me about your last flight", "What would you like to fly next?", "What do you make of the press lately?" };
        }

        PageResult CrewLine(string url, string path)
        {
            var m = M();
            var g = Engine.Settings;
            double now = Now();
            m["on"] = g.CrewChatOn; m["off"] = !g.CrewChatOn;
            m["logo"] = LogoIcon("crewline");
            var all = State.Crew.Values.Where(c => c.OnRoster || c.Dead || c.Chat.Count > 0).ToList();
            var flying = all.Where(c => !c.Dead && c.RosterStatus == "assigned").OrderBy(c => c.VesselName).ThenByDescending(c => c.Fame).ToList();
            var home = all.Where(c => !c.Dead && c.RosterStatus != "assigned").OrderByDescending(c => c.Chat.Count > 0 ? c.Chat[c.Chat.Count - 1].UT : -1).ThenByDescending(c => c.Fame).ThenBy(c => c.Name).ToList();
            var lost = all.Where(c => c.Dead).OrderBy(c => c.DiedUT).ToList();
            var vessels = Engine.GroupVessels();

            // Who is open: from the address, else whoever was talked to last, else the first on the list.
            CrewFame sel = null;
            string group = "";
            if (path.StartsWith("k/")) State.Crew.TryGetValue(Uri.UnescapeDataString(path.Substring(2)), out sel);
            else if (path.StartsWith("g/")) group = Uri.UnescapeDataString(path.Substring(2));
            if (sel == null && group == "")
                sel = all.Where(c => !c.Dead && c.Chat.Count > 0).OrderByDescending(c => c.Chat[c.Chat.Count - 1].UT).FirstOrDefault() ?? flying.FirstOrDefault() ?? home.FirstOrDefault();

            Func<CrewFame, object> row = c =>
            {
                string sub;
                if (c.Dead) sub = (c.DiedOn != "" ? c.DiedOn + " · " : "") + "read only";
                else if (c.RosterStatus == "assigned") sub = (c.VesselName != "" ? c.VesselName : "In flight") + (Engine.CrewBlocked(c) != "" ? " · no signal" : c.Where != "" ? " · " + c.Where : "");
                else if (c.RosterStatus == "frozen") sub = "Frozen";
                else
                {
                    var last = c.Chat.LastOrDefault(x => x.Role == "player");
                    int days = last != null ? (int)((now - last.UT) / Clock.DaySeconds) : -1;
                    sub = (c.Trait != "" ? c.Trait : "Crew") + (last == null ? (c.Flights == 0 ? " · rookie" : " · never talked") : days <= 0 ? " · talked today" : " · talked " + days + (days == 1 ? " day ago" : " days ago"));
                }
                return new Dictionary<string, object>
                {
                    { "name", c.Name }, { "url", CrewUrl(c.Name) }, { "initials", Initials(c.Name) }, { "cls", c.Dead ? "x" : TraitClass(c.Trait) }, { "sub", sub },
                    { "sel", c == sel }, { "lost", c.Dead }, { "fly", !c.Dead && c.RosterStatus == "assigned" && Engine.CrewBlocked(c) == "" },
                };
            };
            var groups = new List<object>();
            if (State.CrewRooms.Count > 0)
                groups.Add(new Dictionary<string, object> { { "title", "Group chats" }, { "items", State.CrewRooms.Keys.Select(k => (object)new Dictionary<string, object>
                {
                    { "name", Engine.GroupTitle(k) }, { "url", CrewGroupUrl(k) }, { "initials", Engine.GroupMembers(k).Count.ToString(CultureInfo.InvariantCulture) }, { "cls", "g" },
                    { "sub", "Group chat · " + Engine.GroupMembers(k).Count + " kerbals" }, { "sel", group == k }, { "lost", false }, { "fly", false },
                }).ToList() } });
            if (flying.Count > 0 || vessels.Count > 0)
            {
                var items = vessels.Select(v => (object)new Dictionary<string, object>
                {
                    { "name", "Crew of " + v }, { "url", CrewGroupUrl(v) }, { "initials", Initials(v) }, { "cls", "x" }, { "sub", "Group chat · " + Engine.GroupMembers(v).Count + " aboard" },
                    { "sel", group == v }, { "lost", false }, { "fly", Engine.GroupBlocked(v) == "" },
                }).Concat(flying.Select(row)).ToList();
                groups.Add(new Dictionary<string, object> { { "title", "In flight" }, { "items", items } });
            }
            if (home.Count > 0) groups.Add(new Dictionary<string, object> { { "title", "At the space center" }, { "items", home.Select(row).ToList() } });
            if (lost.Count > 0) groups.Add(new Dictionary<string, object> { { "title", "Lost" }, { "items", lost.Select(row).ToList() } });
            m["groups"] = groups;
            m["noCrew"] = groups.Count == 0;

            UsageStats use;
            State.Usage.By.TryGetValue("Crew chat", out use);
            m["costNote"] = "One AI request per message." + (use != null && use.Calls > 0 ? " Crew chat in this save so far: " + use.Calls + (use.Calls == 1 ? " request" : " requests") + (use.Cost > 0 ? ", $" + use.Cost.ToString(use.Cost < 0.1 ? "0.000" : "0.00", CultureInfo.InvariantCulture) : "") + "." : "");

            if (group != "" && NewsEngine.IsRoom(group) && !State.CrewRooms.ContainsKey(group)) group = "";
            if (group != "") CrewGroupModel(m, group, now);
            else if (sel != null) CrewKerbalModel(m, sel, now);
            m["has"] = m.ContainsKey("key");
            // Adding kerbals: from one kerbal's chat it starts a group, in a group it adds to it.
            var inChat = group != "" ? Engine.GroupMembers(group) : sel != null ? new List<CrewFame> { sel } : new List<CrewFame>();
            var addable = all.Where(c => !c.Dead && !inChat.Contains(c)).OrderBy(c => c.Name).ToList();
            string target = group != "" ? "g:" + group : sel != null ? sel.Name : "";
            m["canAdd"] = target != "" && (sel == null || !sel.Dead) && addable.Count > 0 && inChat.Count < NewsEngine.RoomMax;
            m["addOpen"] = CrewAddOpen;
            m["addList"] = addable.Select(c => (object)new Dictionary<string, object> { { "name", c.Name }, { "url", "action:crew-add/" + Uri.EscapeDataString(target + "|" + c.Name) } }).ToList();
            m["addNote"] = group != "" && !NewsEngine.IsRoom(group) ? "Adding someone starts a new group chat with this crew plus them." : sel != null ? "Adding someone starts a group chat with " + First(sel.Name) + " and them." : "";
            return Page(url, "crewline", "index.html", m, sel != null ? sel.Name + " - Crew Line" : "Crew Line", false);
        }

        /// <summary>Whether the "add a kerbal" list is open. Not saved: it is where the director is looking.</summary>
        public bool CrewAddOpen;

        List<object> CrewMessages(IEnumerable<AssistantMessage> chat, Func<AssistantMessage, string> who)
        {
            var list = new List<object>();
            string lastDay = "";
            foreach (var x in chat)
            {
                string day = Date(x.UT);
                list.Add(new Dictionary<string, object>
                {
                    { "player", x.Role == "player" }, { "crew", x.Role == "crew" }, { "note", x.Role == "note" }, { "who", who(x) }, { "day", day != lastDay ? day : "" },
                    { "lines", x.Text.Split('\n').Where(l => l.Trim() != "").Select(l => (object)l).ToList() },
                });
                lastDay = day;
            }
            return list;
        }

        void CrewKerbalModel(Dictionary<string, object> m, CrewFame c, double now)
        {
            var p = NewsEngine.Persona(c);
            string first = First(c.Name);
            m["key"] = Uri.EscapeDataString(c.Name);
            m["isKerbal"] = true; m["isGroup"] = false; m["isRoom"] = false; m["memberChips"] = new List<object>(); m["groupNote"] = "";
            m["name"] = c.Name; m["first"] = first; m["initials"] = Initials(c.Name); m["cls"] = c.Dead ? "x" : TraitClass(c.Trait);
            m["meta"] = (c.Trait != "" ? c.Trait : "Crew") + ", level " + c.Level + " · " + (c.Flights == 0 ? "no flights yet" : c.Flights + (c.Flights == 1 ? " flight" : " flights")) + " · " + c.Tier;
            var page = WikiPages.FirstOrDefault(x => x.Kind == "crew" && x.Title == c.Name);
            m["wiki"] = page != null && Engine.Settings.SiteOn("wiki") ? WikiUrl(page) : "";
            m["persona"] = p.Name; m["personaText"] = p.Summary; m["quirk"] = p.Quirk;
            m["couragePct"] = BarWidth(c.Courage * 100); m["smartsPct"] = BarWidth((1 - c.Stupidity) * 100);
            var tags = new List<object>();
            if (c.Badass) tags.Add("BADASS");
            if (c.Veteran) tags.Add("VETERAN");
            if (c.Trait == "Tourist") tags.Add("TOURIST");
            m["tags"] = tags;

            string blocked = Engine.CrewBlocked(c);
            bool away = !c.Dead && c.RosterStatus == "assigned";
            var f = c.Flight;
            string signal = "";
            if (away && blocked != "" && c.RosterStatus != "frozen") signal = blocked;
            else if (away && f != null && f.SignalKnown)
                signal = "Radio link to " + (c.VesselName != "" ? c.VesselName : "the craft") + " is up" + (f.SignalPct >= 0 ? " · signal " + f.SignalPct.ToString("0", CultureInfo.InvariantCulture) + "%" : "") + (f.DelaySeconds >= 0 ? " · " + CrewFlight.Delay(f.DelaySeconds) + " delay" : "");
            else if (away) signal = "Talking over the radio" + (c.VesselName != "" ? " to " + c.VesselName : "") + (c.Where != "" ? ", " + c.Where : "") + ".";
            m["signal"] = signal; m["signalOff"] = away && blocked != "";
            m["canSend"] = blocked == ""; m["blocked"] = blocked;

            // The press: what is booked, and who is asking.
            var press = new List<object>();
            foreach (var ap in Engine.UpcomingFor(c.Name))
                press.Add(new Dictionary<string, object>
                {
                    { "title", ap.Kind == "interview" ? "Interview booked." : "Press briefing booked." },
                    { "text", (ap.Kind == "interview" ? Outlets.NameOf(ap.Outlets.Split(',')[0]) : string.Join(", ", ap.Outlets.Split(',').Select(Outlets.NameOf).ToArray())) + " on " + Date(ap.AtUT) + ", about " + ap.Topic + ". "
                        + (ap.Coaching.Count > 0 ? "You have told " + first + ": " + string.Join("; ", ap.Coaching.ToArray()) + "." : "Tell " + first + " here what to say and what to keep quiet about.") },
                    { "url", "" }, { "link", "" },
                });
            foreach (var mail in State.Mail.Where(x => x.IsRoot && !x.Deleted && x.Ask == "interview" && x.Open && x.Kerbal == c.Name))
                press.Add(new Dictionary<string, object>
                {
                    { "title", "Interview request." }, { "text", Outlets.NameOf(mail.Org) + " has asked to interview " + first + " about " + mail.Topic + ". Nothing happens unless you say yes." },
                    { "url", MailUrl(mail) }, { "link", "Answer in Kmail" },
                });
            m["press"] = press;

            m["messages"] = CrewMessages(c.Chat, x => first);
            m["empty"] = c.Chat.Count == 0;
            m["emptyText"] = c.Dead ? "You never talked to " + first + " on this line." : "Say hello to " + first + ". They answer as themselves, and remember what you tell them.";
            m["busy"] = Engine.CrewChatBusy == c.Name; m["busyText"] = first + " is typing...";
            m["placeholder"] = "Say something to " + first;
            m["quick"] = CrewQuick(c).Select(q => (object)new Dictionary<string, object> { { "text", q }, { "url", "action:crew-ask/" + Uri.EscapeDataString(c.Name + "|" + q) } }).ToList();

            var rows = away && f != null ? f.Rows(c.Where, Clock.DaySeconds) : new List<string[]>();
            m["hasFlight"] = rows.Count > 0; m["vessel"] = c.VesselName;
            m["flight"] = rows.Select(r => (object)new Dictionary<string, object> { { "label", r[0] }, { "value", r[1] } }).ToList();

            m["log"] = c.Log.Skip(Math.Max(0, c.Log.Count - 6)).Select(l => (object)l).ToList(); m["hasLog"] = c.Log.Count > 0;
            m["summary"] = c.MemorySummary;
            m["notes"] = c.Notes.Select((n, i) => (object)new Dictionary<string, object> { { "text", n }, { "forget", "action:crew-forget/" + Uri.EscapeDataString(c.Name + "|" + i) } }).ToList();
            m["hasNotes"] = c.Notes.Count > 0 || c.MemorySummary != "";
            m["pressMemory"] = c.PressMemory.Select(x => (object)x).ToList(); m["hasPress"] = c.PressMemory.Count > 0;
            m["nothing"] = c.Log.Count == 0 && c.Notes.Count == 0 && c.MemorySummary == "" && c.PressMemory.Count == 0;
        }

        void CrewGroupModel(Dictionary<string, object> m, string key, double now)
        {
            bool room = NewsEngine.IsRoom(key);
            var members = Engine.GroupMembers(key);
            var chat = Engine.GroupChat(key) ?? new List<AssistantMessage>();
            string title = Engine.GroupTitle(key);
            m["key"] = Uri.EscapeDataString("g:" + key);
            m["isKerbal"] = false; m["isGroup"] = true; m["isRoom"] = room;
            m["name"] = title; m["first"] = "the group"; m["initials"] = room ? members.Count.ToString(CultureInfo.InvariantCulture) : Initials(key); m["cls"] = room ? "g" : "x";
            var f0 = members.FirstOrDefault();
            m["meta"] = "Group chat · " + members.Count + (room ? " kerbals" : " aboard" + (f0 != null && f0.Where != "" ? " · " + f0.Where : ""));
            m["wiki"] = "";
            m["members"] = room ? "" : string.Join(" · ", members.Select(c => First(c.Name) + " (" + NewsEngine.Persona(c).Name + ")").ToArray());
            m["memberChips"] = room ? members.Select(c => (object)new Dictionary<string, object>
            {
                { "name", First(c.Name) }, { "persona", NewsEngine.Persona(c).Name }, { "where", Engine.CrewBlocked(c) != "" ? "out of reach" : c.RosterStatus == "assigned" && c.VesselName != "" ? c.VesselName : "space center" },
                { "away", Engine.CrewBlocked(c) != "" }, { "url", CrewUrl(c.Name) }, { "remove", "action:crew-remove/" + Uri.EscapeDataString("g:" + key + "|" + c.Name) },
            }).ToList() : new List<object>();
            string blocked = Engine.GroupBlocked(key);
            var f = !room && f0 != null ? f0.Flight : null;
            m["signal"] = blocked != "" ? (room ? "" : blocked) : f != null && f.SignalKnown ? "Radio link to " + key + " is up" + (f.SignalPct >= 0 ? " · signal " + f.SignalPct.ToString("0", CultureInfo.InvariantCulture) + "%" : "") + (f.DelaySeconds >= 0 ? " · " + CrewFlight.Delay(f.DelaySeconds) + " delay" : "") : "";
            m["signalOff"] = blocked != "";
            m["canSend"] = blocked == ""; m["blocked"] = blocked;
            m["press"] = new List<object>();
            m["messages"] = CrewMessages(chat, x => First(x.Actions));
            m["empty"] = chat.Count == 0;
            m["emptyText"] = room ? "Talk to " + title + " together. One message is one AI request, and one to three of them answer." : "Talk to everyone aboard " + key + " at once. One message is one AI request, and one to three of them answer.";
            m["busy"] = Engine.CrewChatBusy == "g:" + key; m["busyText"] = room ? "They are answering..." : "The crew is answering...";
            m["placeholder"] = room ? "Say something to the group" : "Say something to the crew of " + key;
            m["quick"] = (room ? new[] { "How is everyone doing?", "What do you all think of the next mission?", "Who wants the next flight?" } : new[] { "How is everyone doing?", "How is the craft doing?", "Is everyone ready for what comes next?" })
                .Select(q => (object)new Dictionary<string, object> { { "text", q }, { "url", "action:crew-ask/" + Uri.EscapeDataString("g:" + key + "|" + q) } }).ToList();
            var rows = f != null ? f.Rows(f0.Where, Clock.DaySeconds) : new List<string[]>();
            m["hasFlight"] = rows.Count > 0; m["vessel"] = key;
            m["flight"] = rows.Select(r => (object)new Dictionary<string, object> { { "label", r[0] }, { "value", r[1] } }).ToList();
            m["groupNote"] = room ? "Everyone in the group hears this chat, wherever they are. A kerbal with no signal says nothing until they are back in reach. Each of them remembers what is said here." : "Everyone aboard hears this channel. What is said here is remembered by each of them, and one to three of them answer each message.";
        }

        /// <summary>The page's buttons. The target is a kerbal's name, or "g:" plus a craft name for a group chat.</summary>
        void CrewAction(string verb, string arg, IDictionary<string, string> form, ActionResult r)
        {
            string target = arg, rest = "";
            int bar = arg.IndexOf('|');
            if (bar >= 0) { target = arg.Substring(0, bar); rest = arg.Substring(bar + 1); }
            bool isGroup = target.StartsWith("g:");
            string vessel = isGroup ? target.Substring(2) : "";
            switch (verb)
            {
                case "crew-send":
                case "crew-ask":
                {
                    string text = verb == "crew-send" ? Get(form, "say") : rest;
                    if (isGroup) Engine.CrewGroupSend(vessel, text, Now()); else Engine.CrewSend(target, text, Now());
                    break;
                }
                case "crew-forget": if (!isGroup) Engine.CrewForget(target, rest); break;
                case "crew-addmenu": CrewAddOpen = !CrewAddOpen; break;
                case "crew-add":
                {
                    // In a picked group: one more member. From a kerbal's chat or a craft's channel: a new group with them plus the added kerbal.
                    string key = vessel;
                    if (isGroup && NewsEngine.IsRoom(vessel)) Engine.CrewRoomAdd(vessel, rest, Now());
                    else key = Engine.CrewRoomCreate((isGroup ? Engine.GroupMembers(vessel).Select(c => c.Name) : new[] { target }).Concat(new[] { rest }));
                    CrewAddOpen = false;
                    if (key != "") r.Navigate = CrewGroupUrl(key);
                    break;
                }
                case "crew-remove":
                    if (isGroup && !Engine.CrewRoomRemove(vessel, rest, Now())) r.Navigate = CrewHost;
                    break;
                case "crew-room-delete":
                    if (isGroup && NewsEngine.IsRoom(vessel)) { Engine.CrewRoomDelete(vessel); r.Navigate = CrewHost; }
                    break;
                case "crew-clear":
                    if (isGroup) Engine.GroupClear(vessel);
                    else { CrewFame c; if (State.Crew.TryGetValue(target, out c)) c.Chat.Clear(); }
                    break;
            }
        }
    }
}
