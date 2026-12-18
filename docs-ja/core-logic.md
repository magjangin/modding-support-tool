[한국어](../docs/core-logic.md) · [English](../docs-en/core-logic.md) · [日本語](../docs-ja/core-logic.md) · [简体中文](../docs-zh-CN/core-logic.md)

> このドキュメントは韓国語版の翻訳です。

# コアロジック (Core Logic)

このドキュメントでは、Modding Support Tool が**どのように**動作するか、各段階のルールとそう設計した理由を説明します。
使い方は [usage.md](usage.md)、コード例は [code-snippets.md](code-snippets.md) を参照してください。

> **対象範囲**: このツールは Unity（Mono/Il2Cpp）ゲームに **MelonLoader で注入する MOD DLL** を作成する際に参照する C# リファレンスを生成します。
> Unreal Engine ゲームは **UE4SS**、Il2Cpp メソッド本体・ネイティブバイナリ解析は Cpp2IL / Il2CppDumper + Ghidra・IDA など他ツールの領域です。

---

## 0. ひと目でわかる全体像

```mermaid
flowchart LR
    In["ゲームフォルダ / DLL"] --> Plan["DumpService.Plan<br/>(判別 + エンジン + 入力補正)"]
    Plan -->|Il2Cpp| Sig["BuiltinSignatureDumper<br/>スケルトン .cs"]
    Plan -->|Mono| Ilspy["ilspycmd<br/>全ソース"] --> Outline["RoslynOutliner<br/>_Outline"]
    Sig --> Manifest["reference.json"]
    Outline --> Manifest
    Manifest --> Index["ReferenceIndex<br/>(Roslyn インデックス)"]
    Index --> Tools["検索 · 宣言読み取り · Harmony パッチ · MOD テンプレート"]
    Tools --> MCP["MCP サーバー (stdio)"]
    Tools --> CLI["CLI サブコマンド"]
    MCP --> Agents["Claude Code · Antigravity · Gemini CLI"]
```

すべてのエントリーポイント（GUI、CLI、MCP）が同じ実装を使います。

| レイヤー | ファイル | 役割 |
| :--- | :--- | :--- |
| エントリーポイント | `Program.cs` | 引数なし → GUI、`mcp` → MCP サーバー、その他 → CLI |
| 判別／計画 | `Core/Detection/*`, `Services/DumpService.Plan` | バックエンド判別、エンジン選択、入力フォルダ補正、ゲームルート探索 |
| ダンプ | `Core/BuiltinSignatureDumper.cs`, `Services/DumpService.cs` | スケルトン／逆コンパイル、`reference.json` 記録 |
| アウトライン | `Core/RoslynOutliner.cs` | メソッド本体除去 |
| リファレンス | `Core/Reference/*` | インデックス・検索、Harmony パッチ、MOD テンプレート |
| エージェント | `Agent/*` | 共通ツールキット、MCP サーバー、スキル/MCP インストーラー |

---

## 1. ダンプ計画 (`DumpService.Plan`)

1 つの入力パスから「何を、どのエンジンで、どのフォルダから」ダンプするかを決定します。CLI・GUI・MCP がこの 1 つの関数を使うためルールが食い違いません。

1. パス正規化 (`Path.GetFullPath`) — `H:/game\Data` のように混在した区切り文字を整理
2. `UnityBackendDetector.Detect` — バックエンドと推奨アセンブリパス
3. エンジン選択 — Mono なら `ilspycmd`、それ以外（Il2Cpp／未確定）は `SignatureDumper`
4. 入力補正 — 推奨パスが存在する**フォルダ**なら入力をそちらへ変更（例: ゲームルート → `MelonLoader/Il2CppAssemblies`, `*_Data/Managed`）。DLL を直接選んだ場合はその DLL を維持
5. `GameLocator.Find` — 上位へ辿ってゲームルート（`*_Data`・`MelonLoader`・`UnityPlayer.dll`）を探し、`*_Data/app.info` から会社名・製品名を取得

### バックエンド判別ルール (`UnityBackendDetector`)

