using System;
using System.Collections.Generic;
using System.Linq;

namespace KerbalNews
{
    /// <summary>
    /// Paid exclusive interviews. After a big first, outlets write to the director offering money for an exclusive interview with a
    /// kerbal who made it. Accepting books the interview; the fee is paid only once the interview has run and its article exists.
    /// "Exclusive" means no other outlet gets that kerbal before the interview or for ExclusiveDays after it.
    /// No AI calls of its own: the offers ride in the story's mail, and the follow-up mails are plain text.
    /// </summary>
    public partial class NewsEngine
    {
        public const double ExclusiveDays = 10;

        static bool IsPaidOffer(MailMsg m) { return m != null && m.IsRoot && m.Ask == "interview" && m.Amount > 0; }

        /// <summary>An outlet that was sold an exclusive and saw it broken does not offer money again for a good while.</summary>
        bool ExclusiveBurned(string outlet, double ut)
        {
            return State.Mail.Any(m => IsPaidOffer(m) && m.Org == outlet && m.Outcome.StartsWith("Broken exclusive") && ut - m.UT < 60 * Day);
        }

        /// <summary>The cash offers a big first brings: up to two outlets, each after a kerbal who made the first.</summary>
        List<MailMsg> PaidOffers(Story story, List<OutletDef> outlets, double ut)
        {
            var list = new List<MailMsg>();
            if (story == null || story.FirstCrew == null || string.IsNullOrEmpty(story.FirstWhat)) return list;
            var crew = story.FirstCrew.Select(n => { CrewFame c; return State.Crew.TryGetValue(n, out c) ? c : null; }).Where(c => c != null && !c.Dead).Distinct().OrderByDescending(c => c.Fame).ToList();
            if (crew.Count == 0) return list;
            int i = 0;
            foreach (var o in outlets.Where(o => !ExclusiveBurned(o.Id, ut)).Take(2))
            {
                var c = crew[i++ % crew.Count];
                if (State.Mail.Any(m => IsPaidOffer(m) && m.Org == o.Id && m.Kerbal == c.Name && (m.Open || m.Status == "accepted"))) continue;
                var m2 = Press(o, "interview", c.Name, story.FirstWhat, story, ut, 3);
                m2.Amount = Math.Round((15000 + story.Significance * 700 + c.Fame * 250) * (0.8 + mailRng.NextDouble() * 0.5) / 1000) * 1000;
                list.Add(m2);
            }
            return list;
        }

        /// <summary>The paid exclusive that covers a kerbal right now, if any (accepted and not yet run, or run and still inside its window).</summary>
        public MailMsg LiveExclusive(string kerbal, double ut)
        {
            return State.Mail.FirstOrDefault(m => IsPaidOffer(m) && m.Kerbal == kerbal && m.Ref != "" && m.ExclusiveUntil >= ut && (m.Status == "accepted" || m.Status == "done" && m.Outcome.StartsWith("Paid")));
        }

        /// <summary>What the director should know before giving a kerbal to another outlet, or "".</summary>
        public string ExclusiveWarning(string kerbal, string outletIds, double ut)
        {
            var m = LiveExclusive(kerbal, ut);
            if (m == null || (outletIds ?? "") == m.Org) return "";
            return FirstName(kerbal) + " has a paid exclusive with " + Outlets.NameOf(m.Org) + " (√" + Money(m.Amount) + ") until " + Clock.FormatDate(m.ExclusiveUntil) + ". Talking to anyone else before then breaks it: "
                + (m.Status == "accepted" ? "the fee is lost" : "the money stays, but the reporter will hold it against you and write about it") + ".";
        }

