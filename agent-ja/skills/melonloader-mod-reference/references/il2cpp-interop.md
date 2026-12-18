[한국어](../../../../agent/skills/melonloader-mod-reference/references/il2cpp-interop.md) · [English](../../../../agent-en/skills/melonloader-mod-reference/references/il2cpp-interop.md) · [日本語](../../../../agent-ja/skills/melonloader-mod-reference/references/il2cpp-interop.md) · [简体中文](../../../../agent-zh-CN/skills/melonloader-mod-reference/references/il2cpp-interop.md)

> このドキュメントは韓国語版の翻訳です。

# Il2Cpp ゲーム MOD 制作メモ (MelonLoader 0.6+ / Il2CppInterop)

Il2Cpp ゲームでは C# コードがネイティブ（`GameAssembly.dll`）へコンパイルされている。MelonLoader は初回起動時に
`MelonLoader/Il2CppAssemblies` へ**プロキシ（ダミー）アセンブリ**を生成し、MOD はこのプロキシを介してネイティブオブジェクトを扱う。
そのため本ツールの Il2Cpp リファレンスには**シグネチャのみがありメソッド本体がない**。ロジックを見るには Cpp2IL/Ghidra などの別ツールが必要である。

## 命名規則

- MelonLoader 0.6+ はゲーム側名前空間の前に `Il2Cpp` を付ける。名前空間がなかった型は `Il2Cpp` 名前空間に入る。
  例: 元 `Assets.Scripts.UI.PnlMain` → `Il2CppAssets.Scripts.UI.PnlMain`、元グローバル `GameManager` → `Il2Cpp.GameManager`
- BCL 対応型は `Il2CppSystem.*`（例: `Il2CppSystem.Collections.Generic.List<T>`, `Il2CppSystem.Object`）
- `UnityEngine.*` は名前そのまま（`UnityEngine.GameObject`）。
- **リファレンスに出ている名前をそのまま使う。** ダンプは `System`/`Il2CppSystem` のように重複する名前へ名前空間を付けてくれる。

## キャスト

```csharp
using Il2CppInterop.Runtime.InteropTypes;   // Il2CppObjectBase

// C# の as / is / (T) キャストはプロキシ型階層を知らない → TryCast / Cast
var enemy = component.TryCast<Il2Cpp.Enemy>();   // 失敗すると null
if (enemy != null) { /* ... */ }
var boss = obj.Cast<Il2Cpp.Boss>();             // 失敗すると例外
```

## 文字列・コレクション

- `string` 引数／戻り値は自動変換される。
- `Il2CppSystem.Collections.Generic.List<T>` / `Dictionary<K,V>` は `Count`・インデクサ・`Add`・`ContainsKey` を使う。
  `System.Linq` はそのまま使えないため `for` ループで回す。

```csharp
var notes = chart.notes;                       // Il2CppSystem.Collections.Generic.List<NoteData>
for (int i = 0; i < notes.Count; i++)
{
    var note = notes[i];
}
```

- 配列は `Il2CppReferenceArray<T>`（参照型）／`Il2CppStructArray<T>`（値型）などになる。`Length` とインデクサを使う。

## デリゲート・イベント

```csharp
using Il2CppInterop.Runtime;   // DelegateSupport

// マネージドデリゲート → Il2Cpp デリゲート
button.onClick.AddListener(DelegateSupport.ConvertDelegate<UnityEngine.Events.UnityAction>(new System.Action(OnClick)));
// 多くの場合は以下のように System.Action からの暗黙変換も可能
button.onClick.AddListener((System.Action)OnClick);
```

## 自作 MonoBehaviour をアタッチする

```csharp
using System;
using MelonLoader;
using UnityEngine;

[RegisterTypeInIl2Cpp]                       // MelonLoader が Il2Cpp ドメインへ登録（または ClassInjector.RegisterTypeInIl2Cpp<T>()）
public class ScoreOverlay : MonoBehaviour
{
    public ScoreOverlay(IntPtr ptr) : base(ptr) { }   // Il2Cpp がオブジェクト生成時に使うコンストラクタ（必須）

    private void Update() { }
}

// 使用例
var go = new GameObject("ScoreOverlay");
UnityEngine.Object.DontDestroyOnLoad(go);
go.AddComponent<ScoreOverlay>();
```

- 注入クラスのフィールドは Il2Cpp 側からは見えない（インスペクター・シリアライズ不可）。マネージドコード内でのみ使う。

## コルーチン

```csharp
using System.Collections;
MelonCoroutines.Start(Blink());

private IEnumerator Blink()
{
    yield return new WaitForSeconds(1f);   // UnityEngine.WaitForSeconds
}
```

## オブジェクト検索

```csharp
var manager = UnityEngine.Object.FindObjectOfType<Il2Cpp.GameManager>();
var all = Resources.FindObjectsOfTypeAll<Il2Cpp.Enemy>();
var go = GameObject.Find("Canvas/PnlMain");
```

- シングルトン（`Instance` 静的プロパティ）があればそれが最も低コスト → `search_reference "Instance" --kind property`。

## 注意

- Il2Cpp オブジェクトはネイティブ GC が管理する。長く保持するマネージド参照はシーン遷移後に破棄（`== null`）されていないか確認する。
- `Update` のように毎フレーム呼ばれる箇所で `FindObjectOfType` を繰り返し呼ばない（シーンロード時に 1 度探してキャッシュ）。
- ゲームが新 Input System のみ使っている場合、`UnityEngine.Input.GetKeyDown` が動かないことがある → リファレンスで `InputSystem` の使用有無を確認。
