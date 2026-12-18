[한국어](../docs/architecture.md) · [English](../docs-en/architecture.md) · [日本語](../docs-ja/architecture.md) · [简体中文](../docs-zh-CN/architecture.md)

> This is a translation of the Korean document.

# Architecture & Pipeline

This document illustrates the structure and pipelines of `Modding Support Tool` with diagrams. Detailed rules for each stage are in [core-logic.md](core-logic.md).

> Scope: Generates a C# reference for creating **mod DLLs to inject with MelonLoader** into Unity (Mono/Il2Cpp) games. Use UE4SS for Unreal Engine, and Ghidra/IDA or similar tools for native reverse engineering.

---

## 1. Overall System Architecture

```mermaid
flowchart TD
    subgraph Entry ["Entry Points (Program.cs)"]
        GUI["Avalonia GUI<br/>(MainWindow / MainViewModel)"]
        CLI["CLI Subcommands<br/>(CliRunner)"]
        MCP["MCP Server stdio<br/>(McpServer)"]
    end

    subgraph Agents ["AI Agents"]
        Claude["Claude Code"]
        Agy["Antigravity (agy)"]
        Gemini["Gemini CLI"]
    end

    subgraph Toolkit ["Shared Toolkit (ModdingToolkit)"]
        Plan["DumpService.Plan<br/>Detect · Engine · Input Adjustment"]
        Dump["DumpService<br/>Run Dump"]
        Index["ReferenceIndex<br/>Index · Search · Read Declarations"]
        Patch["HarmonyPatchGenerator"]
        Template["MelonModTemplate"]
    end

    subgraph Engines ["Dump Engines"]
        Sig["BuiltinSignatureDumper<br/>(Il2Cpp Skeleton)"]
        Ilspy["ilspycmd<br/>(Mono Full Source)"]
        Outliner["RoslynOutliner<br/>(_Outline)"]
    end

    subgraph Output ["Output (Decompiled/...)"]
        Files["#60;Module#62;/#60;Namespace#62;/#60;Type#62;.cs"]
        OutlineFiles["*_Outline/#60;Module#62;/..."]
        Manifest["reference.json"]
    end

    Installer["AgentInstaller<br/>Install Skill MD + Register MCP"]

    Claude & Agy & Gemini -- "stdio JSON-RPC" --> MCP
    GUI --> Plan
    CLI --> Toolkit
    MCP --> Toolkit
    Plan --> Dump
    Dump --> Sig --> Files
    Dump --> Ilspy --> Files
    Ilspy --> Outliner --> OutlineFiles
    Dump --> Manifest
    Files & OutlineFiles & Manifest --> Index
    Index --> Patch
    GUI -- "Install to AI Agents" --> Installer
    CLI -- "agent install" --> Installer
    Installer -.-> Claude & Agy & Gemini
```

---

## 2. Unity Backend Detection ([`UnityBackendDetector.cs`](../ModdingSupportTool/Core/Detection/UnityBackendDetector.cs))

```mermaid
flowchart TD
    Start["Input Path (File or Folder)"] --> CheckPath{"Single File?"}

    CheckPath -- "DLL" --> CheckParent["Path contains Il2CppAssemblies?<br/>Otherwise delegate to parent folder (Game_Data, Game Root)"]
    CheckPath -- "Folder" --> ScanDir["Directory Analysis"]
    CheckParent --> ScanDir

    ScanDir --> Check1{"MelonLoader/Il2CppAssemblies?"}
    Check1 -- Yes --> Il2CppFound["Il2Cpp Confirmed<br/>(Dump this folder)"]
    Check1 -- No --> Check2{"*_Data/il2cpp_data/Metadata/<br/>global-metadata.dat?"}
    Check2 -- Yes --> Il2CppFound2["Il2Cpp Confirmed<br/>(Adjust to MelonLoader/Il2CppAssemblies)"]
    Check2 -- No --> Check3{"GameAssembly.dll +<br/>UnityPlayer.dll?"}
    Check3 -- Yes --> Il2CppFound2
    Check3 -- No --> Check4{"*_Data/Managed/<br/>Assembly-CSharp.dll?"}
    Check4 -- Yes --> MonoFound["Mono Confirmed<br/>(ilspycmd, adjust to Managed)"]
    Check4 -- No --> Check5{"MonoBleedingEdge?"}
    Check5 -- Yes --> MonoFound
    Check5 -- No --> Unknown["Unknown<br/>(Toolkit: Suggest UE4SS if Unreal)"]
```

