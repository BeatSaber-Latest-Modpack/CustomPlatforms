using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AssetBundleLoadingTools.Utilities;
using CustomFloorPlugin.Configuration;
using CustomFloorPlugin.Helpers;
using IPA.Utilities;
using JetBrains.Annotations;
using SiraUtil.Logging;
using SiraUtil.Zenject;
using UnityEngine;
using Zenject;
using Random = System.Random;

namespace CustomFloorPlugin.PlatformManagement;

/// <summary>
/// Handles platform loading and saving
/// </summary>
[UsedImplicitly]
public sealed class PlatformManager : IAsyncInitializable, IDisposable
{
    private readonly SiraLog _siraLog;
    private readonly PluginConfig _config;
    private readonly AssetLoader _assetLoader;
    private readonly PlatformLoader _platformLoader;
    private readonly MaterialSwapper _materialSwapper;
    private readonly Random _random = new();
    
    private readonly Transform _anchor;
    private readonly string _directoryPath = Path.Combine(UnityGame.InstallPath, "CustomPlatforms");
    private readonly string _cacheFilePath;

    private CancellationTokenSource _spawnPlatformTokenSource = new(); 

    /// <summary>
    /// Getter for the CustomPlatforms directory path
    /// </summary>
    public string DirectoryPath => Directory.CreateDirectory(_directoryPath).FullName;

    /// <summary>
    /// An <see cref="ObservableCollection{T}"/> of all currently loaded <see cref="CustomPlatform"/>s<br/>
    /// When a platform is loaded, the <see cref="ObservableCollection{T}"/> will be notified
    /// </summary>
    public ObservableCollection<CustomPlatform> AllPlatforms { get; }

    public CustomPlatform DefaultPlatform { get; }
    public CustomPlatform RandomPlatform { get; }
    public CustomPlatform ActivePlatform { get; internal set; }

    public CustomPlatform SingleplayerPlatform { get; internal set; }
    public CustomPlatform MultiplayerPlatform { get; internal set; }
    public CustomPlatform A360Platform { get; internal set; }
    public CustomPlatform MenuPlatform { get; internal set; }
    public CustomPlatform? APIRequestedPlatform { get; internal set; }

    /// <summary>
    /// The cache file version, change this to prevent loading older ones if something changes
    /// </summary>
    private const byte CacheFileVersion = 3;

    internal const int BuildInPlatformsCount = 2;

    public PlatformManager(
        SiraLog siraLog,
        PluginConfig config,
        AssetLoader assetLoader,
        PlatformLoader platformLoader,
        MaterialSwapper materialSwapper,
        [Inject(Id = "CustomPlatforms")] Transform anchor)
    {
        _siraLog = siraLog;
        _config = config;
        _assetLoader = assetLoader;
        _platformLoader = platformLoader;
        _materialSwapper = materialSwapper;
        _anchor = anchor;
        _cacheFilePath = Path.Combine(DirectoryPath, "cache.dat");
        DefaultPlatform = CreateDefaultPlatform();
        RandomPlatform = CreateRandomPlatform();
        AllPlatforms = [DefaultPlatform, RandomPlatform];
        SingleplayerPlatform = MultiplayerPlatform = A360Platform = MenuPlatform = ActivePlatform = DefaultPlatform;
    }

    public async Task InitializeAsync(CancellationToken token) => await LoadPlatformsAsync(token);

    // Automatically save the descriptors on exit
    public void Dispose() => SavePlatformInfosToFile();
    
