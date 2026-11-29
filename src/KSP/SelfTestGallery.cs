using System;
using System.Collections;
using System.Linq;
using KerbalNews.Web;
using UnityEngine;

namespace KerbalNews.KSP
{
    /// <summary>Self-test steps for the gallery's Trash and for what the press does with released pictures.</summary>
    public partial class SelfTest
    {
        IEnumerator GalleryCheck(NewsSystem sys, Browser br, double now)
        {
            var eng = sys.Engine;
            var s = eng.State;
            // Delete, Trash, restore: on a throwaway record, so no real picture is touched.
            var tmp = eng.AddShot("selftest-missing.jpg", now - 50, "", "", "", "");
            yield return Go(Sites.GalleryHost);
            br.Act("action:shot-delete/" + tmp.Id, null);
            yield return Go(Sites.GalleryHost);
            string html = sys.Sites.Render(Sites.GalleryHost).Html;
            Check(tmp.Deleted && html.Contains("Trash (1)") && html.Contains("action:shot-restore/" + tmp.Id), "gallery: a deleted picture moves to the Trash");
            br.ScrollTo(1);   // the Trash is at the bottom of the page
            yield return new WaitForSeconds(0.3f);
            yield return Shot("gallery-trash");
            br.Act("action:shot-restore/" + tmp.Id, null);
            Check(!tmp.Deleted, "gallery: restore brings it back");
            s.Gallery.Remove(tmp);

            // A first picture from a new world becomes a story about the photo; the next one waits for the roundup.
            // Everything here is put back afterwards, so the rest of the test sees the news it expects.
            var jobs0 = s.CommunityJobs.ToList();
            var forum0 = s.Forum.ToList();
            var stories0 = s.Stories.ToList();
            var pending0 = s.WorldPending.ToList();
            bool seenBefore = s.WorldSeen.ContainsKey("photo:Minmus:surface");
            var first = eng.AddShot("selftest-minmus-1.jpg", now - 40, "selftest-photo", "Selftest Lander", "Minmus", "LANDED");
            eng.ReleaseShot(first.Id, "First light on Minmus", now - 30);
            var story = s.Stories.FirstOrDefault(x => x.Shots.Contains(first.Id));
            Check(story != null || seenBefore, "gallery: the first released picture from a world gets a story of its own" + (story != null ? ": " + story.TipHeadline : ""));
            var fan = s.Forum.FirstOrDefault(t => t.Kind == "photo" && t.Image == first.File);
            Check(fan != null || !eng.Settings.SiteOn("snackboard"), "gallery: a fan shares the released picture on Snackboard" + (fan != null ? ": " + fan.Title : ""));
            var second = eng.AddShot("selftest-minmus-2.jpg", now - 20, "selftest-photo", "Selftest Lander", "Minmus", "LANDED");
            eng.ReleaseShot(second.Id, "Second frame", now - 10);
            Check(eng.Settings.WorldNews <= 0 || s.WorldPending.Any(f => f.Kind == "photo" && f.Shot == second.Id), "gallery: the next picture from the same place waits for the background roundup");
            eng.DeleteShot(first.Id, now);
            eng.DeleteShot(second.Id, now);
            Check(!s.Stories.Any(x => x.Status == StoryStatus.Pending && (x.Shots.Contains(first.Id) || x.Shots.Contains(second.Id))) && !s.WorldPending.Any(f => f.Shot == first.Id || f.Shot == second.Id),
                "gallery: deleting a picture pulls it from pending news");
            s.Gallery.Remove(first);
            s.Gallery.Remove(second);
            s.CommunityJobs.Clear(); s.CommunityJobs.AddRange(jobs0);
            s.Forum.Clear(); s.Forum.AddRange(forum0);
            s.Stories.Clear(); s.Stories.AddRange(stories0);
            s.WorldPending.Clear(); s.WorldPending.AddRange(pending0);
            if (!seenBefore) s.WorldSeen.Remove("photo:Minmus:surface");
        }
    }
}