- Game root scanning stops at a maximum depth of 8 and **up to 4,000 folders**, and can be canceled via `CancellationToken`.
- The GUI debounces path input for 300ms before running detection in the background.

---

## 3. Il2Cpp: Built-in SignatureDumper Pipeline ([`BuiltinSignatureDumper.cs`](../ModdingSupportTool/Core/BuiltinSignatureDumper.cs))

```mermaid
flowchart LR
    A["Il2CppAssemblies/<br/>Assembly-CSharp.dll"] --> B["LoadFromStream into<br/>Collectible ALC<br/>(No file lock)"]
    B --> C["Dependency Resolution<br/>net6 → net472 → net35 → SupportModules<br/>(Cached by name)"]
    C --> D["GetTypes()<br/>Exclude MethodInfoStoreGeneric_*"]
    D --> E["Parallel Per-Type Analysis<br/>Exclude NativeField/MethodInfoPtr_*,<br/>IntPtr constructors"]
    E --> F["Generate using · Qualify<br/>namespace on name collision"]
    F --> G["Determine paths sequentially →<br/>Parallel write"]
    G --> H["#60;Module#62;/#60;Namespace#62;/#60;Type#62;.cs<br/>+ reference.json"]
    G -. "FileWritten callback" .-> I["In-Memory Index (MCP)"]
```

- Il2CppInterop assemblies expose all members as `public`, so original access modifiers cannot be known.
- Name collision checks are based on the core library of the .NET runtime executing the dump. Thus, output from the app (.NET 10) and standalone SignatureDumper (.NET 8) can rarely differ (identical on the same runtime).
- Before dumping, the `<Output>/<Module>` folder is cleared so stale files from types removed in game updates do not remain.

---

## 4. Mono: ilspycmd + AI Outline

```mermaid
flowchart LR
    A["*_Data/Managed/<br/>Assembly-CSharp.dll"] --> B["ilspycmd -p --nested-directories<br/>(Clear output folder first)"]
    B --> C["#60;Module#62;/ Full Source + .csproj"]
    C --> D["RoslynOutliner<br/>(File-parallel, body → ;)"]
    D --> E["*_Outline/#60;Module#62;/ Outline"]
    C & E --> F["reference.json<br/>(hasMethodBodies: true)"]
```

- `ilspycmd` stdout/stderr are streamed asynchronously to the log, and canceling terminates the entire process tree.
- Arguments are passed via `ProcessStartInfo.ArgumentList`, making paths with spaces or quotes safe.

---

## 5. Agent ↔ MCP Server Flow

```mermaid
sequenceDiagram
    participant A as AI Agent
    participant S as ModdingSupportTool.exe mcp
    participant G as Game Folder
    A->>S: initialize (protocolVersion)
    S-->>A: serverInfo, tools capability, instructions
    A->>S: tools/call detect_unity_backend(path)
    S->>G: Detect (Il2CppAssemblies, app.info)
    S-->>A: Il2Cpp · MelonLoader installed · Dump input/engine
    A->>S: tools/call dump_game_reference (progressToken)
    S-->>A: notifications/progress ...
    S-->>A: Output folder · Index summary (remembered as default ref)
    A->>S: search_reference / read_reference_type
    S-->>A: One-line signature + file:line / declaration code
    A->>S: generate_harmony_patch · generate_melon_mod_project
    S-->>A: Patch code · .csproj + Core.cs
    Note over A: dotnet build → (after user confirmation) copy to Mods → check Latest.log
```

---

## 6. Agent Installation Flow ([`AgentInstaller.cs`](../ModdingSupportTool/Agent/AgentInstaller.cs))

```mermaid
flowchart TD
    Cmd["agent install / GUI button"] --> Src{"Skill Source"}
    Src -- "Default" --> Emb["Embedded exe resources<br/>(agent/skills/**)"]
    Src -- "--source github / URL" --> Http["HTTP Download"]
    Src -- "--source #60;folder#62;" --> Dir["Local Folder"]
    Emb & Http & Dir --> Clients["Target Agents<br/>(Specified or auto-detected)"]
    Clients --> Skill["Write SKILL.md + references to skill folder<br/>Marker (.modding-support-tool.json) + local-install.md"]
    Clients --> Mcp{"MCP Registration"}
    Mcp -- "Claude User" --> ClaudeCli["claude mcp add --scope user"]
    Mcp -- "Gemini User" --> GeminiCli["gemini mcp add --scope user"]
    Mcp -- "Antigravity / Project" --> Merge["JSON Merge<br/>(Preserve other keys · Backup · Atomic replace)"]
```
