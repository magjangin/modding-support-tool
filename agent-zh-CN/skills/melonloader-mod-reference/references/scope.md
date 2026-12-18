[한국어](../../../../agent/skills/melonloader-mod-reference/references/scope.md) · [English](../../../../agent-en/skills/melonloader-mod-reference/references/scope.md) · [日本語](../../../../agent-ja/skills/melonloader-mod-reference/references/scope.md) · [简体中文](../../../../agent-zh-CN/skills/melonloader-mod-reference/references/scope.md)

> 本文档为韩语原版的翻译。

# 本工具的适用范围

Modding Support Tool 是**在为 Unity 游戏制作通过 MelonLoader 注入的模组 DLL 时，为智能体生成可供参考的 C# 参考资料的工具**。
它会将游戏程序集的类型、字段、属性与方法签名（Mono 还包含方法体）转储为 C# 文件，并支持基于这些参考资料进行搜索、查询、生成 Harmony 补丁与生成模组项目。

## 能做的事

| 目标 | 结果 |
| :--- | :--- |
| Unity Mono 游戏 (`*_Data/Managed/Assembly-CSharp.dll`) | ilspycmd 完整反编译（含方法体） + 去掉方法体的 AI 大纲 |
| Unity Il2Cpp 游戏 (`GameAssembly.dll` + `global-metadata.dat`) | MelonLoader 生成的 `MelonLoader/Il2CppAssemblies` 的签名骨架 |
| 利用参考资料 | 名称搜索、读取类型/成员声明、HarmonyX 补丁代码、MelonLoader `.csproj` + `Core.cs` |

## 不做的事 → 改用其他工具

| 需求 | 应使用的工具 |
| :--- | :--- |
| Unreal Engine（UE4/UE5）游戏模组制作、SDK/头文件转储 | **UE4SS**（Lua/C++ 模组、Live View、CXX 头文件转储） |
| 读取 Il2Cpp 方法的真实逻辑（方法体） | Cpp2IL, Il2CppDumper + Ghidra / IDA（分析原生 `GameAssembly.dll`） |
| 原生 C/C++ 游戏、引擎二进制分析 | Ghidra, IDA, x64dbg |
| 查找运行时内存值 | Cheat Engine |
| 提取/修改纹理、网格、场景等资源 | AssetRipper, UABEA (Unity) |
| 渲染管线与着色器分析 | RenderDoc |
| BepInEx 插件 | 参考资料（转储/搜索）可直接共用，但模板和补丁指引以 MelonLoader 为准。 |
| Godot、GameMaker、RPG Maker 等其他引擎 | 各引擎专用工具 |

## 判别信号

- Unity：`<游戏>_Data` 文件夹、`UnityPlayer.dll`
  - Mono：`<游戏>_Data/Managed/Assembly-CSharp.dll`、`MonoBleedingEdge`
  - Il2Cpp：`GameAssembly.dll`、`<游戏>_Data/il2cpp_data/Metadata/global-metadata.dat`
- Unreal：`Engine` 文件夹、`<项目>/Content/Paks/*.pak`、`<项目>/Binaries/Win64/*-Win64-Shipping.exe`
- 若 `detect_unity_backend` 返回非 Unity，停止使用本技能并指引用户使用上表中的工具。
