using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using AssetBundleLoadingTools.Utilities;
using JetBrains.Annotations;
using SiraUtil.Logging;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace CustomFloorPlugin;

/// <summary>
/// Platforms are built with old Unity versions for the built-in render pipeline, so on Beat Saber's Unity 6/URP renderer
/// their shaders often only draw in one eye (no single pass instanced variants), use GrabPass (unsupported, logs errors),
/// or have no pass URP draws at all (built-in Standard, surface shaders, Poiyomi; invisible).
/// Same approach as Custom Avatars and CustomWalls: materials using a known shader get the Unity 6 rebuild that ships
/// with the plugin (matched by name, properties carry over by name), GrabPass shaders get a version sampling the URP
/// Opaque Texture, and anything URP can't draw gets a simple fallback. The shaders are built from the ShaderBundle project.
/// </summary>
[UsedImplicitly]
public class PlatformShaderReplacer
{
    private const string BundleResource = "CustomFloorPlugin.Assets.platformshaders";
    private const string FallbackShaderName = "Custom Platforms/Legacy Fallback";
    private const string FrostedGlassShaderName = "Custom Platforms/Frosted Glass";

    // Shaders that used GrabPass and have no rebuild of their own, mapped to the replacement that samples the Opaque Texture
    private static readonly Dictionary<string, string> GrabPassReplacements = new()
    {
        ["BeatSaber/FrostyNoBlurTexLight"] = FrostedGlassShaderName,
        ["BeatSaber/GlassRefraction"] = FrostedGlassShaderName,
    };

    // GrabPass shaders that only refract what's behind them; drawn as clear glass instead of being tinted
    private static readonly HashSet<string> RefractionShaders = ["BeatSaber/GlassRefraction"];

    // Rebuilt shaders that sample the Opaque Texture in place of their old GrabPass
    private static readonly HashSet<string> ShadersUsingOpaqueTexture =
        ["BeatSaber/Standard", "BeatSaber/StandardAlpha(cookie)", FrostedGlassShaderName];

    private static readonly ShaderTagId LightModeTagId = new("LightMode");

    private static readonly HashSet<string> BuiltInLightModes = new(StringComparer.OrdinalIgnoreCase)
    {
        "Always", "ForwardBase", "ForwardAdd", "Deferred", "PrepassBase", "PrepassFinal", "Vertex", "VertexLM", "VertexLMRGBM"
    };

    private static readonly HashSet<string> UrpLightModes = new(StringComparer.OrdinalIgnoreCase)
    {
        "SRPDefaultUnlit", "UniversalForward", "UniversalForwardOnly"
    };

    private static readonly int MainTexId = Shader.PropertyToID("_MainTex");
    private static readonly int TexId = Shader.PropertyToID("_Tex");
    private static readonly int EmissionColorId = Shader.PropertyToID("_EmissionColor");
    private static readonly int SrcBlendId = Shader.PropertyToID("_SrcBlend");
    private static readonly int DstBlendId = Shader.PropertyToID("_DstBlend");
    private static readonly int ZWriteId = Shader.PropertyToID("_ZWrite");
    private static readonly int AlphaToMaskId = Shader.PropertyToID("_AlphaToMask");
    private static readonly int AlphaId = Shader.PropertyToID("_Alpha");
    private static readonly int BumpMapId = Shader.PropertyToID("_BumpMap");
    private static readonly int NormalTexId = Shader.PropertyToID("_NormalTex");
    private static readonly int GlowTexId = Shader.PropertyToID("_GlowTex");
    private const string GlowKeyword = "_GLOW";
    private static readonly int LightDirId = Shader.PropertyToID("_LightDir");
    private static readonly Vector4 DefaultLightDir = new(0f, -1f, -2f, 0f);

    // Static because the game's soft restart rebuilds the app container, and Unity refuses to load the same bundle twice
    private static AssetBundle? _bundle;
    private static Task<Dictionary<string, Shader>>? _shadersTask;

    private readonly SiraLog _siraLog;

    public PlatformShaderReplacer(SiraLog siraLog)
    {
        _siraLog = siraLog;
    }

