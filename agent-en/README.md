[한국어](../agent/README.md) · [English](../agent-en/README.md) · [日本語](../agent-ja/README.md) · [简体中文](../agent-zh-CN/README.md)

> This is a translation of the Korean document.

# Modding Support Tool — AI Agent Plugin

A skill bundle that helps AI agents verify actual type and method signatures in game code when creating **mod DLLs to inject with MelonLoader** into Unity (Mono/Il2Cpp) games. Use **UE4SS** instead for Unreal Engine games.

- Skill: [`skills/melonloader-mod-reference`](skills/melonloader-mod-reference/SKILL.md)
- MCP Server: `ModdingSupportTool.exe mcp` (tools for detection, dump, overview, search, declaration lookup, Harmony patches, mod projects, closures, and ISIL)

## Installation

The easiest method is having the exe install directly. It writes the skill MD files into each agent's skill folder and registers the MCP server.

```powershell
ModdingSupportTool.exe agent install                        # All detected agents on this PC (user-global)
ModdingSupportTool.exe agent install --client claude        # Claude Code only
ModdingSupportTool.exe agent install --client antigravity   # Antigravity only
ModdingSupportTool.exe agent install --scope project --project D:\Mods\MyMod   # Project folder only
ModdingSupportTool.exe agent install --source github        # Download and install latest skill files from GitHub
ModdingSupportTool.exe agent status                         # Installation status
```

| Agent | User Skill Folder | Project Skill Folder | MCP Registration |
| :--- | :--- | :--- | :--- |
| Claude Code | `~/.claude/skills/` | `.claude/skills/` | `claude mcp add --scope user` / `.mcp.json` |
| Antigravity (agy) | `~/.gemini/config/skills/` | `.agents/skills/` | `~/.gemini/config/mcp_config.json` |
| Gemini CLI, etc. (Agent Skills) | `~/.agents/skills/` | `.agents/skills/` | `gemini mcp add --scope user` / `.gemini/settings.json` |

You can also install as a plugin. (This installs only the skills, so register MCP separately with `agent install` above.)

```text
# Claude Code
/plugin marketplace add magjangin/modding-support-tool
/plugin install modding-support-tool@modding-support-tool

# Antigravity CLI (after cloning the repo, point to this folder)
agy plugin install <repo>/agent

# Gemini CLI
gemini skills install https://github.com/magjangin/modding-support-tool --path agent/skills/melonloader-mod-reference
```
