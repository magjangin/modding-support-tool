[한국어](README.md) · [English](README.en.md) · [日本語](README.ja.md) · [简体中文](README.zh-CN.md)

> この文書は韓国語 README の翻訳です。

# Modding Support Tool (Assembly C# Dumper)

<p align="center">
  <img src="ModdingSupportTool/Assets/app-icon.png" alt="ロゴ" width="128" height="128" />
</p>

<p align="center">
  <strong>MelonLoader で注入する MOD DLL を作るときに、AI エージェント（と人間）が参照する C# リファレンスを作成するツール</strong><br/>
  Unity（Mono/Il2Cpp）ゲームのアセンブリを自動判別して C# ソース・シグネチャのスケルトンとしてダンプし、MCP サーバーとエージェントスキルで Claude Code · Antigravity · Gemini CLI に接続します。
</p>

<p align="center">
  <a href="https://dotnet.microsoft.com/"><img src="https://img.shields.io/badge/.NET-10.0-512BD4?logo=dotnet&logoColor=white" alt=".NET 10" /></a>
  <a href="https://avaloniaui.net/"><img src="https://img.shields.io/badge/UI-Avalonia%2012.2.2-8A2BE2?logo=avalonia&logoColor=white" alt="Avalonia UI 12.2.2" /></a>
  <img src="https://img.shields.io/badge/Version-v0.1.12-2EA44F" alt="Version v0.1.12" />
  <img src="https://img.shields.io/badge/Platform-Windows%20x64-0078D6?logo=windows&logoColor=white" alt="Windows" />
  <img src="https://img.shields.io/badge/AI-MCP%20%2B%20Agent%20Skills-D97757" alt="MCP + Agent Skills" />
</p>

---

## 🎯 このツールの範囲（最初にお読みください）

| ✅ できること | ❌ できないこと → 使うべきツール |
| :--- | :--- |
| **MelonLoader で注入する MOD DLL** を作るときに参照する C# リファレンスの生成 | Unreal Engine（UE4/UE5）ゲームの MOD 制作・SDK ダンプ → **UE4SS** |
| Unity **Mono** ゲーム：ilspycmd による全体の逆コンパイル + 本体を取り除いた AI アウトライン | Il2Cpp メソッド本体（ネイティブロジック）の解析 → Cpp2IL、Il2CppDumper + Ghidra/IDA |
| Unity **Il2Cpp** ゲーム：MelonLoader の `Il2CppAssemblies` のシグネチャスケルトン | ネイティブ C/C++ バイナリのリバースエンジニアリング → Ghidra、IDA、x64dbg |
| リファレンス検索・宣言の参照・Harmony パッチ・MOD プロジェクト（.csproj）の生成 | メモリ値の探索 → Cheat Engine / アセットの抽出 → AssetRipper、UABEA |

ゲームファイルを書き換えるツールではなく、エージェントが **「どのクラスのどのメソッドを、どのシグネチャでパッチするか」を推測せずに確認** できるようにするツールです。

---

## 🤖 AI エージェント連携（MCP + スキル）

コマンド 1 回でスキル文書（MD）を各エージェントのスキルフォルダにインストールし、この exe を MCP サーバーとして登録します。

```powershell
.\Publish\ModdingSupportTool.exe agent install                        # この PC で検出されたすべてのエージェント（ユーザー全体）
.\Publish\ModdingSupportTool.exe agent install --client claude        # Claude Code のみ
.\Publish\ModdingSupportTool.exe agent install --client antigravity   # Antigravity（agy）のみ
.\Publish\ModdingSupportTool.exe agent install --source github        # GitHub から最新のスキル MD をダウンロードしてインストール
.\Publish\ModdingSupportTool.exe agent status                         # インストール状態
```

GUI では **[🤖 AI 에이전트에 설치]**（「AI エージェントにインストール」）ボタンが同じ処理を行います。

| エージェント | スキルのインストール先（ユーザー / プロジェクト） | MCP 登録 |
| :--- | :--- | :--- |
| Claude Code | `~/.claude/skills/` / `.claude/skills/` | `claude mcp add --scope user` / `.mcp.json` |
| Antigravity (agy) | `~/.gemini/config/skills/` / `.agents/skills/` | `~/.gemini/config/mcp_config.json` |
| Gemini CLI など（Agent Skills 標準） | `~/.agents/skills/` / `.agents/skills/` | `gemini mcp add --scope user` / `.gemini/settings.json` |