    /// <summary>
    /// Replaces the shaders of every material in <paramref name="platformPrefab"/> that can't render correctly in the current game.
    /// </summary>
    internal async Task ReplaceShadersAsync(GameObject platformPrefab, IEnumerable<Material>? extraMaterials = null)
    {
        var shaders = await (_shadersTask ??= LoadShadersAsync());
        // Shaders could have been unloaded since (e.g. by a soft restart), reload them from the bundle that's still loaded
        if (shaders.Values.Any(static shader => shader == null))
            shaders = await (_shadersTask = LoadShadersAsync());
        if (shaders.Count == 0) return;

        var materials = new HashSet<Material>();
        foreach (var renderer in platformPrefab.GetComponentsInChildren<Renderer>(true))
        {
            foreach (var material in renderer.sharedMaterials)
            {
                if (material != null) materials.Add(material);
            }
            if (renderer is ParticleSystemRenderer { trailMaterial: not null } particleSystemRenderer)
                materials.Add(particleSystemRenderer.trailMaterial);
        }
        if (extraMaterials != null)
        {
            foreach (var material in extraMaterials)
            {
                if (material != null) materials.Add(material);
            }
        }

        var replaced = 0;
        var fallbacks = new List<string>();
        var needsOpaqueTexture = false;

        foreach (var material in materials)
        {
            var shader = material.shader;
            var shaderName = shader != null ? shader.name : string.Empty;

            var hasGrabPass = HasGrabPass(material);
            var normalMap = material.HasProperty(BumpMapId) ? material.GetTexture(BumpMapId) : null;
            if (GrabPassReplacements.TryGetValue(shaderName, out var replacementName) && shaders.TryGetValue(replacementName, out var replacement)
                || shaders.TryGetValue(shaderName, out replacement))
            {
                SetShader(material, replacement);
                if (RefractionShaders.Contains(shaderName))
                    MakeClearGlass(material, normalMap);
                if (DisableStrayGlow(material))
                    _siraLog.Debug($"{platformPrefab.name}: turned off full-surface glow on textured material '{material.name}'");
                needsOpaqueTexture |= ShadersUsingOpaqueTexture.Contains(replacement.name);
                replaced++;
            }
            else if (hasGrabPass && material.renderQueue > (int)RenderQueue.GeometryLast
                     && shaders.TryGetValue(FrostedGlassShaderName, out var glass))
            {
                // Unknown transparent GrabPass shaders are almost always refraction or distortion effects. The Opaque
                // Texture only exists once opaque geometry is drawn, so this only works for transparent materials.
                fallbacks.Add($"'{material.name}' ({shaderName}, as clear glass)");
                SetShader(material, glass);
                MakeClearGlass(material, normalMap);
                needsOpaqueTexture = true;
            }
            else if (shader == null || hasGrabPass || !CanRenderInUrp(shader))
            {
                if (!shaders.TryGetValue(FallbackShaderName, out var fallback)) continue;
                fallbacks.Add($"'{material.name}' ({(shader != null ? shaderName : "no shader")})");
                ApplyFallback(material, fallback);
            }
        }

        if (replaced > 0 || fallbacks.Count > 0)
            _siraLog.Debug($"{platformPrefab.name}: replaced the shader on {replaced} of {materials.Count} material(s) with Unity 6 rebuilds");
        if (fallbacks.Count > 0)
            _siraLog.Info($"{platformPrefab.name}: {fallbacks.Count} material(s) use a shader that can't be drawn in Beat Saber; using a simple fallback shader for: {string.Join(", ", fallbacks)}");
        if (needsOpaqueTexture)
            EnsureOpaqueTexture();
    }

    private async Task<Dictionary<string, Shader>> LoadShadersAsync()
    {
        var shaders = new Dictionary<string, Shader>();
        try
        {
            using var stream = typeof(PlatformShaderReplacer).Assembly.GetManifestResourceStream(BundleResource);
            if (stream == null)
            {
                _siraLog.Error("The platform shader bundle is missing from the plugin, platform shaders won't be repaired");
                return shaders;
            }
            if (_bundle == null)
            {
                using var memoryStream = new MemoryStream();
                await stream.CopyToAsync(memoryStream);
                _bundle = await AssetBundleExtensions.LoadFromMemoryAsync(memoryStream.ToArray());
            }
            if (_bundle == null)
            {
                _siraLog.Error("Failed to load the platform shader bundle, platform shaders won't be repaired");
                return shaders;
            }
            foreach (var shader in _bundle.LoadAllAssets<Shader>())
                shaders[shader.name] = shader;
            _siraLog.Debug($"Loaded {shaders.Count} platform shaders: {string.Join(", ", shaders.Keys.OrderBy(x => x))}");
        }
        catch (Exception ex)
        {
            _siraLog.Error($"Failed to load the platform shader bundle, platform shaders won't be repaired{Environment.NewLine}{ex}");
        }
        return shaders;
    }

    /// <summary>
    /// Whether URP draws any of the shader's passes. Built-in pipeline passes (ForwardBase etc.) are never drawn.
    /// </summary>
    private static bool CanRenderInUrp(Shader shader)
    {
        if (!shader.isSupported) return false;
        var hasUrpPass = false;
        for (var i = 0; i < shader.passCount; i++)
        {
            var lightMode = shader.FindPassTagValue(i, LightModeTagId).name;
            if (string.IsNullOrEmpty(lightMode) || UrpLightModes.Contains(lightMode))
                hasUrpPass = true;
            else if (BuiltInLightModes.Contains(lightMode))
                return false;
        }
        return hasUrpPass;
    }

