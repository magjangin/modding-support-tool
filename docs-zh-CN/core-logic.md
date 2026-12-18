[한국어](../docs/core-logic.md) · [English](../docs-en/core-logic.md) · [日本語](../docs-ja/core-logic.md) · [简体中文](../docs-zh-CN/core-logic.md)

> 本文档为韩语原版的翻译。

# 核心逻辑 (Core Logic)

本文档说明 Modding Support Tool **如何**运行，以及各阶段的规则和设计理由。
用法请见 [usage.md](usage.md)，代码示例请见 [code-snippets.md](code-snippets.md)。

> **适用范围**：本工具生成制作注入 Unity（Mono/Il2Cpp）游戏的 **MelonLoader 模组 DLL** 时供参考的 C# 参考资料。
> Unreal Engine 游戏属于 **UE4SS** 的范畴，Il2Cpp 方法体与原生二进制分析则属于 Cpp2IL / Il2CppDumper + Ghidra/IDA 等其他工具的范畴。

---

## 0. 一览图

```mermaid
flowchart LR
    In["游戏文件夹 / DLL"] --> Plan["DumpService.Plan<br/>(判别 + 引擎 + 输入修正)"]
    Plan -->|Il2Cpp| Sig["BuiltinSignatureDumper<br/>骨架 .cs"]
    Plan -->|Mono| Ilspy["ilspycmd<br/>完整源码"] --> Outline["RoslynOutliner<br/>_Outline"]
    Sig --> Manifest["reference.json"]
    Outline --> Manifest
    Manifest --> Index["ReferenceIndex<br/>(Roslyn 索引)"]
    Index --> Tools["搜索 · 读取声明 · Harmony 补丁 · 模组模板"]
    Tools --> MCP["MCP 服务器 (stdio)"]
    Tools --> CLI["CLI 子命令"]
    MCP --> Agents["Claude Code · Antigravity · Gemini CLI"]
```

所有入口点（GUI、CLI、MCP）共用同一套实现。

| 层级 | 文件 | 作用 |
| :--- | :--- | :--- |
| 入口点 | `Program.cs` | 无参数 → GUI，`mcp` → MCP 服务器，其余 → CLI |
| 判别/计划 | `Core/Detection/*`, `Services/DumpService.Plan` | 后端判别、引擎选择、输入文件夹修正、查找游戏根目录 |
| 转储 | `Core/BuiltinSignatureDumper.cs`, `Services/DumpService.cs` | 骨架/反编译、写入 `reference.json` |
| 大纲 | `Core/RoslynOutliner.cs` | 移除方法体 |
| 参考资料 | `Core/Reference/*` | 索引与搜索、Harmony 补丁、模组模板 |
| 智能体 | `Agent/*` | 公共工具包、MCP 服务器、技能/MCP 安装器 |

---

## 1. 转储计划 (`DumpService.Plan`)

根据单个输入路径决定“转储什么、用什么引擎、从哪个文件夹转储”。CLI、GUI、MCP 共用这一个函数，确保规则一致。

1. 路径规范化 (`Path.GetFullPath`) — 整理类似 `H:/game\Data` 的混用分隔符
2. `UnityBackendDetector.Detect` — 后端与推荐程序集路径
3. 引擎选择 — Mono 用 `ilspycmd`，其余（Il2Cpp / 未确定）用 `SignatureDumper`
4. 输入修正 — 若推荐路径是已存在的**文件夹**，则将输入切换过去（例如：游戏根目录 → `MelonLoader/Il2CppAssemblies`、`*_Data/Managed`）。若直接选择了 DLL，则保持该 DLL
5. `GameLocator.Find` — 向上查找游戏根目录（`*_Data`、`MelonLoader`、`UnityPlayer.dll`），并从 `*_Data/app.info` 读取公司名与产品名

### 后端判别规则 (`UnityBackendDetector`)

| 顺序 | 信号 | 结果 |
| :--- | :--- | :--- |
| 1 | 路径位于 `MelonLoader/Il2CppAssemblies` 内 | Il2Cpp |
| 2 | `*_Data/il2cpp_data/Metadata/global-metadata.dat` | Il2Cpp |
| 3 | `GameAssembly.dll` + `UnityPlayer.dll` | Il2Cpp |
| 4 | `*_Data/Managed/Assembly-CSharp.dll` 等 | Mono |
| 5 | `MonoBleedingEdge` 运行时 + `Managed` | Mono |
| - | 无 | Unknown（MCP/工具包会检查 Unreal/Godot 痕迹并提示 UE4SS 等） |