    public async Task<CustomPlatform> SpawnPlatform(CustomPlatform platform, DiContainer container)
    {
        if (!_config.Enabled)
        {
            ActivePlatform.Disable();
            ActivePlatform = DefaultPlatform;
            return DefaultPlatform;
        }
        
        if (platform == ActivePlatform)
        {
            ActivePlatform.Enable(container);
            return ActivePlatform;
        }

        if (container.HasBinding<MultiplayerLevelScenesTransitionSetupData>())
        {
            _assetLoader.MultiplayerLightEffects.PlatformDisabled();
        }
        ActivePlatform.Disable();
        
        _spawnPlatformTokenSource.Cancel();
        _spawnPlatformTokenSource.Dispose();
        _spawnPlatformTokenSource = new();
        // Captured so a newer spawn request (e.g. returning to the menu while this platform is still loading) is noticed;
        // checking the field after the await would read the newer request's token instead
        var cancellationToken = _spawnPlatformTokenSource.Token;
        
        if (platform == RandomPlatform)
        {
            // Pick a random platform
            platform = AllPlatforms.Count <= BuildInPlatformsCount ? DefaultPlatform 
                : AllPlatforms[_random.Next(BuildInPlatformsCount, AllPlatforms.Count)];
        }

        ActivePlatform = platform;
        
        if (platform.isDescriptor)
        {
            // Load the platform from its metadata
            platform = await ReplaceDescriptorAsync(platform);
        }

        if (cancellationToken.IsCancellationRequested)
        {
            // Superseded: leave the loaded platform disabled and report what's actually shown, so callers don't hide
            // the environment for a platform that isn't there
            return ActivePlatform;
        }

        _siraLog.Debug($"Switching to {platform.name}");
        ActivePlatform = platform;

        // Spawn the new platform
        platform.Enable(container);
        _materialSwapper.ReplaceMaterials(platform.gameObject);
        UnloadUnusedPlatforms();
        
        return platform;
    }

    /// <summary>
    /// Replaces a platform in the list and wherever it's selected. Doesn't destroy or spawn anything.
    /// </summary>
    internal void ReplacePlatform(CustomPlatform oldPlatform, CustomPlatform newPlatform)
    {
        AllPlatforms.Replace(oldPlatform, newPlatform);
        if (SingleplayerPlatform == oldPlatform) SingleplayerPlatform = newPlatform;
        if (MultiplayerPlatform == oldPlatform) MultiplayerPlatform = newPlatform;
        if (A360Platform == oldPlatform) A360Platform = newPlatform;
        if (MenuPlatform == oldPlatform) MenuPlatform = newPlatform;
        if (APIRequestedPlatform == oldPlatform) APIRequestedPlatform = newPlatform;
    }

    /// <summary>
    /// Adds a new platform to the list, or returns the one that's already there for the same file. Platforms downloaded for
    /// a song are also found by the <see cref="PlatformFileUpdater"/>
    /// </summary>
    internal CustomPlatform AddPlatform(CustomPlatform newPlatform)
    {
        var existing = AllPlatforms.FirstOrDefault(x => x.fullPath == newPlatform.fullPath);
        if (existing != null)
        {
            ReplacePlatform(newPlatform, existing);
            UnityEngine.Object.Destroy(newPlatform.gameObject);
            return existing;
        }

        AllPlatforms.AddSorted(BuildInPlatformsCount, AllPlatforms.Count - BuildInPlatformsCount, newPlatform);
        return newPlatform;
    }

    /// <summary>
    /// Removes a platform whose file was deleted. The default platform is selected instead wherever it was selected.
    /// </summary>
    internal void RemovePlatform(CustomPlatform platform)
    {
        AllPlatforms.Remove(platform);
        ReplacePlatform(platform, DefaultPlatform);
        UnityEngine.Object.Destroy(platform.gameObject);
    }

    /// <summary>
    /// Replaces loaded platforms that are neither shown nor selected by their descriptors, so they don't all stay in memory.
    /// </summary>
    internal void UnloadUnusedPlatforms()
    {
        for (int i = BuildInPlatformsCount; i < AllPlatforms.Count; i++)
        {
            var platform = AllPlatforms[i];
            if (platform.isDescriptor || platform == ActivePlatform || platform == SingleplayerPlatform || platform == MultiplayerPlatform
                || platform == A360Platform || platform == MenuPlatform || platform == APIRequestedPlatform)
                continue;

            AllPlatforms[i] = CreateDescriptor(platform.platName, platform.platAuthor, platform.platHash, platform.fullPath, platform.icon);
            UnityEngine.Object.Destroy(platform.gameObject);
            AssetCleanup.Schedule();
        }
    }

