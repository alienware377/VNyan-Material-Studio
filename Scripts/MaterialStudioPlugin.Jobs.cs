using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using UnityEngine;
using UnityEngine.UI;

namespace MaterialStudio
{
    public partial class MaterialStudioPlugin
    {
        static string CatalogPath { get { return Path.Combine(ShaderCatalog.Dir, "workspace_catalog.json"); } }
        string WorkProject { get { return cfg.useSeedDirectly ? cfg.seedProject : cfg.workspace; } }
        Text jobLog;
        InputField outNameField;
        InputField prefabField;
        float nextLogPaint;
        Text paintedLog;
        int paintedLogVersion;
        string paintedStatus;
        string shaderPickSearch = "";

        // ------------------------------------------------------------------ log pane

        /// <summary>
        /// Replaces a "... in the background" status line once the job queue is empty, so the
        /// title bar does not keep saying a job is running. Other status text is left alone.
        /// </summary>
        void ClearJobStatus()
        {
            if (statusLabel == null || statusLabel.text.IndexOf("in the background", StringComparison.Ordinal) < 0) return;
            string st = runner.status ?? "";
            if (st.StartsWith("failed", StringComparison.Ordinal)) SetStatus("That job failed. The log on the Packages tab says why.");
            else if (st == "cancelled") SetStatus("Cancelled.");
            else SetStatus("Done.");
        }

        void OnJobsFinished()
        {
            ClearJobStatus();
            if (window != null && window.activeSelf && (currentTab == 2 || currentTab == 3)) RebuildTab();
        }

        void TickJobsUi()
        {
            if (jobLog == null || (currentTab != 2 && currentTab != 3)) return;
            if (Time.unscaledTime < nextLogPaint) return;
            nextLogPaint = Time.unscaledTime + 0.5f;
            if (jobLog == paintedLog && runner.logVersion == paintedLogVersion && runner.status == paintedStatus) return;
            PaintLog();
        }

        void PaintLog()
        {
            if (jobLog == null) return;
            int from = Math.Max(0, runner.log.Count - 14);
            var lines = new List<string>();
            lines.Add("Status: " + runner.status);
            for (int i = from; i < runner.log.Count; i++) lines.Add(runner.log[i]);
            string s = string.Join("\n", lines.ToArray());
            if (s.Length > 12000) s = s.Substring(s.Length - 12000);    // a Text past ~16k chars corrupts other windows' glyphs
            jobLog.text = s;
            paintedLog = jobLog;
            paintedLogVersion = runner.logVersion;
            paintedStatus = runner.status;
        }

        RectTransform TabScroll(RectTransform P, float logH, out float contentW)
        {
            Ui.Clear(P);
            ScrollRect sr;
            RectTransform c = Ui.Scroll("TabScroll", P, 6, 6, RightW - 12, P.rect.height - logH - 18, out sr);
            Image lb = Ui.Box("LogBox", P, 6, P.rect.height - logH - 8, RightW - 12, logH, Ui.PanelDark);
            jobLog = Ui.Label("Log", lb.transform, "", 6, 4, RightW - 24, logH - 8, 10, TextAnchor.LowerLeft);
            jobLog.verticalOverflow = VerticalWrapMode.Truncate;
            contentW = RightW - 28;
            PaintLog();
            return c;
        }

        Text Section(RectTransform c, string title, float y, float w)
        {
            Text t = Ui.Label("H_" + title, c, title, 6, y, w, 22, 12, TextAnchor.MiddleLeft, FontStyle.Bold);
            t.color = Ui.Accent;
            return t;
        }

        // ------------------------------------------------------------------ Packages tab

