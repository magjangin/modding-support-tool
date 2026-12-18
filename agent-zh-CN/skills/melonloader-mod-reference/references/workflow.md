[한국어](../../../../agent/skills/melonloader-mod-reference/references/workflow.md) · [English](../../../../agent-en/skills/melonloader-mod-reference/references/workflow.md) · [日本語](../../../../agent-ja/skills/melonloader-mod-reference/references/workflow.md) · [简体中文](../../../../agent-zh-CN/skills/melonloader-mod-reference/references/workflow.md)

> 本文档为韩语原版的翻译。

# 工作流详情 (MCP / CLI)

所有命令在 MCP 工具与 CLI 间共用同一套实现。CLI 格式为 `ModdingSupportTool.exe <命令>`，
可执行文件路径在 `references/local-install.md` 中。CLI 退出码：`0` 成功、`1` 输入错误、`2` 取消、`3` 失败。

## 1. 判别

```powershell
& $exe detect "D:\Games\MyGame"
```

输出关注项：

- `Unity 백엔드: Il2Cpp | Mono | Unknown`
- `MelonLoader: 설치됨/설치되지 않음`（已安装 / 未安装）
- 若为 Il2Cpp，`Il2CppAssemblies: 있음/없음`（有 / 无） — 若无，需先安装 MelonLoader 并启动一次游戏。
- `덤프 입력`（转储输入）、`덤프 엔진`（转储引擎）、`기본 출력 폴더`（默认输出文件夹）

## 2. 转储

```powershell
& $exe dump "D:\Games\MyGame" --out "D:\Refs\MyGame"
```

- MCP 的 `dump_game_reference` 若省略 `output_dir`，会写入 `<默认输出>\<游戏名>`。
- 默认目标为 `Assembly-CSharp.dll, Assembly-CSharp-firstpass.dll`。需要其他 DLL 时指定 `targets`（CLI `--targets`）。
- Mono 需要 `ilspycmd`（`dotnet tool install -g ilspycmd`）。若未安装，转储会失败并给出安装提示。
- Il2Cpp 转储默认省略 Il2CppInterop 内部成员（`NativeFieldInfoPtr_*`、`NativeMethodInfoPtr_*`、`(IntPtr pointer)` 构造函数等）。
  编写模组用不到它们。若确实需要，传 `include_interop_members=true`（CLI `--keep-interop`）。

### 输出文件夹结构

```
<输出>/
├── reference.json                    # 游戏、后端与模块信息（由工具读取）
├── Assembly-CSharp/                  # Il2Cpp：签名骨架 / Mono：ilspycmd 完整源码 (+ .csproj)
│   └── <Namespace 路径>/<Type>.cs    # Il2Cpp 嵌套类型为 <Outer>.<Inner>.cs（文件内含 // Nested in: Outer）
└── Assembly-CSharp-firstpass/
<输出>_Outline/                        # 仅 Mono：去掉方法体的大纲（相同相对路径）
```

## 3. 探索

```powershell
& $exe refs --ref "D:\Refs\MyGame"                                 # 各命名空间的类型数量
& $exe search "PlayerController" --ref "D:\Refs\MyGame"            # 类型/成员名称
& $exe search "*Score*" --kind method --ref "D:\Refs\MyGame"       # 通配符
& $exe search "note judge" --ref "D:\Refs\MyGame"                  # 包含所有词
& $exe search "GameManager.Instance" --ref "D:\Refs\MyGame"        # Type.Member
& $exe type "GameManager" --ref "D:\Refs\MyGame"                   # 完整声明（大纲）
& $exe type "GameManager" --member "AddScore" --ref "D:\Refs\MyGame"  # 仅单个成员（Mono 含方法体）
```

搜索结果单行格式：`[类别] 命名空间.类型.成员 — 签名`，下一行为 `相对路径:行号`。
若多个类型同名，`type` 会列出候选项，此时请用全名（`Il2CppAssets.Scripts.X`）重新调用。

## 4. 项目与补丁

```powershell
& $exe template "D:\Games\MyGame" "MyFirstMod" --author "me" --out "D:\Mods\MyFirstMod"
& $exe patch "GameManager" "AddScore" --kind postfix --ref "D:\Refs\MyGame"
& $exe closures "GameManager" "AddScore" --dummy "D:\Games\MyGame" --ref "D:\Refs\MyGame"   # Il2Cpp：lambda/协程地址、ICF
```

- 将生成的补丁代码中的 `namespace YourMod` 改为模组命名空间并保存为 `.cs` 文件。
- 若存在多个重载，每个重载会生成一个类，删掉不需要的即可。

## 5. 构建与验证

```powershell
cd "D:\Mods\MyFirstMod"
dotnet build -c Release                       # bin/Release/<tfm>/MyFirstMod.dll
dotnet build -c Release -p:CopyToMods=true    # 经用户确认后：复制到 <游戏>/Mods
```

启动游戏后，在 `<游戏>/MelonLoader/Latest.log` 中检查：

- 若依次出现 `Melon Assembly loaded: '.\Mods\MyFirstMod.dll'` → `MyFirstMod v1.0.0` → `by <作者>` → `N Mod loaded.`，即加载成功
- 模组的 `LoggerInstance.Msg` 输出会显示为 `[MyFirstMod] 消息`
- 检查 `[ERROR]` / `HarmonyException` / `MissingMethodException` / `TypeLoadException` 等异常
  - 若列表中没有该模组，确认 `MelonGame` 的公司名与游戏名是否与 `<游戏>_Data/app.info` 一致

## MCP 工具参数速查

| 工具 | 必填 | 可选 |
| :--- | :--- | :--- |
| `detect_unity_backend` | `path` | |
| `dump_game_reference` | `game_path` | `output_dir`, `targets`, `engine`(auto/signature/ilspy), `include_interop_members`, `outline` |
| `describe_reference` | | `reference_dir` |
| `search_reference` | `query` | `kind`(all/type/member/method/property/field), `namespace`, `limit`, `reference_dir` |
| `read_reference_type` | `type` | `member`, `include_bodies`, `max_chars`, `reference_dir` |
| `generate_harmony_patch` | `type`, `method` | `patch`(both/prefix/postfix), `reference_dir` |
| `inspect_closures` | `type` | `method`, `dummy_path`(游戏文件夹或 DummyDll), `assembly`, `max_chars`, `reference_dir` |
| `generate_melon_mod_project` | `game_path`, `mod_name` | `author`, `output_dir`, `overwrite` |
| `dump_game_isil` | `game_path` | `output_dir` |
| `inspect_isil_method` | `type` | `method`, `dummy_path`, `isil_path`, `max_chars` |
| `search_isil` | `query` | `type_filter`, `isil_path`, `limit` |

省略 `reference_dir` 时按以下顺序查找：当前会话最后一次转储 → `mcp --ref` 值 → 环境变量 `MST_REFERENCE_DIR` → 默认输出文件夹。
若默认输出文件夹下存在多个游戏的参考资料，会列出列表供你选择一个作为 `reference_dir` 传入。
