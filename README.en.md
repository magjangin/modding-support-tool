[한국어](README.md) · [English](README.en.md) · [日本語](README.ja.md) · [简体中文](README.zh-CN.md)

> This is a translation of the Korean README. Linked documents are written in Korean.

# Modding Support Tool (Assembly C# Dumper)

<p align="center">
  <img src="ModdingSupportTool/Assets/app-icon.png" alt="Logo" width="128" height="128" />
</p>

<p align="center">
  <strong>A tool that builds a C# reference for AI agents (and humans) to consult when making mod DLLs to inject with MelonLoader</strong><br/>
  It automatically detects whether a Unity game's assemblies are Mono or Il2Cpp, dumps them as C# source or signature skeletons, and connects to Claude Code · Antigravity · Gemini CLI through an MCP server and agent skills.
</p>

<p align="center">
  <a href="https://dotnet.microsoft.com/"><img src="https://img.shields.io/badge/.NET-10.0-512BD4?logo=dotnet&logoColor=white" alt=".NET 10" /></a>
  <a href="https://avaloniaui.net/"><img src="https://img.shields.io/badge/UI-Avalonia%2012.2.1-8A2BE2?logo=avalonia&logoColor=white" alt="Avalonia UI 12.2.1" /></a>
  <img src="https://img.shields.io/badge/Version-v0.1.4-2EA44F" alt="Version v0.1.4" />
  <img src="https://img.shields.io/badge/Platform-Windows%20x64-0078D6?logo=windows&logoColor=white" alt="Windows" />
  <img src="https://img.shields.io/badge/AI-MCP%20%2B%20Agent%20Skills-D97757" alt="MCP + Agent Skills" />
</p>

---

## 🎯 Scope of this tool (please read first)

| ✅ What it does | ❌ What it does not do → tool to use instead |
| :--- | :--- |
| Generates a C# reference to consult when making **mod DLLs to inject with MelonLoader** | Modding / SDK dumps for Unreal Engine (UE4/UE5) games → **UE4SS** |
| Unity **Mono** games: full ilspycmd decompile + AI outline with method bodies removed | Analyzing Il2Cpp method bodies (native logic) → Cpp2IL, Il2CppDumper + Ghidra/IDA |
| Unity **Il2Cpp** games: signature skeletons of MelonLoader's `Il2CppAssemblies` | Reversing native C/C++ binaries → Ghidra, IDA, x64dbg |
| Reference search, declaration lookup, and generation of Harmony patches and mod projects (.csproj) | Searching memory values → Cheat Engine / extracting assets → AssetRipper, UABEA |

It is not a tool that modifies game files. It lets an agent **confirm, instead of guess, "which method of which class to patch, with which signature."**

---

## 🤖 AI agent integration (MCP + skills)

A single command installs the skill documents (MD) into each agent's skill folder and registers this exe as an MCP server.

```powershell
.\Publish\ModdingSupportTool.exe agent install                        # every agent detected on this PC (user-global)
.\Publish\ModdingSupportTool.exe agent install --client claude        # Claude Code only
.\Publish\ModdingSupportTool.exe agent install --client antigravity   # Antigravity (agy) only
.\Publish\ModdingSupportTool.exe agent install --source github        # download and install the latest skill MDs from GitHub
.\Publish\ModdingSupportTool.exe agent status                         # installation status
```

In the GUI, the **[🤖 AI 에이전트에 설치]** ("Install to AI agents") button does the same thing.

| Agent | Skill install location (user / project) | MCP registration |
| :--- | :--- | :--- |
| Claude Code | `~/.claude/skills/` / `.claude/skills/` | `claude mcp add --scope user` / `.mcp.json` |
| Antigravity (agy) | `~/.gemini/config/skills/` / `.agents/skills/` | `~/.gemini/config/mcp_config.json` |
| Gemini CLI, etc. (Agent Skills standard) | `~/.agents/skills/` / `.agents/skills/` | `gemini mcp add --scope user` / `.gemini/settings.json` |

