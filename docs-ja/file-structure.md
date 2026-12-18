[한국어](../docs/file-structure.md) · [English](../docs-en/file-structure.md) · [日本語](../docs-ja/file-structure.md) · [简体中文](../docs-zh-CN/file-structure.md)

> このドキュメントは韓国語版の翻訳です。

# フォルダ・ファイル構成 (Directory & File Architecture)

プロジェクトのフォルダとファイルを役割ごとにまとめました。動作原理は [core-logic.md](core-logic.md)、図は [architecture.md](architecture.md) を参照してください。

---

## 📁 1. ルート (`/`)

| ファイル／フォルダ | 役割 |
| :--- | :--- |
| [`ModdingSupportTool.slnx`](../ModdingSupportTool.slnx) | Visual Studio 2022 v17.10+ XML ソリューションファイル。`AppPaths` がリポジトリルートを見つける目印としても使用します。 |
| [`run_dump.bat`](../run_dump.bat) | ドラッグ＆ドロップ／ダブルクリック用ダンプスクリプト。exe がなければ先に `publish.bat` を実行します。 |
| [`publish.bat`](../publish.bat) | `Publish/ModdingSupportTool.exe` 単一ファイル（win-x64、framework-dependent）を発行します。 |
| [`.claude-plugin/marketplace.json`](../.claude-plugin/marketplace.json) | Claude Code プラグインマーケットプレイス。`agent/` プラグインを指します。 |
| [`agent/`](../agent) | AI エージェントプラグイン（下記の第 2 章）。 |
| [`docs/`](../docs) | ドキュメント。 |
| [`ModdingSupportTool/`](../ModdingSupportTool) | C# アプリケーション。 |
| `Publish/`, `Decompiled/` | 発行成果物、既定のダンプ出力（Git 管理対象外）。 |
| [`tests/ModdingSupportTool.SelfTests/`](../tests/ModdingSupportTool.SelfTests) | 外部パッケージなしで動く自己点検（`dotnet run --project tests/ModdingSupportTool.SelfTests`、失敗時は終了コード 1）。CLI オプション解析、ISIL フォルダ判定、リファレンス索引、エージェントのインストール（一時ホーム）、MCP 応答・バッチ検査、`reference.json` の書き込み、ダンプ対象名の検査を確認する。 |

---

## 📁 2. エージェントプラグイン (`agent/`)

スキル MD の**単一原本**です。Claude Code・Antigravity プラグインとしてそのままインストールでき、ビルド時に `agent/skills/**` が exe に埋め込まれて `agent install` が各エージェントのスキルフォルダへ書き込みます。

| ファイル | 役割 |
| :--- | :--- |
| [`.claude-plugin/plugin.json`](../agent-ja/.claude-plugin/plugin.json) | Claude Code プラグインマニフェスト |
| [`plugin.json`](../agent-ja/plugin.json) | Antigravity プラグインマニフェスト (`agy plugin install`) |
| [`README.md`](../agent-ja/README.md) | プラグインのインストール案内 |
| [`skills/melonloader-mod-reference/SKILL.md`](../agent-ja/skills/melonloader-mod-reference/SKILL.md) | スキル本体: 範囲確認 → 判別 → ダンプ → 検索 → プロジェクト/パッチ → ビルド手順 |
| `references/workflow.md` | MCP ツール・CLI コマンド詳細、出力フォルダ構造、検証ログ |
| `references/scope.md` | 本ツールの範囲と他ツール（UE4SS、Ghidra など）の案内 |
| `references/harmony-patterns.md` | HarmonyX パターン、注入引数、Il2Cpp の違い、エラー対処 |
| `references/il2cpp-interop.md` | Il2Cpp 命名規則、キャスト、コレクション、デリゲート、コンポーネント注入 |
| `references/project-setup.md` | MelonMod ライフサイクル、設定・ログ、`.csproj` の要点、ビルド問題 |
| （インストール時に生成）`references/local-install.md` | exe パス、MCP 名、代替 CLI コマンド |

---

## 📁 3. アプリケーション (`ModdingSupportTool/`)

### ルートファイル
- [`ModdingSupportTool.csproj`](../ModdingSupportTool/ModdingSupportTool.csproj) — `net10.0`、`WinExe`、バージョン 1.2.0。Avalonia 12、CommunityToolkit.Mvvm、Microsoft.CodeAnalysis.CSharp。埋め込みリソース: ダンパーコアソース（`Export/SignatureDumper.cs`）、スキルファイル（`agent/skills/**`）。
- [`Program.cs`](../ModdingSupportTool/Program.cs) — 引数なし → GUI、`mcp` → MCP サーバー（コンソール未接続）、その他 → CLI。出力がリダイレクトされていないときのみコンソールに接続します。
- `App.axaml(.cs)`, `ViewLocator.cs`, `app.manifest` — Avalonia アプリのライフサイクル、ビューマッピング、DPI マニフェスト。

