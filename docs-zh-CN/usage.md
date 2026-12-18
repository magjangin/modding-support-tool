[한국어](../docs/usage.md) · [English](../docs-en/usage.md) · [日本語](../docs-ja/usage.md) · [简体中文](../docs-zh-CN/usage.md)

> 本文档为韩语原版的翻译。

# 使用指南 (Usage Guide)

本文档介绍 `Modding Support Tool` 的使用方式（GUI、拖放、CLI、AI 智能体集成以及导出独立项目）。

> 本工具用于生成制作注入 Unity（Mono/Il2Cpp）游戏的 **MelonLoader 模组 DLL** 时供参考的 C# 参考资料。
> Unreal Engine 游戏请使用 **UE4SS**，Il2Cpp 方法体与原生二进制分析请使用 Cpp2IL / Il2CppDumper + Ghidra/IDA 等工具。

---

## 1. GUI

### 启动
- 不带参数运行 `Publish\ModdingSupportTool.exe`，或在开发时运行 `dotnet run --project ModdingSupportTool`。

### 步骤
1. **指定输入路径** — 点击 `[폴더 선택]`（选择文件夹）/ `[DLL 파일 선택]`（选择 DLL 文件）或节奏游戏预设按钮。（本机不存在的预设会禁用，鼠标悬停可查看路径）
2. **确认引擎判别** — 停止输入后稍等片刻，程序会在后台判别并显示 `Unity IL2CPP` / `Unity Mono` 徽章及依据，同时自动匹配引擎和输入文件夹（如 `MelonLoader/Il2CppAssemblies`、`*_Data/Managed`）。
3. **选项**
   - SignatureDumper：`Il2CppInterop 내부 멤버도 출력`（也输出 Il2CppInterop 内部成员 — 默认关闭，编写模组不需要，开启后输出体积接近翻倍）
   - ilspycmd：项目文件（`-p`）、按命名空间拆分子目录、**同步生成 AI 大纲**
4. **`[덤프 시작]`（开始转储）** — 日志窗口显示进度，完成后会在输出文件夹中生成结果与 `reference.json`。
   - 默认输出：在仓库内运行时为 `<仓库>/Decompiled`，仅运行发布版时为 exe 同级的 `Decompiled`

### AI 智能体集成区
- **`[🤖 AI 에이전트에 설치]`（安装到 AI 智能体）** — 将技能安装到本机检测到的 Claude Code、Antigravity、Gemini CLI 中并注册 MCP 服务器。重启智能体后生效。
- **`[연동 상태]`（集成状态）** — 在日志中输出各智能体的技能与 MCP 注册状态。
- **MCP 命令** — 手动注册到其他 MCP 客户端时可复制使用的命令。

### 状态显示、快捷键与复制
- **判别徽标颜色** — `Unity IL2CPP`/`Unity Mono` 为绿色，`未检测到`、`判别失败` 变为橙色，一眼就能看出需要手动选择引擎。
- **状态栏颜色** — 运行中为蓝色，成功为绿色，失败为偏红的橙色。转储或 ISIL 转储结束时会同时显示耗时（例如 `덤프 완료 (12.3초)`）。即使没有声音提示，也能通过颜色和文字区分结果。
- **快捷键** — `Ctrl + Enter` 开始转储，`Esc` 停止当前任务。
- **[복사]**（MCP 命令旁）— 将 MCP 服务器启动命令复制到剪贴板。**[로그 복사]** — 复制全部日志（用于报告问题或粘贴给智能体）。
- **日志自动滚动** — 只有停在最底部时才跟随新日志。向上滚动阅读时不会被拉回，滚回最底部后恢复跟随。
- **拖放** — 把游戏文件夹或 DLL 拖到窗口任意位置，即可填入输入路径框并重新判别引擎。转储进行中不接收；不是本机文件夹或文件时，在状态栏以失败提示。

---

## 2. 拖放 / 双击 ([`run_dump.bat`](../run_dump.bat))

