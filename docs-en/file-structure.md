[한국어](../docs/file-structure.md) · [English](../docs-en/file-structure.md) · [日本語](../docs-ja/file-structure.md) · [简体中文](../docs-zh-CN/file-structure.md)

> This is a translation of the Korean document.

# Directory & File Architecture

This document summarizes the project's folders and files by role. See [core-logic.md](core-logic.md) for how they work and [architecture.md](architecture.md) for diagrams.

---

## 📁 1. Root (`/`)

| File / Folder | Role |
| :--- | :--- |
| [`ModdingSupportTool.slnx`](../ModdingSupportTool.slnx) | Visual Studio 2022 v17.10+ XML solution file. Also used by `AppPaths` as a marker to locate the repository root. |
| [`run_dump.bat`](../run_dump.bat) | Drag-and-drop / double-click dump script. Runs `publish.bat` first if the exe does not exist. |
| [`publish.bat`](../publish.bat) | Publishes `Publish/ModdingSupportTool.exe` as a single file (win-x64, framework-dependent). |
| [`.claude-plugin/marketplace.json`](../.claude-plugin/marketplace.json) | Claude Code plugin marketplace. Points to the `agent/` plugin. |
| [`agent/`](../agent) | AI agent plugin (see Section 2 below). |
| [`docs/`](../docs) | Documentation. |
| [`ModdingSupportTool/`](../ModdingSupportTool) | C# application. |
| `Publish/`, `Decompiled/` | Publish output and default dump output (Git-ignored). |
| [`tests/ModdingSupportTool.SelfTests/`](../tests/ModdingSupportTool.SelfTests) | Self-check that runs without external packages (`dotnet run --project tests/ModdingSupportTool.SelfTests`, exit code 1 on failure). Covers CLI option parsing, ISIL folder detection, the reference index, agent install (temporary home) MCP responses and batch validation, `reference.json` writes, and dump target name checks. |

---

## 📁 2. Agent Plugin (`agent/`)

The **single source of truth** for the skill MDs. It can be installed directly as a Claude Code / Antigravity plugin, and during build `agent/skills/**` is embedded into the exe so `agent install` writes these files to each agent's skill folder.

| File | Role |
| :--- | :--- |
| [`.claude-plugin/plugin.json`](../agent-en/.claude-plugin/plugin.json) | Claude Code plugin manifest |
| [`plugin.json`](../agent-en/plugin.json) | Antigravity plugin manifest (`agy plugin install`) |
| [`README.md`](../agent-en/README.md) | Plugin installation guide |
| [`skills/melonloader-mod-reference/SKILL.md`](../agent-en/skills/melonloader-mod-reference/SKILL.md) | Skill body: scope check → detect → dump → search → project/patch → build procedure |
| `references/workflow.md` | MCP tool / CLI command details, output folder layout, verification logs |
| `references/scope.md` | Scope of this tool and guidance for other tools (UE4SS, Ghidra, etc.) |
| `references/harmony-patterns.md` | HarmonyX patterns, injected parameters, Il2Cpp differences, troubleshooting |
| `references/il2cpp-interop.md` | Il2Cpp naming rules, casting, collections, delegates, component injection |
| `references/project-setup.md` | MelonMod lifecycle, preferences/logging, `.csproj` essentials, build issues |
| (Generated on install) `references/local-install.md` | exe path, MCP server name, fallback CLI commands |

---

## 📁 3. Application (`ModdingSupportTool/`)

### Root Files
- [`ModdingSupportTool.csproj`](../ModdingSupportTool/ModdingSupportTool.csproj) — `net10.0`, `WinExe`, version 1.2.0. Avalonia 12, CommunityToolkit.Mvvm, Microsoft.CodeAnalysis.CSharp. Embedded resources: dumper core source (`Export/SignatureDumper.cs`) and skill files (`agent/skills/**`).
- [`Program.cs`](../ModdingSupportTool/Program.cs) — No args → GUI, `mcp` → MCP server (no console attached), otherwise → CLI. Attaches to a console only when output is not redirected.
- `App.axaml(.cs)`, `ViewLocator.cs`, `app.manifest` — Avalonia app lifecycle, view mapping, DPI manifest.

