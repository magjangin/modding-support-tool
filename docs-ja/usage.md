[한국어](../docs/usage.md) · [English](../docs-en/usage.md) · [日本語](../docs-ja/usage.md) · [简体中文](../docs-zh-CN/usage.md)

> このドキュメントは韓国語版の翻訳です。

# 使い方ガイド (Usage Guide)

`Modding Support Tool` の使い方（GUI、ドラッグ＆ドロップ、CLI、AI エージェント連携、独立プロジェクトのエクスポート）を案内します。

> このツールは Unity（Mono/Il2Cpp）ゲームに **MelonLoader で注入する MOD DLL** を作成する際に参照するリファレンスを生成します。
> Unreal Engine ゲームは **UE4SS**、Il2Cpp メソッド本体・ネイティブバイナリ解析は Cpp2IL / Il2CppDumper + Ghidra・IDA などを使用してください。

---

## 1. GUI

### 起動
- `Publish\ModdingSupportTool.exe` を引数なしで実行するか、開発中は `dotnet run --project ModdingSupportTool` を実行します。

### 手順
1. **入力パスの指定** — `[폴더 선택]`（フォルダ選択）／`[DLL 파일 선택]`（DLL ファイル選択）またはリズムゲームプリセットボタンをクリックします。（この PC に存在しないプリセットは無効化され、マウスを乗せるとパスが表示されます）
2. **エンジン判別の確認** — 入力を止めると少ししてバックグラウンドで判別し、`Unity IL2CPP`／`Unity Mono` バッジと根拠を表示し、エンジンと入力フォルダ（例: `MelonLoader/Il2CppAssemblies`, `*_Data/Managed`）を自動で合わせます。
3. **オプション**
   - SignatureDumper: `Il2CppInterop 내부 멤버도 출력`（Il2CppInterop 内部メンバーも出力 — 既定ではオフ。MOD 作成には不要で出力がほぼ倍増します）
   - ilspycmd: プロジェクトファイル（`-p`）、名前空間フォルダ分割、**AI アウトライン同時生成**
4. **`[덤프 시작]`（ダンプ開始）** — ログ欄に進捗が表示され、完了すると出力フォルダに結果と `reference.json` が作成されます。
   - 既定の出力先: リポジトリ内で実行すると `<リポジトリ>/Decompiled`、配布版のみの場合は exe の隣の `Decompiled`

### AI エージェント連携領域
- **`[🤖 AI 에이전트에 설치]`（AI エージェントにインストール）** — この PC で検出された Claude Code・Antigravity・Gemini CLI にスキルをインストールし、MCP サーバーを登録します。エージェントを再起動すると反映されます。
- **`[연동 상태]`（連携状態）** — エージェント別のスキル・MCP 登録状態をログに出力します。
- **MCP コマンド** — 他の MCP クライアントへ手動登録する際にコピーして使うコマンドです。

### 状態表示・ショートカット・コピー
- **判別バッジの色** — `Unity IL2CPP`/`Unity Mono` は緑、`未検出`・`判別失敗` はオレンジに変わり、手動でエンジンを選ぶ必要がある状況がすぐ分かります。
- **ステータス行の色** — 実行中は青、成功は緑、失敗は赤みのあるオレンジです。ダンプ・ISIL ダンプが終わると所要時間も表示します（例: `덤프 완료 (12.3초)`）。音の通知がなくても色と文言で結果を区別できます。
- **ショートカット** — `Ctrl + Enter` でダンプ開始、`Esc` で作業中止。
- **[복사]**（MCP コマンドの横）— MCP サーバー起動コマンドをクリップボードに入れます。**[로그 복사]** — ログ全体をクリップボードに入れます（不具合報告・エージェントへの貼り付け用）。
- **ログの自動スクロール** — 一番下を見ているときだけ新しいログに追従します。上にスクロールして読んでいる間は引き戻さず、再び一番下まで下げると追従を再開します。
- **ドラッグ＆ドロップ** — ゲームフォルダや DLL をウィンドウのどこかにドロップすると入力パス欄に入り、エンジン判別が再実行されます。ダンプ中は受け付けず、この PC のフォルダ・ファイルでなければステータス行に失敗として表示します。

---

## 2. ドラッグ＆ドロップ / ダブルクリック ([`run_dump.bat`](../run_dump.bat))

