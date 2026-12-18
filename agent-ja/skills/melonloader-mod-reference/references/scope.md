[한국어](../../../../agent/skills/melonloader-mod-reference/references/scope.md) · [English](../../../../agent-en/skills/melonloader-mod-reference/references/scope.md) · [日本語](../../../../agent-ja/skills/melonloader-mod-reference/references/scope.md) · [简体中文](../../../../agent-zh-CN/skills/melonloader-mod-reference/references/scope.md)

> このドキュメントは韓国語版の翻訳です。

# このツールの範囲

Modding Support Tool は **Unity ゲームに MelonLoader で注入する MOD DLL を作成するとき、エージェントが参照する C# リファレンスを作るツール**である。
ゲームアセンブリの型・フィールド・プロパティ・メソッドシグネチャ（Mono はメソッド本体まで）を C# ファイルとしてダンプし、そのリファレンスから
検索・照会・Harmony パッチ生成・MOD プロジェクト生成を行う。

## できること

| 対象 | 結果 |
| :--- | :--- |
| Unity Mono ゲーム (`*_Data/Managed/Assembly-CSharp.dll`) | ilspycmd 全体逆コンパイル（本体含む） + 本体を除いた AI アウトライン |
| Unity Il2Cpp ゲーム (`GameAssembly.dll` + `global-metadata.dat`) | MelonLoader が作成した `MelonLoader/Il2CppAssemblies` のシグネチャスケルトン |
| リファレンス活用 | 名前検索、型／メンバー宣言読み取り、HarmonyX パッチコード、MelonLoader `.csproj` + `Core.cs` |

## できないこと → 別ツール

| やりたいこと | 使うツール |
| :--- | :--- |
| Unreal Engine（UE4/UE5）ゲーム MOD 制作、SDK/ヘッダーダンプ | **UE4SS**（Lua・C++ MOD、Live View、CXX ヘッダーダンプ） |
| Il2Cpp メソッドの実際のロジック（本体）を読む | Cpp2IL, Il2CppDumper + Ghidra / IDA（ネイティブ `GameAssembly.dll` 解析） |
| ネイティブ C/C++ ゲーム、エンジンバイナリ解析 | Ghidra, IDA, x64dbg |
| 実行中のメモリ値を探す | Cheat Engine |
| テクスチャ・メッシュ・シーンなどのアセット抽出／修正 | AssetRipper, UABEA (Unity) |
| レンダーパス・シェーダー解析 | RenderDoc |
| BepInEx プラグイン | リファレンス（ダンプ・検索）はそのまま使えるが、テンプレート・パッチ案内は MelonLoader 基準。 |
| Godot, GameMaker, RPG Maker など別エンジン | 各エンジン専用ツール |

## 判別シグナル

- Unity: `<ゲーム>_Data` フォルダ、`UnityPlayer.dll`
  - Mono: `<ゲーム>_Data/Managed/Assembly-CSharp.dll`, `MonoBleedingEdge`
  - Il2Cpp: `GameAssembly.dll`, `<ゲーム>_Data/il2cpp_data/Metadata/global-metadata.dat`
- Unreal: `Engine` フォルダ、`<プロジェクト>/Content/Paks/*.pak`, `<プロジェクト>/Binaries/Win64/*-Win64-Shipping.exe`
- `detect_unity_backend` が Unity ではないと返したらこのスキルを止め、上の表のツールを案内する。
