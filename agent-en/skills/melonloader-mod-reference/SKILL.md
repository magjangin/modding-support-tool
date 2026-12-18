---
name: melonloader-mod-reference
description: >-
  Reference workflow for creating mod DLLs to inject with MelonLoader into Unity games (Mono/Il2Cpp).
  Dumps game assemblies as a C# reference via Modding Support Tool (MCP server modding-support-tool or ModdingSupportTool.exe CLI),
  searches types and methods, and builds Harmony patches and mod projects (.csproj) using real signatures.
  Use when the user wants to make or fix a MelonLoader mod, hook/patch a Unity game method, find a class or method in Assembly-CSharp,
  or asks about Il2Cpp/Mono game internals for modding. Do not use for Unreal Engine games (UE4SS) or native binary reverse engineering.
---

[한국어](../../../agent/skills/melonloader-mod-reference/SKILL.md) · [English](../../../agent-en/skills/melonloader-mod-reference/SKILL.md) · [日本語](../../../agent-ja/skills/melonloader-mod-reference/SKILL.md) · [简体中文](../../../agent-zh-CN/skills/melonloader-mod-reference/SKILL.md)

> This is a translation of the Korean document.

# MelonLoader Mod Reference Workflow

Modding Support Tool generates a **C# reference to consult when making mod DLLs to inject with MelonLoader**.
It does not modify game code directly; instead, it lets an agent confirm—rather than guess—"which method of which class to patch, with which signature."

## Check Scope First

- Target: Unity games + MelonLoader. Both Mono (`*_Data/Managed/Assembly-CSharp.dll`) and Il2Cpp (`GameAssembly.dll`).
- If out of scope, stop using this skill and recommend the appropriate tool. Detailed table: [references/scope.md](references/scope.md)
  - Unreal Engine games → **UE4SS** (Lua/C++ mods, SDK header dumps)
  - Il2Cpp method bodies (actual logic), native binaries → Cpp2IL / Il2CppDumper + Ghidra/IDA
  - Runtime memory values → Cheat Engine; assets → AssetRipper / UABEA

## How to Use the Tool

If the MCP tools (`modding-support-tool` server) are visible, use them. Otherwise, use the CLI with identical capabilities.
The executable path is in [references/local-install.md](references/local-install.md) (generated on install). If that file is missing,
ask the user for the `ModdingSupportTool.exe` location or have them run `ModdingSupportTool.exe agent install`.

| Step | MCP Tool | CLI |
| :--- | :--- | :--- |
| Detect backend | `detect_unity_backend(path)` | `detect <path>` |
| Dump reference | `dump_game_reference(game_path)` | `dump <game_folder> --out <output>` |
| Overview | `describe_reference()` | `refs --ref <output>` |
| Search | `search_reference(query, kind)` | `search <name> --kind method --ref <output>` |
| Read declaration/body | `read_reference_type(type, member)` | `type <type> --member <member> --ref <output>` |
| Harmony patch | `generate_harmony_patch(type, method)` | `patch <type> <method> --ref <output>` |
| Lambda/closure/coroutine analysis (Mono/Il2Cpp) | `inspect_closures(type, method)` | `closures <type> <method> --dummy <game_folder>` |
| Dump ISIL bodies (Il2Cpp logic) | `dump_game_isil(game_path)` | `dump-isil <game_folder> [-o <output>]` |
| Read method ISIL & offsets | `inspect_isil_method(type, method)` | `isil <type> [method] [--isil <game_folder>]` |
| Global ISIL search (case-insensitive, non-regex) | `search_isil(query, type_filter)` | `search-isil <query> [--type <type>] [--limit N]` |
| Mod project | `generate_melon_mod_project(game_path, mod_name, output_dir)` | `template <game_folder> <mod_name> --out <folder>` |

CLI examples and output interpretation: [references/workflow.md](references/workflow.md)

## Procedure

1. **Detect** — Use `detect_unity_backend` to check the backend, whether MelonLoader is installed, and whether `Il2CppAssemblies` exists.
   - If MelonLoader is missing, or it is Il2Cpp without `MelonLoader/Il2CppAssemblies`: ask the user to install MelonLoader and launch the game once before dumping.
2. **Dump** — `dump_game_reference(game_path=<game_root>)`. The output folder becomes the default reference for subsequent calls.
   - Il2Cpp: signature skeletons only (no method bodies). Mono: full source + `_Outline` without method bodies.
3. **Initial Exploration (Prefer Clean Base Dump)** — Do not read or grep the entire dump folder; narrow down with `search_reference`.
   - By default, `search_reference` returns clean results excluding compiler-generated lambdas, closures, and state machines. **Start from normal method entry points rather than digging into lambdas first.**
   - Entry point candidates: singletons (`Instance`), `*Manager`/`*Controller`, `MonoBehaviour` `Awake/Start/Update`, UI handlers (`OnBtn*Click`), events (`On*`).
   - Full type signatures: `read_reference_type(type)`; specific method logic (Mono): `read_reference_type(type, member)`.
4. **Project** — Create `.csproj` and `Core.cs` with `generate_melon_mod_project(game_path, mod_name, output_dir)`.
   Reference paths, `TargetFramework`, and `MelonGame` values are read from the game folder. Details: [references/project-setup.md](references/project-setup.md)
5. **First Patch Attempt → Escalate to Lambdas/Closures Only If Needed** — First try a clean patch on a normal method via `generate_harmony_patch(type, method)`.
   Patterns and pitfalls: [references/harmony-patterns.md](references/harmony-patterns.md)
   - For Il2Cpp, always read [references/il2cpp-interop.md](references/il2cpp-interop.md) (casting, collections, delegates, component injection).
   - **Escalation rule (important)**: If a normal method patch cannot catch the desired spot (coroutine/async body, button/DOTween/UniTask/LINQ callback lambda, local function, ICF shared address, etc.) and `read_reference_type`/`generate_harmony_patch` prints a `[람다·클로저 에스컬레이션 힌트]` (lambda/closure escalation hint) indicating lambda/closure hooking is needed:
     1. First inform the user: **"A normal method patch alone does not capture the target spot, so hooking the lambda/closure/coroutine is the right approach. I will analyze it with `inspect_closures` and proceed with a lambda patch."**
     2. Call `inspect_closures(type, method)` to check Mono/Il2Cpp lambdas, behavior summaries (IL/ISIL), captured fields, ICF, and actual renamed Interop names (`Method_Internal_..._0`).
     3. Pass the confirmed lambda/closure/`MoveNext` name directly to `generate_harmony_patch(type, method)` to generate dedicated patch code (Mono `TargetMethod` + update-resilient dynamic fallback / Il2Cpp renamed name, ICF guard, `MoveNext` `__state` / `NativeHook` when unexposed in Il2Cpp).
6. **Build** — Run `dotnet build -c Release` in the mod project folder. On missing type errors, find the namespace with `search_reference` and fix `using`.
7. **Deploy/Verify** — Copying to the game's `Mods` folder (`-p:CopyToMods=true`) or launching the game must be done **only after user confirmation**.
   Check `<game>/MelonLoader/Latest.log` for the mod name and any exceptions.

## Rules

- Never invent class or method names not present in the reference; verify with `search_reference` first.
- Use namespaces (`Il2Cpp`, `Il2CppAssets.*`, etc.) and type names from the Il2Cpp dump verbatim.
- Do not modify game files (`*_Data`, `GameAssembly.dll`, etc.); deploy mods solely as DLLs in `Mods`.
- Do not copy-paste decompiled game code wholesale into mod source; replace only the needed parts with patches.
