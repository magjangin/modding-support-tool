[한국어](../../../../agent/skills/melonloader-mod-reference/references/harmony-patterns.md) · [English](../../../../agent-en/skills/melonloader-mod-reference/references/harmony-patterns.md) · [日本語](../../../../agent-ja/skills/melonloader-mod-reference/references/harmony-patterns.md) · [简体中文](../../../../agent-zh-CN/skills/melonloader-mod-reference/references/harmony-patterns.md)

> 本文档为韩语原版的翻译。

# Harmony 补丁模式 (MelonLoader = HarmonyX)

MelonLoader 使用 HarmonyX（`MelonLoader/net6|net35/0Harmony.dll`），并**自动应用**模组程序集中的 `[HarmonyPatch]` 类。若需手动应用，可添加 `[assembly: HarmonyDontPatchAll]` 后调用 `HarmonyInstance.PatchAll()` 等。

`generate_harmony_patch` 会根据参考资料中的真实签名生成下列形式。手写时也应先在参考资料中确认名称和类型。

## 基本写法

```csharp
using HarmonyLib;

[HarmonyPatch(typeof(ScoreManager), nameof(ScoreManager.AddScore))]
internal static class ScoreManager_AddScore_Patch
{
    // 在原方法前执行。返回 false 会跳过原方法（其他 Prefix/Postfix 仍会执行）。
    private static bool Prefix(ScoreManager __instance, ref int amount)
    {
        amount *= 2;          // 以 ref 接收即可修改参数
        return true;
    }

    // 在原方法后执行。通过 __result 读取并修改返回值。
    private static void Postfix(ScoreManager __instance, int amount, ref bool __result)
    {
        __result = true;
    }
}
```

## 注入参数名（按名称匹配）

| 参数 | 含义 |
| :--- | :--- |
| `__instance` | 目标实例（static 方法中无此参数） |
| `__result` | 返回值。如需修改请加 `ref` |
| `__state` | 在 Prefix 中通过 `out T __state` 创建的值，在 Postfix 中以 `T __state` 接收 |
| 原参数名 | 按相同名称接收。如需修改请加 `ref` |
| `___字段名`（3 个下划线） | private 字段注入（**仅限 Mono**，如需修改请加 `ref`） |
| `__originalMethod` | 被补丁的 `MethodBase` |
| `__exception` | 在 Finalizer 中获取原方法抛出的异常 |

## 目标难以直接指定时

```csharp
// 重载：通过参数类型数组选择（ref/out 用 ArgumentType 指定）
[HarmonyPatch(typeof(Note), nameof(Note.Judge), new[] { typeof(float), typeof(int) }, new[] { ArgumentType.Normal, ArgumentType.Ref })]

// 属性
[HarmonyPatch(typeof(Player), nameof(Player.Speed), MethodType.Getter)]
[HarmonyPatch(typeof(Player), nameof(Player.Speed), MethodType.Setter)]   // 新值为 'value' 参数

// 构造函数（有参数时必须提供类型数组）
[HarmonyPatch(typeof(Player), MethodType.Constructor, new[] { typeof(string) })]

// private 方法 (Mono)：用字符串代替 nameof
[HarmonyPatch(typeof(Player), "UpdateInternal")]

// 不可访问的类型与泛型方法：通过 TargetMethod 直接返回
[HarmonyPatch]
internal static class Hidden_Patch
{
    private static MethodBase TargetMethod() =>
        AccessTools.Method(AccessTools.TypeByName("Game.Internal.Hidden"), "Run", new[] { typeof(int) });

    private static void Postfix(object __instance) { }
}

// 泛型方法只能补丁封闭形式
private static MethodBase TargetMethod() =>
    AccessTools.Method(typeof(Pool), nameof(Pool.Get)).MakeGenericMethod(typeof(Bullet));
```

## 字段与方法反射 (Mono)

```csharp
var field = AccessTools.Field(typeof(Player), "hp");
int hp = (int)field.GetValue(player);

int hp2 = Traverse.Create(player).Field("hp").GetValue<int>();
Traverse.Create(player).Method("Heal", 10).GetValue();
```

## 手动补丁

```csharp
public override void OnInitializeMelon()
{
    var original = AccessTools.Method(typeof(Player), nameof(Player.Die));
    var prefix = new HarmonyMethod(typeof(Core), nameof(BeforeDie));
    HarmonyInstance.Patch(original, prefix: prefix);
}

private static bool BeforeDie() => false; // 防止死亡
```

