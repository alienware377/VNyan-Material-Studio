using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

namespace MaterialStudio.EditorTools
{
    /// <summary>
    /// "Soft dent": a small vertex hook added to a material's LOCKED Poiyomi shader, so the
    /// SoftDent plugin can press hands and fingers into the surface on the GPU. A material asks
    /// for it with the override tag SoftDent=1. The hook does nothing until the plugin switches
    /// it on (its globals start at zero), so an avatar with it looks exactly the same without
    /// the plugin. Dent and non-dent materials never share a locked shader (see LockGroupKey),
    /// and a shader that does not compile with the hook is put back as it was.
    /// </summary>
    public static class SoftDentHook
    {
        public const string Tag = "SoftDent";
        /// <summary>Hook version, kept in the hidden _SoftDentVersion property. 2 = with the clap flesh wave, 3 = with the per-hand sphere cull.</summary>
        public const int Version = 3;
        const string Marker = "SOFTDENT_DEFS";

        public static bool Wants(Material m)
        {
            return m != null && m.GetTag(Tag, false, "") == "1";
        }

        /// <summary>
        /// Adds the hook to the locked shaders of the given materials that ask for it. A shader that
        /// already carries the current hook is left alone; one with an older hook gets that hook's
        /// text replaced in place, so a shader never ends up with two.
        /// </summary>
        public static void PatchLocked(IEnumerable<Material> mats, List<string> notes)
        {
            var done = new HashSet<Shader>();
            int added = 0, upgraded = 0, already = 0, failed = 0;
            foreach (Material m in mats)
            {
                if (!Wants(m) || m.shader == null || !m.shader.name.StartsWith("Hidden/", StringComparison.Ordinal)) continue;
                if (!done.Add(m.shader)) continue;
                string path = AssetDatabase.GetAssetPath(m.shader);
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) { failed++; notes.Add("WARNING: soft dent: the locked shader of " + m.name + " is not a file here, so it has no dent."); continue; }
                string text = File.ReadAllText(path);
                bool older = text.Contains(Marker);
                string patched;
                if (older)
                {
                    // Poiyomi writes a fresh file on every lock, so this is a file that was reused
                    if (TextVersion(text) >= Version) { already++; continue; }
                    int blocks;
                    patched = Upgrade(text, out blocks);
                    if (patched == null)
                    {
                        failed++;
                        notes.Add("WARNING: soft dent: the locked shader of " + m.name + " has an older dent that could not be brought up to date, so it keeps that one.");
                        continue;
                    }
                }
                else
                {
                    int hooks, posOnly;
                    patched = Patch(text, out hooks, out posOnly);
                    if (patched == null || hooks == 0)
                    {
                        failed++;
                        notes.Add("WARNING: soft dent: no vertex function found in the locked shader of " + m.name + ", so it has no dent.");
                        continue;
                    }
                }
                File.WriteAllText(path, patched, new UTF8Encoding(false));
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
                Shader sh = AssetDatabase.LoadAssetAtPath<Shader>(path);
                string err = sh == null ? "it did not import" : FirstError(sh);
                if (err != null)
                {
                    // never leave the avatar with a broken shader: put the plain lock back
                    File.WriteAllText(path, text, new UTF8Encoding(false));
                    AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
                    failed++;
                    notes.Add(older
                        ? "WARNING: soft dent could not be brought up to date in " + m.name + " (" + err + "); it keeps the older dent."
                        : "WARNING: soft dent could not be added to " + m.name + " (" + err + "); it is locked without it.");
                    continue;
                }
                if (older) upgraded++; else added++;
            }
            if (added + upgraded + already + failed > 0)
                notes.Add("Soft dent: added to " + added + " locked shader(s)" + (upgraded > 0 ? ", " + upgraded + " brought up to date" : "") +
                          (already > 0 ? ", " + already + " had it already" : "") +
                          (failed > 0 ? ", " + failed + " could not take it" : "") + ".");
        }

        /// <summary>
        /// The hook version a material's shader carries: 0 = none, 1 = the first hook (it had no
        /// version property), else the number the shader declares. The shader's own default is read,
        /// not the material's saved value, which can be left over from an earlier shader.
        /// </summary>
        public static int VersionOf(Material m)
        {
            if (m == null || m.shader == null || !m.HasProperty("_SoftDentAmount")) return 0;
            Shader sh = m.shader;
            int n = sh.GetPropertyCount();
            for (int i = 0; i < n; i++)
                if (sh.GetPropertyName(i) == "_SoftDentVersion")
                    return Math.Max(1, (int)Math.Round(sh.GetPropertyDefaultFloatValue(i)));
            return 1;
        }

