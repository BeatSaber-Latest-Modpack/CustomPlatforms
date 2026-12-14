using System.Linq;
using UnityEngine;
using Object = UnityEngine.Object;

namespace CustomFloorPlugin.Helpers;

/// <summary>
/// Makes cameras included in platforms work with the game's URP renderer.
/// </summary>
internal static class PlatformCameraHelper
{
    /// <summary>
    /// Sets up every camera in <paramref name="root"/>. Safe to call repeatedly; already configured cameras are skipped.
    /// Done when a platform is shown instead of when it's loaded, since the game's cameras may not exist yet then.
    /// </summary>
    public static void SetupCameras(GameObject root)
    {
        var cameras = root.GetComponentsInChildren<Camera>(true);
        if (cameras.Length == 0) return;

        BloomPrePass? mainBloomPrePass = null;
        foreach (var camera in cameras)
        {
            EnsureDepthBuffer(camera.targetTexture);

            var bloomPrePass = camera.GetComponent<BloomPrePass>();
            if (bloomPrePass != null && IsUsable(bloomPrePass)) continue;

            mainBloomPrePass ??= FindBloomPrePass(root);
            if (mainBloomPrePass == null) return;

            if (bloomPrePass == null) bloomPrePass = camera.gameObject.AddComponent<BloomPrePass>();
            bloomPrePass.CopyComponent(mainBloomPrePass);
            bloomPrePass.LazyInit();
        }
    }

    /// <summary>
    /// URP's render graph requires a camera's output texture to have a depth buffer, and logs a warning every frame
    /// otherwise. Older platforms often render into textures without one.
    /// </summary>
    private static void EnsureDepthBuffer(RenderTexture? renderTexture)
    {
        if (renderTexture == null || renderTexture.depth != 0) return;
        renderTexture.Release();
        renderTexture.depth = 24;
        renderTexture.Create();
    }

    private static bool IsUsable(BloomPrePass? bloomPrePass) =>
        bloomPrePass != null && bloomPrePass.passRenderer != null && bloomPrePass.container != null;

    /// <summary>
    /// Finds a configured <see cref="BloomPrePass"/> from the game to copy, ignoring the platform's own cameras.
    /// </summary>
    private static BloomPrePass? FindBloomPrePass(GameObject platformRoot)
    {
        bool IsGameBloomPrePass(BloomPrePass? bloomPrePass) =>
            IsUsable(bloomPrePass) && !bloomPrePass!.transform.IsChildOf(platformRoot.transform);

        return Object.FindObjectsByType<Camera>(FindObjectsInactive.Include, FindObjectsSortMode.None)
                   .Select(c => c.GetComponent<BloomPrePass>())
                   .FirstOrDefault(IsGameBloomPrePass)
               ?? Resources.FindObjectsOfTypeAll<BloomPrePass>().FirstOrDefault(IsGameBloomPrePass);
    }
}
