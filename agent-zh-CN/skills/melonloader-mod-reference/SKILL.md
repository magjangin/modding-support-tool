---
name: melonloader-mod-reference
description: >-
  用于为 Unity 游戏（Mono/Il2Cpp）制作通过 MelonLoader 注入的模组 DLL 时的参考工作流。通过 Modding Support Tool
  （MCP 服务器 modding-support-tool 或 ModdingSupportTool.exe CLI）将游戏程序集转储为 C# 参考资料，
  搜索类型与方法，并使用真实签名生成 Harmony 补丁和模组项目（.csproj）。
  Use when the user wants to make or fix a MelonLoader mod, hook/patch a Unity game method, find a class or method in Assembly-CSharp,
  or asks about Il2Cpp/Mono game internals for modding. 不适用于 Unreal Engine 游戏（UE4SS）或原生二进制逆向工程。
---

[한국어](../../../agent/skills/melonloader-mod-reference/SKILL.md) · [English](../../../agent-en/skills/melonloader-mod-reference/SKILL.md) · [日本語](../../../agent-ja/skills/melonloader-mod-reference/SKILL.md) · [简体中文](../../../agent-zh-CN/skills/melonloader-mod-reference/SKILL.md)

> 本文档为韩语原版的翻译。

# MelonLoader 模组参考工作流

Modding Support Tool 用于生成**制作通过 MelonLoader 注入的模组 DLL 时供参考的 C# 参考资料**。
它不是直接修改游戏代码的工具，而是让智能体“不靠猜测、而是确认要以何种签名去补丁哪个类的哪个方法”的工具。

## 先确认适用范围

- 目标：Unity 游戏 + MelonLoader。同时支持 Mono（`*_Data/Managed/Assembly-CSharp.dll`）与 Il2Cpp（`GameAssembly.dll`）。
- 若超出范围，停止使用此技能并指引合适工具。详细对照表：[references/scope.md](references/scope.md)
  - Unreal Engine 游戏 → **UE4SS**（Lua/C++ 模组、SDK 头文件转储）
  - Il2Cpp 方法体（真实逻辑）、原生二进制 → Cpp2IL / Il2CppDumper + Ghidra·IDA
  - 运行时内存值 → Cheat Engine；资源 → AssetRipper / UABEA

## 工具使用方式

如果可见 MCP 工具（`modding-support-tool` 服务器），优先使用 MCP；不可见时使用同功能的 CLI。
可执行文件路径位于 [references/local-install.md](references/local-install.md)（安装时生成）。若该文件不存在，
请向用户询问 `ModdingSupportTool.exe` 的位置，或让用户运行 `ModdingSupportTool.exe agent install`。

| 步骤 | MCP 工具 | CLI |
| :--- | :--- | :--- |
| 判别后端 | `detect_unity_backend(path)` | `detect <路径>` |
| 转储参考资料 | `dump_game_reference(game_path)` | `dump <游戏文件夹> --out <输出>` |
| 概览 | `describe_reference()` | `refs --ref <输出>` |
| 搜索 | `search_reference(query, kind)` | `search <名称> --kind method --ref <输出>` |
| 读取声明/方法体 | `read_reference_type(type, member)` | `type <类型> --member <成员> --ref <输出>` |
| Harmony 补丁 | `generate_harmony_patch(type, method)` | `patch <类型> <方法> --ref <输出>` |
| Lambda/闭包/协程分析 (Mono/Il2Cpp) | `inspect_closures(type, method)` | `closures <类型> <方法> --dummy <游戏文件夹>` |
| ISIL 方法体转储 (Il2Cpp 逻辑) | `dump_game_isil(game_path)` | `dump-isil <游戏文件夹> [-o <输出>]` |
| 读取方法 ISIL 与偏移 | `inspect_isil_method(type, method)` | `isil <类型> [方法] [--isil <游戏文件夹>]` |
| ISIL 全局搜索（不区分大小写、非正则） | `search_isil(query, type_filter)` | `search-isil <搜索词> [--type <类型>] [--limit N]` |
| 模组项目 | `generate_melon_mod_project(game_path, mod_name, output_dir)` | `template <游戏文件夹> <模组名称> --out <文件夹>` |

CLI 命令示例与输出解读：[references/workflow.md](references/workflow.md)

