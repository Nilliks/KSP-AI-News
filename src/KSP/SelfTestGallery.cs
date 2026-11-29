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
            yield return Shot("gallery-trash");
            br.Act("action:shot-restore/" + tmp.Id, null);
            Check(!tmp.Deleted, "gallery: restore brings it back");
            s.Gallery.Remove(tmp);

            // A first picture from a new world becomes a story about the photo; the next one waits for the roundup.
            var first = eng.AddShot("demo-mun-arrow.jpg", now - 40, "demo1", "Mun Arrow", "Minmus", "LANDED");
            eng.ReleaseShot(first.Id, "First light on Minmus", now - 30);
            var story = s.Stories.FirstOrDefault(x => x.Shots.Contains(first.Id));
            Check(story != null, "gallery: the first released picture from a world gets a story of its own" + (story != null ? ": " + story.TipHeadline : ""));
            var fan = s.Forum.FirstOrDefault(t => t.Kind == "photo" && t.Image == first.File);
            Check(fan != null || !eng.Settings.SiteOn("snackboard"), "gallery: a fan shares the released picture on Snackboard" + (fan != null ? ": " + fan.Title : ""));
            var second = eng.AddShot("demo-mun-arrow.jpg", now - 20, "demo1", "Mun Arrow", "Minmus", "LANDED");
            eng.ReleaseShot(second.Id, "Second frame", now - 10);
            Check(eng.Settings.WorldNews <= 0 || s.WorldPending.Any(f => f.Kind == "photo" && f.Shot == second.Id), "gallery: the next picture from the same place waits for the background roundup");
            // Tidy up, so the rest of the test sees the news it expects.
            eng.DeleteShot(first.Id, now);
            eng.DeleteShot(second.Id, now);
            s.Gallery.Remove(first);
            s.Gallery.Remove(second);
            if (fan != null) s.Forum.Remove(fan);
            s.CommunityJobs.RemoveAll(j => fan != null && j.Target == "t:" + fan.Id);
            Check(!s.Stories.Any(x => x.Shots.Count > 0) && !s.WorldPending.Any(f => f.Kind == "photo"), "gallery: deleting a picture pulls it from pending news");
        }
    }
}