        void BuildPackagesTab(RectTransform P)
        {
            float w;
            RectTransform c = TabScroll(P, 130, out w);
            float y = 4f;
            y = BuildPoiyomiSection(c, y, w);
            Section(c, "Unity project used for shaders and export", y, w); y += 24f;

            Toggle direct = Ui.Check("Toggle_Direct", c, "Use my VSF SDK project directly (no private copy)", 8, y, 420, 22, cfg.useSeedDirectly, delegate (bool v) { cfg.useSeedDirectly = v; SaveConfig(); RebuildTab(); });
            tips.Chip((RectTransform)direct.transform, "Direct", "Off (recommended): Material Studio makes its own private Unity project by copying the SDK parts of your VSF SDK project, so your project is never touched. " +
                "On: it works inside your project instead (adds an Assets/MaterialStudioTools folder and imports packages there). Either way, close that project in Unity while a job runs.", false);
            y += 28f;
            Ui.Label("SeedL", c, "VSF SDK project:", 8, y, 120, 22, 11);
            Text sp = Ui.Label("SeedP", c, string.IsNullOrEmpty(cfg.seedProject) ? "(not picked)" : cfg.seedProject, 130, y, w - 250, 22, 11);
            sp.color = UnityDriver.IsUnityProject(cfg.seedProject) ? Ui.Ink : Ui.Warn;
            Button pk = Ui.Button("Button_PickSeed", c, "Pick folder", w - 110, y, 104, 22, delegate
            {
                string f = NativeFileDialog.PickFolder("Pick your VSF SDK Unity project (the folder with Assets and ProjectSettings)", cfg.seedProject);
                if (string.IsNullOrEmpty(f)) return;
                if (!UnityDriver.IsUnityProject(f)) { SetStatus("That folder is not a Unity project (needs Assets and ProjectSettings)."); return; }
                cfg.seedProject = f;
                cfg.seedFolders.Clear();
                foreach (string a in UnityDriver.AssetFolders(f)) if (UnityDriver.IsDefaultSeedFolder(a)) cfg.seedFolders.Add(a);
                cfg.workspaceSeeded = false;
                SaveConfig();
                RebuildTab();
            }, 11);
            tips.Chip((RectTransform)pk.transform, "PickSeed", "The Unity project you export avatars with (VSF SDK + UniVRM). Its SDK folders are copied so exported avatars keep their VRM components.", false);
            y += 28f;

            if (!cfg.useSeedDirectly && UnityDriver.IsUnityProject(cfg.seedProject))
            {
                Text hint = Ui.Label("SeedHint", c, "Copy these Assets folders into the private project (SDK, UniVRM, physics, shaders your avatars use):", 8, y, w, 20, 11);
                hint.color = Ui.TextDim;
                y += 22f;
                List<string> folders = UnityDriver.AssetFolders(cfg.seedProject);
                float x = 8f;
                foreach (string f in folders)
                {
                    string ff = f;
                    Ui.Check("Seed_" + f, c, f, x, y, 196, 20, cfg.seedFolders.Contains(f), delegate (bool on)
                    {
                        if (on && !cfg.seedFolders.Contains(ff)) cfg.seedFolders.Add(ff);
                        if (!on) cfg.seedFolders.Remove(ff);
                        cfg.workspaceSeeded = false;
                        SaveConfig();
                    });
                    x += 200f;
                    if (x + 196f > w) { x = 8f; y += 22f; }
                }
                if (x > 8f) y += 22f;
                Ui.Label("WsL", c, "Private project: " + cfg.workspace + (UnityDriver.IsUnityProject(cfg.workspace) ? (cfg.workspaceSeeded ? "  (ready)" : "  (will refresh)") : "  (made on first build)"), 8, y, w, 20, 10).color = Ui.TextDim;
                y += 26f;
            }

            Section(c, "Shader packages", y, w); y += 24f;
            if (cfg.packages.Count == 0)
            {
                Text none = Ui.Label("NoPk", c, "None yet. Add Poiyomi, lilToon or any shader .unitypackage (or a folder of shaders).", 8, y, w, 20, 11);
                none.color = Ui.TextDim;
                y += 22f;
            }
            for (int i = 0; i < cfg.packages.Count; i++)
            {
                PackageEntry pe = cfg.packages[i];
                string have = pe.warudoOnly ? pe.importedStampWarudo : pe.importedStamp;
                bool imported = !string.IsNullOrEmpty(have) && have == Stamp(pe);
                PoiScan ps = File.Exists(pe.path) || Directory.Exists(pe.path) ? ScanFor(pe.path, pe.isFolder) : null;
                string what = ps != null ? ps.Describe() : "";
                Ui.Label("Pk" + i, c, Path.GetFileName(pe.path.TrimEnd('\\', '/')) + (pe.isFolder ? "  (folder)" : "") + (what.Length > 0 ? "  -  " + what : ""), 8, y, w - 230, 20, 11);
                Text st = Ui.Label("PkS" + i, c, !File.Exists(pe.path) && !Directory.Exists(pe.path) ? "missing" :
                    (imported ? "imported" : pe.warudoOnly ? "imports on next .warudo export" : "imports on next build"), w - 220, y, 140, 20, 10);
                st.color = imported ? Ui.Good : Ui.Warn;
                Ui.Button("PkX" + i, c, "Remove", w - 72, y, 66, 20, delegate { cfg.packages.Remove(pe); SaveConfig(); RebuildTab(); }, 10);
                y += 20f;
                Toggle wo = Ui.Check("PkW" + i, c, "Only for .warudo exports", 20, y, 260, 18, pe.warudoOnly, delegate (bool v) { pe.warudoOnly = v; SaveConfig(); RebuildTab(); });
                if (i == 0) tips.Chip((RectTransform)wo.transform, "WarudoOnly", "Tick this for shaders that need a newer Unity than the VSF SDK's 2019.4 (Poiyomi 9.3 and later, for example; Material Studio ticks those itself). They then go only into the newer project .warudo exports use, so the 2019.4 project keeps working.", false);
                y += 22f;
                if (ps != null && ps.done && ps.TooNewForVsf)
                {
                    Text tn = Ui.Label("PkN" + i, c, "Poiyomi " + ps.Newest + " does not compile in the VSF SDK's Unity 2019.4, so it can only go into .warudo exports. For .vsfavatar work use Poiyomi " + PoiyomiHelp.FreeVersion + ".", 20, y, w - 28, 30, 10, TextAnchor.UpperLeft);
                    tn.color = Ui.Warn;
                    y += 32f;
                }
            }
            Button ap = Ui.Button("Button_AddPkg", c, "Add .unitypackage", 8, y, 150, 24, delegate
            {
                string f = NativeFileDialog.OpenFile("Pick a shader .unitypackage", Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + "\\Downloads", "Unity package (*.unitypackage)", "*.unitypackage");
                if (string.IsNullOrEmpty(f)) return;
                AddPackage(f, false);
            });
            tips.Chip((RectTransform)ap.transform, "AddPkg", "Pick a shader's .unitypackage (Poiyomi, lilToon, or any custom shader). It is imported into the Unity project on the next Build and its shaders show up below.", false);
            Button af = Ui.Button("Button_AddFolder", c, "Add shader folder", 164, y, 150, 24, delegate
            {
                string f = NativeFileDialog.PickFolder("Pick a folder with .shader files (and their .meta files)", cfg.seedProject);
                if (string.IsNullOrEmpty(f)) return;
                AddPackage(f, true);
            });
            tips.Chip((RectTransform)af.transform, "AddFolder", "A folder of shaders already unpacked (for example Assets/_PoiyomiShaders from another project). It is copied into the Unity project's Assets.", false);
            y += 32f;

            Section(c, "Shaders to build", y, w); y += 24f;
            List<CatalogShader> cats = catalog.workspace != null ? catalog.workspace.shaders : new List<CatalogShader>();
            HashSet<string> needed = NeededShaders();
            if (cats.Count == 0)
            {
                Text n = Ui.Label("NoCat", c, "Press Build once: it imports your packages and lists their shaders here. Shaders this avatar needs (unlocked Poiyomi, swapped shaders) are always included.", 8, y, w, 34, 11, TextAnchor.UpperLeft);
                n.color = Ui.TextDim;
                y += 36f;
            }
            else
            {
                Ui.Label("FindL", c, "Find", 8, y, 36, 22, 11);
                InputField sf = Ui.Input("Input_PickSearch", c, shaderPickSearch, 46, y, 200, 22, InputField.ContentType.Standard, null);
                sf.onValueChanged.AddListener(delegate (string s) { shaderPickSearch = s; });
                Ui.Button("Button_ApplyFind", c, "Filter", 250, y, 60, 22, delegate { RebuildTab(); }, 11);
                Ui.Button("Button_PickNone", c, "Untick all", 316, y, 80, 22, delegate { cfg.wantedShaders.Clear(); SaveConfig(); RebuildTab(); }, 11);
                y += 26f;
                string q = (shaderPickSearch ?? "").Trim().ToLowerInvariant();
                foreach (CatalogShader cs in cats)
                {
                    if (cs == null || string.IsNullOrEmpty(cs.name)) continue;
                    if (q.Length > 0 && cs.name.ToLowerInvariant().IndexOf(q, StringComparison.Ordinal) < 0) continue;
                    string nm = cs.name;
                    bool need = needed.Contains(nm);
                    string label = nm + (need ? "   (needed by this avatar)" : "") + (cs.hasErrors ? "   (has compile errors)" : "");
                    Toggle t = Ui.Check("Want", c, label, 8, y, w - 16, 20, need || cfg.wantedShaders.Contains(nm), delegate (bool on)
                    {
                        if (on && !cfg.wantedShaders.Contains(nm)) cfg.wantedShaders.Add(nm);
                        if (!on) cfg.wantedShaders.Remove(nm);
                        SaveConfig();
                    });
                    if (need) t.interactable = false;
                    if (cs.hasErrors) t.GetComponentInChildren<Text>().color = Ui.Warn;
                    y += 22f;
                }
            }
            y += 6f;
            Button bb = Ui.Button("Button_Build", c, runner.Busy ? "Working..." : "Build shader bundle", 8, y, 180, 28, StartShaderBuild);
            tips.Chip((RectTransform)bb.transform, "Build", "Runs Unity in the background: sets up the project, imports new packages, then compiles the ticked shaders (with the exact features your materials use) into a bundle VNyan loads right away. " +
                "First run takes several minutes. VNyan stays usable.", false);
            Ui.Button("Button_Cancel", c, "Cancel", 194, y, 80, 28, delegate { runner.Cancel(); ClearJobStatus(); RebuildTab(); });
            y += 36f;
            Ui.SetContentHeight(c, y);
        }

