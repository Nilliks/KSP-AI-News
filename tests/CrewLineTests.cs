using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using KerbalNews;
using KerbalNews.Web;

public static class CrewLineTests
{
    const double Day = 21600;
    static void Assert(bool c, string m) { if (!c) throw new Exception("Assertion failed: " + m); }

    static HttpResult Reply(string text)
    {
        var resp = new Dictionary<string, object> { { "content", new List<object> { new Dictionary<string, object> { { "type", "text" }, { "text", text } } } } };
        return new HttpResult { Status = 200, Body = Json.Write(resp) };
    }

    static Sites SitesFor(NewsEngine eng, double now)
    {
        string dir = Path.Combine(Directory.GetCurrentDirectory(), "GameData/KerbalNews/Sites");
        var sites = new Sites(eng, rel => { var p = Path.Combine(dir, rel); return File.Exists(p) ? File.ReadAllText(p) : null; });
        sites.Now = () => now;
        return sites;
    }

    static CrewProfile Aboard(string name, string trait, double courage, double stupidity, string vessel, CrewFlight f)
    {
        return new CrewProfile { Name = name, Trait = trait, Level = 2, Courage = courage, Stupidity = stupidity, Status = "assigned", VesselName = vessel, Where = "in orbit of the Mun", Flight = f };
    }

    public static void TestCrewPersonalityComesFromCourageAndSmartness()
    {
        var timidGenius = new CrewFame { Name = "Bob Kerman", Courage = 0.1, Stupidity = 0.1 };
        var boldDim = new CrewFame { Name = "Jebediah Kerman", Courage = 0.95, Stupidity = 0.9 };
        var mid = new CrewFame { Name = "Bill Kerman", Courage = 0.6, Stupidity = 0.4 };
        Assert(NewsEngine.Persona(timidGenius).Name == "Anxious Genius" && NewsEngine.Persona(boldDim).Name == "Loose Cannon" && NewsEngine.Persona(mid).Name == "Cool Professional",
            "names: " + NewsEngine.Persona(timidGenius).Name + ", " + NewsEngine.Persona(boldDim).Name + ", " + NewsEngine.Persona(mid).Name);
        // All sixteen combinations are different people.
        var names = new HashSet<string>();
        foreach (double c in new[] { 0.1, 0.4, 0.7, 0.9 }) foreach (double st in new[] { 0.1, 0.4, 0.6, 0.9 }) names.Add(NewsEngine.Persona(new CrewFame { Name = "X", Courage = c, Stupidity = st }).Name);
        Assert(names.Count == 16, "sixteen characters: " + names.Count);
        Assert(NewsEngine.Persona(boldDim).Quirk == NewsEngine.Persona(new CrewFame { Name = "Jebediah Kerman" }).Quirk && NewsEngine.Persona(boldDim).Quirk != "", "the habit belongs to the kerbal, not the stats");
        string p = NewsEngine.Personality(boldDim);
        Assert(p.Contains("Loose Cannon") && p.Contains("fearless") && p.Contains("dim") && p.Contains("way of talking"), "the prompt gets the character: " + p);
    }