        /// <summary>
        /// Names locked materials whose shader still has an older dent. They keep working with the
        /// SoftDent plugin; locking them again from Material Studio gives them the current one.
        /// </summary>
        public static void NoteOlder(GameObject root, List<string> notes)
        {
            var names = new List<string>();
            foreach (Renderer r in root.GetComponentsInChildren<Renderer>(true))
                foreach (Material m in r.sharedMaterials)
                {
                    int v = VersionOf(m);
                    if (v > 0 && v < Version && !names.Contains(m.name)) names.Add(m.name);
                }
            if (names.Count > 0)
                notes.Add("Soft dent: " + string.Join(", ", names.ToArray()) + (names.Count == 1 ? " keeps" : " keep") +
                          " an older dent (it still works). Lock " + (names.Count == 1 ? "it" : "them") +
                          " again in Material Studio to get the faster one.");
        }

        /// <summary>Names materials that ask for the dent but are not locked (the hook only goes into locked shaders).</summary>
        public static void NoteUnlocked(GameObject root, List<string> notes)
        {
            var names = new List<string>();
            foreach (Renderer r in root.GetComponentsInChildren<Renderer>(true))
                foreach (Material m in r.sharedMaterials)
                    if (Wants(m) && m.shader != null && !m.shader.name.StartsWith("Hidden/", StringComparison.Ordinal) && !names.Contains(m.name))
                        names.Add(m.name);
            if (names.Count > 0)
                notes.Add("Soft dent is ticked on " + string.Join(", ", names.ToArray()) + ", but " + (names.Count == 1 ? "it is" : "they are") +
                          " not locked, so the dent is not in the file. Lock & optimise " + (names.Count == 1 ? "it" : "them") + " in VNyan first.");
        }

        static string FirstError(Shader sh)
        {
            // The importer leaves the CGPROGRAM blocks uncompiled, so a mistake in the hook only shows
            // once a pass is asked for. Ask for each one (default keywords) before reading the messages.
            if (SystemInfo.graphicsDeviceType != UnityEngine.Rendering.GraphicsDeviceType.Null)
            {
                Material probe = null;
                try
                {
                    probe = new Material(sh);
                    for (int i = 0; i < probe.passCount; i++) probe.SetPass(i);
                }
                catch (Exception) { }
                finally { if (probe != null) UnityEngine.Object.DestroyImmediate(probe); }
            }
            foreach (ShaderMessage msg in ShaderUtil.GetShaderMessages(sh))
                if (msg.severity == UnityEditor.Rendering.ShaderCompilerMessageSeverity.Error)
                    return msg.message + " (line " + msg.line + ")";
            if (ShaderUtil.ShaderHasError(sh)) return "compile error";
            return null;
        }