- ゲームのインストールフォルダまたは `Assembly-CSharp.dll` を `run_dump.bat` の上にドラッグ＆ドロップすると、判別後に `Decompiled/` へダンプします。
- ダブルクリックすると、この PC に存在する最初のプリセットパスをダンプします。
- `run_dump.bat [入力パス] [出力フォルダ] [対象DLL一覧]` としても実行できます。

---

## 3. CLI

```powershell
ModdingSupportTool.exe help
```

### ダンプ
```powershell
# 新形式
ModdingSupportTool.exe dump "H:\muse dash hwa" ".\Decompiled\MuseDash"
ModdingSupportTool.exe dump "D:\Games\MyGame" --engine ilspy --no-outline
ModdingSupportTool.exe dump "D:\Games\Il2CppGame" --keep-interop

# 旧形式（そのまま動作）
ModdingSupportTool.exe --cli
ModdingSupportTool.exe "H:\muse dash hwa\MelonLoader\Il2CppAssemblies" ".\MyOutput" "Assembly-CSharp.dll"
ModdingSupportTool.exe -i "H:\steam\steamapps\common\A Short Hike" -o ".\Decompiled" -t "Assembly-CSharp.dll"
ModdingSupportTool.exe --outline ".\Decompiled\Assembly-CSharp" ".\Decompiled_Outline\Assembly-CSharp"
```

### リファレンス照会とコード生成（`--ref <ダンプフォルダ>`、省略時は既定出力フォルダ）
```powershell
ModdingSupportTool.exe detect "H:\muse dash hwa"
ModdingSupportTool.exe refs ".\Decompiled\MuseDash"
ModdingSupportTool.exe search "PlayerController" --ref ".\Decompiled\MuseDash"
ModdingSupportTool.exe search "*Score*" --kind method --ns Il2CppAssets --ref ".\Decompiled\MuseDash"
ModdingSupportTool.exe search "MoveNext" --include-generated --ref ".\Decompiled\MuseDash"
ModdingSupportTool.exe type "AccountCanvas" --member "OnBtnLoginClick" --ref ".\Decompiled\MuseDash"
ModdingSupportTool.exe patch "AccountCanvas" "OnBtnLoginClick" --kind postfix --ref ".\Decompiled\MuseDash"
ModdingSupportTool.exe closures "AccountCanvas" "OnBtnLoginClick" --dummy "H:\muse dash hwa" --ref ".\Decompiled\MuseDash"
ModdingSupportTool.exe template "H:\muse dash hwa" "MyFirstMod" --author "me" --out "D:\Mods\MyFirstMod"
```

### フックが引っかからないとき: 2 段階エスカレーションと `closures` (Mono / Il2Cpp)
基本ダンプと `search`（既定でコンパイラ生成のラムダ・クロージャ・ステートマシンを除外）だけでほとんどの Harmony パッチを作成できます。`type`/`patch` でコルーチンやラムダが検出されエスカレーションのヒントが表示された場合や以下の状況では、`closures` で解析したうえでラムダや `MoveNext` 名をそのまま `patch` に渡して専用パッチコードを生成します。

- **Mono**: `*_Data/Managed` からラムダ・クロージャ・コルーチンの IL 要約（呼び出し・文字列・フィールド・分岐）を抽出し、`patch` が `TargetMethod()` + アップデート耐性のある動的探索フォールバックコードを生成します。
- **Il2Cpp**:
  - パッチが見当違いの場所でも実行される → `⚠ ICF`: リンカが同一の機械語を 1 つのアドレスに統合しており、Il2CppInterop のパッチはそのネイティブアドレスに掛かります（`patch` が ICF ガードを追加）。
  - コルーチン／async メソッドをパッチしたが本体が捉えられない → `→ 본문은 <X>d__N.MoveNext`（本体は `<X>d__N.MoveNext`）と状態・ローカル変数フィールドオフセット（`patch` が `__state` 追跡テンプレートを生成）。
  - ラムダやローカル関数をパッチしたい → Harmony で使う実際の Interop 名（改名された `Method_Private_..._0` を含む）と ISIL 1 行要約。Interop に未公開のメソッドは `patch` が `NativeHook` テンプレートを生成します。