        /// <summary>Accepted in Kmail: the booked interview is tied to the offer, and rival offers for the same kerbal are withdrawn.</summary>
        string PaidAccepted(MailMsg m, CrewAppearance ap, bool sameKerbal, double ut)
        {
            if (ap == null) return "";
            m.Ref = ap.Id;
            if (!sameKerbal)
            {
                string was = Money(m.Amount);
                m.Amount = 0;
                return " The √" + was + " was for the kerbal they asked for, so this interview is unpaid.";
            }
            m.ExclusiveUntil = ap.AtUT + ExclusiveDays * Day;
            foreach (var other in State.Mail.Where(x => x != m && IsPaidOffer(x) && x.Open && x.Kerbal == m.Kerbal).ToList())
            {
                other.Status = "declined";
                other.Outcome = "Withdrawn: the exclusive went to " + Outlets.NameOf(m.Org) + ".";
                AddMail(new MailMsg { Thread = other.Id, Kind = "press", Org = other.Org, From = other.From, FromAddr = other.FromAddr, Subject = "Re: " + other.Subject, Body = "Director,\n\nWe hear " + Outlets.NameOf(m.Org) + " got the exclusive with " + m.Kerbal + ". Our offer is withdrawn. Next time, call us first.\n\n" + other.From, UT = ut + 0.1 * Day });
            }
            string warn = "";
            var clash = State.Appearances.FirstOrDefault(x => x != ap && x.Status == "scheduled" && x.Kerbal == m.Kerbal && x.Outlets != m.Org && x.AtUT <= m.ExclusiveUntil);
            if (clash != null) warn = " Careful: " + FirstName(m.Kerbal) + " is also booked with " + string.Join(", ", clash.Outlets.Split(',').Select(Outlets.NameOf).ToArray()) + " on " + Clock.FormatDate(clash.AtUT) + ". If that goes ahead, the exclusive is broken. Cancel it to keep the fee.";
            return " √" + Money(m.Amount) + " will be paid once the interview has run. Until " + Clock.FormatDate(m.ExclusiveUntil) + " no other outlet may interview " + FirstName(m.Kerbal) + "." + warn;
        }

        MailMsg PaidMailFor(CrewAppearance ap) { return ap == null ? null : State.Mail.FirstOrDefault(m => IsPaidOffer(m) && m.Ref == ap.Id && m.Status == "accepted"); }

        void PaidNote(MailMsg m, string body, double ut)
        {
            AddMail(new MailMsg { Thread = m.Id, Kind = "press", Org = m.Org, From = m.From, FromAddr = m.FromAddr, Subject = "Re: " + m.Subject, Body = "Director,\n\n" + body + "\n\n" + m.From, UT = ut + 0.05 * Day });
        }

        /// <summary>The interview ran and was verified (its article exists, or two days have passed since it took place): the fee arrives.</summary>
        void PayExclusive(CrewAppearance ap, double ut, string headline)
        {
            var m = PaidMailFor(ap);
            if (m == null || ap.Status != "done") return;
            m.Status = "done";
            if (!double.IsNaN(FundsAvailable())) ChangeFunds(m.Amount, "Exclusive interview fee from " + Outlets.NameOf(m.Org));
            var d = Log("interview fee", Outlets.NameOf(m.Org) + " paid √" + Money(m.Amount) + " for the exclusive interview with " + m.Kerbal, m.Amount, false, ut);
            d.Target = m.Org;
            m.Outcome = "Paid: √" + Money(m.Amount) + " from " + Outlets.NameOf(m.Org) + " after the interview with " + m.Kerbal + " ran" + (headline != "" ? " as \"" + headline + "\"" : "") + ". Exclusive until " + Clock.FormatDate(m.ExclusiveUntil) + ".";
            PaidNote(m, "The interview with " + m.Kerbal + (headline != "" ? " ran as \"" + headline + "\"" : " has run") + ". As agreed, √" + Money(m.Amount) + " has been paid to the agency. A reminder that our exclusive holds until " + Clock.FormatDate(m.ExclusiveUntil) + ".", ut);
            CrewFame c;
            if (State.Crew.TryGetValue(m.Kerbal, out c)) CrewLine(c, "note", Outlets.NameOf(m.Org) + " paid the agency √" + Money(m.Amount) + " for the exclusive.", ut);
            AssistantSay("result", "Update: " + Outlets.NameOf(m.Org) + " paid √" + Money(m.Amount) + " for the exclusive with " + m.Kerbal + ".", ut);
            RaiseCommunity();
        }