从游戏根目录查找 `*_Data` 时，最多扫描 8 层深度、**最多 4,000 个文件夹**（防止传入盘符根目录时卡死）。接收 `CancellationToken`，GUI 有新输入时会取消前一次扫描。

- **目标程序集名称检查**：`TargetAssemblyNames`（GUI 目标框、CLI `--targets`、MCP `targets`）只接受输入文件夹内的文件名。含路径的项（如 `..\Other.dll`、`C:\x.dll`）会被跳过，同一名称写两次也只转储一次（以前会清空并重写同一模块文件夹）。
- **无法创建输出文件夹**：只读驱动器或非法字符导致无法创建输出文件夹时，不再抛出异常，而是记录 `[오류] 출력 폴더를 만들 수 없습니다` 并返回失败结果。

---

## 2. 内置 SignatureDumper (`Core/BuiltinSignatureDumper.cs`)

Il2Cpp 游戏只有 MelonLoader 生成的代理程序集（`Il2CppAssemblies`）能作为托管代码读取，且其中**只有签名没有方法体**。因此通过反射还原声明并生成 C# 骨架。

### 2.1 加载：不锁定，只加载一次

- .NET：通过 `LoadFromStream` 加载到可回收的 `AssemblyLoadContext` 中。不持有文件句柄，转储期间不会锁定 DLL，结束后通过 `Unload()` 整体释放。
- 依赖在 `Resolving` 事件中按 `输入文件夹 → MelonLoader/net6 → net472 → net35 → Dependencies/SupportModules → MelonLoader` 顺序查找。
- **按名称缓存**：通过字节/流加载的程序集若将同一依赖加载两次，会导致类型身份分裂，因此按名称解析过一次后即从缓存返回。并行分析过程中也可能触发解析，因此用 `lock` 保护。
- 若一个类型都读不出，不会将空结果报告为“成功”，而是抛出异常（例如：.NET Framework 构建尝试读取面向 .NET 6 的 Il2CppInterop 程序集时提示原因）。

### 2.2 省略 Il2CppInterop 管道成员

若程序集引用了 `Il2CppInterop.Runtime`（或旧版 `UnhollowerBaseLib`），则视为 Il2CppInterop 代理，默认略去编写模组时用不到的运行时连接成员。

| 省略目标 | 原因 |
| :--- | :--- |
| `NativeFieldInfoPtr_*`, `NativeMethodInfoPtr_*` 静态 `IntPtr` 字段 | 原生元数据指针。模组代码不会直接使用 |
| `(IntPtr pointer)` 构造函数、静态构造函数 | 用于代理对象绑定 |
| `MethodInfoStoreGeneric_*` 嵌套类型 | 泛型方法指针存储结构 |

以 Muse Dash（喵斯快跑）为准**省略 59,155 个成员，输出从 10.1MB → 4.3MB (-57%)**。可通过 `IncludeInteropMembers`（GUI 复选框、CLI `--keep-interop`、MCP `include_interop_members`）恢复输出。

### 2.3 分析与写入

1. 按 `Namespace → Name → FullName` 顺序排序类型
2. **按类型并行**执行分析（`Parallel.For`，结果按排序索引存入数组 → 每次运行输出一致）
   - 类别（class/struct/interface/enum/delegate）、访问修饰符、`static/abstract/sealed`、基类与接口
   - 字段（`const` 值输出为 C# 字面量）、属性（get/set 独立访问器、`static`/`virtual`/`override`）、事件、构造函数、方法（`ref/out/params`、默认值、泛型）
   - `virtual` vs `override`：通过 `NewSlot` 标志 + `GetBaseDefinition()` 区分
3. **`using` 与名称冲突**：仅为文件中实际出现的类型生成 `using`，若当前命名空间、using、全局作用域中有两处以上存在同名类型，则加上命名空间限定。（例：`Il2CppSystem.Object` vs `UnityEngine.Object`）
4. **顺序决定路径，并行写入文件**：仅大小写不同的路径冲突会追加 `_2` 后缀，由于这依赖于顺序，因此先顺序确定路径，再并行写入文件。
5. 全局类型放在 `Global/` 文件夹中，但**不加 `namespace` 块**（若写出假的 `Global` 命名空间，模组代码跟着写 `using Global;` 就会报错）。

