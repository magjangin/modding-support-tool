[한국어](../../../../agent/skills/melonloader-mod-reference/references/harmony-patterns.md) · [English](../../../../agent-en/skills/melonloader-mod-reference/references/harmony-patterns.md) · [日本語](../../../../agent-ja/skills/melonloader-mod-reference/references/harmony-patterns.md) · [简体中文](../../../../agent-zh-CN/skills/melonloader-mod-reference/references/harmony-patterns.md)

> このドキュメントは韓国語版の翻訳です。

# Harmony パッチパターン (MelonLoader = HarmonyX)

MelonLoader は HarmonyX（`MelonLoader/net6|net35/0Harmony.dll`）を使い、MOD アセンブリ内の `[HarmonyPatch]` クラスを
**自動で適用**する。手動で適用したい場合は `[assembly: HarmonyDontPatchAll]` を付け、`HarmonyInstance.PatchAll()` などを呼ぶ。

`generate_harmony_patch` がリファレンスの実シグネチャから以下の形を生成してくれる。手書きする際も名前・型はリファレンスで確認する。

## 基本形

```csharp
using HarmonyLib;

[HarmonyPatch(typeof(ScoreManager), nameof(ScoreManager.AddScore))]
internal static class ScoreManager_AddScore_Patch
{
    // 元の処理の前に実行。false を返すと元の処理をスキップする（他の Prefix・Postfix は実行される）。
    private static bool Prefix(ScoreManager __instance, ref int amount)
    {
        amount *= 2;          // ref で受け取ると引数を書き換えられる
        return true;
    }

    // 元の処理の後に実行。__result で戻り値を読んで書き換える。
    private static void Postfix(ScoreManager __instance, int amount, ref bool __result)
    {
        __result = true;
    }
}
```

## 注入引数の名前（名前で一致する）

| 引数 | 意味 |
| :--- | :--- |
| `__instance` | 対象インスタンス（static メソッドにはない） |
| `__result` | 戻り値。書き換えるなら `ref` |
| `__state` | Prefix で `out T __state` として作った値を Postfix で `T __state` として受け取る |
| 元のパラメーター名 | 同名で受け取る。書き換えるなら `ref` |
| `___フィールド名`（アンダースコア 3 つ） | private フィールド注入（**Mono のみ**、書き換えるなら `ref`） |
| `__originalMethod` | パッチされた `MethodBase` |
| `__exception` | Finalizer で元の処理が投げた例外 |

## 対象指定が難しいとき

```csharp
// オーバーロード: 引数型配列で選ぶ（ref/out は ArgumentType で指定）
[HarmonyPatch(typeof(Note), nameof(Note.Judge), new[] { typeof(float), typeof(int) }, new[] { ArgumentType.Normal, ArgumentType.Ref })]

// プロパティ
[HarmonyPatch(typeof(Player), nameof(Player.Speed), MethodType.Getter)]
[HarmonyPatch(typeof(Player), nameof(Player.Speed), MethodType.Setter)]   // 新しい値は 'value' 引数

// コンストラクタ（パラメーターがあれば型配列必須）
[HarmonyPatch(typeof(Player), MethodType.Constructor, new[] { typeof(string) })]

// private メソッド (Mono): nameof の代わりに文字列
[HarmonyPatch(typeof(Player), "UpdateInternal")]

// アクセスできない型・ジェネリックメソッド: TargetMethod で直接返す
[HarmonyPatch]
internal static class Hidden_Patch
{
    private static MethodBase TargetMethod() =>
        AccessTools.Method(AccessTools.TypeByName("Game.Internal.Hidden"), "Run", new[] { typeof(int) });

    private static void Postfix(object __instance) { }
}

// ジェネリックメソッドは閉じた型でのみパッチ可能
private static MethodBase TargetMethod() =>
    AccessTools.Method(typeof(Pool), nameof(Pool.Get)).MakeGenericMethod(typeof(Bullet));
```

## フィールド・メソッドのリフレクション (Mono)