## Il2Cpp 中的差异

- 补丁由 Il2CppInterop 连接到原生方法。**无法使用 Transpiler**（没有 IL）。
- 极短且被编译器内联的方法可能不会触发 Prefix/Postfix → 改为补丁调用方方法。
- 字段会以属性形式暴露，因此改用读写 `__instance.字段名`，而不是 `___字段` 注入。
- `__instance` 和参数都是 Il2CppInterop 代理对象。向下转型时请使用 `TryCast<T>()`（代替 C# 的 `as`/`is`）。
- 在每帧调用的方法（`Update` 等）上挂较重的补丁会因原生↔托管切换开销导致掉帧。

## Lambda、闭包、协程与本地函数补丁（二阶段升级）

起初始终先尝试简洁的普通方法补丁。仅当普通方法无法捕获方法体（协程/async）或回调（lambda）时，向用户说明后切换为 `inspect_closures(type, method)` → `generate_harmony_patch(type, method)`。

### Mono Lambda / 闭包 (`TargetMethod` + 抗更新动态回退)
- `<>c__DisplayClass12_0`、`<Start>b__0` 这类名称不能作为 C# 标识符书写，而且游戏更新时编号可能偏移。
- `generate_harmony_patch` 会像下面这样同时生成精确名称查找与基于父方法前缀/参数个数的动态回退：

```csharp
[HarmonyPatch]
internal static class Foo_Start_Lambda_Patch
{
    private static MethodBase TargetMethod()
    {
        var owner = typeof(Foo);
        var nested = AccessTools.Inner(owner, "<>c__DisplayClass12_0");
        var exact = nested != null ? AccessTools.Method(nested, "<Start>b__0", Type.EmptyTypes) : null;
        if (exact != null) return exact;

        // 更新导致编译器编号偏移时的动态回退
        return owner.GetNestedTypes(AccessTools.all)
            .Where(x => x.Name.StartsWith("<>c", StringComparison.Ordinal))
            .SelectMany(x => x.GetMethods(AccessTools.allDeclared))
            .FirstOrDefault(m => m.Name.StartsWith("<Start>", StringComparison.Ordinal) && m.GetParameters().Length == 0);
    }

    private static void Postfix(object __instance)
    {
        var owner = Traverse.Create(__instance).Field("<>4__this").GetValue<Foo>();
    }
}
```

### 协程 / async (`MoveNext` + `__state`)
- 补丁原协程/async 方法只能捕获状态机创建时机。要捕获方法体执行，需补丁状态机的 `MoveNext`。
- 在 `Prefix` 中把进入前的 `<>1__state`（Il2Cpp 为 `__instance.__1__state`）存进 `out int __state`，然后在 `Postfix` 中按 `__state` 值分支处理特定 `yield`/`await` 之后的状态。

### Il2Cpp 重命名本地函数 / ICF / 未暴露 (`✗`)
- 本地函数（`<X>g__Local|5_0`）在 Il2CppInterop 中会被重命名为 `Method_Internal_..._PDM_0`，请直接使用 `inspect_closures` 在 `Il2CppAssemblies에서 확인`（已在 Il2CppAssemblies 中确认）下给出的名称。
- 带有 `⚠ ICF` 警告的方法表示多个方法共用同一原生地址，因此务必过滤 `__instance` 类型或调用上下文。
- 若显示 `✗ Il2CppAssemblies에 없음`（不在 Il2CppAssemblies 中），请改用 `generate_harmony_patch` 生成的 `MelonLoader.NativeUtils.NativeHook<T>` + RVA 模板，或者补丁上层调用方。

## 常见错误

| 症状 | 原因 / 解决方案 |
| :--- | :--- |
| `HarmonyException: Patching exception ... Undefined target method` | 名称或重载不对 → 用 `search_reference` 确认签名，并指定参数类型数组 |
| `Parameter "x" not found` | 补丁参数名与原方法不一致（按名称匹配） |
| Prefix 未被调用 (Il2Cpp) | 方法已被内联 → 补丁上层调用方 |
| `InvalidCastException` (Il2Cpp) | 用 `obj.TryCast<T>()` / `Cast<T>()` 代替 C# 强转 |