- 将游戏安装文件夹或 `Assembly-CSharp.dll` 拖放到 `run_dump.bat` 上，判别后转储到 `Decompiled/`。
- 双击运行则会转储本机存在的第一个预设路径。
- 也可通过 `run_dump.bat [输入路径] [输出文件夹] [目标DLL列表]` 运行。

---

## 3. CLI

```powershell
ModdingSupportTool.exe help
```

### 转储
```powershell
# 新格式
ModdingSupportTool.exe dump "H:\muse dash hwa" ".\Decompiled\MuseDash"
ModdingSupportTool.exe dump "D:\Games\MyGame" --engine ilspy --no-outline
ModdingSupportTool.exe dump "D:\Games\Il2CppGame" --keep-interop

# 旧格式（照常可用）
ModdingSupportTool.exe --cli
ModdingSupportTool.exe "H:\muse dash hwa\MelonLoader\Il2CppAssemblies" ".\MyOutput" "Assembly-CSharp.dll"
ModdingSupportTool.exe -i "H:\steam\steamapps\common\A Short Hike" -o ".\Decompiled" -t "Assembly-CSharp.dll"
ModdingSupportTool.exe --outline ".\Decompiled\Assembly-CSharp" ".\Decompiled_Outline\Assembly-CSharp"
```

### 参考资料查询与代码生成（`--ref <转储文件夹>`，省略时使用默认输出文件夹）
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

### Hook 挂不上时：两阶段升级与 `closures` (Mono / Il2Cpp)
仅靠基础转储和 `search`（默认排除编译器生成的 lambda、闭包和状态机）就能完成绝大多数 Harmony 补丁。当 `type` 或 `patch` 检测到协程/lambda 并给出升级提示，或遇到以下情况时，可先用 `closures` 分析，再将 lambda 或 `MoveNext` 名称直接传给 `patch` 生成专用补丁代码：

- **Mono**：从 `*_Data/Managed` 提取 lambda、闭包、协程的 IL 摘要（调用、字符串、字段、分支），并由 `patch` 生成 `TargetMethod()` + 抗更新的动态查找回退代码。
- **Il2Cpp**：
  - 补丁在无关位置也会触发 → `⚠ ICF`：链接器把相同机器码合并到了同一地址，Il2CppInterop 补丁会挂到该原生地址上（`patch` 会添加 ICF 防护）。
  - 补丁了协程/async 方法却捕获不到方法体 → `→ 본문은 <X>d__N.MoveNext`（方法体位于 `<X>d__N.MoveNext`）以及状态和局部变量字段偏移（`patch` 会生成 `__state` 跟踪模板）。
  - 想补丁 lambda 或本地函数 → 给出可用于 Harmony 的真实 Interop 名称（包含重命名后的 `Method_Private_..._0`）和一行 ISIL 摘要。对于未暴露给 Interop 的方法，`patch` 会生成 `NativeHook` 模板。

建议向 `--dummy` 传入游戏根目录。它会查找 MelonLoader 生成的 `MelonLoader/Dependencies/Il2CppAssemblyGenerator/Cpp2IL/cpp2il_out`，并通过相邻 `MelonLoader/Il2CppAssemblies` 中的方法 token 确认真实的 Interop 名称（`Il2CppAssemblies에서 확인` / 已在 Il2CppAssemblies 中确认）。如果只传入 Il2CppDumper 输出的 `DummyDll` 文件夹，则只能按规则推测名称，本地函数会带有 `⚠ 추정`（推测 — 通常与真实名称不同）警告。此时若存在同一游戏的转储（`--ref`，省略时取 `reference.json` 中游戏根目录一致的转储），即可确认 lambda 名称。

### 读取方法逻辑：`dump-isil` / `isil` / `search-isil` (Il2Cpp)
Il2Cpp 基础转储不包含方法体。需要查看分支、计算或字段赋值时，可使用 MelonLoader 下载好的 Cpp2IL 转储 ISIL 文本进行读取。

