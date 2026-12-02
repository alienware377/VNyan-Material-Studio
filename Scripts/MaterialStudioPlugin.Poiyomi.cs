using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.UI;

namespace MaterialStudio
{
    /// <summary>What one shader package or folder holds, as far as Poiyomi goes.</summary>
    public class PoiScan
    {
        public bool done;
        public bool hasPoiyomi;
        public bool hasThry;
        public bool hasPro;
        public string error = "";
        public List<string> versions = new List<string>();   // "8.1", "9.3", "10.0" (shader folders)

        public string Newest
        {
            get
            {
                string best = "";
                foreach (string v in versions) if (best.Length == 0 || PoiyomiHelp.Compare(v, best) > 0) best = v;
                return best;
            }
        }

        /// <summary>Poiyomi 9.3 and later do not compile in the VSF SDK's Unity 2019.4.</summary>
        public bool TooNewForVsf { get { return hasPoiyomi && Newest.Length > 0 && PoiyomiHelp.TooNewForVsf(Newest); } }

        public string Describe()
        {
            if (!done) return "checking...";
            if (error.Length > 0) return "could not read it (" + error + ")";
            if (!hasPoiyomi) return "";
            string v = versions.Count == 0 ? "Poiyomi" : versions.Count == 1 ? "Poiyomi " + versions[0]
                : "Poiyomi " + versions[0] + " to " + versions[versions.Count - 1];
            return v + (hasPro ? " (with Pro)" : "");
        }
    }

    /// <summary>Poiyomi version facts and the free downloads Material Studio can fetch.</summary>
    public static class PoiyomiHelp
    {
        // The newest free Poiyomi that still compiles in the VSF SDK's Unity 2019.4 (measured:
        // 9.3.64 uses C# 8 in ThryEditor, 10.x uses Unity 2020.2+ APIs and asks for 2021.3). It
        // carries the older versions (7.3 to 9.1) under ".poiyomi/Old Versions/...".
        public const string FreeVersion = "9.2.79";
        public const string FreeFile = "poi_Toon_7.3.50_UpTo_9.2.79.unitypackage";
        public const string FreeUrl = "https://github.com/poiyomi/PoiyomiToonShader/releases/download/v9.2.79/" + FreeFile;
        public const long FreeBytes = 73244907;

        public static bool TooNewForVsf(string version) { return Compare(version, "9.3") >= 0; }
        public const string ReleasesUrl = "https://github.com/poiyomi/PoiyomiToonShader/releases";
        public const string ProUrl = "https://pro.poiyomi.com/";

        static readonly Regex InName = new Regex(@"Poiyomi (?:Pro )?(\d+\.\d+)|Old Versions/(\d+\.\d+)/", RegexOptions.Compiled);
        static readonly Regex InLabel = new Regex(@"Poiyomi (?:Pro |Toon )?(\d+\.\d+)", RegexOptions.Compiled);
        static readonly Regex ShaderDir = new Regex(@"_PoiyomiShaders/Shaders/(\d+\.\d+)/", RegexOptions.Compiled);

        public static int Major(string v)
        {
            int dot = v.IndexOf('.');
            int m;
            return int.TryParse(dot > 0 ? v.Substring(0, dot) : v, out m) ? m : 0;
        }

        public static int Compare(string a, string b)
        {
            string[] x = a.Split(new[] { '.' }), y = b.Split(new[] { '.' });
            for (int i = 0; i < Math.Max(x.Length, y.Length); i++)
            {
                int p = 0, q = 0;
                if (i < x.Length) int.TryParse(x[i], out p);
                if (i < y.Length) int.TryParse(y[i], out q);
                if (p != q) return p.CompareTo(q);
            }
            return 0;
        }

        public static bool IsPro(string shaderName) { return shaderName.IndexOf("Poiyomi Pro", StringComparison.OrdinalIgnoreCase) >= 0; }