### 2.4 字面量格式

| 值 | 输出 | 原因 |
| :--- | :--- | :--- |
| `float` | `1.5707964F` | 没有后缀无法编译为 C# 常量；`"R"` 格式可精确还原数值 |
| `double` | `"R"` 格式 | 用可往返格式替代随运行时变化的默认格式 |
| `decimal` | `1.5M` | 必须带后缀 |
| `NaN` / 无穷大 | `float.NaN`, `double.PositiveInfinity` | 无法用数字字面量表示 |
| 字符串 / 字符 | 引号 + 转义 | `\n`、`\0`、控制字符 `\uXXXX` |

### 2.5 应用与独立项目如何共用同一份源码

在 csproj 中，`BuiltinSignatureDumper.cs` **既是编译目标，也是嵌入资源**（`Export/SignatureDumper.cs`）。“导出 SignatureDumper 源码”直接把该资源写出来生成 `net472;net8.0` 项目。因此该文件不使用较新的 BCL 专有 API 以确保在 `net472` 下也可编译，仅通过 `#if NETFRAMEWORK` 区分加载方式（.NET Framework 使用 `AppDomain.AssemblyResolve` + `Assembly.Load(byte[])`）。
验证：相同输入下，应用输出与导出的 `net8.0` 工具输出**逐文件完全一致**。

---

## 3. Roslyn AI 大纲 (`Core/RoslynOutliner.cs`)

Mono 游戏用 `ilspycmd` 会连方法体一起反编译，文件很大。大纲**只保留声明**，让智能体用更少 token 掌握结构。输出形式与 SignatureDumper 骨架同为 `声明;` 格式，智能体可以用同一方式阅读两者。

| 原文 | 大纲 |
| :--- | :--- |
| `void Awake() { ... }`（多行） | `void Awake();` |
| `public X() : base(1) { ... }` | `public X() : base(1);` |
| `public int Score => m_score + 10;` | `public int Score { get; }` |
| `get { return x; } set { x = value; }`（多行） | `{ get; set; }` 单行 |
| 字段、特性、文档注释、`using` | 原样保留 |

实现规则：

- 在 `CSharpSyntaxRewriter` 中访问方法、构造函数、析构函数、运算符时，**不调用 `base.VisitXxx`**。不去遍历终将丢弃的方法体内部，速度更快，方法体内的本地函数和 lambda 也会一并移除。
- 删除方法体前一个 token（通常是 `)`）后的换行，把原声明末尾的换行移到新的 `;` 之后，以保持行结构。
- 使用 `DocumentationMode.None` 避免把文档注释解析为结构树的开销，注释文本本身照常保留。
- 按文件**并行处理**（`Parallel.ForEachAsync`），统计信息用 `Interlocked` 汇总。
- 在每个文件顶部加上一行 `// [AI outline] ...`，让单独打开文件的智能体也知道方法体已被省略。

以 KALPA（1,177 个文件）为准：**2.55 秒 → 0.77 秒**，行数 108,465 → 40,398（减少 62.8%），字符数 3.2M → 1.0M（**减少 68.9%**，token 数与字符数成正比）。

---

## 4. `reference.json`

写入转储输出文件夹根目录的清单文件。每次转储模块时，仅替换同名模块的条目。

- 游戏名称、根目录、公司/产品名（`app.info`）、后端
- 各模块的引擎、源 DLL、相对路径、大纲路径、是否包含方法体、文件数、省略的 Il2CppInterop 成员数

智能体（MCP/CLI）通过该文件无需猜测即可得知参考资料类型，同时也作为索引缓存的更新依据（修改时间）。

- **安全写入**：`reference.json` 先写入 `reference.json.tmp` 再替换，写入中断时不会留下写了一半的文件。
- **保留无法读取的文件**：现有 `reference.json` 损坏无法读取时，覆盖前先另存为 `reference.json.bak`。手动改成 `"modules": null` 的文件也按空列表读取。

---

## 5. 参考资料索引 (`Core/Reference/ReferenceIndex.cs`)

让智能体直接对数千个 `.cs` 执行 grep/read 会消耗大量 token 和时间，因此只在内存中为声明建立索引。