`--dummy` にはゲームフォルダを指定することを推奨します。MelonLoader が作成した `MelonLoader/Dependencies/Il2CppAssemblyGenerator/Cpp2IL/cpp2il_out` を探し、隣の `MelonLoader/Il2CppAssemblies` からメソッドトークンで実際の Interop 名を確定します（`Il2CppAssemblies에서 확인` / Il2CppAssemblies で確認）。Il2CppDumper 出力の `DummyDll` フォルダのみを指定すると名前は規則推定となり、ローカル関数には `⚠ 추정`（推定 — 実際の名前とほぼ異なる）の警告が付きます。このとき同一ゲームのダンプ（`--ref`、省略時は `reference.json` のゲームルートが一致するダンプ）があればラムダ名は確定できます。

### メソッドロジックを読むとき: `dump-isil` / `isil` / `search-isil` (Il2Cpp)
Il2Cpp 基本ダンプにはメソッド本体がありません。分岐・計算・フィールド代入を確認したいときは、MelonLoader がダウンロード済みの Cpp2IL で ISIL テキストをダンプして読みます。

```powershell
ModdingSupportTool.exe dump-isil "H:\muse dash hwa"                                # <ゲーム>/IsilDump 生成（約 30 秒）
ModdingSupportTool.exe isil "StageBattleComponent" --isil "H:\muse dash hwa"       # メソッド一覧 + フィールドオフセット
ModdingSupportTool.exe isil "StageBattleComponent" "GameStart" --isil "H:\muse dash hwa"
ModdingSupportTool.exe isil "SpecialSongManager.HideBmsInfo" --isil "H:\muse dash hwa" # 入れ子型（ファイルは Outer_NestedType_Inner.txt）
ModdingSupportTool.exe search-isil "InvokeHideBms" --type "SpecialSongManager" --isil "H:\muse dash hwa"
```

- `isil` はフィールドオフセット表（`@0x28 invokeType`）を併せて表示するため、ISIL の `[rbx+0x28]` のような参照をすぐ読み取れます。メソッド名が完全一致するものがあればそれだけを、なければシグネチャにその文字列を含むものを表示します。
- `search-isil` は大文字・小文字を区別しない単純文字列検索（正規表現ではない）です。結果はゲームコード（Assembly-CSharp）優先、ファイル・行順で**常に同一**になり、`--type` がなければ `UnityEngine*`・`mscorlib` はスキップします。既定は 30 件、`--limit` で最大 500 件。
- `--isil` を省略すると、同一プロセス（MCP）の最後の `dump-isil` 結果 → リファレンス（`reference.json`）のゲームルートの順に探します。

### コマンドの打ち間違いとオプション値の検査
- パスでもオプションでもない短い単語（例: `serach`）は旧ダンプ形式に渡さず、`알 수 없는 명령`（不明なコマンド）と最も近いコマンド（`search`）を表示して終了コード 1 で終わります。
- `--engine`（CLI）・`engine`（MCP）は `auto | signature | ilspy`（別名 `signaturedumper`、`ilspycmd`）のみ受け付けます。不明な値は以前のように黙って `auto` にせず、エラーとして知らせます。
- `dump-isil` も `Ctrl + C` で止められ、Cpp2IL の子プロセスまで片付けてから終了コード 2 で終わります。
- 値が必要なオプションの直後に別の `--オプション` が来ても、それを値として取り込みません。以前は `search "MoveNext" --include-generated --ref ".\Decompiled\MuseDash"` で `--include-generated` が `--ref` を値として取り、パスが検索語に混ざっていました。`--include-generated` は値を取らないフラグになりました。
- `agent install` の範囲は `--scope user|project` が優先され、なければ `--project [フォルダ]`・`--project-scope` はプロジェクト範囲、`--user` はユーザー範囲です。以前は `--project-scope` を受け付けたまま無視し、ユーザー全体にインストールしていました。`--user` と `--project` を同時に指定すると終了コード 1 で知らせます。

### 終了コード
- `0`: 成功
- `1`: 入力／引数エラー（パスなし、既定パスなし、不明なオプション値）
- `2`: ユーザーによるキャンセル（`Ctrl + C`）
- `3`: ダンプ／ツール失敗（対象アセンブリを 1 つもダンプできなかった・一部失敗、`type`/`patch`/`isil` で型・メンバーが見つからない、ISIL フォルダなし、Cpp2IL 異常終了など。検索結果 0 件は失敗ではない）
  - 例: `ilspycmd` 未導入、Il2Cpp ゲームなのに `MelonLoader/Il2CppAssemblies` がまだない

出力がパイプ／ファイルにリダイレクトされていれば、そのままそちらへ出力されます。（エージェントから実行しても出力を受け取れます）

---

## 4. AI エージェント連携

