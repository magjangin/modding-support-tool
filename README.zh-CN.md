[한국어](README.md) · [English](README.en.md) · [日本語](README.ja.md) · [简体中文](README.zh-CN.md)

> 本文是韩文 README 的翻译。

# Modding Support Tool (Assembly C# Dumper)

<p align="center">
  <img src="ModdingSupportTool/Assets/app-icon.png" alt="Logo" width="128" height="128" />
</p>

<p align="center">
  <strong>在制作要通过 MelonLoader 注入的模组 DLL 时，为 AI 智能体（和人）生成可供参考的 C# 参考资料的工具</strong><br/>
  自动判别 Unity（Mono/Il2Cpp）游戏的程序集，将其转储为 C# 源码或签名骨架，并通过 MCP 服务器和智能体技能连接到 Claude Code · Antigravity · Gemini CLI。
</p>

<p align="center">
  <a href="https://dotnet.microsoft.com/"><img src="https://img.shields.io/badge/.NET-10.0-512BD4?logo=dotnet&logoColor=white" alt=".NET 10" /></a>
  <a href="https://avaloniaui.net/"><img src="https://img.shields.io/badge/UI-Avalonia%2012.2.2-8A2BE2?logo=avalonia&logoColor=white" alt="Avalonia UI 12.2.2" /></a>
  <img src="https://img.shields.io/badge/Version-v0.1.11-2EA44F" alt="Version v0.1.11" />
  <img src="https://img.shields.io/badge/Platform-Windows%20x64-0078D6?logo=windows&logoColor=white" alt="Windows" />
  <img src="https://img.shields.io/badge/AI-MCP%20%2B%20Agent%20Skills-D97757" alt="MCP + Agent Skills" />
</p>

---

## 🎯 本工具的适用范围（请先阅读）

| ✅ 能做的事 | ❌ 不做的事 → 应使用的工具 |
| :--- | :--- |
| 生成制作**通过 MelonLoader 注入的模组 DLL** 时参考用的 C# 参考资料 | Unreal Engine（UE4/UE5）游戏的模组制作、SDK 转储 → **UE4SS** |
| Unity **Mono** 游戏：ilspycmd 完整反编译 + 去掉方法体的 AI 大纲 | 分析 Il2Cpp 方法体（原生逻辑）→ Cpp2IL、Il2CppDumper + Ghidra/IDA |
| Unity **Il2Cpp** 游戏：MelonLoader `Il2CppAssemblies` 的签名骨架 | 原生 C/C++ 二进制的逆向工程 → Ghidra、IDA、x64dbg |
| 参考资料搜索、声明查询、生成 Harmony 补丁和模组项目（.csproj） | 内存数值搜索 → Cheat Engine / 资源提取 → AssetRipper、UABEA |

它不是修改游戏文件的工具，而是让智能体**不靠猜测、而是确认“要用什么签名去补丁哪个类的哪个方法”**的工具。

---

## 🤖 AI 智能体集成（MCP + 技能）

只需一条命令，即可把技能文档（MD）安装到各智能体的技能文件夹，并将本 exe 注册为 MCP 服务器。

```powershell
.\Publish\ModdingSupportTool.exe agent install                        # 本机检测到的所有智能体（用户全局）
.\Publish\ModdingSupportTool.exe agent install --client claude        # 仅 Claude Code
.\Publish\ModdingSupportTool.exe agent install --client antigravity   # 仅 Antigravity（agy）
.\Publish\ModdingSupportTool.exe agent install --source github        # 从 GitHub 下载最新的技能 MD 并安装
.\Publish\ModdingSupportTool.exe agent status                         # 安装状态
```

在 GUI 中，**[🤖 AI 에이전트에 설치]**（“安装到 AI 智能体”）按钮的作用相同。

| 智能体 | 技能安装位置（用户 / 项目） | MCP 注册 |
| :--- | :--- | :--- |
| Claude Code | `~/.claude/skills/` / `.claude/skills/` | `claude mcp add --scope user` / `.mcp.json` |
| Antigravity (agy) | `~/.gemini/config/skills/` / `.agents/skills/` | `~/.gemini/config/mcp_config.json` |
| Gemini CLI 等（Agent Skills 标准） | `~/.agents/skills/` / `.agents/skills/` | `gemini mcp add --scope user` / `.gemini/settings.json` |

