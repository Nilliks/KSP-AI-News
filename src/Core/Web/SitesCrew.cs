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

        /// <summary>Where a kerbal's saved portrait is (a path the browser can load), or "" when the game has not shown their face yet.</summary>
        public Func<string, string> CrewPortrait = name => "";

        // Where the director is looking. Not saved.
        /// <summary>Whether the "add people" panel is open.</summary>
        public bool CrewAddOpen;
        public bool CrewRenameOpen, CrewDeleteAsk;
        /// <summary>Newcomers get the earlier chat unless the director says otherwise.</summary>
        public bool CrewAddHistory = true;
        /// <summary>Kerbals picked for a new chat, or to add to the open one.</summary>
        public readonly List<string> CrewDraft = new List<string>();
        public string CrewFindNote = "";
        string crewPanelFor = "";

        /// <summary>A kerbal's picture: their saved portrait, else a badge with their initials in their job's colour.</summary>
        Dictionary<string, object> Face(CrewFame c, int size)
        {
            string pic = "";
            try { pic = c != null ? CrewPortrait(c.Name) ?? "" : ""; } catch (Exception) { pic = ""; }
            return new Dictionary<string, object> { { "pic", pic }, { "initials", c != null ? Initials(c.Name) : "?" }, { "cls", c == null || c.Dead ? "x" : TraitClass(c.Trait) }, { "sz", size.ToString(CultureInfo.InvariantCulture) } };
        }

        /// <summary>Petra has no portrait in the game: she gets a badge of her own.</summary>
        static Dictionary<string, object> PetraFace(int size) { return new Dictionary<string, object> { { "pic", "" }, { "initials", "PK" }, { "cls", "pa" }, { "sz", size.ToString(CultureInfo.InvariantCulture) } }; }

        bool PetraOn { get { return Engine.Settings.AssistantOn; } }
        public static string CrewPetraUrl { get { return CrewHost + "/petra"; } }

        List<object> Faces(IEnumerable<CrewFame> who, int size) { return who.Select(c => (object)Face(c, size)).ToList(); }

        /// <summary>Whether a kerbal can hear you: "on" in reach, "late" in reach with a radio delay, "off" out of reach, "" for the dead.</summary>
        string Presence(CrewFame c)
        {
            if (c == null || c.Dead) return "";
            if (Engine.CrewBlocked(c) != "") return "off";
            return c.RosterStatus == "assigned" && c.Flight != null && c.Flight.DelaySeconds >= 2 ? "late" : "on";
        }

        string Ago(double now, double ut)
        {
            int days = (int)Math.Floor((now - ut) / Clock.DaySeconds);
            return days <= 0 ? "today" : days + "d";
        }

        string CrewWhere(CrewFame c)
        {
            if (c.Dead) return "lost";
            if (c.RosterStatus == "frozen") return "frozen";
            string place = c.RosterStatus == "assigned" ? (c.VesselName != "" ? c.VesselName : "in flight") : "space center";
            return place + (Engine.CrewBlocked(c) != "" ? " · no signal" : c.RosterStatus == "assigned" ? " · in reach" : "");
        }

        /// <summary>One line of the chat list. The target is a kerbal's name, or "g:" + a channel key.</summary>
        Dictionary<string, object> ChatRow(string target, string selected, double now)
        {
            bool isGroup = target.StartsWith("g:");
            bool isPetra = target == NewsEngine.PetraId;
            string key = isGroup ? target.Substring(2) : "";
            CrewFame c = null;
            if (!isGroup && !isPetra) State.Crew.TryGetValue(target, out c);
            var chat = Engine.ChatOf(target);
            var last = chat.LastOrDefault(x => x.Role != "note") ?? chat.LastOrDefault();
            string sub;
            if (last != null) sub = (last.Role == "player" ? "You: " : isGroup && last.Role == "crew" ? First(last.Actions) + ": " : isGroup && last.Role != "note" ? "Petra: " : "") + ResponseParser.Clip(last.Text.Replace('\n', ' '), 34);
            else if (isGroup && !NewsEngine.IsRoom(key)) sub = Engine.GroupMembers(key).Count + " aboard · follows who is on the craft";
            else if (isGroup) sub = Engine.GroupMembers(key).Count + " kerbals · nothing said yet";
            else sub = isPetra ? "Your assistant" : c != null ? (c.Trait != "" ? c.Trait : "Crew") + " · " + CrewWhere(c) : "";
            if (c != null && c.Dead) sub = (c.DiedOn != "" ? c.DiedOn + " · " : "") + "read only";
            bool unread = target != selected && Engine.CrewUnread(target);
            var members = isGroup ? Engine.GroupMembers(key) : new List<CrewFame>();
            return new Dictionary<string, object>
            {
                { "name", isPetra ? NewsEngine.AssistantName : isGroup ? Engine.GroupTitle(key) : target }, { "url", isPetra ? CrewPetraUrl : isGroup ? CrewGroupUrl(key) : CrewUrl(target) }, { "sub", sub },
                { "faces", isPetra ? new List<object> { PetraFace(34) } : isGroup ? GroupFaces(key, 2, 22) : Faces(new[] { c }, 34) },
                { "dot", isPetra ? "on" : isGroup ? "" : Presence(c) }, { "sel", target == selected }, { "unread", unread }, { "lost", c != null && c.Dead },
                { "when", unread ? "new" : last != null ? Ago(now, last.UT) : "" },
            };
        }

        /// <summary>The first few faces of a group, Petra's badge among them when she is in it.</summary>
        List<object> GroupFaces(string key, int max, int size)
        {
            var list = Faces(Engine.GroupMembers(key).Take(Engine.RoomHasPetra(key) ? max - 1 : max), size);
            if (Engine.RoomHasPetra(key)) list.Add(PetraFace(size));
            return list;
        }

        double LastUT(string target) { var chat = Engine.ChatOf(target); return chat.Count > 0 ? chat[chat.Count - 1].UT : -1; }

        PageResult CrewLine(string url, string path)
        {
            var m = M();
            var g = Engine.Settings;
            double now = Now();
            m["on"] = g.CrewChatOn; m["off"] = !g.CrewChatOn;
            m["logo"] = LogoIcon("crewline");
            var all = State.Crew.Values.Where(c => c.OnRoster || c.Dead || c.Chat.Count > 0).ToList();
            var living = all.Where(c => !c.Dead).ToList();
            var vessels = Engine.GroupVessels();
            Func<string, bool> hidden = t => { var meta = Engine.MetaPeek(t); return meta != null && meta.Hidden; };
            Func<string, bool> pinned = t => { var meta = Engine.MetaPeek(t); return meta != null && meta.Pinned; };

            // Every conversation there is: private chats that have something in them, picked groups, and craft channels.
            var direct = all.Where(c => Engine.ChatOf(c.Name).Count > 0 || pinned(c.Name)).Select(c => c.Name).ToList();
            if (PetraOn && (State.AssistantChat.Count > 0 || pinned(NewsEngine.PetraId))) direct.Add(NewsEngine.PetraId);
            var rooms = State.CrewRooms.Keys.Select(k => "g:" + k).ToList();
            var crews = vessels.Select(v => "g:" + v).ToList();

            // What is open: from the address, else the chat talked in last, else the "new chat" form.
            CrewFame sel = null;
            string group = "";
            bool isNew = path == "new";
            bool isPetra = path == "petra" && PetraOn;
            if (path.StartsWith("k/")) State.Crew.TryGetValue(Uri.UnescapeDataString(path.Substring(2)), out sel);
            else if (path.StartsWith("g/")) group = Uri.UnescapeDataString(path.Substring(2));
            if (group != "" && NewsEngine.IsRoom(group) && !State.CrewRooms.ContainsKey(group)) group = "";
            if (!isNew && !isPetra && sel == null && group == "")
            {
                string recent = direct.Concat(rooms).Concat(crews.Where(t => Engine.ChatOf(t).Count > 0)).Where(t => !hidden(t) && Engine.ChatOf(t).Count > 0).OrderByDescending(LastUT).FirstOrDefault();
                if (recent == null) isNew = living.Count > 0;
                else if (recent == NewsEngine.PetraId) isPetra = true;
                else if (recent.StartsWith("g:")) group = recent.Substring(2);
                else sel = State.Crew[recent];
            }
            string target = isNew ? "new" : isPetra ? NewsEngine.PetraId : group != "" ? "g:" + group : sel != null ? sel.Name : "";
            if (target != crewPanelFor)
            {
                CrewAddOpen = false; CrewRenameOpen = false; CrewDeleteAsk = false; CrewAddHistory = true; CrewFindNote = ""; CrewDraft.Clear();
                crewPanelFor = target;
            }
            CrewDraft.RemoveAll(n => n == NewsEngine.PetraId ? !PetraOn : !State.Crew.ContainsKey(n) || State.Crew[n].Dead);
            if (target != "" && !isNew) Engine.CrewMarkSeen(target);

            // The list on the left: pinned, then recent, then the craft channels.
            var sections = new List<object>();
            var pins = direct.Concat(rooms).Concat(crews).Where(pinned).OrderByDescending(LastUT).ToList();
            var recents = direct.Concat(rooms).Where(t => !pinned(t) && (!hidden(t) || t == target)).ToList();
            if (sel != null && !recents.Contains(sel.Name) && !pins.Contains(sel.Name)) recents.Add(sel.Name);
            if (isPetra && !recents.Contains(NewsEngine.PetraId) && !pins.Contains(NewsEngine.PetraId)) recents.Add(NewsEngine.PetraId);
            recents = recents.OrderByDescending(t => t == target && LastUT(t) < 0 ? double.MaxValue : LastUT(t)).ToList();
            var crewRows = crews.Where(t => !pinned(t)).ToList();
            if (pins.Count > 0) sections.Add(new Dictionary<string, object> { { "title", "Pinned" }, { "items", pins.Select(t => (object)ChatRow(t, target, now)).ToList() } });
            if (recents.Count > 0) sections.Add(new Dictionary<string, object> { { "title", "Recent" }, { "items", recents.Select(t => (object)ChatRow(t, target, now)).ToList() } });
            if (crewRows.Count > 0) sections.Add(new Dictionary<string, object> { { "title", "Crews in flight" }, { "items", crewRows.Select(t => (object)ChatRow(t, target, now)).ToList() } });
            m["sections"] = sections;
            m["noChats"] = sections.Count == 0;
            m["noCrew"] = living.Count == 0 && sections.Count == 0;
            m["newUrl"] = CrewHost + "/new"; m["isNew"] = isNew;

            UsageStats use;
            State.Usage.By.TryGetValue("Crew chat", out use);
            m["costNote"] = "One AI request per message." + (use != null && use.Calls > 0 ? " Crew chat in this save so far: " + use.Calls + (use.Calls == 1 ? " request" : " requests") + (use.Cost > 0 ? ", $" + use.Cost.ToString(use.Cost < 0.1 ? "0.000" : "0.00", CultureInfo.InvariantCulture) : "") + "." : "");

            if (isNew) CrewNewModel(m, living);
            else if (isPetra) CrewPetraModel(m);
            else if (group != "") CrewGroupModel(m, group, now);
            else if (sel != null) CrewKerbalModel(m, sel, now);
            m["has"] = !isNew && m.ContainsKey("key");

            if (!isNew && target != "")
            {
                bool room = group != "" && NewsEngine.IsRoom(group);
                var inChat = group != "" ? Engine.GroupMembers(group) : sel != null ? new List<CrewFame> { sel } : new List<CrewFame>();
                bool petraIn = isPetra || (room && Engine.RoomHasPetra(group));
                int room4 = NewsEngine.RoomMax - inChat.Count - (petraIn ? 1 : 0) - CrewDraft.Count;
                var addable = living.Where(c => !inChat.Contains(c) && !CrewDraft.Contains(c.Name)).OrderBy(c => c.Name).ToList();
                bool petraFree = PetraOn && !petraIn && !CrewDraft.Contains(NewsEngine.PetraId);
                m["canAdd"] = (sel == null || !sel.Dead) && room4 + CrewDraft.Count > 0 && (addable.Count > 0 || petraFree || CrewDraft.Count > 0);
                m["addOpen"] = CrewAddOpen;
                m["draft"] = DraftChips();
                m["hasDraft"] = CrewDraft.Count > 0;
                var addList = room4 > 0 ? addable.Select(c => PickRow(c)).ToList() : new List<object>();
                if (room4 > 0 && petraFree) addList.Insert(0, PetraPickRow());
                m["addList"] = addList;
                m["addFull"] = room4 <= 0 ? "A chat holds up to " + NewsEngine.RoomMax + "." : "";
                m["findNote"] = CrewFindNote;
                m["askHistory"] = room; m["histAll"] = CrewAddHistory; m["histNone"] = !CrewAddHistory;
                m["addNote"] = room ? "Anyone out of signal stays silent until they are back in reach."
                    : group != "" ? "This chat follows who is aboard, so adding someone starts a new group chat with this crew plus them."
                    : isPetra ? "Adding a kerbal starts a group chat with Petra and them. Your chat with Petra stays as it is."
                    : "Adding someone starts a new group chat. Your private chat with " + First(sel.Name) + " stays private.";
                m["addGo"] = "crew-addgo/" + Uri.EscapeDataString(target);
                m["canRename"] = room; m["renameOpen"] = CrewRenameOpen && room;
                var meta = Engine.MetaPeek(target);
                m["title"] = room && meta != null ? meta.Title : "";
                m["renameGo"] = "crew-rename/" + Uri.EscapeDataString(target);
                m["pinUrl"] = "action:crew-pin/" + Uri.EscapeDataString(target); m["pinText"] = pinned(target) ? "Unpin" : "Pin";
                m["hideUrl"] = "action:crew-hide/" + Uri.EscapeDataString(target);
                m["canHide"] = !pinned(target) && (group == "" || room);
                m["canDelete"] = !isPetra;
                m["deleteAsk"] = CrewDeleteAsk && !isPetra;
                m["deleteUrl"] = "action:crew-delete/" + Uri.EscapeDataString(target);
                m["deleteNote"] = isPetra ? "" : room ? "Delete this group chat? It leaves your list for good. Everyone in it still remembers what was said."
                    : group != "" ? "Erase this channel from your list? The crew still remember what was said."
                    : "Delete this chat? It leaves your list for good. " + First(sel.Name) + " still remembers what was said.";
            }
            return Page(url, "crewline", "index.html", m, isNew ? "New chat - Crew Line" : isPetra ? NewsEngine.AssistantName + " - Crew Line" : sel != null ? sel.Name + " - Crew Line" : group != "" ? Engine.GroupTitle(group) + " - Crew Line" : "Crew Line", false);
        }

        List<object> DraftChips()
        {
            return CrewDraft.Where(n => n == NewsEngine.PetraId || State.Crew.ContainsKey(n)).Select(n => (object)new Dictionary<string, object>
            {
                { "name", n == NewsEngine.PetraId ? "Petra" : First(n) }, { "faces", n == NewsEngine.PetraId ? new List<object> { PetraFace(22) } : Faces(new[] { State.Crew[n] }, 22) }, { "remove", "action:crew-unpick/" + Uri.EscapeDataString(n) },
            }).ToList();
        }

        object PetraPickRow()
        {
            return new Dictionary<string, object>
            {
                { "name", NewsEngine.AssistantName }, { "faces", new List<object> { PetraFace(34) } }, { "dot", "on" },
                { "sub", "Your assistant · releases, deals, bookings, money" }, { "url", "action:crew-pick/" + Uri.EscapeDataString(NewsEngine.PetraId) }, { "add", "+ Add" },
            };
        }

        /// <summary>Petra's own chat, shown on the crew line. It is the same conversation as on the Agency page.</summary>
        void CrewPetraModel(Dictionary<string, object> m)
        {
            var g = Engine.Settings;
            m["key"] = Uri.EscapeDataString(NewsEngine.PetraId);
            m["isKerbal"] = false; m["isGroup"] = false; m["isRoom"] = false; m["isPetra"] = true; m["groupNote"] = "";
            m["name"] = NewsEngine.AssistantName; m["first"] = "Petra"; m["faces"] = new List<object> { PetraFace(44) }; m["people"] = new List<object>(); m["hasPeople"] = false;
            double f = Engine.FundsAvailable();
            m["funds"] = double.IsNaN(f) ? "not tracked in this game mode" : "√" + NewsEngine.Money(f);
            m["meta"] = "Your assistant · press releases, leaks, donations, deals, bookings, briefings";
            m["wiki"] = ""; m["signal"] = ""; m["signalOff"] = false; m["press"] = new List<object>();
            m["confirm"] = g.AssistantConfirm;
            m["canSend"] = true; m["blocked"] = "";
            m["messages"] = CrewMessages(State.AssistantChat.Skip(Math.Max(0, State.AssistantChat.Count - 60)), x => null, false);
            m["empty"] = State.AssistantChat.Count == 0;
            m["emptyText"] = "Ask Petra in plain English. This is the same conversation as on her Agency page.";
            m["busy"] = Engine.AssistantBusy; m["busyText"] = Engine.AssistantStatus;
            m["placeholder"] = "Ask Petra to do or find out something";
            m["quick"] = AssistantExamples.Take(3).Select(q => (object)new Dictionary<string, object> { { "text", q }, { "url", "action:crew-ask/" + Uri.EscapeDataString(NewsEngine.PetraId + "|" + q) } }).ToList();
            m["hasFlight"] = false; m["vessel"] = ""; m["flight"] = new List<object>();
        }

        object PickRow(CrewFame c)
        {
            return new Dictionary<string, object>
            {
                { "name", c.Name }, { "faces", Faces(new[] { c }, 34) }, { "dot", Presence(c) },
                { "sub", (c.Trait != "" ? c.Trait : "Crew") + " · " + NewsEngine.Persona(c).Name + (Engine.CrewBlocked(c) != "" ? " · out of reach, would not answer yet" : "") },
                { "url", "action:crew-pick/" + Uri.EscapeDataString(c.Name) }, { "add", "+ Add" },
            };
        }

        /// <summary>The "new chat" form: who it is to, an optional name for a group, and the first message.</summary>
        void CrewNewModel(Dictionary<string, object> m, List<CrewFame> living)
        {
            m["draft"] = DraftChips();
            m["hasDraft"] = CrewDraft.Count > 0;
            m["showTitle"] = CrewDraft.Count >= 2;
            m["findNote"] = CrewFindNote;
            bool full = CrewDraft.Count >= NewsEngine.RoomMax;
            m["addFull"] = full ? "A chat holds up to " + NewsEngine.RoomMax + " kerbals." : "";
            var pick = new List<object>();
            var free = living.Where(c => !CrewDraft.Contains(c.Name)).ToList();
            if (!full)
            {
                foreach (var v in free.Where(c => c.RosterStatus == "assigned" && c.VesselName != "").GroupBy(c => c.VesselName).OrderBy(x => x.Key))
                {
                    var items = v.OrderByDescending(c => c.Fame).ThenBy(c => c.Name).Select(c => PickRow(c)).ToList();
                    int aboard = living.Count(c => c.RosterStatus == "assigned" && c.VesselName == v.Key);
                    if (v.Count() >= 2 && CrewDraft.Count + v.Count() <= NewsEngine.RoomMax)
                        items.Add(new Dictionary<string, object>
                        {
                            { "name", "Everyone aboard " + v.Key }, { "faces", Faces(v.Take(2), 22) }, { "dot", "" }, { "sub", v.Count() == aboard ? "Adds all " + aboard + " at once" : "Adds the other " + v.Count() },
                            { "url", "action:crew-pickall/" + Uri.EscapeDataString(v.Key) }, { "add", "+ Add all" },
                        });
                    pick.Add(new Dictionary<string, object> { { "title", "Aboard " + v.Key }, { "items", items } });
                }
                var home = free.Where(c => !(c.RosterStatus == "assigned" && c.VesselName != "")).OrderByDescending(c => c.Fame).ThenBy(c => c.Name).ToList();
                if (home.Count > 0) pick.Add(new Dictionary<string, object> { { "title", "At the space center" }, { "items", home.Select(c => PickRow(c)).ToList() } });
            }
            if (!full && PetraOn && !CrewDraft.Contains(NewsEngine.PetraId)) pick.Add(new Dictionary<string, object> { { "title", "Staff" }, { "items", new List<object> { PetraPickRow() } } });
            m["pick"] = pick;
            m["startHint"] = CrewDraft.Count == 0 ? "Pick who this chat is with." : CrewDraft.Count == 1 ? "Opens your private chat with " + (CrewDraft[0] == NewsEngine.PetraId ? "Petra" : First(CrewDraft[0])) + "." : CrewDraft.All(n => n == NewsEngine.PetraId) ? "" : CrewDraft.Contains(NewsEngine.PetraId) ? "Starts a group chat with Petra and " + (CrewDraft.Count - 1) + (CrewDraft.Count == 2 ? " kerbal" : " kerbals") + ". Say her name when you want her to act."
                : "Starts a group chat with " + CrewDraft.Count + " kerbals. One message is one AI request.";
            m["canStart"] = CrewDraft.Count > 0;
        }

        List<object> CrewMessages(IEnumerable<AssistantMessage> chat, Func<AssistantMessage, CrewFame> speaker, bool group)
        {
            var list = new List<object>();
            string lastDay = "";
            foreach (var x in chat)
            {
                string day = Date(x.UT);
                var sp = x.Role == "crew" ? speaker(x) : null;
                bool aide = x.Role == "aide" || x.Role == "assistant", done = x.Role == "aideresult" || x.Role == "result", proposal = x.Role == "proposal";
                // Petra's proposal in a group chat points at the one in her own chat, so its Approve button and outcome are the same in both places.
                var real = proposal && x.State.StartsWith("ref:") ? State.AssistantChat.FirstOrDefault(o => o.Id == x.State.Substring(4)) ?? x : x;
                list.Add(new Dictionary<string, object>
                {
                    { "player", x.Role == "player" }, { "crew", x.Role == "crew" }, { "note", x.Role == "note" }, { "aide", aide }, { "aideResult", done }, { "proposal", proposal },
                    { "who", sp != null ? First(sp.Name) : First(x.Actions) }, { "whoSub", group && sp != null ? NewsEngine.Persona(sp).Name : "" },
                    { "faces", aide ? new List<object> { PetraFace(26) } : Faces(new[] { sp }, 26) }, { "day", day != lastDay ? day : "" },
                    { "pending", proposal && real.State == "pending" }, { "stateText", real.State == "confirmed" ? "Approved" : real.State == "cancelled" ? "Cancelled" : "" },
                    { "yesUrl", "action:assistant-yes/" + real.Id }, { "noUrl", "action:assistant-no/" + real.Id },
                    { "lines", real.Text.Split('\n').Where(l => l.Trim() != "").Select(l => (object)l).ToList() },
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
            m["isKerbal"] = true; m["isGroup"] = false; m["isRoom"] = false; m["isPetra"] = false; m["groupNote"] = "";
            m["name"] = c.Name; m["first"] = first; m["faces"] = Faces(new[] { c }, 44); m["people"] = new List<object>(); m["hasPeople"] = false;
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
            var excl = Engine.LiveExclusive(c.Name, Now());
            if (excl != null)
                press.Add(new Dictionary<string, object>
                {
                    { "title", "Paid exclusive." },
                    { "text", Outlets.NameOf(excl.Org) + (excl.Status == "accepted" ? " pays √" + NewsEngine.Money(excl.Amount) + " once the interview has run." : " paid √" + NewsEngine.Money(excl.Amount) + ".") + " No other outlet may interview " + first + " until " + Date(excl.ExclusiveUntil) + "." },
                    { "url", MailUrl(excl) }, { "link", "See the email" },
                });
            foreach (var mail in State.Mail.Where(x => x.IsRoot && !x.Deleted && x.Ask == "interview" && x.Open && x.Kerbal == c.Name))
                press.Add(new Dictionary<string, object>
                {
                    { "title", mail.Amount > 0 ? "Cash offer for an exclusive." : "Interview request." }, { "text", Outlets.NameOf(mail.Org) + (mail.Amount > 0 ? " offers √" + NewsEngine.Money(mail.Amount) + " for an exclusive interview with " : " has asked to interview ") + first + " about " + mail.Topic + ". Nothing happens unless you say yes." },
                    { "url", MailUrl(mail) }, { "link", "Answer in Kmail" },
                });
            m["press"] = press;

            var shown = Engine.ChatOf(c.Name);
            m["messages"] = CrewMessages(shown, x => c, false);
            m["empty"] = shown.Count == 0;
            m["emptyText"] = c.Dead ? "You never talked to " + first + " on this line." : c.Chat.Count > 0 ? "You deleted the earlier chat. " + first + " still remembers it." : "Say hello to " + first + ". They answer as themselves, and remember what you tell them.";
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
            m["isKerbal"] = false; m["isGroup"] = true; m["isRoom"] = room; m["isPetra"] = false;
            bool petra = room && Engine.RoomHasPetra(key);
            m["name"] = title; m["first"] = "the group"; m["faces"] = GroupFaces(key, 3, 30);
            var people = members.Select(c => (object)new Dictionary<string, object>
            {
                { "name", First(c.Name) }, { "url", CrewUrl(c.Name) }, { "faces", Faces(new[] { c }, 26) }, { "dot", Presence(c) }, { "where", CrewWhere(c) },
                { "remove", room ? "action:crew-remove/" + Uri.EscapeDataString("g:" + key + "|" + c.Name) : "" },
            }).ToList();
            if (petra) people.Add(new Dictionary<string, object>
            {
                { "name", "Petra" }, { "url", CrewPetraUrl }, { "faces", new List<object> { PetraFace(26) } }, { "dot", PetraOn ? "on" : "off" }, { "where", PetraOn ? "your assistant" : "switched off in Settings" },
                { "remove", "action:crew-remove/" + Uri.EscapeDataString("g:" + key + "|" + NewsEngine.PetraId) },
            });
            m["people"] = people;
            m["hasPeople"] = people.Count > 0; m["peopleCount"] = people.Count.ToString(CultureInfo.InvariantCulture);
            var f0 = members.FirstOrDefault();
            m["meta"] = "Group chat · " + members.Count + (room ? " kerbals" : " aboard" + (f0 != null && f0.Where != "" ? " · " + f0.Where : ""));
            m["wiki"] = "";
            m["members"] = string.Join(", ", members.Select(c => First(c.Name)).Concat(petra ? new[] { "Petra" } : new string[0]).ToArray()) + (members.Count > 0 ? " and you" : "");
            string blocked = Engine.GroupBlocked(key);
            var f = !room && f0 != null ? f0.Flight : null;
            m["signal"] = blocked != "" ? (room ? "" : blocked) : f != null && f.SignalKnown ? "Radio link to " + key + " is up" + (f.SignalPct >= 0 ? " · signal " + f.SignalPct.ToString("0", CultureInfo.InvariantCulture) + "%" : "") + (f.DelaySeconds >= 0 ? " · " + CrewFlight.Delay(f.DelaySeconds) + " delay" : "") : "";
            m["signalOff"] = blocked != "";
            m["canSend"] = blocked == ""; m["blocked"] = blocked;
            m["press"] = new List<object>();
            m["messages"] = CrewMessages(chat, x => { CrewFame sp; return State.Crew.TryGetValue(x.Actions ?? "", out sp) ? sp : null; }, true);
            m["empty"] = chat.Count == 0;
            m["emptyText"] = room ? "Talk to " + title + " together. One message is one AI request, and one to three of them answer." : "Talk to everyone aboard " + key + " at once. One message is one AI request, and one to three of them answer.";
            bool petraBusy = Engine.AssistantBusy && Engine.AssistantRoom == key;
            m["busy"] = Engine.CrewChatBusy == "g:" + key || petraBusy; m["busyText"] = petraBusy ? Engine.AssistantStatus : room ? "They are answering..." : "The crew is answering...";
            m["placeholder"] = petra ? "Say something to the group. Use Petra's name to bring her in." : room ? "Say something to the group" : "Say something to the crew of " + key;
            m["quick"] = (room ? new[] { "How is everyone doing?", "What do you all think of the next mission?", "Who wants the next flight?" } : new[] { "How is everyone doing?", "How is the craft doing?", "Is everyone ready for what comes next?" })
                .Select(q => (object)new Dictionary<string, object> { { "text", q }, { "url", "action:crew-ask/" + Uri.EscapeDataString("g:" + key + "|" + q) } }).ToList();
            var rows = f != null ? f.Rows(f0.Where, Clock.DaySeconds) : new List<string[]>();
            m["hasFlight"] = rows.Count > 0; m["vessel"] = key;
            m["flight"] = rows.Select(r => (object)new Dictionary<string, object> { { "label", r[0] }, { "value", r[1] } }).ToList();
            m["groupNote"] = (petra ? "Petra answers and acts when you use her name or ask for something that is her job. Start a message with \"Petra\" and only she answers. Anything that costs money still waits for your Approve. " : "") + (room ? "Everyone in the group hears this chat, wherever they are. A kerbal with no signal says nothing until they are back in reach. Each of them remembers what is said here." : "Everyone aboard hears this channel. What is said here is remembered by each of them, and one to three of them answer each message.");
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
                    if (target == NewsEngine.PetraId) Engine.AssistantSend(text, Now());
                    else if (isGroup) Engine.CrewGroupSend(vessel, text, Now()); else Engine.CrewSend(target, text, Now());
                    break;
                }
                case "crew-forget": if (!isGroup) Engine.CrewForget(target, rest); break;
                case "crew-addmenu": CrewAddOpen = !CrewAddOpen; CrewRenameOpen = false; CrewDeleteAsk = false; CrewFindNote = ""; if (!CrewAddOpen) CrewDraft.Clear(); break;
                case "crew-renamemenu": CrewRenameOpen = !CrewRenameOpen; CrewAddOpen = false; CrewDeleteAsk = false; break;
                case "crew-deleteask": CrewDeleteAsk = !CrewDeleteAsk; CrewAddOpen = false; CrewRenameOpen = false; break;
                case "crew-addhist": CrewAddHistory = arg != "none"; break;
                case "crew-pick":
                {
                    CrewFame c;
                    CrewFindNote = "";
                    if (arg == NewsEngine.PetraId ? PetraOn && !CrewDraft.Contains(arg) && CrewDraft.Count < NewsEngine.RoomMax : State.Crew.TryGetValue(arg, out c) && !c.Dead && !CrewDraft.Contains(arg) && CrewDraft.Count < NewsEngine.RoomMax) CrewDraft.Add(arg);
                    break;
                }
                case "crew-unpick": CrewDraft.Remove(arg); CrewFindNote = ""; break;
                case "crew-pickall":
                    foreach (var c in Engine.GroupMembers(arg)) if (!CrewDraft.Contains(c.Name) && CrewDraft.Count < NewsEngine.RoomMax) CrewDraft.Add(c.Name);
                    CrewFindNote = "";
                    break;
                case "crew-find":
                {
                    // A typed name: the whole name, a first name, or the start of either.
                    string q = Get(form, "who").Trim();
                    CrewFindNote = "";
                    if (q == "") break;
                    var pool = State.Crew.Values.Where(c => !c.Dead && (c.OnRoster || c.Chat.Count > 0) && !CrewDraft.Contains(c.Name)).ToList();
                    if (PetraOn && !CrewDraft.Contains(NewsEngine.PetraId) && (q.Equals("petra", StringComparison.OrdinalIgnoreCase) || q.Equals(NewsEngine.AssistantName, StringComparison.OrdinalIgnoreCase)))
                    {
                        if (CrewDraft.Count < NewsEngine.RoomMax) CrewDraft.Add(NewsEngine.PetraId);
                        break;
                    }
                    var hit = pool.Where(c => c.Name.Equals(q, StringComparison.OrdinalIgnoreCase) || First(c.Name).Equals(q, StringComparison.OrdinalIgnoreCase)).ToList();
                    if (hit.Count == 0) hit = pool.Where(c => c.Name.StartsWith(q, StringComparison.OrdinalIgnoreCase)).ToList();
                    if (hit.Count == 0) hit = pool.Where(c => c.Name.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
                    if (hit.Count == 1 && CrewDraft.Count < NewsEngine.RoomMax) CrewDraft.Add(hit[0].Name);
                    else if (hit.Count == 1) CrewFindNote = "A chat holds up to " + NewsEngine.RoomMax + " kerbals.";
                    else if (hit.Count == 0) CrewFindNote = "Nobody on the roster matches \"" + ResponseParser.Clip(q, 30) + "\".";
                    else CrewFindNote = "Several match: " + string.Join(", ", hit.Take(5).Select(c => c.Name).ToArray()) + ". Type more of the name, or pick below.";
                    break;
                }
                case "crew-start":
                {
                    // The chat exists from here on: one kerbal opens the private chat, two or more start (or reopen) a group.
                    string say = Get(form, "say").Trim();
                    var names = CrewDraft.Where(n => n == NewsEngine.PetraId ? PetraOn : State.Crew.ContainsKey(n) && !State.Crew[n].Dead).ToList();
                    if (names.Count == 0) { CrewFindNote = "Pick at least one kerbal first."; break; }
                    if (names.Count == 1 && names[0] == NewsEngine.PetraId)
                    {
                        var meta = Engine.MetaPeek(NewsEngine.PetraId);
                        if (meta != null) meta.Hidden = false;
                        if (say != "") Engine.AssistantSend(say, Now());
                        r.Navigate = CrewPetraUrl;
                    }
                    else if (names.Count == 1)
                    {
                        var meta = Engine.MetaPeek(names[0]);
                        if (meta != null) meta.Hidden = false;
                        if (say != "") Engine.CrewSend(names[0], say, Now());
                        r.Navigate = CrewUrl(names[0]);
                    }
                    else
                    {
                        string key = Engine.CrewRoomCreate(names, Get(form, "title"));
                        if (key == "") break;
                        if (say != "") Engine.CrewGroupSend(key, say, Now());
                        r.Navigate = CrewGroupUrl(key);
                    }
                    CrewDraft.Clear(); CrewFindNote = "";
                    break;
                }
                case "crew-addgo":
                {
                    var names = CrewDraft.ToList();
                    if (names.Count == 0) { CrewFindNote = "Pick who to add first."; break; }
                    string key = vessel;
                    if (isGroup && NewsEngine.IsRoom(vessel)) foreach (var n in names) Engine.CrewRoomAdd(vessel, n, Now(), CrewAddHistory);
                    else key = Engine.CrewRoomCreate((isGroup ? Engine.GroupMembers(vessel).Select(c => c.Name) : new[] { target }).Concat(names));
                    CrewAddOpen = false; CrewDraft.Clear(); CrewFindNote = ""; CrewAddHistory = true;
                    if (key != "" && key != vessel) r.Navigate = CrewGroupUrl(key);
                    break;
                }
                case "crew-rename": Engine.CrewRename(target, Get(form, "title")); CrewRenameOpen = false; break;
                case "crew-pin": Engine.CrewPin(target); break;
                case "crew-hide": Engine.CrewHide(target); r.Navigate = CrewHost; break;
                case "crew-delete": Engine.CrewDeleteChat(target); CrewDeleteAsk = false; r.Navigate = CrewHost; break;
                case "crew-add":
                {
                    // One kerbal straight in. In a picked group: one more member. From a kerbal's chat or a craft's channel: a new group with them plus the added kerbal.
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
