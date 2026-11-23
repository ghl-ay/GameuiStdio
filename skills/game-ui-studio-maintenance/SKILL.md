---
name: game-ui-studio-maintenance
description: 同步 Game UI Studio 客户端技能。用户说“更新 skill”“同步 skill”“检查 Game UI Studio 更新”时使用；只运行托管同步器，不手工复制或覆盖技能目录。
---

# Game UI Studio Maintenance

当用户要求更新、同步或检查 Game UI Studio 的 skill 时，执行下面的托管同步器，不要手工复制文件。

## Windows

```powershell
$studioHome = if ($env:GAME_UI_STUDIO_HOME) { $env:GAME_UI_STUDIO_HOME } else { "$env:USERPROFILE\.game-ui-studio" }
& "$studioHome\bin\game-ui-studio-sync.cmd" --client auto --json
```

## macOS

```bash
studio_home="${GAME_UI_STUDIO_HOME:-$HOME/.game-ui-studio}"
"$studio_home/bin/game-ui-studio-sync" --client auto --json
```

## 执行规则

1. 先运行同步器并读取 JSON 输出。
2. 向用户报告更新了哪些 skill、旧版本和新版本。
3. `restart_required=true` 时，明确告诉用户：当前会话不会自动重载 skill，请新开会话或重启客户端。
4. 同步失败时原样报告错误，不要回退为手工复制。
5. 不要修改 `~/.game-ui-studio` 之外的 MCP、模型、代理或项目配置。