Tools provided by the MCP server (`ModdingSupportTool.exe mcp`):

| Tool | What it does |
| :--- | :--- |
| `detect_unity_backend` | Detects Mono/Il2Cpp and whether MelonLoader and Il2CppAssemblies are ready; for non-Unity games, points to UE4SS and similar tools |
| `dump_game_reference` | Dumps the game assemblies as a reference and indexes it |
| `describe_reference` | Reference overview (game, modules, namespaces) |
| `search_reference` | Searches type, method, property and field names (`Type.Member`, wildcards) |
| `read_reference_type` | Reads a type declaration / a single member (with its body for Mono) |
| `generate_harmony_patch` | Generates HarmonyX Prefix/Postfix with the real signature |
| `inspect_closures` | (Il2Cpp, when a hook does not catch) RVAs of lambdas, closures and coroutines, shared addresses (ICF), Interop names |
| `generate_melon_mod_project` | Generates a MelonLoader mod `.csproj` + `Core.cs` with the game path filled in |
| `dump_game_isil` | Generates a full ISIL dump of Il2Cpp game method bodies with Cpp2IL (`<game>/IsilDump/`) |
| `inspect_isil_method` | Looks up the method logic of a given type (ISIL bytecode branches/assignments) and dummy field offsets |
| `search_isil` | Fast string search across the entire ISIL dump (Span-based, allocation-free scanning) |

This repository is, as is, also a **Claude Code plugin marketplace** and an **Antigravity plugin** ([`agent/`](agent/README.md)).

```text
/plugin marketplace add magjangin/modding-support-tool      (Claude Code)
agy plugin install <repository>/agent                        (Antigravity)
```

---

## ✨ Key features

- 🔍 **Automatic backend detection** — Whether you give it the game root, `*_Data`, `Managed`, `MelonLoader/Il2CppAssemblies` or a DLL, it detects Mono/Il2Cpp and corrects the dump input folder. (It runs in the background with debouncing, so the UI does not freeze while you type a path.)
- ⚡ **Built-in SignatureDumper (Il2Cpp)** — Loads DLLs as streams into a collectible `AssemblyLoadContext` so they are analyzed without being locked, with parallel type analysis and parallel writing.
  - Omits Il2CppInterop's internal plumbing members (`NativeFieldInfoPtr_*`, `NativeMethodInfoPtr_*`, `IntPtr` constructors, etc.) by default → **57% smaller output** (Muse Dash 10.1MB → 4.3MB)
  - Per-namespace `Decompiled/<module>/<Namespace>/<Type>.cs`; nested types as `<Outer>.<Inner>.cs`; colliding names are separated by namespace
- 🧩 **Roslyn AI outline (Mono)** — An `_Outline` folder with method and accessor bodies stripped. **3.3x faster** with parallel processing, and **about 69% fewer** characters (a token approximation).
- 🗂️ **Reference indexing and search** — Indexes the dump output with Roslyn so tens of thousands of members can be searched within tens of ms. Right after a dump, it indexes directly from what is in memory.
- 🛠️ **Harmony patch and mod project generation** — Handles overloads, ref/out, static, properties, constructors and non-public types, and creates a `.csproj` that builds against the real MelonLoader/game DLL paths.
- 🎨 **Avalonia dark-theme GUI** — Preset buttons (disabled when the path does not exist), live log (batched updates every 100ms, auto-scroll), task cancellation.
- 📦 **Standalone SignatureDumper export** — Creates a `net472;net8.0` console project from **the same source files** as the app.

---

## 🚀 Quick start

### 1) Release build
```powershell
.\publish.bat      # Publish\ModdingSupportTool.exe (framework-dependent, requires the .NET 10 runtime)
```

