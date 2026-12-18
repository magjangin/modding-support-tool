---
name: melonloader-mod-reference
description: >-
  Unity ゲーム（Mono/Il2Cpp）に MelonLoader で注入する MOD DLL を作成する際に使うリファレンスワークフロー。Modding Support Tool
  （MCP サーバー modding-support-tool または ModdingSupportTool.exe CLI）でゲームアセンブリを C# リファレンスとしてダンプし、
  型・メソッドを検索して実シグネチャで Harmony パッチと MOD プロジェクト（.csproj）を作成する。
  Use when the user wants to make or fix a MelonLoader mod, hook/patch a Unity game method, find a class or method in Assembly-CSharp,
  or asks about Il2Cpp/Mono game internals for modding. Unreal Engine ゲーム（UE4SS）やネイティブバイナリのリバースエンジニアリングには使わない。
---

[한국어](../../../agent/skills/melonloader-mod-reference/SKILL.md) · [English](../../../agent-en/skills/melonloader-mod-reference/SKILL.md) · [日本語](../../../agent-ja/skills/melonloader-mod-reference/SKILL.md) · [简体中文](../../../agent-zh-CN/skills/melonloader-mod-reference/SKILL.md)

> このドキュメントは韓国語版の翻訳です。

# MelonLoader MOD リファレンスワークフロー

Modding Support Tool は **MelonLoader で注入する MOD DLL を作成する際に参照する C# リファレンス**を生成する。
ゲームコードを直接書き換えるツールではなく、エージェントが「どのクラスのどのメソッドをどのシグネチャでパッチするか」を
推測せずに確認できるようにするツールである。

## 範囲を先に確認

- 対象: Unity ゲーム + MelonLoader。Mono（`*_Data/Managed/Assembly-CSharp.dll`）と Il2Cpp（`GameAssembly.dll`）の両方。
- 範囲外ならこのスキルを止め、適切なツールを案内する。詳細な表: [references/scope.md](references/scope.md)
  - Unreal Engine ゲーム → **UE4SS**（Lua/C++ MOD、SDK ヘッダーダンプ）
  - Il2Cpp メソッド本体（実ロジック）、ネイティブバイナリ → Cpp2IL / Il2CppDumper + Ghidra・IDA
  - 実行時メモリ値 → Cheat Engine、アセット → AssetRipper / UABEA

## ツールの使い方

MCP ツール（`modding-support-tool` サーバー）が見えていればそれを使う。見えなければ同機能の CLI を使う。
実行ファイルのパスは [references/local-install.md](references/local-install.md)（インストール時に生成）にある。そのファイルがなければ
ユーザーに `ModdingSupportTool.exe` の場所を尋ねるか、`ModdingSupportTool.exe agent install` を実行してもらう。

| 段階 | MCP ツール | CLI |
| :--- | :--- | :--- |
| バックエンド判別 | `detect_unity_backend(path)` | `detect <パス>` |
| リファレンスダンプ | `dump_game_reference(game_path)` | `dump <ゲームフォルダ> --out <出力>` |
| 概要 | `describe_reference()` | `refs --ref <出力>` |
| 検索 | `search_reference(query, kind)` | `search <名前> --kind method --ref <出力>` |
| 宣言／本体読み取り | `read_reference_type(type, member)` | `type <型> --member <メンバー> --ref <出力>` |
| Harmony パッチ | `generate_harmony_patch(type, method)` | `patch <型> <メソッド> --ref <出力>` |
| ラムダ・クロージャ・コルーチン解析 (Mono/Il2Cpp) | `inspect_closures(type, method)` | `closures <型> <メソッド> --dummy <ゲームフォルダ>` |
| ISIL 本体ダンプ (Il2Cpp ロジック) | `dump_game_isil(game_path)` | `dump-isil <ゲームフォルダ> [-o <出力>]` |
| メソッド ISIL・オフセット読み取り | `inspect_isil_method(type, method)` | `isil <型> [メソッド] [--isil <ゲームフォルダ>]` |
| ISIL 全体検索（大文字・小文字無視、非正規表現） | `search_isil(query, type_filter)` | `search-isil <検索語> [--type <型>] [--limit N]` |
| MOD プロジェクト | `generate_melon_mod_project(game_path, mod_name, output_dir)` | `template <ゲームフォルダ> <MOD名> --out <フォルダ>` |

CLI コマンド例と出力解釈: [references/workflow.md](references/workflow.md)

## 手順

