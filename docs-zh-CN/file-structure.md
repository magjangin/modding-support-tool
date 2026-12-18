[한국어](../docs/file-structure.md) · [English](../docs-en/file-structure.md) · [日本語](../docs-ja/file-structure.md) · [简体中文](../docs-zh-CN/file-structure.md)

> 本文档为韩语原版的翻译。

# 文件夹与文件结构 (Directory & File Architecture)

本文档按职责整理了项目中的各个文件夹与文件。工作原理请见 [core-logic.md](core-logic.md)，架构图请见 [architecture.md](architecture.md)。

---

## 📁 1. 根目录 (`/`)

| 文件 / 文件夹 | 作用 |
| :--- | :--- |
| [`ModdingSupportTool.slnx`](../ModdingSupportTool.slnx) | Visual Studio 2022 v17.10+ XML 解决方案文件。`AppPaths` 也将其用作查找仓库根目录的标记。 |
| [`run_dump.bat`](../run_dump.bat) | 拖放 / 双击转储脚本。若 exe 不存在，会先执行 `publish.bat`。 |
| [`publish.bat`](../publish.bat) | 发布 `Publish/ModdingSupportTool.exe` 单文件（win-x64，framework-dependent）。 |
| [`.claude-plugin/marketplace.json`](../.claude-plugin/marketplace.json) | Claude Code 插件市场配置，指向 `agent/` 插件。 |
| [`agent/`](../agent) | AI 智能体插件（见下方第 2 章）。 |
| [`docs/`](../docs) | 文档。 |
| [`ModdingSupportTool/`](../ModdingSupportTool) | C# 应用程序。 |
| `Publish/`, `Decompiled/` | 发布产物与默认转储输出（已忽略于 Git）。 |
| [`tests/ModdingSupportTool.SelfTests/`](../tests/ModdingSupportTool.SelfTests) | 无需外部包即可运行的自检（`dotnet run --project tests/ModdingSupportTool.SelfTests`，失败时退出码为 1）。检查 CLI 选项解析、ISIL 文件夹判定、参考资料索引、智能体安装（临时主目录）MCP 响应与批处理检查、`reference.json` 写入以及转储目标名称检查。 |

---

## 📁 2. 智能体插件 (`agent/`)

技能 MD 的**单一数据源**。可直接作为 Claude Code · Antigravity 插件安装；构建时 `agent/skills/**` 会嵌入到 exe 中，供 `agent install` 写入各智能体的技能文件夹。

| 文件 | 作用 |
| :--- | :--- |
| [`.claude-plugin/plugin.json`](../agent-zh-CN/.claude-plugin/plugin.json) | Claude Code 插件清单 |
| [`plugin.json`](../agent-zh-CN/plugin.json) | Antigravity 插件清单 (`agy plugin install`) |
| [`README.md`](../agent-zh-CN/README.md) | 插件安装说明 |
| [`skills/melonloader-mod-reference/SKILL.md`](../agent-zh-CN/skills/melonloader-mod-reference/SKILL.md) | 技能正文：范围确认 → 判别 → 转储 → 搜索 → 项目/补丁 → 构建步骤 |
| `references/workflow.md` | MCP 工具与 CLI 命令详情、输出文件夹结构、验证日志 |
| `references/scope.md` | 本工具的适用范围与其他工具（UE4SS、Ghidra 等）说明 |
| `references/harmony-patterns.md` | HarmonyX 模式、注入参数、Il2Cpp 差异、常见错误排查 |
| `references/il2cpp-interop.md` | Il2Cpp 命名规则、类型转换、集合、委托、组件注入 |
| `references/project-setup.md` | MelonMod 生命周期、配置与日志、`.csproj` 要点、构建问题 |
| （安装时生成）`references/local-install.md` | exe 路径、MCP 名称、替代 CLI 命令 |

---

## 📁 3. 应用程序 (`ModdingSupportTool/`)

### 根目录文件
- [`ModdingSupportTool.csproj`](../ModdingSupportTool/ModdingSupportTool.csproj) — `net10.0`、`WinExe`，版本 1.2.0。Avalonia 12、CommunityToolkit.Mvvm、Microsoft.CodeAnalysis.CSharp。嵌入资源：转储器核心源码（`Export/SignatureDumper.cs`）、技能文件（`agent/skills/**`）。
- [`Program.cs`](../ModdingSupportTool/Program.cs) — 无参数 → GUI，`mcp` → MCP 服务器（不附加控制台），其余 → CLI。仅在输出未被重定向时附加到控制台。
- `App.axaml(.cs)`, `ViewLocator.cs`, `app.manifest` — Avalonia 应用生命周期、视图映射、DPI 清单。