    public static void TestCrewLinePageSignalGroupChatAndLiveFacts()
    {
        var s = new NewsState();
        s.Profile.Name = "Kerbin Space Agency";
        s.Profile.Founding = "Founded in a converted snack warehouse.";
        string lastBody = "";
        int crewCalls = 0;
        var t = new CoreTests.FakeTransport { Responder = r =>
        {
            if (r.Body.Contains("You voice the crew aboard"))
            {
                crewCalls++; lastBody = r.Body;
                return Reply("{\"replies\":[{\"name\":\"Jebediah Kerman\",\"text\":\"Born ready.\"},{\"name\":\"Bob\",\"text\":\"I asked for more margin.\"}],\"remember\":[{\"name\":\"Bob Kerman\",\"note\":\"The director asked if we were ready for the burn home.\"}]}");
            }
            if (r.Body.Contains("chatting privately")) { crewCalls++; lastBody = r.Body; return Reply("{\"reply\":\"About 610 left, boss.\",\"remember\":\"\"}"); }
            return CoreTests.AnthropicReply(r);
        } };
        var g = CoreTests.OnlineSettings();
        var eng = new NewsEngine(s, g, t, new SimpleClock(Day));
        eng.Tick(0, 0, true);
        var flight = new CrewFlight { AltitudeM = 40200, SpeedMs = 540, DeltaV = 610, ChargePct = 94, MissionSeconds = 2 * Day + 4 * 3600, Aboard = new List<string> { "Jebediah Kerman", "Bob Kerman" }, SignalKnown = true, HasSignal = true, SignalPct = 82, DelaySeconds = 0.1 };
        eng.SyncCrew(Aboard("Jebediah Kerman", "Pilot", 0.5, 0.5, "Gull II", flight));
        eng.SyncCrew(Aboard("Bob Kerman", "Scientist", 0.1, 0.1, "Gull II", flight));
        eng.SyncCrew(Aboard("Lodfrey Kerman", "Engineer", 0.6, 0.6, "Minmus Base", new CrewFlight { SignalKnown = true, HasSignal = false }));
        eng.SyncCrew(new CrewProfile { Name = "Valentina Kerman", Trait = "Pilot", Level = 3, Courage = 0.9, Stupidity = 0.2, Veteran = true });
        var sites = SitesFor(eng, Day * 3);

        string h = sites.Render(Sites.CrewUrl("Jebediah Kerman")).Html;
        Assert(!h.Contains("{{"), "no unfilled template holes");
        Assert(h.Contains("Gull II crew") && h.Contains("Crews in flight") && h.Contains("+ New chat") && h.Contains(Sites.CrewHost + "/new"), "the chat list has the craft channel and a new chat button");
        Assert(h.Contains("610 m/s") && h.Contains("40.2 km") && h.Contains("94%") && h.Contains("2 d 4 h") && h.Contains("Jebediah, Bob"), "live flight readings show");
        Assert(h.Contains("signal 82%") && h.Contains("Smartness") && h.Contains(NewsEngine.Persona(s.Crew["Jebediah Kerman"]).Name), "signal, smartness bar and character show");
        Assert(h.Contains("crew-send/Jebediah%20Kerman"), "send button targets the kerbal");
        Assert(sites.Render("kerbalnews.kb").Html.Contains(Sites.CrewHost), "the top bar links to Crew Line");

        // A message goes through the page to the kerbal, with the true readings and the agency's lore in the prompt.
        sites.Handle("crew-send/Jebediah%20Kerman", new Dictionary<string, string> { { "say", "How is the fuel?" } });
        var jeb = s.Crew["Jebediah Kerman"];
        Assert(crewCalls == 1 && jeb.Chat.Count == 2 && jeb.Chat[1].Text.Contains("610"), "one call, one answer");
        Assert(lastBody.Contains("delta-v left 610 m/s") && lastBody.Contains("snack warehouse") && lastBody.Contains("Valentina Kerman") && lastBody.Contains("first time the director has talked"), "the prompt carries flight facts, lore, the roster and the gap");
        h = sites.Render(Sites.CrewUrl("Jebediah Kerman")).Html;
        Assert(h.Contains("How is the fuel?") && h.Contains("About 610 left, boss."), "the chat shows on the page");

        // No signal: the page says so, sending is off, and no call is made.
        h = sites.Render(Sites.CrewUrl("Lodfrey Kerman")).Html;
        Assert(h.Contains("No radio link to Minmus Base") && !h.Contains("crew-send/Lodfrey"), "no signal blocks the send box");
        sites.Handle("crew-send/Lodfrey%20Kerman", new Dictionary<string, string> { { "say", "Hello?" } });
        Assert(crewCalls == 1 && s.Crew["Lodfrey Kerman"].Chat.Count == 0, "nothing sent without a signal");
        sites.Handle("toggle-crewsignal", null);
        sites.Handle("crew-send/Lodfrey%20Kerman", new Dictionary<string, string> { { "say", "Hello?" } });
        Assert(crewCalls == 2 && s.Crew["Lodfrey Kerman"].Chat.Count == 2, "with the rule off, everyone is reachable");
        sites.Handle("toggle-crewsignal", null);

        // Group chat: one call, several voices, and each remembers.
        int before = crewCalls;
        sites.Handle("crew-ask/" + Uri.EscapeDataString("g:Gull II|Everyone ready for the burn home?"), null);
        var chat = eng.GroupChat("Gull II");
        Assert(crewCalls == before + 1 && chat.Count == 3 && chat[1].Actions == "Jebediah Kerman" && chat[2].Actions == "Bob Kerman", "one call, two kerbals answered: " + chat.Count);
        Assert(lastBody.Contains("Anxious Genius") && lastBody.Contains("delta-v left 610 m/s"), "the group prompt has each character and the craft");
        Assert(s.Crew["Bob Kerman"].Notes.Any(x => x.Contains("burn home")), "Bob remembers the group talk");
        h = sites.Render(Sites.CrewGroupUrl("Gull II")).Html;
        Assert(!h.Contains("{{") && h.Contains("Born ready.") && h.Contains("I asked for more margin.") && h.Contains("Gull II crew") && h.Contains("People (2)"), "group chat page shows both");
        eng.CrewSend("Bob Kerman", "You ok?", Day * 3);
        Assert(lastBody.Contains("shared channel aboard Gull II") && lastBody.Contains("Born ready."), "alone, Bob still knows what was said on the shared channel");

        // Saved with the game.
        var n = new DataNode("K"); s.Save(n);
        var back = NewsState.Load(n);
        Assert(back.CrewGroups["Gull II"].Count == chat.Count && back.CrewGroups["Gull II"][2].Actions == "Bob Kerman", "group chat is saved with who spoke");

        // Forget and clear.
        sites.Handle("crew-forget/" + Uri.EscapeDataString("Bob Kerman|0"), null);
        Assert(!s.Crew["Bob Kerman"].Notes.Any(x => x.Contains("burn home")), "a memory can be struck");
        sites.Handle("crew-clear/Jebediah%20Kerman", null);
        Assert(jeb.Chat.Count == 0, "chat cleared");

        // Turned off: no link, a note on the page, nothing sent.
        sites.Handle("toggle-crewchat", null);
        Assert(sites.Render(Sites.CrewHost).Html.Contains("turned off") && !sites.Render("kerbalnews.kb").Html.Contains(Sites.CrewHost), "off hides the link");
        Assert(!eng.CrewSend("Jebediah Kerman", "Hi", Day * 3), "off sends nothing");
    }