MCP 服务器（`ModdingSupportTool.exe mcp`）提供的工具：

| 工具 | 作用 |
| :--- | :--- |
| `detect_unity_backend` | 判别 Mono/Il2Cpp，检查 MelonLoader 和 Il2CppAssemblies 是否就绪；若非 Unity 游戏，则提示使用 UE4SS 等 |
| `dump_game_reference` | 将游戏程序集转储为参考资料并建立索引 |
| `describe_reference` | 参考资料概览（游戏、模块、命名空间） |
| `search_reference` | 搜索类型、方法、属性、字段名称（`Type.Member`、通配符） |
| `read_reference_type` | 读取类型声明 / 单个成员（Mono 包含方法体） |
| `generate_harmony_patch` | 按实际签名生成 HarmonyX Prefix/Postfix |
| `inspect_closures` | （Il2Cpp，Hook 挂不上时）lambda、闭包、协程的 RVA，共享地址（ICF），Interop 名称 |
| `generate_melon_mod_project` | 生成已填好游戏路径的 MelonLoader 模组 `.csproj` + `Core.cs` |
| `dump_game_isil` | 用 Cpp2IL 生成 Il2Cpp 游戏全部方法体的 ISIL 转储（`<游戏>/IsilDump/`） |
| `inspect_isil_method` | 查询特定类型的方法逻辑（ISIL 字节码分支/赋值）和虚拟字段偏移 |
| `search_isil` | 在整个 ISIL 转储文件中高速搜索字符串（基于 Span 的无分配扫描） |

本仓库本身同时也是 **Claude Code 插件市场**和 **Antigravity 插件**（[`agent-zh-CN/`](agent-zh-CN/README.md)）。

```text
/plugin marketplace add magjangin/modding-support-tool      (Claude Code)
agy plugin install <仓库>/agent                              (Antigravity)
```

---

## ✨ 核心功能

- 🔍 **自动判别后端** — 无论传入游戏根目录、`*_Data`、`Managed`、`MelonLoader/Il2CppAssemblies` 还是 DLL，都能判别 Mono/Il2Cpp 并修正转储输入文件夹。（采用后台和防抖处理，输入路径时 UI 不会卡住）
- ⚡ **内置 SignatureDumper（Il2Cpp）** — 以流的方式加载到可回收的 `AssemblyLoadContext` 中，分析时不会锁定 DLL，并行分析类型、并行写入。
  - 默认省略 Il2CppInterop 的内部管道成员（`NativeFieldInfoPtr_*`、`NativeMethodInfoPtr_*`、`IntPtr` 构造函数等）→ **输出减少 57%**（Muse Dash（喵斯快跑）10.1MB → 4.3MB）
  - 按命名空间输出为 `Decompiled/<模块>/<Namespace>/<Type>.cs`，嵌套类型为 `<Outer>.<Inner>.cs`，重名的按命名空间区分
- 🧩 **Roslyn AI 大纲（Mono）** — 删去方法和访问器主体的 `_Outline` 文件夹。并行处理**快 3.3 倍**，字符数（近似 token 数）**减少约 69%**。
- 🗂️ **参考资料索引与搜索** — 用 Roslyn 为转储结果建立索引，可在几十毫秒内搜索数万个成员。转储完成后直接用内存中的内容建立索引。
- 🛠️ **生成 Harmony 补丁和模组项目** — 处理重载、ref/out、static、属性、构造函数和非公开类型，并生成按实际 MelonLoader/游戏 DLL 路径构建的 `.csproj`。
- 🎨 **Avalonia 深色主题 GUI** — 预设按钮（路径不存在时禁用）、实时日志（每 100ms 批量刷新、自动滚动）、取消任务。
- 📦 **导出独立的 SignatureDumper** — 用与应用**相同的源文件**生成 `net472;net8.0` 控制台项目。

---

## 🚀 快速开始

### 1) 发布构建
```powershell
.\publish.bat      # Publish\ModdingSupportTool.exe（framework-dependent，需要 .NET 10 运行时）
```

