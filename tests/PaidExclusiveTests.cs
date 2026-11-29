using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using KerbalNews;
using KerbalNews.Web;

/// <summary>Paid exclusive interviews: cash offers after a big first, paid only once the interview has run, and what breaks them.</summary>
public static class PaidExclusiveTests
{
    const double Day = 21600;
    static void Assert(bool c, string m) { if (!c) throw new Exception("Assertion failed: " + m); }

    class World { public NewsEngine Eng; public NewsState S; public double Funds = 100000; public double Now; public List<MailMsg> Offers; }

    /// <summary>Marks the landing story as a big first, the way the firsts code does at ingest.</summary>
    static void MarkFirst(Story story, string what, params string[] crew)
    {
        var e = story.Events.First(x => x.Type == EventTypes.Landing);
        e.First = what;
        e.Significance = Math.Max(e.Significance, 96);
        foreach (var c in crew) if (!e.Crew.Contains(c)) e.Crew.Add(c);
    }

    /// <summary>An offline engine after a first crewed Mun landing: the coverage is out and the mail has arrived.</summary>
    static World FirstLanding(bool first = true)
    {
        var w = new World();
        var s = new NewsState();
        s.Profile.Name = "Kerbin Space Agency";
        var g = new GlobalSettings { OfflineMode = true };
        var eng = new NewsEngine(s, g, null, new SimpleClock(Day));
        eng.FundsAvailable = () => w.Funds;
        eng.ChangeFunds = (d, why) => w.Funds += d;
        eng.SyncCrew(new CrewProfile { Name = "Jebediah Kerman", Trait = "Pilot", Level = 2 });
        eng.SyncCrew(new CrewProfile { Name = "Bill Kerman", Trait = "Engineer", Level = 1 });
        eng.Tick(0, 0, true);
        eng.TrackLaunch("v1", CoreTests.Craft(), 10);
        eng.Ingest(CoreTests.Ev(EventTypes.Landing, 10, "v1", "Mun", "Jebediah Kerman"));
        eng.Tick(Day * 3, 1, true);
        // Whether this landing counts as a historic first is set here, whatever the engine decided at ingest.
        foreach (var st in s.Stories) foreach (var e in st.Events) e.First = "";
        if (first) MarkFirst(s.Stories.First(x => x.HasEvent(EventTypes.Landing)), "first kerbal to walk on the Mun", "Jebediah Kerman");
        eng.Tick(Day * 3.4, 2, true);
        eng.Tick(Day * 3.7, 3, true);
        w.Eng = eng; w.S = s; w.Now = Day * 3.7;
        w.Offers = s.Mail.Where(m => m.IsRoot && m.Kind == "press" && m.Ask == "interview" && m.Amount > 0).ToList();
        return w;
    }

    static Sites MakeSites(NewsEngine eng, Func<double> now)
    {
        var dir = Path.Combine(Directory.GetCurrentDirectory(), "GameData/KerbalNews/Sites");
        var sites = new Sites(eng, rel => { var p = Path.Combine(dir, rel); return File.Exists(p) ? File.ReadAllText(p) : null; });
        sites.Now = now;
        return sites;
    }

    static CrewAppearance Accept(World w, MailMsg offer)
    {
        w.Eng.MailQuick(offer.Id, "accept", "", w.Now);
        return w.S.Appearances.LastOrDefault(a => a.Id == offer.Ref);
    }

    static void Run(World w, double until)
    {
        for (double t = w.Now; t <= until; t += Day * 0.25) w.Eng.Tick(t, 5, true);
        w.Now = until;
    }