- **根目录规范化**：即使传入 `X_Outline` 或模块文件夹（`X/Assembly-CSharp`），也会找到包含 `reference.json` 的转储根目录。
- **解析目标**：若同一相对路径存在大纲则解析大纲（更小更快），否则解析原文件。
- **并行 Roslyn 解析** + `CSharpSyntaxWalker`。递归遍历类型但不深入成员节点（忽略方法体）。
- 读取骨架中的 `// Nested in: Outer` 注释，将嵌套类型还原为 `Outer.Inner` → 可直接用于 `typeof(Outer.Inner)`。
- 成员签名会将多行参数压缩成一行保存。
- **缓存**：按根目录缓存在进程内，若 `reference.json` 修改时间变化则重建。
- **转储后立即内存索引**：首次打开刚写入的数千个文件时，由于杀毒软件实时扫描等原因需要数秒（实测：同一索引冷读 4.0 秒，之后 0.64 秒）。因此转储器/大纲器在写文件时通过 `FileWritten` 回调一并传递内容，MCP 转储直接用内存内容建索引 → **0.18 秒**。

### 搜索评分

| 匹配方式 | 分数 |
| :--- | :--- |
| 区分大小写完全匹配 | 100 |
| 不区分大小写完全匹配 | 98 |
| 以 `.查询` 结尾（`Type.Member`，省略命名空间） | 90 |
| 前缀匹配 | 70 |
| 包含（越靠前越高） | 30~50 |
| 包含以空格分隔的所有单词 | 40 |
| `*` / `?` 通配符 | 60 |

- 同分时类型排在成员前面，编译器生成类型（`<>c`, `__c`, `_d__N`, `DisplayClass`）扣 **-40 分**排在后面（不删除，因为补丁协程 `MoveNext` 时可能需要）。
- 结果格式为 `[类别] 全名 — 签名` + `相对路径:行号`，智能体只接收需要的文件位置。

### 读取声明

`read_reference_type` 会重新解析文件并只返回目标类型节点。默认使用大纲；指定 `member` 时则从**完整源码**中读取该成员（Mono 包含方法体）。会去除外层缩进并按 `max_chars`（默认 40,000 字符）截断。

---

## 6. Harmony 补丁生成 (`HarmonyPatchGenerator`)

根据参考资料中的实际声明生成 HarmonyX 补丁类。因为不靠猜测名称，减少了拼写和重载错误。

| 情况 | 生成规则 |
| :--- | :--- |
| public 方法 | `[HarmonyPatch(typeof(T), nameof(T.M))]` |
| 非公开方法 (Mono) | 用 `"M"` 字符串代替 `nameof` |
| 多个重载 | 每个重载一个类，用 `new Type[] { ... }` 指定 |
| `ref`/`out`/`in` 参数 | 补丁参数用 `ref`，指定重载时用 `ArgumentType.Ref/Out` |
| 构造函数 (`.ctor`) | `MethodType.Constructor`，有参数时必须提供类型数组，Postfix |
| 属性 | getter → `MethodType.Getter` + `ref T __result`，setter → `MethodType.Setter` + `value` |
| static | 无 `__instance` |
| 不可访问类型 | `[HarmonyPatch]` + `TargetMethod()` + `AccessTools.TypeByName("Ns.Outer+Inner")`，`__instance` 为 `object` |
| 泛型方法 / 类型 | 警告注释 + `MakeGenericMethod` 说明 |
| `typeof(T?)` | 仅值类型（`int?`）保留 `?`，引用类型 `string?` 去掉 `?`（防止编译错误） |

会一并带入原文件的 `using` 和类型命名空间，直接粘贴生成的代码即可解析名称。
Il2Cpp 会附上内联、不支持 Transpiler、`TryCast` 等注意事项，Mono 则附上 `___字段` 注入说明。

- **空成员名**：先去掉成员名前后空白，为空时提示“名称为空”。以前相似成员提示会列出该类型的全部成员。

---

## 7. MelonLoader 模组模板 (`MelonModTemplate`)

检查游戏文件夹并以**真实存在的路径**生成 `.csproj`。

| | Il2Cpp | Mono |
| :--- | :--- | :--- |
| TargetFramework | `net6.0` | 若 `MelonLoader/net472` 中存在 MelonLoader.dll 则为 `net472`，否则为 `net35` |
| 加载器 | `MelonLoader/net6/{MelonLoader,0Harmony}.dll` | `MelonLoader/net472\|net35/{MelonLoader,0Harmony}.dll` |
| 游戏引用 | `Il2CppAssemblies/{Il2Cpp*,UnityEngine*,Unity.*,Assembly-CSharp*}.dll` + Il2CppInterop | `*_Data/Managed/{UnityEngine*,Unity.*,Assembly-CSharp*}.dll` |

