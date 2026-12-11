using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Builds every shader in Assets/Shaders into the bundle embedded in the plugin (Plugin/CustomFloorPlugin/Assets/platformshaders).
/// Batch mode: Unity.exe -batchmode -quit -projectPath ShaderBundle -executeMethod BuildPlatformShaders.Build
/// Based on CustomWalls' BuildWallShaders.
/// </summary>
public static class BuildPlatformShaders
{
    private const string ShaderDir = "Assets/Shaders";
    private const string BundleName = "platformshaders";
    private const string OutputDir = "../Plugin/CustomFloorPlugin/Assets";

    [MenuItem("Custom Platforms/Build Shader Bundle")]
    public static void Build()
    {
        XRSetup.EnsureSinglePassInstanced();

        var shaderPaths = AssetDatabase.FindAssets("t:Shader", new[] { ShaderDir })
            .Select(AssetDatabase.GUIDToAssetPath)
            .OrderBy(p => p)
            .ToArray();

        foreach (var path in shaderPaths)
        {
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
            var shader = AssetDatabase.LoadAssetAtPath<Shader>(path);
            if (shader == null || ShaderUtil.ShaderHasError(shader))
            {
                foreach (var message in ShaderUtil.GetShaderMessages(shader))
                    Debug.LogError($"{path}:{message.line} {message.message}");
                Debug.LogError($"{path} has compile errors, not building bundle");
                if (Application.isBatchMode) EditorApplication.Exit(1);
                return;
            }
            Debug.Log($"Including {shader.name} ({path})");
        }

        var tempDir = Path.Combine("Temp", "BundleOut");
        Directory.CreateDirectory(tempDir);

        var build = new AssetBundleBuild
        {
            assetBundleName = BundleName,
            assetNames = shaderPaths
        };

        var manifest = BuildPipeline.BuildAssetBundles(tempDir, new[] { build },
            BuildAssetBundleOptions.ChunkBasedCompression | BuildAssetBundleOptions.ForceRebuildAssetBundle,
            BuildTarget.StandaloneWindows64);

        if (manifest == null)
        {
            Debug.LogError("Asset bundle build failed");
            if (Application.isBatchMode) EditorApplication.Exit(1);
            return;
        }

        Directory.CreateDirectory(OutputDir);
        File.Copy(Path.Combine(tempDir, BundleName), Path.Combine(OutputDir, BundleName), true);
        Debug.Log("Built " + Path.GetFullPath(Path.Combine(OutputDir, BundleName)));
    }
}