```powershell
ModdingSupportTool.exe dump-isil "H:\muse dash hwa"                                # 生成 <游戏>/IsilDump（约 30 秒）
ModdingSupportTool.exe isil "StageBattleComponent" --isil "H:\muse dash hwa"       # 方法列表 + 字段偏移
ModdingSupportTool.exe isil "StageBattleComponent" "GameStart" --isil "H:\muse dash hwa"
ModdingSupportTool.exe isil "SpecialSongManager.HideBmsInfo" --isil "H:\muse dash hwa" # 嵌套类型（文件为 Outer_NestedType_Inner.txt）
ModdingSupportTool.exe search-isil "InvokeHideBms" --type "SpecialSongManager" --isil "H:\muse dash hwa"
```

- `isil` 会一并显示字段偏移表（`@0x28 invokeType`），便于直接读懂 ISIL 中类似 `[rbx+0x28]` 的引用。若存在精确匹配的方法名则仅显示该方法，否则显示签名中包含该文本的方法。
- `search-isil` 执行不区分大小写的纯文本子串搜索（非正则）。结果顺序**始终一致**：游戏代码（Assembly-CSharp）优先，按文件和行号排序；不指定 `--type` 时会跳过 `UnityEngine*` 和 `mscorlib`。默认返回 30 条，`--limit` 最高 500 条。
- 省略 `--isil` 时按以下顺序查找：当前进程（MCP）中上一次 `dump-isil` 结果 → 参考资料（`reference.json`）的游戏根目录。

### 命令拼写错误与选项值检查
- 既不是路径也不是选项的短单词（例如 `serach`）不再交给旧版转储格式处理，而是输出 `알 수 없는 명령`（未知命令）和最接近的命令（`search`），并以退出码 1 结束。
- `--engine`（CLI）与 `engine`（MCP）只接受 `auto | signature | ilspy`（别名 `signaturedumper`、`ilspycmd`）。未知值会报错，而不是像以前那样悄悄改为 `auto`。
- `dump-isil` 也可以用 `Ctrl + C` 停止，会先清理 Cpp2IL 子进程，再以退出码 2 结束。
- 需要值的选项后面紧跟另一个 `--选项` 时，不再把它当作值吞掉。以前在 `search "MoveNext" --include-generated --ref ".\Decompiled\MuseDash"` 中，`--include-generated` 会把 `--ref` 当作值，路径混进搜索词。`--include-generated` 现在是不带值的标志。
- `agent install` 的范围以 `--scope user|project` 为准；未指定时，`--project [文件夹]`、`--project-scope` 表示项目范围，`--user` 表示用户范围。以前 `--project-scope` 被接受却被忽略，结果安装到了用户全局。同时给出 `--user` 和 `--project` 时以退出码 1 提示。

### 退出码
- `0`：成功
- `1`：输入/参数错误（路径不存在、无默认路径、未知选项值）
- `2`：用户取消（`Ctrl + C`）
- `3`：转储/工具失败（未能转储任何目标程序集或部分失败、`type`/`patch`/`isil` 找不到类型或成员、无 ISIL 文件夹、Cpp2IL 异常退出等；搜索结果为 0 条不算失败）
  - 例如：未安装 `ilspycmd`，或 Il2Cpp 游戏尚未生成 `MelonLoader/Il2CppAssemblies`

若输出被重定向到管道或文件，会原样输出到目标位置（智能体调用时也能正常接收输出）。

---

## 4. AI 智能体集成

