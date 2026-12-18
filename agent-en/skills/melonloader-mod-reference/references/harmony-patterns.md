[한국어](../../../../agent/skills/melonloader-mod-reference/references/harmony-patterns.md) · [English](../../../../agent-en/skills/melonloader-mod-reference/references/harmony-patterns.md) · [日本語](../../../../agent-ja/skills/melonloader-mod-reference/references/harmony-patterns.md) · [简体中文](../../../../agent-zh-CN/skills/melonloader-mod-reference/references/harmony-patterns.md)

> This is a translation of the Korean document.

# Harmony Patch Patterns (MelonLoader = HarmonyX)

MelonLoader uses HarmonyX (`MelonLoader/net6|net35/0Harmony.dll`) and **automatically applies** `[HarmonyPatch]` classes in the mod assembly. To apply patches manually, add `[assembly: HarmonyDontPatchAll]` and call `HarmonyInstance.PatchAll()`, etc.

`generate_harmony_patch` generates the forms below from actual signatures in the reference. Even when writing manually, verify names and types in the reference.

## Basic Pattern

```csharp
using HarmonyLib;

[HarmonyPatch(typeof(ScoreManager), nameof(ScoreManager.AddScore))]
internal static class ScoreManager_AddScore_Patch
{
    // Runs before original. Returning false skips the original (other Prefixes/Postfixes still run).
    private static bool Prefix(ScoreManager __instance, ref int amount)
    {
        amount *= 2;          // Accepting by ref allows modifying the argument
        return true;
    }

    // Runs after original. Read or modify the return value via __result.
    private static void Postfix(ScoreManager __instance, int amount, ref bool __result)
    {
        __result = true;
    }
}
```

## Injected Parameter Names (Matched by Name)

| Parameter | Meaning |
| :--- | :--- |
| `__instance` | Target instance (omit for static methods) |
| `__result` | Return value; use `ref` to modify |
| `__state` | Value created as `out T __state` in Prefix and received as `T __state` in Postfix |
| Original parameter name | Received by matching name; use `ref` to modify |
| `___fieldName` (3 underscores) | Private field injection (**Mono only**; use `ref` to modify) |
| `__originalMethod` | Patched `MethodBase` |
| `__exception` | Exception thrown by original in a Finalizer |

## When Target Selection Is Tricky

```csharp
// Overloads: select with parameter type array (use ArgumentType for ref/out)
[HarmonyPatch(typeof(Note), nameof(Note.Judge), new[] { typeof(float), typeof(int) }, new[] { ArgumentType.Normal, ArgumentType.Ref })]

// Properties
[HarmonyPatch(typeof(Player), nameof(Player.Speed), MethodType.Getter)]
[HarmonyPatch(typeof(Player), nameof(Player.Speed), MethodType.Setter)]   // New value is 'value'

// Constructors (type array required if parameters exist)
[HarmonyPatch(typeof(Player), MethodType.Constructor, new[] { typeof(string) })]

// Private methods (Mono): string instead of nameof
[HarmonyPatch(typeof(Player), "UpdateInternal")]

// Inaccessible types & generic methods: return directly from TargetMethod
[HarmonyPatch]
internal static class Hidden_Patch
{
    private static MethodBase TargetMethod() =>
        AccessTools.Method(AccessTools.TypeByName("Game.Internal.Hidden"), "Run", new[] { typeof(int) });

    private static void Postfix(object __instance) { }
}

// Generic methods can only be patched in closed form
private static MethodBase TargetMethod() =>
    AccessTools.Method(typeof(Pool), nameof(Pool.Get)).MakeGenericMethod(typeof(Bullet));
```

## Field & Method Reflection (Mono)

```csharp
var field = AccessTools.Field(typeof(Player), "hp");
int hp = (int)field.GetValue(player);

int hp2 = Traverse.Create(player).Field("hp").GetValue<int>();
Traverse.Create(player).Method("Heal", 10).GetValue();
```

## Manual Patching

```csharp
public override void OnInitializeMelon()
{
    var original = AccessTools.Method(typeof(Player), nameof(Player.Die));
    var prefix = new HarmonyMethod(typeof(Core), nameof(BeforeDie));
    HarmonyInstance.Patch(original, prefix: prefix);
}

private static bool BeforeDie() => false; // Prevent dying
```

## Differences in Il2Cpp

- Patches are hooked onto native methods by Il2CppInterop. **Transpilers cannot be used** (no IL).
- Very short methods inlined by the compiler may never invoke Prefix/Postfix → patch the caller instead.
- Fields are exposed as properties, so read/write `__instance.FieldName` instead of `___field` injection.
- `__instance` and parameters are Il2CppInterop proxy objects. Cast to subtypes using `TryCast<T>()` (instead of C# `as`/`is`).
- Heavy patches on per-frame methods (e.g., `Update`) degrade FPS due to native↔managed transition overhead.

## Patching Lambdas, Closures, Coroutines, and Local Functions (2nd-Stage Escalation)

Always attempt a clean patch on a normal method first. Only when normal methods cannot capture the body (coroutine/async) or callback (lambda), inform the user and switch to `inspect_closures(type, method)` → `generate_harmony_patch(type, method)`.

### Mono Lambdas / Closures (`TargetMethod` + Update-Resilient Dynamic Fallback)
- Names like `<>c__DisplayClass12_0` and `<Start>b__0` are invalid C# identifiers, and compiler numbering can shift across game updates.
- `generate_harmony_patch` generates exact-name lookup together with a dynamic fallback based on the parent method prefix and parameter count:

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

        // Dynamic fallback if compiler numbering shifts on update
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

### Coroutines / async (`MoveNext` + `__state`)
- Patching the original coroutine/async method only catches state machine creation. To catch body execution, patch `MoveNext` on the state machine.
- In `Prefix`, save `<>1__state` (for Il2Cpp, `__instance.__1__state`) into `out int __state` before entry, and branch on `__state` in `Postfix` right after a specific `yield`/`await`.

### Il2Cpp Renamed Local Functions / ICF / Unexposed (`✗`)
- Local functions (`<X>g__Local|5_0`) are renamed to `Method_Internal_..._PDM_0` by Il2CppInterop, so use the exact name provided by `inspect_closures` (`Il2CppAssemblies에서 확인`).
- Methods flagged `⚠ ICF` share the same native address across multiple methods, so always filter by `__instance` type or call context.
- If reported as `✗ Il2CppAssemblies에 없음` (not in Il2CppAssemblies), use the `MelonLoader.NativeUtils.NativeHook<T>` + RVA template generated by `generate_harmony_patch`, or patch an upstream caller.

## Common Errors

| Symptom | Cause / Fix |
| :--- | :--- |
| `HarmonyException: Patching exception ... Undefined target method` | Wrong name or overload → verify signature with `search_reference`, specify parameter type array |
| `Parameter "x" not found` | Patch parameter name differs from original (matched by name) |
| Prefix is not called (Il2Cpp) | Inlined method → patch upstream caller |
| `InvalidCastException` (Il2Cpp) | Use `obj.TryCast<T>()` / `Cast<T>()` instead of C# casts |
