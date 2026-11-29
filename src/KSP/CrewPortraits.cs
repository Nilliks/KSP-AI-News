using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace KerbalNews.KSP
{
    /// <summary>
    /// Kerbals' faces for Crew Line. The game only draws a kerbal's portrait while they are aboard the craft being flown,
    /// so a still of that portrait is saved the first time it is seen (and once more each game session, in case the suit
    /// changed). Everything here goes through reflection and gives up quietly: a missing portrait just leaves the badge.
    /// </summary>
    static class CrewPortraits
    {
        const int Size = 128;
        static readonly Dictionary<string, string> known = new Dictionary<string, string>();
        static readonly HashSet<string> taken = new HashSet<string>();
        static string knownSave;
        static DateTime knownAt;
        static bool warned;
        /// <summary>How the last pictures were found: "portrait gallery", "crew cabins", or "" when none were.</summary>
        public static string LastSource = "";

        static string Clean(string s)
        {
            var chars = (s ?? "").ToCharArray();
            for (int i = 0; i < chars.Length; i++) if (!char.IsLetterOrDigit(chars[i]) && chars[i] != ' ' && chars[i] != '-' && chars[i] != '_') chars[i] = '_';
            string r = new string(chars).Trim();
            return r == "" ? "unnamed" : r;
        }

        static string SaveName { get { return Clean(HighLogic.SaveFolder ?? "default"); } }
        static string Rel(string kerbal) { return "PluginData/Portraits/" + SaveName + "/" + Clean(kerbal) + ".jpg"; }
        static string Full(string kerbal) { return Path.Combine(Path.Combine(KSPUtil.ApplicationRootPath, "GameData/KerbalNews"), Rel(kerbal)); }

        /// <summary>The picture the browser should load for a kerbal, or "" when none has been saved yet.</summary>
        public static string Src(string kerbal)
        {
            if (string.IsNullOrEmpty(kerbal)) return "";
            // Looked up for every face on every redraw, so the disk is asked at most every 10 s.
            if (knownSave != SaveName || (DateTime.UtcNow - knownAt).TotalSeconds > 10) { known.Clear(); knownSave = SaveName; knownAt = DateTime.UtcNow; }
            string src;
            if (known.TryGetValue(kerbal, out src)) return src;
            try { src = File.Exists(Full(kerbal)) ? Rel(kerbal) : ""; } catch (Exception) { src = ""; }
            known[kerbal] = src;
            return src;
        }

        /// <summary>Saves the portraits the game is drawing right now. Returns how many were written.</summary>
        public static int Capture(bool retake = false)
        {
            int n = 0;
            LastSource = "";
            if (!HighLogic.LoadedSceneIsFlight) return 0;
            try
            {
                foreach (var kv in Sources())
                {
                    if (kv.Value == null || string.IsNullOrEmpty(kv.Key)) continue;
                    if (!retake && taken.Contains(kv.Key)) continue;
                    if (Save(kv.Key, kv.Value)) { taken.Add(kv.Key); n++; }
                }
            }
            catch (Exception e)
            {
                if (!warned) { warned = true; Debug.LogWarning("[KerbalNews] Crew portraits could not be read: " + (e.InnerException ?? e).Message); }
            }
            if (n > 0) known.Clear();
            return n;
        }

        /// <summary>Name and live portrait texture of each kerbal the game is showing.</summary>
        static List<KeyValuePair<string, Texture>> Sources()
        {
            var list = new List<KeyValuePair<string, Texture>>();
            // The row of faces in the corner of the flight screen (covers kerbals on EVA too).
            var gt = CraftReader.FindType("KSP.UI.Screens.Flight.KerbalPortraitGallery");
            object gallery = gt != null ? CraftReader.Static(gt, "Instance") : null;
            var portraits = gallery != null ? CraftReader.Get(gallery, "Portraits") as IEnumerable : null;
            if (portraits != null)
                foreach (var p in portraits)
                {
                    string name = CraftReader.Get(p, "crewMemberName") as string;
                    var tex = CraftReader.Get(CraftReader.Get(p, "portrait"), "texture") as Texture
                        ?? CraftReader.Get(CraftReader.Get(p, "crewMember"), "avatarTexture") as Texture
                        ?? CraftReader.Get(CraftReader.Get(p, "crewEVAMember"), "avatarTexture") as Texture;
                    if (!string.IsNullOrEmpty(name) && tex != null) list.Add(new KeyValuePair<string, Texture>(name, tex));
                }
            if (list.Count > 0) { LastSource = "portrait gallery"; return list; }
            // Otherwise the cameras in the crew cabins themselves.
            var v = FlightGlobals.ActiveVessel;
            var crew = v != null ? v.GetVesselCrew() : null;
            if (crew != null)
                foreach (var pcm in crew)
                {
                    var tex = CraftReader.Get(CraftReader.Get(pcm, "KerbalRef"), "avatarTexture") as Texture;
                    if (tex != null) list.Add(new KeyValuePair<string, Texture>(pcm.name, tex));
                }
            if (list.Count > 0) LastSource = "crew cabins";
            return list;
        }

        static bool Save(string kerbal, Texture src)
        {
            RenderTexture rt = null, prev = RenderTexture.active;
            Texture2D tex = null;
            try
            {
                rt = RenderTexture.GetTemporary(Size, Size);
                Graphics.Blit(src, rt);
                RenderTexture.active = rt;
                tex = new Texture2D(Size, Size, TextureFormat.RGB24, false);
                tex.ReadPixels(new Rect(0, 0, Size, Size), 0, 0);
                tex.Apply();
                // A portrait the game has not drawn yet is one flat colour: not worth keeping.
                var px = tex.GetPixels32();
                int lo = 255, hi = 0;
                for (int i = 0; i < px.Length; i += 37) { int l = (px[i].r + px[i].g + px[i].b) / 3; if (l < lo) lo = l; if (l > hi) hi = l; }
                if (px.Length == 0 || hi - lo < 24) return false;
                var bytes = ImageConversion.EncodeToJPG(tex, 90);
                if (bytes == null || bytes.Length == 0) return false;
                string path = Full(kerbal);
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllBytes(path, bytes);
                return true;
            }
            finally
            {
                RenderTexture.active = prev;
                if (rt != null) RenderTexture.ReleaseTemporary(rt);
                if (tex != null) UnityEngine.Object.Destroy(tex);
            }
        }
    }
}