        static string Stamp(PackageEntry pe)
        {
            try
            {
                if (pe.isFolder) return Directory.Exists(pe.path) ? "dir:" + Directory.GetLastWriteTimeUtc(pe.path).Ticks : "";
                var fi = new FileInfo(pe.path);
                return fi.Exists ? fi.Length + ":" + fi.LastWriteTimeUtc.Ticks : "";
            }
            catch { return ""; }
        }

        void AddPackage(string path, bool folder)
        {
            foreach (PackageEntry pe in cfg.packages)
                if (string.Equals(pe.path, path, StringComparison.OrdinalIgnoreCase)) { SetStatus("Already in the list."); return; }
            cfg.packages.Add(new PackageEntry { path = path, isFolder = folder });
            SaveConfig();
            SetStatus("Added " + Path.GetFileName(path.TrimEnd('\\', '/')) + ". Press Build to import it.");
            RebuildTab();
        }

        /// <summary>Shaders this avatar needs from the bundle: unlocked/locked Poiyomi originals and swapped-in bundle shaders.</summary>
        HashSet<string> NeededShaders()
        {
            var set = new HashSet<string>();
            foreach (MatEntry e in reg.entries)
            {
                if (e.mat == null || e.mat.shader == null) continue;
                string orig = RecipeEngine.PoiyomiOriginalShader(e.mat);
                if (orig.Length > 0)
                {
                    set.Add(orig);
                    string alt = RecipeEngine.PoiyomiAltName(orig);   // the same shader in a newer Poiyomi package
                    if (alt != null) set.Add(alt);
                }
                if (catalog.IsBundleShader(e.mat.shader)) set.Add(e.mat.shader.name);
            }
            return set;
        }

        List<ShaderRequest> BuildRequests()
        {
            SuspendLive();
            var map = new Dictionary<string, ShaderRequest>();
            Func<string, ShaderRequest> get = delegate (string n)
            {
                ShaderRequest r;
                if (!map.TryGetValue(n, out r)) { r = new ShaderRequest { name = n }; map[n] = r; }
                return r;
            };
            foreach (string n in cfg.wantedShaders) get(n);
            foreach (MatEntry e in reg.entries)
            {
                if (e.mat == null || e.mat.shader == null) continue;
                string orig = RecipeEngine.PoiyomiOriginalShader(e.mat);
                bool fromBundle = catalog.IsBundleShader(e.mat.shader);
                string[] wantKw = DesiredKeywords(e.mat);
                bool missing = pendingKw.ContainsKey(e.mat) || !VariantKnown(e.mat.shader, wantKw);
                if (orig.Length == 0 && !fromBundle && !missing) continue;
                ShaderRequest r = get(orig.Length > 0 ? orig : e.mat.shader.name);
                // the material's numbers let the editor's own property drawers pick keywords
                var fs = new FloatSet();
                Shader sh = e.mat.shader;
                int n = sh.GetPropertyCount();
                for (int i = 0; i < n; i++)
                {
                    PropType t = RecipeEngine.KindOf(sh, i);
                    if (t != PropType.Float && t != PropType.Int) continue;
                    string pn = sh.GetPropertyName(i);
                    fs.f.Add(new NamedFloat(pn, t == PropType.Int ? RecipeEngine.GetIntProp(e.mat, pn) : e.mat.GetFloat(pn)));
                }
                r.materials.Add(fs);
                if (fromBundle || missing)
                {
                    r.variants.AddRange(VariantsToCompile(e.mat, wantKw));
                    requestedKey[e.mat] = new KeywordSet(WantedKeywords(sh, wantKw)).Key();
                }
            }
            AddLookVariants(get);
            if (Recording)
                foreach (MatSnapshot b in rec.before.Values)
                {
                    // the normal state comes back after the recording, so its shader must stay in the bundle
                    if (b.shader == null || !catalog.IsBundleShader(b.shader)) continue;
                    var set = new KeywordSet(WantedKeywords(b.shader, b.keywords));
                    ShaderRequest r = get(b.shaderName);
                    if (!r.variants.Exists(delegate (KeywordSet x) { return x.Key() == set.Key(); })) r.variants.Add(set);
                }
            return new List<ShaderRequest>(map.Values);
        }

