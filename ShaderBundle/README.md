# Platform shader bundle

URP replacements for shaders used by platforms, which were built for the built-in render pipeline and either only draw
in one eye with single pass instanced stereo, use GrabPass (unsupported in URP, logs errors every frame), or don't draw
at all. `Plugin/CustomFloorPlugin/PlatformShaderReplacer.cs` swaps them in when a platform loads:

- `BeatSaber/...`: the Unity 6 rebuilds of the SDK shaders, copied from Beat Saber Custom Avatars
  (`Unity/CustomAvatar/Assets/Shaders/Avatar`, LGPL-3.0); the avatar and platform SDKs share these shader names and
  properties. `BeatSaber/Standard` samples `_CameraOpaqueTexture` instead of its old GrabPass.
- `Custom Platforms/Frosted Glass`: replaces `BeatSaber/FrostyNoBlurTexLight` (GrabPass glass, e.g. GlassPad2). Based on
  CustomWalls' Refraction shader (MIT).
- `Custom Platforms/Legacy Fallback`: for any other shader URP can't draw (built-in Standard, surface shaders, Poiyomi).
  From Custom Avatars.
- Shaders reading `_CameraOpaqueTexture` make the plugin turn on the URP Opaque Texture.

To rebuild (must use the game's Unity version, currently 6000.3.19f1), use the Custom Platforms > Build Shader Bundle menu, or:

    Unity.exe -batchmode -quit -projectPath ShaderBundle -executeMethod BuildPlatformShaders.Build

It writes `Plugin/CustomFloorPlugin/Assets/platformshaders`, which is embedded in the plugin.