### 📂 `Agent/` (AI Agent Integration)
- [`ModdingToolkit.cs`](../ModdingSupportTool/Agent/ModdingToolkit.cs) — Shared logic used by both MCP tools and CLI subcommands (detect, dump, describe, search, read type, patch, template), reference folder resolution, and out-of-scope (Unreal, etc.) guidance.
- [`AgentInstaller.cs`](../ModdingSupportTool/Agent/AgentInstaller.cs) — Skill installation (embedded/URL/folder sources), MCP registration (official CLI or JSON merge), uninstallation, and status.
- [`Mcp/McpServer.cs`](../ModdingSupportTool/Agent/Mcp/McpServer.cs) — stdio JSON-RPC 2.0 MCP server (version negotiation, concurrency, cancellation, progress).
- [`Mcp/McpTools.cs`](../ModdingSupportTool/Agent/Mcp/McpTools.cs) — Names, descriptions, input schemas, and handlers for 11 tools (backend detection, dump, overview, search, read declaration, Harmony patch, closure addresses, mod template, ISIL dump, ISIL method logic, fast ISIL search).

### 📂 `Cli/`
- [`CliRunner.cs`](../ModdingSupportTool/Cli/CliRunner.cs) — Subcommands (`dump`, `outline`, `detect`, `refs`, `search`, `type`, `patch`, `closures`, `template`, `mcp`, `agent`), legacy argument handling, usage text, exit codes.
- [`CliArgs.cs`](../ModdingSupportTool/Cli/CliArgs.cs) — Positional argument, option, and flag parser (`-i/-o/-t` aliases).

### 📂 `Core/`
- [`AppPaths.cs`](../ModdingSupportTool/Core/AppPaths.cs) — Version, exe path, repo root, default output folder, MCP server name.
- [`BuiltinSignatureDumper.cs`](../ModdingSupportTool/Core/BuiltinSignatureDumper.cs) — Reflection signature dumper (shared source with standalone project, net472 compatible). Stream loading, dependency cache, Il2CppInterop member omission, parallel analysis/writing.
- [`SignatureDumperExporter.cs`](../ModdingSupportTool/Core/SignatureDumperExporter.cs) — Extracts the file above from embedded resources and exports a standalone project.
- [`RoslynOutliner.cs`](../ModdingSupportTool/Core/RoslynOutliner.cs) — AI outline stripping method/accessor bodies (parallel).
- [`TextCut.cs`](../ModdingSupportTool/Core/TextCut.cs) — character-limit truncation that never splits a surrogate pair (shared by `max_chars`).
- `Detection/`
  - [`UnityBackend.cs`](../ModdingSupportTool/Core/Detection/UnityBackend.cs) — `Unknown`, `Mono`, `Il2Cpp`
  - [`UnityBackendDetector.cs`](../ModdingSupportTool/Core/Detection/UnityBackendDetector.cs) — File-structure-based detection (scan limit & cancellation)
  - [`GameLocator.cs`](../ModdingSupportTool/Core/Detection/GameLocator.cs) — Game root, `*_Data`, MelonLoader folder, `app.info` company/product names
- `Reference/`
  - [`ReferenceManifest.cs`](../ModdingSupportTool/Core/Reference/ReferenceManifest.cs) — Read/write `reference.json`
  - [`ReferenceIndex.cs`](../ModdingSupportTool/Core/Reference/ReferenceIndex.cs) — Roslyn indexing, search scoring, type node lookup
  - [`HarmonyPatchGenerator.cs`](../ModdingSupportTool/Core/Reference/HarmonyPatchGenerator.cs) — Generates HarmonyX patches from real signatures, plus specialized patches for lambdas, closures, coroutines (`MoveNext`), and `NativeHook`
  - [`ClosureInspector.cs`](../ModdingSupportTool/Core/Reference/ClosureInspector.cs) — Inspects RVAs, ICF shared addresses, and Interop names for lambdas, closures, and coroutines from Mono (`Managed` IL summary) and Il2Cpp DummyDll (Cpp2IL/Il2CppDumper, ISIL summary) (`closures` / `inspect_closures`)
  - [`MonoIlSummarizer.cs`](../ModdingSupportTool/Core/Reference/MonoIlSummarizer.cs) — Summarizes calls, strings, fields, and switch branches of lambdas/coroutines in a single line from Mono assembly IL metadata
  - [`InteropTokenMap.cs`](../ModdingSupportTool/Core/Reference/InteropTokenMap.cs) — Maps original method tokens → actual Interop method names from Il2CppAssemblies static constructor IL (handles `Method_…` renaming for local functions)
  - [`MelonModTemplate.cs`](../ModdingSupportTool/Core/Reference/MelonModTemplate.cs) — Generates MelonLoader mod `.csproj` + `Core.cs`