    public static void TestPickAnyKerbalsForAGroupChat()
    {
        var s = new NewsState();
        string lastBody = "";
        int calls = 0;
        var t = new CoreTests.FakeTransport { Responder = r =>
        {
            if (r.Body.Contains("You voice a group of kerbals"))
            {
                calls++; lastBody = r.Body;
                return Reply("{\"replies\":[{\"name\":\"Valentina Kerman\",\"text\":\"I'll take it.\"},{\"name\":\"Bill Kerman\",\"text\":\"If the tanks are checked first.\"},{\"name\":\"Lodfrey Kerman\",\"text\":\"Hello?\"}],\"remember\":[{\"name\":\"Bill Kerman\",\"note\":\"Val wants the next flight.\"}]}");
            }
            if (r.Body.Contains("chatting privately")) { lastBody = r.Body; return Reply("{\"reply\":\"Sure.\",\"remember\":\"\"}"); }
            return CoreTests.AnthropicReply(r);
        } };
        var eng = new NewsEngine(s, CoreTests.OnlineSettings(), t, new SimpleClock(Day));
        eng.Tick(0, 0, true);
        eng.SyncCrew(new CrewProfile { Name = "Valentina Kerman", Trait = "Pilot", Level = 3, Courage = 0.9, Stupidity = 0.2 });
        eng.SyncCrew(new CrewProfile { Name = "Bill Kerman", Trait = "Engineer", Level = 2, Courage = 0.4, Stupidity = 0.7 });
        eng.SyncCrew(Aboard("Jebediah Kerman", "Pilot", 0.5, 0.5, "Gull II", new CrewFlight { DeltaV = 610, SignalKnown = true, HasSignal = true }));
        eng.SyncCrew(Aboard("Lodfrey Kerman", "Engineer", 0.6, 0.6, "Minmus Base", new CrewFlight { SignalKnown = true, HasSignal = false }));
        var sites = SitesFor(eng, Day * 3);

        // From Val's chat: open the list, add Bill, and land in a new group chat.
        string h = sites.Render(Sites.CrewUrl("Valentina Kerman")).Html;
        Assert(h.Contains("+ Add people") && !h.Contains("crew-pick/"), "the add panel starts closed");
        sites.Handle("crew-addmenu", null);
        h = sites.Render(Sites.CrewUrl("Valentina Kerman")).Html;
        Assert(h.Contains("crew-pick/Bill%20Kerman") && !h.Contains("crew-pick/Valentina%20Kerman") && h.Contains("stays private"), "the panel offers everyone else");
        sites.Handle("crew-pick/Bill%20Kerman", null);
        h = sites.Render(Sites.CrewUrl("Valentina Kerman")).Html;
        Assert(h.Contains("crew-unpick/Bill%20Kerman") && h.Contains("Add to chat") && !h.Contains("crew-pick/Bill%20Kerman"), "the pick shows as a chip");
        var res = sites.Handle("crew-addgo/Valentina%20Kerman", null);
        string key = s.CrewRooms.Keys.Single();
        Assert(res.Navigate == Sites.CrewGroupUrl(key) && s.CrewRooms[key].SequenceEqual(new[] { "Valentina Kerman", "Bill Kerman" }), "a group was made and opened: " + res.Navigate);
        // In the group: add two more, one in flight and one out of reach.
        sites.Handle("crew-add/" + Uri.EscapeDataString("g:" + key + "|Jebediah Kerman"), null);
        sites.Handle("crew-add/" + Uri.EscapeDataString("g:" + key + "|Lodfrey Kerman"), null);
        Assert(s.CrewRooms[key].Count == 4 && s.CrewRooms.Count == 1, "members were added to the same group");
        h = sites.Render(Sites.CrewGroupUrl(key)).Html;
        Assert(!h.Contains("{{") && h.Contains("Recent") && h.Contains("Valentina, Bill, Jebediah +1") && h.Contains("no signal") && h.Contains("Delete chat") && h.Contains("You added Lodfrey") && h.Contains("People (4)"), "the group page lists its members");

        // One message, one call; the kerbal with no signal is left out, even if the AI answers for them.
        sites.Handle("crew-send/" + Uri.EscapeDataString("g:" + key), new Dictionary<string, string> { { "say", "Who wants the next flight?" } });
        var chat = eng.GroupChat(key);
        Assert(calls == 1 && chat.Count(m => m.Role == "crew") == 2 && !chat.Any(m => m.Actions == "Lodfrey Kerman"), "one call, two reachable kerbals answered");
        Assert(lastBody.Contains("out of reach right now") && lastBody.Contains("Lodfrey") && lastBody.Contains("at the space center") && lastBody.Contains("aboard Gull II") && lastBody.Contains("delta-v left 610 m/s"), "the prompt says who is where");
        Assert(s.Crew["Bill Kerman"].Notes.Any(x => x.Contains("next flight")), "Bill remembers the group talk");
        eng.CrewSend("Bill Kerman", "Thoughts?", Day * 3);
        Assert(lastBody.Contains("a group chat the director has with you") && lastBody.Contains("I'll take it."), "alone, Bill knows what was said in the group");

        // The same picks reuse the group; saved with the game.
        Assert(eng.CrewRoomCreate(new[] { "Bill Kerman", "Valentina Kerman", "Lodfrey Kerman", "Jebediah Kerman" }) == key, "same members, same group");
        var n = new DataNode("K"); s.Save(n);
        var back = NewsState.Load(n);
        Assert(back.CrewRooms[key].Count == 4 && back.CrewGroups[key].Count == chat.Count, "the group and its chat are saved");

        // A craft's crew plus someone at home starts a new group; removing down to one closes a group.
        eng.SyncCrew(Aboard("Bob Kerman", "Scientist", 0.1, 0.1, "Gull II", new CrewFlight { SignalKnown = true, HasSignal = true }));
        res = sites.Handle("crew-add/" + Uri.EscapeDataString("g:Gull II|Valentina Kerman"), null);
        Assert(s.CrewRooms.Count == 2 && s.CrewRooms.Values.Any(v => v.Count == 3 && v.Contains("Bob Kerman") && v.Contains("Valentina Kerman")), "craft crew plus one");
        sites.Handle("crew-remove/" + Uri.EscapeDataString("g:" + key + "|Lodfrey Kerman"), null);
        sites.Handle("crew-remove/" + Uri.EscapeDataString("g:" + key + "|Jebediah Kerman"), null);
        Assert(s.CrewRooms[key].Count == 2, "two left");
        res = sites.Handle("crew-remove/" + Uri.EscapeDataString("g:" + key + "|Bill Kerman"), null);
        Assert(!s.CrewRooms.ContainsKey(key) && !s.CrewGroups.ContainsKey(key) && res.Navigate == Sites.CrewHost, "a group of one is closed");
        string other = s.CrewRooms.Keys.Single();
        sites.Handle("crew-room-delete/" + Uri.EscapeDataString("g:" + other), null);
        Assert(s.CrewRooms.Count == 0 && !sites.Render(Sites.CrewHost).Html.Contains("crew-remove/"), "delete removes the group");
    }