    private async Task<CustomPlatform> ReplaceDescriptorAsync(CustomPlatform descriptor)
    {
        string fullPath = descriptor.fullPath;
        var platform = await CreatePlatformAsync(fullPath);
        if (platform == null)
            return DefaultPlatform;

        // Looked up after loading, since the same platform can be requested again while it's loading
        var current = AllPlatforms.FirstOrDefault(x => x.fullPath == fullPath);
        if (current == null)
            return platform;

        if (!current.isDescriptor)
        {
            ReplacePlatform(platform, current);
            UnityEngine.Object.Destroy(platform.gameObject);
            return current;
        }

        // Same image, but the one in the file can be a lot larger than the one from the cache
        if (current.icon != null)
            platform.icon = current.icon;
        ReplacePlatform(current, platform);
        UnityEngine.Object.Destroy(current.gameObject);
        return platform;
    }

    /// <summary>
    /// Creates a fake <see cref="CustomPlatform"/> used to indicate that no platform should be used
    /// </summary>
    private CustomPlatform CreateDefaultPlatform()
    {
        CustomPlatform defaultPlatform = new GameObject("Default Platform").AddComponent<CustomPlatform>();
        defaultPlatform.transform.SetParent(_anchor);
        defaultPlatform.platName = defaultPlatform.platHash = "Default Environment";
        defaultPlatform.platAuthor = "Beat Saber";
        defaultPlatform.icon = _assetLoader.DefaultPlatformCover;
        defaultPlatform.isDescriptor = false;
        return defaultPlatform;
    }

    /// <summary>
    /// Creates a stub <see cref="CustomPlatform"/> that indicates that a random platform should be used
    /// </summary>
    private CustomPlatform CreateRandomPlatform()
    {
        CustomPlatform randomPlatform = new GameObject("Random Platform").AddComponent<CustomPlatform>();
        randomPlatform.transform.SetParent(_anchor);
        randomPlatform.platName = randomPlatform.platHash = "Random Platform";
        randomPlatform.platAuthor = "???";
        randomPlatform.icon = _assetLoader.RandomPlatformCover;
        randomPlatform.isDescriptor = false;
        return randomPlatform;
    }

    /// <summary>
    /// Restores the last platform selection
    /// </summary>
    private void LastSelectedPlatform(CustomPlatform platform)
    {
        if (platform.platHash == _config.SingleplayerPlatformHash)
            SingleplayerPlatform = platform;
        if (platform.platHash == _config.MultiplayerPlatformHash)
            MultiplayerPlatform = platform;
        if (platform.platHash == _config.A360PlatformHash)
            A360Platform = platform;
        if (platform.platHash == _config.MenuPlatformHash)
            MenuPlatform = platform;
    }

    /// <summary>
    /// Loads all platforms or their descriptors if a cache file exists
    /// </summary>
    private async Task LoadPlatformsAsync(CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();

        try
        {
            foreach (var platform in EnumeratePlatformDescriptorsFromFile())
                AllPlatforms.AddSorted(BuildInPlatformsCount, AllPlatforms.Count - BuildInPlatformsCount, platform);
        }
        catch (Exception e)
        {
            _siraLog.Debug($"Failed to read cache file:{Environment.NewLine}{e}");
            try
            {
                File.Delete(_cacheFilePath);
            }
            catch (Exception ex)
            {
                _siraLog.Warn($"Failed to delete corrupted cache file:{Environment.NewLine}{ex}");
            }
        }

        // Load all remaining platforms, or all if no cache file is found
        var loadedFromFiles = 0;
        foreach (string path in Directory.EnumerateFiles(DirectoryPath, "*.plat").Where(x => AllPlatforms.All(y => y.fullPath != x)))
        {
            if (cancellationToken.IsCancellationRequested)
                return;
            var platform = await CreatePlatformAsync(path);
            if (platform == null)
                continue;
            AllPlatforms.AddSorted(BuildInPlatformsCount, AllPlatforms.Count - BuildInPlatformsCount, platform);
            UnloadUnusedPlatforms();
            loadedFromFiles++;
        }

        // The cache file was only written when the game quits normally: after a crash or a closed console window,
        // every launch loaded every new platform again
        if (loadedFromFiles > 0)
        {
            try
            {
                SavePlatformInfosToFile();
            }
            catch (Exception e)
            {
                _siraLog.Warn($"Failed to save the cache file:{Environment.NewLine}{e}");
            }
        }

        stopwatch.Stop();
        _siraLog.Debug($"Loaded {AllPlatforms.Count - BuildInPlatformsCount} platforms in {stopwatch.ElapsedMilliseconds}ms");
    }

