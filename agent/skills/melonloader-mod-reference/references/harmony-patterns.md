[한국어](../../../../agent/skills/melonloader-mod-reference/references/harmony-patterns.md) · [English](../../../../agent-en/skills/melonloader-mod-reference/references/harmony-patterns.md) · [日本語](../../../../agent-ja/skills/melonloader-mod-reference/references/harmony-patterns.md) · [简体中文](../../../../agent-zh-CN/skills/melonloader-mod-reference/references/harmony-patterns.md)

# Harmony 패치 패턴 (MelonLoader = HarmonyX)

MelonLoader는 HarmonyX(`MelonLoader/net6|net35/0Harmony.dll`)를 쓰고, 모드 어셈블리 안의 `[HarmonyPatch]` 클래스를
**자동으로 적용**한다. 직접 적용하려면 `[assembly: HarmonyDontPatchAll]`을 붙이고 `HarmonyInstance.PatchAll()` 등을 호출한다.

`generate_harmony_patch`가 레퍼런스의 실제 시그니처로 아래 형태를 만들어 준다. 직접 쓸 때도 이름·타입은 레퍼런스에서 확인한다.

## 기본형

```csharp
using HarmonyLib;

[HarmonyPatch(typeof(ScoreManager), nameof(ScoreManager.AddScore))]
internal static class ScoreManager_AddScore_Patch
{
    // 원본 전에 실행. false를 반환하면 원본을 건너뛴다 (다른 Prefix·Postfix는 실행됨).
    private static bool Prefix(ScoreManager __instance, ref int amount)
    {
        amount *= 2;          // ref 로 받으면 인자를 바꿀 수 있다
        return true;
    }

    // 원본 후에 실행. __result로 반환값을 읽고 바꾼다.
    private static void Postfix(ScoreManager __instance, int amount, ref bool __result)
    {
        __result = true;
    }
}
```

## 주입 인자 이름 (이름으로 매칭된다)

| 인자 | 뜻 |
| :--- | :--- |
| `__instance` | 대상 인스턴스 (static 메서드엔 없음) |
| `__result` | 반환값. 바꾸려면 `ref` |
| `__state` | Prefix에서 `out T __state`로 만든 값을 Postfix에서 `T __state`로 받음 |
| 원래 파라미터 이름 | 같은 이름으로 받음. 바꾸려면 `ref` |
| `___필드명` (언더바 3개) | private 필드 주입 (**Mono만**, 바꾸려면 `ref`) |
| `__originalMethod` | 패치된 `MethodBase` |
| `__exception` | Finalizer에서 원본이 던진 예외 |

## 대상 지정이 까다로울 때

```csharp
// 오버로드: 인자 타입 배열로 고른다 (ref/out은 ArgumentType으로)
[HarmonyPatch(typeof(Note), nameof(Note.Judge), new[] { typeof(float), typeof(int) }, new[] { ArgumentType.Normal, ArgumentType.Ref })]

// 프로퍼티
[HarmonyPatch(typeof(Player), nameof(Player.Speed), MethodType.Getter)]
[HarmonyPatch(typeof(Player), nameof(Player.Speed), MethodType.Setter)]   // 새 값은 'value' 인자

// 생성자 (파라미터가 있으면 타입 배열 필수)
[HarmonyPatch(typeof(Player), MethodType.Constructor, new[] { typeof(string) })]

// private 메서드 (Mono): nameof 대신 문자열
[HarmonyPatch(typeof(Player), "UpdateInternal")]

// 접근할 수 없는 타입·제네릭 메서드: TargetMethod로 직접 반환
[HarmonyPatch]
internal static class Hidden_Patch
{
    private static MethodBase TargetMethod() =>
        AccessTools.Method(AccessTools.TypeByName("Game.Internal.Hidden"), "Run", new[] { typeof(int) });

    private static void Postfix(object __instance) { }
}

// 제네릭 메서드는 닫힌 형태만 패치 가능
private static MethodBase TargetMethod() =>
    AccessTools.Method(typeof(Pool), nameof(Pool.Get)).MakeGenericMethod(typeof(Bullet));
```

## 필드·메서드 리플렉션 (Mono)

```csharp
var field = AccessTools.Field(typeof(Player), "hp");
int hp = (int)field.GetValue(player);

int hp2 = Traverse.Create(player).Field("hp").GetValue<int>();
Traverse.Create(player).Method("Heal", 10).GetValue();
```