    public static void TestChatsWorkLikeATeamChatWithPortraits()
    {
        var s = new NewsState();
        int calls = 0;
        string lastBody = "";
        var t = new CoreTests.FakeTransport { Responder = r =>
        {
            if (r.Body.Contains("You voice a group of kerbals")) { calls++; lastBody = r.Body; return Reply("{\"replies\":[{\"name\":\"Bill Kerman\",\"text\":\"Ready when you are.\"}],\"remember\":[]}"); }
            if (r.Body.Contains("chatting privately")) { calls++; lastBody = r.Body; return Reply("{\"reply\":\"Morning, boss.\",\"remember\":\"\"}"); }
            return CoreTests.AnthropicReply(r);
        } };
        var eng = new NewsEngine(s, CoreTests.OnlineSettings(), t, new SimpleClock(Day));
        eng.Tick(0, 0, true);
        eng.SyncCrew(new CrewProfile { Name = "Valentina Kerman", Trait = "Pilot", Level = 3, Courage = 0.9, Stupidity = 0.2 });
        eng.SyncCrew(new CrewProfile { Name = "Bill Kerman", Trait = "Engineer", Level = 2, Courage = 0.4, Stupidity = 0.7 });
        eng.SyncCrew(new CrewProfile { Name = "Bob Kerman", Trait = "Scientist", Level = 1, Courage = 0.2, Stupidity = 0.2 });
        eng.SyncCrew(Aboard("Jebediah Kerman", "Pilot", 0.5, 0.5, "Gull II", new CrewFlight { DeltaV = 610, SignalKnown = true, HasSignal = true, DelaySeconds = 240 }));
        eng.SyncCrew(Aboard("Lodfrey Kerman", "Engineer", 0.6, 0.6, "Gull II", new CrewFlight { DeltaV = 610, SignalKnown = true, HasSignal = true, DelaySeconds = 240 }));
        var sites = SitesFor(eng, Day * 3);
        // Only Valentina has had her picture taken.
        sites.CrewPortrait = name => name == "Valentina Kerman" ? "PluginData/Portraits/test/Valentina Kerman.png" : "";

        // Nothing said yet: the page opens on the "new chat" form, grouped by where the kerbals are.
        string h = sites.Render(Sites.CrewHost).Html;
        Assert(!h.Contains("{{") && h.Contains("New chat") && h.Contains("Aboard Gull II") && h.Contains("At the space center") && h.Contains("Everyone aboard Gull II"), "the first visit is the new chat form");
        Assert(h.Contains("<img src=\"PluginData/Portraits/test/Valentina Kerman.png\"") && h.Contains(">BK<"), "a saved portrait shows, the others get their badge");
        Assert(h.Contains("dot late") && h.Contains("dot on"), "the dot shows who is in reach and who is on a delay");

        // Typing a name: one match is picked, a loose one asks for more.
        sites.Handle("crew-find/new", new Dictionary<string, string> { { "who", "val" } });
        Assert(sites.CrewDraft.SequenceEqual(new[] { "Valentina Kerman" }), "a typed first name is found");
        sites.Handle("crew-find/new", new Dictionary<string, string> { { "who", "b" } });
        Assert(sites.CrewDraft.Count == 1 && sites.CrewFindNote.Contains("Several match"), "two matches are not guessed between");
        sites.Handle("crew-find/new", new Dictionary<string, string> { { "who", "Zed" } });
        Assert(sites.CrewFindNote.Contains("Nobody on the roster"), "an unknown name says so");

        // One kerbal: the private chat, created by the first message.
        var res = sites.Handle("crew-start/new", new Dictionary<string, string> { { "say", "Good morning" } });
        Assert(res.Navigate == Sites.CrewUrl("Valentina Kerman") && calls == 1 && s.Crew["Valentina Kerman"].Chat.Count == 2 && sites.CrewDraft.Count == 0, "one pick opens the private chat and sends");
        h = sites.Render(res.Navigate).Html;
        Assert(h.Contains("Recent") && h.Contains("Morning, boss.") && !h.Contains("crew-rename"), "the chat is on the list; a private chat has no rename");

        // Several kerbals and a name: a group chat. "Everyone aboard" adds a whole crew at once.
        sites.Render(Sites.CrewHost + "/new");
        sites.Handle("crew-pick/Bill%20Kerman", null);
        sites.Handle("crew-pickall/Gull%20II", null);
        h = sites.Render(Sites.CrewHost + "/new").Html;
        Assert(sites.CrewDraft.Count == 3 && h.Contains("Group name:") && h.Contains("Starts a group chat with 3 kerbals"), "three picked, the group name box appears");
        res = sites.Handle("crew-start/new", new Dictionary<string, string> { { "say", "Status?" }, { "title", "Mun landing prep" } });
        string key = s.CrewRooms.Keys.Single();
        Assert(res.Navigate == Sites.CrewGroupUrl(key) && calls == 2 && eng.GroupTitle(key) == "Mun landing prep", "the group was made, named and spoken to");
        h = sites.Render(res.Navigate).Html;
        Assert(!h.Contains("{{") && h.Contains("Mun landing prep") && h.Contains("People (3)") && h.Contains("Ready when you are.") && h.Contains("Bill, Jebediah, Lodfrey and you"), "the group page shows who is in it");

        // The same kerbals without a name reopen that chat; a new name makes a second one.
        Assert(eng.CrewRoomCreate(new[] { "Lodfrey Kerman", "Bill Kerman", "Jebediah Kerman" }) == key, "same people, no name: the existing chat");
        string second = eng.CrewRoomCreate(new[] { "Lodfrey Kerman", "Bill Kerman", "Jebediah Kerman" }, "Snack budget");
        Assert(second != key && s.CrewRooms.Count == 2, "same people with a name: a second chat");
        eng.CrewDeleteChat("g:" + second);
        Assert(s.CrewRooms.Count == 1 && !s.CrewMeta.ContainsKey("g:" + second), "deleting a group takes its name with it");

        // Add someone who must not see the earlier talk.
        sites.Render(Sites.CrewGroupUrl(key));
        sites.Handle("crew-addmenu", null);
        sites.Handle("crew-pick/Bob%20Kerman", null);
        sites.Handle("crew-addhist/none", null);
        h = sites.Render(Sites.CrewGroupUrl(key)).Html;
        Assert(h.Contains("What should they see?") && h.Contains("crew-addgo/" + Uri.EscapeDataString("g:" + key)), "adding to a group asks about the earlier chat");
        res = sites.Handle("crew-addgo/" + Uri.EscapeDataString("g:" + key), null);
        Assert(res.Navigate == null && s.CrewRooms[key].Contains("Bob Kerman") && s.CrewMeta["g:" + key].Joined.ContainsKey("Bob Kerman") && !sites.CrewAddOpen, "Bob joined the same chat without its history");
        sites.Handle("crew-send/" + Uri.EscapeDataString("g:" + key), new Dictionary<string, string> { { "say", "Welcome Bob" } });
        Assert(lastBody.Contains("Bob joined on") && lastBody.Contains("has not seen anything said before"), "the AI is told what Bob has not seen");

        // Rename, pin, unread, hide.
        sites.Handle("crew-renamemenu", null);
        Assert(sites.Render(Sites.CrewGroupUrl(key)).Html.Contains("crew-rename/"), "rename opens a name box");
        sites.Handle("crew-rename/" + Uri.EscapeDataString("g:" + key), new Dictionary<string, string> { { "title", "Landing crew" } });
        sites.Handle("crew-pin/" + Uri.EscapeDataString("g:" + key), null);
        h = sites.Render(Sites.CrewUrl("Valentina Kerman")).Html;
        Assert(h.Contains("Pinned") && h.Contains("Landing crew") && !h.Contains("Mun landing prep"), "the renamed group is pinned at the top");
        eng.CrewSend("Bill Kerman", "Hello Bill", Day * 3);
        h = sites.Render(Sites.CrewUrl("Valentina Kerman")).Html;
        Assert(eng.CrewUnread("Bill Kerman") && h.Contains(" unread") && h.Contains(">new<"), "a reply that arrives while you are elsewhere shows as new");
        sites.Render(Sites.CrewUrl("Bill Kerman"));
        Assert(!eng.CrewUnread("Bill Kerman"), "opening the chat marks it read");
        res = sites.Handle("crew-hide/Bill%20Kerman", null);
        Assert(res.Navigate == Sites.CrewHost && !sites.Render(Sites.CrewUrl("Valentina Kerman")).Html.Contains(Sites.CrewUrl("Bill Kerman")), "a hidden chat leaves the list");
        eng.CrewSend("Bill Kerman", "Still there?", Day * 3);
        Assert(sites.Render(Sites.CrewUrl("Valentina Kerman")).Html.Contains(Sites.CrewUrl("Bill Kerman")), "and comes back when someone speaks in it");

        // The list, names, pins and read marks are saved with the game.
        var n = new DataNode("K"); s.Save(n);
        var back = NewsState.Load(n);
        Assert(back.CrewMeta["g:" + key].Title == "Landing crew" && back.CrewMeta["g:" + key].Pinned && back.CrewMeta["g:" + key].Joined.ContainsKey("Bob Kerman") && back.CrewMeta["Bill Kerman"].SeenId != "", "chat names, pins and read marks are saved");

        // Delete asks first. It takes the chat off the screen; the kerbal keeps the notes and still has the talk in mind.
        s.Crew["Bill Kerman"].Notes.Add("Year 1, Day 3: wants new struts");
        sites.Render(Sites.CrewUrl("Bill Kerman"));
        sites.Handle("crew-deleteask", null);
        h = sites.Render(Sites.CrewUrl("Bill Kerman")).Html;
        Assert(h.Contains("Yes, delete") && s.Crew["Bill Kerman"].Chat.Count > 0, "delete asks before it erases");
        sites.Handle("crew-delete/Bill%20Kerman", null);
        Assert(eng.ChatOf("Bill Kerman").Count == 0 && s.Crew["Bill Kerman"].Notes.Count == 1, "the chat is off the screen, the notes stay");
        h = sites.Render(Sites.CrewUrl("Bill Kerman")).Html;
        Assert(!h.Contains("Hello Bill") && h.Contains("still remembers it"), "the deleted lines are not shown");
        eng.CrewSend("Bill Kerman", "What did I ask you earlier?", Day * 3);
        Assert(lastBody.Contains("Hello Bill") && lastBody.Contains("wants new struts"), "Bill still has the deleted talk and his notes in mind");
        n = new DataNode("K2"); s.Save(n);
        Assert(NewsState.Load(n).Crew["Bill Kerman"].Chat.Count(x => x.State == "gone") >= 2, "the hidden lines are saved with the game");
    }