### 2) GUI
```powershell
dotnet run --project ModdingSupportTool     # or run Publish\ModdingSupportTool.exe
```
When you pick a path, the engine is selected automatically; press **[덤프 시작]** ("Start dump") and the results and `reference.json` are created in `Decompiled/`.

### 3) Drag and drop
Drag a game folder or DLL onto [`run_dump.bat`](run_dump.bat).

### 4) CLI
```powershell
.\Publish\ModdingSupportTool.exe dump "D:\Games\MyGame" ".\Decompiled"       # dump (the old -i/-o/-t, --cli form is also supported)
.\Publish\ModdingSupportTool.exe search "PlayerController" --ref ".\Decompiled"
.\Publish\ModdingSupportTool.exe patch "PlayerController" "TakeDamage" --ref ".\Decompiled"
.\Publish\ModdingSupportTool.exe closures "AchievementForSteam" "SetAchievementUnlock" --dummy "D:\Games\MyGame"
.\Publish\ModdingSupportTool.exe dump-isil "D:\Games\MyGame"                                # Cpp2IL ISIL method-body dump
.\Publish\ModdingSupportTool.exe isil "StageBattleComponent" "GameStart" --isil "D:\Games\MyGame"  # ISIL method logic and field offsets
.\Publish\ModdingSupportTool.exe search-isil "InvokeHideBms" --type "SpecialSongManager"    # fast ISIL text search
.\Publish\ModdingSupportTool.exe template "D:\Games\MyGame" "MyMod" --out "D:\Mods\MyMod"
.\Publish\ModdingSupportTool.exe help
```

---

## 📂 Repository structure

```
modding-support-tool/
├── .claude-plugin/marketplace.json   # Claude Code plugin marketplace (→ agent/)
├── agent/                            # 🤖 AI agent plugin (source skill MDs, embedded in the exe)
│   ├── .claude-plugin/plugin.json    #   Claude Code plugin manifest
│   ├── plugin.json                   #   Antigravity plugin manifest
│   └── skills/melonloader-mod-reference/   # SKILL.md + references/*.md
├── docs/                             # 📚 Documentation
├── ModdingSupportTool/               # 💻 C# application (.NET 10, Avalonia)
│   ├── Agent/                        #   MCP server, agent installer, shared toolkit
│   ├── Cli/                          #   Subcommand CLI
│   ├── Core/                         #   Detection, dumper, outliner, reference index/patch/template
│   ├── Services/ ViewModels/ Views/  #   Dump service, MVVM GUI
│   └── Program.cs                    #   GUI / CLI / MCP entry point
├── run_dump.bat · publish.bat
└── ModdingSupportTool.slnx
```

---

## 📚 Documentation

- 🧠 [**Core logic (`docs/core-logic.md`)**](docs/core-logic.md) — How detection, dumping, outlining, indexing, patch generation, MCP and the installer work, with performance figures
- 🧾 [**Code snippets (`docs/code-snippets.md`)**](docs/code-snippets.md) — CLI/MCP usage examples, sample output, generated code, and the key code of the internal implementation
- 📐 [Architecture (`docs/architecture.md`)](docs/architecture.md) — Structure and pipeline diagrams
- 🎮 [Usage (`docs/usage.md`)](docs/usage.md) — GUI, CLI, drag and drop, agent integration
- 📁 [File structure (`docs/file-structure.md`)](docs/file-structure.md) — The role of each folder and file

---

## 🛠️ Requirements

- **.NET 10 SDK/runtime** (the `publish.bat` release build is framework-dependent, so the PC running it needs the .NET 10 runtime)
- **Windows 10/11 x64**
- Mono decompilation: `ilspycmd` (`dotnet tool install -g ilspycmd`)
- Building mods (template): a .NET SDK that can build `net6.0` targets for Il2Cpp and `net472`/`net35` targets for Mono

```powershell
dotnet publish ModdingSupportTool/ModdingSupportTool.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o Publish
```