- 使用通配符引用完整引入所需的 Unity 模块，同时不引入 Mono 的 `mscorlib`/`System*`/`netstandard` 以避免重复定义。
- 所有引用均为 `Private="false"`（不把游戏已有 DLL 复制到输出目录）。
- `MelonGame` 的值取自 `app.info` 的公司名与产品名。若不一致，MelonLoader 不会加载该模组。
- `CopyToMods` 默认为 `false` — 涉及修改游戏文件夹的操作由用户主动开启。

验证：在 Muse Dash（喵斯快跑，Il2Cpp）和 KALPA（Mono）中，模板 + 生成的补丁均以 **0 警告 0 错误构建通过**，生成的 DLL 包含补丁类和 `MelonGame` 特性。

---

## 8. MCP 服务器 (`Agent/Mcp/McpServer.cs`)

未依赖外部 SDK，直接实现为按行分隔的 JSON-RPC 2.0（stdio）。

- **协议协商**：若客户端请求的版本在支持列表（`2025-11-25`, `2025-06-18`, `2025-03-26`, `2024-11-05`）中则原样响应，否则以最新版本响应
- 方法：`initialize`, `ping`, `tools/list`, `tools/call`, `notifications/cancelled`，以及空的 `resources/list` · `prompts/list`
- **并发处理**：每行都通过 `Task.Run` 交给线程池处理，因此耗时操作期间也能响应 `ping` 和取消请求。大多数工具处理器为同步代码，若直接等待会阻塞读取循环（历史 bug：`search_isil` 运行期间 `ping` 一直等到结束）。写入响应用 `SemaphoreSlim` 串行化
- **取消**：根据 `notifications/cancelled` 的 `requestId` 取消对应调用的 `CancellationTokenSource`
- **进度通知**：若带有 `_meta.progressToken`，则通过 `notifications/progress` 发送转储日志（300ms 节流）
- **保护 stdout**：MCP 模式下不附加控制台，并将 `Console.Out` 重定向到 stderr，防止非协议输出混入
- **错误区分**：工具执行错误与**输入校验错误（缺少必填参数、未知 `engine` 值等）**都以 `isError: true` 结果返回，而非 JSON-RPC 错误（MCP 2025-11-25 的建议，便于模型读取信息、修正参数后重试）。只有未知工具名或非字符串 `name` 才是 `-32602` 协议错误。非字符串的 `protocolVersion` 按最新版本协商
- **进度随完成结束**：工具返回响应后，不再为该请求发送 `notifications/progress`。多个输出回调同时触发时，每 300ms 窗口只发送一次
- **日志同步**：请求并行处理，因此 stderr 日志写入器用 `TextWriter.Synchronized` 包装
- **工具注解与模式**：除 `readOnlyHint` 外，显式给出 `destructiveHint`（仅转储、ISIL 转储和可 `overwrite` 的模板工具为 true）与 `idempotentHint`，输入模式中带有 `default`、`minimum`、`maximum`

- **批处理检查**：空批处理（`[]`）和批处理中不是对象的项，按 JSON-RPC 2.0 分别回复 `-32600 Invalid Request`。以前会被静默丢弃，客户端一直等待响应。
- **相同 id 的请求**：多个请求使用相同 id 时，先结束的请求不再删除后一个请求的取消项（`notifications/cancelled` 继续有效）。
- **进度通知文本**：200 字截断使用 `TextCut.Head`，不会拆开代理对。

---

## 9. 智能体安装器 (`Agent/AgentInstaller.cs`)

| 智能体 | 用户技能 | 项目技能 | MCP |
| :--- | :--- | :--- | :--- |
| Claude Code | `~/.claude/skills` | `.claude/skills` | 用户：`claude mcp add --scope user` / 项目：`.mcp.json` |
| Antigravity | `~/.gemini/config/skills` | `.agents/skills` | `~/.gemini/config/mcp_config.json` |
| Gemini CLI 等 | `~/.agents/skills` | `.agents/skills` | 用户：`gemini mcp add --scope user` / 项目：`.gemini/settings.json` |