        /// <summary>
        /// The Poiyomi version a locked material was made with: from the name it remembers
        /// (".poiyomi/Poiyomi 8.1/Poiyomi Toon"), else from the version label the locked shader
        /// still carries. "" when neither says (Poiyomi 9 and later dropped the version from the name).
        /// </summary>
        public static string VersionOf(Material m, string originalShader)
        {
            Match n = InName.Match(originalShader ?? "");
            if (n.Success) return n.Groups[1].Success ? n.Groups[1].Value : n.Groups[2].Value;
            Shader s = m != null ? m.shader : null;
            if (s == null) return "";
            try
            {
                int i = s.FindPropertyIndex("shader_master_label");
                if (i < 0) return "";
                Match l = InLabel.Match(s.GetPropertyDescription(i) ?? "");
                return l.Success ? l.Groups[1].Value : "";
            }
            catch { return ""; }
        }

        /// <summary>Does a package with these shader folders have the shader a material needs?</summary>
        public static bool Covers(PoiScan s, string version, bool pro)
        {
            if (s == null || !s.done || !s.hasPoiyomi) return false;
            if (pro && !s.hasPro) return false;
            if (version.Length == 0) return s.versions.Exists(delegate (string v) { return Major(v) >= 9; });
            return s.versions.Contains(version);
        }

        // ------------------------------------------------------------------ reading packages

        public static PoiScan ScanFolder(string dir)
        {
            var r = new PoiScan();
            try
            {
                string poi = Directory.Exists(Path.Combine(dir, "Shaders")) && dir.TrimEnd('\\', '/').EndsWith("_PoiyomiShaders", StringComparison.OrdinalIgnoreCase)
                    ? dir : Path.Combine(dir, "_PoiyomiShaders");
                string shaders = Path.Combine(poi, "Shaders");
                if (Directory.Exists(shaders))
                {
                    r.hasPoiyomi = true;
                    foreach (string d in Directory.GetDirectories(shaders))
                    {
                        string n = Path.GetFileName(d);
                        if (Regex.IsMatch(n, @"^\d+\.\d+$")) r.versions.Add(n);
                    }
                    r.hasThry = Directory.Exists(Path.Combine(Path.Combine(poi, "Scripts"), "ThryEditor"));
                    r.hasPro = Directory.GetFiles(shaders, "*Pro*.shader", SearchOption.AllDirectories).Length > 0;
                }
            }
            catch (Exception e) { r.error = e.Message; }
            r.versions.Sort(Compare);
            r.done = true;
            return r;
        }

        /// <summary>Reads only the asset paths out of a .unitypackage (a gzipped tar).</summary>
        public static PoiScan ScanPackage(string file)
        {
            var r = new PoiScan();
            var vers = new HashSet<string>();
            try
            {
                using (FileStream fs = File.OpenRead(file))
                using (var gz = new GZipStream(fs, CompressionMode.Decompress))
                {
                    var head = new byte[512];
                    var skip = new byte[65536];
                    while (ReadFull(gz, head, 512) == 512)
                    {
                        if (head[0] == 0) break;
                        string name = Ascii(head, 0, 100);
                        string prefix = Ascii(head, 345, 155);
                        if (prefix.Length > 0) name = prefix + "/" + name;
                        long size = Octal(head, 124, 12);
                        long padded = (size + 511) / 512 * 512;
                        if (name.EndsWith("/pathname", StringComparison.Ordinal) && size < 4096)
                        {
                            var buf = new byte[padded];
                            if (ReadFull(gz, buf, (int)padded) != padded) break;
                            string path = Encoding.UTF8.GetString(buf, 0, (int)size).Split(new[] { '\n' })[0].Trim().Replace('\\', '/');
                            Match m = ShaderDir.Match(path);
                            if (m.Success) vers.Add(m.Groups[1].Value);
                            if (path.IndexOf("_PoiyomiShaders/", StringComparison.Ordinal) >= 0) r.hasPoiyomi = true;
                            if (path.EndsWith("ThryAssemblyDefinition.asmdef", StringComparison.Ordinal) || path.IndexOf("/ThryEditor/", StringComparison.Ordinal) >= 0) r.hasThry = true;
                            if (m.Success && path.EndsWith(".shader", StringComparison.Ordinal) && Path.GetFileName(path).IndexOf("Pro", StringComparison.Ordinal) >= 0) r.hasPro = true;
                        }
                        else
                        {
                            long left = padded;
                            while (left > 0)
                            {
                                int got = gz.Read(skip, 0, (int)Math.Min(skip.Length, left));
                                if (got <= 0) { left = -1; break; }
                                left -= got;
                            }
                            if (left < 0) break;
                        }
                    }
                }
            }
            catch (Exception e) { r.error = e.Message; }
            r.versions.AddRange(vers);
            r.versions.Sort(Compare);
            r.done = true;
            return r;
        }

