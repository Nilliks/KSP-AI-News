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
        Assert(h.Contains("Crew of Gull II") && h.Contains("Valentina Kerman") && h.Contains("At the space center") && h.Contains("In flight"), "roster lists everyone and the group");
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
        Assert(!h.Contains("{{") && h.Contains("Born ready.") && h.Contains("I asked for more margin.") && h.Contains("Crew of Gull II"), "group chat page shows both");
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
        Assert(h.Contains("Add a kerbal to this chat") && !h.Contains("crew-add/"), "the add list starts closed");
        sites.Handle("crew-addmenu", null);
        h = sites.Render(Sites.CrewUrl("Valentina Kerman")).Html;
        Assert(h.Contains("crew-add/" + Uri.EscapeDataString("Valentina Kerman|Bill Kerman")) && !h.Contains(Uri.EscapeDataString("Valentina Kerman|Valentina Kerman")), "the list offers everyone else");
        var res = sites.Handle("crew-add/" + Uri.EscapeDataString("Valentina Kerman|Bill Kerman"), null);
        string key = s.CrewRooms.Keys.Single();
        Assert(res.Navigate == Sites.CrewGroupUrl(key) && s.CrewRooms[key].SequenceEqual(new[] { "Valentina Kerman", "Bill Kerman" }), "a group was made and opened: " + res.Navigate);
        // In the group: add two more, one in flight and one out of reach.
        sites.Handle("crew-add/" + Uri.EscapeDataString("g:" + key + "|Jebediah Kerman"), null);
        sites.Handle("crew-add/" + Uri.EscapeDataString("g:" + key + "|Lodfrey Kerman"), null);
        Assert(s.CrewRooms[key].Count == 4 && s.CrewRooms.Count == 1, "members were added to the same group");
        h = sites.Render(Sites.CrewGroupUrl(key)).Html;
        Assert(!h.Contains("{{") && h.Contains("Group chats") && h.Contains("Valentina, Bill, Jebediah +1") && h.Contains("out of reach") && h.Contains("Delete group") && h.Contains("joined the chat"), "the group page lists its members");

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
        Assert(s.CrewRooms.Count == 0 && !sites.Render(Sites.CrewHost).Html.Contains("Group chats"), "delete removes the group");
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