| 順序 | シグナル | 結果 |
| :--- | :--- | :--- |
| 1 | パスが `MelonLoader/Il2CppAssemblies` 内 | Il2Cpp |
| 2 | `*_Data/il2cpp_data/Metadata/global-metadata.dat` | Il2Cpp |
| 3 | `GameAssembly.dll` + `UnityPlayer.dll` | Il2Cpp |
| 4 | `*_Data/Managed/Assembly-CSharp.dll` など | Mono |
| 5 | `MonoBleedingEdge` ランタイム + `Managed` | Mono |
| - | なし | Unknown（MCP/ツールキットは Unreal・Godot の痕跡を見て UE4SS 等を案内） |

ゲームルートから `*_Data` を探す際は最大 8 階層、**最大 4,000 フォルダ**までで打ち切ります（ドライブルートを指定しても止まらないようにするため）。`CancellationToken` を受け取り、GUI で新しい入力が来たら前の探索をキャンセルします。

- **対象アセンブリ名の検査**: `TargetAssemblyNames`（GUI の対象欄、CLI `--targets`、MCP `targets`）は入力フォルダ内のファイル名だけを受け付けます。`..\Other.dll`・`C:\x.dll` のようにパスが混ざるとスキップし、同じ名前を二度書いても一度だけダンプします（同じモジュールフォルダを消して書き直していた問題）。
- **出力フォルダ作成失敗**: 読み取り専用ドライブや不正な文字で出力フォルダを作れない場合、例外ではなく `[오류] 출력 폴더를 만들 수 없습니다` を記録して失敗結果を返します。

---

## 2. 内蔵 SignatureDumper (`Core/BuiltinSignatureDumper.cs`)

Il2Cpp ゲームは MelonLoader が作成したプロキシアセンブリ（`Il2CppAssemblies`）のみマネージドコードとして読め、そこには**シグネチャのみがあり本体がありません。** そのためリフレクションで宣言を復元し C# スケルトンを作成します。

### 2.1 読み込み: ロックせず、一度だけ

- .NET: 回収可能な `AssemblyLoadContext` に `LoadFromStream` で読み込みます。ファイルハンドルを保持しないためダンプ中も DLL がロックされず、終了時に `Unload()` で丸ごと破棄します。
- 依存関係は `Resolving` イベントで `入力フォルダ → MelonLoader/net6 → net472 → net35 → Dependencies/SupportModules → MelonLoader` の順に探します。
- **名前別キャッシュ**: バイト列／ストリームで読み込んだアセンブリは同じ依存関係を 2 回読み込むと型の同一性が分かれるため、一度解決した名前はキャッシュから返します。並列解析中にも解決要求が来うるため `lock` で保護します。
- 型を 1 つも読めない場合は空の結果を「成功」と報告せず例外を投げます。（例: .NET Framework ビルドで .NET 6 対象の Il2CppInterop アセンブリを読もうとした際に原因を通知）

### 2.2 Il2CppInterop 配管メンバーの省略

アセンブリが `Il2CppInterop.Runtime`（旧版 `UnhollowerBaseLib`）を参照していれば Il2CppInterop プロキシとみなし、MOD 作成で使わないランタイム接続用メンバーを既定で省きます。

| 省略対象 | 理由 |
| :--- | :--- |
| `NativeFieldInfoPtr_*`, `NativeMethodInfoPtr_*` 静的 `IntPtr` フィールド | ネイティブメタデータポインタ。MOD コードから直接使わない |
| `(IntPtr pointer)` コンストラクタ、静的コンストラクタ | プロキシオブジェクト接続用 |
| `MethodInfoStoreGeneric_*` 入れ子型 | ジェネリックメソッドポインタ格納先 |

Muse Dash 基準で **59,155 メンバー省略、出力 10.1MB → 4.3MB (-57%)**。`IncludeInteropMembers`（GUI チェックボックス、CLI `--keep-interop`、MCP `include_interop_members`）で復元できます。

### 2.3 解析と書き込み