### インストール（コマンド 1 回）
```powershell
ModdingSupportTool.exe agent install                                   # 検出された全エージェント、ユーザー全体
ModdingSupportTool.exe agent install --client claude                   # claude | antigravity | gemini | all（カンマ区切りで複数可）
ModdingSupportTool.exe agent install --scope project --project "D:\Mods\MyMod"
ModdingSupportTool.exe agent install --source github                   # GitHub の最新スキル MD を取得してインストール
ModdingSupportTool.exe agent install --source "https://example.com/agent"   # 同構造の別 URL
ModdingSupportTool.exe agent install --source ".\agent"                # ローカルフォルダ（ビルドなしでスキル編集をテスト）
ModdingSupportTool.exe agent install --no-mcp                          # スキルのみ
ModdingSupportTool.exe agent install --dry-run                         # プレビュー
ModdingSupportTool.exe agent status
ModdingSupportTool.exe agent uninstall --client claude
```

| エージェント | ユーザースキル | プロジェクトスキル | MCP 登録 |
| :--- | :--- | :--- | :--- |
| Claude Code | `~/.claude/skills/melonloader-mod-reference` | `.claude/skills/...` | `claude mcp add --scope user` / `.mcp.json` |
| Antigravity | `~/.gemini/config/skills/...` | `.agents/skills/...` | `~/.gemini/config/mcp_config.json`（全体のみ） |
| Gemini CLI など | `~/.agents/skills/...` | `.agents/skills/...` | `gemini mcp add --scope user` / `.gemini/settings.json` |

- インストールされるファイル: `SKILL.md`、`references/{workflow,scope,harmony-patterns,il2cpp-interop,project-setup}.md`、インストール時に生成される `references/local-install.md`（exe パス・代替 CLI コマンド）
- すでに同名のスキルが存在しても本ツールがインストールしたものでなければ触れません（`--force` で上書き）。
- JSON 設定は他の項目をそのまま残し `modding-support-tool` 項目のみを変更し、初回編集時に `*.mst-backup` を残します。
- **MCP に登録される exe パス**は現在実行中の exe です。`bin\Debug` ではなく `publish.bat` で作成した `Publish\ModdingSupportTool.exe` からインストールしてください。（exe を移動した場合は再度 `agent install`）

### プラグインとしてインストール（スキルのみ）
```text
/plugin marketplace add magjangin/modding-support-tool          # Claude Code
/plugin install modding-support-tool@modding-support-tool
agy plugin install <リポジトリ>/agent                            # Antigravity
gemini skills install https://github.com/magjangin/modding-support-tool --path agent/skills/melonloader-mod-reference
```

### エージェントへの指示例
- 「H:\muse dash hwa のゲームが Il2Cpp か確認して MelonLoader リファレンスをダンプして」
- 「リファレンスからノーツ判定メソッドを探して、Harmony Postfix で判定結果をログに出す MOD を作って」
- 「このゲーム用の MelonLoader MOD プロジェクトを作ってビルドまでして（Mods コピーは確認してから）」

エージェントはスキル（`melonloader-mod-reference`）に従って 判別 → ダンプ → 検索 → パッチ／テンプレート → ビルド の順に進め、Unreal ゲームであれば UE4SS を案内します。

---

## 5. スタンドアロン SignatureDumper のエクスポート

MOD プロジェクトから切り離した軽量なコンソールツールが必要なときに使います。

1. GUI 右上の `[📦 SignatureDumper 소스 내보내기]`（SignatureDumper ソースエクスポート）を押し、空のフォルダを選びます。
2. 生成されるファイル:
   - `SignatureDumper.csproj` (`net472;net8.0`)
   - `Program.cs`（エントリーポイント）
   - `SignatureDumper.cs` — **アプリに内蔵されたダンパーコアと同じファイル**
   - `README.md`
3. 実行:
   ```powershell
   dotnet run --framework net8.0 -- "<アセンブリフォルダ>" ".\Decompiled" "Assembly-CSharp.dll" [--keep-interop]
   ```
   - Il2Cpp（MelonLoader `Il2CppAssemblies`）は **net8.0** で実行してください。net472 ビルドは .NET 6 対象の Il2CppInterop アセンブリを読み込めず、原因を表示して失敗（終了コード 3）します。net472 は Mono ゲーム用です。
   - 終了コード: `0` 成功、`1` 引数なし／入力フォルダなし、`3` ダンプ失敗
