[한국어](../../../../agent/skills/melonloader-mod-reference/references/project-setup.md) · [English](../../../../agent-en/skills/melonloader-mod-reference/references/project-setup.md) · [日本語](../../../../agent-ja/skills/melonloader-mod-reference/references/project-setup.md) · [简体中文](../../../../agent-zh-CN/skills/melonloader-mod-reference/references/project-setup.md)

> 本文档为韩语原版的翻译。

# MelonLoader 模组项目

`generate_melon_mod_project`（CLI `template`）会检查游戏文件夹，并按如下结构生成 `<模组>.csproj` 与 `Core.cs`。

## Core.cs

```csharp
using MelonLoader;

[assembly: MelonInfo(typeof(MyFirstMod.Core), "MyFirstMod", "1.0.0", "me")]
[assembly: MelonGame("PeroPeroGames", "MuseDash")]   // <游戏>_Data/app.info 的第 1、2 行

namespace MyFirstMod
{
    public sealed class Core : MelonMod
    {
        public override void OnInitializeMelon() => LoggerInstance.Msg("MyFirstMod loaded");
    }
}
```

若 `MelonGame` 的公司名与游戏名和实际不一致，MelonLoader 会认为模组不适用于此游戏而不予加载。

## MelonMod 生命周期（常用）

| 方法 | 时机 |
| :--- | :--- |
| `OnInitializeMelon()` | 模组加载后立即调用（创建配置、手动补丁） |
| `OnLateInitializeMelon()` | 所有模组初始化完成、游戏首帧前后 |
| `OnSceneWasLoaded(int buildIndex, string sceneName)` | 场景加载后立即调用（查找并缓存对象） |
| `OnSceneWasInitialized(int buildIndex, string sceneName)` | 场景的 `Start` 执行完毕后 |
| `OnUpdate()` / `OnFixedUpdate()` / `OnLateUpdate()` | Unity 帧循环 |
| `OnGUI()` | IMGUI 绘制 |
| `OnDeinitializeMelon()` | 游戏退出 / 模组卸载 |

## 配置与日志

```csharp
private MelonPreferences_Category _category;
private MelonPreferences_Entry<bool> _enabled;

public override void OnInitializeMelon()
{
    _category = MelonPreferences.CreateCategory("MyFirstMod");
    _enabled = _category.CreateEntry("Enabled", true, "启用模组");   // 保存至 UserData/MelonPreferences.cfg
    LoggerInstance.Msg($"Enabled = {_enabled.Value}");
    LoggerInstance.Warning("警告");
    LoggerInstance.Error("错误");
}
```

## `.csproj` 要点

| 项目 | Il2Cpp | Mono |
| :--- | :--- | :--- |
| `TargetFramework` | `net6.0` | 当存在 `MelonLoader/net472` 时为 `net472`，否则为 `net35` |
| MelonLoader · Harmony | `MelonLoader/net6/MelonLoader.dll`, `0Harmony.dll` | `MelonLoader/net472\|net35/MelonLoader.dll`, `0Harmony.dll` |
| Il2CppInterop | `MelonLoader/net6/Il2CppInterop.Runtime.dll`, `Il2CppInterop.Common.dll` | — |
| 游戏 · Unity 程序集 | `MelonLoader/Il2CppAssemblies/Il2Cpp*.dll`, `UnityEngine*.dll`, `Unity.*.dll`, `Assembly-CSharp*.dll` | `<游戏>_Data/Managed/UnityEngine*.dll`, `Unity.*.dll`, `Assembly-CSharp*.dll` |

- 所有引用都设为 `Private="false"`：不要把游戏里已有的 DLL 复制到模组输出目录。
- Mono 不要引用 `mscorlib`、`System*`、`netstandard`（由目标框架提供，避免重复定义错误）。
- 只需修改 `GameDir` 属性即可迁移到另一台电脑的路径。
- 若 `CopyToMods` 为 `true`，构建后会自动复制到 `$(GameDir)\Mods`（默认 `false`，`dotnet build -p:CopyToMods=true`）。
- Mono 的 `TargetFramework` 应与 `MelonLoader/Latest.log` 中的 `Runtime Type` 保持一致。

## 构建问题排查

| 错误 | 解决方案 |
| :--- | :--- |
| `CS0246 未能找到类型或命名空间名` | 用 `search_reference "<类型>" --kind type` 查找命名空间 → 添加 `using`。若参考资料中没有，说明在别的 DLL 中 → 在转储 `targets` 中加上该 DLL |
| `CS0012 ... 在未引用的程序集中定义` | 缺少引用 → 在 `.csproj` 中添加对应 DLL 的 `Reference` |
| `NETSDK1138 net6.0 已不受支持` 警告 | 可忽略（MelonLoader Il2Cpp 运行时为 net6） |
| 游戏中出现 `TypeLoadException` | 游戏更新导致签名变化 → 重新转储后确认补丁目标 |
