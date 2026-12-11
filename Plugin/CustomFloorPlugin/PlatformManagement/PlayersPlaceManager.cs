using System;
using System.Threading.Tasks;
using IPA.Utilities.Async;
using SiraUtil.Logging;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.ResourceManagement.ResourceProviders;
using UnityEngine.SceneManagement;
using Zenject;
using Object = UnityEngine.Object;

namespace CustomFloorPlugin.PlatformManagement;

/// <summary>
/// Handles the use of the placeholder PlayersPlace used when showing CustomPlatforms in the menu
/// </summary>
internal class PlayersPlaceManager
{
    private readonly SiraLog logger;
    private readonly DiContainer container;
    
    // PlayersPlace is created lazily and asynchronously
    private GameObject? playersPlace;
    private bool isActive;
    private bool isLoading;

    public PlayersPlaceManager(SiraLog logger, DiContainer container)
    {
        this.logger = logger;
        this.container = container;
    }

    public void SetActive(bool active)
    {
        isActive = active;
        if (isLoading) return;
        if (playersPlace == null)
        {
            UnityMainThreadTaskScheduler.Factory.StartNew(CreatePlayersPlace);
        }
        else
        {
            playersPlace.SetActive(active);
        }
    }

    private async Task CreatePlayersPlace()
    {
        if (isLoading || playersPlace != null) return;
        SceneInstance? sceneInstance = null;
        try
        {
            isLoading = true;
            sceneInstance = await Addressables.LoadSceneAsync("DefaultEnvironment", LoadSceneMode.Additive).Task;
            var sceneObjects = sceneInstance.Value.Scene.GetRootGameObjects();
            var env = sceneObjects[0];
            var template = env.transform.Find("PlayersPlace").gameObject;
            playersPlace = Object.Instantiate(template);
            playersPlace.name = "CustomPlatformsPlayersPlace";
            InjectGraphicSettingsActivators(playersPlace);
            var mirror = playersPlace.GetComponentInChildren<Mirror>();
            mirror._reflectionPlaneTransform = mirror.transform;
            isLoading = false;
            SetActive(isActive);
        }
        catch (Exception ex)
        {
            logger.Critical(ex);
        }
        finally
        {
            if (sceneInstance.HasValue)
            {
                Addressables.UnloadSceneAsync(sceneInstance.Value);
            }
        }
    }

    /// <summary>
    /// The copied PlayersPlace isn't created through Zenject, so its <see cref="GraphicSettingsConditionalActivator"/>s
    /// would throw on Start without their <see cref="SettingsManager"/>. Inject them, or remove them if we can't.
    /// </summary>
    private void InjectGraphicSettingsActivators(GameObject root)
    {
        // Obsolete in the game, but still present on PlayersPlace
#pragma warning disable CS0612
        var activators = root.GetComponentsInChildren<GraphicSettingsConditionalActivator>(true);
        if (activators.Length == 0) return;
        var canInject = container.TryResolve<SettingsManager>() != null;
        foreach (var activator in activators)
        {
            if (canInject)
                container.Inject(activator);
            else
                Object.DestroyImmediate(activator);
        }
#pragma warning restore CS0612
    }
}
