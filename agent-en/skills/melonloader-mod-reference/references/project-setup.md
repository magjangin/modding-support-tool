[한국어](../../../../agent/skills/melonloader-mod-reference/references/project-setup.md) · [English](../../../../agent-en/skills/melonloader-mod-reference/references/project-setup.md) · [日本語](../../../../agent-ja/skills/melonloader-mod-reference/references/project-setup.md) · [简体中文](../../../../agent-zh-CN/skills/melonloader-mod-reference/references/project-setup.md)

> This is a translation of the Korean document.

# MelonLoader Mod Project

`generate_melon_mod_project` (CLI `template`) inspects the game folder and creates `<Mod>.csproj` and `Core.cs` in the layout below.

## Core.cs

```csharp
using MelonLoader;

[assembly: MelonInfo(typeof(MyFirstMod.Core), "MyFirstMod", "1.0.0", "me")]
[assembly: MelonGame("PeroPeroGames", "MuseDash")]   // Lines 1 & 2 of <Game>_Data/app.info

namespace MyFirstMod
{
    public sealed class Core : MelonMod
    {
        public override void OnInitializeMelon() => LoggerInstance.Msg("MyFirstMod loaded");
    }
}
```

If `MelonGame`'s company or game name does not match reality, MelonLoader assumes the mod is for another game and will not load it.

## MelonMod Lifecycle (Commonly Used)

| Method | Timing |
| :--- | :--- |
| `OnInitializeMelon()` | Immediately after mod loads (create preferences, manual patches) |
| `OnLateInitializeMelon()` | After all mods initialize, around the game's first frame |
| `OnSceneWasLoaded(int buildIndex, string sceneName)` | Immediately after scene load (find & cache objects) |
| `OnSceneWasInitialized(int buildIndex, string sceneName)` | After scene's `Start` methods finish |
| `OnUpdate()` / `OnFixedUpdate()` / `OnLateUpdate()` | Unity frame loop |
| `OnGUI()` | IMGUI drawing |
| `OnDeinitializeMelon()` | Game exit / mod unload |

## Preferences & Logging

```csharp
private MelonPreferences_Category _category;
private MelonPreferences_Entry<bool> _enabled;

public override void OnInitializeMelon()
{
    _category = MelonPreferences.CreateCategory("MyFirstMod");
    _enabled = _category.CreateEntry("Enabled", true, "Enable mod");   // Saved in UserData/MelonPreferences.cfg
    LoggerInstance.Msg($"Enabled = {_enabled.Value}");
    LoggerInstance.Warning("Warning");
    LoggerInstance.Error("Error");
}
```

## `.csproj` Essentials

| Item | Il2Cpp | Mono |
| :--- | :--- | :--- |
| `TargetFramework` | `net6.0` | `net472` (when `MelonLoader/net472` exists) or `net35` |
| MelonLoader · Harmony | `MelonLoader/net6/MelonLoader.dll`, `0Harmony.dll` | `MelonLoader/net472\|net35/MelonLoader.dll`, `0Harmony.dll` |
| Il2CppInterop | `MelonLoader/net6/Il2CppInterop.Runtime.dll`, `Il2CppInterop.Common.dll` | — |
| Game · Unity assemblies | `MelonLoader/Il2CppAssemblies/Il2Cpp*.dll`, `UnityEngine*.dll`, `Unity.*.dll`, `Assembly-CSharp*.dll` | `<Game>_Data/Managed/UnityEngine*.dll`, `Unity.*.dll`, `Assembly-CSharp*.dll` |

- All references use `Private="false"`: never copy DLLs already in the game into mod output.
- Do not reference Mono's `mscorlib`, `System*`, or `netstandard` (provided by the target framework; avoids duplicate definition errors).
- Changing just the `GameDir` property lets you move the project to another PC path.
- If `CopyToMods` is `true`, builds copy the DLL to `$(GameDir)\Mods` (default `false`, `dotnet build -p:CopyToMods=true`).
- Match Mono's `TargetFramework` to `Runtime Type` in `MelonLoader/Latest.log`.

## Build Troubleshooting

| Error | Fix |
| :--- | :--- |
| `CS0246 The type or namespace name could not be found` | Find namespace with `search_reference "<Type>" --kind type` → add `using`. If missing from reference, it lives in another DLL → add that DLL to dump `targets` |
| `CS0012 The type ... is defined in an assembly that is not referenced` | Missing reference → add the DLL `Reference` to `.csproj` |
| `NETSDK1138 net6.0 is out of support` warning | Safe to ignore (MelonLoader Il2Cpp runtime targets net6) |
| `TypeLoadException` in game | Signature changed in a game update → re-dump and re-check patch targets |
