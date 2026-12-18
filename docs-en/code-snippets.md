[한국어](../docs/code-snippets.md) · [English](../docs-en/code-snippets.md) · [日本語](../docs-ja/code-snippets.md) · [简体中文](../docs-zh-CN/code-snippets.md)

> This is a translation of the Korean document.

# Code Snippets

Ready-to-use code snippets when using or modifying Modding Support Tool. See [core-logic.md](core-logic.md) for how it works.
Output examples below are trimmed from actual runs on Muse Dash (Il2Cpp) and KALPA (Mono).

> This tool is a reference generator for making **mod DLLs to inject with MelonLoader**. Use UE4SS for Unreal Engine games and Ghidra/IDA for native reverse engineering.

Table of Contents

1. [CLI](#1-cli)
2. [MCP Connection Setup](#2-mcp-connection-setup)
3. [MCP JSON-RPC Exchange](#3-mcp-json-rpc-exchange)
4. [Sample Output](#4-sample-output)
5. [Generated Mod Code](#5-generated-mod-code)
6. [Core Internal Implementation](#6-core-internal-implementation)
7. [Extending](#7-extending)

---

## 1. CLI

```powershell
$exe = ".\Publish\ModdingSupportTool.exe"

# Dump (legacy forms also work: [input] [output] [targets], -i/-o/-t, --cli, --outline)
& $exe dump "H:\muse dash hwa" ".\Decompiled\MuseDash"
& $exe dump "D:\Games\MonoGame" ".\Decompiled\MonoGame" --no-outline
& $exe dump "D:\Games\Il2CppGame" --keep-interop            # Include Il2CppInterop internal members

# Reference lookup
& $exe detect "H:\muse dash hwa"
& $exe refs   ".\Decompiled\MuseDash"
& $exe search "AccountCanvas.OnBtnLoginClick" --ref ".\Decompiled\MuseDash"
& $exe search "*Score*" --kind method --ns Il2CppAssets --limit 20 --ref ".\Decompiled\MuseDash"
& $exe type   "KalpaPlayerInputManager" --member "InputInvoke" --ref ".\Decompiled\KALPA"

# Code generation & closure/address inspection
& $exe patch    "AccountCanvas" "OnBtnLoginClick" --kind postfix --ref ".\Decompiled\MuseDash"
& $exe closures "AccountCanvas" "OnBtnLoginClick" --dummy "H:\muse dash hwa" --ref ".\Decompiled\MuseDash"
& $exe template "H:\muse dash hwa" "MyFirstMod" --author "me" --out "D:\Mods\MyFirstMod"

# ISIL method logic (body) analysis (Cpp2IL integration)
& $exe dump-isil "H:\muse dash hwa"
& $exe isil "StageBattleComponent" "GameStart" --isil "H:\muse dash hwa"
& $exe search-isil "InvokeHideBms" --type "SpecialSongManager" --limit 50

# Agent integration
& $exe agent install                                   # All detected agents, user-global
& $exe agent install --client claude,antigravity --scope project --project "D:\Mods\MyFirstMod"
& $exe agent install --source github                   # Download latest skill MDs from GitHub
& $exe agent install --dry-run                         # Preview what would be written
& $exe agent status
& $exe agent uninstall --client claude
```

Exit codes: `0` success · `1` input/arg error · `2` canceled · `3` dump/tool failure. Even when invoked via pipe by an agent, output is written to that pipe.

---

## 2. MCP Connection Setup

`agent install` writes the configurations below for you. Here is the structure if registering manually (`--ref` in `args` is optional).

**Claude Code** — User-global

```powershell
claude mcp add --scope user modding-support-tool -- "D:\Tools\ModdingSupportTool.exe" mcp
```

**Claude Code** — Project `.mcp.json`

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

**Antigravity** — `~/.gemini/config/mcp_config.json` (or `agy mcp add modding-support-tool "D:\Tools\ModdingSupportTool.exe" mcp`)

```json
{
  "mcpServers": {
    "modding-support-tool": { "command": "D:\\Tools\\ModdingSupportTool.exe", "args": ["mcp"] }
  }
}
```

**Gemini CLI** — `gemini mcp add --scope user modding-support-tool "D:\Tools\ModdingSupportTool.exe" mcp`

---

## 3. MCP JSON-RPC Exchange

One JSON message per line (stdio). Client → Server:

```json
{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"demo","version":"1"}}}
{"jsonrpc":"2.0","method":"notifications/initialized"}
{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"dump_game_reference","arguments":{"game_path":"H:\\muse dash hwa"},"_meta":{"progressToken":"dump-1"}}}
{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"search_reference","arguments":{"query":"OnBtnLoginClick","kind":"method"}}}
```

Server → Client (abbreviated):

```json
{"jsonrpc":"2.0","id":1,"result":{"protocolVersion":"2025-06-18","capabilities":{"tools":{"listChanged":false}},"serverInfo":{"name":"modding-support-tool","version":"1.1.0"},"instructions":"..."}}
{"jsonrpc":"2.0","method":"notifications/progress","params":{"progressToken":"dump-1","progress":12,"message":"[내장 SignatureDumper] 4157개 타입 정적 분석 시작..."}}
{"jsonrpc":"2.0","id":3,"result":{"content":[{"type":"text","text":"'OnBtnLoginClick' 검색 결과 1건 ...\n[method] Il2Cpp.AccountCanvas.OnBtnLoginClick  — public void OnBtnLoginClick()\n    Assembly-CSharp\\Il2Cpp\\AccountCanvas.cs:165"}],"isError":false}}
```

Cancellation: `{"jsonrpc":"2.0","method":"notifications/cancelled","params":{"requestId":2}}`

### Minimal Test Client (Python)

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

## 4. Sample Output

### 4.1 Il2Cpp Skeleton — Before / After Omitting Il2CppInterop Internal Members

```csharp
// Before (all members printed)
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
// After (default) — only members useful for modding remain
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

Once `System.IntPtr` references are gone, `using System;` is also dropped, and `ValueType` is no longer ambiguous so it is written concisely.

### 4.2 Mono AI Outline — Original / Before / After

```csharp
// ilspycmd original
public static bool IsPreventInput => singleton.isPreventInput;

private void Awake()
{
    singleton = this;
}
```

```csharp
// Previous outline: stubs split across two lines and no spaces in accessors
public static bool IsPreventInput {get;}
private void Awake()
 {/* ... */ }
```

```csharp
// Current outline: same "declaration;" form as skeletons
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
  "purpose": "C# reference for MelonLoader mod (DLL) authoring",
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

### 4.4 Search Result

```text
'KalpaPlayerInputManager' search results: 8 · Reference D:\Refs\KALPA (paths relative to this folder)
[class] KalpaCosmicSymphony.KalpaPlayerInputManager  — public class KalpaPlayerInputManager : MonoBehaviour
    Assembly-CSharp\KalpaCosmicSymphony\KalpaPlayerInputManager.cs:14 · 99 members
[method] KalpaCosmicSymphony.KalpaPlayerInputManager.InputInvoke  — private void InputInvoke(NewInputActionType newInputActionType, InputAction.CallbackContext context)
    Assembly-CSharp\KalpaCosmicSymphony\KalpaPlayerInputManager.cs:48
```

---

## 5. Generated Mod Code

### 5.1 Harmony Patch — Il2Cpp (public, `nameof`)

```csharp
// Target: Il2Cpp.AccountCanvas → public void OnBtnLoginClick()
[HarmonyPatch(typeof(AccountCanvas), nameof(AccountCanvas.OnBtnLoginClick))]
internal static class AccountCanvas_OnBtnLoginClick_Patch
{
    // Runs before the original method. Return false to skip the original.
    private static bool Prefix(AccountCanvas __instance)
    {
        return true;
    }

    // Runs after the original method.
    private static void Postfix(AccountCanvas __instance)
    {
    }
}
```

### 5.2 Harmony Patch — Mono (private method, string name + original parameters)

```csharp
// Target: KalpaCosmicSymphony.KalpaPlayerInputManager → private void InputInvoke(NewInputActionType newInputActionType, InputAction.CallbackContext context)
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

### 5.3 Attributes for Overloads · `ref` · Properties · Constructors

```csharp
[HarmonyPatch(typeof(Note), nameof(Note.Judge), new Type[] { typeof(float), typeof(int) }, new ArgumentType[] { ArgumentType.Normal, ArgumentType.Ref })]
[HarmonyPatch(typeof(Player), nameof(Player.Speed), MethodType.Getter)]      // Postfix(Player __instance, ref float __result)
[HarmonyPatch(typeof(Player), MethodType.Constructor, new Type[] { typeof(string) })]

// Inaccessible type
[HarmonyPatch]
internal static class Hidden_Run_Patch
{
    private static MethodBase TargetMethod() => AccessTools.Method(AccessTools.TypeByName("Game.Outer+Hidden"), "Run", new Type[] { typeof(int) });
    private static void Postfix(object __instance, int count) { }
}
```

### 5.4 Mod Project (Il2Cpp)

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

For Mono (KALPA), this switches to `net472` + `MelonLoader\net472\*.dll` + `KALPA CosmicSymphony_Data\Managed\{UnityEngine*,Unity.*,Assembly-CSharp*}.dll`.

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

## 6. Core Internal Implementation

### 6.1 Non-Locking DLL Load + Dependency Cache (`BuiltinSignatureDumper`)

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
    using var stream = File.OpenRead(path);   // Loading via stream avoids holding a file handle
    return context.LoadFromStream(stream);
}
```

### 6.2 Filtering Out Il2CppInterop Plumbing Members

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

### 6.3 Parallel Analysis, Sequential Path Assignment, Parallel Writing

```csharp
var analyzed = new TypeSignatureInfo?[sorted.Length];
Parallel.For(0, sorted.Length, parallel, i => analyzed[i] = AnalyzeType(sorted[i]));   // Preserves order

for (int i = 0; i < infos.Count; i++)                                                   // Case-collision suffix depends on order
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
    fileWritten?.Invoke(filePaths[i], content);   // For immediate indexing after dump
});
```

### 6.4 Outlining: Replacing Bodies with `;` Without Visiting Them (`RoslynOutliner`)

```csharp
public override SyntaxNode? VisitMethodDeclaration(MethodDeclarationSyntax node) => StubBody(node);

private static SyntaxNode StubBody(BaseMethodDeclarationSyntax node)
{
    if (node.Body == null && node.ExpressionBody == null) return node;

    var trailing = node.GetLastToken().TrailingTrivia;   // Move declaration trailing newline after ;
    var trimmed = TrimBeforeBody(node, node.Body?.OpenBraceToken ?? node.ExpressionBody!.ArrowToken);
    return trimmed
        .WithBody(null)
        .WithExpressionBody(null)
        .WithSemicolonToken(SyntaxFactory.Token(SyntaxKind.SemicolonToken).WithTrailingTrivia(trailing));
}
```

### 6.5 In-Memory Indexing Right After Dump

```csharp
var request = new DumpRequest { /* ... */ CaptureWrittenSources = true };
var result = await _dumpService.RunDumpAsync(request, Log, ct);
var index = ReferenceIndex.Load(output, ct, result.WrittenSources);   // No disk re-read

// Inside ReferenceIndex.Build
string text = preloaded != null && preloaded.TryGetValue(parsePath, out var cached) ? cached : File.ReadAllText(parsePath);
```

### 6.6 GUI Batched Log Updates

```csharp
private void AppendLog(string message) => _pendingLog.Enqueue(message);   // Safe from any thread

private void FlushLog()   // DispatcherTimer 100ms
{
    if (_pendingLog.IsEmpty) return;
    while (_pendingLog.TryDequeue(out var line))
    {
        if (_logBuffer.Length > 0) _logBuffer.Append('\n');
        _logBuffer.Append(line);
    }
    if (_logBuffer.Length > MaxLogChars) { /* Trim front on line boundaries */ }
    LogOutput = _logBuffer.ToString();
}
```

### 6.7 Path Input Debounce + Background Detection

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
    catch (OperationCanceledException) { /* Newer input arrived */ }
}
```

### 6.8 Config File Merge (Preserve Other Keys + Backup + Atomic Replace)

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

## 7. Extending

### Adding an MCP Tool (`Agent/Mcp/McpTools.cs`)

1. Add a method returning `ToolResult` to `ModdingToolkit` (shared by CLI and MCP).
2. Add an entry to `McpTools.Create`:

```csharp
new()
{
    Name = "list_mod_folder",
    Title = "List Mods Folder",
    Description = "Lists DLL files in the game's Mods folder.",
    ReadOnly = true,
    Properties = new[] { new McpProperty("game_path", "string", "Game installation folder", Required: true) },
    Handler = (a, _) => Task.FromResult(toolkit.ListMods(a.Required("game_path")))
}
```

3. If needed, add a matching subcommand to `CliRunner` and update the table in the skill's `references/workflow.md`.

### Adding an Agent (Client) (`Agent/AgentInstaller.cs`)

1. Add a value to the `AgentClient` enum, and add names to `DisplayName` and `TryParseClients`.
2. Add user/project skill folder rules to `SkillsRoot`.
3. Add MCP config locations to `RegisterMcpAsync`/`UninstallAsync`/`PrintStatus` (`RegisterWithCliAsync` if an official CLI exists, or `MergeMcpEntry` for small JSON files).

### Editing Skill Documents

Edits to MD files under `agent/skills/melonloader-mod-reference/` are embedded into the exe on the next build. To test immediately without rebuilding:

```powershell
& $exe agent install --source ".\agent" --scope project --project "D:\Mods\Test"
```