        static int ReadFull(Stream s, byte[] b, int n)
        {
            int got = 0;
            while (got < n)
            {
                int k = s.Read(b, got, n - got);
                if (k <= 0) break;
                got += k;
            }
            return got;
        }

        static string Ascii(byte[] b, int at, int len)
        {
            int end = at;
            while (end < at + len && b[end] != 0) end++;
            return Encoding.UTF8.GetString(b, at, end - at);
        }

        static long Octal(byte[] b, int at, int len)
        {
            long v = 0;
            for (int i = at; i < at + len; i++)
            {
                byte c = b[i];
                if (c == 0 || c == (byte)' ') { if (v > 0) break; continue; }
                if (c < (byte)'0' || c > (byte)'7') break;
                v = v * 8 + (c - (byte)'0');
            }
            return v;
        }
    }

    public partial class MaterialStudioPlugin
    {
        /// <summary>One Poiyomi version this avatar's locked materials need.</summary>
        class PoiNeed
        {
            public string version = "";   // "" = 9 or later, version not readable
            public bool pro;
            public int count;
            public string Label { get { return (pro ? "Poiyomi Pro " : "Poiyomi ") + (version.Length > 0 ? version : "9 or newer"); } }
        }

        readonly Dictionary<string, PoiScan> poiScans = new Dictionary<string, PoiScan>(StringComparer.OrdinalIgnoreCase);
        volatile bool poiScanFinished;
        UnityWebRequest poiDownload;
        string poiDownloadNote = "";

