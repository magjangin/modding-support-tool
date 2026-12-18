[한국어](../../../../agent/skills/melonloader-mod-reference/references/workflow.md) · [English](../../../../agent-en/skills/melonloader-mod-reference/references/workflow.md) · [日本語](../../../../agent-ja/skills/melonloader-mod-reference/references/workflow.md) · [简体中文](../../../../agent-zh-CN/skills/melonloader-mod-reference/references/workflow.md)

> このドキュメントは韓国語版の翻訳です。

# ワークフロー詳細 (MCP / CLI)

すべてのコマンドは MCP ツールと CLI で同じ実装を使います。CLI は `ModdingSupportTool.exe <コマンド>` 形式で、
実行ファイルのパスは `references/local-install.md` にあります。CLI 終了コード: `0` 成功、`1` 入力エラー、`2` キャンセル、`3` 失敗。

## 1. 判別

```powershell
& $exe detect "D:\Games\MyGame"
```

出力で確認する点:

- `Unity 백엔드: Il2Cpp | Mono | Unknown`
- `MelonLoader: 설치됨/설치되지 않음`（導入済み / 未導入）
- Il2Cpp なら `Il2CppAssemblies: 있음/없음`（あり / なし） — なければ MelonLoader 導入後にゲームを一度起動する必要がある。
- `덤프 입력`（ダンプ入力）、`덤프 엔진`（ダンプエンジン）、`기본 출력 폴더`（既定出力フォルダ）

## 2. ダンプ

```powershell
& $exe dump "D:\Games\MyGame" --out "D:\Refs\MyGame"
```

- MCP の `dump_game_reference` は `output_dir` を省略すると `<既定出力>\<ゲーム名>` に書き出す。
- 既定の対象は `Assembly-CSharp.dll, Assembly-CSharp-firstpass.dll`。別 DLL が必要なら `targets`（CLI `--targets`）。
- Mono には `ilspycmd` が必要（`dotnet tool install -g ilspycmd`）。なければダンプが失敗しインストール案内が出る。
- Il2Cpp ダンプは Il2CppInterop 内部メンバー（`NativeFieldInfoPtr_*`, `NativeMethodInfoPtr_*`, `(IntPtr pointer)` コンストラクタなど）を省略する。
  MOD では使わない。どうしても必要なら `include_interop_members=true`（CLI `--keep-interop`）。

### 出力フォルダ構造

```
<出力>/
├── reference.json                    # ゲーム・バックエンド・モジュール情報（ツールが読む）
├── Assembly-CSharp/                  # Il2Cpp: シグネチャスケルトン / Mono: ilspycmd 全ソース (+ .csproj)
│   └── <Namespace パス>/<Type>.cs    # Il2Cpp 入れ子型は <Outer>.<Inner>.cs（ファイル内に // Nested in: Outer）
└── Assembly-CSharp-firstpass/
<出力>_Outline/                        # Mono のみ: メソッド本体を除いたアウトライン（同一相対パス）
```

## 3. 探索

```powershell
& $exe refs --ref "D:\Refs\MyGame"                                 # 名前空間ごとの型数
& $exe search "PlayerController" --ref "D:\Refs\MyGame"            # 型・メンバー名
& $exe search "*Score*" --kind method --ref "D:\Refs\MyGame"       # ワイルドカード
& $exe search "note judge" --ref "D:\Refs\MyGame"                  # 複数単語すべてを含む
& $exe search "GameManager.Instance" --ref "D:\Refs\MyGame"        # Type.Member
& $exe type "GameManager" --ref "D:\Refs\MyGame"                   # 宣言全体（アウトライン）
& $exe type "GameManager" --member "AddScore" --ref "D:\Refs\MyGame"  # メンバーのみ（Mono は本体込み）
```

検索結果 1 行の形式: `[種別] 名前空間.型.メンバー — シグネチャ` 次の行に `相対パス:行`。
同じ単純名の型が複数あるときは `type` が候補を示すので、完全名（`Il2CppAssets.Scripts.X`）で呼び直す。

## 4. プロジェクトとパッチ

```powershell
& $exe template "D:\Games\MyGame" "MyFirstMod" --author "me" --out "D:\Mods\MyFirstMod"
& $exe patch "GameManager" "AddScore" --kind postfix --ref "D:\Refs\MyGame"
& $exe closures "GameManager" "AddScore" --dummy "D:\Games\MyGame" --ref "D:\Refs\MyGame"   # Il2Cpp: ラムダ・コルーチンアドレス、ICF
```

- 生成されたパッチコードの `namespace YourMod` を MOD の名前空間へ書き換えて `.cs` ファイルとして保存する。
- オーバーロードが複数あるとオーバーロードごとに 1 クラス出力される。不要なものは消す。

## 5. ビルド・検証

```powershell
cd "D:\Mods\MyFirstMod"
dotnet build -c Release                       # bin/Release/<tfm>/MyFirstMod.dll
dotnet build -c Release -p:CopyToMods=true    # ユーザー確認後: <ゲーム>/Mods へコピー
```

ゲーム起動後、`<ゲーム>/MelonLoader/Latest.log` で確認:

- `Melon Assembly loaded: '.\Mods\MyFirstMod.dll'` → `MyFirstMod v1.0.0` → `by <作成者>` → `N Mod loaded.` の順に出ればロード成功
- MOD の `LoggerInstance.Msg` 出力は `[MyFirstMod] メッセージ` の形で出る
- `[ERROR]` / `HarmonyException` / `MissingMethodException` / `TypeLoadException` などの例外
  - MOD が一覧になければ `MelonGame` の会社名・ゲーム名が `<ゲーム>_Data/app.info` と一致するか確認する

## MCP ツール引数まとめ

| ツール | 必須 | 任意 |
| :--- | :--- | :--- |
| `detect_unity_backend` | `path` | |
| `dump_game_reference` | `game_path` | `output_dir`, `targets`, `engine`(auto/signature/ilspy), `include_interop_members`, `outline` |
| `describe_reference` | | `reference_dir` |
| `search_reference` | `query` | `kind`(all/type/member/method/property/field), `namespace`, `limit`, `reference_dir` |
| `read_reference_type` | `type` | `member`, `include_bodies`, `max_chars`, `reference_dir` |
| `generate_harmony_patch` | `type`, `method` | `patch`(both/prefix/postfix), `reference_dir` |
| `inspect_closures` | `type` | `method`, `dummy_path`(ゲームフォルダまたは DummyDll), `assembly`, `max_chars`, `reference_dir` |
| `generate_melon_mod_project` | `game_path`, `mod_name` | `author`, `output_dir`, `overwrite` |
| `dump_game_isil` | `game_path` | `output_dir` |
| `inspect_isil_method` | `type` | `method`, `dummy_path`, `isil_path`, `max_chars` |
| `search_isil` | `query` | `type_filter`, `isil_path`, `limit` |

`reference_dir` を省略すると、このセッションの最後のダンプ → `mcp --ref` の値 → 環境変数 `MST_REFERENCE_DIR` → 既定出力フォルダ の順に探す。
既定出力フォルダ配下にゲーム別リファレンスが複数あるときは一覧を出すため、1 つ選んで `reference_dir` に渡す。