    public static void TestPetraIsOnTheCrewLineAndJoinsGroupChats()
    {
        var s = new NewsState();
        int crewCalls = 0, petraCalls = 0;
        string petraBody = "", crewBody = "";
        var petraReplies = new Queue<string>();
        string crewReply = "{\"replies\":[{\"name\":\"Jebediah Kerman\",\"text\":\"Tell them I landed it by hand.\"}],\"remember\":[],\"petra\":false}";
        var t = new CoreTests.FakeTransport { Responder = r =>
        {
            if (r.Body.Contains("You voice a group of kerbals")) { crewCalls++; crewBody = r.Body; return Reply(crewReply); }
            if (r.Body.Contains("personal assistant")) { petraCalls++; petraBody = r.Body; return Reply(petraReplies.Count > 0 ? petraReplies.Dequeue() : "{\"reply\":\"On it.\"}"); }
            return CoreTests.AnthropicReply(r);
        } };
        var g = CoreTests.OnlineSettings();
        g.AssistantOn = true; g.AssistantConfirm = true;
        var eng = new NewsEngine(s, g, t, new SimpleClock(Day));
        double funds = 500000;
        eng.FundsAvailable = () => funds;
        eng.ChangeFunds = (d, why) => funds += d;
        eng.SeedDeals(3);
        eng.Tick(0, 0, true);
        eng.SyncCrew(new CrewProfile { Name = "Jebediah Kerman", Trait = "Pilot", Level = 3, Courage = 0.9, Stupidity = 0.5 });
        eng.SyncCrew(new CrewProfile { Name = "Bill Kerman", Trait = "Engineer", Level = 2, Courage = 0.4, Stupidity = 0.7 });
        var sites = SitesFor(eng, Day * 3);

        // Petra is offered in the new chat form, and her chat on the crew line is the same one as on the Agency page.
        string h = sites.Render(Sites.CrewHost + "/new").Html;
        Assert(h.Contains("Staff") && h.Contains("crew-pick/" + Uri.EscapeDataString(NewsEngine.PetraId)) && h.Contains(">PK<"), "Petra can be picked for a new chat");
        sites.Handle("crew-find/new", new Dictionary<string, string> { { "who", "petra" } });
        var res = sites.Handle("crew-start/new", new Dictionary<string, string> { { "say", "How are we doing for money?" } });
        Assert(res.Navigate == Sites.CrewPetraUrl && petraCalls == 1 && s.AssistantChat.Count == 2, "one pick opens her chat and asks her");
        h = sites.Render(Sites.CrewPetraUrl).Html;
        Assert(!h.Contains("{{") && h.Contains("On it.") && h.Contains("Petra Kerman") && h.Contains("agency.kb/ledger") && !h.Contains("crew-deleteask") && h.Contains("crew-send/" + Uri.EscapeDataString(NewsEngine.PetraId)), "her chat shows on the crew line, with no delete");
        Assert(sites.Render("agency.kb/assistant").Html.Contains("How are we doing for money?"), "the Agency page shows the same conversation");

        // From her chat: add Jeb. That starts a group chat with the two of them.
        sites.Handle("crew-addmenu", null);
        sites.Handle("crew-pick/Jebediah%20Kerman", null);
        res = sites.Handle("crew-addgo/" + Uri.EscapeDataString(NewsEngine.PetraId), null);
        string key = s.CrewRooms.Keys.Single();
        Assert(res.Navigate == Sites.CrewGroupUrl(key) && eng.RoomHasPetra(key) && eng.GroupTitle(key) == "Jebediah, Petra", "a group with Jeb and Petra: " + eng.GroupTitle(key));
        h = sites.Render(res.Navigate).Html;
        Assert(!h.Contains("{{") && h.Contains("People (2)") && h.Contains("Use Petra's name") && h.Contains("crew-remove/" + Uri.EscapeDataString("g:" + key + "|" + NewsEngine.PetraId)), "the group page lists Petra and says how to bring her in");

        // A message that is not for her: one call, the kerbal answers, Petra stays out.
        petraCalls = 0;
        sites.Handle("crew-send/" + Uri.EscapeDataString("g:" + key), new Dictionary<string, string> { { "say", "Jeb, how did the landing go?" } });
        Assert(crewCalls == 1 && petraCalls == 0 && crewBody.Contains("Petra Kerman, the director's personal assistant, is also in this chat"), "kerbals answer, Petra is not called");

        // Naming her: the kerbals answer first, then she acts with the room in view. Spending still waits for Approve.
        petraReplies.Enqueue("{\"reply\":\"Jeb, I'll put your words in the release. Director, the donation needs your OK.\",\"actions\":[{\"cmd\":\"donate\",\"args\":{\"to\":\"Kerbin Children's Science Fund\",\"amount\":10000,\"public\":true}}]}");
        sites.Handle("crew-send/" + Uri.EscapeDataString("g:" + key), new Dictionary<string, string> { { "say", "Great. Petra, donate 10,000 to the kids science fund in Jeb's name." } });
        var chat = eng.GroupChat(key);
        Assert(crewCalls == 2 && petraCalls == 1, "one call for the kerbals, one for Petra: " + crewCalls + "/" + petraCalls);
        Assert(petraBody.Contains("THIS REQUEST COMES FROM A GROUP CHAT") && petraBody.Contains("Jebediah Kerman, pilot") && petraBody.Contains("Tell them I landed it by hand."), "Petra is told who is in the room and what was said");
        Assert(chat.Any(m => m.Role == "aide" && m.Text.Contains("release")) && chat.Any(m => m.Role == "proposal" && m.State.StartsWith("ref:")), "her reply and her proposal are in the group chat");
        Assert(funds == 500000 && s.AssistantChat.Any(m => m.Role == "proposal" && m.State == "pending") && s.AssistantChat.Any(m => m.Role == "player" && m.Text.Contains("In the group chat")), "nothing is spent yet, and her own log has the request");
        h = sites.Render(Sites.CrewGroupUrl(key)).Html;
        string pid = s.AssistantChat.Last(m => m.Role == "proposal").Id;
        Assert(h.Contains("Needs your OK") && h.Contains("action:assistant-yes/" + pid) && h.Contains("Your assistant"), "Approve is offered in the group chat");
        sites.Handle("assistant-yes/" + pid, null);
        h = sites.Render(Sites.CrewGroupUrl(key)).Html;
        Assert(funds < 500000 && h.Contains("Approved") && !h.Contains("action:assistant-yes/" + pid), "approving there spends the money and shows the outcome");

        // The kerbals' call can pass a message on to her without her name in it.
        petraCalls = 0;
        crewReply = "{\"replies\":[{\"name\":\"Jebediah Kerman\",\"text\":\"Not my department.\"}],\"remember\":[],\"petra\":true}";
        sites.Handle("crew-send/" + Uri.EscapeDataString("g:" + key), new Dictionary<string, string> { { "say", "Can someone book an interview with the Herald?" } });
        Assert(petraCalls == 1, "a request that is her job reaches her");
        Assert(crewBody.Contains("Petra (the director's assistant):"), "the kerbals see what Petra said earlier");

        // Starting with her name: only she answers.
        int before = crewCalls; petraCalls = 0;
        sites.Handle("crew-send/" + Uri.EscapeDataString("g:" + key), new Dictionary<string, string> { { "say", "Petra, what did that cost us?" } });
        Assert(crewCalls == before && petraCalls == 1, "a message addressed to Petra costs no kerbal call");

        // Add her to an existing kerbal group; saved with the game; switched off she is silent and not offered.
        string two = eng.CrewRoomCreate(new[] { "Jebediah Kerman", "Bill Kerman" });
        sites.Render(Sites.CrewGroupUrl(two));
        sites.Handle("crew-addmenu", null);
        Assert(sites.Render(Sites.CrewGroupUrl(two)).Html.Contains("crew-pick/" + Uri.EscapeDataString(NewsEngine.PetraId)), "Petra is offered in the add panel");
        sites.Handle("crew-pick/" + Uri.EscapeDataString(NewsEngine.PetraId), null);
        sites.Handle("crew-addgo/" + Uri.EscapeDataString("g:" + two), null);
        Assert(eng.RoomHasPetra(two) && eng.GroupChat(two).Any(m => m.Text.Contains("You added Petra")), "she joined the kerbals' group");
        var n = new DataNode("K"); s.Save(n);
        var back = NewsState.Load(n);
        Assert(back.CrewRooms[two].Contains(NewsEngine.PetraId) && back.CrewGroups[key].Any(m => m.Role == "proposal" && m.State.StartsWith("ref:")), "Petra's place in the groups is saved");
        g.AssistantOn = false; petraCalls = 0;
        sites.Handle("crew-send/" + Uri.EscapeDataString("g:" + two), new Dictionary<string, string> { { "say", "Petra, anything new?" } });
        Assert(petraCalls == 0 && !sites.Render(Sites.CrewHost + "/new").Html.Contains("Staff"), "with the assistant off she is silent and not offered");
        g.AssistantOn = true;

        // Deleting a group chat: it leaves the list, and each kerbal keeps a note of what was said.
        int notes = s.Crew["Jebediah Kerman"].Notes.Count;
        eng.CrewDeleteChat("g:" + key);
        Assert(!s.CrewRooms.ContainsKey(key) && s.Crew["Jebediah Kerman"].Notes.Count == notes + 1 && s.Crew["Jebediah Kerman"].Notes.Last().Contains("in the group chat"), "Jeb remembers the deleted group chat");
    }

