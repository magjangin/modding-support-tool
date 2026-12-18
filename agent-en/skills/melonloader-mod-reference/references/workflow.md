[한국어](../../../../agent/skills/melonloader-mod-reference/references/workflow.md) · [English](../../../../agent-en/skills/melonloader-mod-reference/references/workflow.md) · [日本語](../../../../agent-ja/skills/melonloader-mod-reference/references/workflow.md) · [简体中文](../../../../agent-zh-CN/skills/melonloader-mod-reference/references/workflow.md)

> This is a translation of the Korean document.

# Detailed Workflow (MCP / CLI)

All commands share the same implementation between MCP tools and the CLI. The CLI uses `ModdingSupportTool.exe <command>`,
and the executable path is in `references/local-install.md`. CLI exit codes: `0` success, `1` input error, `2` canceled, `3` failure.

## 1. Detect

```powershell
& $exe detect "D:\Games\MyGame"
```

What to check in output:

- `Unity 백엔드: Il2Cpp | Mono | Unknown`
- `MelonLoader: 설치됨/설치되지 않음` (installed / not installed)
- If Il2Cpp, `Il2CppAssemblies: 있음/없음` (present / absent) — if absent, MelonLoader must be installed and the game launched once.
- `덤프 입력` (dump input), `덤프 엔진` (dump engine), `기본 출력 폴더` (default output folder)

## 2. Dump

```powershell
& $exe dump "D:\Games\MyGame" --out "D:\Refs\MyGame"
```

- MCP `dump_game_reference` writes to `<default_output>\<game_name>` when `output_dir` is omitted.
- Default targets are `Assembly-CSharp.dll, Assembly-CSharp-firstpass.dll`. Specify `targets` (CLI `--targets`) if other DLLs are needed.
- Mono requires `ilspycmd` (`dotnet tool install -g ilspycmd`). If missing, the dump fails with install instructions.
- Il2Cpp dumps omit Il2CppInterop internal members (`NativeFieldInfoPtr_*`, `NativeMethodInfoPtr_*`, `(IntPtr pointer)` constructors, etc.).
  They are unused in mods. If truly needed, pass `include_interop_members=true` (CLI `--keep-interop`).

### Output Folder Layout

```
<output>/
├── reference.json                    # Game, backend, and module info (read by the tool)
├── Assembly-CSharp/                  # Il2Cpp: signature skeletons / Mono: full ilspycmd source (+ .csproj)
│   └── <Namespace path>/<Type>.cs    # Il2Cpp nested types are <Outer>.<Inner>.cs (with // Nested in: Outer)
└── Assembly-CSharp-firstpass/
<output>_Outline/                     # Mono only: outline with method bodies stripped (same relative paths)
```

## 3. Explore

```powershell
& $exe refs --ref "D:\Refs\MyGame"                                 # Type counts per namespace
& $exe search "PlayerController" --ref "D:\Refs\MyGame"            # Type/member names
& $exe search "*Score*" --kind method --ref "D:\Refs\MyGame"       # Wildcards
& $exe search "note judge" --ref "D:\Refs\MyGame"                  # Contains all words
& $exe search "GameManager.Instance" --ref "D:\Refs\MyGame"        # Type.Member
& $exe type "GameManager" --ref "D:\Refs\MyGame"                   # Full declaration (outline)
& $exe type "GameManager" --member "AddScore" --ref "D:\Refs\MyGame"  # Single member (includes body for Mono)
```

Search result one-line format: `[kind] Namespace.Type.Member — signature` followed by `relativePath:line`.
If multiple types share the same simple name, `type` lists the candidates so you can re-invoke with the full name (`Il2CppAssets.Scripts.X`).

## 4. Project & Patch

```powershell
& $exe template "D:\Games\MyGame" "MyFirstMod" --author "me" --out "D:\Mods\MyFirstMod"
& $exe patch "GameManager" "AddScore" --kind postfix --ref "D:\Refs\MyGame"
& $exe closures "GameManager" "AddScore" --dummy "D:\Games\MyGame" --ref "D:\Refs\MyGame"   # Il2Cpp: lambda/coroutine addresses, ICF
```

- Change `namespace YourMod` in the generated patch code to your mod's namespace and save as a `.cs` file.
- When multiple overloads exist, one class is generated per overload; delete the ones you do not need.

## 5. Build & Verify

```powershell
cd "D:\Mods\MyFirstMod"
dotnet build -c Release                       # bin/Release/<tfm>/MyFirstMod.dll
dotnet build -c Release -p:CopyToMods=true    # After user confirmation: copy to <game>/Mods
```

After launching the game, check `<game>/MelonLoader/Latest.log`:

- Loaded successfully if you see `Melon Assembly loaded: '.\Mods\MyFirstMod.dll'` → `MyFirstMod v1.0.0` → `by <author>` → `N Mod loaded.`
- Mod `LoggerInstance.Msg` output appears as `[MyFirstMod] message`
- Watch for `[ERROR]` / `HarmonyException` / `MissingMethodException` / `TypeLoadException`
  - If the mod is missing from the list, verify that `MelonGame` company and game names match `<game>_Data/app.info`.

## MCP Tool Argument Summary

| Tool | Required | Optional |
| :--- | :--- | :--- |
| `detect_unity_backend` | `path` | |
| `dump_game_reference` | `game_path` | `output_dir`, `targets`, `engine` (`auto`/`signature`/`ilspy`), `include_interop_members`, `outline` |
| `describe_reference` | | `reference_dir` |
| `search_reference` | `query` | `kind` (`all`/`type`/`member`/`method`/`property`/`field`), `namespace`, `limit`, `reference_dir` |
| `read_reference_type` | `type` | `member`, `include_bodies`, `max_chars`, `reference_dir` |
| `generate_harmony_patch` | `type`, `method` | `patch` (`both`/`prefix`/`postfix`), `reference_dir` |
| `inspect_closures` | `type` | `method`, `dummy_path` (game folder or DummyDll), `assembly`, `max_chars`, `reference_dir` |
| `generate_melon_mod_project` | `game_path`, `mod_name` | `author`, `output_dir`, `overwrite` |
| `dump_game_isil` | `game_path` | `output_dir` |
| `inspect_isil_method` | `type` | `method`, `dummy_path`, `isil_path`, `max_chars` |
| `search_isil` | `query` | `type_filter`, `isil_path`, `limit` |

When `reference_dir` is omitted, it searches in order: last dump in this session → `mcp --ref` value → `MST_REFERENCE_DIR` env var → default output folder.
If multiple per-game references exist under the default output folder, a list is shown so you can pick one and pass it as `reference_dir`.
