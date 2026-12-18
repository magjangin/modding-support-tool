[한국어](../docs/architecture.md) · [English](../docs-en/architecture.md) · [日本語](../docs-ja/architecture.md) · [简体中文](../docs-zh-CN/architecture.md)

> このドキュメントは韓国語版の翻訳です。

# アーキテクチャおよび動作パイプライン (Architecture & Pipeline)

このドキュメントでは、`Modding Support Tool` の構造とパイプラインを図解で説明します。各段階の詳細なルールは [core-logic.md](core-logic.md) に記載しています。

> 対象範囲: Unity（Mono/Il2Cpp）ゲームに **MelonLoader で注入する MOD DLL** を作成する際に参照する C# リファレンスを生成します。Unreal Engine は UE4SS、ネイティブのリバースエンジニアリングは Ghidra/IDA などの別ツールを使用してください。

---

## 1. システム全体構成図

```mermaid
flowchart TD
    subgraph Entry ["エントリーポイント (Program.cs)"]
        GUI["Avalonia GUI<br/>(MainWindow / MainViewModel)"]
        CLI["CLI サブコマンド<br/>(CliRunner)"]
        MCP["MCP サーバー stdio<br/>(McpServer)"]
    end

    subgraph Agents ["AI エージェント"]
        Claude["Claude Code"]
        Agy["Antigravity (agy)"]
        Gemini["Gemini CLI"]
    end

    subgraph Toolkit ["共通ツールキット (ModdingToolkit)"]
        Plan["DumpService.Plan<br/>判別 · エンジン · 入力補正"]
        Dump["DumpService<br/>ダンプ実行"]
        Index["ReferenceIndex<br/>インデックス · 検索 · 宣言読み取り"]
        Patch["HarmonyPatchGenerator"]
        Template["MelonModTemplate"]
    end

    subgraph Engines ["ダンプエンジン"]
        Sig["BuiltinSignatureDumper<br/>(Il2Cpp スケルトン)"]
        Ilspy["ilspycmd<br/>(Mono 全ソース)"]
        Outliner["RoslynOutliner<br/>(_Outline)"]
    end

    subgraph Output ["出力 (Decompiled/...)"]
        Files["#60;モジュール#62;/#60;Namespace#62;/#60;Type#62;.cs"]
        OutlineFiles["*_Outline/#60;モジュール#62;/..."]
        Manifest["reference.json"]
    end

    Installer["AgentInstaller<br/>スキル MD インストール + MCP 登録"]

    Claude & Agy & Gemini -- "stdio JSON-RPC" --> MCP
    GUI --> Plan
    CLI --> Toolkit
    MCP --> Toolkit
    Plan --> Dump
    Dump --> Sig --> Files
    Dump --> Ilspy --> Files
    Ilspy --> Outliner --> OutlineFiles
    Dump --> Manifest
    Files & OutlineFiles & Manifest --> Index
    Index --> Patch
    GUI -- "AI エージェントにインストール" --> Installer
    CLI -- "agent install" --> Installer
    Installer -.-> Claude & Agy & Gemini
```

---

## 2. Unity バックエンド判別 ([`UnityBackendDetector.cs`](../ModdingSupportTool/Core/Detection/UnityBackendDetector.cs))

```mermaid
flowchart TD
    Start["入力パス（ファイルまたはフォルダ）"] --> CheckPath{"単一ファイルか？"}

    CheckPath -- "DLL" --> CheckParent["パスに Il2CppAssemblies を含むか？<br/>なければ上位フォルダ（Game_Data、ゲームルート）へ委譲"]
    CheckPath -- "フォルダ" --> ScanDir["ディレクトリ解析"]
    CheckParent --> ScanDir

    ScanDir --> Check1{"MelonLoader/Il2CppAssemblies?"}
    Check1 -- Yes --> Il2CppFound["Il2Cpp 確定<br/>（そのフォルダをダンプ）"]
    Check1 -- No --> Check2{"*_Data/il2cpp_data/Metadata/<br/>global-metadata.dat?"}
    Check2 -- Yes --> Il2CppFound2["Il2Cpp 確定<br/>（MelonLoader/Il2CppAssemblies に補正）"]
    Check2 -- No --> Check3{"GameAssembly.dll +<br/>UnityPlayer.dll?"}
    Check3 -- Yes --> Il2CppFound2
    Check3 -- No --> Check4{"*_Data/Managed/<br/>Assembly-CSharp.dll?"}
    Check4 -- Yes --> MonoFound["Mono 確定<br/>（ilspycmd、Managed に補正）"]
    Check4 -- No --> Check5{"MonoBleedingEdge?"}
    Check5 -- Yes --> MonoFound
    Check5 -- No --> Unknown["Unknown<br/>（ツールキット: Unreal なら UE4SS を案内）"]
```

- ゲームルートのスキャンは最大深度 8、**最大 4,000 フォルダ**で停止し、`CancellationToken` でキャンセルできます。
- GUI はパス入力を 300ms デバウンスした後にバックグラウンドで判別します。