### 2) GUI
```powershell
dotnet run --project ModdingSupportTool     # 或运行 Publish\ModdingSupportTool.exe
```
选择路径后会自动选定引擎，按下 **[덤프 시작]**（“开始转储”）后，结果和 `reference.json` 会生成在 `Decompiled/` 中。

### 3) 拖放
将游戏文件夹或 DLL 拖放到 [`run_dump.bat`](run_dump.bat) 上。

### 4) CLI
```powershell
.\Publish\ModdingSupportTool.exe dump "D:\Games\MyGame" ".\Decompiled"       # 转储（也支持旧格式 -i/-o/-t、--cli）
.\Publish\ModdingSupportTool.exe search "PlayerController" --ref ".\Decompiled"
.\Publish\ModdingSupportTool.exe patch "PlayerController" "TakeDamage" --ref ".\Decompiled"
.\Publish\ModdingSupportTool.exe closures "AchievementForSteam" "SetAchievementUnlock" --dummy "D:\Games\MyGame"
.\Publish\ModdingSupportTool.exe dump-isil "D:\Games\MyGame"                                # Cpp2IL ISIL 方法体转储
.\Publish\ModdingSupportTool.exe isil "StageBattleComponent" "GameStart" --isil "D:\Games\MyGame"  # ISIL 方法逻辑和字段偏移
.\Publish\ModdingSupportTool.exe search-isil "InvokeHideBms" --type "SpecialSongManager"    # ISIL 高速文本搜索
.\Publish\ModdingSupportTool.exe template "D:\Games\MyGame" "MyMod" --out "D:\Mods\MyMod"
.\Publish\ModdingSupportTool.exe help
```

---

## 📂 仓库结构

```
modding-support-tool/
├── .claude-plugin/marketplace.json   # Claude Code 插件市场（→ agent/）
├── agent/                            # 🤖 AI 智能体插件（技能 MD 原件，内置于 exe）
│   ├── .claude-plugin/plugin.json    #   Claude Code 插件清单
│   ├── plugin.json                   #   Antigravity 插件清单
│   └── skills/melonloader-mod-reference/   # SKILL.md + references/*.md
├── docs/                             # 📚 文档
├── ModdingSupportTool/               # 💻 C# 应用程序（.NET 10，Avalonia）
│   ├── Agent/                        #   MCP 服务器、智能体安装器、公共工具包
│   ├── Cli/                          #   子命令 CLI
│   ├── Core/                         #   判别、转储器、大纲生成器、参考资料索引/补丁/模板
│   ├── Services/ ViewModels/ Views/  #   转储服务、MVVM GUI
│   └── Program.cs                    #   GUI / CLI / MCP 入口点
├── run_dump.bat · publish.bat
└── ModdingSupportTool.slnx
```

---

## 📚 文档

- 🧠 [**核心逻辑（`docs-zh-CN/core-logic.md`）**](docs-zh-CN/core-logic.md) — 判别、转储、大纲、索引、补丁生成、MCP、安装器的工作原理和性能数据
- 🧾 [**代码片段（`docs-zh-CN/code-snippets.md`）**](docs-zh-CN/code-snippets.md) — CLI/MCP 使用示例、输出示例、生成的代码、内部实现的核心代码
- 📐 [架构（`docs-zh-CN/architecture.md`）](docs-zh-CN/architecture.md) — 结构图和流水线图
- 🎮 [使用方法（`docs-zh-CN/usage.md`）](docs-zh-CN/usage.md) — GUI、CLI、拖放、智能体集成
- 📁 [文件结构（`docs-zh-CN/file-structure.md`）](docs-zh-CN/file-structure.md) — 各文件夹和文件的作用

---

## 🛠️ 环境要求

- **.NET 10 SDK/运行时**（`publish.bat` 发布版为 framework-dependent，运行的电脑需要安装 .NET 10 运行时）
- **Windows 10/11 x64**
- Mono 反编译：`ilspycmd`（`dotnet tool install -g ilspycmd`）
- 构建模组（模板）：能够构建 Il2Cpp 的 `net6.0` 目标和 Mono 的 `net472`/`net35` 目标的 .NET SDK

```powershell
dotnet publish ModdingSupportTool/ModdingSupportTool.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o Publish
```