        /// <summary>
        /// Adds the hook to every "ret fn(appdata v)" that a #pragma vertex names, and a hidden
        /// per-material strength property (1 = full). Returns null when the text has no Shader
        /// block. The shader keeps its name.
        /// </summary>
        public static string Patch(string text, out int hooks, out int posOnly)
        {
            hooks = 0; posOnly = 0;
            // a text that has the hook already gets that one brought up to date, never a second one
            if (text.Contains(Marker)) return Upgrade(text, out hooks);
            Match head = new Regex("Shader\\s*\"[^\"]*\"").Match(text);
            if (!head.Success) return null;
            Match props = new Regex("\\bProperties\\s*\\{").Match(text, head.Index);
            if (props.Success)
                text = text.Substring(0, props.Index + props.Length) +
                       "\n\t\t[HideInInspector] _SoftDentAmount (\"Soft dent\", Float) = 1" +
                       "\n\t\t[HideInInspector] _SoftDentVersion (\"Soft dent version\", Float) = " + Version +
                       text.Substring(props.Index + props.Length);

            var vertNames = new HashSet<string>();
            foreach (Match pm in new Regex("#pragma\\s+vertex\\s+(\\w+)").Matches(text)) vertNames.Add(pm.Groups[1].Value);

            var sigRx = new Regex("(?m)^([ \\t]*)(\\w+)\\s+(\\w+)\\s*\\(\\s*(\\w+)\\s+(\\w+)\\s*\\)\\s*\\{");
            var sb = new StringBuilder();
            int last = 0;
            foreach (Match m in sigRx.Matches(text))
            {
                if (!vertNames.Contains(m.Groups[3].Value)) continue;
                string structName = m.Groups[4].Value, v = m.Groups[5].Value;
                // the input struct closest above this function
                int sIdx = text.LastIndexOf("struct " + structName, m.Index, StringComparison.Ordinal);
                if (sIdx < 0) continue;
                int sEnd = text.IndexOf("};", sIdx, StringComparison.Ordinal);
                if (sEnd < 0) continue;
                string body = text.Substring(sIdx, sEnd - sIdx);
                Match posF = Regex.Match(body, "(\\w+)\\s*:\\s*POSITION\\b");
                Match nrmF = Regex.Match(body, "(\\w+)\\s*:\\s*NORMAL\\b");
                Match vidF = Regex.Match(body, "(\\w+)\\s*:\\s*SV_VertexID\\b");
                if (!posF.Success) continue;
                // the vertex number picks the per-vertex "own hand skin" flag; use the struct's
                // own SV_VertexID field when it has one, else add a parameter to the function
                string vid = vidF.Success ? v + "." + vidF.Groups[1].Value : "sdVid";
                string call = nrmF.Success
                    ? "SoftDentApply(" + v + "." + posF.Groups[1].Value + ", " + v + "." + nrmF.Groups[1].Value + ", " + vid + ");"
                    : "SoftDentApplyPos(" + v + "." + posF.Groups[1].Value + ", " + vid + ");";
                if (nrmF.Success) hooks++; else posOnly++;

                int open = m.Index + m.Length;           // just after '{'
                int insertAt = open;
                string setup = "UNITY_SETUP_INSTANCE_ID(" + v + ");";
                int su = text.IndexOf(setup, open, StringComparison.Ordinal);
                int nextBrace = text.IndexOf('}', open);
                if (su >= 0 && su < nextBrace) insertAt = su + setup.Length;

                sb.Append(text, last, m.Index - last);
                sb.Append("\n").Append(Hlsl).Append("\n");
                if (vidF.Success) sb.Append(text, m.Index, insertAt - m.Index);
                else
                {
                    sb.Append(m.Groups[1].Value).Append(m.Groups[2].Value).Append(" ").Append(m.Groups[3].Value)
                      .Append("(").Append(structName).Append(" ").Append(v).Append(", uint sdVid : SV_VertexID)\n")
                      .Append(m.Groups[1].Value).Append("{");
                    sb.Append(text, m.Index + m.Length, insertAt - (m.Index + m.Length));
                }
                sb.Append("\n").Append(m.Groups[1].Value).Append("\t").Append(call).Append("\n");
                last = insertAt;
            }
            sb.Append(text, last, text.Length - last);
            return sb.ToString();
        }

        // One whole hook block as Patch writes it in front of a vertex function: from its first
        // comment line to the #endif of the SOFTDENT_DEFS guard.
        static readonly Regex BlockRx = new Regex(
            "(?m)^// Soft dent: capsules.*?^void SoftDentApplyPos\\([^)]*\\)\\s*\\{\\s*\\}[ \\t]*\\r?\\n#endif", RegexOptions.Singleline);
        static readonly Regex VersionPropRx = new Regex(
            "(_SoftDentVersion\\s*\\(\\s*\"Soft dent version\"\\s*,\\s*Float\\s*\\)\\s*=\\s*)(-?[0-9]+(?:\\.[0-9]+)?)");
        static readonly Regex AmountPropRx = new Regex(
            "\\[HideInInspector\\]\\s*_SoftDentAmount\\s*\\(\\s*\"[^\"]*\"\\s*,\\s*Float\\s*\\)\\s*=\\s*-?[0-9.]+");

        static int CountOf(string text, string what)
        {
            int n = 0, i = 0;
            while ((i = text.IndexOf(what, i, StringComparison.Ordinal)) >= 0) { n++; i += what.Length; }
            return n;
        }

        /// <summary>
        /// The hook version written in a shader text: 0 = no hook, 1 = a hook without a version
        /// property (the first one), else the default of its _SoftDentVersion property.
        /// </summary>
        public static int TextVersion(string text)
        {
            if (text == null || !text.Contains(Marker)) return 0;
            Match m = VersionPropRx.Match(text);
            if (!m.Success) return 1;
            double d;
            if (!double.TryParse(m.Groups[2].Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out d)) return 1;
            return Math.Max(1, (int)Math.Round(d));
        }

