using System;
using System.IO;
using System.Linq;
using KerbalNews;
using KerbalNews.Web;

public static class PressPhotoTests
{
    static void Assert(bool c, string m) { if (!c) throw new Exception("Assertion failed: " + m); }

    public static void TestPressShotsBecomeNewsPhotos()
    {
        double day = 21600;
        var s = new NewsState();
        var clock = new SimpleClock(day);
        var eng = new NewsEngine(s, new GlobalSettings { OfflineMode = true }, null, clock);
        var removed = new System.Collections.Generic.List<string>();
        eng.PressShotRemoved += f => removed.Add(f);
        eng.Tick(0, 0, true);
        eng.TrackLaunch("v1", new CraftSnapshot { VesselName = "Big Bertha", Parts = 120, MassTons = 210, HeightM = 48, Stages = 4 }, 100);
        s.SetSilent("v1", true);
        var pad = eng.AddPressShot("press-pad.jpg", 50, "v1", "Big Bertha", "Kerbin", "PRELAUNCH", "pad", "Gus Kerman for Kerbin Daily Herald, 1200 mm from the bay causeway, about 3.2 km away");
        Assert(pad.Public && pad.IsPress && pad.Caption.Contains("launch pad"), "press shot is public with a caption");
        var thread = s.Forum.FirstOrDefault(t => t.Image == "press-pad.jpg");
        Assert(thread != null && thread.Title.Contains("isn't saying"), "a spotter posts the silent craft on Snackboard");
        Assert(s.CommunityJobs.Any(j => j.Target == "t:" + thread.Id), "the post draws replies");
        eng.AddPressShot("press-pad2.jpg", 60, "v1", "Big Bertha", "Kerbin", "PRELAUNCH", "pad", "x");
        Assert(s.Forum.Count(t => t.Image != "") == 1, "one spotter post per moment");
        Assert(eng.HasPressShot("v1", "pad") && !eng.HasPressShot("v1", "liftoff"), "HasPressShot");

        eng.Ingest(new NewsEvent { Type = EventTypes.Launch, UT = 100, VesselId = "v1", VesselName = "Big Bertha", Body = "Kerbin" });
        eng.Ingest(new NewsEvent { Type = EventTypes.Failure, UT = 150, VesselId = "v1", VesselName = "Big Bertha", Body = "Kerbin", Detail = "exploded" });
        eng.AddPressShot("press-lift.jpg", 102, "v1", "Big Bertha", "Kerbin", "FLYING", "liftoff", "y");
        eng.AddPressShot("press-boom.jpg", 151, "v1", "Big Bertha", "Kerbin", "FLYING", "explosion", "z");
        for (int i = 0; i < 8; i++) eng.AddPressShot("press-asc" + i + ".jpg", 120 + i, "v1", "Big Bertha", "Kerbin", "FLYING", "ascent", "w");
        Assert(s.Gallery.Count(g => g.IsPress && g.VesselId == "v1") == NewsEngine.MaxPressShotsPerVessel, "press shots are capped per vessel");
        Assert(removed.Count > 0 && removed.All(f => f.StartsWith("press-asc") || f == "press-pad2.jpg"), "ascent shots go first: " + string.Join(",", removed.ToArray()));
        Assert(s.Gallery.Any(g => g.File == "press-boom.jpg") && s.Gallery.Any(g => g.File == "press-pad.jpg"), "key moments are kept");

        var story = s.Stories.First(x => x.VesselId == "v1");
        string prompt = PromptBuilder.User(story, CoveragePlan.For(story), s, null, clock, day * 2);
        Assert(prompt.Contains("Press photographers got pictures") && prompt.Contains("breaks apart"), "writers know about the photos");
        eng.Tick(day * 3, 1, true);
        var arts = s.Articles.Where(a => a.StoryId == story.Id).ToList();
        Assert(arts.Count > 0 && arts.All(a => a.Image == "gallery:press-boom.jpg"), "failure coverage runs the explosion photo: " + string.Join(",", arts.Select(a => a.Image).ToArray()));

        string dir = Path.Combine(Directory.GetCurrentDirectory(), "GameData/KerbalNews/Sites");
        var sites = new Sites(eng, rel => { var p = Path.Combine(dir, rel); return File.Exists(p) ? File.ReadAllText(p) : null; });
        double now = day * 3;
        sites.Now = () => now;
        var art = sites.Render(Sites.ArticleUrl(arts[0])).Html;
        Assert(art.Contains("kbshot:press-boom.jpg") && art.Contains("Photo: z"), "article shows the press photo and its credit");
        Assert(sites.Render(Sites.ForumHost + "/t/" + thread.Id).Html.Contains("kbshot:press-pad.jpg"), "spotter thread shows the photo");
        var gal = sites.Render(Sites.GalleryHost).Html;
        Assert(gal.Contains("Seen by the press") && gal.Contains("kbshot:press-lift.jpg"), "gallery lists press photos");

        var node = new DataNode("NEWS");
        s.Save(node);
        var back = NewsState.Load(node);
        var g2 = back.Gallery.First(g => g.File == "press-boom.jpg");
        Assert(g2.IsPress && g2.Kind == "explosion" && g2.Credit == "z", "press shot fields saved");
        Assert(back.Forum.Any(t => t.Image == "press-pad.jpg"), "thread image saved");

        var gs = new GlobalSettings { PressPhotos = false };
        var sn = new DataNode("S"); var sec = new DataNode("K");
        gs.Save(sn, sec);
        Assert(!GlobalSettings.Load(sn, sec).PressPhotos, "press photo setting saved");
    }
}