```csharp
var field = AccessTools.Field(typeof(Player), "hp");
int hp = (int)field.GetValue(player);

int hp2 = Traverse.Create(player).Field("hp").GetValue<int>();
Traverse.Create(player).Method("Heal", 10).GetValue();
```

## 手動パッチ

```csharp
public override void OnInitializeMelon()
{
    var original = AccessTools.Method(typeof(Player), nameof(Player.Die));
    var prefix = new HarmonyMethod(typeof(Core), nameof(BeforeDie));
    HarmonyInstance.Patch(original, prefix: prefix);
}

private static bool BeforeDie() => false; // 死なないように
```

## Il2Cpp での違い

- パッチは Il2CppInterop がネイティブメソッドに接続する。**Transpiler は使えない**（IL がない）。
- ごく短くコンパイラがインライン展開したメソッドは Prefix/Postfix が呼ばれない場合がある → 呼び出し側のメソッドをパッチする。
- フィールドはプロパティとして公開されるため、`___フィールド` 注入の代わりに `__instance.フィールド名` を読み書きする。
- `__instance` やパラメーターは Il2CppInterop のプロキシオブジェクトである。下位型へ変換するときは `TryCast<T>()` を使う（C# の `as`/`is` の代わり）。
- 毎フレーム呼ばれるメソッド（`Update` など）に重いパッチを掛けると、ネイティブ↔マネージド遷移コストでフレームレートが落ちる。

## ラムダ・クロージャ・コルーチン・ローカル関数のパッチ（2 次エスカレーション）

最初は常に素直な通常メソッドパッチを試す。通常メソッドだけでは本体（コルーチン／async）やコールバック（ラムダ）を捉えられないときにのみ、ユーザーへ案内したうえで `inspect_closures(type, method)` → `generate_harmony_patch(type, method)` の順へ切り替える。

### Mono ラムダ／クロージャ (`TargetMethod` + アップデート耐性動的フォールバック)
- `<>c__DisplayClass12_0`、`<Start>b__0` のような名前は C# 識別子として書けず、ゲームアップデートで番号がずれることがある。
- `generate_harmony_patch` が下のように厳密名検索 + 親メソッド接頭辞／パラメーター数に基づく動的フォールバックを合わせて生成してくれる。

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

        // アップデートでコンパイラ番号がずれたときの動的フォールバック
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

### コルーチン / async (`MoveNext` + `__state`)
- 元のコルーチン／async メソッドをパッチしてもステートマシン生成時点しか捉えられない。本体実行はステートマシンの `MoveNext` をパッチする。
- `Prefix` で突入前の `<>1__state`（Il2Cpp は `__instance.__1__state`）を `out int __state` に保存し、`Postfix` で `__state` の値により特定の `yield`/`await` 直後を分岐する。

### Il2Cpp 改名済みローカル関数 / ICF / 未公開 (`✗`)
- ローカル関数（`<X>g__Local|5_0`）は Il2CppInterop で `Method_Internal_..._PDM_0` へ改名されるため、`inspect_closures` が `Il2CppAssemblies에서 확인`（Il2CppAssemblies で確認）として出した名前をそのまま使う。
- `⚠ ICF` 警告が出たメソッドは複数メソッドが同じネイティブアドレスを共有しているため、`__instance` 型／呼び出し文脈を必ず絞る。
- `✗ Il2CppAssemblies에 없음`（Il2CppAssemblies にない）と出た場合は Harmony の代わりに `generate_harmony_patch` が作る `MelonLoader.NativeUtils.NativeHook<T>` + RVA テンプレートを使うか、上位呼び出し元をパッチする。

## よくあるエラー

| 症状 | 原因 / 解決 |
| :--- | :--- |
| `HarmonyException: Patching exception ... Undefined target method` | 名前・オーバーロード違い → `search_reference` でシグネチャ確認、引数型配列を指定 |
| `Parameter "x" not found` | パッチ引数名が元と異なる（名前で照合される） |
| Prefix が呼ばれない (Il2Cpp) | インライン化されたメソッド → 上位呼び出し元をパッチ |
| `InvalidCastException` (Il2Cpp) | C# キャストの代わりに `obj.TryCast<T>()` / `Cast<T>()` |