---

## 3. Il2Cpp: 内蔵 SignatureDumper パイプライン ([`BuiltinSignatureDumper.cs`](../ModdingSupportTool/Core/BuiltinSignatureDumper.cs))

```mermaid
flowchart LR
    A["Il2CppAssemblies/<br/>Assembly-CSharp.dll"] --> B["回収可能な ALC へ<br/>LoadFromStream<br/>（ファイルロックなし）"]
    B --> C["依存関係解決<br/>net6 → net472 → net35 → SupportModules<br/>（名前別キャッシュ）"]
    C --> D["GetTypes()<br/>MethodInfoStoreGeneric_* 除外"]
    D --> E["型ごとの並列解析<br/>NativeField/MethodInfoPtr_*,<br/>IntPtr コンストラクタ除外"]
    E --> F["using 生成 · 名前衝突時は<br/>名前空間を付与"]
    F --> G["パスを順次決定 →<br/>並列書き込み"]
    G --> H["#60;モジュール#62;/#60;Namespace#62;/#60;Type#62;.cs<br/>+ reference.json"]
    G -. "FileWritten コールバック" .-> I["メモリインデックス (MCP)"]
```

- Il2CppInterop アセンブリはすべてのメンバーを `public` として公開するため、元のアクセス修飾子は判別できません。
- 名前衝突の判定はダンプを実行した .NET ランタイムの基本ライブラリを基準とします。そのため、アプリ（.NET 10）とスタンドアロン SignatureDumper（.NET 8）の表記がまれに異なる場合があります（同一ランタイムなら出力は同一）。
- ダンプ前に `<出力>/<モジュール>` フォルダを空にし、ゲームアップデートで消えた型の古いファイルが残らないようにします。

---

## 4. Mono: ilspycmd + AI アウトライン

```mermaid
flowchart LR
    A["*_Data/Managed/<br/>Assembly-CSharp.dll"] --> B["ilspycmd -p --nested-directories<br/>（出力フォルダを先に空にする）"]
    B --> C["#60;モジュール#62;/ 全ソース + .csproj"]
    C --> D["RoslynOutliner<br/>（ファイル並列、本体 → ;）"]
    D --> E["*_Outline/#60;モジュール#62;/ アウトライン"]
    C & E --> F["reference.json<br/>(hasMethodBodies: true)"]
```

- `ilspycmd` の標準出力／標準エラーは非同期でログへ流し、キャンセルするとプロセスツリー全体を終了します。
- 引数は `ProcessStartInfo.ArgumentList` で渡すため、空白や引用符を含むパスでも安全です。

---

## 5. エージェント ↔ MCP サーバーの流れ

```mermaid
sequenceDiagram
    participant A as AI エージェント
    participant S as ModdingSupportTool.exe mcp
    participant G as ゲームフォルダ
    A->>S: initialize (protocolVersion)
    S-->>A: serverInfo, tools capability, instructions
    A->>S: tools/call detect_unity_backend(path)
    S->>G: 判別 (Il2CppAssemblies, app.info)
    S-->>A: Il2Cpp · MelonLoader 導入済み · ダンプ入力/エンジン
    A->>S: tools/call dump_game_reference (progressToken)
    S-->>A: notifications/progress ...
    S-->>A: 出力フォルダ · インデックス要約（既定リファレンスとして記憶）
    A->>S: search_reference / read_reference_type
    S-->>A: 1行シグネチャ + ファイル:行 / 宣言コード
    A->>S: generate_harmony_patch · generate_melon_mod_project
    S-->>A: パッチコード · .csproj + Core.cs
    Note over A: dotnet build →（ユーザー確認後）Mods コピー → Latest.log 確認
```

---

## 6. エージェントインストールフロー ([`AgentInstaller.cs`](../ModdingSupportTool/Agent/AgentInstaller.cs))

```mermaid
flowchart TD
    Cmd["agent install / GUI ボタン"] --> Src{"スキルの取得元"}
    Src -- "既定" --> Emb["exe 内蔵リソース<br/>(agent/skills/**)"]
    Src -- "--source github / URL" --> Http["HTTP ダウンロード"]
    Src -- "--source #60;フォルダ#62;" --> Dir["ローカルフォルダ"]
    Emb & Http & Dir --> Clients["対象エージェント<br/>（指定または自動検出）"]
    Clients --> Skill["スキルフォルダへ SKILL.md + references を書き込み<br/>マーカー(.modding-support-tool.json) + local-install.md"]
    Clients --> Mcp{"MCP 登録"}
    Mcp -- "Claude ユーザー" --> ClaudeCli["claude mcp add --scope user"]
    Mcp -- "Gemini ユーザー" --> GeminiCli["gemini mcp add --scope user"]
    Mcp -- "Antigravity / プロジェクト" --> Merge["JSON マージ<br/>（他キー保持 · バックアップ · アトミック置換）"]
```