public static class GalleryPhotoTests
{
    static void Assert(bool c, string m) { if (!c) throw new Exception("Assertion failed: " + m); }
    const double Day = 21600;

    static NewsEngine Make(out NewsState s, out SimpleClock clock)
    {
        s = new NewsState();
        clock = new SimpleClock(Day);
        var eng = new NewsEngine(s, new GlobalSettings { OfflineMode = true }, null, clock);
        eng.Tick(0, 0, true);
        return eng;
    }

    static Sites SitesFor(NewsEngine eng, Func<double> now)
    {
        string dir = Path.Combine(Directory.GetCurrentDirectory(), "GameData/KerbalNews/Sites");
        var sites = new Sites(eng, rel => { var p = Path.Combine(dir, rel); return File.Exists(p) ? File.ReadAllText(p) : null; });
        sites.Now = now;
        return sites;
    }

    public static void TestDeletedPhotosGoToTrashAndPrintedOnesStayPrinted()
    {
        NewsState s; SimpleClock clock;
        var eng = Make(out s, out clock);
        var gone = new System.Collections.Generic.List<string>();
        eng.ShotFileRemoved += f => gone.Add(f);
        eng.TrackLaunch("v1", new CraftSnapshot { VesselName = "Delta 10", Parts = 80, MassTons = 120, HeightM = 30, Stages = 3 }, 100);
        eng.Ingest(new NewsEvent { Type = EventTypes.Launch, UT = 100, VesselId = "v1", VesselName = "Delta 10", Body = "Kerbin" });
        var used = eng.AddShot("climb.jpg", 150, "v1", "Delta 10", "Kerbin", "FLYING");
        var spare = eng.AddShot("spare.jpg", 160, "v1", "Delta 10", "Kerbin", "FLYING");
        var priv = eng.AddShot("private.jpg", 170, "", "", "", "");
        eng.ReleaseShot(used.Id, "Delta 10 climbing over the coast", 200);
        eng.Tick(Day * 3, 1, true);
        var arts = s.Articles.Where(a => a.Image == "gallery:climb.jpg").ToList();
        Assert(arts.Count > 0, "the released photo runs with the launch story");
        eng.ReleaseShot(spare.Id, "Second frame", Day * 3);

        double now = Day * 3;
        var sites = SitesFor(eng, () => now);
        string gal = sites.Render(Sites.GalleryHost).Html;
        Assert(gal.Contains("action:shot-delete/" + used.Id) && gal.Contains("Ran in " + arts.Count + " article") && gal.Contains("Not picked up yet"), "tiles show Delete and whether the press used them");
        Assert(!gal.Contains("Trash ("), "no Trash section while it is empty");
        var gp = sites.Render(Sites.GalleryHost);
        var root = Html.Parse(gp.Html);
        Css.Apply(root, Css.Parse(gp.Css));
        var lay = Layout.Run(root, 1000, CommunityTests.FakeMeasure);
        var img = lay.Images.First(i => i.Src == "kbshot:climb.jpg");
        var del = lay.Texts.First(t => t.Plain.Trim() == "Delete" && t.X > img.X);
        var cap = lay.Texts.First(t => t.Plain.Contains("climbing over the coast"));
        Assert(img.W > 250 && img.W <= 300 && cap.Y >= img.Y + img.H - 1 && del.Y > cap.Y && del.X > img.X + img.W / 2 && del.X + del.W <= img.X + img.W + 8, "Delete sits under the picture, on the right: img " + img.X + "," + img.Y + " " + img.W + "x" + img.H + " cap " + cap.Y + " del " + del.X + "," + del.Y);
        Assert(sites.Render(Sites.ArticleUrl(arts[0])).Html.Contains("Photo: " + eng.AgencyName + " handout"), "agency pictures are credited as handouts");

        Assert(sites.Handle("shot-delete/" + used.Id + "/open", null).Navigate == Sites.GalleryHost, "deleting from the photo page goes back to the gallery");
        sites.Handle("shot-delete/" + spare.Id, null);
        sites.Handle("shot-delete/" + priv.Id, null);
        Assert(used.Deleted && spare.Deleted && priv.Deleted, "deleted");
        gal = sites.Render(Sites.GalleryHost).Html;
        Assert(gal.Contains("Trash (3)") && gal.Contains("action:shot-restore/" + used.Id) && gal.Contains("Nothing released yet") && gal.Contains("No private shots"), "deleted pictures move to the Trash");
        Assert(eng.LiveShot(used.Id) == null && eng.ShotOf("g:" + used.Id) == null && !eng.ReleaseShot(priv.Id, "x", now), "a deleted picture can't be used or released");
        Assert(!sites.Render(Sites.PressHost).Html.Contains("kbshot:climb.jpg"), "the press room no longer offers it");
        var story2 = new Story { Id = "sx", Kind = "mission", VesselId = "v1", PublishUT = now };
        Assert(eng.ShotsFor(story2).Count == 0, "new stories don't pick a deleted picture");
        string art = sites.Render(Sites.ArticleUrl(arts[0])).Html;
        Assert(art.Contains("kbshot:climb.jpg") && art.Contains("Delta 10 climbing over the coast"), "the article that printed it keeps the picture and caption");

        sites.Handle("shot-restore/" + spare.Id, null);
        Assert(!spare.Deleted && eng.ShotsFor(story2).Contains(spare), "restore brings it back");

        var node = new DataNode("NEWS");
        s.Save(node);
        var back = NewsState.Load(node);
        Assert(back.Gallery.First(g => g.Id == used.Id).Deleted && !back.Gallery.First(g => g.Id == spare.Id).Deleted, "the Trash is saved");

        sites.Handle("shots-empty-trash", null);
        Assert(gone.Count == 1 && gone[0] == "private.jpg", "emptying deletes unused files and keeps printed ones: " + string.Join(",", gone.ToArray()));
        Assert(used.Purged && priv.Purged && s.Gallery.Contains(used), "a stub stays so credits and imports still work");
        gal = sites.Render(Sites.GalleryHost).Html;
        Assert(!gal.Contains("Trash (") && !gal.Contains("climb.jpg"), "emptied pictures are gone from the gallery");
        Assert(sites.Render(Sites.ArticleUrl(arts[0])).Html.Contains("kbshot:climb.jpg"), "still printed after emptying the Trash");
        Assert(!eng.RestoreShot(used.Id), "no restore after emptying");
        Assert(!eng.DeleteShot(eng.AddPressShot("press.jpg", now, "v1", "Delta 10", "Kerbin", "FLYING", "ascent", "x").Id, now), "press photographers' shots can't be deleted");
    }