    public static void TestABigFirstBringsCashOffersPaidOnlyAfterTheInterviewRuns()
    {
        // No first, no money on the table.
        var plain = FirstLanding(false);
        Assert(plain.Offers.Count == 0, "an ordinary landing brings no cash offers");

        var w = FirstLanding();
        var s = w.S;
        Assert(w.Offers.Count == 2, "two outlets bid for the exclusive, got " + w.Offers.Count);
        Assert(w.Offers.All(o => o.Kerbal == "Jebediah Kerman" && o.Open && o.Amount >= 10000 && o.Amount % 1000 == 0), "both want Jeb, for round sums");
        Assert(w.Offers[0].Org != w.Offers[1].Org, "from different outlets");
        Assert(!s.Mail.Any(m => m.IsRoot && m.Ask == "interview" && m.Amount == 0 && m.Kerbal == "Jebediah Kerman"), "nobody asks for Jeb for free at the same time");
        var offer = w.Offers[0];
        var rival = w.Offers[1];
        Assert(offer.Body.Contains("√") && offer.Topic.Contains("first kerbal to walk on the Mun"), "the email names the money and the first: " + offer.Body);

        // The email page says what yes means.
        var sites = MakeSites(w.Eng, () => w.Now);
        var open = sites.Render(Sites.MailUrl(offer)).Html;
        Assert(!open.Contains("{{") && !open.Contains("Missing template") && open.Contains("√") && open.Contains("exclusive"), "the open offer explains the deal");

        // Accepting books the interview and pays nothing yet.
        double before = w.Funds;
        var ap = Accept(w, offer);
        Assert(ap != null && ap.Status == "scheduled" && ap.Outlets == offer.Org && ap.Kerbal == "Jebediah Kerman", "the interview is booked with that outlet");
        Assert(offer.Status == "accepted" && offer.Outcome.Contains("will be paid once the interview has run"), "accepted, payment pending: " + offer.Outcome);
        Assert(w.Funds == before, "no money on acceptance");
        Assert(Math.Abs(offer.ExclusiveUntil - (ap.AtUT + 10 * Day)) < 1, "exclusive for ten days after the interview");
        Assert(rival.Status == "declined" && rival.Outcome.StartsWith("Withdrawn") && s.Mail.Any(m => m.Thread == rival.Id && !m.Outgoing && m.Body.Contains("withdrawn")), "the other bidder pulls out");
        Assert(w.Eng.LiveExclusive("Jebediah Kerman", w.Now) == offer, "the exclusive is live");
        Assert(w.Eng.ExclusiveWarning("Jebediah Kerman", rival.Org, w.Now).Contains("paid exclusive") && w.Eng.ExclusiveWarning("Jebediah Kerman", offer.Org, w.Now) == "", "a warning before giving Jeb to anyone else");
        var crewPage = sites.Render("crewline.kb/chat?k=Jebediah%20Kerman").Html;
        Assert(!crewPage.Contains("{{") && !crewPage.Contains("Missing template"), "crew page renders with a live exclusive");

        // Still nothing just before the interview.
        Run(w, ap.AtUT - 0.3 * Day);
        Assert(w.Funds == before && offer.Status == "accepted", "nothing is paid before the interview");

        // The interview runs; the fee follows once it is verified (its article, or two days at the latest).
        Run(w, ap.AtUT + 2.6 * Day);
        Assert(ap.Status == "done", "the interview took place");
        Assert(offer.Status == "done" && offer.Outcome.StartsWith("Paid"), "paid after the interview: " + offer.Status + " / " + offer.Outcome);
        Assert(w.Funds == before + offer.Amount, "the fee arrived once, exactly: " + (w.Funds - before) + " vs " + offer.Amount);
        Assert(s.Mail.Any(m => m.Thread == offer.Id && !m.Outgoing && m.Body.Contains("has been paid")), "the outlet confirms the payment by email");
        Run(w, w.Now + 1 * Day);
        Assert(w.Funds == before + offer.Amount, "never paid twice");

        // Saved and loaded.
        var n = new DataNode("K"); s.Save(n);
        var back = NewsState.Load(n).Mail.First(m => m.Id == offer.Id);
        Assert(back.Ref == offer.Ref && Math.Abs(back.ExclusiveUntil - offer.ExclusiveUntil) < 1 && back.Amount == offer.Amount && back.Status == "done", "the deal round-trips");

        // Breaking the exclusive after the money came: the money stays, the outlet hits back.
        int stories = s.Stories.Count;
        string res = w.Eng.Execute("schedule_appearance", new Dictionary<string, object> { { "kerbal", "Jebediah Kerman" }, { "kind", "interview" }, { "outlet", rival.Org }, { "when", "tomorrow" }, { "topic", "the Mun" } }, w.Now);
        Assert(res.Contains("Careful") && res.Contains("paid exclusive"), "booking a rival warns first: " + res);
        var second = s.Appearances.Last();
        Run(w, second.AtUT + 0.3 * Day);
        Assert(second.Status == "done" && offer.Outcome.StartsWith("Broken exclusive after payment"), "broken after payment: " + offer.Outcome);
        Assert(w.Funds == before + offer.Amount, "the fee is kept");
        Assert(s.Stories.Count > stories + 1, "the outlet writes about the broken exclusive");
        Assert(w.Eng.LiveExclusive("Jebediah Kerman", w.Now) == null, "the exclusive is over");
    }

