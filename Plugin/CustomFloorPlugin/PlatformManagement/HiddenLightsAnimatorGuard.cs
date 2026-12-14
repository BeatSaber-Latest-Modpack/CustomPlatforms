using SiraUtil.Affinity;

namespace CustomFloorPlugin.PlatformManagement;

/// <summary>
/// In multiplayer, the local player's lasers are hidden for platforms that hide the highway before they were ever active,
/// so their <see cref="LightsAnimator"/> never runs Awake and has no tween. The multiplayer intro then animates their
/// color and throws. Animating lights that are hidden has no visible effect anyway, so skip it.
/// </summary>
internal sealed class HiddenLightsAnimatorGuard : IAffinity
{
    [AffinityPrefix]
    [AffinityPatch(typeof(LightsAnimator), nameof(LightsAnimator.SetColor))]
    private bool SetColorPrefix(LightsAnimator __instance) => __instance._tween != null;

    [AffinityPrefix]
    [AffinityPatch(typeof(LightsAnimator), nameof(LightsAnimator.AnimateToColor))]
    private bool AnimateToColorPrefix(LightsAnimator __instance) => __instance._tween != null;
}
