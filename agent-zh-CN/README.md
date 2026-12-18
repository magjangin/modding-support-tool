[한국어](../agent/README.md) · [English](../agent-en/README.md) · [日本語](../agent-ja/README.md) · [简体中文](../agent-zh-CN/README.md)

> 本文档为韩语原版的翻译。

# Modding Support Tool — AI 智能体插件

为 Unity（Mono/Il2Cpp）游戏制作**通过 MelonLoader 注入的模组 DLL** 时，帮助 AI 智能体确认游戏代码中真实类型与方法签名的技能包。Unreal Engine 游戏请改用 **UE4SS**。

- 技能：[`skills/melonloader-mod-reference`](skills/melonloader-mod-reference/SKILL.md)
- MCP 服务器：`ModdingSupportTool.exe mcp`（判别、转储、概览、搜索、读取声明、Harmony 补丁、模组项目、闭包、ISIL 工具）

## 安装

最简单的方式是由 exe 直接安装，它会将技能 MD 文件写入各智能体的技能文件夹并注册 MCP 服务器。

```powershell
ModdingSupportTool.exe agent install                        # 本机检测到的所有智能体（用户全局）
ModdingSupportTool.exe agent install --client claude        # 仅 Claude Code
ModdingSupportTool.exe agent install --client antigravity   # 仅 Antigravity
ModdingSupportTool.exe agent install --scope project --project D:\Mods\MyMod   # 仅项目文件夹
ModdingSupportTool.exe agent install --source github        # 从 GitHub 下载并安装最新技能文件
ModdingSupportTool.exe agent status                         # 安装状态
```

| 智能体 | 用户技能文件夹 | 项目技能文件夹 | MCP 注册 |
| :--- | :--- | :--- | :--- |
| Claude Code | `~/.claude/skills/` | `.claude/skills/` | `claude mcp add --scope user` / `.mcp.json` |
| Antigravity (agy) | `~/.gemini/config/skills/` | `.agents/skills/` | `~/.gemini/config/mcp_config.json` |
| Gemini CLI 等 (Agent Skills) | `~/.agents/skills/` | `.agents/skills/` | `gemini mcp add --scope user` / `.gemini/settings.json` |

也可以作为插件安装。（此方式仅安装技能，MCP 需通过上方 `agent install` 单独注册）

```text
# Claude Code
/plugin marketplace add magjangin/modding-support-tool
/plugin install modding-support-tool@modding-support-tool

# Antigravity CLI（拉取仓库后指定此文件夹）
agy plugin install <仓库>/agent

# Gemini CLI
gemini skills install https://github.com/magjangin/modding-support-tool --path agent/skills/melonloader-mod-reference
```