MCP サーバー（`ModdingSupportTool.exe mcp`）が提供するツール：

| ツール | 機能 |
| :--- | :--- |
| `detect_unity_backend` | Mono/Il2Cpp の判別、MelonLoader・Il2CppAssemblies の準備状態の確認、Unity 以外なら UE4SS などを案内 |
| `dump_game_reference` | ゲームアセンブリをリファレンスとしてダンプし、インデックスを作成 |
| `describe_reference` | リファレンスの概要（ゲーム・モジュール・名前空間） |
| `search_reference` | 型・メソッド・プロパティ・フィールド名の検索（`Type.Member`、ワイルドカード） |
| `read_reference_type` | 型宣言 / メンバー 1 つ（Mono は本体を含む）の読み取り |
| `generate_harmony_patch` | 実際のシグネチャで HarmonyX の Prefix/Postfix を生成 |
| `inspect_closures` | （Il2Cpp で、フックがかからないとき）ラムダ・クロージャ・コルーチンの RVA、共有アドレス（ICF）、Interop 名 |
| `generate_melon_mod_project` | ゲームのパスを埋めた MelonLoader MOD の `.csproj` + `Core.cs` を生成 |
| `dump_game_isil` | Cpp2IL で Il2Cpp ゲームのメソッド本体全体の ISIL ダンプを生成（`<ゲーム>/IsilDump/`） |
| `inspect_isil_method` | 特定の型のメソッドロジック（ISIL バイトコードの分岐/代入）とダミーフィールドのオフセットを参照 |
| `search_isil` | ISIL ダンプファイル全体から高速に文字列を検索（Span ベースの非アロケーション探索） |

このリポジトリは、そのまま **Claude Code プラグインマーケットプレイス** であり、**Antigravity プラグイン** でもあります（[`agent-ja/`](agent-ja/README.md)）。

```text
/plugin marketplace add magjangin/modding-support-tool      (Claude Code)
agy plugin install <リポジトリ>/agent                        (Antigravity)
```

---

## ✨ 主な機能

- 🔍 **バックエンドの自動判別** — ゲームのルート、`*_Data`、`Managed`、`MelonLoader/Il2CppAssemblies`、DLL のどれを入れても Mono/Il2Cpp を判別し、ダンプの入力フォルダを補正します。（バックグラウンド・デバウンス処理のため、パス入力中に UI が固まりません）
- ⚡ **内蔵 SignatureDumper（Il2Cpp）** — 収集可能な `AssemblyLoadContext` にストリームとして読み込むため、DLL をロックせずに解析し、型の並列解析・並列書き込みを行います。
  - Il2CppInterop の内部配管メンバー（`NativeFieldInfoPtr_*`、`NativeMethodInfoPtr_*`、`IntPtr` コンストラクタなど）をデフォルトで省略 → **出力 57% 削減**（Muse Dash 10.1MB → 4.3MB）
  - 名前空間ごとに `Decompiled/<モジュール>/<Namespace>/<Type>.cs`、ネストされた型は `<Outer>.<Inner>.cs`、重複する名前は名前空間で区別
- 🧩 **Roslyn AI アウトライン（Mono）** — メソッド・アクセサーの本体を消した `_Outline` フォルダ。並列処理で **3.3 倍高速**、文字数（トークンの近似値）を **約 69% 削減**。
- 🗂️ **リファレンスのインデックス・検索** — ダンプ結果を Roslyn でインデックス化し、数万個のメンバーを数十 ms 以内に検索。ダンプ直後はメモリ上の内容からそのままインデックスを作成します。
- 🛠️ **Harmony パッチ・MOD プロジェクトの生成** — オーバーロード・ref/out・static・プロパティ・コンストラクタ・非公開型を処理し、実際の MelonLoader/ゲーム DLL のパスでビルドできる `.csproj` を作成します。
- 🎨 **Avalonia ダークテーマ GUI** — プリセットボタン（存在しないパスは無効化）、リアルタイムログ（100ms ごとのまとめ更新・自動スクロール）、作業のキャンセル。
- 📦 **独立 SignatureDumper のエクスポート** — アプリと **同じソースファイル** で `net472;net8.0` のコンソールプロジェクトを作成します。

---

## 🚀 クイックスタート

### 1) 配布ビルド
```powershell
.\publish.bat      # Publish\ModdingSupportTool.exe（framework-dependent、.NET 10 ランタイムが必要）
```

