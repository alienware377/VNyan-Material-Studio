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
        /// <summary>Hook version, kept in the hidden _SoftDentVersion property. 2 = with the clap flesh wave.</summary>
        public const int Version = 2;
        const string Marker = "SOFTDENT_DEFS";

        public static bool Wants(Material m)
        {
            return m != null && m.GetTag(Tag, false, "") == "1";
        }

        /// <summary>Adds the hook to the locked shaders of the given materials that ask for it.</summary>
        public static void PatchLocked(IEnumerable<Material> mats, List<string> notes)
        {
            var done = new HashSet<Shader>();
            int added = 0, already = 0, failed = 0;
            foreach (Material m in mats)
            {
                if (!Wants(m) || m.shader == null || !m.shader.name.StartsWith("Hidden/", StringComparison.Ordinal)) continue;
                if (!done.Add(m.shader)) continue;
                string path = AssetDatabase.GetAssetPath(m.shader);
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) { failed++; notes.Add("WARNING: soft dent: the locked shader of " + m.name + " is not a file here, so it has no dent."); continue; }
                string text = File.ReadAllText(path);
                if (text.Contains(Marker)) { already++; continue; }
                int hooks, posOnly;
                string patched = Patch(text, out hooks, out posOnly);
                if (patched == null || hooks == 0)
                {
                    failed++;
                    notes.Add("WARNING: soft dent: no vertex function found in the locked shader of " + m.name + ", so it has no dent.");
                    continue;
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
                    notes.Add("WARNING: soft dent could not be added to " + m.name + " (" + err + "); it is locked without it.");
                    continue;
                }
                added++;
            }
            if (added + already + failed > 0)
                notes.Add("Soft dent: added to " + added + " locked shader(s)" + (already > 0 ? ", " + already + " had it already" : "") +
                          (failed > 0 ? ", " + failed + " could not take it" : "") + ".");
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

        // The vertex hook. Its globals (_SoftDentA/B/P/Q, _SoftDentSelf) are set by the SoftDent
        // plugin and must stay in step with it.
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

// How far the surface at wp moves along its normal wn (negative = in).
float SoftDentHeight(float3 wp, float3 wn)
{
    int sdCount = (int)_SoftDentP.w;
    float maxPress = _SoftDentQ.w > 0 ? _SoftDentQ.w : 0.03;
    float dent = 0;
    float ring = 0;
    [loop] for (int sdI = 0; sdI < SOFTDENT_MAX; sdI++)
    {
        if (sdI >= sdCount) break;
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
    return dent + ring;
}

void SoftDentApply(inout float4 sdVertex, inout float3 sdNormal, uint sdVid)
{
    if (_SoftDentP.z < 0.5 || _SoftDentAmount <= 0) return;
    float keep = _SoftDentAmount * (1 - SoftDentSelf(sdVid));
    float3 wp = mul(unity_ObjectToWorld, float4(sdVertex.xyz, 1)).xyz;
    float3 wn = normalize(mul(sdNormal, (float3x3)unity_WorldToObject));
    float h0 = (keep > 0 ? SoftDentHeight(wp, wn) * keep : 0) + SoftDentWave(sdVid, 0) * _SoftDentAmount;
    if (abs(h0) < 1e-6) return;
    float e = _SoftDentQ.y > 0 ? _SoftDentQ.y : 0.002;
    float3 t1 = normalize(cross(wn, abs(wn.y) < 0.99 ? float3(0, 1, 0) : float3(1, 0, 0)));
    float3 t2 = cross(wn, t1);
    float3 q1 = wp + e * t1;
    float3 q2 = wp + e * t2;
    float h1 = (keep > 0 ? SoftDentHeight(q1, wn) * keep : 0) + SoftDentWave(sdVid, e * t1) * _SoftDentAmount;
    float h2 = (keep > 0 ? SoftDentHeight(q2, wn) * keep : 0) + SoftDentWave(sdVid, e * t2) * _SoftDentAmount;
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