    public static void TestReleasedPhotosMakeNewsBySize()
    {
        NewsState s; SimpleClock clock;
        var eng = Make(out s, out clock);
        eng.Settings.WorldNews = 2;
        var pad = eng.AddShot("pad.jpg", 50, "v1", "Mun Arrow", "Kerbin", "PRELAUNCH");
        Assert(eng.PhotoMagnitude(pad, 60) == 0, "a pad picture is routine");
        eng.ReleaseShot(pad.Id, "On the pad", 60);
        Assert(!s.Stories.Any(x => x.Shots.Count > 0) && !s.WorldPending.Any(f => f.Kind == "photo"), "routine pictures make no articles");

        var first = eng.AddShot("mun1.jpg", Day * 2, "v1", "Mun Arrow", "Mun", "LANDED");
        eng.ReleaseShot(first.Id, "Red morning", Day * 2);
        var story = s.Stories.FirstOrDefault(x => x.Shots.Contains(first.Id));
        Assert(story != null && story.Kind == "tip" && story.Topic.Contains("first picture the agency has ever released from the surface of Mun") && story.Topic.Contains("Red morning"), "the first picture from a world is a story of its own");
        Assert(story.Significance > 35 && story.Significance < 60, "sized by the destination: " + story.Significance);
        var fan = s.Forum.FirstOrDefault(t => t.Image == "mun1.jpg");
        Assert(fan != null && fan.Kind == "photo" && fan.Body.Contains("handout") && s.CommunityJobs.Any(j => j.Target == "t:" + fan.Id), "a fan shares it on Snackboard");

        var second = eng.AddShot("mun2.jpg", Day * 2 + 10, "v1", "Mun Arrow", "Mun", "LANDED");
        eng.ReleaseShot(second.Id, "Flag and footprints", Day * 2 + 20);
        var fact = s.WorldPending.FirstOrDefault(f => f.Kind == "photo" && f.Shot == second.Id);
        Assert(fact != null && s.Stories.Count(x => x.Shots.Count > 0) == 1 && !fact.Text.Contains("first picture"), "the next one from the same place waits for the roundup");
        Assert(s.Forum.Count(t => t.Kind == "photo" && t.Image.StartsWith("mun")) == 1, "one fan post a day per craft");

        var orbit = eng.AddShot("duna.jpg", Day * 2 + 30, "v2", "Far Eye", "Duna", "ORBITING");
        eng.ReleaseShot(orbit.Id, "", Day * 2 + 40);
        Assert(story.Shots.Count == 2 && story.TipHeadline.Contains("Mun") && story.TipHeadline.Contains("Duna"), "big pictures released together share one story: " + story.TipHeadline);

        // Deleting before the press writes: the story loses that picture, and the roundup item is dropped.
        eng.DeleteShot(orbit.Id, Day * 2 + 50);
        eng.DeleteShot(second.Id, Day * 2 + 50);
        Assert(story.Shots.Count == 1 && !story.Topic.Contains("Duna") && !s.WorldPending.Any(f => f.Shot == second.Id), "deleted pictures are pulled from pending news");
        eng.RestoreShot(second.Id);

        eng.Tick(Day * 4, 1, true);
        var arts = s.Articles.Where(a => a.StoryId == story.Id).ToList();
        Assert(arts.Count >= 2 && arts.All(a => a.Image == "gallery:mun1.jpg" && a.Tags.Contains(NewsEngine.PhotoTag)), "the photo story runs the photo: " + arts.Count);
        double now = Day * 5;
        var sites = SitesFor(eng, () => now);
        string html = sites.Render(Sites.ArticleUrl(arts[0])).Html;
        Assert(html.Contains("In pictures") && html.Contains("kbshot:mun1.jpg") && html.Contains("Red morning"), "shown as an In pictures piece with the photo and caption");

        // A notable picture rides in the background roundup, with the picture attached.
        var third = eng.AddShot("mun3.jpg", Day * 5, "v1", "Mun Arrow", "Mun", "LANDED");
        eng.ReleaseShot(third.Id, "Crater rim at dusk", Day * 5);
        eng.WorldScan = ut => new System.Collections.Generic.List<WorldFact>();
        Assert(eng.WorldRoundupNow(Day * 5 + 100), "roundup runs");
        var piece = s.Articles.FirstOrDefault(a => a.Image == "gallery:mun3.jpg");
        Assert(piece != null && piece.Tags.Contains(NewsEngine.PhotoTag) && piece.Kind == "feature" && piece.Body.Contains("Crater rim at dusk"), "the roundup piece carries the picture");

        var node = new DataNode("NEWS");
        s.Save(node);
        var back = NewsState.Load(node);
        Assert(back.Stories.First(x => x.Id == story.Id).Shots.SequenceEqual(story.Shots), "a photo story's pictures are saved");
    }