1. 型を `Namespace → Name → FullName` 順にソート
2. **型ごとの解析を並列**実行（`Parallel.For`、結果はソート順通りに配列へ格納 → 実行ごとに同じ出力）
   - 種別（class/struct/interface/enum/delegate）、アクセス修飾子、`static/abstract/sealed`、基底・インターフェース
   - フィールド（`const` 値は C# リテラル）、プロパティ（get/set 個別アクセサ、`static`/`virtual`/`override`）、イベント、コンストラクタ、メソッド（`ref/out/params`、既定値、ジェネリック）
   - `virtual` vs `override`: `NewSlot` フラグ + `GetBaseDefinition()` で区別
3. **using と名前衝突**: ファイル内に実際に登場する型だけで `using` を生成し、現在の名前空間・using・グローバルのうち 2 か所以上に同名があれば名前空間を付与します。（例: `Il2CppSystem.Object` vs `UnityEngine.Object`）
4. **パス決定は順次、書き込みは並列**: 大文字・小文字のみ異なるパスには `_2` 接尾辞を付けますが、これは順序依存のためパスは先に順次決定し、ファイル書き込みのみ並列に行います。
5. グローバル型は `Global/` フォルダに置きつつ **`namespace` ブロックなし**で書き出します。（仮の `Global` 名前空間を付けると MOD コードが `using Global;` を真似してエラーになるため）

### 2.4 リテラル表記

| 値 | 出力 | 理由 |
| :--- | :--- | :--- |
| `float` | `1.5707964F` | 接尾辞がないと C# 定数としてコンパイル不可。`"R"` 書式は値を正確に復元 |
| `double` | `"R"` 書式 | ランタイムごとに異なる既定表記の代わりにラウンドトリップ可能な表記 |
| `decimal` | `1.5M` | 接尾辞必須 |
| `NaN`／無限大 | `float.NaN`, `double.PositiveInfinity` | 数値リテラルで表現不可 |
| 文字列／文字 | 引用符 + エスケープ | `\n`, `\0`, 制御文字 `\uXXXX` |

### 2.5 アプリと独立プロジェクトが同じソースを使う仕組み

`BuiltinSignatureDumper.cs` は csproj 上で**コンパイル対象であると同時に埋め込みリソース**（`Export/SignatureDumper.cs`）です。「SignatureDumper ソースエクスポート」はこのリソースをそのまま使い `net472;net8.0` プロジェクトを作成します。そのためこのファイルは net472 でもコンパイルできるよう最新 BCL 専用 API を使わず、読み込み方式のみ `#if NETFRAMEWORK` で分岐します（.NET Framework は `AppDomain.AssemblyResolve` + `Assembly.Load(byte[])`）。
検証: 同一入力でアプリ出力とエクスポートした net8.0 ツールの出力が**ファイル単位で完全に一致**します。

---

## 3. Roslyn AI アウトライン (`Core/RoslynOutliner.cs`)

Mono ゲームは ilspycmd で本体まで逆コンパイルするためファイルが大きくなります。アウトラインは**宣言のみを残し**、エージェントが少ないトークンで構造を把握できるようにします。出力形式は SignatureDumper スケルトンと同じ `宣言;` 形式のため、エージェントは両者を同じように読めます。

| 元コード | アウトライン |
| :--- | :--- |
| `void Awake() { ... }`（複数行） | `void Awake();` |
| `public X() : base(1) { ... }` | `public X() : base(1);` |
| `public int Score => m_score + 10;` | `public int Score { get; }` |
| `get { return x; } set { x = value; }`（複数行） | `{ get; set; }` 1 行 |
| フィールド、属性、ドキュメントコメント、`using` | そのまま |

実装ルール:

- `CSharpSyntaxRewriter` でメソッド・コンストラクタ・デストラクタ・演算子を訪問する際、**`base.VisitXxx` を呼びません。** どうせ捨てる本体の中まで再構築しないため高速で、本体内のローカル関数やラムダも同時に消えます。
- 本体直前のトークン（通常 `)`）の改行を消し、元の宣言末尾の改行を新しい `;` の後ろに移して行構造を保ちます。
- ドキュメントコメントを構造としてパースしないオプション（`DocumentationMode.None`）でパースコストを削減します。コメントテキストはそのまま保持されます。
- ファイル単位の**並列処理**（`Parallel.ForEachAsync`）、統計は `Interlocked` で集計。
- 各ファイルの先頭に `// [AI outline] ...` を 1 行入れ、ファイル単体を開いたエージェントにも本体省略が伝わるようにします。