        /// <summary>Workspace setup + package imports + toolset, as runner steps. False when it cannot start.</summary>
        bool QueuePrepare(string project, string exe, bool forExport)
        {
            var notes2 = new List<string>();
            if (cfg.useSeedDirectly)
            {
                if (!UnityDriver.IsUnityProject(project)) { runner.Log("Pick your VSF SDK project on the Packages tab first."); return false; }
            }
            else if (!cfg.workspaceSeeded || !UnityDriver.IsUnityProject(project))
            {
                if (UnityDriver.IsUnityProject(cfg.seedProject))
                {
                    string seed = cfg.seedProject;
                    var folders = new List<string>(cfg.seedFolders);
                    runner.Enqueue(new UnityStep
                    {
                        title = "Copying SDK folders into the private project",
                        project = project,
                        work = delegate (List<string> n) { return UnityDriver.SeedWorkspace(seed, project, folders, n); },
                        onDone = delegate (UnityStep s, MSResult r) { if (r.ok) { cfg.workspaceSeeded = true; SaveConfig(); } }
                    });
                }
                else
                {
                    if (forExport) { runner.Log("Exporting needs the VSF SDK: pick your VSF SDK project on the Packages tab first."); return false; }
                    if (!UnityDriver.IsUnityProject(project))
                        runner.Enqueue(new UnityStep
                        {
                            title = "Creating the private Unity project", exe = exe, project = project, createProject = true, graphics = false,
                            logPath = Path.Combine(UnityDriver.JobsDir, "create.log"),
                        });
                }
            }
            foreach (PackageEntry pe in cfg.packages)
            {
                if (pe.warudoOnly || (pe.importedStamp == Stamp(pe) && pe.importedStamp.Length > 0)) continue;
                PackageEntry p = pe;
                if (pe.isFolder)
                {
                    runner.Enqueue(new UnityStep
                    {
                        title = "Copying " + Path.GetFileName(pe.path.TrimEnd('\\', '/')),
                        project = project,
                        work = delegate (List<string> n)
                        {
                            string dst = Path.Combine(Path.Combine(project, "Assets"), Path.GetFileName(p.path.TrimEnd('\\', '/')));
                            UnityDriver.CopyTree(p.path, dst, null);
                            return true;
                        },
                        onDone = delegate (UnityStep s, MSResult r) { if (r.ok) { p.importedStamp = Stamp(p); SaveConfig(); } }
                    });
                }
                else
                {
                    if (!File.Exists(pe.path)) { runner.Log("Package missing: " + pe.path); continue; }
                    runner.Enqueue(new UnityStep
                    {
                        title = "Importing " + Path.GetFileName(pe.path), exe = exe, project = project, graphics = false,
                        extraArgs = "-importPackage \"" + pe.path + "\"",
                        logPath = Path.Combine(UnityDriver.JobsDir, "import.log"),
                        onDone = delegate (UnityStep s, MSResult r) { if (r.ok) { p.importedStamp = Stamp(p); SaveConfig(); } }
                    });
                }
            }
            runner.Enqueue(new UnityStep
            {
                title = "Installing the Material Studio editor scripts",
                project = project,
                work = delegate (List<string> n) { return UnityDriver.InstallToolset(project, n); }
            });
            foreach (string s in notes2) runner.Log(s);
            return true;
        }