        /// <summary>Interviews that took place but whose article is slow to appear still count as having happened.</summary>
        void TickPaidExclusives(double ut)
        {
            foreach (var m in State.Mail.Where(x => IsPaidOffer(x) && x.Status == "accepted" && x.Ref != "").ToList())
            {
                var ap = State.Appearances.FirstOrDefault(a => a.Id == m.Ref);
                if (ap != null && ap.Status == "done" && ut > ap.AtUT + 2 * Day) PayExclusive(ap, ut, "");
            }
        }

        /// <summary>The booked interview never happened: no fee. A cancellation by the agency costs goodwill; a kerbal who could not attend does not.</summary>
        void PaidInterviewOff(CrewAppearance ap, bool byAgency, double ut)
        {
            var m = PaidMailFor(ap);
            if (m == null) return;
            m.Status = "done";
            m.ExclusiveUntil = -1;
            m.Outcome = byAgency ? "You cancelled the interview, so the √" + Money(m.Amount) + " was never paid." : "The interview could not take place, so the √" + Money(m.Amount) + " was never paid.";
            if (byAgency) Tie(m.Org, m.From, -1, "had a paid exclusive with " + m.Kerbal + " cancelled", ut);
            PaidNote(m, byAgency ? "We held the page for " + m.Kerbal + " and you pulled out. No interview, no fee. We will remember this." : "We understand the interview with " + m.Kerbal + " cannot take place. There is of course no fee. We are sorry it came to this.", ut);
        }

        /// <summary>Another outlet got the kerbal: any paid exclusive that covers them is broken.</summary>
        void CheckExclusives(CrewAppearance ap, double ut)
        {
            foreach (var m in State.Mail.Where(x => IsPaidOffer(x) && x.Kerbal == ap.Kerbal && x.Ref != "" && x.Ref != ap.Id && x.ExclusiveUntil >= ut).ToList())
            {
                if (ap.Outlets == m.Org) continue;
                bool paid = m.Status == "done" && m.Outcome.StartsWith("Paid");
                if (!paid && m.Status != "accepted") continue;
                string rival = string.Join(", ", ap.Outlets.Split(',').Where(o => o != m.Org).Select(Outlets.NameOf).ToArray());
                m.ExclusiveUntil = -1;
                if (!paid)
                {
                    m.Status = "done";
                    m.Outcome = "Broken exclusive: " + m.Kerbal + " spoke to " + rival + " first, so " + Outlets.NameOf(m.Org) + " withdrew the √" + Money(m.Amount) + ".";
                    Tie(m.Org, m.From, -2, "was promised an exclusive with " + m.Kerbal + " that went to " + rival, ut);
                    PaidNote(m, "We agreed an exclusive with " + m.Kerbal + ", and today " + rival + " has them. That is not an exclusive. The √" + Money(m.Amount) + " is withdrawn.", ut);
                }
                else
                {
                    m.Outcome = "Broken exclusive after payment: " + m.Kerbal + " spoke to " + rival + " inside the exclusive window. You keep the √" + Money(m.Amount) + ", but " + Outlets.NameOf(m.Org) + " will not pay for an exclusive again soon.";
                    Tie(m.Org, m.From, -3, "paid for an exclusive with " + m.Kerbal + " and saw it broken", ut);
                    PaidNote(m, "We paid √" + Money(m.Amount) + " for an exclusive with " + m.Kerbal + ". Days later " + rival + " has the same kerbal. Our readers will hear how " + AgencyName + " keeps its word.", ut);
                    Tip(m.Org, Outlets.NameOf(m.Org) + " paid " + AgencyName + " for an exclusive interview with " + m.Kerbal + ", and within days the agency gave the same kerbal to " + rival + ". A short, pointed piece about the agency selling an exclusive and breaking it.", AgencyName + " sold us an exclusive, then broke it", "", 24, ut + 0.5 * Day, "news");
                }
                RaiseCommunity();
            }
        }
    }
}