KALPA（1,177 ファイル）基準: **2.55 秒 → 0.77 秒**、行数 108,465 → 40,398（62.8% 削減）、文字数 3.2M → 1.0M（**68.9% 削減**、トークンは文字数に比例）。

---

## 4. `reference.json`

ダンプ出力フォルダのルートに記録するマニフェストです。モジュールをダンプするたびに同名モジュールのみを置き換えます。

- ゲーム名・ルート・会社／製品名（`app.info`）、バックエンド
- モジュール別エンジン、元 DLL、相対パス、アウトラインパス、本体有無、ファイル数、省略した Il2CppInterop メンバー数

エージェント（MCP/CLI）はこのファイルによりリファレンス種別を推測なしで把握でき、インデックスキャッシュの更新基準（更新日時）としても使います。

- **安全な書き込み**: `reference.json` は `reference.json.tmp` に書いてから置き換えるため、書き込み中に中断しても半端なファイルが残りません。
- **読めないファイルの保存**: 既存の `reference.json` が壊れていて読めない場合、上書き前に `reference.json.bak` として残します。`"modules": null` のように手で編集したファイルも空リストとして読みます。

---

## 5. リファレンスインデックス (`Core/Reference/ReferenceIndex.cs`)

数千個の `.cs` をエージェントが直接 grep/read するとトークンと時間を多く消費します。そのため宣言だけをメモリ上にインデックス化します。

- **ルート正規化**: `X_Outline` やモジュールフォルダ（`X/Assembly-CSharp`）を渡しても `reference.json` があるダンプのルートを探します。
- **パース対象**: アウトラインがあれば同一相対パスのアウトラインをパース（小さくて速い）、なければ原本。
- **並列 Roslyn パース** + `CSharpSyntaxWalker`。型は再帰で辿り、メンバーノードの中へは降りません（本体無視）。
- スケルトンの `// Nested in: Outer` コメントを読み取り、入れ子型を `Outer.Inner` として復元 → `typeof(Outer.Inner)` にそのまま使えます。
- メンバーのシグネチャは複数行パラメーターを 1 行に圧縮して保存。
- **キャッシュ**: ルートごとにプロセス内キャッシュし、`reference.json` の更新日時が変わったら再構築します。
- **ダンプ直後のメモリインデックス**: 書き出したばかりの数千ファイルを初めて開くときはウイルス対策のリアルタイム検査などで数秒かかります（実測: 同インデックスの初回読み込み 4.0 秒、以降 0.64 秒）。そのためダンパー・アウトライナーが書き込み時に内容も渡し（`FileWritten` コールバック）、MCP ダンプはその内容からインデックスを作ります → **0.18 秒**。

### 検索スコア

| 一致 | スコア |
| :--- | :--- |
| 大文字・小文字を含めて一致 | 100 |
| 大文字・小文字を無視して一致 | 98 |
| `.クエリ` で終わる（`Type.Member`、名前空間省略） | 90 |
| 前方一致 | 70 |
| 部分一致（前方にあるほど高得点） | 30〜50 |
| スペース区切りの全単語を含む | 40 |
| `*` / `?` ワイルドカード | 60 |

- 型は同スコアのメンバーより先頭に、コンパイラ生成型（`<>c`, `__c`, `_d__N`, `DisplayClass`）は **-40 点**で後ろへ回します（除外はしません: コルーチン `MoveNext` のパッチで必要になるため）。
- 結果は `[種別] フルネーム — シグネチャ` + `相対パス:行` で、エージェントは必要なファイル位置だけを受け取ります。

### 宣言読み取り

`read_reference_type` はファイルを再パースして対象型ノードのみを返します。既定はアウトライン、`member` を指定するとそのメンバーのみ**全ソースから**（Mono は本体込みで）読みます。インデントは取り除き `max_chars`（既定 40,000 文字）で切り詰めます。

---

## 6. Harmony パッチ生成 (`HarmonyPatchGenerator`)

リファレンスの実宣言から HarmonyX パッチクラスを作成します。名前を推測しないためタイプミスやオーバーロードの誤りが減ります。