## 操作步骤

1. **判别** — 使用 `detect_unity_backend` 查看后端、是否已安装 MelonLoader、是否已生成 `Il2CppAssemblies`。
   - 若未安装 MelonLoader，或虽为 Il2Cpp 但缺少 `MelonLoader/Il2CppAssemblies`：请用户安装 MelonLoader 并至少启动一次游戏。在此之前无法转储。
2. **转储** — `dump_game_reference(game_path=<游戏根目录>)`。输出文件夹会成为后续调用的默认参考资料。
   - Il2Cpp：只有签名骨架（无方法体）。Mono：完整源码 + 去掉方法体的 `_Outline`。
3. **初步探索（优先使用干净的基础转储）** — 不要通读或 grep 整个转储文件夹，应通过 `search_reference` 缩小范围。
   - `search_reference` 默认只返回排除编译器生成 lambda、闭包和状态机后的干净结果。**不要一开始就翻找 lambda，应先从普通方法入口点查起。**
   - 入口点候选：单例（`Instance`）、`*Manager`/`*Controller`、`MonoBehaviour` 的 `Awake/Start/Update`、UI 处理函数（`OnBtn*Click`）、事件（`On*`）。
   - 查看类型完整签名用 `read_reference_type(type)`，查看特定方法逻辑（Mono）用 `read_reference_type(type, member)`。
4. **项目** — 用 `generate_melon_mod_project(game_path, mod_name, output_dir)` 生成 `.csproj` 和 `Core.cs`。
   引用路径、TargetFramework 与 `MelonGame` 值会自动从游戏文件夹读取填充。说明：[references/project-setup.md](references/project-setup.md)
5. **先试常规补丁 → 必要时再升级到 Lambda/闭包** — 先用 `generate_harmony_patch(type, method)` 对普通方法尝试简洁补丁。
   模式与常见陷阱：[references/harmony-patterns.md](references/harmony-patterns.md)
   - 若为 Il2Cpp，务必阅读 [references/il2cpp-interop.md](references/il2cpp-interop.md)（类型转换、集合、委托、组件注入）。
   - **升级规则（重要）**：当普通方法补丁无法捕获目标位置（协程/async 方法体、按钮/DOTween/UniTask/LINQ 回调 lambda、本地函数、ICF 共享地址等），且 `read_reference_type`/`generate_harmony_patch` 显示 `[람다·클로저 에스컬레이션 힌트]`（lambda/闭包升级提示）判断需要 Hook lambda/闭包时：
     1. 先向用户说明：**“仅靠普通方法补丁无法捕获目标位置，需要 Hook lambda/闭包/协程。我将通过 `inspect_closures` 分析并改用 lambda 补丁。”**
     2. 调用 `inspect_closures(type, method)` 确认 Mono/Il2Cpp lambda、行为摘要（IL/ISIL）、捕获字段、ICF 以及实际的 Interop 重命名（`Method_Internal_..._0`）。
     3. 将确认到的 lambda、闭包或 `MoveNext` 名称原样传给 `generate_harmony_patch(type, method)` 生成专用补丁代码（Mono 为 `TargetMethod` + 抗更新动态回退 / Il2Cpp 为重命名名称、ICF 防护、`MoveNext` `__state` / Il2Cpp 未暴露时为 `NativeHook`）。
6. **构建** — 在模组项目文件夹执行 `dotnet build -c Release`。若出现未知类型错误，用 `search_reference` 查找命名空间并修正 `using`。
7. **部署/验证** — 复制到游戏 `Mods` 文件夹（`-p:CopyToMods=true`）或启动游戏必须在**用户确认后**执行。
   通过 `<游戏>/MelonLoader/Latest.log` 确认模组名称加载情况和异常信息。

## 规则

- 切勿凭空捏造参考资料中不存在的类名或方法名；写入前先用 `search_reference` 确认。
- Il2Cpp 转储中的命名空间（`Il2Cpp`、`Il2CppAssets.*` 等）和类型名称必须严格按参考资料原样使用。
- 不要修改游戏文件（`*_Data`、`GameAssembly.dll` 等）；模组只作为 DLL 部署到 `Mods` 文件夹。
- 不要将反编译的游戏代码整段复制进模组源码分发，只把需要改动的逻辑写成补丁。
