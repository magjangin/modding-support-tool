[한국어](../../../../agent/skills/melonloader-mod-reference/references/project-setup.md) · [English](../../../../agent-en/skills/melonloader-mod-reference/references/project-setup.md) · [日本語](../../../../agent-ja/skills/melonloader-mod-reference/references/project-setup.md) · [简体中文](../../../../agent-zh-CN/skills/melonloader-mod-reference/references/project-setup.md)

> このドキュメントは韓国語版の翻訳です。

# MelonLoader MOD プロジェクト

`generate_melon_mod_project`（CLI `template`）はゲームフォルダを見て、以下の形で `<MOD>.csproj` と `Core.cs` を作成する。

## Core.cs

```csharp
using MelonLoader;

[assembly: MelonInfo(typeof(MyFirstMod.Core), "MyFirstMod", "1.0.0", "me")]
[assembly: MelonGame("PeroPeroGames", "MuseDash")]   // <ゲーム>_Data/app.info の 1・2 行目

namespace MyFirstMod
{
    public sealed class Core : MelonMod
    {
        public override void OnInitializeMelon() => LoggerInstance.Msg("MyFirstMod loaded");
    }
}
```

`MelonGame` の会社名・ゲーム名が実際と異なると、MelonLoader はこのゲーム向けの MOD ではないと判断してロードしない。

## MelonMod ライフサイクル（よく使うもの）

| メソッド | タイミング |
| :--- | :--- |
| `OnInitializeMelon()` | MOD ロード直後（設定作成、手動パッチ） |
| `OnLateInitializeMelon()` | 全 MOD 初期化後、ゲーム初回フレーム前後 |
| `OnSceneWasLoaded(int buildIndex, string sceneName)` | シーンロード直後（オブジェクト探索・キャッシュ） |
| `OnSceneWasInitialized(int buildIndex, string sceneName)` | シーンの Start 完了後 |
| `OnUpdate()` / `OnFixedUpdate()` / `OnLateUpdate()` | Unity フレームループ |
| `OnGUI()` | IMGUI 描画 |
| `OnDeinitializeMelon()` | ゲーム終了／MOD アンロード |

## 設定とログ

```csharp
private MelonPreferences_Category _category;
private MelonPreferences_Entry<bool> _enabled;

public override void OnInitializeMelon()
{
    _category = MelonPreferences.CreateCategory("MyFirstMod");
    _enabled = _category.CreateEntry("Enabled", true, "MOD を有効化");   // UserData/MelonPreferences.cfg に保存
    LoggerInstance.Msg($"Enabled = {_enabled.Value}");
    LoggerInstance.Warning("警告");
    LoggerInstance.Error("エラー");
}
```

## `.csproj` の要点

| 項目 | Il2Cpp | Mono |
| :--- | :--- | :--- |
| `TargetFramework` | `net6.0` | `net472`（MelonLoader/net472 がある場合）または `net35` |
| MelonLoader・Harmony | `MelonLoader/net6/MelonLoader.dll`, `0Harmony.dll` | `MelonLoader/net472\|net35/MelonLoader.dll`, `0Harmony.dll` |
| Il2CppInterop | `MelonLoader/net6/Il2CppInterop.Runtime.dll`, `Il2CppInterop.Common.dll` | — |
| ゲーム・Unity アセンブリ | `MelonLoader/Il2CppAssemblies/Il2Cpp*.dll`, `UnityEngine*.dll`, `Unity.*.dll`, `Assembly-CSharp*.dll` | `<ゲーム>_Data/Managed/UnityEngine*.dll`, `Unity.*.dll`, `Assembly-CSharp*.dll` |

- すべての参照は `Private="false"`: ゲームにすでにある DLL を MOD 出力にコピーしない。
- Mono の `mscorlib`・`System*`・`netstandard` は参照しない（ターゲットフレームワークが提供するため重複定義エラーを防止）。
- `GameDir` プロパティ 1 つ変えるだけで別 PC のパスへ移せる。
- `CopyToMods` が `true` ならビルド後に `$(GameDir)\Mods` へコピーする（既定 `false`、`dotnet build -p:CopyToMods=true`）。
- Mono の `TargetFramework` は `MelonLoader/Latest.log` の `Runtime Type` に合わせる。

## ビルド問題解決

| エラー | 解決 |
| :--- | :--- |
| `CS0246 型または名前空間の名前が見つかりませんでした` | `search_reference "<型>" --kind type` で名前空間を確認 → `using` 追加。リファレンスになければ別 DLL にある → ダンプ `targets` にその DLL を追加 |
| `CS0012 ... アセンブリに定義されています` | 参照不足 → `.csproj` に該当 DLL の `Reference` を追加 |
| `NETSDK1138 net6.0 はサポート終了` 警告 | 無視してよい（MelonLoader Il2Cpp ランタイムが net6） |
| ゲーム側で `TypeLoadException` | ゲームアップデートでシグネチャ変更 → 再ダンプ後にパッチ対象を確認 |
