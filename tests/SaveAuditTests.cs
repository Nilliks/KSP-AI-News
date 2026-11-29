using System;
using System.Collections.Generic;
using System.Linq;
using KerbalNews;

/// <summary>Faults found by reading a real save after a long play session (2026-11-29).</summary>
public static class SaveAuditTests
{
    const double Day = 21600;
    static void Assert(bool c, string m) { if (!c) throw new Exception("Assertion failed: " + m); }

    static NewsEngine Offline(NewsState s)
    {
        return new NewsEngine(s, new GlobalSettings { OfflineMode = true }, null, new SimpleClock(Day));
    }

    public static void TestALaunchOfTheSameCraftFileStartsItsOwnStory()
    {
        // The game hands a craft file the same vessel id at every launch.
        var s = new NewsState();
        var eng = Offline(s);
        eng.Ingest(CoreTests.Ev(EventTypes.Launch, 100, "craft7"));
        eng.Ingest(CoreTests.Ev(EventTypes.Failure, 500, "craft7"));
        eng.Ingest(CoreTests.Ev(EventTypes.Recovery, 900, "craft7"));
        var second = eng.Ingest(CoreTests.Ev(EventTypes.Launch, 1500, "craft7"));
        var orbit = eng.Ingest(CoreTests.Ev(EventTypes.Orbit, 1900, "craft7"));
        Assert(s.Stories.Count == 2, "two launches, two stories: " + s.Stories.Count);
        Assert(s.Stories[0].Events.Count == 3 && !s.Stories[0].Events.Any(e => e.Type == EventTypes.Orbit), "the lost flight's story ends with that flight");
        Assert(second == s.Stories[1] && orbit == second && second.Events.Count == 2, "what follows the new launch joins the new story");
    }

    public static void TestTheAssistantsWordsAreUsedUnderAnyName()
    {
        var s = new NewsState();
        var eng = Offline(s);
        string r = eng.Execute("press_release", new Dictionary<string, object> { { "type", "incident" }, { "title", "Relay launch lost on ascent" }, { "text", "The vehicle came down in the water four minutes after liftoff. Nobody was aboard." } }, 10);
        Assert(s.Releases.Count == 1 && s.Releases[0].Body.Contains("four minutes") && r.StartsWith("Published"), "a release whose words came as \"text\" is published with them: " + r);

        s.Mail.Add(new MailMsg { Id = "e42", Thread = "e42", Kind = "press", Org = "herald", From = "Corvin Kerman", FromAddr = "c.kerman@herald.kb", Ask = "statement", Topic = "Delta 10", Subject = "Request for official statement", Body = "Comment?", UT = 5, DueUT = 10 * Day, Status = "open" });
        eng.Execute("reply_mail", new Dictionary<string, object> { { "email", "e42" }, { "decision", "accept" }, { "statement", "Delta 10 flew a full test: launch, orbit, splashdown and recovery in one day." } }, 20);
        var sent = s.Mail.FirstOrDefault(m => m.Outgoing);
        Assert(sent != null && sent.Body.Contains("flew a full test") && !sent.Body.Contains("reviewing what happened"), "the statement the assistant wrote is what gets sent: " + (sent != null ? sent.Body : "nothing"));
    }

    public static void TestAKerbalTheGameListsAsDeadIsDead()
    {
        var s = new NewsState();
        var eng = Offline(s);
        eng.Settings.CrewChatOn = true;
        // Lost before the mod was installed: no flights on record here.
        eng.SyncCrew(new CrewProfile { Name = "Bill Kerman", Trait = "Engineer", Status = "dead" });
        eng.SyncCrew(new CrewProfile { Name = "Bob Kerman", Trait = "Scientist", Status = "available" });
        Assert(s.Crew["Bill Kerman"].Dead && !s.Crew["Bob Kerman"].Dead, "dead on the game's roster is dead in the mod");
        Assert(!eng.CrewSend("Bill Kerman", "how are you doing?", 50), "the dead don't answer on Crew Line");
    }

    public static void TestDeepSeekSeesWithFlashAndDoesNotThinkOnOurTokens()
    {
        var p = Providers.Get("deepseek");
        Assert(Providers.CanSee(p, "deepseek-flash") && Providers.CanSee(p, "deepseek-v4-flash-vision-exp") && !Providers.CanSee(p, "deepseek-v4-pro"), "flash sees, pro does not");
        Assert(p.CheapModel == "deepseek-flash" && p.WriterModel == "deepseek-v4-pro", "the names DeepSeek's API lists today");
        var req = Providers.Build(p, null, "k", "deepseek-flash", "sys", "usr", 1000, true, new byte[] { 1, 2, 3 });
        Assert(req.Body.Contains("\"thinking\":{\"type\":\"disabled\"}") && req.Body.Contains("image_url") && req.Body.Contains("data:image/jpeg;base64,"), "thinking off, picture attached the way the docs show: " + req.Body);
        var other = Providers.Build(Providers.Get("mistral"), null, "k", "mistral-small-latest", "sys", "usr", 1000, true);
        Assert(!other.Body.Contains("thinking"), "other services are not sent DeepSeek's switch");
    }
}
