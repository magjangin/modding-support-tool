[한국어](../docs/usage.md) · [English](../docs-en/usage.md) · [日本語](../docs-ja/usage.md) · [简体中文](../docs-zh-CN/usage.md)

> This is a translation of the Korean document.

# Usage Guide

This guide covers how to use `Modding Support Tool` (GUI, drag and drop, CLI, AI agent integration, and standalone project export).

> This tool generates a C# reference for creating **mod DLLs to inject with MelonLoader** into Unity (Mono/Il2Cpp) games.
> Use **UE4SS** for Unreal Engine games, and Cpp2IL / Il2CppDumper + Ghidra/IDA for Il2Cpp method bodies and native binary analysis.

---

## 1. GUI

### Launch
- Run `Publish\ModdingSupportTool.exe` with no arguments, or during development run `dotnet run --project ModdingSupportTool`.

### Steps
1. **Specify input path** — Click `[폴더 선택]` (Select folder) / `[DLL 파일 선택]` (Select DLL file) or a rhythm game preset button. (Presets not present on this PC are disabled; hover to view the path.)
2. **Check engine detection** — Shortly after you stop typing, detection runs in the background, shows a `Unity IL2CPP` or `Unity Mono` badge with the evidence, and automatically selects the engine and input folder (e.g., `MelonLoader/Il2CppAssemblies`, `*_Data/Managed`).
3. **Options**
   - SignatureDumper: `Il2CppInterop 내부 멤버도 출력` (Also output Il2CppInterop internal members — off by default; unneeded for modding and nearly doubles output size)
   - ilspycmd: project file (`-p`), namespace directory splitting, **simultaneous AI outline generation**
4. **`[덤프 시작]` (Start dump)** — Progress appears in the log panel, and when finished, the dump results and `reference.json` are created in the output folder.
   - Default output: `<repo>/Decompiled` when run inside the repository, or `Decompiled` next to the exe when using a standalone build.

### AI Agent Integration Area
- **`[🤖 AI 에이전트에 설치]` (Install to AI agents)** — Installs the skill into detected Claude Code, Antigravity, and Gemini CLI installations on this PC and registers the MCP server. Restart your agent to apply.
- **`[연동 상태]` (Integration status)** — Prints per-agent skill and MCP registration status to the log.
- **MCP command** — Command to copy when registering manually in another MCP client.

### Status, Shortcuts and Copy
- **Detection badge color** — `Unity IL2CPP`/`Unity Mono` is green; `Not detected` and `Detection failed` turn amber, so you can see at once when the engine must be picked by hand.
- **Status line color** — blue while running, green on success, reddish orange on failure. When a dump or ISIL dump ends, the elapsed time is shown too (e.g. `덤프 완료 (12.3초)`). The result can be told apart by color and text without any sound cue.
- **Shortcuts** — `Ctrl + Enter` starts a dump, `Esc` stops the running job.
- **[복사]** (next to the MCP command) — copies the MCP server command to the clipboard. **[로그 복사]** — copies the whole log (for bug reports or pasting into an agent).
- **Log auto-scroll** — follows new output only while you are at the bottom. While you scroll up to read earlier lines it stays put, and it resumes following once you scroll back to the bottom.
- **Drag and drop** — drop a game folder or DLL anywhere on the window to put it in the input path box and rerun detection. Drops are ignored while a job runs, and anything that is not a local folder or file is reported as a failure on the status line.

---

## 2. Drag and Drop / Double Click ([`run_dump.bat`](../run_dump.bat))

- Drag and drop a game installation folder or `Assembly-CSharp.dll` onto `run_dump.bat` to detect the backend and dump to `Decompiled/`.
- Double-clicking dumps the first available preset path on this PC.
- You can also run `run_dump.bat [input_path] [output_folder] [target_dll_list]`.

---

## 3. CLI

```powershell
ModdingSupportTool.exe help
```

### Dump
```powershell
# New format
ModdingSupportTool.exe dump "H:\muse dash hwa" ".\Decompiled\MuseDash"
ModdingSupportTool.exe dump "D:\Games\MyGame" --engine ilspy --no-outline
ModdingSupportTool.exe dump "D:\Games\Il2CppGame" --keep-interop

# Legacy format (still works)
ModdingSupportTool.exe --cli
ModdingSupportTool.exe "H:\muse dash hwa\MelonLoader\Il2CppAssemblies" ".\MyOutput" "Assembly-CSharp.dll"
ModdingSupportTool.exe -i "H:\steam\steamapps\common\A Short Hike" -o ".\Decompiled" -t "Assembly-CSharp.dll"
ModdingSupportTool.exe --outline ".\Decompiled\Assembly-CSharp" ".\Decompiled_Outline\Assembly-CSharp"
```