    public static void TestOutletsPickDifferentPhotos()
    {
        NewsState s; SimpleClock clock;
        var eng = Make(out s, out clock);
        eng.TrackLaunch("v1", new CraftSnapshot { VesselName = "Delta 10", Parts = 80, MassTons = 120, HeightM = 30, Stages = 3 }, 100);
        eng.Ingest(new NewsEvent { Type = EventTypes.Launch, UT = 100, VesselId = "v1", VesselName = "Delta 10", Body = "Kerbin" });
        eng.Ingest(new NewsEvent { Type = EventTypes.Orbit, UT = 600, VesselId = "v1", VesselName = "Delta 10", Body = "Kerbin" });
        eng.AddPressShot("press-lift.jpg", 102, "v1", "Delta 10", "Kerbin", "FLYING", "liftoff", "y");
        eng.AddPressShot("press-pad.jpg", 90, "v1", "Delta 10", "Kerbin", "PRELAUNCH", "pad", "y");
        var own = eng.AddShot("own.jpg", 400, "v1", "Delta 10", "Kerbin", "FLYING");
        eng.ReleaseShot(own.Id, "Booster separation from the onboard camera", 700);
        var story = s.Stories.First(x => x.VesselId == "v1");
        var shots = eng.ShotsFor(story);
        Assert(shots.Count == 2 && shots[0].File == "press-lift.jpg" && shots[1] == own, "liftoff leads, the agency handout is next, the pad shot is left out");
        eng.Tick(Day * 3, 1, true);
        var arts = s.Articles.Where(a => a.StoryId == story.Id).ToList();
        Assert(arts.Count >= 2 && arts.Any(a => a.Image == "gallery:own.jpg") && arts.Any(a => a.Image == "gallery:press-lift.jpg"), "outlets don't all print the same frame: " + string.Join(",", arts.Select(a => a.Image).ToArray()));
    }
}