| 状況 | 生成ルール |
| :--- | :--- |
| public メソッド | `[HarmonyPatch(typeof(T), nameof(T.M))]` |
| 非公開メソッド (Mono) | `nameof` の代わりに `"M"` 文字列 |
| 複数オーバーロード | オーバーロードごとに 1 クラス、`new Type[] { ... }` で指定 |
| `ref`/`out`/`in` 引数 | パッチ引数は `ref`、オーバーロード指定時は `ArgumentType.Ref/Out` |
| コンストラクタ (`.ctor`) | `MethodType.Constructor`、パラメーターがあれば型配列必須、Postfix |
| プロパティ | getter → `MethodType.Getter` + `ref T __result`、setter → `MethodType.Setter` + `value` |
| static | `__instance` なし |
| アクセス不可の型 | `[HarmonyPatch]` + `TargetMethod()` + `AccessTools.TypeByName("Ns.Outer+Inner")`、`__instance` は `object` |
| ジェネリックメソッド／型 | 警告コメント + `MakeGenericMethod` 案内 |
| `typeof(T?)` | 値型（`int?`）のみ `?` を残し、参照型 `string?` は `?` を除去（コンパイルエラー防止） |

元ファイルの `using` と型の名前空間を一緒に入れるため、生成コードをそのまま貼り付けても名前が解決されます。
Il2Cpp ならインライン化・Transpiler 不可・`TryCast` などの注意点を、Mono なら `___フィールド` 注入案内を添えます。

- **空のメンバー名**: メンバー名の前後の空白を除いたうえで空なら「名前が空です」と知らせます。以前は類似メンバーの案内に型の全メンバーが出ていました。

---

## 7. MelonLoader MOD テンプレート (`MelonModTemplate`)

ゲームフォルダを確認し、**実際に存在するパス**で `.csproj` を生成します。

| | Il2Cpp | Mono |
| :--- | :--- | :--- |
| TargetFramework | `net6.0` | `MelonLoader/net472` に MelonLoader.dll があれば `net472`、なければ `net35` |
| ローダー | `MelonLoader/net6/{MelonLoader,0Harmony}.dll` | `MelonLoader/net472\|net35/{MelonLoader,0Harmony}.dll` |
| ゲーム参照 | `Il2CppAssemblies/{Il2Cpp*,UnityEngine*,Unity.*,Assembly-CSharp*}.dll` + Il2CppInterop | `*_Data/Managed/{UnityEngine*,Unity.*,Assembly-CSharp*}.dll` |

- ワイルドカード参照で必要な Unity モジュールを漏れなく含めつつ、Mono の `mscorlib`/`System*`/`netstandard` は入れずに重複定義を避けます。
- すべての参照は `Private="false"`（ゲーム内既存の DLL を出力へコピーしない）。
- `MelonGame` の値は `app.info` の会社名・製品名。異なると MelonLoader が MOD を読み込みません。
- `CopyToMods` は既定で `false` — ゲームフォルダへ触れる操作はユーザーが有効化します。

検証: Muse Dash（Il2Cpp）と KALPA（Mono）でテンプレート + 生成パッチが**警告・エラー 0 件でビルド**され、DLL にパッチクラスと `MelonGame` 属性が入ります。

---

## 8. MCP サーバー (`Agent/Mcp/McpServer.cs`)

外部 SDK なしの行単位 JSON-RPC 2.0（stdio）で実装しています。