### Reference Lookup & Code Generation (`--ref <dump_folder>`, defaults to the default output folder)
```powershell
ModdingSupportTool.exe detect "H:\muse dash hwa"
ModdingSupportTool.exe refs ".\Decompiled\MuseDash"
ModdingSupportTool.exe search "PlayerController" --ref ".\Decompiled\MuseDash"
ModdingSupportTool.exe search "*Score*" --kind method --ns Il2CppAssets --ref ".\Decompiled\MuseDash"
ModdingSupportTool.exe search "MoveNext" --include-generated --ref ".\Decompiled\MuseDash"
ModdingSupportTool.exe type "AccountCanvas" --member "OnBtnLoginClick" --ref ".\Decompiled\MuseDash"
ModdingSupportTool.exe patch "AccountCanvas" "OnBtnLoginClick" --kind postfix --ref ".\Decompiled\MuseDash"
ModdingSupportTool.exe closures "AccountCanvas" "OnBtnLoginClick" --dummy "H:\muse dash hwa" --ref ".\Decompiled\MuseDash"
ModdingSupportTool.exe template "H:\muse dash hwa" "MyFirstMod" --author "me" --out "D:\Mods\MyFirstMod"
```

### When Hooks Don't Catch: 2-Step Escalation & `closures` (Mono / Il2Cpp)
The base dump and `search` (which excludes compiler-generated lambdas, closures, and state machines by default) suffice for most Harmony patches. When `type` or `patch` detects a coroutine/lambda and prints an escalation hint, or in the cases below, analyze with `closures` and then pass the lambda or `MoveNext` name directly to `patch` to generate dedicated patch code.

- **Mono**: Extracts IL summaries (calls, strings, fields, branches) for lambdas, closures, and coroutines from `*_Data/Managed`, and `patch` generates `TargetMethod()` + update-resilient dynamic lookup fallback code.
- **Il2Cpp**:
  - Patch fires in unrelated places → `⚠ ICF`: the linker folded identical machine code into one address, and Il2CppInterop hooks that native address (`patch` adds an ICF guard).
  - Patched a coroutine/async method, but the body isn't caught → `→ 본문은 <X>d__N.MoveNext` (body is in `<X>d__N.MoveNext`) with state and local variable field offsets (`patch` generates a `__state` tracking template).
  - Want to patch a lambda or local function → shows the real Interop name to use with Harmony (including renamed `Method_Private_..._0`) and a one-line ISIL summary. For methods not exposed to Interop, `patch` generates a `NativeHook` template.

It is recommended to pass the game root folder to `--dummy`. It finds `MelonLoader/Dependencies/Il2CppAssemblyGenerator/Cpp2IL/cpp2il_out` created by MelonLoader and resolves actual Interop names via method tokens from `MelonLoader/Il2CppAssemblies` (`Il2CppAssemblies에서 확인` / confirmed in Il2CppAssemblies). Passing only an Il2CppDumper `DummyDll` folder infers names by convention and marks local functions with `⚠ 추정` (estimated — usually differs from the actual name). If a dump of the same game (`--ref`, or a dump whose `reference.json` has the same game root) is present, lambda names are confirmed.

### Reading Method Logic: `dump-isil` / `isil` / `search-isil` (Il2Cpp)
The base Il2Cpp dump has no method bodies. When you need to inspect branches, calculations, or field assignments, dump ISIL text using the Cpp2IL downloaded by MelonLoader.

```powershell
ModdingSupportTool.exe dump-isil "H:\muse dash hwa"                                # Creates <game>/IsilDump (~30s)
ModdingSupportTool.exe isil "StageBattleComponent" --isil "H:\muse dash hwa"       # Method list + field offsets
ModdingSupportTool.exe isil "StageBattleComponent" "GameStart" --isil "H:\muse dash hwa"
ModdingSupportTool.exe isil "SpecialSongManager.HideBmsInfo" --isil "H:\muse dash hwa" # Nested type (file: Outer_NestedType_Inner.txt)
ModdingSupportTool.exe search-isil "InvokeHideBms" --type "SpecialSongManager" --isil "H:\muse dash hwa"
```

- `isil` displays a field offset table (`@0x28 invokeType`) alongside the ISIL so references like `[rbx+0x28]` can be read immediately. If an exact method name matches, only that method is shown; otherwise, methods whose signature contains the string are shown.
- `search-isil` performs a case-insensitive literal substring search (not regex). Results are **deterministic**: game code (`Assembly-CSharp`) first, ordered by file and line; without `--type`, `UnityEngine*` and `mscorlib` are skipped. Default limit is 30, up to 500 via `--limit`.
- If `--isil` is omitted, it searches in order: the last `dump-isil` output in the same process (MCP) → the game root in `reference.json`.

### Command typos and option values
- A short word that is neither a path nor an option (e.g. `serach`) is no longer passed to the legacy dump form; the tool prints `알 수 없는 명령` (unknown command) with the closest command (`search`) and exits with code 1.
- `--engine` (CLI) and `engine` (MCP) accept only `auto | signature | ilspy` (aliases `signaturedumper`, `ilspycmd`). Unknown values are reported as errors instead of silently falling back to `auto`.
- `dump-isil` can also be stopped with `Ctrl + C`; it cleans up the Cpp2IL child process and exits with code 2.
- An option that needs a value no longer swallows the next `--option` as its value. Previously, in `search "MoveNext" --include-generated --ref ".\Decompiled\MuseDash"`, `--include-generated` took `--ref` as its value and the path leaked into the query. `--include-generated` is now a flag that takes no value.
- For `agent install`, `--scope user|project` wins; otherwise `--project [folder]` and `--project-scope` mean project scope and `--user` means user scope. Previously `--project-scope` was accepted but ignored, so the skill was installed globally. Passing both `--user` and `--project` exits with code 1.

