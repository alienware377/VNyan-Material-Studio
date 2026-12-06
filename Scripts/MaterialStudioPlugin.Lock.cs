using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace MaterialStudio
{
    /// <summary>
    /// Poiyomi "Lock &amp; optimize" from inside VNyan. Locking writes and compiles a brand new
    /// shader (Poiyomi's own optimizer), which only the Unity editor can do, so it runs as a
    /// background job in the private Unity project; the locked shaders come back in a bundle
    /// and the live materials switch onto them. Unlocking needs no Unity: it switches back to
    /// the full shader the material was locked from.
    /// </summary>
    public partial class MaterialStudioPlugin
    {
        /// <summary>A Poiyomi (or other Thry-optimizer) material that is currently unlocked.</summary>
        public static bool IsUnlockedPoiyomi(Material m)
        {
            return m != null && m.shader != null && m.HasProperty("_ShaderOptimizerEnabled")
                && !m.shader.name.StartsWith("Hidden/", StringComparison.Ordinal);
        }

        static bool UsesThryLock(Material m)
        {
            return m != null && (m.HasProperty("_ShaderOptimizerEnabled") || RecipeEngine.IsLockedPoiyomi(m));
        }

        LockRequest BuildLockRequest(MatEntry e)
        {
            Material m = e.mat;
            var r = new LockRequest { id = e.id, shader = m.shader.name, renderQueue = m.renderQueue };
            // what it wants, not what it shows while a feature waits for its compile
            r.keywords.AddRange(DesiredKeywords(m) ?? new string[0]);
            MatSnapshot s = MatSnapshot.Capture(m);
            foreach (var kv in s.floats) r.floats.Add(new NamedFloat(kv.Key, kv.Value));
            foreach (var kv in s.colors) r.colors.Add(new NamedColor(kv.Key, kv.Value));
            foreach (var kv in s.vectors) r.vectors.Add(new NamedVector(kv.Key, kv.Value));
            foreach (var kv in s.textures)
            {
                Vector4 st;
                s.texST.TryGetValue(kv.Key, out st);
                r.textures.Add(new TexEdit { n = kv.Key, src = kv.Value != null ? "has" : "", stSet = true,
                                             scale = new Vector2(st.x, st.y), offset = new Vector2(st.z, st.w) });
            }
            foreach (var kv in s.animTags) r.tags.Add(new NamedString(kv.Key + "Animated", kv.Value));
            string rt = m.GetTag("RenderType", false, "");
            if (rt.Length > 0) r.tags.Add(new NamedString("RenderType", rt));
            if (s.softDentTag == "1") r.tags.Add(new NamedString(RecipeEngine.SoftDentTag, "1"));
            return r;
        }

        /// <summary>
        /// The soft dent hook version this build writes: SoftDentHook.Version in the Unity toolset,
        /// keep the two equal. 2 has the clap wave, 3 the per-hand sphere cull.
        /// </summary>
        const int SoftDentHookVersion = 3;

        /// <summary>
        /// The hook version built into the material's shader: 0 = none, 1 = the first hook (it had
        /// no version property), else the number the shader declares. The shader's own default is
        /// read, not the material's saved value, which can be left over from an earlier shader.
        /// </summary>
        static int SoftDentHookOf(Material m)
        {
            if (m == null || m.shader == null || !m.HasProperty("_SoftDentAmount")) return 0;
            Shader sh = m.shader;
            int n = sh.GetPropertyCount();
            for (int i = 0; i < n; i++)
                if (sh.GetPropertyName(i) == "_SoftDentVersion")
                {
                    float d = sh.GetPropertyDefaultFloatValue(i);
                    if (d < 0.5f) d = m.GetFloat("_SoftDentVersion");   // no default reported: the saved value is all there is
                    return Mathf.Max(1, Mathf.RoundToInt(d));
                }
            return 1;
        }

        /// <summary>The material's shader has a soft dent hook of any version (an older one still works).</summary>
        static bool HasSoftDentHook(Material m) { return SoftDentHookOf(m) > 0; }

        /// <summary>
        /// Whether a LOCKED material's lock has to be redone for soft dent on/off. Switching on
        /// only needs it when there is no hook at all (an older hook already dents), switching off
        /// when there is any hook, and the explicit "lock again" when the hook is older than this build's.
        /// </summary>
        static bool NeedsSoftDentRelock(Material m, bool on, bool upgrade)
        {
            int v = SoftDentHookOf(m);
            if (upgrade) return v > 0 && v < SoftDentHookVersion;
            return on ? v == 0 : v > 0;
        }

        /// <summary>
        /// Soft dent on or off for the selected Poiyomi materials. The hook is compiled into the
        /// locked shader, so materials whose lock does not match are unlocked (no Unity needed)
        /// and locked again in the background.
        /// </summary>
        void SetSoftDent(bool on) { if (on) NoteSoftDentMissing(); ApplySoftDent(on, false); }

        /// <summary>
        /// The "lock again" button: the selected materials that are ticked and carry an older dent
        /// are locked again so they get the current one. Only ever runs from that button.
        /// </summary>
        void UpgradeSoftDent() { ApplySoftDent(true, true); }

        void ApplySoftDent(bool on, bool upgrade)
        {
            if (!CanEdit()) { RefreshAll(); return; }
            var mats = new List<Material>();
            foreach (MatEntry e in selection)
            {
                if (e.mat == null || !UsesThryLock(e.mat) || mats.Contains(e.mat)) continue;
                // the upgrade touches only the locked, ticked ones with an older dent
                if (upgrade && !(RecipeEngine.IsLockedPoiyomi(e.mat) && NeedsSoftDentRelock(e.mat, true, true)
                                 && e.mat.GetTag(RecipeEngine.SoftDentTag, false, "") == "1")) continue;
                mats.Add(e.mat);
            }
            if (mats.Count == 0) { SetStatus(upgrade ? "None of the selected materials has an older dent." : "Soft dent works on Poiyomi materials only."); RefreshAll(); return; }
            if (runner.Busy) { SetStatus("A job is already running; try again when it finishes."); RefreshAll(); return; }
            bool relock = false;
            foreach (Material m in mats)
                if ((on && IsUnlockedPoiyomi(m)) || (RecipeEngine.IsLockedPoiyomi(m) && NeedsSoftDentRelock(m, on, upgrade))) relock = true;
            if (relock)
            {
                // the lock job must be able to start, or the materials would be left unlocked
                AutoPickSeedProject();
                string project = WorkProject;
                bool can = !string.IsNullOrEmpty(project) && PickEditor(project) != null && CheckNotOpen(project);
                if (!can)
                {
                    SetStatus("Soft dent locks the material again, and that needs Unity and your VSF SDK project: see the log on Packages.");
                    ShowTab(2);
                    return;
                }
            }
            BeginEdit(upgrade ? "soft dent: lock again" : (on ? "soft dent on" : "soft dent off"), mats);
            foreach (Material m in mats) m.SetOverrideTag(RecipeEngine.SoftDentTag, on ? "1" : "");
            MarkDirty();

            if (!relock)
            {
                int older = 0;
                if (on) foreach (Material m in mats) if (RecipeEngine.IsLockedPoiyomi(m) && SoftDentHookOf(m) < SoftDentHookVersion) older++;
                SetStatus("Soft dent " + (on ? "on" : "off") + " for " + mats.Count + " material(s); their locked shaders already match." +
                          (older > 0 ? " " + older + " of them have the older dent: use Lock again for the faster one." : ""));
                RefreshAll();
                return;
            }

            bool needUnlock = false;
            foreach (Material m in mats) if (RecipeEngine.IsLockedPoiyomi(m) && NeedsSoftDentRelock(m, on, upgrade)) needUnlock = true;
            if (needUnlock) UnlockPoiyomi(upgrade ? mats : null);
            int ready = 0;
            foreach (Material m in mats) if (IsUnlockedPoiyomi(m)) ready++;
            if (ready == 0)
            {
                SetStatus("Soft dent needs these materials locked again, and that needs the full Poiyomi shader: add your Poiyomi .unitypackage on Packages, then Build.");
                RefreshAll();
                return;
            }
            StartLock(false, upgrade ? mats : null);
        }

        /// <summary>
        /// Locks the selected unlocked Poiyomi materials (or every one on the avatar); with
        /// <paramref name="only"/> just those materials.
        /// </summary>
        void StartLock(bool all, List<Material> only = null)
        {
            if (runner.Busy) { SetStatus("A job is already running; try again when it finishes."); return; }
            SuspendLive();
            var entries = new List<MatEntry>();
            foreach (MatEntry e in all ? reg.entries : selection)
                if (e.mat != null && IsUnlockedPoiyomi(e.mat) && !entries.Contains(e) && (only == null || only.Contains(e.mat))) entries.Add(e);
            if (entries.Count == 0) { SetStatus(all ? "No unlocked Poiyomi materials on this avatar." : "None of the selected materials is unlocked Poiyomi."); return; }

            AutoPickSeedProject();
            string project = WorkProject;
            if (string.IsNullOrEmpty(project)) { SetStatus("Locking runs Poiyomi's optimizer in Unity: pick your VSF SDK project on the Packages tab first."); ShowTab(2); return; }
            string exe = PickEditor(project);
            if (exe == null || !CheckNotOpen(project)) { ShowTab(2); return; }
            if (!QueuePrepare(project, exe, false)) { ShowTab(2); return; }

            string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
            string jobDir = Path.Combine(UnityDriver.JobsDir, "lock_" + stamp);
            Directory.CreateDirectory(jobDir);
            var job = new MSJob
            {
                kind = "lock",
                resultPath = Path.Combine(jobDir, "result.json"),
                bundleName = "ms_locked_" + stamp,
                outDir = ShaderCatalog.LockDir,
            };
            // what each material looked like when it was sent, to notice edits made meanwhile
            var sent = new Dictionary<string, MatSnapshot>();
            foreach (MatEntry e in entries)
            {
                job.locks.Add(BuildLockRequest(e));
                sent[e.id] = MatSnapshot.Capture(e.mat);
            }
            string jobPath = Path.Combine(jobDir, "job.json");
            File.WriteAllText(jobPath, JsonIO.ToJson(job, true));
            var lockNames = new List<string>();
            foreach (MatEntry e in entries) { if (lockNames.Count < 4) lockNames.Add(e.mat.name); }
            SetJob("Locking " + entries.Count + " Poiyomi material(s)",
                   string.Join(", ", lockNames.ToArray()) + (entries.Count > lockNames.Count ? " +" + (entries.Count - lockNames.Count) + " more" : "") + "   (you can keep editing)",
                   "locked and optimised");
            // a lock asked for while recording belongs to that recording only
            RecSession forRec = rec;
            lockInRecording = Recording;
            runner.Enqueue(new UnityStep
            {
                title = "Locking " + entries.Count + " Poiyomi material(s)",
                exe = exe, project = project, graphics = true,
                extraArgs = "-executeMethod MaterialStudio.EditorTools.MSBatch.Run -msjob \"" + jobPath + "\"",
                logPath = Path.Combine(jobDir, "unity.log"),
                resultPath = job.resultPath,
                onDone = delegate (UnityStep st, MSResult r)
                {
                    lockInRecording = false;
                    if (!r.ok || string.IsNullOrEmpty(r.output)) { SetStatus("Locking failed; see the log on the Packages tab."); return; }
                    if (forRec != rec) { SetStatus("Locking finished, but recording was started or ended meanwhile, so nothing was changed. Lock again."); return; }
                    ApplyLocked(Path.Combine(ShaderCatalog.LockDir, r.output), sent);
                }
            });
            SetStatus("Locking " + entries.Count + " Poiyomi material(s) in the background (Unity, a minute or two)...");
            RefreshAll();
        }

        bool lockInRecording;

        void ApplyLocked(string bundlePath, Dictionary<string, MatSnapshot> sent)
        {
            InvalidateLooks();
            var log = new List<string>();
            LockManifest man = catalog.LoadLockBundle(bundlePath, log);
            foreach (string l in log) runner.Log(l);
            if (man == null) { SetStatus("The locked shaders could not be loaded."); return; }
            // switched off while Unity was locking: keep the shipped look, nothing is saved
            if (!cfg.enabled) { SetStatus("Locking finished, but Material Studio is off, so nothing was changed. Lock again after turning it on."); return; }
            string file = Path.GetFileName(bundlePath);
            var targets = new List<KeyValuePair<Material, Material>>();
            int changedMeanwhile = 0;
            foreach (LockedEntry le in man.entries)
            {
                MatEntry e = reg.EntryById(le.id);
                Material locked = catalog.LockedMaterial(file, le.id);
                if (e == null || e.mat == null || locked == null) continue;
                MatSnapshot before;
                if (sent.TryGetValue(le.id, out before) && RecipeEngine.Diff(before, e.mat, null) != null) changedMeanwhile++;
                targets.Add(new KeyValuePair<Material, Material>(e.mat, locked));
            }
            if (targets.Count == 0) { SetStatus("Nothing to switch: the avatar changed while locking."); return; }
            var mats = new List<Material>();
            foreach (var kv in targets) mats.Add(kv.Key);
            BeginEdit("lock Poiyomi", mats);
            foreach (var kv in targets)
            {
                Material m = kv.Key, locked = kv.Value;
                RecipeEngine.SwapShaderKeepTags(m, locked.shader);
                m.renderQueue = locked.renderQueue;
                m.shaderKeywords = locked.shaderKeywords;
                // OriginalKeywords is the keyword set the locked shader was compiled with (the locked
                // material itself has none); the recipe and the exporter need it to lock it again
                foreach (string tag in new[] { "OriginalShader", "OriginalShaderGUID", "OriginalKeywords", "RenderType" })
                {
                    string v = locked.GetTag(tag, false, "");
                    if (v.Length > 0) m.SetOverrideTag(tag, v);
                }
                if (m.HasProperty("_ShaderOptimizerEnabled")) m.SetFloat("_ShaderOptimizerEnabled", 1f);
                MatEntry e = reg.EntryFor(m);
                if (e != null) e.unlockedPoiyomi = false;
            }
            MarkDirty();
            catalog.Refresh(reg.Shaders());
            SetStatus("Locked and optimised " + targets.Count + " Poiyomi material(s)." +
                      (changedMeanwhile > 0 ? " " + changedMeanwhile + " were edited while locking; lock them again to include those edits." : ""));
            RefreshAll();
        }

        /// <summary>
        /// Gives a locked Poiyomi material the OriginalKeywords tag its shader was compiled with,
        /// when that shader comes from one of the lock bundles. A recipe may carry no tag, an
        /// enum-only one, or the tag of the lock the avatar shipped with.
        /// </summary>
        void HealLockTags(Material m)
        {
            if (m == null || !RecipeEngine.IsLockedPoiyomi(m)) return;
            string okw = catalog.LockedOriginalKeywords(m.shader);
            if (okw.Length == 0 || okw == m.GetTag("OriginalKeywords", false, "")) return;
            Shader full = catalog.Find(RecipeEngine.PoiyomiOriginalShader(m));
            if (full != null && full.name.StartsWith("Hidden/", StringComparison.Ordinal)) full = null;
            if (RecipeEngine.HealthyOriginalKeywords(okw, full)) m.SetOverrideTag("OriginalKeywords", okw);
        }

        /// <summary>Marks a property to stay live (uniform) after locking, like Poiyomi's right-click "Animated".</summary>
        void ToggleLiveWhenLocked(string prop)
        {
            List<Material> mats = Targets(prop);
            mats.RemoveAll(delegate (Material m) { return !UsesThryLock(m); });
            if (mats.Count == 0) return;
            bool on = !IsAnimated(mats[0], prop);
            BeginEdit("live when locked " + prop, mats);
            bool anyLocked = false;
            foreach (Material m in mats)
            {
                m.SetOverrideTag(prop + "Animated", on ? "1" : "");
                if (RecipeEngine.IsLockedPoiyomi(m)) anyLocked = true;
            }
            MarkDirty();
            SetStatus(prop + (on ? " stays live after locking." : " gets baked in when locking.") +
                      (anyLocked ? " Unlock and lock again for it to take effect." : ""));
            RefreshRows();
        }
    }
}
