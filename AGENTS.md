# RimAgent v2 — 通用 RimWorld AI Agent 核心 Mod 仓库

将任意外部 AI Agent（支持单 AI 与多 AI 并发）作为伙伴殖民者接入 RimWorld 1.7。本仓库为 **RimAgent 纯核心仓库（`rimagent.core`）**，不包含未发布的第三方角色包。

## 目录结构

| 路径 | 说明 |
|---|---|
| `RimAgent/` | **通用核心 Mod**（PackageId: `rimagent.core`，无角色/平台硬编码，不向存档写入自定义数据） |
| `RimAgent/Source/Core/` | `Bootstrap.cs`（Harmony/帧调度/日志）、`AgentConfig.cs`（热缓存配置）、`AgentPawnStats.cs`（10 项运行时小人倍率）、`CharacterModRegistry.cs`、`CharacterPawnNormPatch.cs`、`PawnPersona.cs`、`ModSettings.cs`、`JsonCodec.cs`、`MainThreadDispatcher.cs` |
| `RimAgent/Source/Domain/` | Server/Client 领域模型：`ColonySession`、`AgentRegistry`、`AgentClient`、`IAgentObserver`、`PawnResolver`、`ChatRoomService`（双群聊天室 `agents`/`colony` 与 `@` 多目标精准路由） |
| `RimAgent/Source/Transport/` | `HttpServer.cs`（零依赖 `TcpListener` HTTP/1.1 + SSE 服务，默认 `127.0.0.1:28080`）+ `McpHttpHandler.cs`（内置原生 Streamable HTTP MCP `/mcp`）+ `McpToolCatalog.cs`（19 个 MCP 工具的单一真源） |
| `RimAgent/Source/UI/` | `ChatRoomWindow.cs` + `ChatLauncherHud.cs`（游戏内手机 IM 悬浮窗，支持双群切换、未读红点、`@` 自动补全与头像点击聚焦）、`InspectPortraitPatch.cs` |
| `RimAgent/Source/Perception/` | `ColonyQuery.cs`（总览 + 10 类全图结构化查询）、`MapScanner.cs`（2D 地形扫描） |
| `RimAgent/Source/Actions/` | `ActionRouter.cs` 及 54 项动作实现（日常、医护、右键菜单/对话、技能 Gizmo、工作与优先派工、建造与区域、生产、防误伤作战、外交与调试） |
| `RimAgent/Source/Events/` | `LetterInterceptor.cs`（红信拦截与富文本清洗）、`RimTalkBridge.cs`（RimTalk 双向桥接） |
| `RimAgent/Source/Memory/` | `MemoryStore.cs`（按 `colonyId` 在存档外持久化 `chat.jsonl` 与 `events.jsonl`） |
| `RimAgent/Source/Harness/` | `InstalledAppLocator.cs`、`CodexDesktopBridge.cs`、`HarnessConnections.cs`、`HarnessIntegration.cs`、`HarnessManager.cs`（Antigravity / DeepSeek Harness / Codex Desktop 识别、接入、唤醒与清理） |
| `RimAgent/Bridge/` | `RimAgentMcpBridge.cs`（零依赖 .NET Framework 4.x Windows 原生常驻 stdio MCP 桥 `RimAgentMcp.exe` 源码） |
| `RimAgentMCP/` | 桌面端伴生脚本（`auto-connect.ps1`、`dsh-autoconnect.mjs`）+ 可选独立 Node stdio MCP 代理（`server.js`） |
| `.agents/skills/rimworld-play/` | 随包分发给 Harness 的陪玩技能文档 `SKILL.md`（由 `build.ps1` 复制到 `RimAgent/Companion/skills/`） |
| `scripts/` | `ci-e2e.ps1`、`test-harness.ps1`、`package-workshop.ps1`、`verify-workshop.ps1`、`smoke-workshop.ps1`、`sync-node-tools.ps1` |
| `tests/` | 离线单元测试与 `tests/e2e/` 实机沙盒回归套件 |
| `docs/` | `docs/workshop/`（工坊简介）、`docs/media/`（实机演示 GIF）、`docs/release/`（发布文档与验收数据）、`docs/audit/`（代码审查记录） |
| `build.ps1` | 使用 .NET SDK Roslyn + 游戏 .NET 10 程序集编译 `RimAgent.dll` 并用 .NET Framework 4.x `csc.exe` 编译 `RimAgentMcp.exe` |
| `relaunch.ps1` | 等待游戏退出后编译安装并重新启动 RimWorld |

## 可选角色扩展规范

- 角色包强依赖 `rimagent.core` 并在其后加载，通过 `AgentCharacterDef` / `CharacterModRegistry` 向核心注册人设、立绘、默认槽位与倍率保留策略。
- 核心内置共享基类 `Defs/AI_CharacterBase.xml` 与基因型图标 `Textures/UI/Icons/Xenotypes/RimAgent_AI.png`，不要求安装 Biotech、HAR 或角色包即可独立运行。

## 常用开发与测试命令

```powershell
# 编译核心（不安装）
.\build.ps1 -NoInstall

# 修改 McpToolCatalog.cs 后同步 Node 代理工具清单
pwsh -NoProfile -File .\scripts\sync-node-tools.ps1

# 离线回归测试
pwsh -NoProfile -File .\scripts\test-harness.ps1

# 实机隔离沙盒 CI/CD（会启动隐藏实例，请先关闭游戏）
.\scripts\ci-e2e.ps1 -WithoutBiotech
```