    /// <summary>
    /// GrabPass is unsupported in URP and logs errors every frame. Unity has no API for it, but a GrabPass is counted as a
    /// pass and is the only kind of pass without a name (unnamed regular passes are reported as "&lt;Unnamed Pass N&gt;").
    /// </summary>
    private static bool HasGrabPass(Material material)
    {
        for (var i = 0; i < material.passCount; i++)
        {
            if (string.IsNullOrEmpty(material.GetPassName(i)))
                return true;
        }
        return false;
    }

    /// <summary>
    /// Frosted Glass tints what's behind it; refraction glass only distorts it.
    /// </summary>
    private static void MakeClearGlass(Material material, Texture? normalMap)
    {
        material.SetFloat(AlphaId, 0f);
        if (normalMap != null)
            material.SetTexture(NormalTexId, normalMap);
    }

    /// <summary>
    /// With glow on and no glow map, the SDK shaders glow over the whole surface at full strength (the map defaults to white).
    /// That's fine for solid glow colors, but on a textured material it's almost always a leftover toggle, and the current
    /// game's bloom turns it into a fully white, unlit object.
    /// </summary>
    private static bool DisableStrayGlow(Material material)
    {
        if (!material.IsKeywordEnabled(GlowKeyword) || !material.HasProperty(GlowTexId) || material.GetTexture(GlowTexId) != null)
            return false;
        var texture = material.HasProperty(MainTexId) ? material.GetTexture(MainTexId)
            : material.HasProperty(TexId) ? material.GetTexture(TexId) : null;
        if (texture == null)
            return false;
        material.DisableKeyword(GlowKeyword);
        return true;
    }

    private static void SetShader(Material material, Shader shader)
    {
        // Keywords the new shader doesn't declare are dropped, and the render queue would be reset to the shader's
        var keywords = material.shaderKeywords;
        var renderQueue = material.renderQueue;

        // Some SDK versions of e.g. BeatSaber/Unlit Glow named the texture _MainTex while the rebuilds use _Tex
        Texture? mainTexture = null;
        var mainTextureScale = Vector2.one;
        var mainTextureOffset = Vector2.zero;
        if (material.HasProperty(MainTexId))
        {
            mainTexture = material.GetTexture(MainTexId);
            mainTextureScale = material.GetTextureScale(MainTexId);
            mainTextureOffset = material.GetTextureOffset(MainTexId);
        }

        material.shader = shader;
        material.shaderKeywords = keywords;
        material.renderQueue = renderQueue;

        // The SDK shaders normalize the light direction; a zero vector (left over from other shaders) gives NaN shading
        if (material.HasProperty(LightDirId) && ((Vector3)material.GetVector(LightDirId)).sqrMagnitude < 1e-6f)
            material.SetVector(LightDirId, DefaultLightDir);

        if (mainTexture != null && !material.HasProperty(MainTexId) && material.HasProperty(TexId) && material.GetTexture(TexId) == null)
        {
            material.SetTexture(TexId, mainTexture);
            material.SetTextureScale(TexId, mainTextureScale);
            material.SetTextureOffset(TexId, mainTextureOffset);
        }
    }

    private static void ApplyFallback(Material material, Shader fallback)
    {
        // Unity's Standard shader only uses emission when the keyword is on
        var emission = material.IsKeywordEnabled("_EMISSION");
        // Poiyomi and similar shaders have their own transparency and cutout settings instead of Standard's blend properties
        var transparent = material.IsKeywordEnabled("_TRANSPARENCY_ON") || material.IsKeywordEnabled("_ALPHABLEND_ON") || material.renderQueue >= 3000;
        var cutout = material.IsKeywordEnabled("_ALPHATEST_ON") || material.HasProperty(AlphaToMaskId) && material.GetFloat(AlphaToMaskId) > 0.5f;
        var hasBlendProperties = material.HasProperty(SrcBlendId) && material.HasProperty(DstBlendId);

        SetShader(material, fallback);

        if (!emission && material.HasProperty(EmissionColorId))
            material.SetColor(EmissionColorId, Color.black);

        if (cutout)
            material.EnableKeyword("_ALPHATEST_ON");

        if (transparent && (!hasBlendProperties || material.GetFloat(DstBlendId) == (float)BlendMode.Zero))
        {
            material.SetFloat(SrcBlendId, (float)BlendMode.SrcAlpha);
            material.SetFloat(DstBlendId, (float)BlendMode.OneMinusSrcAlpha);
            material.SetFloat(ZWriteId, 0f);
        }
    }

    private void EnsureOpaqueTexture()
    {
        if (GraphicsSettings.currentRenderPipeline is not UniversalRenderPipelineAsset urp)
        {
            _siraLog.Warn("The render pipeline is not URP; glass materials won't show what's behind them");
            return;
        }
        if (urp.supportsCameraOpaqueTexture) return;
        urp.supportsCameraOpaqueTexture = true;
        _siraLog.Info("Enabled the URP Opaque Texture for glass materials");
    }
}
