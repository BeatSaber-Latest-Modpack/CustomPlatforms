using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;

using AssetBundleLoadingTools.Models.Shaders;
using AssetBundleLoadingTools.Utilities;
using JetBrains.Annotations;

using SiraUtil.Logging;
using TMPro;

using UnityEngine;
using Object = UnityEngine.Object;


namespace CustomFloorPlugin;

/// <summary>
/// Loads AssetBundles containing <see cref="CustomPlatform"/>s
/// </summary>
[UsedImplicitly]
public class PlatformLoader
{
    private readonly SiraLog _siraLog;
    private readonly Dictionary<string, Task<CustomPlatform?>> _pathTaskPairs = [];

    public PlatformLoader(SiraLog siraLog)
    {
        _siraLog = siraLog;
    }

    /// <summary>
    /// Loads the platform's AssetBundle located at <param name="fullPath"></param><br/>
    /// If the loading process for this path is already started, the corresponding Task is awaited and the result returned
    /// </summary>
    /// <param name="fullPath">The path to the platform's AssetBundle</param>
    /// <returns>The loaded <see cref="CustomPlatform"/>, or null if an error occurs</returns>
    internal async Task<CustomPlatform?> LoadPlatformFromFileAsync(string fullPath)
    {
        if (_pathTaskPairs.TryGetValue(fullPath, out Task<CustomPlatform?> task)) return await task;
        task = LoadPlatformFromFileAsyncCore(fullPath);
        _pathTaskPairs.Add(fullPath, task);
        try
        {
            return await task;
        }
        finally
        {
            _pathTaskPairs.Remove(fullPath);
        }
    }

    /// <summary>
    /// Asynchronously loads a <see cref="CustomPlatform"/> from a specified file path
    /// </summary>
    private async Task<CustomPlatform?> LoadPlatformFromFileAsyncCore(string fullPath)
    {
        // Also unloads the textures, meshes, etc. of platforms that aren't used anymore some time after this one is loaded
        using var load = await AssetCleanup.BeginLoadAsync();

        var bundleBytes = await File.ReadAllBytesAsync(fullPath);
        var assetBundle = await AssetBundleExtensions.LoadFromMemoryAsync(bundleBytes);
        if (assetBundle == null)
        {
            _siraLog.Error($"File could not be loaded:{Environment.NewLine}{fullPath}");
            return null;
        }

        // Materials only referenced by animation clips aren't on any renderer and aren't returned by LoadAllAssets (only the
        // prefab is an explicit asset), but they're loaded as dependencies of the prefab: find them by what's new afterwards
        var materialsBefore = new HashSet<int>(Resources.FindObjectsOfTypeAll<Material>().Select(static x => x.GetInstanceID()));
        var platformPrefab = await AssetBundleExtensions.LoadAssetAsync<GameObject>(assetBundle, "_CustomPlatform");
        if (platformPrefab == null)
        {
            assetBundle.Unload(true);
            _siraLog.Error($"Platform GameObject could not be loaded:{Environment.NewLine}{fullPath}");
            return null;
        }

        // Materials that aren't on a renderer in the prefab (e.g. swapped in by animations) still need their shaders fixed.
        // Another platform loading at the same time could add its materials here too, which is harmless.
        var bundleMaterials = Resources.FindObjectsOfTypeAll<Material>().Where(x => !materialsBefore.Contains(x.GetInstanceID())).ToArray();
        assetBundle.Unload(false);

        // Nothing in a scene references it yet, so it would be unloaded if the scene changed now
        platformPrefab.hideFlags |= HideFlags.DontUnloadUnusedAsset;

        // Platforms are built with old Unity versions, so their shaders often don't work on Beat Saber's Unity 6/URP renderer
        var repairOptions = new ShaderRepairOptions { Name = Path.GetFileName(fullPath), DisableUnmaskedGlow = true, GammaLighting = true };
        var rendererMaterials = ShaderRepair.GetMaterialsFromGameObjectRenderers(platformPrefab);
        await ShaderRepair.FixShadersOnGameObjectAsync(platformPrefab, repairOptions);
        await ShaderRepair.FixShadersOnMaterialsAsync(bundleMaterials.Except(rendererMaterials), repairOptions);

        var customPlatform = platformPrefab.GetComponent<CustomPlatform>();
        if (customPlatform == null)
        {
            // Check for old platform
            var legacyPlatform = platformPrefab.GetComponent<global::CustomPlatform>();
            if (legacyPlatform == null)
            {
                // No CustomPlatform component, abort
                Object.Destroy(platformPrefab);
                _siraLog.Error($"AssetBundle does not contain a CustomPlatform:{Environment.NewLine}{fullPath}");
                return null;
            }

            // Replace legacy platform component with up to date one
            customPlatform = platformPrefab.AddComponent<CustomPlatform>();
            customPlatform.platName = legacyPlatform.platName;
            customPlatform.platAuthor = legacyPlatform.platAuthor;
            customPlatform.hideDefaultPlatform = true;
            // Remove old platform data
            Object.Destroy(legacyPlatform);
        }

        // Platforms are purely visual, so colliders only cost physics work and log warnings
        // (large mesh colliders, negatively scaled box colliders)
        foreach (var collider in platformPrefab.GetComponentsInChildren<Collider>(true))
            Object.DestroyImmediate(collider, true);

        FixLegacyAnimations(platformPrefab);
        FixBrokenFonts(platformPrefab);
        FixParticleShapeTextures(platformPrefab);

        customPlatform.platHash = await Task.Run(() => ComputeHash(bundleBytes));
        customPlatform.fullPath = fullPath;
        customPlatform.name = $"{customPlatform.platName} by {customPlatform.platAuthor}";

        platformPrefab.hideFlags &= ~HideFlags.DontUnloadUnusedAsset;
        return customPlatform;
    }