### 📂 `Agent/` (AI 智能体集成)
- [`ModdingToolkit.cs`](../ModdingSupportTool/Agent/ModdingToolkit.cs) — MCP 工具与 CLI 子命令共用的功能（判别、转储、概览、搜索、读取声明、补丁、模板）、参考资料文件夹解析、超范围（Unreal 等）指引。
- [`AgentInstaller.cs`](../ModdingSupportTool/Agent/AgentInstaller.cs) — 技能安装（内置 / URL / 本地文件夹来源）、MCP 注册（官方 CLI 或 JSON 合并）、卸载、状态查看。
- [`Mcp/McpServer.cs`](../ModdingSupportTool/Agent/Mcp/McpServer.cs) — stdio JSON-RPC 2.0 MCP 服务器（协议协商、并发处理、取消、进度通知）。
- [`Mcp/McpTools.cs`](../ModdingSupportTool/Agent/Mcp/McpTools.cs) — 11 个工具（后端判别、转储、概览、搜索、读取声明、Harmony 补丁、闭包地址、模组模板、ISIL 转储、ISIL 方法逻辑、ISIL 高速搜索）的名称、说明、输入 Schema 与处理程序。

### 📂 `Cli/`
- [`CliRunner.cs`](../ModdingSupportTool/Cli/CliRunner.cs) — 子命令（`dump`, `outline`, `detect`, `refs`, `search`, `type`, `patch`, `closures`, `template`, `mcp`, `agent`）与旧参数格式处理、用法说明、退出码。
- [`CliArgs.cs`](../ModdingSupportTool/Cli/CliArgs.cs) — 位置参数、选项、标志解析器（`-i/-o/-t` 别名）。

### 📂 `Core/`
- [`AppPaths.cs`](../ModdingSupportTool/Core/AppPaths.cs) — 版本、exe 路径、仓库根目录、默认输出文件夹、MCP 服务器名称。
- [`BuiltinSignatureDumper.cs`](../ModdingSupportTool/Core/BuiltinSignatureDumper.cs) — 反射签名转储器（应用与独立项目共用源码，兼容 net472）。流式加载、依赖缓存、省略 Il2CppInterop 成员、并行分析与写入。
- [`SignatureDumperExporter.cs`](../ModdingSupportTool/Core/SignatureDumperExporter.cs) — 从资源中提取上述文件并导出为独立项目。
- [`RoslynOutliner.cs`](../ModdingSupportTool/Core/RoslynOutliner.cs) — 去掉方法/访问器主体的 AI 大纲生成器（并行）。
- [`TextCut.cs`](../ModdingSupportTool/Core/TextCut.cs) — 不破坏代理对的字符数截断（`max_chars` 共用）。
- `Detection/`
  - [`UnityBackend.cs`](../ModdingSupportTool/Core/Detection/UnityBackend.cs) — `Unknown`, `Mono`, `Il2Cpp`
  - [`UnityBackendDetector.cs`](../ModdingSupportTool/Core/Detection/UnityBackendDetector.cs) — 基于文件结构的判别（扫描上限与取消）
  - [`GameLocator.cs`](../ModdingSupportTool/Core/Detection/GameLocator.cs) — 游戏根目录、`*_Data`、MelonLoader 文件夹、`app.info` 公司名与产品名
- `Reference/`
  - [`ReferenceManifest.cs`](../ModdingSupportTool/Core/Reference/ReferenceManifest.cs) — 读写 `reference.json`
  - [`ReferenceIndex.cs`](../ModdingSupportTool/Core/Reference/ReferenceIndex.cs) — Roslyn 索引、搜索评分、类型节点查找
  - [`HarmonyPatchGenerator.cs`](../ModdingSupportTool/Core/Reference/HarmonyPatchGenerator.cs) — 基于实际签名生成 HarmonyX 补丁，以及 lambda、闭包、协程（`MoveNext`）和 `NativeHook` 专用补丁生成
  - [`ClosureInspector.cs`](../ModdingSupportTool/Core/Reference/ClosureInspector.cs) — 从 Mono（`Managed` IL 摘要）和 Il2Cpp DummyDll（Cpp2IL/Il2CppDumper、ISIL 摘要）查询 lambda、闭包、协程的 RVA、ICF 共享地址和 Interop 名称（`closures` / `inspect_closures`）
  - [`MonoIlSummarizer.cs`](../ModdingSupportTool/Core/Reference/MonoIlSummarizer.cs) — 从 Mono 程序集 IL 元数据单行摘要 lambda 与协程的调用、字符串、字段与 switch 分支
  - [`InteropTokenMap.cs`](../ModdingSupportTool/Core/Reference/InteropTokenMap.cs) — 从 Il2CppAssemblies 静态构造函数 IL 将原始方法 token 映射为实际 Interop 方法名（支持本地函数的 `Method_…` 重命名）
  - [`MelonModTemplate.cs`](../ModdingSupportTool/Core/Reference/MelonModTemplate.cs) — 生成 MelonLoader 模组 `.csproj` + `Core.cs`