- **プロトコル交渉**: クライアントが要求したバージョンが対応一覧（`2025-11-25`, `2025-06-18`, `2025-03-26`, `2024-11-05`）にあればそのまま、なければ最新バージョンで応答
- メソッド: `initialize`, `ping`, `tools/list`, `tools/call`, `notifications/cancelled`、空の `resources/list`・`prompts/list`
- **並行処理**: 行ごとに `Task.Run` でスレッドプールに投げるため、重い処理中でも `ping`／キャンセルを受け付けます。ツールハンドラーの多くが同期コードなのでそのまま呼ぶと読み取りループが止まります（以前のバグ: `search_isil` 実行中に `ping` が完了まで待機）。応答書き込みは `SemaphoreSlim` で直列化
- **キャンセル**: `notifications/cancelled` の `requestId` で該当呼び出しの `CancellationTokenSource` をキャンセル
- **進捗通知**: `_meta.progressToken` があればダンプログを `notifications/progress` で送信（300ms 間隔制限）
- **stdout 保護**: MCP モードではコンソールを接続せず、`Console.Out` を stderr へ切り替えてプロトコル以外の出力が混ざらないようにします
- **エラーの区別**: ツール実行エラーと **入力検証エラー（必須引数不足、不明な `engine` 値など）** は JSON-RPC エラーではなく `isError: true` の結果として返します（MCP 2025-11-25 の推奨。モデルがメッセージを読んで引数を直して再呼び出しできる）。不明なツール名と文字列でない `name` だけが `-32602` のプロトコルエラーです。文字列でない `protocolVersion` は最新バージョンで交渉します
- **進捗の終了**: ツールが応答を返した後は、そのリクエストの `notifications/progress` を送りません。複数の出力コールバックが同時に来ても 300ms ごとに一度だけ送ります
- **ログの同期**: リクエストを並列処理するため、stderr のログライターを `TextWriter.Synchronized` で包みます
- **ツール注釈・スキーマ**: `readOnlyHint` に加えて `destructiveHint`（ダンプ・ISIL ダンプ・`overwrite` できるテンプレートのみ true）と `idempotentHint` を明示し、入力スキーマに `default`・`minimum`・`maximum` を載せます

- **バッチ検査**: 空のバッチ（`[]`）とバッチ内のオブジェクトでない項目には、JSON-RPC 2.0 どおりそれぞれ `-32600 Invalid Request` で応答します。以前は黙って捨てたため、クライアントが応答を待ち続けました。
- **同じ id の要求**: 同じ id の要求が重なっても、先に終わった要求が後の要求のキャンセル項目を消しません（`notifications/cancelled` が引き続き動作）。
- **進捗通知の文言**: 200 文字の切り詰めがサロゲートペアを分断しないよう `TextCut.Head` を使います。

---

## 9. エージェントインストーラー (`Agent/AgentInstaller.cs`)

| エージェント | ユーザースキル | プロジェクトスキル | MCP |
| :--- | :--- | :--- | :--- |
| Claude Code | `~/.claude/skills` | `.claude/skills` | ユーザー: `claude mcp add --scope user` / プロジェクト: `.mcp.json` |
| Antigravity | `~/.gemini/config/skills` | `.agents/skills` | `~/.gemini/config/mcp_config.json` |
| Gemini CLI など | `~/.agents/skills` | `.agents/skills` | ユーザー: `gemini mcp add --scope user` / プロジェクト: `.gemini/settings.json` |

- **スキルの取得元**: 既定は exe に埋め込まれた `agent/skills/**`（ビルド時に埋め込み）。`--source github`（または URL）なら同じファイル一覧を HTTP で取得し、フォルダ指定ならそのフォルダのファイルを使用します。
- **上書き保護**: インストールしたスキルフォルダには `.modding-support-tool.json` マーカーを残します。同名フォルダがあってもマーカーがなければ（ユーザー作成スキル）`--force` なしでは触れません。マーカーがあれば一度消してから書き直し、旧バージョンのファイルが残らないようにします。
- **設定マージ**: JSON 設定はコメント・末尾カンマを許容して読み込み、他のキーはそのままに `mcpServers.modding-support-tool` のみ更新します。初回変更時に `*.mst-backup` を残し、一時ファイルに書いてから置換して途中で壊れないようにします。
- **公式 CLI 優先**: `~/.claude.json` は Claude Code が稼働中にも書き込む大きな状態ファイルのため直接編集せず、`claude mcp add` で登録します（同名があれば削除して再登録 → exe パス更新）。
- `references/local-install.md` を生成し、インストール済みスキルが exe パスと代替 CLI コマンドを知れるようにします。
- 共有フォルダ（`.agents/skills`）は 1 回だけ書き込みます。
- **スキル以外のファイルを除外**: ローカルフォルダを取得元にした場合、`skills/` 直下のファイル（README など）はスキルとして扱いません。以前はそのファイルをユーザースキルフォルダのルートに書き込み、インストール失敗で終わっていました。
- **失敗時の処理**: 設定ファイルの置換に失敗すると `*.mst-tmp` 一時ファイルを削除します。`claude`/`gemini` CLI を起動できない場合（権限・破損した実行ファイル）、例外でインストール全体を止めずにその段階だけを失敗として記録します。アンインストール中にロックされたスキルフォルダがあれば、そのフォルダだけ飛ばして残りの整理を続けます。

