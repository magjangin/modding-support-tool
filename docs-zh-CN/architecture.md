[한국어](../docs/architecture.md) · [English](../docs-en/architecture.md) · [日本語](../docs-ja/architecture.md) · [简体中文](../docs-zh-CN/architecture.md)

> 本文档为韩语原版的翻译。

# 架构与工作流水线 (Architecture & Pipeline)

本文档通过图表说明 `Modding Support Tool` 的结构与流水线。各阶段的详细规则见 [core-logic.md](core-logic.md)。

> 范围：生成制作注入 Unity（Mono/Il2Cpp）游戏的 **MelonLoader 模组 DLL** 时供参考的 C# 参考资料。Unreal Engine 请使用 UE4SS，原生逆向分析请使用 Ghidra/IDA 等其他工具。

---

## 1. 整体系统架构图

```mermaid
flowchart TD
    subgraph Entry ["入口点 (Program.cs)"]
        GUI["Avalonia GUI<br/>(MainWindow / MainViewModel)"]
        CLI["CLI 子命令<br/>(CliRunner)"]
        MCP["MCP 服务器 stdio<br/>(McpServer)"]
    end

    subgraph Agents ["AI 智能体"]
        Claude["Claude Code"]
        Agy["Antigravity (agy)"]
        Gemini["Gemini CLI"]
    end

    subgraph Toolkit ["公共工具包 (ModdingToolkit)"]
        Plan["DumpService.Plan<br/>判别 · 引擎 · 输入修正"]
        Dump["DumpService<br/>执行转储"]
        Index["ReferenceIndex<br/>索引 · 搜索 · 读取声明"]
        Patch["HarmonyPatchGenerator"]
        Template["MelonModTemplate"]
    end

    subgraph Engines ["转储引擎"]
        Sig["BuiltinSignatureDumper<br/>(Il2Cpp 骨架)"]
        Ilspy["ilspycmd<br/>(Mono 完整源码)"]
        Outliner["RoslynOutliner<br/>(_Outline)"]
    end

    subgraph Output ["输出 (Decompiled/...)"]
        Files["#60;模块#62;/#60;Namespace#62;/#60;Type#62;.cs"]
        OutlineFiles["*_Outline/#60;模块#62;/..."]
        Manifest["reference.json"]
    end

    Installer["AgentInstaller<br/>安装技能 MD + 注册 MCP"]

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
    GUI -- "安装到 AI 智能体" --> Installer
    CLI -- "agent install" --> Installer
    Installer -.-> Claude & Agy & Gemini
```

---

## 2. Unity 后端判别 ([`UnityBackendDetector.cs`](../ModdingSupportTool/Core/Detection/UnityBackendDetector.cs))

```mermaid
flowchart TD
    Start["输入路径（文件或文件夹）"] --> CheckPath{"是否为单个文件？"}

    CheckPath -- "DLL" --> CheckParent["路径是否包含 Il2CppAssemblies？<br/>否则委托给上级目录（Game_Data、游戏根目录）"]
    CheckPath -- "文件夹" --> ScanDir["目录分析"]
    CheckParent --> ScanDir

    ScanDir --> Check1{"MelonLoader/Il2CppAssemblies?"}
    Check1 -- Yes --> Il2CppFound["确认 Il2Cpp<br/>（直接转储该文件夹）"]
    Check1 -- No --> Check2{"*_Data/il2cpp_data/Metadata/<br/>global-metadata.dat?"}
    Check2 -- Yes --> Il2CppFound2["确认 Il2Cpp<br/>（修正为 MelonLoader/Il2CppAssemblies）"]
    Check2 -- No --> Check3{"GameAssembly.dll +<br/>UnityPlayer.dll?"}
    Check3 -- Yes --> Il2CppFound2
    Check3 -- No --> Check4{"*_Data/Managed/<br/>Assembly-CSharp.dll?"}
    Check4 -- Yes --> MonoFound["确认 Mono<br/>（ilspycmd，修正为 Managed）"]
    Check4 -- No --> Check5{"MonoBleedingEdge?"}
    Check5 -- Yes --> MonoFound
    Check5 -- No --> Unknown["Unknown<br/>（工具包：若为 Unreal 则提示 UE4SS）"]
```

- 游戏根目录扫描在最大深度 8、**最多 4,000 个文件夹**处停止，并支持通过 `CancellationToken` 取消。
- GUI 会在路径输入停止 300ms 防抖后于后台执行判别。

---