## 수동 패치

```csharp
public override void OnInitializeMelon()
{
    var original = AccessTools.Method(typeof(Player), nameof(Player.Die));
    var prefix = new HarmonyMethod(typeof(Core), nameof(BeforeDie));
    HarmonyInstance.Patch(original, prefix: prefix);
}

private static bool BeforeDie() => false; // 죽지 않게
```

## Il2Cpp에서 달라지는 점

- 패치는 Il2CppInterop가 네이티브 메서드에 연결한다. **Transpiler는 쓸 수 없다** (IL이 없음).
- 아주 짧아 컴파일러가 인라인한 메서드는 Prefix/Postfix가 호출되지 않을 수 있다 → 호출하는 쪽 메서드를 패치한다.
- 필드는 프로퍼티로 노출되므로 `___필드` 주입 대신 `__instance.필드명`을 읽고 쓴다.
- `__instance`, 파라미터는 Il2CppInterop 프록시 객체다. 하위 타입으로 바꿀 땐 `TryCast<T>()`를 쓴다 (C# `as`/`is` 대신).
- 매 프레임 호출되는 메서드(`Update` 등)에 무거운 패치를 걸면 네이티브↔관리 전환 비용으로 프레임이 떨어진다.

## 람다·클로저·코루틴·로컬 함수 패치 (2차 에스컬레이션)

처음에는 항상 깔끔한 일반 메서드 패치를 먼저 시도한다. 일반 메서드만으로는 본문(코루틴/async)이나 콜백(람다)이 안 잡힐 때만 사용자에게 안내한 뒤 `inspect_closures(type, method)` → `generate_harmony_patch(type, method)` 순서로 전환한다.

### Mono 람다/클로저 (`TargetMethod` + 업데이트 내성 동적 폴백)
- `<>c__DisplayClass12_0`, `<Start>b__0` 같은 이름은 C# 식별자로 쓸 수 없고, 게임 업데이트 시 번호가 밀릴 수 있다.
- `generate_harmony_patch`가 아래처럼 정확한 이름 조회 + 부모 메서드 접두사/파라미터 수 기반 동적 폴백을 함께 생성해 준다.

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

        // 업데이트로 컴파일러 번호가 밀렸을 때 동적 폴백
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

### 코루틴 / async (`MoveNext` + `__state`)
- 원래 코루틴/async 메서드를 패치하면 상태 머신 생성 시점만 잡힌다. 본문 실행은 상태 머신의 `MoveNext`를 패치한다.
- `Prefix`에서 진입 전 `<>1__state`(Il2Cpp는 `__instance.__1__state`)를 `out int __state`에 저장하고, `Postfix`에서 `__state` 값으로 특정 `yield`/`await` 직후를 분기한다.

### Il2Cpp 개명된 로컬 함수 / ICF / 미노출(`✗`)
- 로컬 함수(`<X>g__Local|5_0`)는 Il2CppInterop에서 `Method_Internal_..._PDM_0`으로 개명되므로 `inspect_closures`가 `Il2CppAssemblies에서 확인`으로 준 이름을 그대로 쓴다.
- `⚠ ICF` 경고가 뜬 메서드는 여러 메서드가 같은 네이티브 주소를 공유하므로 `__instance` 타입/호출 문맥을 반드시 거른다.
- `✗ Il2CppAssemblies에 없음`으로 나오면 Harmony 대신 `generate_harmony_patch`가 만들어 주는 `MelonLoader.NativeUtils.NativeHook<T>` + RVA 템플릿을 쓰거나, 상위 호출자를 패치한다.

## 자주 나는 오류

| 증상 | 원인 / 해결 |
| :--- | :--- |
| `HarmonyException: Patching exception ... Undefined target method` | 이름·오버로드가 틀림 → `search_reference`로 시그니처 확인, 인자 타입 배열 지정 |
| `Parameter "x" not found` | 패치 인자 이름이 원본과 다름 (이름으로 매칭됨) |
| Prefix가 호출되지 않음 (Il2Cpp) | 인라인된 메서드 → 상위 호출자 패치 |
| `InvalidCastException` (Il2Cpp) | C# 캐스트 대신 `obj.TryCast<T>()` / `Cast<T>()` |