        /// <summary>Scan result for a package or folder; starts a background read the first time.</summary>
        PoiScan ScanFor(string path, bool folder)
        {
            if (string.IsNullOrEmpty(path)) return null;
            string key = path + "|" + (folder ? "dir" : StampOf(path));
            PoiScan s;
            if (poiScans.TryGetValue(key, out s)) return s;
            s = new PoiScan();
            poiScans[key] = s;
            string p = path;
            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                PoiScan r = folder ? PoiyomiHelp.ScanFolder(p) : PoiyomiHelp.ScanPackage(p);
                lock (poiScans) { s.hasPoiyomi = r.hasPoiyomi; s.hasThry = r.hasThry; s.hasPro = r.hasPro; s.error = r.error; s.versions = r.versions; s.done = true; }
                poiScanFinished = true;
            });
            return s;
        }

        static string StampOf(string file)
        {
            try { var fi = new FileInfo(file); return fi.Exists ? fi.Length + ":" + fi.LastWriteTimeUtc.Ticks : "missing"; }
            catch { return "missing"; }
        }

        /// <summary>The seed project's own Poiyomi, when it is copied into the private project.</summary>
        PoiScan SeedPoiyomi()
        {
            if (!UnityDriver.IsUnityProject(cfg.seedProject)) return null;
            if (!cfg.useSeedDirectly && !cfg.seedFolders.Exists(delegate (string f) { return f.Equals("_PoiyomiShaders", StringComparison.OrdinalIgnoreCase); })) return null;
            string dir = Path.Combine(Path.Combine(cfg.seedProject, "Assets"), "_PoiyomiShaders");
            return Directory.Exists(dir) ? ScanFor(dir, true) : null;
        }

        List<PoiNeed> PoiyomiNeeds()
        {
            var map = new Dictionary<string, PoiNeed>();
            foreach (MatEntry e in reg.entries)
            {
                if (e.mat == null) continue;
                string orig = RecipeEngine.PoiyomiOriginalShader(e.mat);
                if (orig.Length == 0) continue;
                bool pro = PoiyomiHelp.IsPro(orig);
                string v = PoiyomiHelp.VersionOf(e.mat, orig);
                string key = (pro ? "pro" : "") + v;
                PoiNeed n;
                if (!map.TryGetValue(key, out n)) { n = new PoiNeed { version = v, pro = pro }; map[key] = n; }
                n.count++;
            }
            var list = new List<PoiNeed>(map.Values);
            list.Sort(delegate (PoiNeed a, PoiNeed b) { return PoiyomiHelp.Compare(a.version.Length > 0 ? a.version : "9.9", b.version.Length > 0 ? b.version : "9.9"); });
            return list;
        }

        /// <summary>When a background package read finishes, the Packages tab redraws with its result.</summary>
        void TickPoiyomi()
        {
            if (poiScanFinished)
            {
                poiScanFinished = false;
                AutoMarkTooNew();
                if (window != null && window.activeSelf && currentTab == 2) RebuildTab();
            }
            if (poiDownload != null && poiDownload.isDone == false && window != null && window.activeSelf)
                SetStatus("Downloading Poiyomi " + PoiyomiHelp.FreeVersion + "... " + (int)(poiDownload.downloadProgress * 100f) + "%", true);
        }

        /// <summary>Poiyomi 9.3+ packages go to the newer .warudo project only, or the 2019.4 project stops compiling.</summary>
        void AutoMarkTooNew()
        {
            bool changed = false;
            foreach (PackageEntry pe in cfg.packages)
            {
                if (pe.warudoOnly) continue;
                PoiScan s;
                lock (poiScans) poiScans.TryGetValue(pe.path + "|" + (pe.isFolder ? "dir" : StampOf(pe.path)), out s);
                if (s == null || !s.done || !s.TooNewForVsf) continue;
                pe.warudoOnly = true;
                changed = true;
                Note(Path.GetFileName(pe.path.TrimEnd('\\', '/')) + " is Poiyomi " + s.Newest + ", which does not work in the VSF SDK's Unity 2019.4, so it now goes into .warudo exports only. Poiyomi " + PoiyomiHelp.FreeVersion + " is the newest that works there.");
            }
            if (changed) SaveConfig();
        }

        /// <summary>The "Poiyomi" box at the top of the Packages tab.</summary>
        float BuildPoiyomiSection(RectTransform c, float y, float w)
        {
            List<PoiNeed> needs = PoiyomiNeeds();
            PoiScan seed = SeedPoiyomi();
            var scans = new List<KeyValuePair<PackageEntry, PoiScan>>();
            foreach (PackageEntry pe in cfg.packages)
                if (File.Exists(pe.path) || Directory.Exists(pe.path)) scans.Add(new KeyValuePair<PackageEntry, PoiScan>(pe, ScanFor(pe.path, pe.isFolder)));
            bool seedTooNew = seed != null && seed.done && seed.TooNewForVsf;
            if (needs.Count == 0 && !seedTooNew) return y;

            Section(c, "Poiyomi for this avatar", y, w); y += 24f;
            bool missingAny = false, proMissing = false, tooNewNeed = false;
            foreach (PoiNeed n in needs)
            {
                string where = null;
                if (seed != null && !seedTooNew && PoiyomiHelp.Covers(seed, n.version, n.pro)) where = "your VSF SDK project";
                foreach (KeyValuePair<PackageEntry, PoiScan> kv in scans)
                    if (where == null && !kv.Key.warudoOnly && PoiyomiHelp.Covers(kv.Value, n.version, n.pro)) where = Path.GetFileName(kv.Key.path.TrimEnd('\\', '/'));
                bool tooNew = n.version.Length > 0 && PoiyomiHelp.TooNewForVsf(n.version);
                string line = n.count + " locked material(s) use " + n.Label + ": ";
                if (where != null) line += "found in " + where + ".";
                else if (tooNew) { line += "the VSF SDK's Unity 2019.4 cannot run Poiyomi " + n.version + ". Poiyomi " + PoiyomiHelp.FreeVersion + " is the closest that works."; tooNewNeed = true; }
                else if (n.pro) { line += "not added yet. Pro is only on Poiyomi's Pro site, with your Patreon."; proMissing = true; }
                else { line += "not added yet."; missingAny = true; }
                Text t = Ui.Label("PoiNeed", c, line, 8, y, w - 16, 34, 11, TextAnchor.UpperLeft);
                t.color = where != null ? Ui.Good : Ui.Warn;
                y += 36f;
            }
            if (seedTooNew)
            {
                Text t = Ui.Label("PoiSeed", c, "Your VSF SDK project has Poiyomi " + seed.Newest + ". Poiyomi 9.3 and newer need a newer Unity, so in the VSF SDK's Unity 2019.4 they fail with errors like \"PoiContextMenus does not exist\". " +
                    "In your VSF SDK project, delete Assets/_PoiyomiShaders and import Poiyomi " + PoiyomiHelp.FreeVersion + " instead (the button below downloads it).", 8, y, w - 16, 64, 11, TextAnchor.UpperLeft);
                t.color = Ui.Warn;
                y += 66f;
                if (!cfg.useSeedDirectly)
                {
                    Button lo = Ui.Button("Button_PoiLeaveOut", c, "Leave it out of my private project", 8, y, 240, 24, LeaveOutSeedPoiyomi, 11);
                    tips.Chip((RectTransform)lo.transform, "PoiLeaveOut", "Stops copying your VSF SDK project's Poiyomi into Material Studio's own Unity project and removes the copy already there. Your VSF SDK project itself is not touched.", false);
                    y += 30f;
                }
            }
            bool haveFree = cfg.packages.Exists(delegate (PackageEntry p) { return Path.GetFileName(p.path).Equals(PoiyomiHelp.FreeFile, StringComparison.OrdinalIgnoreCase); });
            if ((missingAny || tooNewNeed || seedTooNew) && !haveFree)
            {
                bool busy = poiDownload != null;
                Button dl = Ui.Button("Button_GetPoiyomi", c, busy ? "Downloading..." : "Get free Poiyomi " + PoiyomiHelp.FreeVersion + " for me (73 MB)", 8, y, 300, 24, delegate { if (poiDownload == null) StartCoroutine(DownloadFreePoiyomi()); }, 11);
                tips.Chip((RectTransform)dl.transform, "GetPoi", "Downloads Poiyomi's free " + PoiyomiHelp.FreeVersion + " package from Poiyomi's own GitHub releases and adds it below. It holds every free version from 7.3 to 9.2 and is the newest that works in the VSF SDK's Unity 2019.4. Press Build afterwards.", false);
                Ui.Button("Button_PoiReleases", c, "Open Poiyomi downloads", 314, y, 170, 24, delegate { Application.OpenURL(PoiyomiHelp.ReleasesUrl); }, 11);
                y += 30f;
            }
            if (proMissing)
            {
                Ui.Button("Button_PoiPro", c, "Open Poiyomi Pro site", 8, y, 170, 24, delegate { Application.OpenURL(PoiyomiHelp.ProUrl); }, 11);
                y += 30f;
            }
            if (poiDownloadNote.Length > 0)
            {
                Text dn = Ui.Label("PoiDlNote", c, poiDownloadNote, 8, y, w - 16, 20, 10);
                dn.color = Ui.TextDim;
                y += 22f;
            }
            return y + 6f;
        }

        void LeaveOutSeedPoiyomi()
        {
            if (runner.Busy) { SetStatus("Wait for the running job to finish first."); return; }
            cfg.seedFolders.RemoveAll(delegate (string f) { return f.Equals("_PoiyomiShaders", StringComparison.OrdinalIgnoreCase); });
            cfg.workspaceSeeded = false;
            // the private project is ours: drop the copied Poiyomi so the next import starts clean
            try
            {
                string dir = Path.Combine(Path.Combine(cfg.workspace, "Assets"), "_PoiyomiShaders");
                if (UnityDriver.IsUnityProject(cfg.workspace) && Directory.Exists(dir))
                {
                    Directory.Delete(dir, true);
                    if (File.Exists(dir + ".meta")) File.Delete(dir + ".meta");
                }
                foreach (PackageEntry pe in cfg.packages) pe.importedStamp = "";   // re-import packages into the cleaned project
            }
            catch (Exception e) { Note("Could not remove the old Poiyomi copy: " + e.Message); }
            SaveConfig();
            SetStatus("Poiyomi from your VSF SDK project is left out now. Add Poiyomi " + PoiyomiHelp.FreeVersion + ", then Build.");
            RebuildTab();
        }

        IEnumerator DownloadFreePoiyomi()
        {
            string dir = Path.Combine(ShaderCatalog.Dir, "Downloads");
            string dst = Path.Combine(dir, PoiyomiHelp.FreeFile);
            if (File.Exists(dst) && new FileInfo(dst).Length == PoiyomiHelp.FreeBytes)
            {
                AddPackage(dst, false);
                yield break;
            }
            string part = dst + ".part";
            try { Directory.CreateDirectory(dir); if (File.Exists(part)) File.Delete(part); }
            catch (Exception e) { SetStatus("Could not make the download folder: " + e.Message); yield break; }

            poiDownloadNote = "From " + PoiyomiHelp.FreeUrl;
            poiDownload = new UnityWebRequest(PoiyomiHelp.FreeUrl, UnityWebRequest.kHttpVerbGET);
            poiDownload.downloadHandler = new DownloadHandlerFile(part) { removeFileOnAbort = true };
            poiDownload.SetRequestHeader("User-Agent", "VNyan-MaterialStudio");
            if (currentTab == 2) RebuildTab();
            yield return poiDownload.SendWebRequest();

            bool ok = poiDownload.result == UnityWebRequest.Result.Success;
            string err = ok ? "" : (poiDownload.responseCode > 0 ? "HTTP " + poiDownload.responseCode : poiDownload.error);
            poiDownload.Dispose();
            poiDownload = null;
            long size = 0;
            try { if (File.Exists(part)) size = new FileInfo(part).Length; } catch { }
            if (ok && size != PoiyomiHelp.FreeBytes) { ok = false; err = "the file came out " + size + " bytes, expected " + PoiyomiHelp.FreeBytes; }
            if (!ok)
            {
                try { if (File.Exists(part)) File.Delete(part); } catch { }
                poiDownloadNote = "";
                SetStatus("The Poiyomi download failed (" + err + "). \"Open Poiyomi downloads\" gets it in the browser; then Add .unitypackage.");
                if (currentTab == 2) RebuildTab();
                yield break;
            }
            try { if (File.Exists(dst)) File.Delete(dst); File.Move(part, dst); }
            catch (Exception e) { SetStatus("Could not save the download: " + e.Message); yield break; }
            poiDownloadNote = "";
            AddPackage(dst, false);
        }
    }
}
