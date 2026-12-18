[한국어](../docs/code-snippets.md) · [English](../docs-en/code-snippets.md) · [日本語](../docs-ja/code-snippets.md) · [简体中文](../docs-zh-CN/code-snippets.md)

> 本文档为韩语原版的翻译。

# 代码片段 (Code Snippets)

使用或修改 Modding Support Tool 时可直接参考的代码片段合集。工作原理见 [core-logic.md](core-logic.md)。
以下输出示例均由 Muse Dash（喵斯快跑，Il2Cpp）与 KALPA（Mono）实际运行结果精简而来。

> 本工具是制作**通过 MelonLoader 注入的模组 DLL** 时使用的参考资料工具。Unreal Engine 游戏请使用 UE4SS，原生逆向分析请使用 Ghidra/IDA 等。

目录

1. [CLI](#1-cli)
2. [MCP 连接配置](#2-mcp-连接配置)
3. [MCP JSON-RPC 交互](#3-mcp-json-rpc-交互)
4. [输出示例](#4-输出示例)
5. [生成的模组代码](#5-生成的模组代码)
6. [内部实现核心代码](#6-内部实现核心代码)
7. [扩展功能](#7-扩展功能)

---

## 1. CLI

```powershell
$exe = ".\Publish\ModdingSupportTool.exe"

# 转储（旧格式同样可用：[输入] [输出] [目标], -i/-o/-t, --cli, --outline）
& $exe dump "H:\muse dash hwa" ".\Decompiled\MuseDash"
& $exe dump "D:\Games\MonoGame" ".\Decompiled\MonoGame" --no-outline
& $exe dump "D:\Games\Il2CppGame" --keep-interop            # 包含 Il2CppInterop 内部成员

# 参考资料查询
& $exe detect "H:\muse dash hwa"
& $exe refs   ".\Decompiled\MuseDash"
& $exe search "AccountCanvas.OnBtnLoginClick" --ref ".\Decompiled\MuseDash"
& $exe search "*Score*" --kind method --ns Il2CppAssets --limit 20 --ref ".\Decompiled\MuseDash"
& $exe type   "KalpaPlayerInputManager" --member "InputInvoke" --ref ".\Decompiled\KALPA"

# 代码生成与闭包/地址查询
& $exe patch    "AccountCanvas" "OnBtnLoginClick" --kind postfix --ref ".\Decompiled\MuseDash"
& $exe closures "AccountCanvas" "OnBtnLoginClick" --dummy "H:\muse dash hwa" --ref ".\Decompiled\MuseDash"
& $exe template "H:\muse dash hwa" "MyFirstMod" --author "me" --out "D:\Mods\MyFirstMod"

# ISIL 方法逻辑（方法体）分析（Cpp2IL 集成）
& $exe dump-isil "H:\muse dash hwa"
& $exe isil "StageBattleComponent" "GameStart" --isil "H:\muse dash hwa"
& $exe search-isil "InvokeHideBms" --type "SpecialSongManager" --limit 50

# 智能体集成
& $exe agent install                                   # 所有检测到的智能体，用户全局
& $exe agent install --client claude,antigravity --scope project --project "D:\Mods\MyFirstMod"
& $exe agent install --source github                   # 下载 GitHub 最新技能 MD
& $exe agent install --dry-run                         # 预览将要写入的内容
& $exe agent status
& $exe agent uninstall --client claude
```

退出码：`0` 成功 · `1` 输入/参数错误 · `2` 取消 · `3` 转储/工具失败。即使智能体通过管道运行，输出也会直接写入该管道。

---

## 2. MCP 连接配置

`agent install` 会代为写入以下配置。此处展示手动注册时的形式（`args` 中的 `--ref` 可选）。

**Claude Code** — 用户全局

```powershell
claude mcp add --scope user modding-support-tool -- "D:\Tools\ModdingSupportTool.exe" mcp
```

**Claude Code** — 项目 `.mcp.json`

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

**Antigravity** — `~/.gemini/config/mcp_config.json`（或 `agy mcp add modding-support-tool "D:\Tools\ModdingSupportTool.exe" mcp`）

```json
{
  "mcpServers": {
    "modding-support-tool": { "command": "D:\\Tools\\ModdingSupportTool.exe", "args": ["mcp"] }
  }
}
```

**Gemini CLI** — `gemini mcp add --scope user modding-support-tool "D:\Tools\ModdingSupportTool.exe" mcp`

---

## 3. MCP JSON-RPC 交互

每行一条 JSON 消息（stdio）。客户端 → 服务器：

```json
{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"demo","version":"1"}}}
{"jsonrpc":"2.0","method":"notifications/initialized"}
{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"dump_game_reference","arguments":{"game_path":"H:\\muse dash hwa"},"_meta":{"progressToken":"dump-1"}}}
{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"search_reference","arguments":{"query":"OnBtnLoginClick","kind":"method"}}}
```

服务器 → 客户端（摘要）：

```json
{"jsonrpc":"2.0","id":1,"result":{"protocolVersion":"2025-06-18","capabilities":{"tools":{"listChanged":false}},"serverInfo":{"name":"modding-support-tool","version":"1.1.0"},"instructions":"..."}}
{"jsonrpc":"2.0","method":"notifications/progress","params":{"progressToken":"dump-1","progress":12,"message":"[내장 SignatureDumper] 4157개 타입 정적 분석 시작..."}}
{"jsonrpc":"2.0","id":3,"result":{"content":[{"type":"text","text":"'OnBtnLoginClick' 검색 결과 1건 ...\n[method] Il2Cpp.AccountCanvas.OnBtnLoginClick  — public void OnBtnLoginClick()\n    Assembly-CSharp\\Il2Cpp\\AccountCanvas.cs:165"}],"isError":false}}
```

取消：`{"jsonrpc":"2.0","method":"notifications/cancelled","params":{"requestId":2}}`

### 最小测试客户端 (Python)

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

## 4. 输出示例

### 4.1 Il2Cpp 骨架 — 省略 Il2CppInterop 内部成员前后对比

```csharp
// 之前（输出全部成员）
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
// 之后（默认）— 只保留模组用到的成员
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

去掉 `System.IntPtr` 引用后，`using System;` 也一并省略，`ValueType` 不再产生歧义因而简写。

### 4.2 Mono AI 大纲 — 原版 / 之前 / 之后

```csharp
// ilspycmd 原版
public static bool IsPreventInput => singleton.isPreventInput;

private void Awake()
{
    singleton = this;
}
```

```csharp
// 以前的大纲：存根被拆成两行且访问器缺少空格
public static bool IsPreventInput {get;}
private void Awake()
 {/* ... */ }
```

```csharp
// 现在的大纲：与骨架相同的 "声明;" 形式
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
  "purpose": "MelonLoader 模组 (DLL) 编写用 C# 参考资料",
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

### 4.4 搜索结果

```text
'KalpaPlayerInputManager' 搜索结果 8 条 · 参考资料 D:\Refs\KALPA（路径以此文件夹为基准）
[class] KalpaCosmicSymphony.KalpaPlayerInputManager  — public class KalpaPlayerInputManager : MonoBehaviour
    Assembly-CSharp\KalpaCosmicSymphony\KalpaPlayerInputManager.cs:14 · 成员 99 个
[method] KalpaCosmicSymphony.KalpaPlayerInputManager.InputInvoke  — private void InputInvoke(NewInputActionType newInputActionType, InputAction.CallbackContext context)
    Assembly-CSharp\KalpaCosmicSymphony\KalpaPlayerInputManager.cs:48
```

---

## 5. 生成的模组代码

### 5.1 Harmony 补丁 — Il2Cpp (public, `nameof`)

```csharp
// 目标：Il2Cpp.AccountCanvas → public void OnBtnLoginClick()
[HarmonyPatch(typeof(AccountCanvas), nameof(AccountCanvas.OnBtnLoginClick))]
internal static class AccountCanvas_OnBtnLoginClick_Patch
{
    // 在原方法执行前调用。返回 false 可跳过原方法。
    private static bool Prefix(AccountCanvas __instance)
    {
        return true;
    }

    // 在原方法执行后调用。
    private static void Postfix(AccountCanvas __instance)
    {
    }
}
```

### 5.2 Harmony 补丁 — Mono (private 方法、字符串名称 + 原参数)

```csharp
// 目标：KalpaCosmicSymphony.KalpaPlayerInputManager → private void InputInvoke(NewInputActionType newInputActionType, InputAction.CallbackContext context)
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

### 5.3 重载、ref、属性、构造函数的特性写法

```csharp
[HarmonyPatch(typeof(Note), nameof(Note.Judge), new Type[] { typeof(float), typeof(int) }, new ArgumentType[] { ArgumentType.Normal, ArgumentType.Ref })]
[HarmonyPatch(typeof(Player), nameof(Player.Speed), MethodType.Getter)]      // Postfix(Player __instance, ref float __result)
[HarmonyPatch(typeof(Player), MethodType.Constructor, new Type[] { typeof(string) })]

// 不可访问的类型
[HarmonyPatch]
internal static class Hidden_Run_Patch
{
    private static MethodBase TargetMethod() => AccessTools.Method(AccessTools.TypeByName("Game.Outer+Hidden"), "Run", new Type[] { typeof(int) });
    private static void Postfix(object __instance, int count) { }
}
```

### 5.4 模组项目 (Il2Cpp)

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

Mono（KALPA）会替换为 `net472` + `MelonLoader\net472\*.dll` + `KALPA CosmicSymphony_Data\Managed\{UnityEngine*,Unity.*,Assembly-CSharp*}.dll`。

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

## 6. 内部实现核心代码

### 6.1 不锁定 DLL 的加载 + 依赖缓存 (`BuiltinSignatureDumper`)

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
    using var stream = File.OpenRead(path);   // 通过流加载不会占用文件句柄
    return context.LoadFromStream(stream);
}
```

### 6.2 过滤 Il2CppInterop 管道成员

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

### 6.3 并行分析、顺序确定路径、并行写入

```csharp
var analyzed = new TypeSignatureInfo?[sorted.Length];
Parallel.For(0, sorted.Length, parallel, i => analyzed[i] = AnalyzeType(sorted[i]));   // 保持顺序

for (int i = 0; i < infos.Count; i++)                                                   // 大小写冲突后缀取决于顺序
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
    fileWritten?.Invoke(filePaths[i], content);   // 供转储后立即建索引使用
});
```

### 6.4 大纲：不访问方法体直接替换为 `;` (`RoslynOutliner`)

```csharp
public override SyntaxNode? VisitMethodDeclaration(MethodDeclarationSyntax node) => StubBody(node);

private static SyntaxNode StubBody(BaseMethodDeclarationSyntax node)
{
    if (node.Body == null && node.ExpressionBody == null) return node;

    var trailing = node.GetLastToken().TrailingTrivia;   // 将声明末尾换行移到 ; 之后
    var trimmed = TrimBeforeBody(node, node.Body?.OpenBraceToken ?? node.ExpressionBody!.ArrowToken);
    return trimmed
        .WithBody(null)
        .WithExpressionBody(null)
        .WithSemicolonToken(SyntaxFactory.Token(SyntaxKind.SemicolonToken).WithTrailingTrivia(trailing));
}
```

### 6.5 转储后立即内存索引

```csharp
var request = new DumpRequest { /* ... */ CaptureWrittenSources = true };
var result = await _dumpService.RunDumpAsync(request, Log, ct);
var index = ReferenceIndex.Load(output, ct, result.WrittenSources);   // 不重新读取磁盘

// ReferenceIndex.Build 内部
string text = preloaded != null && preloaded.TryGetValue(parsePath, out var cached) ? cached : File.ReadAllText(parsePath);
```

### 6.6 GUI 日志批量刷新

```csharp
private void AppendLog(string message) => _pendingLog.Enqueue(message);   // 可从任意线程调用

private void FlushLog()   // DispatcherTimer 100ms
{
    if (_pendingLog.IsEmpty) return;
    while (_pendingLog.TryDequeue(out var line))
    {
        if (_logBuffer.Length > 0) _logBuffer.Append('\n');
        _logBuffer.Append(line);
    }
    if (_logBuffer.Length > MaxLogChars) { /* 按行边界截断头部 */ }
    LogOutput = _logBuffer.ToString();
}
```

### 6.7 路径输入防抖 + 后台判别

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
    catch (OperationCanceledException) { /* 已有更新的输入 */ }
}
```

### 6.8 配置文件合并（保留其他键 + 备份 + 原子替换）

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

## 7. 扩展功能

### 新增 MCP 工具 (`Agent/Mcp/McpTools.cs`)

1. 在 `ModdingToolkit` 中添加返回 `ToolResult` 的方法（CLI 与 MCP 共用）。
2. 在 `McpTools.Create` 中添加条目：

```csharp
new()
{
    Name = "list_mod_folder",
    Title = "查看 Mods 文件夹",
    Description = "列出游戏 Mods 文件夹中的 DLL 列表。",
    ReadOnly = true,
    Properties = new[] { new McpProperty("game_path", "string", "游戏安装文件夹", Required: true) },
    Handler = (a, _) => Task.FromResult(toolkit.ListMods(a.Required("game_path")))
}
```

3. 如需命令行支持，在 `CliRunner` 中添加同名子命令，并更新技能 `references/workflow.md` 中的表格。

### 新增智能体（客户端） (`Agent/AgentInstaller.cs`)

1. 在 `AgentClient` 枚举中添加值，在 `DisplayName` · `TryParseClients` 中添加名称
2. 在 `SkillsRoot` 中添加用户/项目技能文件夹规则
3. 在 `RegisterMcpAsync`/`UninstallAsync`/`PrintStatus` 中添加 MCP 配置位置（若有官方 CLI 用 `RegisterWithCliAsync`，若是小型 JSON 文件用 `MergeMcpEntry`）

### 修改技能文档

修改 `agent/skills/melonloader-mod-reference/` 下的 MD 文件后，从下次构建起会自动内置进 exe。若想不构建直接测试：

```powershell
& $exe agent install --source ".\agent" --scope project --project "D:\Mods\Test"
```