1. **判別** — `detect_unity_backend` でバックエンド、MelonLoader 導入有無、Il2CppAssemblies 生成有無を見る。
   - MelonLoader がない、または Il2Cpp なのに `MelonLoader/Il2CppAssemblies` がない場合: ユーザーに MelonLoader を導入し
     ゲームを一度起動してもらう。その前にはダンプできない。
2. **ダンプ** — `dump_game_reference(game_path=<ゲームルート>)`。結果フォルダが以降の呼び出しの既定リファレンスになる。
   - Il2Cpp: シグネチャスケルトンのみ（メソッド本体なし）。Mono: 全ソース + 本体を省いた `_Outline`。
3. **一次探索（きれいな基本ダンプ優先）** — ダンプフォルダを丸ごと読んだり grep したりせず `search_reference` で絞る。
   - `search_reference` は既定でコンパイラ生成ラムダ・クロージャ・ステートマシンを除いたきれいな結果だけを返す。**最初からラムダを探らず通常メソッドの入口から探す。**
   - 入口候補: シングルトン（`Instance`）、`*Manager`/`*Controller`、`MonoBehaviour` の `Awake/Start/Update`、
     UI ハンドラー（`OnBtn*Click`）、イベント（`On*`）。
   - 型全体のシグネチャは `read_reference_type(type)`、特定メソッドのロジック（Mono）は `read_reference_type(type, member)`。
4. **プロジェクト** — `generate_melon_mod_project(game_path, mod_name, output_dir)` で `.csproj` と `Core.cs` を作る。
   参照パス・TargetFramework・`MelonGame` の値はゲームフォルダから読み取って埋められる。説明: [references/project-setup.md](references/project-setup.md)
5. **1 次パッチ試行 → 必要時に 2 次ラムダ・クロージャへエスカレーション** — まず通常メソッドに対して `generate_harmony_patch(type, method)` で素直なパッチを試す。
   パターンと落とし穴: [references/harmony-patterns.md](references/harmony-patterns.md)
   - Il2Cpp なら必ず [references/il2cpp-interop.md](references/il2cpp-interop.md) を読む（キャスト、コレクション、デリゲート、コンポーネント注入）。
   - **エスカレーションルール（重要）**: 通常メソッドのパッチで狙った箇所が捉えられない場合（コルーチン／async 本体、ボタン・DOTween・UniTask・LINQ コールバックラムダ、ローカル関数、ICF 共有アドレスなど）や、`read_reference_type`/`generate_harmony_patch` が `[람다·클로저 에스컬레이션 힌트]`（ラムダ・クロージャのエスカレーションヒント）を表示してラムダ／クロージャのフックが有効と判断した場合:
     1. まずユーザーに**「通常メソッドのパッチだけでは狙った箇所が捉えられないため、ラムダ／クロージャ／コルーチンのフックが適切です。`inspect_closures` で解析してラムダパッチへ進めます。」**と案内する。
     2. `inspect_closures(type, method)` を呼び出し、Mono/Il2Cpp ラムダ・動作要約（IL/ISIL）・キャプチャフィールド・ICF・実際の Interop 改名名（`Method_Internal_..._0`）を確認する。
     3. 確認したラムダ・クロージャ・`MoveNext` 名を `generate_harmony_patch(type, method)` へそのまま渡し、専用パッチコード（Mono `TargetMethod` + アップデート耐性動的フォールバック / Il2Cpp 改名名・ICF ガード・`MoveNext` `__state` / Il2Cpp 未公開時は `NativeHook`）を生成する。
6. **ビルド** — MOD プロジェクトフォルダで `dotnet build -c Release`。不明な型エラーが出たら `search_reference` で
   名前空間を探し `using` を直す。
7. **配布／検証** — ゲームの `Mods` フォルダへのコピー（`-p:CopyToMods=true`）やゲーム起動は**ユーザー確認後**に行う。
   ロード成否は `<ゲーム>/MelonLoader/Latest.log` で MOD 名と例外を確認する。

## ルール

- リファレンスにないクラス・メソッド名をでっち上げない。書く前に `search_reference` で確認する。
- Il2Cpp ダンプの名前空間（`Il2Cpp`, `Il2CppAssets.*` など）と型名はリファレンスにある通りそのまま使う。
- ゲームファイル（`*_Data`, `GameAssembly.dll` など）は変更しない。MOD は `Mods` フォルダの DLL としてのみ配布する。
- 逆コンパイルしたゲームコードを MOD ソースへ丸ごとコピーして配布しない。必要な箇所だけをパッチに置き換える。