    /// <summary>
    /// Asynchronously creates a <see cref="CustomPlatform"/> by loading an <see cref="AssetBundle"/> from the given <paramref name="fullPath"/>
    /// </summary>
    public async Task<CustomPlatform?> CreatePlatformAsync(string fullPath)
    {
        var platform = await _platformLoader.LoadPlatformFromFileAsync(fullPath);
        if (platform == null)
            return null;
        var newPlatform = UnityEngine.Object.Instantiate(platform, _anchor);
        UnityEngine.Object.Destroy(platform.gameObject);
        newPlatform.name = platform.name;
        newPlatform.isDescriptor = false;
        LastSelectedPlatform(newPlatform);
        return newPlatform;
    }

    /// <summary>
    /// Reads all saved platform descriptors from the cache file
    /// </summary>
    private IEnumerable<CustomPlatform> EnumeratePlatformDescriptorsFromFile()
    {
        using FileStream stream = new(_cacheFilePath, FileMode.Open, FileAccess.Read);
        using BinaryReader reader = new(stream, Encoding.UTF8);
        if (reader.ReadByte() != CacheFileVersion) yield break;
        int count = reader.ReadInt32();
        for (int i = 0; i < count; i++)
        {
            var platform = CreateDescriptor(reader.ReadString(), reader.ReadString(), reader.ReadString(), reader.ReadString(), reader.ReadNullableSprite());
            if (!File.Exists(platform.fullPath))
            {
                _siraLog.Debug($"File {platform.fullPath} no longer exists; skipped");
                UnityEngine.Object.Destroy(platform.gameObject);
                continue;
            }

            LastSelectedPlatform(platform);
            yield return platform;
        }
    }

    /// <summary>
    /// Creates a <see cref="CustomPlatform"/> with only what the list shows. The platform itself is loaded once it's spawned.
    /// </summary>
    private CustomPlatform CreateDescriptor(string name, string author, string hash, string fullPath, Sprite? icon)
    {
        var platform = new GameObject($"{name} by {author}").AddComponent<CustomPlatform>();
        platform.transform.SetParent(_anchor);
        platform.platName = name;
        platform.platAuthor = author;
        platform.platHash = hash;
        platform.fullPath = fullPath;
        platform.icon = icon;
        return platform;
    }

    /// <summary>
    /// Saves descriptors of all loaded <see cref="CustomPlatform"/>s into a cache file
    /// </summary>
    private void SavePlatformInfosToFile()
    {
        using FileStream stream = new(_cacheFilePath, FileMode.OpenOrCreate, FileAccess.Write);
        using BinaryWriter writer = new(stream, Encoding.UTF8);

        writer.Write(CacheFileVersion);
        writer.Write(AllPlatforms.Count - BuildInPlatformsCount);
        for (int i = BuildInPlatformsCount; i < AllPlatforms.Count; i++)
        {
            writer.Write(AllPlatforms[i].platName);
            writer.Write(AllPlatforms[i].platAuthor);
            writer.Write(AllPlatforms[i].platHash);
            writer.Write(AllPlatforms[i].fullPath);
            writer.WriteNullableSprite(AllPlatforms[i].icon);
        }

        stream.SetLength(stream.Position);
        File.SetAttributes(_cacheFilePath, FileAttributes.Hidden);
    }
}