    /// <summary>
    /// The legacy <see cref="Animation"/> component only plays clips marked as legacy. Older Unity versions were lenient about
    /// this, so some platforms use non-legacy clips, which now don't play and log a warning on every instantiation.
    /// </summary>
    private static void FixLegacyAnimations(GameObject platformPrefab)
    {
        foreach (var animation in platformPrefab.GetComponentsInChildren<Animation>(true))
        {
            var clip = animation.clip;
            if (clip == null || clip.legacy) continue;
            clip.legacy = true;
            if (animation.GetClip(clip.name) == null)
                animation.AddClip(clip, clip.name);
        }
    }

    /// <summary>
    /// Font assets made with old TextMeshPro versions don't load in the current one (no material, atlas or character
    /// table), and TextMeshPro then throws every frame while rendering the text. Those texts get one of the game's fonts.
    /// </summary>
    private void FixBrokenFonts(GameObject platformPrefab)
    {
        foreach (var text in platformPrefab.GetComponentsInChildren<TMP_Text>(true))
        {
            var font = text.font;
            if (font != null && font.material != null && font.atlasTexture != null && font.characterTable is { Count: > 0 })
                continue;
            var replacement = GameFont;
            if (replacement == null)
            {
                _siraLog.Warn($"{platformPrefab.name}: text '{text.name}' uses a font that can't be loaded and no replacement was found, hiding it");
                text.enabled = false;
                continue;
            }
            text.font = replacement;
            text.fontSharedMaterial = replacement.material;
        }
    }

    private static TMP_FontAsset? GameFont => _gameFont != null ? _gameFont : _gameFont =
        Resources.FindObjectsOfTypeAll<TMP_FontAsset>().FirstOrDefault(static x => x.name == "Teko-Medium SDF")
        ?? TMP_Settings.defaultFontAsset;
    private static TMP_FontAsset? _gameFont;

    /// <summary>
    /// Particle systems that emit from a texture's shape need it to be readable on the CPU, which textures in old bundles
    /// often aren't. Unity logs an error and the system emits nothing, so emit from the plain shape instead.
    /// </summary>
    private static void FixParticleShapeTextures(GameObject platformPrefab)
    {
        foreach (var particleSystem in platformPrefab.GetComponentsInChildren<ParticleSystem>(true))
        {
            var shape = particleSystem.shape;
            if (shape.texture != null && !shape.texture.isReadable)
                shape.texture = null;
        }
    }

    /// <summary>
    /// Computes the MD5 hash value for the given <see cref="data"/> and returns it's hexadecimal string representation
    /// </summary>
    private static string ComputeHash(byte[] data)
    {
        using var md5 = MD5.Create();
        var hashBytes = md5.ComputeHash(data);
        return BitConverter.ToString(hashBytes).Replace("-", string.Empty).ToLowerInvariant();
    }
}