        /// <summary>
        /// First-time help: find a VSF SDK project in Unity Hub's project list (the most recently
        /// opened one wins), so Lock and Build work without a trip to the Packages tab.
        /// </summary>
        bool AutoPickSeedProject()
        {
            if (UnityDriver.IsUnityProject(cfg.seedProject)) return true;
            try
            {
                string hub = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), Path.Combine("UnityHub", "projects-v1.json"));
                if (!File.Exists(hub)) return false;
                string best = null;
                DateTime bestTime = DateTime.MinValue;
                foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(hub), "\"path\":\"((?:[^\"\\\\]|\\\\.)*)\""))
                {
                    string p = m.Groups[1].Value.Replace("\\\\", "\\");
                    if (!UnityDriver.IsUnityProject(p) || !Directory.Exists(Path.Combine(p, Path.Combine("Assets", "VSF SDK")))) continue;
                    string lib = Path.Combine(p, "Library");
                    DateTime t = Directory.Exists(lib) ? Directory.GetLastWriteTimeUtc(lib) : Directory.GetLastWriteTimeUtc(p);
                    if (t > bestTime) { bestTime = t; best = p; }
                }
                if (best == null) return false;
                cfg.seedProject = best;
                cfg.seedFolders.Clear();
                foreach (string a in UnityDriver.AssetFolders(best)) if (UnityDriver.IsDefaultSeedFolder(a)) cfg.seedFolders.Add(a);
                cfg.workspaceSeeded = false;
                SaveConfig();
                runner.Log("Using your VSF SDK project " + best + " (change it on the Packages tab). Copying: " + string.Join(", ", cfg.seedFolders.ToArray()));
                return true;
            }
            catch (Exception e) { runner.Log("Could not look up Unity Hub projects: " + e.Message); return false; }
        }

        string PickEditor(string project)
        {
            var n = new List<string>();
            string probe = UnityDriver.IsUnityProject(project) ? project : cfg.seedProject;
            string exe = UnityDriver.EditorFor(probe, cfg.unityExe, n);
            foreach (string s in n) runner.Log(s);
            if (exe == null) runner.Log("No Unity editor found. Install Unity 2019.4.31f1 (the VSF SDK version) with Unity Hub, or pick Unity.exe on Settings.");
            return exe;
        }

        bool CheckNotOpen(string project)
        {
            if (UnityDriver.IsUnityProject(project) && UnityDriver.ProjectIsOpen(project))
            {
                runner.Log("That Unity project is open in the Unity editor. Close it there first (Unity allows one editor per project).");
                return false;
            }
            return true;
        }

        void StartShaderBuild() { StartShaderBuild(false); }

        void StartShaderBuild(bool automatic)
        {
            if (!automatic) SetJob("Building the shader bundle", "Compiles the ticked shaders plus the features your materials use", "new shaders loaded");
            if (runner.Busy) { SetStatus("A job is already running."); return; }
            AutoPickSeedProject();
            string project = WorkProject;
            if (string.IsNullOrEmpty(project)) { runner.Log("Pick your VSF SDK project first."); RebuildTab(); return; }
            string exe = PickEditor(project);
            if (exe == null || !CheckNotOpen(project)) { RebuildTab(); return; }
            if (!QueuePrepare(project, exe, false)) { RebuildTab(); return; }

            string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
            string jobDir = Path.Combine(UnityDriver.JobsDir, "build_" + stamp);
            Directory.CreateDirectory(jobDir);
            var job = new MSJob
            {
                kind = "catalog shaders",
                resultPath = Path.Combine(jobDir, "result.json"),
                catalogPath = CatalogPath,
                shaders = BuildRequests(),
                bundleName = "ms_shaders_" + stamp,
                outDir = ShaderCatalog.BundleDir,
            };
            string jobPath = Path.Combine(jobDir, "job.json");
            File.WriteAllText(jobPath, JsonIO.ToJson(job, true));
            runner.Enqueue(new UnityStep
            {
                title = job.shaders.Count > 0 ? "Compiling " + job.shaders.Count + " shader(s)" : "Listing the project's shaders",
                exe = exe, project = project, graphics = true,
                extraArgs = "-executeMethod MaterialStudio.EditorTools.MSBatch.Run -msjob \"" + jobPath + "\"",
                logPath = Path.Combine(jobDir, "unity.log"),
                resultPath = job.resultPath,
                onDone = delegate (UnityStep s, MSResult r)
                {
                    catalog.LoadWorkspaceCatalog(CatalogPath);
                    if (r.ok && !string.IsNullOrEmpty(r.output)) LoadNewBundle(Path.Combine(ShaderCatalog.BundleDir, r.output));
                    catalog.Refresh(reg.Shaders());
                    FinishVariantBuild(r.ok && !string.IsNullOrEmpty(r.output));
                    RefreshAll();
                }
            });
            SetStatus("Building in the background...");
            RebuildTab();
        }

        /// <summary>Swap in a freshly built shader bundle and re-point materials at its shaders.</summary>
        void LoadNewBundle(string path)
        {
            InvalidateLooks();
            var log = new List<string>();
            var oldUsers = new List<KeyValuePair<Material, string>>();
            foreach (MatEntry e in reg.entries)
                if (e.mat != null && catalog.IsBundleShader(e.mat.shader)) oldUsers.Add(new KeyValuePair<Material, string>(e.mat, e.mat.shader.name));
            // a recording puts its snapshots back at the end: they must name the new build's shaders too
            var oldSnaps = new List<MatSnapshot>();
            if (Recording)
            {
                foreach (MatSnapshot s in rec.before.Values) if (catalog.IsBundleShader(s.shader)) oldSnaps.Add(s);
                foreach (MatSnapshot s in rec.worn.Values) if (catalog.IsBundleShader(s.shader)) oldSnaps.Add(s);
            }
            if (!catalog.LoadBundleFile(path, log)) { foreach (string l in log) runner.Log(l); return; }
            try { File.WriteAllText(ShaderCatalog.ActiveFile, Path.GetFileName(path)); } catch { }
            foreach (string l in log) runner.Log(l);
            catalog.Refresh(reg.Shaders());
            int moved = 0;
            foreach (var kv in oldUsers)
            {
                Shader ns = catalog.Find(kv.Value);
                if (ns != null && ns != kv.Key.shader) { RecipeEngine.SwapShaderKeepTags(kv.Key, ns); moved++; }
            }
            foreach (MatSnapshot s in oldSnaps)
            {
                Shader ns = catalog.FindBundleShader(s.shaderName);
                if (ns != null) s.shader = ns;
            }
            ShaderLayout.ClearCache();
            if (moved > 0) runner.Log("Moved " + moved + " material(s) onto the new build.");
            runner.Log("New shaders are ready: pick them on the Shader tab" +
                       (reg.entries.Exists(delegate (MatEntry e) { return e.mat != null && RecipeEngine.IsLockedPoiyomi(e.mat); }) ? ", or Unlock your Poiyomi materials." : "."));
        }

        // ------------------------------------------------------------------ Export tab

        void BuildExportTab(RectTransform P)
        {
            float w;
            RectTransform c = TabScroll(P, 150, out w);
            float y = 4f;
            Section(c, "Export a .vsfavatar with your edits baked in", y, w); y += 26f;

            string kind = ExportKind;
            Toggle a = SourceCheck(c, "Src_Vsf", "From this avatar's .vsfavatar file", "vsfavatar", y, 300);
            tips.Chip((RectTransform)a.transform, "SrcVsf", "Rebuilds the avatar from the .vsfavatar file inside the private Unity project. Needs the private project set up from your VSF SDK project (Packages tab) and the avatar's shaders added there.", false);
            y += 24f;
            if (kind == "vsfavatar")
            {
                Text f = Ui.Label("VsfP", c, string.IsNullOrEmpty(cfg.exportVsf) ? "(unknown: browse to it)" : cfg.exportVsf, 30, y, w - 140, 34, 11, TextAnchor.UpperLeft);
                f.color = File.Exists(cfg.exportVsf) ? Ui.Ink : Ui.Warn;
                Ui.Button("Button_BrowseVsf", c, "Browse", w - 100, y, 90, 22, delegate
                {
                    string p = NativeFileDialog.OpenFile("Pick the avatar's .vsfavatar", StartDir(cfg.exportVsf, cfg.exportOut), "VSF avatar (*.vsfavatar)", "*.vsfavatar");
                    if (string.IsNullOrEmpty(p)) return;
                    cfg.exportVsf = p;
                    RememberAvatarPath(p);
                    SaveConfig();
                    RebuildTab();
                }, 11);
                y += 38f;
            }
            Toggle b = SourceCheck(c, "Src_Prefab", "From the avatar's prefab in its Unity project", "prefab", y, 340);
            tips.Chip((RectTransform)b.transform, "SrcPrefab", "Best quality when you still have the project you made the avatar in: the edits are applied to COPIES of its materials and exported with the VSF SDK's own settings. Your prefab and materials are not changed.", false);
            y += 24f;
            if (kind == "prefab")
            {
                Ui.Label("ProjL", c, "Project:", 30, y, 70, 22, 11);
                Ui.Label("ProjP", c, string.IsNullOrEmpty(cfg.exportProject) ? "(pick)" : cfg.exportProject, 100, y, w - 210, 22, 11);
                Ui.Button("Button_PickProj", c, "Pick", w - 100, y, 90, 22, delegate
                {
                    string p = NativeFileDialog.PickFolder("Pick the avatar's Unity project", cfg.exportProject);
                    if (!string.IsNullOrEmpty(p)) { cfg.exportProject = p; SaveConfig(); RebuildTab(); }
                }, 11);
                y += 26f;
                Ui.Label("PrefL", c, "Prefab:", 30, y, 70, 22, 11);
                InputField pf = prefabField = Ui.Input("Input_Prefab", c, cfg.exportPrefab, 100, y, w - 210, 22, InputField.ContentType.Standard, delegate (string s) { cfg.exportPrefab = s.Trim(); SaveConfig(); });
                ((Text)pf.placeholder).text = "Assets/.../MyAvatar.prefab";
                Ui.Button("Button_PickPrefab", c, "Browse", w - 100, y, 90, 22, delegate
                {
                    string start = UnityDriver.IsUnityProject(cfg.exportProject) ? Path.Combine(cfg.exportProject, "Assets") : "";
                    string p = NativeFileDialog.OpenFile("Pick the avatar prefab", start, "Prefab (*.prefab)", "*.prefab");
                    if (string.IsNullOrEmpty(p)) return;
                    string proj = cfg.exportProject;
                    if (UnityDriver.IsUnityProject(proj) && p.StartsWith(proj, StringComparison.OrdinalIgnoreCase))
                        cfg.exportPrefab = p.Substring(proj.TrimEnd('\\', '/').Length + 1).Replace('\\', '/');
                    else { SetStatus("Pick a prefab inside the project folder."); return; }
                    SaveConfig(); RebuildTab();
                }, 11);
                y += 30f;
            }
            Toggle wt = SourceCheck(c, "Src_Warudo", "From a .warudo file (Warudo character mod)", "warudo", y, 340);
            tips.Chip((RectTransform)wt.transform, "SrcWarudo", "Turns a Warudo mod into a .vsfavatar with your edits: the mod's own components and physics are rebuilt and it gets the humanoid and VRM setup, the way the Warudo Importer does it. " +
                "Warudo mods are made with a newer Unity than the VSF SDK, so this uses a newer Unity in a second private project, and the file loads in VNyan but not in VSeeFace.", false);
            y += 24f;
            if (kind == "warudo") y = BuildWarudoSource(c, y, w);

            Section(c, "Output", y, w); y += 24f;
            string defDir = DefaultOutDir();
            Ui.Label("OutL", c, "Folder:", 8, y, 60, 22, 11);
            Ui.Label("OutP", c, string.IsNullOrEmpty(cfg.exportOut) ? defDir + "  (default)" : cfg.exportOut, 70, y, w - 180, 34, 11, TextAnchor.UpperLeft);
            Ui.Button("Button_PickOut", c, "Pick", w - 100, y, 90, 22, delegate
            {
                string p = NativeFileDialog.PickFolder("Where should the new .vsfavatar go?", string.IsNullOrEmpty(cfg.exportOut) ? defDir : cfg.exportOut);
                if (!string.IsNullOrEmpty(p)) { cfg.exportOut = p; SaveConfig(); RebuildTab(); }
            }, 11);
            y += 38f;
            Ui.Label("NameL", c, "File:", 8, y, 60, 22, 11);
            InputField nf = outNameField = Ui.Input("Input_OutName", c, cfg.exportName, 70, y, 280, 22, InputField.ContentType.Standard, delegate (string s) { cfg.exportName = s.Trim(); SaveConfig(); });
            ((Text)nf.placeholder).text = DefaultOutName();
            y += 30f;

            Section(c, "Options", y, w); y += 24f;
            Toggle t1 = Ui.Check("Toggle_LiveWeights", c, "Include Weight Studio's live weight paint", 8, y, w - 20, 22, cfg.applyLiveWeights, delegate (bool v) { cfg.applyLiveWeights = v; SaveConfig(); });
            tips.Chip((RectTransform)t1.transform, "LiveW", "Writes the bone weights you painted with Weight Studio (including >4 influences) into the export, exactly as VNyan shows them now. Weights from Bone Weight Smoother or JigglyPhys are left out on purpose: those plugins redo their work on every load, so baking them in would apply them twice. Only meshes that really differ are changed; the log lists them.", false);
            y += 24f;
            Toggle t2 = Ui.Check("Toggle_Relock", c, "Keep Poiyomi locked where it is locked now (recommended)", 8, y, w - 20, 22, cfg.relockPoiyomi, delegate (bool v) { cfg.relockPoiyomi = v; SaveConfig(); });
            tips.Chip((RectTransform)t2.transform, "Relock", "Each Poiyomi material comes out locked or unlocked exactly as it is in VNyan right now (Lock & optimise / Unlock on the Shader tab). Off: everything is exported unlocked. Needs the matching Poiyomi version in the Unity project.", false);
            y += 24f;
            Toggle t4 = Ui.Check("Toggle_IncludeUnused", c, "Include unused assets from the original file", 8, y, w - 20, 22, cfg.includeUnusedAssets, delegate (bool v) { cfg.includeUnusedAssets = v; SaveConfig(); });
            tips.Chip((RectTransform)t4.transform, "IncludeUnused", "Packs everything the original .vsfavatar had, under the original names, even assets nothing uses any more (like textures your edits replaced). Off: only what the avatar uses now, for a smaller file. Exports from a prefab always pack what the prefab uses.", false);
            y += 24f;
            Toggle t3 = Ui.Check("Toggle_LoadAfter", c, "Load the new avatar in VNyan when done", 8, y, w - 20, 22, cfg.loadAfterExport, delegate (bool v) { cfg.loadAfterExport = v; SaveConfig(); });
            tips.Chip((RectTransform)t3.transform, "LoadAfter", "Loads the exported file through VNyan's normal avatar loading, so you can check it straight away.", false);
            y += 30f;

            Button ex = Ui.Button("Button_Export", c, runner.Busy ? "Working..." : "Export .vsfavatar", 8, y, 180, 30, StartExport);
            tips.Chip((RectTransform)ex.transform, "Export", "Saves your edits, snapshots live weights, then has Unity rebuild the avatar with everything applied, using the same settings as the VSF SDK's own exporter. " +
                (ExportKind == "warudo" ? "A file made from a .warudo mod loads in VNyan (VSeeFace's older Unity cannot open it)." : "VNyan and VSeeFace both load the result."), false);
            Ui.Button("Button_CancelEx", c, "Cancel", 194, y, 80, 30, delegate { runner.Cancel(); ClearJobStatus(); RebuildTab(); });
            y += 40f;

            Section(c, "Other exporters", y, w); y += 24f;
            Text info = Ui.Label("OtherInfo", c,
                "Weight Studio's .vbx / VRM exports read the live materials, so your edits are already in them. " +
                "Its Unity window, and the Warudo Importer's exporter, read this model's saved edits from: " +
                (string.IsNullOrEmpty(avatarKey) ? "(no avatar)" : RecipePath), 8, y, w - 16, 56, 11, TextAnchor.UpperLeft);
            info.color = Ui.TextDim;
            y += 60f;
            Ui.SetContentHeight(c, y);
        }

        /// <summary>The export source; anything unknown from an old config counts as the .vsfavatar file.</summary>
        string ExportKind { get { return cfg.exportSourceKind == "prefab" || cfg.exportSourceKind == "warudo" ? cfg.exportSourceKind : "vsfavatar"; } }

        /// <summary>One of the source choices; picking one turns the others off (unticking does nothing).</summary>
        Toggle SourceCheck(RectTransform c, string name, string label, string kind, float y, float w)
        {
            return Ui.Check(name, c, label, 8, y, w, 22, ExportKind == kind, delegate (bool on)
            {
                // a name typed for another source's avatar must not carry over and overwrite its file
                if (on && ExportKind != kind) { cfg.exportName = ""; if (outNameField != null) outNameField.text = ""; }
                if (on) cfg.exportSourceKind = kind;
                SaveConfig();
                RebuildTab();
            });
        }

        /// <summary>A folder a file dialog can open at; never throws (an empty path used to crash Browse).</summary>
        static string StartDir(params string[] hints)
        {
            foreach (string h in hints)
            {
                if (string.IsNullOrEmpty(h)) continue;
                try
                {
                    if (Directory.Exists(h)) return h;
                    string d = Path.GetDirectoryName(h);
                    if (!string.IsNullOrEmpty(d) && Directory.Exists(d)) return d;
                }
                catch { }
            }
            return Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        }

        /// <summary>VNyan only reports the avatar's file name, so remember its full path once it is known.</summary>
        void RememberAvatarPath(string full)
        {
            string n = Path.GetFileName(full);
            cfg.avatarPaths.RemoveAll(delegate (NamedString x) { return x == null || string.Equals(x.n, n, StringComparison.OrdinalIgnoreCase); });
            cfg.avatarPaths.Add(new NamedString(n, full));
        }

        /// <summary>Turns a bare file name into a full path: remembered picks, then the export folders.</summary>
        string ResolveAvatarFile(string nameOrPath)
        {
            if (string.IsNullOrEmpty(nameOrPath)) return "";
            try
            {
                if (Path.IsPathRooted(nameOrPath) && File.Exists(nameOrPath)) return nameOrPath;
                string n = Path.GetFileName(nameOrPath);
                foreach (NamedString x in cfg.avatarPaths)
                    if (x != null && string.Equals(x.n, n, StringComparison.OrdinalIgnoreCase) && File.Exists(x.v)) return x.v;
                foreach (string dir in new[] { cfg.exportOut, StartDir(cfg.exportVsf) })
                {
                    if (string.IsNullOrEmpty(dir)) continue;
                    string c = Path.Combine(dir, n);
                    if (File.Exists(c)) { RememberAvatarPath(c); return c; }
                }
            }
            catch { }
            return "";
        }

        string DefaultOutDir()
        {
            string src = ExportKind == "vsfavatar" ? cfg.exportVsf : ExportKind == "warudo" ? cfg.exportWarudo : "";
            if (!string.IsNullOrEmpty(src))
            {
                try { return Path.GetDirectoryName(src); } catch { }
            }
            return Path.Combine(ShaderCatalog.Dir, "Exports");
        }

        string DefaultOutName()
        {
            string kind = ExportKind;
            string b = Path.GetFileNameWithoutExtension((kind == "prefab" ? cfg.exportPrefab : kind == "warudo" ? cfg.exportWarudo : cfg.exportVsf) ?? "");
            if (string.IsNullOrEmpty(b)) b = string.IsNullOrEmpty(avatarKey) ? "avatar" : avatarKey;
            // never the plain name: a .vsfavatar made by the Warudo Importer may sit next to the mod
            return b + "_edited.vsfavatar";
        }

        void StartExport()
        {
            if (BlockedByRecording("exporting")) return;
            if (runner.Busy) { SetStatus("A job is already running."); return; }
            if (boundAvatar == null) { runner.Log("Load the avatar in VNyan first."); RebuildTab(); return; }
            SaveRecipe();
            // these fields only commit on Enter, so take what is typed in them now
            if (outNameField != null) cfg.exportName = outNameField.text.Trim();
            if (prefabField != null && cfg.exportSourceKind == "prefab") cfg.exportPrefab = prefabField.text.Trim();
            SaveConfig();
            string kind = ExportKind;
            bool fromPrefab = kind == "prefab", fromWarudo = kind == "warudo";
            string project = fromPrefab ? cfg.exportProject : fromWarudo ? cfg.warudoWorkspace : WorkProject;
            string source = fromPrefab ? cfg.exportPrefab : fromWarudo ? cfg.exportWarudo : cfg.exportVsf;
            if (fromPrefab && (!UnityDriver.IsUnityProject(project) || string.IsNullOrEmpty(source)))
            { runner.Log("Pick the avatar's Unity project and its prefab first."); RebuildTab(); return; }
            if (!fromPrefab && (string.IsNullOrEmpty(source) || !File.Exists(source)))
            { runner.Log(fromWarudo ? "The .warudo file was not found; Browse to it." : "The avatar's .vsfavatar file was not found; Browse to it."); RebuildTab(); return; }

            string exe;
            if (fromWarudo)
            {
                WarudoInfo mod = WarudoInfo.Read(source);
                if (mod.error.Length > 0) { runner.Log("Could not read " + Path.GetFileName(source) + ": " + mod.error); RebuildTab(); return; }
                var n = new List<string>();
                exe = EditorForWarudo(mod.unityVersion, n);
                foreach (string s in n) runner.Log(s);
            }
            else exe = PickEditor(project);
            if (exe == null || !CheckNotOpen(project)) { RebuildTab(); return; }

            string outDir = string.IsNullOrEmpty(cfg.exportOut) ? DefaultOutDir() : cfg.exportOut;
            string name = string.IsNullOrEmpty(cfg.exportName) ? DefaultOutName() : cfg.exportName;
            if (!name.EndsWith(".vsfavatar", StringComparison.OrdinalIgnoreCase)) name += ".vsfavatar";
            string outPath = Path.Combine(outDir, name);
            if (!fromPrefab && string.Equals(Path.GetFullPath(outPath), Path.GetFullPath(source), StringComparison.OrdinalIgnoreCase))
            { runner.Log("The output would overwrite the source file VNyan has loaded; pick another name."); RebuildTab(); return; }

            string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
            string jobDir = Path.Combine(UnityDriver.JobsDir, "export_" + stamp);
            Directory.CreateDirectory(jobDir);
            // the saved edits and live weights belong to the avatar on screen; a mod that is not
            // the one loaded gets neither (another avatar's edits could land on same-named parts)
            bool onScreen = !fromWarudo || string.Equals(WarudoFileFor(sourcePath), source, StringComparison.OrdinalIgnoreCase);
            if (!onScreen)
                runner.Log("The avatar in VNyan is not this mod, so it is exported without saved edits or live weights. Load it with the Warudo Importer first to include them.");
            string live = "";
            if (cfg.applyLiveWeights && onScreen)
            {
                var n = new List<string>();
                try
                {
                    live = Path.Combine(jobDir, "live.vbx");
                    int count = LiveSnapshot.Write(live, boundAvatar, n);
                    runner.Log("Live weights snapshot: " + count + " mesh(es).");
                }
                catch (Exception e) { runner.Log("Live weights snapshot failed (" + e.Message + "); exporting without it."); live = ""; }
                foreach (string s in n) runner.Log(s);
            }

            var job = new MSJob
            {
                kind = "export",
                resultPath = Path.Combine(jobDir, "result.json"),
                sourceKind = kind,
                sourcePath = source,
                recipePath = onScreen && File.Exists(RecipePath) ? RecipePath : "",
                recipeDir = RecipeTexDir,
                liveVbxPath = live,
                outPath = outPath,
                relockPoiyomi = cfg.relockPoiyomi,
                applyLiveWeights = cfg.applyLiveWeights && live.Length > 0,
                includeUnusedAssets = cfg.includeUnusedAssets,
                convertPhysics = cfg.warudoPhysics,
            };
            string jobPath = Path.Combine(jobDir, "job.json");
            if (fromPrefab)
            {
                runner.Enqueue(new UnityStep
                {
                    title = "Installing the Material Studio editor scripts", project = project,
                    work = delegate (List<string> n) { return UnityDriver.InstallToolset(project, n); }
                });
            }
            else if (fromWarudo)
            {
                // the unpack step writes the job once it knows where the mod's bundle went
                runner.Enqueue(UnpackWarudoStep(source, job, jobDir, jobPath));
                if (!QueuePrepareWarudo(project, exe)) { runner.Cancel(); RebuildTab(); return; }
            }
            else if (!QueuePrepare(project, exe, true)) { RebuildTab(); return; }
            if (!fromWarudo) File.WriteAllText(jobPath, JsonIO.ToJson(job, true));
            SetJob("Exporting " + name, "Unity rebuilds the avatar with your edits baked in; you can keep editing", "saved to " + outPath);
            runner.Enqueue(new UnityStep
            {
                title = "Exporting " + name,
                exe = exe, project = project, graphics = true,
                extraArgs = "-executeMethod MaterialStudio.EditorTools.MSBatch.Run -msjob \"" + jobPath + "\"",
                logPath = Path.Combine(jobDir, "unity.log"),
                resultPath = job.resultPath,
                onDone = delegate (UnityStep s, MSResult r)
                {
                    if (!r.ok) return;
                    string produced = string.IsNullOrEmpty(r.output) ? outPath : r.output;
                    runner.Log("Wrote " + produced);
                    if (cfg.loadAfterExport) LoadIntoVNyan(produced);
                }
            });
            SetStatus("Exporting in the background...");
            RebuildTab();
        }

        /// <summary>Loads a .vsfavatar through VNyan's own loader (unmangled UiManager methods).</summary>
        void LoadIntoVNyan(string path)
        {
            try
            {
                Type t = Type.GetType("UiManager, Assembly-CSharp");
                if (t == null) { runner.Log("VNyan's loader was not found; load the file with Load Avatar."); return; }
                UnityEngine.Object ui = FindObjectOfType(t);
                MethodInfo m = t.GetMethod("LoadAvatarDelayed", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, new[] { typeof(string) }, null)
                            ?? t.GetMethod("LoadVSFAvatar", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, new[] { typeof(string) }, null);
                if (ui == null || m == null) { runner.Log("VNyan's loader was not found; load the file with Load Avatar."); return; }
                m.Invoke(ui, new object[] { path });
                runner.Log("Asked VNyan to load the new avatar.");
            }
            catch (Exception e) { runner.Log("Loading in VNyan failed: " + e.Message); }
        }
    }
}
