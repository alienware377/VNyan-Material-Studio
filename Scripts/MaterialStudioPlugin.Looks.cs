using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.UI;

namespace MaterialStudio
{
    /// <summary>One material's part of a look: what changes compared to the normal edits.</summary>
    [Serializable]
    public class LookMat
    {
        public MatEdit edit = new MatEdit();
        // keyword changes while the shader stays the same (edit.keywords is the whole set, which
        // would wipe another look's switches when two looks are on together)
        public List<string> kwOn = new List<string>();
        public List<string> kwOff = new List<string>();
    }

    [Serializable]
    public class Look
    {
        public string name = "";
        public List<string> oldNames = new List<string>();   // renamed looks still answer to these
        public string savedAt = "";
        public List<LookMat> mats = new List<LookMat>();
    }

    [Serializable]
    public class LookFile
    {
        public int version = 1;
        public string avatarKey = "";
        public List<Look> looks = new List<Look>();
    }

    /// <summary>
    /// Looks: named sets of material changes that other plugins (Pose Studio toggles and
    /// animations) fade in and out while VNyan runs.
    ///
    /// A look is recorded: press Record, change materials with the normal tools, press Save look.
    /// The changes are stored as a difference from the normal edits and the avatar goes back.
    ///
    /// Playing a look writes onto the live material objects, so every renderer sharing them
    /// (soft body proxies included) follows. Those writes must never be mistaken for edits:
    /// everything that saves, diffs, undoes, locks, compiles or exports calls SuspendLive() first,
    /// which puts the normal state back. The next LateUpdate puts the looks on again, so nothing
    /// is seen on screen.
    /// </summary>
    public partial class MaterialStudioPlugin
    {
        public static string LooksDir { get { return Path.Combine(ShaderCatalog.Dir, "Looks"); } }
        string LooksPath { get { return Path.Combine(LooksDir, avatarKey + ".json"); } }

        LookFile looks = new LookFile();
        int looksVersion;

        // ------------------------------------------------------------------ for other plugins

        /// <summary>Goes up whenever the list of looks may have changed.</summary>
        public static int LooksVersion() { return Instance != null ? Instance.looksVersion : -1; }

        /// <summary>Names of the looks saved for the avatar on screen.</summary>
        public static string[] LookNames()
        {
            if (Instance == null || Instance.boundAvatar == null) return new string[0];
            var l = new List<string>();
            foreach (Look k in Instance.looks.looks) l.Add(k.name);
            return l.ToArray();
        }

        /// <summary>Opens the window on the Looks tab.</summary>
        public static void ShowLooks()
        {
            MaterialStudioPlugin p = Instance;
            if (p == null || p.window == null) return;
            p.window.SetActive(true);
            p.window.transform.SetAsLastSibling();
            if (p.boundAvatar == null) p.TryBindNow();
            p.ShowTab(LooksTab);
            p.RefreshAll();
        }

        /// <summary>
        /// Which looks are on, replacing whatever this owner asked for before. Call again only
        /// when something changes. Weights run 0 to 1. Entries with the same layer number are
        /// cross-faded with each other; later entries with another layer number go on top.
        /// A count of 0 switches the owner's looks off.
        /// </summary>
        public static void SetLooks(string owner, string[] names, float[] weights, int[] layers, int count)
        {
            MaterialStudioPlugin p = Instance;
            if (p == null || string.IsNullOrEmpty(owner)) return;
            LiveSource s = null;
            foreach (LiveSource x in p.liveSources) if (x.owner == owner) s = x;
            if (s == null)
            {
                if (count <= 0) return;
                s = new LiveSource { owner = owner };
                p.liveSources.Add(s);
            }
            s.names.Clear(); s.weights.Clear(); s.layers.Clear();
            for (int i = 0; i < count; i++) { s.names.Add(names[i]); s.weights.Add(weights[i]); s.layers.Add(layers[i]); }
            p.liveDirty = true;
        }

        // ------------------------------------------------------------------ file

        void LoadLooks()
        {
            InvalidateLooks();
            looks = new LookFile { avatarKey = avatarKey };
            try
            {
                if (!string.IsNullOrEmpty(avatarKey)) looks = ReadLooks() ?? looks;
            }
            catch (Exception e) { Note("Could not read the looks: " + e.Message); }
            // each avatar may ask for its missing features once: another avatar's build drops them
            liveVariantAsked.Clear();
            looksVersion++;
            if (looks.looks.Count > 0) Debug.Log(LOG + looks.looks.Count + " look(s) for this model.");
        }

        /// <summary>
        /// The looks of this model. A damaged file (a crash while saving) is set aside as .broken and
        /// the save before it is used, so the next save cannot overwrite the last good copy.
        /// </summary>
        LookFile ReadLooks()
        {
            string[] tries = { LooksPath, LooksPath + ".bak", LooksPath + ".tmp" };
            bool broken = false;
            for (int i = 0; i < tries.Length; i++)
            {
                if (!File.Exists(tries[i])) continue;
                if (i > 0 && !broken) break;
                LookFile f = null;
                try { f = ReadLookFile(tries[i]); } catch (Exception e) { Debug.LogWarning(LOG + "looks file " + tries[i] + ": " + e.Message); }
                if (f != null)
                {
                    if (broken) Note("The looks file was damaged; using " + Path.GetFileName(tries[i]) + " (" + f.looks.Count + " look(s)).");
                    return f;
                }
                broken = true;
                if (i > 0) continue;
                try { File.Copy(LooksPath, LooksPath + ".broken", true); File.Delete(LooksPath); }
                catch (Exception e) { Debug.LogWarning(LOG + "setting the damaged looks file aside failed: " + e.Message); }
            }
            if (broken) Note("The looks file is damaged and no earlier copy could be read. It was kept as " + Path.GetFileName(LooksPath) + ".broken.");
            return null;
        }

        static LookFile ReadLookFile(string path)
        {
            LookFile f = JsonIO.FromJson<LookFile>(File.ReadAllText(path));
            if (f == null) return null;
            if (f.looks == null) f.looks = new List<Look>();
            f.looks.RemoveAll(delegate (Look k) { return k == null || string.IsNullOrEmpty(k.name); });
            foreach (Look k in f.looks)
            {
                if (k.oldNames == null) k.oldNames = new List<string>();
                if (k.mats == null) k.mats = new List<LookMat>();
                k.mats.RemoveAll(delegate (LookMat m) { return m == null || m.edit == null; });
                foreach (LookMat m in k.mats)
                {
                    m.edit.Normalize();
                    if (m.kwOn == null) m.kwOn = new List<string>();
                    if (m.kwOff == null) m.kwOff = new List<string>();
                }
            }
            return f;
        }

        bool SaveLooks()
        {
            InvalidateLooks();
            looksVersion++;
            if (string.IsNullOrEmpty(avatarKey)) return false;
            try
            {
                Directory.CreateDirectory(LooksDir);
                looks.avatarKey = avatarKey;
                // write beside it first: a crash halfway must not cost the looks already there
                string tmp = LooksPath + ".tmp";
                byte[] data = new System.Text.UTF8Encoding(false).GetBytes(JsonIO.ToJson(looks));
                using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    fs.Write(data, 0, data.Length);
                    fs.Flush(true);
                }
                if (File.Exists(LooksPath)) File.Replace(tmp, LooksPath, LooksPath + ".bak");
                else File.Move(tmp, LooksPath);
                return true;
            }
            catch (Exception e) { SetStatus("Saving the looks failed: " + e.Message); Debug.LogWarning(LOG + "saving looks failed: " + e); return false; }
        }

        Look FindLook(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            foreach (Look k in looks.looks) if (k.name == name) return k;
            foreach (Look k in looks.looks) if (k.oldNames.Contains(name)) return k;
            return null;
        }

        string UniqueLookName(string want)
        {
            want = (want ?? "").Trim();
            if (want.Length == 0) want = "Look";
            string n = want;
            for (int i = 2; LookTaken(n, null); i++) n = want + " " + i;
            return n;
        }