---

## 10. GUI パフォーマンス (`ViewModels/MainViewModel.cs`)

| ボトルネック | 以前 | 改善後 |
| :--- | :--- | :--- |
| ログ出力 | 行ごとに `LogOutput += ...` → 文字列全体を再生成（O(n²)）+ 行ごとに UI ディスパッチ | 任意スレッドからキューに積み、100ms タイマーでまとめて 1 回反映。直近 200,000 文字のみ保持 |
| パス入力時の判別 | キー入力ごとに UI スレッドで最大 8 階層のディレクトリ走査 → 巨大フォルダでウィンドウ停止 | 300ms デバウンス → バックグラウンド実行 → 新入力でキャンセル、探索 4,000 フォルダ上限 |
| ダンプ開始直後 | 判別中だとエンジンが古い値の可能性 | 判別作業の完了を待ってから開始 |
| プリセットボタン | XAML にハードコード（コードと二重管理） | `PresetService.Presets` から生成、存在しないパスは無効化 |

ステータス行は `StatusKind`（`Idle`・`Busy`・`Success`・`Failure`）も合わせて変え、色で結果を区別します。ダンプ処理はフィールド（`_cts`）ではなくその処理が作ったトークンを最後まで使うため、作業中にウィンドウを閉じても `NullReferenceException` になりません。判別待ちの間に押した `작업 중지` も反映されます（`WaitAsync`）。`연동 상태` は PATH とホームフォルダを走査するのでバックグラウンドで実行します。

---

## 11. コンソール処理 (`Program.cs`)

`WinExe` のためコンソールを持ちません。出力が**パイプ／ファイルにリダイレクトされていない場合のみ**親コンソールに接続するか新しく作成します。エージェントがパイプで実行した際に `AllocConsole` すると出力が別ウィンドウへ逃げてしまうためです。`mcp` モードはコンソールに一切触れません。

---

## 12. 計測値 (Release、同一 PC)

| 項目 | 以前 | 改善後 |
| :--- | :--- | :--- |
| Il2Cpp ダンプ（Muse Dash、2 モジュール） | 4.5 秒 | **2.9 秒** |
| Il2Cpp 出力サイズ | 10.1MB · 188,704 行 · 4,857 ファイル | **4.3MB · 112,809 行 · 4,716 ファイル** |
| Mono アウトライン（KALPA 1,177 ファイル） | 2.55 秒 · 行数 58.5% 削減 | **0.77 秒 · 行数 62.8% / 文字数 68.9% 削減** |
| ダンプ直後のインデックス作成 | （ファイル再読込時 4.0 秒） | **0.18 秒**（メモリ） |
| インデックス後の検索／宣言読み取り | — | 3〜40ms / 6〜26ms |
| CLI `search` 1 回（新規プロセス、インデックス込み） | — | 約 0.85 秒 |
| CLI `search-isil` 全体走査（Muse Dash ISIL 15,123 ファイル・343MB、Debug、キャッシュ温まり状態） | 0.84 秒 · 実行ごとに結果変動 | **0.52 秒 · 結果固定** |
| CLI `isil` 入れ子型（`SpecialSongManager.HideBmsInfo`） | 0.50 秒 | **0.35 秒** |

## 13. ISIL 照会 (`Core/Isil/`)