- **技能来源**：默认为构建时嵌入 exe 的 `agent/skills/**`。`--source github`（或 URL）通过 HTTP 下载同一套文件列表；指定文件夹则复制该本地文件夹中的文件。
- **覆盖保护**：在已安装的技能文件夹中写入 `.modding-support-tool.json` 标记。若存在同名文件夹但无此标记（用户自建技能），不加 `--force` 不会改动。有标记时则会先删除再重新写入，避免旧版本残留文件。
- **配置合并**：允许注释和尾随逗号地读取 JSON，仅修改 `mcpServers.modding-support-tool` 并保留其他键。首次修改时留下 `*.mst-backup`，先写临时文件再原子替换，避免中途损坏。
- **优先使用官方 CLI**：`~/.claude.json` 是 Claude Code 运行时也会写入的大型状态文件，因此不直接修改它，而是通过 `claude mcp add` 注册（若同名已存在则先删后加 → 更新 exe 路径）。
- 生成 `references/local-install.md`，让已安装的技能知道 exe 路径和替代 CLI 命令。
- 公共文件夹（`.agents/skills`）只写入一次。
- **排除非技能文件**：以本地文件夹为来源时，`skills/` 下直接存放的文件（如 README）不当作技能。以前会把这类文件写进用户技能文件夹根目录，并以安装失败结束。
- **失败处理**：替换配置文件失败时会删除 `*.mst-tmp` 临时文件。无法启动 `claude`/`gemini` CLI（权限不足、可执行文件损坏）时，只把这一步记为失败，而不是让异常中断整个安装。卸载时若某个技能文件夹被锁定，只跳过该文件夹，其余照常清理。

---

## 10. GUI 性能 (`ViewModels/MainViewModel.cs`)

| 瓶颈 | 之前 | 之后 |
| :--- | :--- | :--- |
| 日志输出 | 逐行 `LogOutput += ...` → 全字符串重建（O(n²)）+ 逐行 UI 调度 | 从任意线程入队，100ms 定时器批量刷新一次。仅保留最近 200,000 字符 |
| 输入路径时判别 | 每次按键都在 UI 线程最多扫描 8 层目录 → 大文件夹下窗口卡死 | 300ms 防抖 → 后台运行 → 新输入时取消，扫描上限 4,000 文件夹 |
| 点击开始转储后 | 若判别仍在进行，引擎可能是旧值 | 等待判别任务完成后再开始 |
| 预设按钮 | 硬编码在 XAML 中（与代码重复维护） | 从 `PresetService.Presets` 生成，不存在的路径禁用 |

状态栏会同时设置 `StatusKind`（`Idle`、`Busy`、`Success`、`Failure`），用颜色区分结果。转储任务自始至终使用自己创建的令牌，而不是 `_cts` 字段，因此在任务进行中关闭窗口也不会抛出 `NullReferenceException`。等待判别期间按下的 `작업 중지` 也会生效（`WaitAsync`）。`연동 상태` 需要扫描 PATH 和主目录，因此在后台运行。

---

## 11. 控制台处理 (`Program.cs`)

由于是 `WinExe`，默认没有控制台。仅在输出**未被重定向到管道或文件时**附加到父控制台或新建控制台；否则若智能体通过管道运行却调用 `AllocConsole`，输出会跑到新窗口里去。`mcp` 模式完全不碰控制台。

---

## 12. 实测数据 (Release，同一台电脑)

| 项目 | 之前 | 之后 |
| :--- | :--- | :--- |
| Il2Cpp 转储（Muse Dash，2 个模块） | 4.5 秒 | **2.9 秒** |
| Il2Cpp 输出大小 | 10.1MB · 188,704 行 · 4,857 文件 | **4.3MB · 112,809 行 · 4,716 文件** |
| Mono 大纲（KALPA 1,177 文件） | 2.55 秒 · 行数减少 58.5% | **0.77 秒 · 行数减少 62.8% / 字符减少 68.9%** |
| 转储后立即建索引 | （重读文件时 4.0 秒） | **0.18 秒**（内存） |
| 索引后搜索 / 读取声明 | — | 3~40ms / 6~26ms |
| CLI `search` 1 次（新进程，含建索引） | — | 约 0.85 秒 |
| CLI `search-isil` 全盘扫描（Muse Dash ISIL 15,123 文件 · 343MB，Debug，缓存已热） | 0.84 秒 · 每次运行结果不同 | **0.52 秒 · 结果固定** |
| CLI `isil` 嵌套类型（`SpecialSongManager.HideBmsInfo`） | 0.50 秒 | **0.35 秒** |