    public static void TestABrokenOrCancelledExclusivePaysNothing()
    {
        // Another outlet gets the kerbal first: the fee is withdrawn.
        var w = FirstLanding();
        var offer = w.Offers[0];
        var other = w.S.Mail.Select(m => m.Org).Concat(new[] { "herald", "observer", "knn" }).First(o => !string.IsNullOrEmpty(o) && o != offer.Org && o != "council" && Outlets.Get(o) != null);
        double before = w.Funds;
        var ap = Accept(w, offer);
        Assert(ap != null, "booked");
        w.S.Appearances.Add(new CrewAppearance { Id = "x1", Kerbal = "Jebediah Kerman", Kind = "interview", Outlets = other, Topic = "the Mun", BookedUT = w.Now, AtUT = ap.AtUT - 0.5 * Day });
        Run(w, ap.AtUT + 3 * Day);
        Assert(offer.Status == "done" && offer.Outcome.StartsWith("Broken exclusive:"), "the exclusive was broken before it ran: " + offer.Outcome);
        Assert(w.Funds == before, "no fee for a broken exclusive, even though the booked interview still ran");
        Assert(w.S.Mail.Any(m => m.Thread == offer.Id && !m.Outgoing && m.Body.Contains("withdrawn")), "the outlet says so by email");

        // Cancelled by the agency: no interview, no fee.
        w = FirstLanding();
        offer = w.Offers[0];
        before = w.Funds;
        ap = Accept(w, offer);
        w.Eng.Execute("cancel_appearance", new Dictionary<string, object> { { "appearance", ap.Id } }, w.Now);
        Run(w, ap.AtUT + 3 * Day);
        Assert(ap.Status == "cancelled" && offer.Status == "done" && offer.Outcome.Contains("never paid"), "cancelled: " + offer.Outcome);
        Assert(w.Funds == before, "no fee after a cancellation");

        // The kerbal cannot attend: no fee, and the outlet is not angry.
        w = FirstLanding();
        offer = w.Offers[0];
        before = w.Funds;
        ap = Accept(w, offer);
        w.S.Crew["Jebediah Kerman"].Dead = true;
        Run(w, ap.AtUT + 3 * Day);
        Assert(ap.Status == "cancelled" && offer.Outcome.Contains("could not take place") && w.Funds == before, "no-show pays nothing: " + offer.Outcome);

        // Sending a different kerbal: the interview happens, but it is not what they paid for.
        w = FirstLanding();
        offer = w.Offers[0];
        before = w.Funds;
        w.Eng.MailQuick(offer.Id, "other", "Bill Kerman", w.Now);
        Assert(offer.Status == "accepted" && offer.Amount == 0 && offer.Outcome.Contains("unpaid"), "a substitute is unpaid: " + offer.Outcome);
        Run(w, w.Now + 5 * Day);
        Assert(w.Funds == before, "no fee for a substitute");

        // An offer nobody answers simply lapses.
        w = FirstLanding();
        offer = w.Offers[0];
        before = w.Funds;
        Run(w, offer.DueUT + 1 * Day);
        Assert(offer.Status == "expired" && w.Funds == before, "an ignored offer lapses: " + offer.Status);
    }
}