### 安装（一条命令）
```powershell
ModdingSupportTool.exe agent install                                   # 所有检测到的智能体，用户全局
ModdingSupportTool.exe agent install --client claude                   # claude | antigravity | gemini | all（可用逗号分隔多个）
ModdingSupportTool.exe agent install --scope project --project "D:\Mods\MyMod"
ModdingSupportTool.exe agent install --source github                   # 从 GitHub 下载安装最新技能 MD
ModdingSupportTool.exe agent install --source "https://example.com/agent"   # 同结构的其他 URL
ModdingSupportTool.exe agent install --source ".\agent"                # 本地文件夹（无需构建即可测试技能修改）
ModdingSupportTool.exe agent install --no-mcp                          # 仅安装技能
ModdingSupportTool.exe agent install --dry-run                         # 预览
ModdingSupportTool.exe agent status
ModdingSupportTool.exe agent uninstall --client claude
```

| 智能体 | 用户技能 | 项目技能 | MCP 注册 |
| :--- | :--- | :--- | :--- |
| Claude Code | `~/.claude/skills/melonloader-mod-reference` | `.claude/skills/...` | `claude mcp add --scope user` / `.mcp.json` |
| Antigravity | `~/.gemini/config/skills/...` | `.agents/skills/...` | `~/.gemini/config/mcp_config.json`（仅全局） |
| Gemini CLI 等 | `~/.agents/skills/...` | `.agents/skills/...` | `gemini mcp add --scope user` / `.gemini/settings.json` |

- 安装的文件：`SKILL.md`、`references/{workflow,scope,harmony-patterns,il2cpp-interop,project-setup}.md`，以及安装时生成的 `references/local-install.md`（exe 路径与替代 CLI 命令）。
- 若同名技能已存在且非本工具安装，则不会覆盖（加 `--force` 可强制覆盖）。
- JSON 配置会保留其他条目，仅修改 `modding-support-tool` 条目，并在首次修改时留下 `*.mst-backup` 备份。
- **注册到 MCP 的 exe 路径**即当前运行的 exe。请从通过 `publish.bat` 生成的 `Publish\ModdingSupportTool.exe` 运行安装，而非 `bin\Debug`。（移动 exe 后请重新运行 `agent install`）

### 作为插件安装（仅技能）
```text
/plugin marketplace add magjangin/modding-support-tool          # Claude Code
/plugin install modding-support-tool@modding-support-tool
agy plugin install <仓库>/agent                                  # Antigravity
gemini skills install https://github.com/magjangin/modding-support-tool --path agent/skills/melonloader-mod-reference
```

### 可以这样对智能体说
- “帮我确认 H:\muse dash hwa 游戏是不是 Il2Cpp，并转储 MelonLoader 参考资料”
- “在参考资料里找一下音符判定方法，用 Harmony Postfix 做一个把判定结果打印到日志的模组”
- “为这个游戏创建并构建 MelonLoader 模组项目（复制到 Mods 前先问我）”

智能体会按照技能（`melonloader-mod-reference`）依次执行 判别 → 转储 → 搜索 → 补丁/模板 → 构建；如果是 Unreal 游戏，则会提示使用 UE4SS。

---

## 5. 导出独立版 SignatureDumper

需要脱离模组项目的轻量控制台工具时使用。

1. 点击 GUI 右上角的 `[📦 SignatureDumper 소스 내보내기]`（导出 SignatureDumper 源码）并选择一个空文件夹。
2. 生成的文件：
   - `SignatureDumper.csproj` (`net472;net8.0`)
   - `Program.cs`（入口点）
   - `SignatureDumper.cs` — **与应用内置转储器核心完全相同的文件**
   - `README.md`
3. 运行：
   ```powershell
   dotnet run --framework net8.0 -- "<程序集文件夹>" ".\Decompiled" "Assembly-CSharp.dll" [--keep-interop]
   ```
   - Il2Cpp（MelonLoader `Il2CppAssemblies`）请使用 **net8.0** 运行。`net472` 构建无法读取面向 .NET 6 的 Il2CppInterop 程序集，会提示原因并失败（退出码 3）。`net472` 适用于 Mono 游戏。
   - 退出码：`0` 成功、`1` 缺少参数/输入文件夹不存在、`3` 转储失败