- **ファイルインデックス (`IsilFileIndex`)**: ISIL フォルダの `.txt` を一度だけ走査し、`Assembly-CSharp` → `Assembly-CSharp-*` → ルートファイル → その他 → `UnityEngine*`・`mscorlib` の順に整列します。フォルダ更新日時が同じならキャッシュを使用します（MCP）。以前は型を 1 つ探すだけでフォルダ全体の再帰探索を最大 4 回行っていました。単純な名前はインデックスなしで `Assembly-CSharp` 配下のみ先に確認するため CLI（毎回新規プロセス）も遅くなりません。
- **型検索順序**: ファイル名完全一致 → 名前空間パス（`FormulaBase.StageBattleComponent` → `FormulaBase/StageBattleComponent.txt`） → 入れ子（`Outer.Inner` → `Outer_NestedType_Inner`） → 末尾名が一致する最短ファイル。
- **検索 (`IsilInspector.Search`)**: `Partitioner` + PLINQ `AsOrdered().Take(limit+1)` により並列かつ結果順序を固定します。以前の `Parallel.ForEach` + `ConcurrentBag` は先に終わったスレッド順で打ち切られるため実行ごとに結果が変わり、「計 N 件」も実際の総数ではありませんでした。現在は `limit+1` 件まで集めて「さらにあり」のみ知らせます。
- **バイト事前フィルター (`IsilTextMatcher`)**: 検索語が ASCII ならファイルを UTF-16 にデコードせず、UTF-8 バイト列から先頭文字（大文字・小文字）を `IndexOfAny` でスキップしつつ `Ascii.EqualsIgnoreCase` で比較します。一致するファイルだけをデコードして行単位で見ます。
- **失敗報告**: `IsilReport.IsError` でフォルダなし・型／メソッドなしを CLI 終了コード 3、MCP `isError: true` で通知します。`IsilLocator.LooksLikeIsilDirectory` は `Assembly-CSharp` フォルダ内に `.txt` があれば優先して ISIL とみなします（C# リファレンスダンプフォルダを ISIL と誤認していた問題）。
- **Cpp2IL ダンプ (`IsilDumper`)**: 終了コードが 0 でなければ失敗とします。以前は失敗しても前回のダンプが残っていれば成功と報告していました。
- **ゲームルートの誤認防止**: `Assembly-CSharp` のないダンプのためにルート・サブフォルダの `.txt` も補助的に見ますが、ゲームのインストールルート（`*_Data`・`MelonLoader`・`UnityPlayer.dll` があるフォルダ）では補助判定を行いません。以前は `steam_appid.txt` があるゲームフォルダを ISIL フォルダと誤認し、「先に `dump-isil` してください」の案内ではなく空の結果を返していました。
- **文字数上限**: `read_reference_type`・`inspect_isil_method`・`inspect_closures` の `max_chars` による切り詰めは `TextCut.Head` を使い、サロゲートペア（絵文字など）を半分に割りません。

---

## 14. v1.2.0 高度化および最適化

- **Zero-Allocation 行走査 (`IsilInspector.SearchFile`)**:
  - `StringReader.ReadLine()` の代わりに `text.AsSpan().EnumerateLines()` と `ReadOnlySpan<char>` マッチングを適用し、検索語と一致しない 99.9% の行で文字列ヒープ割り当て 0 を達成し、大容量 ISIL 探索時の GC 停止を解消しました。
- **`ClosureInspector` Multi-Cache アーキテクチャ**:
  - 単一インスタンスのキャッシュ差し替えにより `DummyDll`、`cpp2il_out`、`IsilDump` フィールドオフセットを交互に照会するたびキャッシュが破棄・再生成されていたボトルネックを、`ConcurrentDictionary<string, (DateTime, ClosureInspector)>` ベースのマルチフォルダキャッシュで解決しました。
- **Unity 6 & MelonLoader v0.7.x アップデート耐性強化**:
  - Unity 6（メタデータ v39、`PLATiNA LAB` など）の `data.unity3d`、`boot.config`、`UnityCrashHandler64.exe` 探索マーカーを追加し、Cpp2IL バイナリおよびダミーアセンブリの多様なサブディレクトリパスを自動検出できるよう補強しました。
- **配布プロセスロック自動回避 (`publish.bat`)**:
  - エージェント（MCP）実行中に `Publish/ModdingSupportTool.exe` ファイルがロックされていても、Windows NTFS Rename の特性を利用して `ModdingSupportTool.old.exe` へ安全に移動し、無停止での再配布に対応しています。