### 📂 `Agent/` (AI エージェント連携)
- [`ModdingToolkit.cs`](../ModdingSupportTool/Agent/ModdingToolkit.cs) — MCP ツールと CLI サブコマンドが共有する機能（判別・ダンプ・概要・検索・宣言読み取り・パッチ・テンプレート）、リファレンスフォルダ解決、対象外（Unreal など）の案内。
- [`AgentInstaller.cs`](../ModdingSupportTool/Agent/AgentInstaller.cs) — スキルインストール（内蔵/URL/フォルダ取得元）、MCP 登録（公式 CLI または JSON マージ）、アンインストール、状態表示。
- [`Mcp/McpServer.cs`](../ModdingSupportTool/Agent/Mcp/McpServer.cs) — stdio JSON-RPC 2.0 MCP サーバー（プロトコル交渉、並行処理、キャンセル、進捗通知）。
- [`Mcp/McpTools.cs`](../ModdingSupportTool/Agent/Mcp/McpTools.cs) — 11 個のツール（バックエンド判別、ダンプ、概要、検索、宣言読み取り、Harmony パッチ、クロージャアドレス、MOD テンプレート、ISIL ダンプ、ISIL メソッドロジック、ISIL 高速検索）の名前・説明・入力スキーマとハンドラー。

### 📂 `Cli/`
- [`CliRunner.cs`](../ModdingSupportTool/Cli/CliRunner.cs) — サブコマンド（`dump`, `outline`, `detect`, `refs`, `search`, `type`, `patch`, `closures`, `template`, `mcp`, `agent`）と旧引数形式の処理、使い方、終了コード。
- [`CliArgs.cs`](../ModdingSupportTool/Cli/CliArgs.cs) — 位置引数・オプション・フラグパーサー（`-i/-o/-t` エイリアス）。

### 📂 `Core/`
- [`AppPaths.cs`](../ModdingSupportTool/Core/AppPaths.cs) — バージョン、exe パス、リポジトリルート、既定出力フォルダ、MCP サーバー名。
- [`BuiltinSignatureDumper.cs`](../ModdingSupportTool/Core/BuiltinSignatureDumper.cs) — リフレクションシグネチャダンパー（アプリ・独立プロジェクト共用ソース、net472 互換）。ストリーム読み込み、依存関係キャッシュ、Il2CppInterop メンバー省略、並列解析／書き込み。
- [`SignatureDumperExporter.cs`](../ModdingSupportTool/Core/SignatureDumperExporter.cs) — 上記ファイルをリソースから取り出し独立プロジェクトとしてエクスポート。
- [`RoslynOutliner.cs`](../ModdingSupportTool/Core/RoslynOutliner.cs) — メソッド・アクセサ本体を削除した AI アウトライン（並列）。
- [`TextCut.cs`](../ModdingSupportTool/Core/TextCut.cs) — サロゲートペアを壊さない文字数切り詰め（`max_chars` 共通）。
- `Detection/`
  - [`UnityBackend.cs`](../ModdingSupportTool/Core/Detection/UnityBackend.cs) — `Unknown`, `Mono`, `Il2Cpp`
  - [`UnityBackendDetector.cs`](../ModdingSupportTool/Core/Detection/UnityBackendDetector.cs) — ファイル構造ベースの判別（探索上限・キャンセル対応）
  - [`GameLocator.cs`](../ModdingSupportTool/Core/Detection/GameLocator.cs) — ゲームルート、`*_Data`、MelonLoader フォルダ、`app.info` の会社名・製品名
- `Reference/`
  - [`ReferenceManifest.cs`](../ModdingSupportTool/Core/Reference/ReferenceManifest.cs) — `reference.json` の読み書き
  - [`ReferenceIndex.cs`](../ModdingSupportTool/Core/Reference/ReferenceIndex.cs) — Roslyn インデックス、検索スコア、型ノード検索
  - [`HarmonyPatchGenerator.cs`](../ModdingSupportTool/Core/Reference/HarmonyPatchGenerator.cs) — 実シグネチャに基づく HarmonyX パッチ生成、およびラムダ・クロージャ・コルーチン（`MoveNext`）・`NativeHook` 専用パッチ生成
  - [`ClosureInspector.cs`](../ModdingSupportTool/Core/Reference/ClosureInspector.cs) — Mono（`Managed` IL 要約）と Il2Cpp DummyDll（Cpp2IL/Il2CppDumper、ISIL 要約）からラムダ・クロージャ・コルーチンの RVA、ICF 共有アドレス、Interop 名を照会（`closures` / `inspect_closures`）
  - [`MonoIlSummarizer.cs`](../ModdingSupportTool/Core/Reference/MonoIlSummarizer.cs) — Mono アセンブリの IL メタデータからラムダ・コルーチンの呼び出し・文字列・フィールド・switch 分岐を 1 行に要約
  - [`InteropTokenMap.cs`](../ModdingSupportTool/Core/Reference/InteropTokenMap.cs) — Il2CppAssemblies の静的コンストラクタ IL から元のメソッドトークン → 実際の Interop メソッド名へ変換（ローカル関数の `Method_…` 改名に対応）
  - [`MelonModTemplate.cs`](../ModdingSupportTool/Core/Reference/MelonModTemplate.cs) — MelonLoader MOD `.csproj` + `Core.cs` 生成