### 2) GUI
```powershell
dotnet run --project ModdingSupportTool     # または Publish\ModdingSupportTool.exe を実行
```
パスを選ぶとエンジンが自動で選択され、**[덤프 시작]**（「ダンプ開始」）を押すと `Decompiled/` に結果と `reference.json` が作成されます。

### 3) ドラッグ＆ドロップ
ゲームフォルダや DLL を [`run_dump.bat`](run_dump.bat) の上にドラッグ＆ドロップします。

### 4) CLI
```powershell
.\Publish\ModdingSupportTool.exe dump "D:\Games\MyGame" ".\Decompiled"       # ダンプ（旧形式の -i/-o/-t、--cli にも対応）
.\Publish\ModdingSupportTool.exe search "PlayerController" --ref ".\Decompiled"
.\Publish\ModdingSupportTool.exe patch "PlayerController" "TakeDamage" --ref ".\Decompiled"
.\Publish\ModdingSupportTool.exe closures "AchievementForSteam" "SetAchievementUnlock" --dummy "D:\Games\MyGame"
.\Publish\ModdingSupportTool.exe dump-isil "D:\Games\MyGame"                                # Cpp2IL による ISIL 本体ダンプ
.\Publish\ModdingSupportTool.exe isil "StageBattleComponent" "GameStart" --isil "D:\Games\MyGame"  # ISIL メソッドロジックとフィールドオフセット
.\Publish\ModdingSupportTool.exe search-isil "InvokeHideBms" --type "SpecialSongManager"    # ISIL 高速テキスト検索
.\Publish\ModdingSupportTool.exe template "D:\Games\MyGame" "MyMod" --out "D:\Mods\MyMod"
.\Publish\ModdingSupportTool.exe help
```

---

## 📂 リポジトリ構成

```
modding-support-tool/
├── .claude-plugin/marketplace.json   # Claude Code プラグインマーケットプレイス（→ agent/）
├── agent/                            # 🤖 AI エージェントプラグイン（スキル MD の原本、exe に内蔵）
│   ├── .claude-plugin/plugin.json    #   Claude Code プラグインマニフェスト
│   ├── plugin.json                   #   Antigravity プラグインマニフェスト
│   └── skills/melonloader-mod-reference/   # SKILL.md + references/*.md
├── docs/                             # 📚 ドキュメント
├── ModdingSupportTool/               # 💻 C# アプリケーション（.NET 10、Avalonia）
│   ├── Agent/                        #   MCP サーバー、エージェントインストーラー、共通ツールキット
│   ├── Cli/                          #   サブコマンド CLI
│   ├── Core/                         #   判別・ダンパー・アウトライナー・リファレンスのインデックス/パッチ/テンプレート
│   ├── Services/ ViewModels/ Views/  #   ダンプサービス、MVVM GUI
│   └── Program.cs                    #   GUI / CLI / MCP のエントリーポイント
├── run_dump.bat · publish.bat
└── ModdingSupportTool.slnx
```

---

## 📚 ドキュメント

- 🧠 [**コアロジック（`docs-ja/core-logic.md`）**](docs-ja/core-logic.md) — 判別・ダンプ・アウトライン・インデックス・パッチ生成・MCP・インストーラーの動作原理と性能値
- 🧾 [**コードスニペット（`docs-ja/code-snippets.md`）**](docs-ja/code-snippets.md) — CLI/MCP の使用例、出力例、生成コード、内部実装の要となるコード
- 📐 [アーキテクチャ（`docs-ja/architecture.md`）](docs-ja/architecture.md) — 構成図とパイプラインの図
- 🎮 [使い方（`docs-ja/usage.md`）](docs-ja/usage.md) — GUI、CLI、ドラッグ＆ドロップ、エージェント連携
- 📁 [ファイル構成（`docs-ja/file-structure.md`）](docs-ja/file-structure.md) — フォルダ・ファイルごとの役割

---

## 🛠️ 必要環境

- **.NET 10 SDK/ランタイム**（`publish.bat` の配布版は framework-dependent のため、実行する PC に .NET 10 ランタイムが必要）
- **Windows 10/11 x64**
- Mono の逆コンパイル：`ilspycmd`（`dotnet tool install -g ilspycmd`）
- MOD のビルド（テンプレート）：Il2Cpp は `net6.0`、Mono は `net472`/`net35` ターゲットをビルドできる .NET SDK

```powershell
dotnet publish ModdingSupportTool/ModdingSupportTool.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o Publish
```
