[한국어](../agent/README.md) · [English](../agent-en/README.md) · [日本語](../agent-ja/README.md) · [简体中文](../agent-zh-CN/README.md)

> このドキュメントは韓国語版の翻訳です。

# Modding Support Tool — AI エージェントプラグイン

Unity（Mono/Il2Cpp）ゲームに **MelonLoader で注入する MOD DLL を作成するとき**、エージェントがゲームコードの実際の型・メソッドシグネチャを確認しながら作業できるよう支援するスキル群です。Unreal Engine ゲームではこのツールの代わりに **UE4SS** を使用してください。

- スキル: [`skills/melonloader-mod-reference`](skills/melonloader-mod-reference/SKILL.md)
- MCP サーバー: `ModdingSupportTool.exe mcp`（判別・ダンプ・概要・検索・宣言読み取り・Harmony パッチ・MOD プロジェクト・クロージャ・ISIL ツール）

## インストール

最も簡単な方法は exe が直接インストールすることです。スキル MD ファイルを各エージェントのスキルフォルダに書き込み、MCP サーバーも登録します。

```powershell
ModdingSupportTool.exe agent install                        # この PC で検出された全エージェント（ユーザー全体）
ModdingSupportTool.exe agent install --client claude        # Claude Code のみ
ModdingSupportTool.exe agent install --client antigravity   # Antigravity のみ
ModdingSupportTool.exe agent install --scope project --project D:\Mods\MyMod   # プロジェクトフォルダのみ
ModdingSupportTool.exe agent install --source github        # GitHub から最新スキルファイルをダウンロードしてインストール
ModdingSupportTool.exe agent status                         # インストール状態
```

| エージェント | ユーザースキルフォルダ | プロジェクトスキルフォルダ | MCP 登録 |
| :--- | :--- | :--- | :--- |
| Claude Code | `~/.claude/skills/` | `.claude/skills/` | `claude mcp add --scope user` / `.mcp.json` |
| Antigravity (agy) | `~/.gemini/config/skills/` | `.agents/skills/` | `~/.gemini/config/mcp_config.json` |
| Gemini CLI など (Agent Skills) | `~/.agents/skills/` | `.agents/skills/` | `gemini mcp add --scope user` / `.gemini/settings.json` |

プラグインとしてインストールすることもできます。（この場合スキルのみが入るため、MCP は上の `agent install` で別途登録します）

```text
# Claude Code
/plugin marketplace add magjangin/modding-support-tool
/plugin install modding-support-tool@modding-support-tool

# Antigravity CLI（リポジトリを取得後、このフォルダを指定）
agy plugin install <リポジトリ>/agent

# Gemini CLI
gemini skills install https://github.com/magjangin/modding-support-tool --path agent/skills/melonloader-mod-reference
```