### Exit Codes
- `0`: Success
- `1`: Input/argument error (missing path, missing default path, unknown option value)
- `2`: User canceled (`Ctrl + C`)
- `3`: Dump/tool failure (failed to dump any or some target assemblies, type/member not found in `type`/`patch`/`isil`, missing ISIL folder, abnormal Cpp2IL exit, etc.; 0 search results is not a failure)
  - e.g., `ilspycmd` not installed, or Il2Cpp game without `MelonLoader/Il2CppAssemblies` generated yet

When output is redirected to a pipe or file, it flows straight there (so agents invoking it receive the output cleanly).

---

## 4. AI Agent Integration

### Installation (Single Command)
```powershell
ModdingSupportTool.exe agent install                                   # All detected agents, user-global
ModdingSupportTool.exe agent install --client claude                   # claude | antigravity | gemini | all (comma-separated)
ModdingSupportTool.exe agent install --scope project --project "D:\Mods\MyMod"
ModdingSupportTool.exe agent install --source github                   # Download & install latest skill MDs from GitHub
ModdingSupportTool.exe agent install --source "https://example.com/agent"   # Another URL with the same layout
ModdingSupportTool.exe agent install --source ".\agent"                # Local folder (test skill edits without rebuilding)
ModdingSupportTool.exe agent install --no-mcp                          # Skills only
ModdingSupportTool.exe agent install --dry-run                         # Preview
ModdingSupportTool.exe agent status
ModdingSupportTool.exe agent uninstall --client claude
```

| Agent | User Skill | Project Skill | MCP Registration |
| :--- | :--- | :--- | :--- |
| Claude Code | `~/.claude/skills/melonloader-mod-reference` | `.claude/skills/...` | `claude mcp add --scope user` / `.mcp.json` |
| Antigravity | `~/.gemini/config/skills/...` | `.agents/skills/...` | `~/.gemini/config/mcp_config.json` (global only) |
| Gemini CLI, etc. | `~/.agents/skills/...` | `.agents/skills/...` | `gemini mcp add --scope user` / `.gemini/settings.json` |

- Installed files: `SKILL.md`, `references/{workflow,scope,harmony-patterns,il2cpp-interop,project-setup}.md`, plus `references/local-install.md` generated on install (exe path & fallback CLI commands).
- If a skill with the same name already exists without this tool's marker, it is left untouched (use `--force` to overwrite).
- JSON configs preserve all other entries, update only `modding-support-tool`, and create `*.mst-backup` on first modification.
- **The exe path registered to MCP** is the currently running executable. Run `agent install` from `Publish\ModdingSupportTool.exe` built via `publish.bat`, not `bin\Debug`. (Re-run `agent install` if you move the exe.)

### Install as a Plugin (Skills Only)
```text
/plugin marketplace add magjangin/modding-support-tool          # Claude Code
/plugin install modding-support-tool@modding-support-tool
agy plugin install <repo>/agent                                  # Antigravity
gemini skills install https://github.com/magjangin/modding-support-tool --path agent/skills/melonloader-mod-reference
```

### Example Prompts for Your Agent
- "Check whether the game at H:\muse dash hwa is Il2Cpp and dump the MelonLoader reference."
- "Find the note judgment method in the reference and create a mod that logs judgment results using a Harmony Postfix."
- "Create and build a MelonLoader mod project for this game (ask before copying to Mods)."

The agent follows the `melonloader-mod-reference` skill in order: detect → dump → search → patch/template → build, and recommends UE4SS if the game is Unreal.

---

## 5. Exporting Standalone SignatureDumper

Use this when you need a lightweight console tool separate from a mod project.

1. Click `[📦 SignatureDumper 소스 내보내기]` (Export SignatureDumper source) at the top-right of the GUI and choose an empty folder.
2. Generated files:
   - `SignatureDumper.csproj` (`net472;net8.0`)
   - `Program.cs` (entry point)
   - `SignatureDumper.cs` — **the exact same file as the dumper core built into the app**
   - `README.md`
3. Run:
   ```powershell
   dotnet run --framework net8.0 -- "<assemblies_folder>" ".\Decompiled" "Assembly-CSharp.dll" [--keep-interop]
   ```
   - For Il2Cpp (MelonLoader `Il2CppAssemblies`), run with **net8.0**. The `net472` build cannot load `.NET 6`-targeted Il2CppInterop assemblies and fails with an explanation (exit code 3). `net472` is for Mono games.
   - Exit codes: `0` success, `1` missing args / missing input folder, `3` dump failure