## 13. ISIL 查询 (`Core/Isil/`)

- **文件索引 (`IsilFileIndex`)**：只扫描一次 ISIL 文件夹中的 `.txt`，按 `Assembly-CSharp` → `Assembly-CSharp-*` → 根目录文件 → 其他 → `UnityEngine*` · `mscorlib` 排序。若文件夹修改时间未变则复用缓存（MCP）。以前查找单个类型最多会递归扫描整个文件夹 4 次。简单名称不建全量索引，仅先查看 `Assembly-CSharp` 下级目录，因此 CLI（每次新进程）也不会变慢。
- **类型查找顺序**：文件名精确匹配 → 命名空间路径（`FormulaBase.StageBattleComponent` → `FormulaBase/StageBattleComponent.txt`） → 嵌套（`Outer.Inner` → `Outer_NestedType_Inner`） → 末尾名称相同的最短文件。
- **搜索 (`IsilInspector.Search`)**：通过 `Partitioner` + PLINQ `AsOrdered().Take(limit+1)` 在并行的同时固定结果顺序。以前的 `Parallel.ForEach` + `ConcurrentBag` 按先完成线程的顺序截断，导致每次结果不同，“共 N 条”也不是真实总数。现在最多收集 `limit+1` 条并仅提示“还有更多”。
- **字节预过滤 (`IsilTextMatcher`)**：当搜索词为 ASCII 时，不将文件解码为 UTF-16，而是直接在 UTF-8 字节中用 `IndexOfAny` 跳过首字符（大小写）并用 `Ascii.EqualsIgnoreCase` 比较。仅对命中的文件解码并逐行查看。
- **失败报告**：`IsilReport.IsError` 将文件夹缺失或类型/方法未找到通过 CLI 退出码 3 和 MCP `isError: true` 通知。`IsilLocator.LooksLikeIsilDirectory` 优先以 `Assembly-CSharp` 文件夹内存在 `.txt` 判定为 ISIL（修复把 C# 参考转储文件夹误判为 ISIL 的问题）。
- **Cpp2IL 转储 (`IsilDumper`)**：退出码非 0 即判为失败。以前即便失败，只要残留着上次转储也会报告成功。
- **防止误认游戏根目录**：为了没有 `Assembly-CSharp` 的转储，仍会辅助检查根目录和子文件夹中的 `.txt`，但在游戏安装根目录（含 `*_Data`、`MelonLoader` 或 `UnityPlayer.dll` 的文件夹）不做辅助判定。以前含 `steam_appid.txt` 的游戏文件夹会被误认为 ISIL 文件夹，返回空结果而不是"请先 `dump-isil`"的提示。
- **字符数上限**：`read_reference_type`、`inspect_isil_method`、`inspect_closures` 的 `max_chars` 截断使用 `TextCut.Head`，不会把代理对（表情符号等）从中间切开。

---

## 14. v1.2.0 增强与优化

- **Zero-Allocation 行遍历 (`IsilInspector.SearchFile`)**：
  - 用 `text.AsSpan().EnumerateLines()` 与 `ReadOnlySpan<char>` 匹配替代 `StringReader.ReadLine()`，使不匹配搜索词的 99.9% 行实现 0 字符串堆分配，消除大容量 ISIL 搜索时的 GC 停顿。
- **`ClosureInspector` Multi-Cache 架构**：
  - 通过基于 `ConcurrentDictionary<string, (DateTime, ClosureInspector)>` 的多文件夹缓存，解决了以往单实例缓存交替查询 `DummyDll`、`cpp2il_out`、`IsilDump` 字段偏移时反复销毁重建缓存的瓶颈。
- **Unity 6 与 MelonLoader v0.7.x 更新耐受性增强**：
  - 新增 Unity 6（元数据 v39、`PLATiNA LAB` 等）的 `data.unity3d`、`boot.config`、`UnityCrashHandler64.exe` 检测标记，并加强对 Cpp2IL 二进制与虚拟程序集各种子目录路径的自动识别。
- **自动绕过部署进程锁 (`publish.bat`)**：
  - 即使运行中的智能体（MCP）锁定了 `Publish/ModdingSupportTool.exe`，也会利用 Windows NTFS 重命名特性安全移至 `ModdingSupportTool.old.exe`，支持无停机重新部署。