- `Isil/` (Cpp2IL ISIL 方法体 — `dump-isil` / `isil` / `search-isil`)
  - [`IsilLocator.cs`](../ModdingSupportTool/Core/Isil/IsilLocator.cs) — 查找 `Cpp2IL.exe` 与 ISIL 转储文件夹（含 `IsilDump/IsilDump` 嵌套）
  - [`IsilDumper.cs`](../ModdingSupportTool/Core/Isil/IsilDumper.cs) — 运行 Cpp2IL `--output-as isil`（以退出码判定是否成功）
  - [`IsilFileIndex.cs`](../ModdingSupportTool/Core/Isil/IsilFileIndex.cs) — 索引 ISIL `.txt` 文件列表（按搜索优先级排序、按文件夹缓存）
  - [`IsilTextMatcher.cs`](../ModdingSupportTool/Core/Isil/IsilTextMatcher.cs) — 直接在 UTF-8 字节中查找 ASCII 搜索词的高速预过滤器
  - [`IsilInspector.cs`](../ModdingSupportTool/Core/Isil/IsilInspector.cs) — 查找类型文件、解析方法体、关联字段偏移、保序并行搜索

### 📂 `Services/`
- [`DumpService.cs`](../ModdingSupportTool/Services/DumpService.cs) — 转储计划（`Plan`）、目标 DLL 确定、运行 SignatureDumper/ilspycmd、生成大纲、写入 `reference.json`、传递已写入内容（`CaptureWrittenSources`）。
- [`PresetService.cs`](../ModdingSupportTool/Services/PresetService.cs) — 节奏游戏路径预设（GUI 按钮与 `--cli` 默认路径共用同一列表）。
- [`IFilePickerService.cs`](../ModdingSupportTool/Services/IFilePickerService.cs) / [`FilePickerService.cs`](../ModdingSupportTool/Services/FilePickerService.cs) — Avalonia 文件/文件夹选择抽象。
- [`ClipboardService.cs`](../ModdingSupportTool/Services/ClipboardService.cs) — 主窗口剪贴板抽象（`IClipboardService`，复制 MCP 命令和日志）。

### 📂 `Models/`
- [`DumpEngineType.cs`](../ModdingSupportTool/Models/DumpEngineType.cs) — `SignatureDumper`, `IlSpyCmd`。

### 📂 `ViewModels/` · `Views/`
- [`MainViewModel.cs`](../ModdingSupportTool/ViewModels/MainViewModel.cs) — 防抖后台判别、日志批量刷新、预设项、转储/取消/导出/智能体安装命令。
- [`MainWindow.axaml`](../ModdingSupportTool/Views/MainWindow.axaml) — 头部/引擎选择、输入/预设、输出/选项、AI 智能体集成、执行控制、日志。
- [`MainWindow.axaml.cs`](../ModdingSupportTool/Views/MainWindow.axaml.cs) — 有新日志时自动滚动到底部。
  只有停在最底部时才跟随，向上滚动阅读时保持位置。
  把拖到窗口上的文件夹或 DLL 交给 `MainViewModel.AcceptDroppedPath` 作为输入路径。

### 📂 `Assets/`
- `app-icon.ico` / `app-icon.png` — 应用图标。`avalonia-logo.ico` — 用于向后兼容的同一图标。

---

## 📁 4. 输出文件夹 (`Decompiled/`)

```
Decompiled/                         # GUI/CLI 默认输出（智能体转储为 Decompiled/<游戏名>/）
├── reference.json                  # 游戏、后端与模块信息
├── Assembly-CSharp/<Namespace>/<Type>.cs
└── Assembly-CSharp-firstpass/...
Decompiled_Outline/                 # 仅 Mono (ilspycmd)：去掉方法体的大纲
```
