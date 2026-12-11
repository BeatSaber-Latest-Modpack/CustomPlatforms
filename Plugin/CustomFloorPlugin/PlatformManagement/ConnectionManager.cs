using System;
using System.Runtime.CompilerServices;
using SiraUtil.Logging;
using SongCore;
using Zenject;

namespace CustomFloorPlugin.PlatformManagement;

/// <summary>
/// Registers the Custom Platforms capability with SongCore, and disables custom platforms on levels where
/// Theater requests it.
/// </summary>
internal class ConnectionManager : IInitializable, IDisposable
{
    private readonly SiraLog _siraLog;
    private readonly PlatformManager _platformManager;

    public ConnectionManager(SiraLog siraLog, PlatformManager platformManager)
    {
        _siraLog = siraLog;
        _platformManager = platformManager;
    }

    public void Initialize()
    {
        if (InstalledMods.Theater)
            InitializeTheaterConnection();
        if (InstalledMods.SongCore)
            InitializeSongCoreConnection();
    }

    public void Dispose()
    {
        if (InstalledMods.Theater)
            DisposeTheaterConnection();
        if (InstalledMods.SongCore)
            DisposeSongCoreConnection();
    }

    // IMPORTANT !!!
    // Make sure to check SongCore and Theater respectively are installed before calling the following methods.
    // They are kept out of line so the optional assemblies are only loaded when the mods are present.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void InitializeSongCoreConnection() => Collections.RegisterCapability("Custom Platforms");
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void DisposeSongCoreConnection() => Collections.DeregisterCapability("Custom Platforms");

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void InitializeTheaterConnection() => BeatSaberTheater.Util.Events.AllowCustomPlatform += OnTheaterEvent;
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void DisposeTheaterConnection() => BeatSaberTheater.Util.Events.AllowCustomPlatform -= OnTheaterEvent;

    private void OnTheaterEvent(bool allowPlatform)
    {
        if (!allowPlatform)
        {
            // Setting this will make the platform spawner use the default platform
            _siraLog.Debug("Setting platform to default for Theater.");
            _platformManager.APIRequestedPlatform = _platformManager.DefaultPlatform;
        }
        else if (_platformManager.APIRequestedPlatform == _platformManager.DefaultPlatform)
        {
            // Undo a previous Theater override if the same level is played again with Theater inactive
            _platformManager.APIRequestedPlatform = null;
        }
    }
}
