[한국어](../docs/code-snippets.md) · [English](../docs-en/code-snippets.md) · [日本語](../docs-ja/code-snippets.md) · [简体中文](../docs-zh-CN/code-snippets.md)

> このドキュメントは韓国語版の翻訳です。

# コードスニペット (Code Snippets)

Modding Support Tool を使う・修正するときにすぐ参照できるコードスニペット集です。動作原理は [core-logic.md](core-logic.md) にあります。
以下の出力例は Muse Dash（Il2Cpp）と KALPA（Mono）で実際に実行した結果を短縮したものです。

> このツールは **MelonLoader で注入する MOD DLL** を作成する際に使うリファレンスツールです。Unreal Engine ゲームは UE4SS、ネイティブのリバースエンジニアリングは Ghidra/IDA などを使ってください。

目次

1. [CLI](#1-cli)
2. [MCP 接続設定](#2-mcp-接続設定)
3. [MCP JSON-RPC やり取り](#3-mcp-json-rpc-やり取り)
4. [出力例](#4-出力例)
5. [生成される MOD コード](#5-生成される-mod-コード)
6. [内部実装のコアコード](#6-内部実装のコアコード)
7. [拡張する](#7-拡張する)

---

## 1. CLI

```powershell
$exe = ".\Publish\ModdingSupportTool.exe"

# ダンプ（旧形式もそのまま動作: [入力] [出力] [対象], -i/-o/-t, --cli, --outline）
& $exe dump "H:\muse dash hwa" ".\Decompiled\MuseDash"
& $exe dump "D:\Games\MonoGame" ".\Decompiled\MonoGame" --no-outline
& $exe dump "D:\Games\Il2CppGame" --keep-interop            # Il2CppInterop 内部メンバーも含める

# リファレンス照会
& $exe detect "H:\muse dash hwa"
& $exe refs   ".\Decompiled\MuseDash"
& $exe search "AccountCanvas.OnBtnLoginClick" --ref ".\Decompiled\MuseDash"
& $exe search "*Score*" --kind method --ns Il2CppAssets --limit 20 --ref ".\Decompiled\MuseDash"
& $exe type   "KalpaPlayerInputManager" --member "InputInvoke" --ref ".\Decompiled\KALPA"

# コード生成およびクロージャ／アドレス照会
& $exe patch    "AccountCanvas" "OnBtnLoginClick" --kind postfix --ref ".\Decompiled\MuseDash"
& $exe closures "AccountCanvas" "OnBtnLoginClick" --dummy "H:\muse dash hwa" --ref ".\Decompiled\MuseDash"
& $exe template "H:\muse dash hwa" "MyFirstMod" --author "me" --out "D:\Mods\MyFirstMod"

# ISIL メソッドロジック（本体）解析（Cpp2IL 連携）
& $exe dump-isil "H:\muse dash hwa"
& $exe isil "StageBattleComponent" "GameStart" --isil "H:\muse dash hwa"
& $exe search-isil "InvokeHideBms" --type "SpecialSongManager" --limit 50

# エージェント連携
& $exe agent install                                   # 検出された全エージェント、ユーザー全体
& $exe agent install --client claude,antigravity --scope project --project "D:\Mods\MyFirstMod"
& $exe agent install --source github                   # GitHub 最新スキル MD をダウンロード
& $exe agent install --dry-run                         # 書き込む内容のプレビュー
& $exe agent status
& $exe agent uninstall --client claude
```

終了コード: `0` 成功 · `1` 入力／引数エラー · `2` キャンセル · `3` ダンプ／ツール失敗。エージェントがパイプで実行しても出力はそのパイプに出ます。

---

## 2. MCP 接続設定

`agent install` が下の設定を代わりに書いてくれます。直接登録するときの形式です。（`args` の `--ref` は任意）

**Claude Code** — ユーザー全体

```powershell
claude mcp add --scope user modding-support-tool -- "D:\Tools\ModdingSupportTool.exe" mcp
```

**Claude Code** — プロジェクト `.mcp.json`

```json
{
  "mcpServers": {
    "modding-support-tool": {
      "type": "stdio",
      "command": "D:\\Tools\\ModdingSupportTool.exe",
      "args": ["mcp", "--ref", "D:\\Refs\\MuseDash"]
    }
  }
}
```

**Antigravity** — `~/.gemini/config/mcp_config.json`（または `agy mcp add modding-support-tool "D:\Tools\ModdingSupportTool.exe" mcp`）

```json
{
  "mcpServers": {
    "modding-support-tool": { "command": "D:\\Tools\\ModdingSupportTool.exe", "args": ["mcp"] }
  }
}
```

**Gemini CLI** — `gemini mcp add --scope user modding-support-tool "D:\Tools\ModdingSupportTool.exe" mcp`

---

## 3. MCP JSON-RPC やり取り

1 行につき JSON メッセージ 1 つ（stdio）。クライアント → サーバー:

```json
{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"demo","version":"1"}}}
{"jsonrpc":"2.0","method":"notifications/initialized"}
{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"dump_game_reference","arguments":{"game_path":"H:\\muse dash hwa"},"_meta":{"progressToken":"dump-1"}}}
{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"search_reference","arguments":{"query":"OnBtnLoginClick","kind":"method"}}}
```

サーバー → クライアント（要約）:

```json
{"jsonrpc":"2.0","id":1,"result":{"protocolVersion":"2025-06-18","capabilities":{"tools":{"listChanged":false}},"serverInfo":{"name":"modding-support-tool","version":"1.1.0"},"instructions":"..."}}
{"jsonrpc":"2.0","method":"notifications/progress","params":{"progressToken":"dump-1","progress":12,"message":"[내장 SignatureDumper] 4157개 타입 정적 분석 시작..."}}
{"jsonrpc":"2.0","id":3,"result":{"content":[{"type":"text","text":"'OnBtnLoginClick' 검색 결과 1건 ...\n[method] Il2Cpp.AccountCanvas.OnBtnLoginClick  — public void OnBtnLoginClick()\n    Assembly-CSharp\\Il2Cpp\\AccountCanvas.cs:165"}],"isError":false}}
```

キャンセル: `{"jsonrpc":"2.0","method":"notifications/cancelled","params":{"requestId":2}}`

### 最小テストクライアント (Python)

```python
import json, subprocess
p = subprocess.Popen([r"D:\Tools\ModdingSupportTool.exe", "mcp"], stdin=subprocess.PIPE, stdout=subprocess.PIPE)

def rpc(i, method, params=None):
    p.stdin.write((json.dumps({"jsonrpc": "2.0", "id": i, "method": method, "params": params or {}}) + "\n").encode())
    p.stdin.flush()
    while True:
        msg = json.loads(p.stdout.readline())
        if msg.get("id") == i:
            return msg

print(rpc(1, "initialize", {"protocolVersion": "2025-06-18"})["result"]["serverInfo"])
print([t["name"] for t in rpc(2, "tools/list")["result"]["tools"]])
print(rpc(3, "tools/call", {"name": "detect_unity_backend", "arguments": {"path": r"H:\muse dash hwa"}})["result"]["content"][0]["text"])
p.stdin.close()
```

---

## 4. 出力例

### 4.1 Il2Cpp スケルトン — Il2CppInterop 内部メンバー省略の前／後

```csharp
// 以前（全メンバー出力）
namespace Il2Cpp
{
    // Nested in: AccountCanvas
    public sealed class MDAccountProtocolData : Il2CppSystem.ValueType
    {
        // Fields
        private static readonly System.IntPtr NativeFieldInfoPtr_isFirstAgree;
        private static readonly System.IntPtr NativeFieldInfoPtr_isAgree;
        ...
        // Constructors
        static MDAccountProtocolData();
        public MDAccountProtocolData(System.IntPtr pointer);
        public MDAccountProtocolData();
    }
}
```

```csharp
// 以後（既定）— MOD で使うものだけ残る
using Il2CppSystem;

namespace Il2Cpp
{
    // Nested in: AccountCanvas
    public sealed class MDAccountProtocolData : ValueType
    {
        // Properties
        public bool isFirstAgree { get; set; }
        public bool isAgree { get; set; }
        public string agreementVersion { get; set; }
        public bool isAgreeChange { get; set; }

        // Constructors
        public MDAccountProtocolData();
    }
}
```

`System.IntPtr` 参照が消えることで `using System;` も除かれ、`ValueType` も曖昧でなくなるため短く表記されます。

### 4.2 Mono AI アウトライン — 原本 / 以前 / 改善後

```csharp
// ilspycmd 原本
public static bool IsPreventInput => singleton.isPreventInput;

private void Awake()
{
    singleton = this;
}
```

```csharp
// 以前のアウトライン: スタブが 2 行に割れアクセサに空白がない
public static bool IsPreventInput {get;}
private void Awake()
 {/* ... */ }
```

```csharp
// 改善後のアウトライン: スケルトンと同じ "宣言;" 形式
// [AI outline] method bodies omitted · full source at the same path without _Outline
public static bool IsPreventInput { get; }

private void Awake();
```

### 4.3 `reference.json`

```json
{
  "schema": 1,
  "tool": "ModdingSupportTool",
  "toolVersion": "1.1.0",
  "purpose": "MelonLoader MOD (DLL) 作成用 C# リファレンス",
  "gameName": "MuseDash",
  "gameRoot": "H:\\muse dash hwa",
  "company": "PeroPeroGames",
  "product": "MuseDash",
  "backend": "Il2Cpp",
  "modules": [
    {
      "name": "Assembly-CSharp",
      "engine": "SignatureDumper",
      "source": "H:\\muse dash hwa\\MelonLoader\\Il2CppAssemblies\\Assembly-CSharp.dll",
      "path": "Assembly-CSharp",
      "hasMethodBodies": false,
      "files": 4157,
      "omittedInteropMembers": 52438
    }
  ]
}
```

### 4.4 検索結果

```text
'KalpaPlayerInputManager' 検索結果 8件 · リファレンス D:\Refs\KALPA（パスはこのフォルダ基準）
[class] KalpaCosmicSymphony.KalpaPlayerInputManager  — public class KalpaPlayerInputManager : MonoBehaviour
    Assembly-CSharp\KalpaCosmicSymphony\KalpaPlayerInputManager.cs:14 · メンバー 99件
[method] KalpaCosmicSymphony.KalpaPlayerInputManager.InputInvoke  — private void InputInvoke(NewInputActionType newInputActionType, InputAction.CallbackContext context)
    Assembly-CSharp\KalpaCosmicSymphony\KalpaPlayerInputManager.cs:48
```

---

## 5. 生成される MOD コード

### 5.1 Harmony パッチ — Il2Cpp (public, `nameof`)

```csharp
// 対象: Il2Cpp.AccountCanvas → public void OnBtnLoginClick()
[HarmonyPatch(typeof(AccountCanvas), nameof(AccountCanvas.OnBtnLoginClick))]
internal static class AccountCanvas_OnBtnLoginClick_Patch
{
    // 元の処理の前に呼ばれます。false を返すと元の処理をスキップします。
    private static bool Prefix(AccountCanvas __instance)
    {
        return true;
    }

    // 元の処理の後に呼ばれます。
    private static void Postfix(AccountCanvas __instance)
    {
    }
}
```

### 5.2 Harmony パッチ — Mono (private メソッド、文字列名 + 元のパラメーター)

```csharp
// 対象: KalpaCosmicSymphony.KalpaPlayerInputManager → private void InputInvoke(NewInputActionType newInputActionType, InputAction.CallbackContext context)
[HarmonyPatch(typeof(KalpaPlayerInputManager), "InputInvoke")]
internal static class KalpaPlayerInputManager_InputInvoke_Patch
{
    private static bool Prefix(KalpaPlayerInputManager __instance, NewInputActionType newInputActionType, InputAction.CallbackContext context)
    {
        return true;
    }

    private static void Postfix(KalpaPlayerInputManager __instance, NewInputActionType newInputActionType, InputAction.CallbackContext context)
    {
    }
}
```

### 5.3 オーバーロード・ref・プロパティ・コンストラクタ時の属性

```csharp
[HarmonyPatch(typeof(Note), nameof(Note.Judge), new Type[] { typeof(float), typeof(int) }, new ArgumentType[] { ArgumentType.Normal, ArgumentType.Ref })]
[HarmonyPatch(typeof(Player), nameof(Player.Speed), MethodType.Getter)]      // Postfix(Player __instance, ref float __result)
[HarmonyPatch(typeof(Player), MethodType.Constructor, new Type[] { typeof(string) })]

// アクセスできない型
[HarmonyPatch]
internal static class Hidden_Run_Patch
{
    private static MethodBase TargetMethod() => AccessTools.Method(AccessTools.TypeByName("Game.Outer+Hidden"), "Run", new Type[] { typeof(int) });
    private static void Postfix(object __instance, int count) { }
}
```

### 5.4 MOD プロジェクト (Il2Cpp)

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net6.0</TargetFramework>
    <AssemblyName>TestMod</AssemblyName>
    <GameDir>H:\muse dash hwa</GameDir>
    <MelonLoaderDir>$(GameDir)\MelonLoader</MelonLoaderDir>
    <CopyToMods>false</CopyToMods>
  </PropertyGroup>
  <ItemGroup>
    <Reference Include="$(MelonLoaderDir)\net6\MelonLoader.dll" Private="false" />
    <Reference Include="$(MelonLoaderDir)\net6\0Harmony.dll" Private="false" />
    <Reference Include="$(MelonLoaderDir)\net6\Il2CppInterop.Runtime.dll" Private="false" />
    <Reference Include="$(MelonLoaderDir)\net6\Il2CppInterop.Common.dll" Private="false" />
    <Reference Include="$(MelonLoaderDir)\Il2CppAssemblies\Il2Cpp*.dll" Private="false" />
    <Reference Include="$(MelonLoaderDir)\Il2CppAssemblies\UnityEngine*.dll" Private="false" />
    <Reference Include="$(MelonLoaderDir)\Il2CppAssemblies\Unity.*.dll" Private="false" />
    <Reference Include="$(MelonLoaderDir)\Il2CppAssemblies\Assembly-CSharp*.dll" Private="false" />
  </ItemGroup>
  <Target Name="CopyToMods" AfterTargets="Build" Condition="'$(CopyToMods)' == 'true'">
    <Copy SourceFiles="$(TargetPath)" DestinationFolder="$(GameDir)\Mods" />
  </Target>
</Project>
```

Mono（KALPA）は `net472` + `MelonLoader\net472\*.dll` + `KALPA CosmicSymphony_Data\Managed\{UnityEngine*,Unity.*,Assembly-CSharp*}.dll` に変わります。

```csharp
using MelonLoader;

[assembly: MelonInfo(typeof(TestMod.Core), "TestMod", "1.0.0", "tester")]
[assembly: MelonGame("PeroPeroGames", "MuseDash")]

namespace TestMod
{
    public sealed class Core : MelonMod
    {
        public override void OnInitializeMelon()
        {
            LoggerInstance.Msg("TestMod loaded");
        }
    }
}
```

---

## 6. 内部実装のコアコード

### 6.1 DLL をロックしない読み込み + 依存関係キャッシュ (`BuiltinSignatureDumper`)

```csharp
var resolved = new Dictionary<string, Assembly?>(StringComparer.OrdinalIgnoreCase);
var alc = new AssemblyLoadContext($"SignatureDumper_{Guid.NewGuid()}", isCollectible: true);
alc.Resolving += (context, name) => ResolveDependency(name.Name, dependencyDirs, resolved, path => LoadFromStream(context, path));
try
{
    return DumpLoaded(LoadFromStream(alc, assemblyPath), ct);
}
finally
{
    Reset();
    alc.Unload();
}

static Assembly LoadFromStream(AssemblyLoadContext context, string path)
{
    using var stream = File.OpenRead(path);   // ストリームで読み込めばファイルハンドルを保持しない
    return context.LoadFromStream(stream);
}
```

### 6.2 Il2CppInterop 配管メンバーのフィルタリング

```csharp
private static bool IsInteropPlumbingField(FieldInfo f) =>
    f.Name.StartsWith("NativeFieldInfoPtr_", StringComparison.Ordinal) ||
    f.Name.StartsWith("NativeMethodInfoPtr_", StringComparison.Ordinal);

private static bool IsInteropPlumbingConstructor(ConstructorInfo c)
{
    if (c.IsStatic) return true;
    var parameters = c.GetParameters();
    return parameters.Length == 1 && parameters[0].ParameterType == typeof(IntPtr);
}
```

### 6.3 並列解析、順次パス決定、並列書き込み

```csharp
var analyzed = new TypeSignatureInfo?[sorted.Length];
Parallel.For(0, sorted.Length, parallel, i => analyzed[i] = AnalyzeType(sorted[i]));   // 順序保持

for (int i = 0; i < infos.Count; i++)                                                   // 大文字小文字衝突接尾辞は順序依存
{
    string filePath = Path.Combine(targetDir, safeFileName + ".cs");
    for (int suffix = 2; !usedPaths.Add(filePath); suffix++)
        filePath = Path.Combine(targetDir, $"{safeFileName}_{suffix}.cs");
    filePaths[i] = filePath;
}

Parallel.For(0, infos.Count, parallel, i =>
{
    string content = RenderType(infos[i]);
    File.WriteAllText(filePaths[i], content, Utf8NoBom);
    fileWritten?.Invoke(filePaths[i], content);   // ダンプ直後のインデックス用
});
```

### 6.4 アウトライン: 本体を訪問せず `;` に置換 (`RoslynOutliner`)

```csharp
public override SyntaxNode? VisitMethodDeclaration(MethodDeclarationSyntax node) => StubBody(node);

private static SyntaxNode StubBody(BaseMethodDeclarationSyntax node)
{
    if (node.Body == null && node.ExpressionBody == null) return node;

    var trailing = node.GetLastToken().TrailingTrivia;   // 宣言末尾の改行を ; の後ろへ移す
    var trimmed = TrimBeforeBody(node, node.Body?.OpenBraceToken ?? node.ExpressionBody!.ArrowToken);
    return trimmed
        .WithBody(null)
        .WithExpressionBody(null)
        .WithSemicolonToken(SyntaxFactory.Token(SyntaxKind.SemicolonToken).WithTrailingTrivia(trailing));
}
```

### 6.5 ダンプ直後のメモリインデックス

```csharp
var request = new DumpRequest { /* ... */ CaptureWrittenSources = true };
var result = await _dumpService.RunDumpAsync(request, Log, ct);
var index = ReferenceIndex.Load(output, ct, result.WrittenSources);   // ディスク再読込なし

// ReferenceIndex.Build 内
string text = preloaded != null && preloaded.TryGetValue(parsePath, out var cached) ? cached : File.ReadAllText(parsePath);
```

### 6.6 GUI ログのまとめ更新

```csharp
private void AppendLog(string message) => _pendingLog.Enqueue(message);   // 任意のスレッドから

private void FlushLog()   // DispatcherTimer 100ms
{
    if (_pendingLog.IsEmpty) return;
    while (_pendingLog.TryDequeue(out var line))
    {
        if (_logBuffer.Length > 0) _logBuffer.Append('\n');
        _logBuffer.Append(line);
    }
    if (_logBuffer.Length > MaxLogChars) { /* 先頭を行単位で切り詰める */ }
    LogOutput = _logBuffer.ToString();
}
```

### 6.7 パス入力デバウンス + バックグラウンド判別

```csharp
partial void OnInputPathChanged(string value)
{
    if (_suppressDetection) return;
    _detectTask = DetectBackendAsync(value, debounce: true);
}

private async Task DetectBackendAsync(string path, bool debounce)
{
    _detectCts?.Cancel();
    var cts = _detectCts = new CancellationTokenSource();
    try
    {
        if (debounce) await Task.Delay(300, cts.Token);
        var plan = await Task.Run(() => DumpService.Plan(path, null, cts.Token), cts.Token);
        if (!cts.IsCancellationRequested) ApplyDetection(plan);
    }
    catch (OperationCanceledException) { /* より新しい入力がある */ }
}
```

### 6.8 設定ファイルのマージ (他キー保持 + バックアップ + アトミック置換)

```csharp
var root = JsonNode.Parse(File.ReadAllText(file), documentOptions: new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject;
var servers = root["mcpServers"] as JsonObject ?? new JsonObject();
servers["modding-support-tool"] = new JsonObject { ["command"] = exe, ["args"] = new JsonArray("mcp") };
root["mcpServers"] = servers;

if (File.Exists(file) && !File.Exists(file + ".mst-backup")) File.Copy(file, file + ".mst-backup");
File.WriteAllText(file + ".mst-tmp", root.ToJsonString(IndentedJson));
File.Move(file + ".mst-tmp", file, overwrite: true);
```

---

## 7. 拡張する

### MCP ツールの追加 (`Agent/Mcp/McpTools.cs`)

1. `ModdingToolkit` に `ToolResult` を返すメソッドを追加します。（CLI と MCP が共用します）
2. `McpTools.Create` に項目を追加します。

```csharp
new()
{
    Name = "list_mod_folder",
    Title = "Mods フォルダ表示",
    Description = "ゲーム Mods フォルダの DLL 一覧を表示します。",
    ReadOnly = true,
    Properties = new[] { new McpProperty("game_path", "string", "ゲームインストールフォルダ", Required: true) },
    Handler = (a, _) => Task.FromResult(toolkit.ListMods(a.Required("game_path")))
}
```

3. 必要なら `CliRunner` に同名のサブコマンドを追加し、スキルの `references/workflow.md` の表を更新します。

### エージェント（クライアント）の追加 (`Agent/AgentInstaller.cs`)

1. `AgentClient` 列挙型に値を追加し、`DisplayName`・`TryParseClients` に名前を追加
2. `SkillsRoot` にユーザー／プロジェクトスキルフォルダのルールを追加
3. `RegisterMcpAsync`/`UninstallAsync`/`PrintStatus` に MCP 設定場所を追加（公式 CLI があれば `RegisterWithCliAsync`、小さな JSON ファイルなら `MergeMcpEntry`）

### スキルドキュメントの編集

`agent/skills/melonloader-mod-reference/` 配下の MD を編集すると次のビルドから exe に内蔵されます。ビルドなしですぐ試すには:

```powershell
& $exe agent install --source ".\agent" --scope project --project "D:\Mods\Test"
```