- `Isil/` (Cpp2IL ISIL method bodies — `dump-isil` / `isil` / `search-isil`)
  - [`IsilLocator.cs`](../ModdingSupportTool/Core/Isil/IsilLocator.cs) — Locates `Cpp2IL.exe` and ISIL dump folders (including nested `IsilDump/IsilDump`)
  - [`IsilDumper.cs`](../ModdingSupportTool/Core/Isil/IsilDumper.cs) — Runs Cpp2IL `--output-as isil` (determines success by exit code)
  - [`IsilFileIndex.cs`](../ModdingSupportTool/Core/Isil/IsilFileIndex.cs) — Indexes ISIL `.txt` file list (sorted by search priority, cached per folder)
  - [`IsilTextMatcher.cs`](../ModdingSupportTool/Core/Isil/IsilTextMatcher.cs) — Fast pre-filter finding ASCII search terms directly in UTF-8 bytes
  - [`IsilInspector.cs`](../ModdingSupportTool/Core/Isil/IsilInspector.cs) — Finds type files, parses method bodies, joins field offsets, and performs order-preserving parallel search

### 📂 `Services/`
- [`DumpService.cs`](../ModdingSupportTool/Services/DumpService.cs) — Dump planning (`Plan`), target DLL resolution, running SignatureDumper/ilspycmd, outlining, writing `reference.json`, passing written contents (`CaptureWrittenSources`).
- [`PresetService.cs`](../ModdingSupportTool/Services/PresetService.cs) — Rhythm game path presets (shared between GUI buttons and `--cli` default paths).
- [`IFilePickerService.cs`](../ModdingSupportTool/Services/IFilePickerService.cs) / [`FilePickerService.cs`](../ModdingSupportTool/Services/FilePickerService.cs) — Avalonia file/folder picker abstraction.
- [`ClipboardService.cs`](../ModdingSupportTool/Services/ClipboardService.cs) — main-window clipboard abstraction (`IClipboardService`, copies the MCP command and the log).

### 📂 `Models/`
- [`DumpEngineType.cs`](../ModdingSupportTool/Models/DumpEngineType.cs) — `SignatureDumper`, `IlSpyCmd`.

### 📂 `ViewModels/` · `Views/`
- [`MainViewModel.cs`](../ModdingSupportTool/ViewModels/MainViewModel.cs) — Debounced background detection, batched log updates, preset items, dump/cancel/export/agent-install commands.
- [`MainWindow.axaml`](../ModdingSupportTool/Views/MainWindow.axaml) — Header/engine selection, input/presets, output/options, AI agent integration, execution controls, log.
- [`MainWindow.axaml.cs`](../ModdingSupportTool/Views/MainWindow.axaml.cs) — Auto-scrolls to bottom when new log entries arrive.
  Follows only while you are at the bottom and keeps your position while you scroll up to read.
  Passes a folder or DLL dropped on the window to `MainViewModel.AcceptDroppedPath` as the input path.

### 📂 `Assets/`
- `app-icon.ico` / `app-icon.png` — Application icon. `avalonia-logo.ico` — Same icon kept for backward compatibility.

---

## 📁 4. Output Folder (`Decompiled/`)

```
Decompiled/                         # Default GUI/CLI output (agent dumps go to Decompiled/<Game Name>/)
├── reference.json                  # Game, backend, and module metadata
├── Assembly-CSharp/<Namespace>/<Type>.cs
└── Assembly-CSharp-firstpass/...
Decompiled_Outline/                 # Mono (ilspycmd) only: outline with method bodies removed
```