        /// <summary>
        /// Brings the hook in a shader text up to the current version: every hook block is replaced
        /// by the current one and the version property is set. The inserted calls and the sdVid
        /// parameter do not change between versions, so the rest of the text stays as it is. Returns
        /// null when the text has no hook or its blocks are not what Patch writes (the caller then
        /// leaves the file alone); a text that is current comes back unchanged.
        /// </summary>
        public static string Upgrade(string text, out int blocks)
        {
            blocks = 0;
            if (text == null || !text.Contains(Marker)) return null;
            bool bad = false;
            int n = 0;
            string body = Hlsl.TrimEnd('\r', '\n');
            string res = BlockRx.Replace(text, delegate (Match bm)
            {
                // a block holds the guard once: #ifndef and #define. More means the match ran into the next one.
                if (CountOf(bm.Value, Marker) != 2) { bad = true; return bm.Value; }
                n++;
                return body;
            });
            if (bad || n == 0 || n != CountOf(text, "#define " + Marker)) return null;
            if (VersionPropRx.IsMatch(res))
                res = VersionPropRx.Replace(res, delegate (Match pm) { return pm.Groups[1].Value + Version; });
            else
            {
                Match am = AmountPropRx.Match(res);
                if (!am.Success) return null;
                res = res.Substring(0, am.Index + am.Length) +
                      "\n\t\t[HideInInspector] _SoftDentVersion (\"Soft dent version\", Float) = " + Version +
                      res.Substring(am.Index + am.Length);
            }
            if (TextVersion(res) != Version || CountOf(res, "#define " + Marker) != n) return null;
            blocks = n;
            return res;
        }

