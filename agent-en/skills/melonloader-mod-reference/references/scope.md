[한국어](../../../../agent/skills/melonloader-mod-reference/references/scope.md) · [English](../../../../agent-en/skills/melonloader-mod-reference/references/scope.md) · [日本語](../../../../agent-ja/skills/melonloader-mod-reference/references/scope.md) · [简体中文](../../../../agent-zh-CN/skills/melonloader-mod-reference/references/scope.md)

> This is a translation of the Korean document.

# Scope of This Tool

Modding Support Tool **builds a C# reference for agents to consult when creating mod DLLs to inject with MelonLoader into Unity games**.
It dumps game assembly type, field, property, and method signatures (plus method bodies for Mono) into C# files, and supports searching, inspecting, generating Harmony patches, and creating mod projects from that reference.

## What It Can Do

| Target | Result |
| :--- | :--- |
| Unity Mono games (`*_Data/Managed/Assembly-CSharp.dll`) | Full ilspycmd decompile (including bodies) + AI outline without bodies |
| Unity Il2Cpp games (`GameAssembly.dll` + `global-metadata.dat`) | Signature skeletons of `MelonLoader/Il2CppAssemblies` created by MelonLoader |
| Using the reference | Name search, reading type/member declarations, HarmonyX patch code, MelonLoader `.csproj` + `Core.cs` |

## What It Cannot Do → Other Tools

| Goal | Tool to Use |
| :--- | :--- |
| Unreal Engine (UE4/UE5) game modding, SDK/header dumps | **UE4SS** (Lua/C++ mods, Live View, CXX header dumps) |
| Reading actual logic (bodies) of Il2Cpp methods | Cpp2IL, Il2CppDumper + Ghidra / IDA (analyzing native `GameAssembly.dll`) |
| Native C/C++ games, engine binary analysis | Ghidra, IDA, x64dbg |
| Searching runtime memory values | Cheat Engine |
| Extracting/editing assets like textures, meshes, scenes | AssetRipper, UABEA (Unity) |
| Render pass & shader analysis | RenderDoc |
| BepInEx plugins | Reference (dump/search) still works as-is, but templates and patch guidance target MelonLoader. |
| Other engines (Godot, GameMaker, RPG Maker, etc.) | Engine-specific tools |

## Detection Signals

- Unity: `<Game>_Data` folder, `UnityPlayer.dll`
  - Mono: `<Game>_Data/Managed/Assembly-CSharp.dll`, `MonoBleedingEdge`
  - Il2Cpp: `GameAssembly.dll`, `<Game>_Data/il2cpp_data/Metadata/global-metadata.dat`
- Unreal: `Engine` folder, `<Project>/Content/Paks/*.pak`, `<Project>/Binaries/Win64/*-Win64-Shipping.exe`
- If `detect_unity_backend` reports non-Unity, stop using this skill and guide the user to the appropriate tool above.