        bool LookTaken(string n, Look except)
        {
            foreach (Look k in looks.looks)
                if (k != except && string.Equals(k.name, n, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        // ------------------------------------------------------------------ recording

        class RecSession
        {
            public Look target;                  // the look being changed (null = a new one)
            public string name = "";
            public bool dirtyBefore;
            public bool changed;
            public readonly Dictionary<Material, MatSnapshot> before = new Dictionary<Material, MatSnapshot>();
            public readonly Dictionary<Material, bool> unlockedBefore = new Dictionary<Material, bool>();
            // features that were waiting for a compile when recording began (not part of the look)
            public readonly Dictionary<Material, string[]> pendingBefore = new Dictionary<Material, string[]>();
            public readonly HashSet<Material> failedBefore = new HashSet<Material>();
            // editing a saved look: its parts, the one on each material, and the materials wearing them
            public readonly List<LookMat> oldParts = new List<LookMat>();
            public readonly Dictionary<Material, LookMat> partOf = new Dictionary<Material, LookMat>();
            public readonly Dictionary<Material, MatSnapshot> worn = new Dictionary<Material, MatSnapshot>();
        }

        RecSession rec;
        bool Recording { get { return rec != null; } }

        /// <summary>For actions that would pull the rug from under a recording.</summary>
        bool BlockedByRecording(string what)
        {
            if (!Recording) return false;
            SetStatus("Recording a look: press Save look or Cancel before " + what + ".");
            return true;
        }

        void StartRecording(Look existing, string name)
        {
            if (!CanEdit()) return;
            if (boundAvatar == null) { SetStatus("Load an avatar first."); return; }
            if (Recording) { SetStatus("Already recording '" + rec.name + "'."); return; }
            if (runner.Busy) { SetStatus("Wait for the running Unity job to finish first."); return; }
            SuspendLive();
            if (dirty && cfg.autoSave) SaveRecipe();
            if (variantBuildAt >= 0f) { SetStatus("A feature is about to be compiled; record when it has switched over."); return; }
            var r = new RecSession { target = existing, name = existing != null ? existing.name : UniqueLookName(name), dirtyBefore = dirty };
            foreach (MatEntry e in reg.entries)
            {
                if (e.mat == null || r.before.ContainsKey(e.mat)) continue;
                r.before[e.mat] = MatSnapshot.Capture(e.mat);
                r.unlockedBefore[e.mat] = e.unlockedPoiyomi;
                // a feature nothing could compile stays parked; it must not end up in the look
                string[] wanted;
                if (pendingKw.TryGetValue(e.mat, out wanted)) { r.pendingBefore[e.mat] = wanted; pendingKw.Remove(e.mat); }
                if (compileFailed.Contains(e.mat)) r.failedBefore.Add(e.mat);
            }
            undo.Clear();
            rec = r;
            if (existing != null)
            {
                foreach (LookMat lm in existing.mats)
                {
                    r.oldParts.Add(lm);
                    MatEntry e = EntryForEdit(lm.edit);
                    if (e != null && e.mat != null && !r.partOf.ContainsKey(e.mat)) r.partOf[e.mat] = lm;
                }
                ApplyLookFully(existing);
                foreach (Material m in r.partOf.Keys) r.worn[m] = CaptureWanted(m);
            }
            SetStatus("Recording: change anything, then press Save look.");
            Debug.Log(LOG + "recording look '" + r.name + "'");
            UpdateRecStrip();
            RefreshAll();
        }

        /// <summary>A snapshot with the keywords the material wants, not the ones it shows while it waits for a compile.</summary>
        MatSnapshot CaptureWanted(Material m)
        {
            string[] wanted;
            MatSnapshot s = MatSnapshot.Capture(m);
            if (pendingKw.TryGetValue(m, out wanted)) s.keywords = (string[])wanted.Clone();
            return s;
        }

        /// <summary>The whole look onto the live materials, for editing it again.</summary>
        void ApplyLookFully(Look k)
        {
            var notesL = new List<string>();
            Dictionary<string, Texture> tex = reg.AvatarTextures();
            foreach (LookMat lm in k.mats)
            {
                MatEntry e = EntryForEdit(lm.edit);
                if (e == null || e.mat == null) { notesL.Add("No material " + lm.edit.originalName + " on this model."); continue; }
                MatEdit use = lm.edit;
                if (string.IsNullOrEmpty(use.shader) && use.keywordsSet)
                {
                    // only the keywords this look changes, on top of what the material has now
                    use = CloneEdit(use);
                    use.keywords = new List<string>(MixKeywords(e.mat.shaderKeywords, lm));
                }
                RecipeEngine.Apply(e.mat, use, ResolveShader, delegate (TexEdit te) { return ResolveTexture(te, tex); }, notesL);
                HealLockTags(e.mat);
                if (use.unlockedPoiyomi) e.unlockedPoiyomi = true;
            }
            foreach (string s in notesL) Note(s);
            CheckVariants();
        }

        static MatEdit CloneEdit(MatEdit e) { return JsonIO.FromJson<MatEdit>(JsonIO.ToJson(e)); }

        static string[] MixKeywords(string[] cur, LookMat lm)
        {
            var l = new List<string>(cur ?? new string[0]);
            foreach (string k in lm.kwOff) l.Remove(k);
            foreach (string k in lm.kwOn) if (!l.Contains(k)) l.Add(k);
            return l.ToArray();
        }

        /// <summary>
        /// What the look holds now. A new look is everything that differs from the normal state. A saved
        /// look that is being edited keeps its own parts and takes over only what was changed on them:
        /// values the normal edits happen to share, and parts this model has no material, shader or
        /// texture for right now, must stay in it.
        /// </summary>
        List<LookMat> CollectRecorded()
        {
            var outp = new List<LookMat>();
            var done = new HashSet<LookMat>();
            foreach (MatEntry e in reg.entries)
            {
                MatSnapshot b;
                if (e.mat == null || !rec.before.TryGetValue(e.mat, out b)) continue;
                LookMat old;
                MatSnapshot worn;
                if (!rec.partOf.TryGetValue(e.mat, out old) || !rec.worn.TryGetValue(e.mat, out worn)) { old = null; worn = null; }
                string[] showing = null, wanted;
                if (pendingKw.TryGetValue(e.mat, out wanted)) { showing = e.mat.shaderKeywords; e.mat.shaderKeywords = wanted; }
                HealLockTags(e.mat);
                MatEdit d = RecipeEngine.Diff(b, e.mat, TexSourceOf);
                MatEdit now = worn != null ? RecipeEngine.Diff(worn, e.mat, TexSourceOf) : null;
                string[] kwNow = e.mat.shaderKeywords;
                if (showing != null) e.mat.shaderKeywords = showing;
                if (old != null)
                {
                    done.Add(old);
                    if (now == null) { outp.Add(old); continue; }
                    if (string.IsNullOrEmpty(now.shader))
                    {
                        MarkLinear(now, e.mat);
                        LookMat merged = MergePart(old, now, d, worn, b, kwNow);
                        Address(merged.edit, e);
                        if (!merged.edit.IsEmpty || merged.kwOn.Count > 0 || merged.kwOff.Count > 0) outp.Add(merged);
                        continue;
                    }
                }
                if (d == null) continue;
                Address(d, e);
                MarkLinear(d, e.mat);
                var lm = new LookMat { edit = d };
                if (string.IsNullOrEmpty(d.shader) && d.keywordsSet)
                {
                    foreach (string k in kwNow) if (Array.IndexOf(b.keywords, k) < 0) lm.kwOn.Add(k);
                    foreach (string k in b.keywords) if (Array.IndexOf(kwNow, k) < 0) lm.kwOff.Add(k);
                }
                outp.Add(lm);
            }
            foreach (LookMat lm in rec.oldParts) if (!done.Contains(lm)) outp.Add(lm);
            return outp;
        }

        static void Address(MatEdit d, MatEntry e)
        {
            d.id = e.id;
            d.originalName = e.originalName;
            d.originalShader = e.originalShader;
            d.slots.Clear();
            d.slots.AddRange(e.slots);
            d.unique = e.unique;
            d.unlockedPoiyomi = e.unlockedPoiyomi;
        }

        void MarkLinear(MatEdit d, Material m)
        {
            foreach (TexEdit te in d.textures)
            {
                if (!te.src.StartsWith("file:", StringComparison.Ordinal)) continue;
                Texture tt = m.HasProperty(te.n) ? m.GetTexture(te.n) : null;
                bool lin;
                te.linear = tt != null && texLinear.TryGetValue(tt, out lin) && lin;
            }
        }

        /// <summary>
        /// One part of a saved look with this recording's changes laid over it. <paramref name="now"/> is
        /// what changed on the material since the look was put on it, <paramref name="normal"/> how it
        /// differs from the normal state (null = not at all): a value put back to normal leaves the look.
        /// </summary>
        static LookMat MergePart(LookMat old, MatEdit now, MatEdit normal, MatSnapshot worn, MatSnapshot before, string[] kwNow)
        {
            LookMat o = JsonIO.FromJson<LookMat>(JsonIO.ToJson(old));
            o.edit.Normalize();
            if (o.kwOn == null) o.kwOn = new List<string>();
            if (o.kwOff == null) o.kwOff = new List<string>();
            MatEdit m = o.edit;
            foreach (NamedFloat x in now.floats)
            {
                m.floats.RemoveAll(delegate (NamedFloat y) { return y.n == x.n; });
                if (normal != null && normal.floats.Exists(delegate (NamedFloat y) { return y.n == x.n; })) m.floats.Add(x);
            }
            foreach (NamedColor x in now.colors)
            {
                m.colors.RemoveAll(delegate (NamedColor y) { return y.n == x.n; });
                if (normal != null && normal.colors.Exists(delegate (NamedColor y) { return y.n == x.n; })) m.colors.Add(x);
            }
            foreach (NamedVector x in now.vectors)
            {
                m.vectors.RemoveAll(delegate (NamedVector y) { return y.n == x.n; });
                if (normal != null && normal.vectors.Exists(delegate (NamedVector y) { return y.n == x.n; })) m.vectors.Add(x);
            }
            foreach (NamedString x in now.tags)
            {
                m.tags.RemoveAll(delegate (NamedString y) { return y.n == x.n; });
                if (normal != null && normal.tags.Exists(delegate (NamedString y) { return y.n == x.n; })) m.tags.Add(x);
            }
            foreach (TexEdit x in now.textures)
            {
                TexEdit had = m.textures.Find(delegate (TexEdit y) { return y.n == x.n; });
                TexEdit diff = normal != null ? normal.textures.Find(delegate (TexEdit y) { return y.n == x.n; }) : null;
                if (had != null && x.src == "keep")
                {
                    // same picture, other tiling
                    if (diff == null && had.src == "keep") m.textures.Remove(had);
                    else { had.stSet = true; had.scale = x.scale; had.offset = x.offset; }
                    continue;
                }
                if (had != null) m.textures.Remove(had);
                if (diff == null) continue;
                TexEdit put = x;
                if (!x.stSet && had != null && had.stSet) { put.stSet = true; put.scale = had.scale; put.offset = had.offset; }
                m.textures.Add(put);
            }
            if (now.renderQueue != -2) m.renderQueue = normal != null ? normal.renderQueue : -2;
            if (now.keywordsSet)
            {
                foreach (string k in kwNow)
                {
                    if (Array.IndexOf(worn.keywords, k) >= 0) continue;
                    if (!m.keywords.Contains(k)) m.keywords.Add(k);
                    if (!o.kwOff.Remove(k) && Array.IndexOf(before.keywords, k) < 0 && !o.kwOn.Contains(k)) o.kwOn.Add(k);
                }
                foreach (string k in worn.keywords)
                {
                    if (Array.IndexOf(kwNow, k) >= 0) continue;
                    m.keywords.Remove(k);
                    if (!o.kwOn.Remove(k) && Array.IndexOf(before.keywords, k) >= 0 && !o.kwOff.Contains(k)) o.kwOff.Add(k);
                }
                if (string.IsNullOrEmpty(m.shader))
                {
                    m.keywords = new List<string>(kwNow);
                    m.keywordsSet = o.kwOn.Count > 0 || o.kwOff.Count > 0;
                    if (!m.keywordsSet) m.keywords.Clear();
                }
                else
                {
                    m.keywordsSet = true;
                    o.kwOn.Clear();
                    o.kwOff.Clear();
                }
            }
            return o;
        }

        void SaveRecording()
        {
            if (!Recording) return;
            // a cancelled or failed job never reports back, so the flag only counts while one runs
            if (lockInRecording && runner.Busy) { SetStatus("Wait for the lock to finish, so the look gets the locked shader."); return; }
            lockInRecording = false;
            List<LookMat> mats = CollectRecorded();
            if (mats.Count == 0) { SetStatus("Nothing is different yet. Change something, or press Cancel."); return; }
            string baked = BakedIn(mats);
            bool saved;
            string n = StoreRecorded(mats, out saved);
            if (!saved) return;     // the status says why; the recording goes on so nothing is lost
            EndRecording();
            if (baked.Length > 0)
                Note("Saved look '" + n + "', but some values are baked into locked Poiyomi and will not show: " + baked +
                     ". Edit the look, press Unlock for editing on those materials and set them again.");
            else SetStatus("Saved look '" + n + "' (" + mats.Count + " material(s)).");
        }

        /// <summary>Materials whose recorded values a locked Poiyomi shader ignores ("" when none).</summary>
        string BakedIn(List<LookMat> mats)
        {
            var l = new List<string>();
            foreach (LookMat lm in mats)
            {
                MatEntry e = EntryForEdit(lm.edit);
                // a switch to another locked shader brings its own baked values along
                if (e == null || e.mat == null || !string.IsNullOrEmpty(lm.edit.shader) || !RecipeEngine.IsLockedPoiyomi(e.mat)) continue;
                bool b = false;
                foreach (NamedFloat x in lm.edit.floats) b |= !IsAnimated(e.mat, x.n);
                foreach (NamedColor x in lm.edit.colors) b |= !IsAnimated(e.mat, x.n);
                foreach (NamedVector x in lm.edit.vectors) b |= !IsAnimated(e.mat, x.n);
                if (b) l.Add(lm.edit.originalName);
            }
            return string.Join(", ", l.ToArray());
        }

        string StoreRecorded(List<LookMat> mats, out bool saved)
        {
            Look k = rec.target;
            if (k == null || !looks.looks.Contains(k))
            {
                k = new Look { name = UniqueLookName(rec.name) };
                looks.looks.Add(k);
                rec.target = k;     // saving again must not make a second one
            }
            k.mats = mats;
            k.savedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            saved = SaveLooks();
            Debug.Log(LOG + "saved look '" + k.name + "', " + mats.Count + " material(s)");
            return k.name;
        }

        void CancelRecording()
        {
            if (!Recording) return;
            string n = rec.name;
            EndRecording();
            SetStatus("Cancelled; '" + n + "' was not changed.");
        }

        /// <summary>The avatar is going away (or VNyan is closing): keep what was recorded so far.</summary>
        void LeaveRecording(string why)
        {
            if (!Recording) return;
            try
            {
                List<LookMat> mats = CollectRecorded();
                bool saved;
                if (mats.Count > 0)
                {
                    string n = StoreRecorded(mats, out saved);
                    if (saved) Note("Saved look '" + n + "' because " + why + ".");
                }
            }
            catch (Exception e) { Debug.LogWarning(LOG + "keeping the recording failed: " + e); }
            EndRecording();
        }

        /// <summary>Everything back to how it was when recording began.</summary>
        void EndRecording()
        {
            RecSession r = rec;
            rec = null;
            lockInRecording = false;
            ClosePopup();
            foreach (var kv in r.before)
            {
                if (kv.Key == null) continue;
                // only what changed: reading and writing a colour back rounds it a hair each time
                if (RecipeEngine.Diff(kv.Value, kv.Key, null) != null || kv.Key.shader != kv.Value.shader) kv.Value.Restore(kv.Key);
                pendingKw.Remove(kv.Key);
                if (!r.failedBefore.Contains(kv.Key)) compileFailed.Remove(kv.Key);
                lastGood[kv.Key] = kv.Value.keywords;
                string[] parked;
                if (r.pendingBefore.TryGetValue(kv.Key, out parked)) kv.Key.shaderKeywords = parked;   // CheckVariants parks it again
                MatEntry e = reg.EntryFor(kv.Key);
                bool u;
                if (e != null && r.unlockedBefore.TryGetValue(kv.Key, out u)) e.unlockedPoiyomi = u;
            }
            undo.Clear();
            dirty = r.dirtyBefore;
            saveAt = dirty && cfg.autoSave ? Time.unscaledTime + 1.5f : -1f;
            InvalidateLooks();
            CheckVariants();
            UpdateRecStrip();
            RefreshAll();
        }

        /// <summary>A look from what is edited right now (compared to how the model shipped).</summary>
        void LookFromCurrentEdits(string name)
        {
            if (!CanEdit() || BlockedByRecording("making another look")) return;
            SuspendLive();
            Recipe r = BuildRecipe();
            var mats = new List<LookMat>();
            foreach (MatEdit e in r.materials)
            {
                MatEdit c = CloneEdit(e);
                c.Normalize();
                if (c.IsEmpty || (c.unique && OnlyUnique(c))) continue;
                var lm = new LookMat { edit = c };
                MatEntry en = reg.EntryById(e.id);
                if (string.IsNullOrEmpty(c.shader) && c.keywordsSet && en != null && en.orig != null)
                {
                    foreach (string k in c.keywords) if (Array.IndexOf(en.orig.keywords, k) < 0) lm.kwOn.Add(k);
                    foreach (string k in en.orig.keywords) if (!c.keywords.Contains(k)) lm.kwOff.Add(k);
                }
                mats.Add(lm);
            }
            if (mats.Count == 0) { SetStatus("No edited materials to make a look from."); return; }
            var look = new Look { name = UniqueLookName(name), mats = mats, savedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") };
            looks.looks.Add(look);
            if (SaveLooks()) SetStatus("Made look '" + look.name + "' from " + mats.Count + " edited material(s).");
            RefreshAll();
        }

        static bool OnlyUnique(MatEdit c)
        {
            return string.IsNullOrEmpty(c.shader) && c.renderQueue == -2 && !c.keywordsSet
                && c.floats.Count == 0 && c.colors.Count == 0 && c.vectors.Count == 0 && c.textures.Count == 0 && c.tags.Count == 0;
        }

        /// <summary>The picked materials take on everything from another material, shader included.</summary>
        void WearMaterial(MatEntry src)
        {
            if (!Recording || !CanEdit() || src == null || src.mat == null || reg.EntryFor(src.mat) == null) return;
            List<Material> mats = Targets(null);
            mats.Remove(src.mat);
            if (mats.Count == 0) { SetStatus("Pick the material to change on the left first."); return; }
            BeginEdit("wear " + src.mat.name, mats);
            MatSnapshot s = MatSnapshot.Capture(src.mat);
            foreach (Material m in mats) s.Restore(m);
            MarkDirty();
            catalog.Refresh(reg.Shaders());
            CheckVariants();
            SetStatus(mats.Count + " material(s) now look like " + src.mat.name + ".");
            RefreshAll();
        }

        // ------------------------------------------------------------------ playing looks

        class LiveSource
        {
            public string owner;
            public readonly List<string> names = new List<string>();
            public readonly List<float> weights = new List<float>();
            public readonly List<int> layers = new List<int>();
        }

        class LiveTex { public string name; public bool keep; public Texture tex; public bool st; public Vector4 stv; }

        /// <summary>One look's changes to one material, resolved to live objects.</summary>
        class LivePart
        {
            public LookMat src;
            public Material mat;
            public Shader shader;             // null = keeps the material's shader
            public readonly Dictionary<string, float> smooth = new Dictionary<string, float>();
            public readonly Dictionary<string, float> steps = new Dictionary<string, float>();
            public readonly Dictionary<string, Color> colors = new Dictionary<string, Color>();
            public readonly Dictionary<string, Vector4> vectors = new Dictionary<string, Vector4>();
            public readonly List<LiveTex> tex = new List<LiveTex>();
        }

        struct LiveOn { public LivePart part; public float w; public int layer; }

        /// <summary>A material some look is changing right now.</summary>
        class LiveMat
        {
            public Material m;
            public MatSnapshot normal;        // how it looks without any look
            public bool swapped;              // its shader is a look's shader
            public bool copy;                 // swapped only to a compiled copy of its own shader
            public Shader swapSrc;            // the look's shader that was asked for
            public string kwShown;            // keyword state last written ("" key = normal)
            public readonly List<LiveOn> on = new List<LiveOn>();
            public readonly Dictionary<string, float> f = new Dictionary<string, float>();
            public readonly Dictionary<string, Color> c = new Dictionary<string, Color>();
            public readonly Dictionary<string, Vector4> v = new Dictionary<string, Vector4>();
            public readonly Dictionary<string, Texture> t = new Dictionary<string, Texture>();
            public readonly Dictionary<string, Vector4> st = new Dictionary<string, Vector4>();
            public readonly Dictionary<string, string> tags = new Dictionary<string, string>();
            public bool queue;
        }

        readonly List<LiveSource> liveSources = new List<LiveSource>();
        readonly Dictionary<string, List<LivePart>> liveParts = new Dictionary<string, List<LivePart>>();
        readonly Dictionary<Material, LiveMat> liveMats = new Dictionary<Material, LiveMat>();
        readonly HashSet<string> liveUnknown = new HashSet<string>();
        readonly HashSet<string> liveVariantAsked = new HashSet<string>();
        bool liveDirty;
        bool liveWasPaused;
        const string PreviewOwner = "Material Studio preview";

        /// <summary>
        /// Looks are held back while recording and while a tab that reads or edits material values
        /// is showing, so a slider always shows and changes the normal value.
        /// </summary>
        bool LivePaused
        {
            get { return Recording || (window != null && window.activeSelf && (currentTab == 0 || currentTab == 1)); }
        }

        void LateUpdate()
        {
            try { TickLive(); }
            catch (Exception e) { Debug.LogWarning(LOG + "looks: " + e); SuspendLive(); liveDirty = false; }
        }

        void TickLive()
        {
            if (previewLook != null && (window == null || !window.activeSelf || currentTab != LooksTab)) SetPreview(null);
            bool paused = LivePaused;
            if (paused != liveWasPaused) { liveWasPaused = paused; liveDirty = true; }
            if (!cfg.enabled || boundAvatar == null || paused)
            {
                if (liveMats.Count > 0) SuspendLive();
                return;
            }
            if (!liveDirty) return;
            liveDirty = false;

            foreach (LiveMat lm in liveMats.Values) lm.on.Clear();
            int layerBase = 0;
            foreach (LiveSource s in liveSources)
            {
                int last = int.MinValue, layer = layerBase;
                for (int i = 0; i < s.names.Count; i++)
                {
                    float w = Mathf.Clamp01(s.weights[i]);
                    if (float.IsNaN(w) || w < 0.0005f) continue;
                    if (s.layers[i] != last) { last = s.layers[i]; layer++; }
                    List<LivePart> parts = PartsOf(s.names[i]);
                    if (parts == null) continue;
                    foreach (LivePart p in parts)
                    {
                        if (p.mat == null) continue;
                        LiveMat lm;
                        if (!liveMats.TryGetValue(p.mat, out lm))
                        {
                            lm = new LiveMat { m = p.mat, normal = NormalOf(p.mat), kwShown = "" };
                            liveMats[p.mat] = lm;
                        }
                        lm.on.Add(new LiveOn { part = p, w = w, layer = layer });
                    }
                }
                layerBase = layer;
            }
            List<Material> gone = null;
            foreach (LiveMat lm in liveMats.Values)
            {
                if (lm.m != null && lm.on.Count > 0) { Evaluate(lm); continue; }
                if (lm.m != null) PutBack(lm);
                if (gone == null) gone = new List<Material>();
                gone.Add(lm.m);
            }
            if (gone != null)
            {
                if (gone.Exists(delegate (Material g) { return g == null; }))
                {
                    // destroyed materials cannot be looked up by key any more
                    var keep = new List<LiveMat>();
                    foreach (LiveMat lm in liveMats.Values) if (lm.m != null && lm.on.Count > 0) keep.Add(lm);
                    liveMats.Clear();
                    foreach (LiveMat lm in keep) liveMats[lm.m] = lm;
                }
                else foreach (Material g in gone) liveMats.Remove(g);
            }
        }

        readonly Dictionary<Material, MatSnapshot> lastNormal = new Dictionary<Material, MatSnapshot>();

        /// <summary>
        /// The material as it is without looks. The snapshot from last time is used again while
        /// nothing really changed, so switching a look a thousand times cannot drift its colours
        /// (Unity rounds a colour slightly on every read and write in linear space).
        /// </summary>
        MatSnapshot NormalOf(Material m)
        {
            MatSnapshot s;
            if (lastNormal.TryGetValue(m, out s) && s.shader == m.shader && RecipeEngine.Diff(s, m, null) == null) return s;
            s = MatSnapshot.Capture(m);
            lastNormal[m] = s;
            return s;
        }

        /// <summary>The normal state back on every material a look is changing. Cheap when none is.</summary>
        void SuspendLive()
        {
            if (liveMats.Count == 0) return;
            foreach (LiveMat lm in liveMats.Values) if (lm.m != null) PutBack(lm);
            liveMats.Clear();
            liveDirty = true;
        }

        /// <summary>Materials, shaders or looks changed: work everything out again.</summary>
        void InvalidateLooks()
        {
            SuspendLive();
            liveParts.Clear();
            liveUnknown.Clear();
            liveDirty = true;
            if (boundAvatar == null) lastNormal.Clear();
        }

        void PutBack(LiveMat lm)
        {
            Material m = lm.m;
            if (lm.swapped) { lm.normal.Restore(m); return; }
            foreach (string n in lm.f.Keys) { float x; if (lm.normal.floats.TryGetValue(n, out x)) RecipeEngine.SetNumber(m, n, x); }
            foreach (string n in lm.c.Keys) { Color x; if (lm.normal.colors.TryGetValue(n, out x)) m.SetColor(n, x); }
            foreach (string n in lm.v.Keys) { Vector4 x; if (lm.normal.vectors.TryGetValue(n, out x)) m.SetVector(n, x); }
            foreach (string n in lm.t.Keys) { Texture x; if (lm.normal.textures.TryGetValue(n, out x)) m.SetTexture(n, x); }
            foreach (string n in lm.st.Keys) { Vector4 x; if (lm.normal.texST.TryGetValue(n, out x)) SetST(m, n, x); }
            foreach (string n in lm.tags.Keys) m.SetOverrideTag(n, lm.tags[n]);
            if (lm.kwShown.Length > 0) m.shaderKeywords = (string[])lm.normal.keywords.Clone();
            if (lm.queue) m.renderQueue = lm.normal.renderQueue;
        }

        static void SetST(Material m, string n, Vector4 v)
        {
            m.SetTextureScale(n, new Vector2(v.x, v.y));
            m.SetTextureOffset(n, new Vector2(v.z, v.w));
        }

        /// <summary>The material a look part was recorded on; falls back to its shipped name.</summary>
        MatEntry EntryForEdit(MatEdit e)
        {
            if (e == null) return null;
            MatEntry en = e.slots.Count > 0 ? reg.EntryFor(reg.MaterialAt(e.slots[0])) : null;
            if (en != null && (string.IsNullOrEmpty(e.originalName) || en.originalName == e.originalName)) return en;
            MatEntry byName = null;
            foreach (MatEntry x in reg.entries)
            {
                if (x.originalName != e.originalName || x.unique != e.unique) continue;
                if (byName != null) return en;      // two of that name: the address is the better guess
                byName = x;
            }
            return byName ?? en;
        }

        List<LivePart> PartsOf(string name)
        {
            List<LivePart> l;
            if (liveParts.TryGetValue(name, out l)) return l;
            Look k = FindLook(name);
            if (k == null)
            {
                if (liveUnknown.Add(name)) Debug.Log(LOG + "no look named '" + name + "' for this model.");
                return null;
            }
            l = new List<LivePart>();
            Dictionary<string, Texture> tex = reg.AvatarTextures();
            var missing = new List<string>();
            foreach (LookMat lm in k.mats)
            {
                MatEntry en = EntryForEdit(lm.edit);
                if (en == null || en.mat == null) { missing.Add(lm.edit.originalName); continue; }
                var p = new LivePart { src = lm, mat = en.mat };
                MatEdit e = lm.edit;
                // the normal shader, not one another look has put on the material right now
                LiveMat on;
                Shader ns = liveMats.TryGetValue(en.mat, out on) ? on.normal.shader : en.mat.shader;
                if (!string.IsNullOrEmpty(e.shader) && (ns == null || ns.name != e.shader))
                {
                    p.shader = catalog.Find(e.shader);
                    if (p.shader == null) { missing.Add(e.originalName + " (shader " + MatEntry.ShortShader(e.shader) + ")"); continue; }
                }
                ShaderLayout L = ShaderLayout.For(p.shader != null ? p.shader : ns);
                foreach (NamedFloat nf in e.floats) (Steps(L, nf.n) ? p.steps : p.smooth)[nf.n] = nf.v;
                foreach (NamedColor nc in e.colors) p.colors[nc.n] = nc.v;
                foreach (NamedVector nv in e.vectors) p.vectors[nv.n] = nv.v;
                foreach (TexEdit te in e.textures)
                {
                    var lt = new LiveTex { name = te.n, keep = te.src == "keep", st = te.stSet,
                                           stv = new Vector4(te.scale.x, te.scale.y, te.offset.x, te.offset.y) };
                    if (!lt.keep && te.src.Length > 0)
                    {
                        lt.tex = ResolveTexture(te, tex);
                        if (lt.tex == null) { lt.keep = true; missing.Add("texture " + te.src); }
                    }
                    p.tex.Add(lt);
                }
                l.Add(p);
            }
            if (missing.Count > 0) Note("Look '" + k.name + "': not found on this model: " + string.Join(", ", missing.ToArray()));
            liveParts[name] = l;
            return l;
        }

        /// <summary>Switches, dropdowns and whole numbers flip halfway; everything else fades.</summary>
        static bool Steps(ShaderLayout L, string prop)
        {
            if (prop.StartsWith("_ShaderOptimizer", StringComparison.Ordinal)) return true;
            PropInfo p;
            if (L == null || !L.byName.TryGetValue(prop, out p)) return true;
            return p.type == PropType.Int || p.ui == PropUi.Toggle || p.ui == PropUi.Enum || p.ui == PropUi.IntNumber
                || p.keyword != null || p.enumKeywords != null || p.actions != null;
        }

        readonly Dictionary<string, float> wf = new Dictionary<string, float>();
        readonly Dictionary<string, Color> wc = new Dictionary<string, Color>();
        readonly Dictionary<string, Vector4> wv = new Dictionary<string, Vector4>();
        readonly Dictionary<string, Texture> wt = new Dictionary<string, Texture>();
        readonly Dictionary<string, Vector4> wst = new Dictionary<string, Vector4>();
        readonly Dictionary<string, string> wtag = new Dictionary<string, string>();
        readonly Dictionary<string, Vector2> accF = new Dictionary<string, Vector2>();    // x = sum, y = weight
        readonly Dictionary<string, Vector4> accV = new Dictionary<string, Vector4>();
        readonly Dictionary<string, float> accW = new Dictionary<string, float>();
        readonly List<string> keyBuf = new List<string>();

        /// <summary>Works out what a material shows with every look that is on, and writes what changed.</summary>
        void Evaluate(LiveMat lm)
        {
            wf.Clear(); wc.Clear(); wv.Clear(); wt.Clear(); wst.Clear(); wtag.Clear();
            MatSnapshot b = lm.normal;
            Shader shader = b.shader;
            int queue = b.renderQueue;
            bool swap = false;
            string kwKey = "";
            string[] kw = b.keywords;

            int i = 0;
            while (i < lm.on.Count)
            {
                int j = i;
                int top = i;
                while (j < lm.on.Count && lm.on[j].layer == lm.on[i].layer)
                {
                    if (lm.on[j].w > lm.on[top].w) top = j;
                    j++;
                }
                // ---- the parts that cannot fade: the strongest look of the layer has them from halfway on
                if (lm.on[top].w >= 0.5f)
                {
                    LivePart p = lm.on[top].part;
                    MatEdit e = p.src.edit;
                    if (p.shader != null)
                    {
                        shader = p.shader;
                        swap = true;
                        wf.Clear(); wc.Clear(); wv.Clear(); wt.Clear(); wst.Clear(); wtag.Clear();
                        foreach (var kv in p.smooth) wf[kv.Key] = kv.Value;
                        foreach (var kv in p.colors) wc[kv.Key] = kv.Value;
                        foreach (var kv in p.vectors) wv[kv.Key] = kv.Value;
                        kw = e.keywordsSet ? e.keywords.ToArray() : new string[0];
                        kwKey = "=" + string.Join(" ", kw);
                    }
                    else if (e.keywordsSet && !string.IsNullOrEmpty(e.shader))
                    {
                        // recorded with a switch to the shader this material now has anyway
                        kw = e.keywords.ToArray();
                        kwKey = "=" + string.Join(" ", kw);
                    }
                    else if (e.keywordsSet && (p.src.kwOn.Count > 0 || p.src.kwOff.Count > 0))
                    {
                        kw = MixKeywords(kw, p.src);
                        kwKey += "+" + string.Join(" ", p.src.kwOn.ToArray()) + "-" + string.Join(" ", p.src.kwOff.ToArray());
                    }
                    foreach (var kv in p.steps) wf[kv.Key] = kv.Value;
                    foreach (LiveTex t in p.tex)
                    {
                        if (!t.keep) wt[t.name] = t.tex;
                        if (t.st && !t.keep) wst[t.name] = t.stv;
                    }
                    foreach (NamedString ns in e.tags) wtag[ns.n] = ns.v ?? "";
                    if (e.renderQueue != -2) queue = e.renderQueue;
                }
                // ---- the parts that fade
                accF.Clear(); accV.Clear(); accW.Clear();
                for (int k = i; k < j; k++)
                {
                    LivePart p = lm.on[k].part;
                    if (p.shader != null) continue;          // a shader switch is all or nothing
                    float w = lm.on[k].w;
                    foreach (var kv in p.smooth)
                    {
                        Vector2 a; accF.TryGetValue(kv.Key, out a);
                        accF[kv.Key] = new Vector2(a.x + kv.Value * w, a.y + w);
                    }
                    foreach (var kv in p.colors) AddAcc("c" + kv.Key, (Vector4)kv.Value, w);
                    foreach (var kv in p.vectors) AddAcc("v" + kv.Key, kv.Value, w);
                    foreach (LiveTex t in p.tex) if (t.st && t.keep) AddAcc("s" + t.name, t.stv, w);
                }
                foreach (var kv in accF)
                {
                    float cur;
                    if (!wf.TryGetValue(kv.Key, out cur) && !b.floats.TryGetValue(kv.Key, out cur)) continue;
                    wf[kv.Key] = kv.Value.y >= 1f ? kv.Value.x / kv.Value.y : cur * (1f - kv.Value.y) + kv.Value.x;
                }
                foreach (var kv in accV)
                {
                    string n = kv.Key.Substring(1);
                    float w = accW[kv.Key];
                    Vector4 cur; Color cc;
                    if (kv.Key[0] == 'c')
                    {
                        if (wc.TryGetValue(n, out cc) || b.colors.TryGetValue(n, out cc)) wc[n] = (Color)Mix((Vector4)cc, kv.Value, w);
                    }
                    else if (kv.Key[0] == 'v')
                    {
                        if (wv.TryGetValue(n, out cur) || b.vectors.TryGetValue(n, out cur)) wv[n] = Mix(cur, kv.Value, w);
                    }
                    else if (wst.TryGetValue(n, out cur) || b.texST.TryGetValue(n, out cur)) wst[n] = Mix(cur, kv.Value, w);
                }
                i = j;
            }

            Material m = lm.m;
            // ---- shader first: it decides which properties exist
            bool fresh = false;
            if (!swap && lm.swapped && !(lm.copy && lm.kwShown == kwKey))
            {
                lm.normal.Restore(m);
                Forget(lm);
                lm.swapped = lm.copy = false;
                lm.swapSrc = null;
            }
            else if (swap && !(lm.swapped && lm.swapSrc == shader && lm.kwShown == kwKey))
            {
                Shader asked = shader;
                // a compiled copy of the same shader that has this combination
                if (!VariantKnown(shader, kw))
                {
                    Shader bs = catalog.FindBundleShader(shader.name);
                    if (bs != null && VariantKnown(bs, kw)) shader = bs;
                }
                if (m.shader != shader || lm.copy)
                {
                    if (lm.swapped) { lm.normal.Restore(m); Forget(lm); }
                    RecipeEngine.SwapShaderKeepTags(m, shader);
                    fresh = true;
                }
                lm.swapped = true;
                lm.copy = false;
                lm.swapSrc = asked;
            }

            if (fresh || lm.kwShown != kwKey)
            {
                string[] show = kw;
                if (!swap && kwKey.Length > 0 && !VariantKnown(m.shader, kw))
                {
                    Shader bs = catalog.FindBundleShader(m.shader.name);
                    if (bs != null && VariantKnown(bs, kw))
                    {
                        RecipeEngine.SwapShaderKeepTags(m, bs);
                        lm.swapped = lm.copy = true;     // PutBack must restore the shader object too
                    }
                    else { AskForVariant(m.shader, kw); show = b.keywords; }
                }
                else if (swap && !VariantKnown(m.shader, kw)) AskForVariant(m.shader, kw);
                m.shaderKeywords = (string[])show.Clone();
                lm.kwShown = kwKey;
            }

            Write(lm, fresh);
            if (queue != b.renderQueue || lm.queue || fresh) { if (m.renderQueue != queue) m.renderQueue = queue; lm.queue = true; }
        }

        void AddAcc(string key, Vector4 v, float w)
        {
            Vector4 a; float aw;
            accV.TryGetValue(key, out a);
            accW.TryGetValue(key, out aw);
            accV[key] = a + v * w;
            accW[key] = aw + w;
        }

        static Vector4 Mix(Vector4 cur, Vector4 sum, float w)
        {
            return w >= 1f ? sum / w : cur * (1f - w) + sum;
        }

        static void Forget(LiveMat lm)
        {
            lm.f.Clear(); lm.c.Clear(); lm.v.Clear(); lm.t.Clear(); lm.st.Clear(); lm.tags.Clear();
            lm.kwShown = "";
        }

        /// <summary>Writes the worked-out values that differ from what was written last, and undoes the ones no look wants any more.</summary>
        void Write(LiveMat lm, bool fresh)
        {
            Material m = lm.m;
            MatSnapshot b = lm.normal;

            Stale(lm.f, wf);
            foreach (string n in keyBuf) { float x; if (b.floats.TryGetValue(n, out x)) RecipeEngine.SetNumber(m, n, x); lm.f.Remove(n); }
            foreach (var kv in wf)
            {
                float old;
                if (!fresh && lm.f.TryGetValue(kv.Key, out old) && old == kv.Value) continue;
                RecipeEngine.SetNumber(m, kv.Key, kv.Value);
                lm.f[kv.Key] = kv.Value;
            }
            Stale(lm.c, wc);
            foreach (string n in keyBuf) { Color x; if (b.colors.TryGetValue(n, out x) && m.HasProperty(n)) m.SetColor(n, x); lm.c.Remove(n); }
            foreach (var kv in wc)
            {
                Color old;
                if (!fresh && lm.c.TryGetValue(kv.Key, out old) && old.Equals(kv.Value)) continue;
                if (m.HasProperty(kv.Key)) m.SetColor(kv.Key, kv.Value);
                lm.c[kv.Key] = kv.Value;
            }
            Stale(lm.v, wv);
            foreach (string n in keyBuf) { Vector4 x; if (b.vectors.TryGetValue(n, out x) && m.HasProperty(n)) m.SetVector(n, x); lm.v.Remove(n); }
            foreach (var kv in wv)
            {
                Vector4 old;
                if (!fresh && lm.v.TryGetValue(kv.Key, out old) && old.Equals(kv.Value)) continue;
                if (m.HasProperty(kv.Key)) m.SetVector(kv.Key, kv.Value);
                lm.v[kv.Key] = kv.Value;
            }
            Stale(lm.t, wt);
            foreach (string n in keyBuf) { Texture x; if (b.textures.TryGetValue(n, out x) && m.HasProperty(n)) m.SetTexture(n, x); lm.t.Remove(n); }
            foreach (var kv in wt)
            {
                Texture old;
                if (!fresh && lm.t.TryGetValue(kv.Key, out old) && old == kv.Value) continue;
                if (m.HasProperty(kv.Key)) m.SetTexture(kv.Key, kv.Value);
                lm.t[kv.Key] = kv.Value;
            }
            Stale(lm.st, wst);
            foreach (string n in keyBuf) { Vector4 x; if (b.texST.TryGetValue(n, out x) && m.HasProperty(n)) SetST(m, n, x); lm.st.Remove(n); }
            foreach (var kv in wst)
            {
                Vector4 old;
                if (!fresh && lm.st.TryGetValue(kv.Key, out old) && old.Equals(kv.Value)) continue;
                if (m.HasProperty(kv.Key)) SetST(m, kv.Key, kv.Value);
                lm.st[kv.Key] = kv.Value;
            }
            // tags: lm.tags remembers the NORMAL value, for putting back
            Stale(lm.tags, wtag);
            foreach (string n in keyBuf) { m.SetOverrideTag(n, lm.tags[n]); lm.tags.Remove(n); }
            foreach (var kv in wtag)
            {
                if (!lm.tags.ContainsKey(kv.Key)) lm.tags[kv.Key] = m.GetTag(kv.Key, false, "");
                if (m.GetTag(kv.Key, false, "") != kv.Value) m.SetOverrideTag(kv.Key, kv.Value);
            }
        }

        void Stale<T>(Dictionary<string, T> had, Dictionary<string, T> want)
        {
            keyBuf.Clear();
            foreach (string n in had.Keys) if (!want.ContainsKey(n)) keyBuf.Add(n);
        }

        /// <summary>A look needs a shader feature combination that is not compiled: build it once in the background.</summary>
        void AskForVariant(Shader s, string[] kw)
        {
            string key = s.name + "|" + new KeywordSet(WantedKeywords(s, kw)).Key();
            if (!liveVariantAsked.Add(key)) return;
            Debug.Log(LOG + "a look needs a feature combination that is not compiled yet: " + key);
            if (!cfg.autoBuildVariants) { Note("A look needs a shader feature that is not compiled. Packages > Build compiles it."); return; }
            lookBuildAt = Time.unscaledTime + 2f;
        }

        float lookBuildAt = -1f;

        void TickLookBuild()
        {
            if (lookBuildAt < 0f || Time.unscaledTime < lookBuildAt || runner.Busy || Recording || !cfg.enabled) return;
            lookBuildAt = -1f;
            SetJob("Compiling a feature a look uses", "Every saved look of this model is included", "looks ready");
            StartShaderBuild(true);
        }

        /// <summary>Every feature combination the saved looks need goes into each shader build, or the next build would drop it.</summary>
        void AddLookVariants(Func<string, ShaderRequest> get)
        {
            foreach (Look k in looks.looks)
                foreach (LookMat lm in k.mats)
                {
                    MatEntry en = EntryForEdit(lm.edit);
                    if (en == null || en.mat == null || en.mat.shader == null || !lm.edit.keywordsSet) continue;
                    bool own = string.IsNullOrEmpty(lm.edit.shader);
                    Shader s = own ? en.mat.shader : catalog.Find(lm.edit.shader);
                    if (s == null || s.name.StartsWith("Hidden/Locked/", StringComparison.Ordinal)) continue;
                    string[] kw = own ? MixKeywords(DesiredKeywords(en.mat), lm) : lm.edit.keywords.ToArray();
                    if (!catalog.IsBundleShader(s) && VariantKnown(s, kw)) continue;
                    var set = new KeywordSet(WantedKeywords(s, kw));
                    ShaderRequest r = get(s.name);
                    if (!r.variants.Exists(delegate (KeywordSet x) { return x.Key() == set.Key(); })) r.variants.Add(set);
                }
        }

        // ------------------------------------------------------------------ the Looks tab

        const int LooksTab = 5;
        string newLookName = "";
        string previewLook;
        float previewWeight = 1f;
        GameObject recStrip;
        Text recStripText;

        void SetPreview(string name)
        {
            previewLook = name;
            SendPreview();
        }

        void SendPreview()
        {
            if (Instance != this) return;
            if (previewLook == null) SetLooks(PreviewOwner, null, null, null, 0);
            else SetLooks(PreviewOwner, new[] { previewLook }, new[] { previewWeight }, new[] { 0 }, 1);
        }

        void BuildLooksTab(RectTransform P)
        {
            Ui.Clear(P);
            float y = 8f, pw = RightW;
            Ui.Label("LooksHead", P, "Looks", 10, y, 100, 20, 13, TextAnchor.MiddleLeft, FontStyle.Bold);
            y += 22f;
            Text t = Ui.Label("LooksInfo", P,
                "A look is a set of material changes that Pose Studio toggles and animations can fade in or switch to live. Record one here, then in Pose Studio " +
                "press + Material Look (in the Blendshape section). Colours and numbers fade; textures, shaders and switches flip halfway. " +
                "Your normal edits are not touched.", 10, y, pw - 20, 48, 11, TextAnchor.UpperLeft);
            t.color = Ui.TextDim;
            y += 52f;
            if (boundAvatar == null) { Ui.Label("Empty", P, "Load an avatar in VNyan first.", 10, y, pw - 20, 24, 12); return; }

            Button b;
            if (Recording)
            {
                Image box = Ui.Box("RecBox", P, 8, y, pw - 16, 118, new Color(0.34f, 0.14f, 0.15f, 1f));
                Ui.Label("RecL", box.transform, "Recording '" + rec.name + "'", 10, 6, pw - 40, 20, 13, TextAnchor.MiddleLeft, FontStyle.Bold);
                Text ri = Ui.Label("RecI", box.transform,
                    "Pick materials on the left and change anything on the Properties and Shader tabs. On locked Poiyomi materials press Unlock for editing first " +
                    "(then Lock & optimise again before saving, if you want it fast). Looks are paused while recording.", 10, 28, pw - 40, 46, 11, TextAnchor.UpperLeft);
                ri.color = Ui.Ink;
                b = Ui.Button("Button_RecSave2", box.transform, "Save look", 10, 80, 110, 28, SaveRecording);
                b = Ui.Button("Button_RecCancel2", box.transform, "Cancel", 126, 80, 90, 28, delegate { Confirm("Button_RecCancel2", CancelRecording); });
                b = Ui.Button("Button_Wear", box.transform, "Make the picked material look like...", 226, 80, 250, 28, OpenWearPopup, 11);
                tips.Chip((RectTransform)b.transform, "Wear", "Switch to another of this avatar's materials: the material picked on the left takes on everything from the one you choose, shader and textures included.", false);
                y += 126f;
                List<string> names = new List<string>();
                foreach (LookMat lm in CollectRecorded()) if (!rec.oldParts.Contains(lm)) names.Add(lm.edit.originalName);
                Text ch = Ui.Label("RecChanged", P, names.Count == 0 ? "Nothing changed yet." : "Changed: " + string.Join(", ", names.ToArray()), 10, y, pw - 20, 60, 11, TextAnchor.UpperLeft);
                ch.color = Ui.TextDim;
                return;
            }

            Ui.Label("NewL", P, "New look", 10, y, 64, 24, 12);
            InputField nf = Ui.Input("Input_LookName", P, newLookName, 76, y, 190, 24, InputField.ContentType.Standard, null);
            nf.onValueChanged.AddListener(delegate (string s) { newLookName = s; });
            b = Ui.Button("Button_RecStart", P, "Record", 272, y, 90, 24, delegate { StartRecording(null, newLookName); newLookName = ""; });
            tips.Chip((RectTransform)b.transform, "RecStart", "Start recording: everything you change from now on goes into the new look instead of your normal edits. Press Save look when you are done.", false);
            b = Ui.Button("Button_LookFromEdits", P, "From my current edits", 368, y, 160, 24, delegate { LookFromCurrentEdits(newLookName); newLookName = ""; }, 11);
            tips.Chip((RectTransform)b.transform, "LookFromEdits", "Make a look out of everything you have edited on this model so far, compared to how it shipped. Your edits stay as they are.", false);
            y += 32f;

            float listH = P.rect.height - y - 40f;
            ScrollRect sr;
            RectTransform c = Ui.Scroll("LookList", P, 6, y, pw - 12, listH, out sr);
            float ly = 4f, w = pw - 16f;
            if (looks.looks.Count == 0)
            {
                Text none = Ui.Label("None", c, "No looks for this model yet.", 8, ly, w - 16, 22, 12);
                none.color = Ui.TextDim;
                ly += 26f;
            }
            foreach (Look lk in looks.looks)
            {
                Look k = lk;
                bool shown = previewLook == k.name;
                Image row = Ui.Box("Look_" + k.name, c, 4, ly, w - 8, shown ? 62 : 34, shown ? Ui.Selected : Ui.Panel);
                InputField nameF = Ui.Input("Input_Rename", row.transform, k.name, 6, 5, 200, 24, InputField.ContentType.Standard, null);
                nameF.onEndEdit.AddListener(delegate (string s) { RenameLook(k, s); });
                Text cnt = Ui.Label("Count", row.transform, k.mats.Count + (k.mats.Count == 1 ? " material" : " materials"), 212, 5, 80, 24, 11);
                cnt.color = Ui.TextDim;
                Ui.Button("Button_Show", row.transform, shown ? "Hide" : "Show", 292, 5, 56, 24, delegate { SetPreview(shown ? null : k.name); RebuildTab(); }, 11);
                Ui.Button("Button_EditLook", row.transform, "Edit", 352, 5, 50, 24, delegate { SetPreview(null); StartRecording(k, k.name); }, 11);
                Ui.Button("Button_DupLook", row.transform, "Duplicate", 406, 5, 72, 24, delegate { DuplicateLook(k); }, 11);
                string del = "Button_DelLook_" + k.name;
                Ui.Button(del, row.transform, "Delete", 482, 5, 60, 24, delegate { Confirm(del, delegate { DeleteLook(k); }); }, 11);
                if (shown)
                {
                    Ui.Label("PL", row.transform, "Preview strength", 8, 35, 110, 20, 11);
                    Ui.Slider("Slider_Preview", row.transform, 122, 35, 300, 20, 0f, 1f, previewWeight, false, delegate (float v) { previewWeight = v; SendPreview(); });
                    ly += 28f;
                }
                ly += 38f;
            }
            Ui.SetContentHeight(c, ly);

            b = Ui.Button("Button_CopyLooks", P, "Copy looks from another model...", 10, P.rect.height - 32, 220, 24, OpenCopyLooksPopup, 11);
            tips.Chip((RectTransform)b.transform, "CopyLooks", "Looks belong to one model file. After you update a model under a new file name, copy its looks over here: each one lands on the materials with the same place or name.", false);
            Ui.Button("Button_LooksFolder", P, "Open folder", 236, P.rect.height - 32, 100, 24, delegate { OpenFolder(LooksDir); }, 11);
        }

        void RenameLook(Look k, string s)
        {
            s = (s ?? "").Trim();
            if (s == k.name) return;
            if (s.Length == 0 || LookTaken(s, k)) { SetStatus(s.Length == 0 ? "A look needs a name." : "There is already a look named '" + s + "'."); RebuildTab(); return; }
            if (!k.oldNames.Contains(k.name)) k.oldNames.Add(k.name);
            k.oldNames.Remove(s);
            foreach (Look o in looks.looks) if (o != k) o.oldNames.Remove(s);
            if (previewLook == k.name) previewLook = s;
            k.name = s;
            bool ok = SaveLooks();
            SendPreview();
            if (ok) SetStatus("Renamed to '" + s + "'. Pose Studio toggles that use the old name keep working.");
            RebuildTab();
        }

        void DuplicateLook(Look k)
        {
            Look c = JsonIO.FromJson<Look>(JsonIO.ToJson(k));
            c.name = UniqueLookName(k.name + " copy");
            c.oldNames.Clear();
            looks.looks.Insert(looks.looks.IndexOf(k) + 1, c);
            if (SaveLooks()) SetStatus("Made '" + c.name + "'.");
            RebuildTab();
        }

        void DeleteLook(Look k)
        {
            if (previewLook == k.name) SetPreview(null);
            looks.looks.Remove(k);
            if (SaveLooks()) SetStatus("Deleted look '" + k.name + "'.");
            RebuildTab();
        }

        /// <summary>A list popup over the window; clicking a row runs its action and closes it.</summary>
        void OpenListPopup(string title, List<KeyValuePair<string, Action>> rows)
        {
            ClosePopup();
            Image bg = Ui.Box("ListPopup", root, RightX + 40, TopY + 60, 420, 420, new Color(0.10f, 0.11f, 0.14f, 1f));
            popup = bg.gameObject;
            Ui.Label("T", bg.transform, title, 10, 6, 330, 24, 13, TextAnchor.MiddleLeft, FontStyle.Bold);
            Ui.Button("X", bg.transform, "Close", 344, 6, 66, 24, ClosePopup, 11);
            ScrollRect sr;
            RectTransform c = Ui.Scroll("Rows", bg.transform, 8, 36, 404, 376, out sr);
            float y = 4f;
            foreach (var kv in rows)
            {
                Action act = kv.Value;
                Button b = Ui.Button("Row", c, kv.Key, 4, y, 392, 24, delegate { ClosePopup(); act(); }, 11);
                Text tx = b.GetComponentInChildren<Text>();
                if (tx != null) tx.alignment = TextAnchor.MiddleLeft;
                y += 27f;
            }
            if (rows.Count == 0) { Ui.Label("None", c, "Nothing to show.", 8, y, 380, 24, 12); y += 26f; }
            Ui.SetContentHeight(c, y);
        }

        void OpenWearPopup()
        {
            var rows = new List<KeyValuePair<string, Action>>();
            foreach (MatEntry e in reg.entries)
            {
                if (e.mat == null || selection.Contains(e)) continue;
                MatEntry src = e;
                rows.Add(new KeyValuePair<string, Action>(e.Display, delegate { WearMaterial(src); }));
            }
            OpenListPopup(Primary != null && Primary.mat != null ? "Make " + Primary.mat.name + " look like" : "Pick a material first", rows);
        }

        void OpenCopyLooksPopup()
        {
            var rows = new List<KeyValuePair<string, Action>>();
            try
            {
                if (Directory.Exists(LooksDir))
                    foreach (string f in Directory.GetFiles(LooksDir, "*.json"))
                    {
                        if (string.Equals(Path.GetFileNameWithoutExtension(f), avatarKey, StringComparison.OrdinalIgnoreCase)) continue;
                        LookFile lf = null;
                        try { lf = ReadLookFile(f); } catch { }
                        if (lf == null || lf.looks.Count == 0) continue;
                        string path = f;
                        rows.Add(new KeyValuePair<string, Action>(Path.GetFileNameWithoutExtension(f) + "   (" + lf.looks.Count + ")", delegate { CopyLooksFrom(path); }));
                    }
            }
            catch (Exception e) { SetStatus("Could not list the looks folder: " + e.Message); }
            OpenListPopup("Copy looks from", rows);
        }

        void CopyLooksFrom(string path)
        {
            try
            {
                LookFile lf = ReadLookFile(path);
                string fromTex = Path.Combine(RecipeDir, Path.GetFileNameWithoutExtension(path));
                int n = 0, skipped = 0;
                foreach (Look k in lf.looks)
                {
                    if (LookTaken(k.name, null)) { skipped++; continue; }
                    looks.looks.Add(k);
                    n++;
                    // pictures loaded from files live in the other model's folder: bring them along
                    foreach (LookMat lm in k.mats)
                        foreach (TexEdit te in lm.edit.textures)
                        {
                            if (!te.src.StartsWith("file:", StringComparison.Ordinal)) continue;
                            string rel = te.src.Substring(5).Replace('/', Path.DirectorySeparatorChar);
                            string a = Path.Combine(fromTex, rel), z = Path.Combine(RecipeTexDir, rel);
                            if (!File.Exists(a) || File.Exists(z)) continue;
                            Directory.CreateDirectory(Path.GetDirectoryName(z));
                            File.Copy(a, z);
                        }
                }
                if (n == 0 || SaveLooks()) SetStatus("Copied " + n + " look(s)" + (skipped > 0 ? ", " + skipped + " already here by that name" : "") + ".");
            }
            catch (Exception e) { SetStatus("Copying looks failed: " + e.Message); }
            RebuildTab();
        }

        /// <summary>The recording buttons in the title bar, reachable from every tab.</summary>
        void UpdateRecStrip()
        {
            if (root == null) return;
            if (recStrip == null)
            {
                Image bg = Ui.Box("RecStrip", root, 172, 5, 300, 28, new Color(0.55f, 0.14f, 0.16f, 1f));
                recStrip = bg.gameObject;
                recStripText = Ui.Label("RecName", bg.transform, "", 8, 0, 140, 28, 11, TextAnchor.MiddleLeft, FontStyle.Bold);
                recStripText.horizontalOverflow = HorizontalWrapMode.Wrap;
                Ui.Button("Button_RecSave", bg.transform, "Save look", 152, 3, 78, 22, SaveRecording, 11);
                Ui.Button("Button_RecCancel", bg.transform, "Cancel", 234, 3, 60, 22, delegate { Confirm("Button_RecCancel", CancelRecording); }, 11);
            }
            recStrip.SetActive(Recording);
            if (Recording) recStripText.text = "Recording: " + rec.name;
            if (statusLabel != null)
            {
                RectTransform rt = statusLabel.rectTransform;
                rt.anchoredPosition = new Vector2(Recording ? 480f : 172f, rt.anchoredPosition.y);
                float right = rt.sizeDelta.x;
                if (Recording && statusWidth < 0f) { statusWidth = right; rt.sizeDelta = new Vector2(112f, rt.sizeDelta.y); }
                else if (!Recording && statusWidth >= 0f) { rt.sizeDelta = new Vector2(statusWidth, rt.sizeDelta.y); statusWidth = -1f; }
            }
        }

        float statusWidth = -1f;
    }
}