        // The vertex hook. Its globals (_SoftDentA/B/P/Q, _SoftDentCull/G/GE, _SoftDentSelf) are set by
        // the SoftDent plugin and must stay in step with it. The cull sphere radii the plugin sends
        // (SoftDentCull.cs) are derived from the dent and ring maths below: change one, change both.
        public const string Hlsl = @"// Soft dent: capsules (finger segments, palms) pressing into the surface in world space.
// Each point sinks along its own normal to the underside of any capsule that came in from
// outside, with a soft wall around the capsule's footprint and a raised ring of displaced
// flesh beyond it. Driven by globals from the SoftDent plugin; off until it sets them.
#ifndef SOFTDENT_DEFS
#define SOFTDENT_DEFS
#define SOFTDENT_MAX 40
float4 _SoftDentA[SOFTDENT_MAX]; // xyz capsule start (world), w radius (m)
float4 _SoftDentB[SOFTDENT_MAX]; // xyz capsule end (world), w press depth (m), drives the ring
float4 _SoftDentP;      // x soft edge (m), y bulge strength, z on (0/1), w capsule count
float4 _SoftDentQ;      // x ring reach (x radius), y normal sample step (m), z unused, w deepest press looked for (m)
float4 _SoftDentCull;   // x 1 = the group data below is valid (0 = no culling, one group), y group count (up to 4)
float4 _SoftDentG[4];   // per capsule group: xyz sphere centre (world), w squared radius (< 0 = empty group)
float4 _SoftDentGE;     // exclusive end capsule index of each group (a group starts where the one before it ends)
float _SoftDentAmount;  // per material: 0 = never dents, 1 = full
float _SoftDentSelfCount; // per renderer: vertices listed in _SoftDentSelf (0 = no list)
#if SHADER_TARGET >= 45
StructuredBuffer<float> _SoftDentSelf; // per vertex, 1 = skin of the hands and forearms, which never dents itself
#endif
// clap flesh wave, copied from the Soft Body Suite so the same wave is drawn here too
float4 _SoftDentW0;     // x wave count, y reach (widths of a half), z fade per width, w taper (1/widths)
float4 _SoftDentW1;     // x 1/width, y metres per width of a half, z strength, w unused
float4 _SoftDentW2;     // xyz the first half's outward axis (world)
float4 _SoftDentWF;     // fronts of up to 4 waves (widths of a half)
float4 _SoftDentWS;     // depths of those waves (m)
float _SoftDentWaveCount; // per renderer: vertices listed in _SoftDentWave (0 = no list)
float _SoftDentVersion;
#if SHADER_TARGET >= 45
StructuredBuffer<float2> _SoftDentWave; // per vertex: distance from the inner edge (widths, < 0 = none), weight (negative on the second half)
#endif

// The wave's lift along the normal at a point off the vertex by off (world): the suite's own
// formula, a dip with a smaller rise either side rolling out from the inner edge.
float SoftDentWave(uint vid, float3 off)
{
#if SHADER_TARGET >= 45
    if (_SoftDentW0.x < 0.5 || vid >= (uint)_SoftDentWaveCount) return 0;
    float2 vw = _SoftDentWave[vid];
    if (vw.x < 0 || vw.y == 0) return 0;
    float side = vw.y > 0 ? 1 : -1;
    float d = vw.x + side * dot(off, _SoftDentW2.xyz) / max(_SoftDentW1.y, 1e-4);
    if (d >= _SoftDentW0.y) return 0;
    float s = 0;
    [unroll] for (int k = 0; k < 4; k++)
    {
        if (k >= (int)_SoftDentW0.x) break;
        float u = (_SoftDentWF[k] - d) * _SoftDentW1.x;
        if (abs(u) > 3) continue;
        float u2 = u * u;
        s += (2 * u2 - 1) * exp(-u2) * _SoftDentWS[k];
    }
    float t = saturate((_SoftDentW0.y - d) * _SoftDentW0.w);
    return s * exp(-max(d, 0) * _SoftDentW0.z) * (t * t * (3 - 2 * t)) * abs(vw.y) * _SoftDentW1.z;
#else
    return 0;
#endif
}

float SoftDentSelf(uint vid)
{
#if SHADER_TARGET >= 45
    if (vid < (uint)_SoftDentSelfCount) return _SoftDentSelf[vid];
#endif
    return 0;
}

// A component of a float4 by a variable index.
float SoftDentPick(float4 v, int i)
{
    return i == 0 ? v.x : (i == 1 ? v.y : (i == 2 ? v.z : v.w));
}

// Which capsule groups can touch the point wp: bit g is set when wp is inside group g's sphere.
// Without cull data (an older plugin) there is one group holding every capsule.
uint SoftDentGroups(float3 wp)
{
    if (_SoftDentCull.x < 0.5) return 1u;
    uint gm = 0u;
    int ng = (int)_SoftDentCull.y;
    [unroll] for (int g = 0; g < 4; g++)
    {
        float3 dg = wp - _SoftDentG[g].xyz;
        if (g < ng && dot(dg, dg) < _SoftDentG[g].w) gm |= 1u << g;
    }
    return gm;
}

// Why a point outside a group's sphere cannot move. For capsule i (a, b, r = a.w, pd = b.w),
// with M = maxPress, e = the normal step, soft = P.x:
//   K = max(soft, 0.7 (r + M), 1e-4)           the widest soft edge sdK can reach below
//   L = max(K, r max(reach, 0.05))
//   D = (bulge > 0 && pd > 0) ? 2.5 L : K       the farthest the ring or the wall reaches sideways
//   R = sqrt((r + max(M, K))^2 + (r + D)^2)     the dent and the ring need |s| and dl inside this
// so a capsule moves nothing farther than R from its segment; the normal sample points sit e from
// wp, so a group's sphere holds its endpoints' box centre c, radius max(|a - c|, |b - c|) + R,
// plus e, plus a small margin for rounding. SoftDentCull.cs in the plugin builds that sphere
// from the same numbers: keep the two in step when the dent maths below changes.
// How far the surface at wp moves along its normal wn (negative = in). Only the groups set in
// gm are walked; the loop body is the same for every group.
float SoftDentHeight(float3 wp, float3 wn, uint gm)
{
    int sdCount = (int)_SoftDentP.w;
    float maxPress = _SoftDentQ.w > 0 ? _SoftDentQ.w : 0.03;
    float dent = 0;
    float ring = 0;
    [loop] for (int sdG = 0; sdG < 4; sdG++)
    {
        if (((gm >> sdG) & 1u) == 0u) continue;
        int sdFrom = 0;
        int sdTo = sdCount;
        if (_SoftDentCull.x >= 0.5)
        {
            sdFrom = sdG == 0 ? 0 : max((int)SoftDentPick(_SoftDentGE, sdG - 1), 0);
            sdTo = min((int)SoftDentPick(_SoftDentGE, sdG), sdCount);
        }
        [loop] for (int sdI = sdFrom; sdI < SOFTDENT_MAX; sdI++)
        {
            if (sdI >= sdTo) break;
            float4 a = _SoftDentA[sdI];
            float r = a.w;
            if (r <= 0) continue;
            float4 b = _SoftDentB[sdI];
            float3 u = b.xyz - a.xyz;
            float3 w0 = wp - a.xyz;
            float uB = dot(wn, u), uC = dot(u, u), uD = dot(wn, w0), uE = dot(u, w0);
            float den = uC - uB * uB;
            float t = den > 1e-10 ? saturate((uE - uB * uD) / den) : 0;
            float s = t * uB - uD;
            if (s < -(r + maxPress)) continue;
            float far = saturate((s + r + maxPress) / (0.3 * maxPress));
            float dl = length(a.xyz + u * t - (wp + wn * s));
            float x = dl - r;
            float sdK = max(max(_SoftDentP.x, 0.7 * max(-s, 0)), 0.0001);
            if (x < sdK)
            {
                float bottom = x < 0 ? s - sqrt(max(r * r - dl * dl, 0)) : s;
                float d = min(bottom, 0) * far;
                if (x > 0) d *= 1 - smoothstep(0, sdK, x);
                dent = min(dent, d);
            }
            float pd = b.w;
            if (_SoftDentP.y > 0 && pd > 0 && x > 0 && s < r + sdK)
            {
                float rt = x / max(sdK, r * max(_SoftDentQ.x, 0.05));
                if (rt < 2.5)
                {
                    float fade = 1.0 - smoothstep(1.5, 2.5, rt);
                    ring = max(ring, _SoftDentP.y * pd * fade * rt * rt * exp(2.0 * (1.0 - rt)));
                }
            }
        }
    }
    return dent + ring;
}

void SoftDentApply(inout float4 sdVertex, inout float3 sdNormal, uint sdVid)
{
    if (_SoftDentP.z < 0.5 || _SoftDentAmount <= 0) return;
    float3 wp = mul(unity_ObjectToWorld, float4(sdVertex.xyz, 1)).xyz;
    uint gm = SoftDentGroups(wp);
    // far from every hand and no wave on this vertex: nothing moves, so skip the rest
    if (gm == 0u && (_SoftDentW0.x < 0.5 || sdVid >= (uint)_SoftDentWaveCount)) return;
    float keep = _SoftDentAmount * (1 - SoftDentSelf(sdVid));
    float hw0 = SoftDentWave(sdVid, 0) * _SoftDentAmount;
    // the hands' own skin (keep = 0) with no wave on it does not move either
    if (keep <= 0 && abs(hw0) < 1e-6) return;
    float3 wn = normalize(mul(sdNormal, (float3x3)unity_WorldToObject));
    // [branch]: a ?: would run the capsule loop for every vertex and throw the result away
    float hd0 = 0;
    [branch] if (keep > 0 && gm != 0u) hd0 = SoftDentHeight(wp, wn, gm) * keep;
    float h0 = hd0 + hw0;
    if (abs(h0) < 1e-6) return;
    float e = _SoftDentQ.y > 0 ? _SoftDentQ.y : 0.002;
    float3 t1 = normalize(cross(wn, abs(wn.y) < 0.99 ? float3(0, 1, 0) : float3(1, 0, 0)));
    float3 t2 = cross(wn, t1);
    float3 q1 = wp + e * t1;
    float3 q2 = wp + e * t2;
    float hd1 = 0, hd2 = 0;
    [branch] if (keep > 0 && gm != 0u) hd1 = SoftDentHeight(q1, wn, gm) * keep;
    [branch] if (keep > 0 && gm != 0u) hd2 = SoftDentHeight(q2, wn, gm) * keep;
    float h1 = hd1 + SoftDentWave(sdVid, e * t1) * _SoftDentAmount;
    float h2 = hd2 + SoftDentWave(sdVid, e * t2) * _SoftDentAmount;
    float3 p0 = wp + wn * h0;
    float3 nn = normalize(cross(q1 + wn * h1 - p0, q2 + wn * h2 - p0));
    if (dot(nn, wn) < 0) nn = -nn;
    sdVertex.xyz = mul(unity_WorldToObject, float4(p0, 1)).xyz;
    sdNormal = normalize(mul(nn, (float3x3)unity_ObjectToWorld));
}

// passes without a normal keep their shape
void SoftDentApplyPos(inout float4 sdVertex, uint sdVid) { }
#endif
";
    }
}