- `Isil/` (Cpp2IL ISIL メソッド本体 — `dump-isil` / `isil` / `search-isil`)
  - [`IsilLocator.cs`](../ModdingSupportTool/Core/Isil/IsilLocator.cs) — `Cpp2IL.exe` と ISIL ダンプフォルダ（`IsilDump/IsilDump` の入れ子を含む）を検索
  - [`IsilDumper.cs`](../ModdingSupportTool/Core/Isil/IsilDumper.cs) — Cpp2IL `--output-as isil` を実行（終了コードで成功判定）
  - [`IsilFileIndex.cs`](../ModdingSupportTool/Core/Isil/IsilFileIndex.cs) — ISIL `.txt` 一覧のインデックス（検索優先度順にソート、フォルダ別キャッシュ）
  - [`IsilTextMatcher.cs`](../ModdingSupportTool/Core/Isil/IsilTextMatcher.cs) — ASCII 検索語を UTF-8 バイト列から直接探す高速プリフィルター
  - [`IsilInspector.cs`](../ModdingSupportTool/Core/Isil/IsilInspector.cs) — 型ファイル検索、メソッド本体パース、フィールドオフセット結合、順序保証並列検索

### 📂 `Services/`
- [`DumpService.cs`](../ModdingSupportTool/Services/DumpService.cs) — ダンプ計画（`Plan`）、対象 DLL 決定、SignatureDumper/ilspycmd 実行、アウトライン、`reference.json` 記録、ダンプ内容の受け渡し（`CaptureWrittenSources`）。
- [`PresetService.cs`](../ModdingSupportTool/Services/PresetService.cs) — リズムゲームパスのプリセット（GUI ボタンと `--cli` 既定パスが同じ一覧を使用）。
- [`IFilePickerService.cs`](../ModdingSupportTool/Services/IFilePickerService.cs) / [`FilePickerService.cs`](../ModdingSupportTool/Services/FilePickerService.cs) — Avalonia ファイル／フォルダ選択の抽象化。
- [`ClipboardService.cs`](../ModdingSupportTool/Services/ClipboardService.cs) — メインウィンドウのクリップボード抽象化（`IClipboardService`、MCP コマンド・ログのコピー）。

### 📂 `Models/`
- [`DumpEngineType.cs`](../ModdingSupportTool/Models/DumpEngineType.cs) — `SignatureDumper`, `IlSpyCmd`。

### 📂 `ViewModels/` · `Views/`
- [`MainViewModel.cs`](../ModdingSupportTool/ViewModels/MainViewModel.cs) — デバウンス・バックグラウンド判別、ログまとめ更新、プリセット項目、ダンプ・キャンセル・エクスポート・エージェントインストールコマンド。
- [`MainWindow.axaml`](../ModdingSupportTool/Views/MainWindow.axaml) — ヘッダー／エンジン選択、入力・プリセット、出力・オプション、AI エージェント連携、実行制御、ログ。
- [`MainWindow.axaml.cs`](../ModdingSupportTool/Views/MainWindow.axaml.cs) — 新規ログ到着時に最下部へ自動スクロール。
  一番下を見ているときだけ追従し、上にスクロールして読んでいる間は位置を保つ。
  ウィンドウにドロップされたフォルダ・DLL を `MainViewModel.AcceptDroppedPath` に渡して入力パスにする。

### 📂 `Assets/`
- `app-icon.ico` / `app-icon.png` — アプリアイコン。`avalonia-logo.ico` — 後方互換用の同一アイコン。

---

## 📁 4. 出力フォルダ (`Decompiled/`)

```
Decompiled/                         # GUI/CLI 既定出力（エージェントダンプは Decompiled/<ゲーム名>/）
├── reference.json                  # ゲーム・バックエンド・モジュール情報
├── Assembly-CSharp/<Namespace>/<Type>.cs
└── Assembly-CSharp-firstpass/...
Decompiled_Outline/                 # Mono (ilspycmd) のみ: 本体を除いたアウトライン
```