## 3. Il2Cpp：内置 SignatureDumper 流水线 ([`BuiltinSignatureDumper.cs`](../ModdingSupportTool/Core/BuiltinSignatureDumper.cs))

```mermaid
flowchart LR
    A["Il2CppAssemblies/<br/>Assembly-CSharp.dll"] --> B["以 LoadFromStream 加载到<br/>可回收 ALC<br/>（不锁定文件）"]
    B --> C["解析依赖<br/>net6 → net472 → net35 → SupportModules<br/>（按名称缓存）"]
    C --> D["GetTypes()<br/>排除 MethodInfoStoreGeneric_*"]
    D --> E["按类型并行分析<br/>排除 NativeField/MethodInfoPtr_*,<br/>IntPtr 构造函数"]
    E --> F["生成 using · 名称冲突时<br/>附加命名空间"]
    F --> G["顺序确定路径 →<br/>并行写入"]
    G --> H["#60;模块#62;/#60;Namespace#62;/#60;Type#62;.cs<br/>+ reference.json"]
    G -. "FileWritten 回调" .-> I["内存索引 (MCP)"]
```

- Il2CppInterop 程序集将所有成员都公开为 `public`，因此无法得知原本的访问修饰符。
- 名称冲突判定以执行转储的 .NET 运行时基础库为准。因此应用（.NET 10）与独立 SignatureDumper（.NET 8）的输出在极少数情况下可能略有差异（同一运行时下完全一致）。
- 转储前会清空 `<输出>/<模块>` 文件夹，以免游戏更新后已移除类型的旧文件残留。

---

## 4. Mono：ilspycmd + AI 大纲

```mermaid
flowchart LR
    A["*_Data/Managed/<br/>Assembly-CSharp.dll"] --> B["ilspycmd -p --nested-directories<br/>（先清空输出文件夹）"]
    B --> C["#60;模块#62;/ 完整源码 + .csproj"]
    C --> D["RoslynOutliner<br/>（文件并行，方法体 → ;)"]
    D --> E["*_Outline/#60;模块#62;/ 大纲"]
    C & E --> F["reference.json<br/>(hasMethodBodies: true)"]
```

- `ilspycmd` 的标准输出/错误输出会异步流式写入日志，取消时会终止整个进程树。
- 参数通过 `ProcessStartInfo.ArgumentList` 传递，包含空格或引号的路径也能安全处理。

---

## 5. 智能体 ↔ MCP 服务器交互流程

```mermaid
sequenceDiagram
    participant A as AI 智能体
    participant S as ModdingSupportTool.exe mcp
    participant G as 游戏文件夹
    A->>S: initialize (protocolVersion)
    S-->>A: serverInfo, tools capability, instructions
    A->>S: tools/call detect_unity_backend(path)
    S->>G: 判别 (Il2CppAssemblies, app.info)
    S-->>A: Il2Cpp · MelonLoader 已安装 · 转储输入/引擎
    A->>S: tools/call dump_game_reference (progressToken)
    S-->>A: notifications/progress ...
    S-->>A: 输出文件夹 · 索引摘要（记住为默认参考资料）
    A->>S: search_reference / read_reference_type
    S-->>A: 单行签名 + 文件:行 / 声明代码
    A->>S: generate_harmony_patch · generate_melon_mod_project
    S-->>A: 补丁代码 · .csproj + Core.cs
    Note over A: dotnet build →（用户确认后）复制到 Mods → 检查 Latest.log
```

---

## 6. 智能体安装流程 ([`AgentInstaller.cs`](../ModdingSupportTool/Agent/AgentInstaller.cs))

```mermaid
flowchart TD
    Cmd["agent install / GUI 按钮"] --> Src{"技能来源"}
    Src -- "默认" --> Emb["exe 内置资源<br/>(agent/skills/**)"]
    Src -- "--source github / URL" --> Http["HTTP 下载"]
    Src -- "--source #60;文件夹#62;" --> Dir["本地文件夹"]
    Emb & Http & Dir --> Clients["目标智能体<br/>（指定或自动检测）"]
    Clients --> Skill["向技能文件夹写入 SKILL.md + references<br/>标记(.modding-support-tool.json) + local-install.md"]
    Clients --> Mcp{"注册 MCP"}
    Mcp -- "Claude 用户" --> ClaudeCli["claude mcp add --scope user"]
    Mcp -- "Gemini 用户" --> GeminiCli["gemini mcp add --scope user"]
    Mcp -- "Antigravity / 项目" --> Merge["JSON 合并<br/>（保留其他键 · 备份 · 原子替换）"]
```