    public static void TestInterviewsShareTheKerbalsMemoryBothWays()
    {
        var s = new NewsState();
        string interviewPrompt = "", crewPrompt = "";
        var t = new CoreTests.FakeTransport { Responder = r =>
        {
            if (r.Body.Contains("personal assistant and chief of staff"))
                return Reply("{\"thinking\":\"Interview.\",\"lookups\":[],\"actions\":[{\"cmd\":\"interview\",\"args\":{\"kerbal\":\"Val\",\"outlet\":\"the Herald\",\"topic\":\"the Duna plan\"}}],\"reply\":\"Done.\"}");
            if (r.Body.Contains("chatting privately"))
            {
                crewPrompt = r.Body;
                return Reply("{\"reply\":\"Understood, boss.\",\"remember\":\"The director promised me command of the first Duna flight.\"}");
            }
            if (r.Body.Contains("interviewed Valentina Kerman"))
            {
                interviewPrompt = r.Body;
                var art = new Dictionary<string, object> { { "outlet", "herald" }, { "kind", "feature" }, { "headline", "Valentina Kerman: Duna is ours to lose" }, { "subhead", "s" }, { "reporter", "Bobak Kerman" },
                    { "body", "Valentina Kerman did not hesitate. \"I was promised that flight and I intend to fly it,\" she said.\n\nAsked about risk, she shrugged. \"Fear is for people with spare time.\"" }, { "tags", new List<object>() }, { "comments", new List<object>() } };
                return Reply(Json.Write(new Dictionary<string, object> { { "articles", new List<object> { art } }, { "social", new List<object>() } }));
            }
            return CoreTests.AnthropicReply(r);
        } };
        var eng = new NewsEngine(s, CoreTests.OnlineSettings(), t, new SimpleClock(Day));
        eng.Tick(0, 0, true);
        eng.SyncCrew(new CrewProfile { Name = "Valentina Kerman", Trait = "Pilot", Level = 3, Courage = 0.9, Stupidity = 0.2, Veteran = true });
        var val = s.Crew["Valentina Kerman"];

        // A private talk first: she now carries a promise.
        eng.CrewSend("Valentina Kerman", "You'll command the first Duna flight.", 100);
        Assert(val.Notes.Any(x => x.Contains("Duna")), "the promise is remembered");

        // The assistant's plain 'interview' with a real kerbal is booked as that kerbal, not as a made-up voice.
        eng.AssistantSend("Give the Herald an interview with Val about the Duna plan", 200);
        var ap = s.Appearances.Single();
        Assert(ap.Kerbal == "Valentina Kerman" && ap.Outlets == "herald" && ap.Status == "scheduled", "booked as herself: " + ap.Kerbal + " " + ap.Status);

        for (double ut = 200; ut < 4 * Day; ut += Day / 4) eng.Tick(ut, ut, true);
        Assert(ap.Status == "done", "the interview happened");
        var story = s.Stories.First(x => x.Kind == "tip" && x.DealId == ap.DealId);
        Assert(story.Topic.Contains("promised me command of the first Duna flight") && story.Topic.Contains(NewsEngine.Persona(val).Name), "the interviewer meets the same kerbal: her memory and character go with her");
        Assert(interviewPrompt != "", "the article was written");

        // And back: she remembers the interview and what she said in it.
        Assert(ap.ArticleId != "" && val.PressMemory.Count == 1 && val.PressMemory[0].Contains("Kerbin Daily Herald") && val.PressMemory[0].Contains("I was promised that flight") && val.PressMemory[0].Contains("Duna is ours to lose"),
            "press memory: " + string.Join(" | ", val.PressMemory.ToArray()));
        Assert(val.Chat.Any(m => m.Role == "note" && m.Text.Contains("ran it")), "her chat notes that it ran");
        eng.CrewSend("Valentina Kerman", "How did the interview go?", 5 * Day);
        Assert(crewPrompt.Contains("Interviews and briefings you have given") && crewPrompt.Contains("I was promised that flight"), "in chat she knows what she told the press");

        // A second interview is told about the first, so she stays consistent.
        eng.AssistantSend("Give the Herald an interview with Val about the Duna plan", 6 * Day);
        for (double ut = 6 * Day; ut < 9 * Day; ut += Day / 4) eng.Tick(ut, ut, true);
        var second = s.Stories.Last(x => x.Kind == "tip" && x.DealId != ap.DealId && x.Topic.Contains("interviewed Valentina"));
        Assert(second.Topic.Contains("Earlier press they gave") && second.Topic.Contains("Duna is ours to lose"), "the next interviewer can refer back");

        var n = new DataNode("K"); s.Save(n);
        var back = NewsState.Load(n);
        Assert(back.Crew["Valentina Kerman"].PressMemory.Count == val.PressMemory.Count && back.Appearances[0].ArticleId == ap.ArticleId, "press memory is saved");

        // The page shows it, and shows a pending Kmail request with a link to answer it.
        s.Mail.Add(new MailMsg { Id = "m1", From = "Bobak Kerman", Org = "observer", Kind = "press", Subject = "Interview request: Valentina Kerman", Ask = "interview", Kerbal = "Valentina Kerman", Topic = "the Duna plan", Status = "open", UT = 9 * Day, DueUT = 11 * Day });
        string dir = Path.Combine(Directory.GetCurrentDirectory(), "GameData/KerbalNews/Sites");
        var sites = new Sites(eng, rel => { var p = Path.Combine(dir, rel); return File.Exists(p) ? File.ReadAllText(p) : null; });
        sites.Now = () => 9 * Day;
        string h = sites.Render(Sites.CrewUrl("Valentina Kerman")).Html;
        Assert(!h.Contains("{{") && h.Contains("Press they gave") && h.Contains("Interview request.") && h.Contains("Answer in Kmail") && h.Contains("kmail.kb/mail/m1"), "page shows press memory and the request");
        // Saying yes in Kmail books her, and the page then shows the booking to coach.
        eng.MailQuick("m1", "accept", "", 9 * Day);
        h = sites.Render(Sites.CrewUrl("Valentina Kerman")).Html;
        Assert(h.Contains("Interview booked.") && h.Contains("Orbital Observer") && h.Contains("what to keep quiet about"), "an accepted request shows as a booking");
    }
}
