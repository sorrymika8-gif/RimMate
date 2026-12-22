# 核心服务、聊天与事件

下表以 [源码](../../RimAgent/Source) 和 [实机用例](../../tests/e2e/run.mjs) 为准。实机使用独立快速开局。标注「代码」的项目已定位实现，仍需在对应场景观察结果。一键接入、手动接入、桌面联动和重试另见 [桌面接入](desktop.md)。

## 运行与边界

| 需求 | 实现与限制 | 证据 |
|---|---|---|
| 一套核心服务连接多个 AI | `Core/Bootstrap.cs` 和 `Domain/ColonySession.cs` 按本次载入维护 Agent、连接和监控。配置与聊天记录按世界的持久随机值和种子归组。默认同世界分支及回档共享历史，载入前可在配置指定不同 memoryBranch，每次加载另发 sessionId | 实机同档连续重载两次，核验会话更换、一次通知和旧回执拒绝。不同世界、改名、同世界分支需另验 |
| 开局、读档和退出 | Harmony 监听 Game.FinalizeInit、Game.Dispose 与主循环。在长事件结束、当前 Game 匹配且地图可用后初始化。绑定、订阅、倍率刷新、通知和桌面同步可分别重试 | [启动测试](../../tests/startup-lifecycle.ps1) 覆盖旧回调、暂停与失败重试。旧日志曾在加载中访问 FreeColonists 抛空引用，本轮快速开局和重载未复现 |
| 游戏线程与超时 | `MainThreadDispatcher` 按批处理队列，一次排空上限 32。默认等待 8 秒。已超时的排队动作跳过，已开始的操作可能已生效，不能视为已撤销 | 代码、加载模拟、实机双 AI 并发。无长局压力指标 |
| 身份与绑定 | `AgentRegistry` 允许自定义 ID、名字和颜色，支持同一小人多绑定。显式绑定限玩家派系人形角色，允许追踪阵亡者。已保存 ID 失效时不接管同名其他人。优先用 ThingID，首次按名字要求唯一完整姓名或短名 | 实机绑定、误绑动物拒绝、切换、解绑、多号共存。历史非法绑定、同名候选及被俘场景需另验 |
| 生命周期和地图 | `PawnResolver` 返回 alive、dead、missing 及 on_map、other_map、in_container、in_caravan、world_pawn、corpse_on_map、gone，能取得时附 holder、mapId 和坐标 | 当前地图正常。容器、载具、远行、遗体和世界小人需实景核对。离图状态可查询，不代表可执行地图作业 |
| 持久化 | 存档数据目录下 `RimAgent/config.json` 记录开关、槽位、绑定与会话。临时文件写完再替换，无法解析的配置先保存为 `config.json.invalid-*`。核心不向游戏存档写自定义记录，角色包有独立降临记录 | 代码、实机沙盒配置、[人设与伤势测试](../../tests/character-registry.ps1)。按需备份本地记录，尤其是要移除角色包时 |
| 记忆与未读 | `Memory/MemoryStore.cs` 分殖民地写入 `memory/<colonyId>/chat.jsonl` 与 `events.jsonl`，内存缓存各 400 条，offset 和 limit 可翻到更早的持久记录，心跳仅实时推送，不进入历史缓存或磁盘。已有日志里的旧心跳会在读取时跳过，原文件保留。未读是当前游戏界面计数，房间过滤只适用于聊天。日志文件长期增长，读档时需读文件 | 实机分房与 all 标签回读。[分页测试](../../tests/memory-pages.ps1) 核对 400 条边界、身份过滤和重载前后顺序。成员和计数接口可查，红点、滚动、长档性能需目视和测量 |
| 本机访问 | `Transport/HttpServer.cs` 只监听 IPv4 回环。校验 Host 与有值的 Origin，同源浏览器与无 Origin 原生客户端可用。移除任意来源通配响应。头 64 KiB，正文 256 KiB，异步读请求 10 秒截止 | 实机本机请求成功、异源请求 403、非法 JSON 400。仅连接可信客户端，本机进程仍可调用，无账号认证。设计依据见 [MCP 传输规范](https://modelcontextprotocol.io/specification/2025-11-25/basic/transports#security-warning) |
| 兼容入口 | 内置 MCP、.NET Framework stdio 桥和可选 Node 代理共享同一游戏端。桥可在游戏离线时列工具和查询状态。收到写操作不确定回执时标记 `outcomeUnknown`，核对游戏状态后再决定是否重试 | [桥回归](../../tests/stdio-bridge.test.mjs) 覆盖断线、坏响应、只读重试和离线人设。实机覆盖原生桥并发及事件唤醒。可选 Node 代理通过模拟测试 |
| 权限边界 | `ActionRouter` 采用固定动作集。蓝图、工作单和标记交给游戏执行。直接攻击有友伤保护，右键攻击检查原生目标、优先级与下单过程 | 实机近远程友军拒绝且不征召。按钮、第三方 Mod 菜单、投射物误伤和范围效果不具备通用安全保证。MCP 写操作核对连接身份，本机 REST 和连接参数不提供主机级身份验证 |

## HTTP 与 MCP

默认根地址为 `http://127.0.0.1:28080`，下表 REST 路径均相对 `/api/v1`。读档前仅部分端点可用。REST 可能在 HTTP 200 中返回 `ok=false`，务必检查 JSON。端点没有跨来源浏览器授权。

| 方法和路径 | 用途及主要字段 | 证据 |
|---|---|---|
| GET `/health` | 版本、端口、测试标志、载入、游戏速度、时钟、会话、SSE 和角色 | 实机 |
| GET `/characters` | 已启用的角色定义、人设、种族、立绘、目标 Agent、倍率策略 | 角色组合实机 |
| GET `/colony`、`/pawns`、`/agents/{id}` | 总览、可选 detailed 小人列表和绑定详情。总览省略角色包人设正文。绑定详情的 `agent.systemPrompt` 对应 MCP 的 `myAgent.systemPrompt`，解绑或找不到小人时为空 | 实机 |
| POST `/agents/bind`、`/agents/unbind` | 建立或解除后续控制关系。解绑不删除档案 | 实机 |
| POST `/query`、`/map/scan`、`/actions` | 按 kind 查询、按坐标扫描、按 action 派发，详见 [游戏能力](gameplay.md) | 十类查询、扫描及动作子集实机 |
| GET `/chat`、`/memory`，POST `/player/chat` | 成员和聊天、历史事件、玩家发言。支持 room、mentions 及旧的 targetAgentId | 实机。player/chat 代表玩家身份，陪玩发言走 say |
| GET `/events/stream` | SSE 连接，按 agentId 路由。断线可用 Last-Event-ID 或 sinceSeq 回放近期事件。未指定 ID 是全局订阅 | 实机定向、多人、无自回声、跨载入续传 |
| GET `/harness/installed`、`/harness/desired` | 只读发现应用、MCP 地址、托管接入标记、连接和会话快照 | 实机与桌面替身 |
| POST `/harness/rescan`、`/harness/sessions`、`/harness/trigger` | 刷新应用、提交会话、同步桌面。旧载入或失效 DSH 监听器被拒绝 | 实机 dry-run 与 409 |
| 测试专用 `/test/reload`、`/test/multipliers`、`/test/character-policy` | 由 -rimagent-test 限制，重载还要求 quicktest、特定目录和额外开关 | 沙盒实机，禁止把测试脚本指向玩家存档 |
| POST `/mcp?agentId=…`，不加 REST 前缀 | JSON-RPC initialize、ping、tools/list、tools/call、通知。其余资源、提示词、模板列表为空。GET 返回 405。DELETE 目前只确认请求，不撤销身份 | 实机握手、通知、目录、调用、等待和唤醒。未做完整规范认证 |

## 聊天与 UI

| 需求 | 实现与限制 | 证据 |
|---|---|---|
| 打开、收起与快捷键 | `UI/ChatLauncherHud.cs` 读档自动开窗默认开启，可通过 autoOpenChat 关闭。收起时地图右下角显示「聊天」和未读数。空闲时 F8 切换，Enter 聚焦。对话框、搜索框、其他输入焦点应优先。打字时抑制游戏快捷键 | 隔离开局实测自动开窗、关闭保持与入口绘制。-rimagent-test 会跳过自动开窗。输入法与跨窗口焦点需另验 |
| 移动、缩放和记忆 | `UI/ChatRoomWindow.cs` 实现标题栏拖动、右下缩放、尺寸位置及上次房间持久化、滚动和红点 | 代码。不同分辨率、UI 缩放、底部操作栏遮挡及菜单层级需目视 |
| 房间和成员 | agents 供玩家与 AI 交流，colony 含普通殖民者。成员栏、头像定位、@ 候选和上下选择，Tab 或 Enter 补全 | 接口分房、成员与消息已验。头像、点击、触屏和输入法需目视 |
| 目标与回复 | agentId 选择连接身份。mentions 或稳定成员令牌指定收件人，优先于正文 @。不唯一或不存在的目标返回失败。默认 agents，可指定 room 或 replyToChatId。preview 可查实际接收者 | 实机与解析器测试 |
| RimTalk 互通 | RimTalk 对话默认合并到 RimMate 聊天窗口，可在「聊天与 RimTalk」关闭。已有配置保留原选择。离线代答、主动请求普通殖民者回复和 colonist_chat 事件可分别配置。同一小人多个接入按真实绑定查找 | 路由通过测试，未实测本版所有 UI 组合 |
| 角色名片 | `UI/InspectPortraitPatch.cs` 与角色注册表配合，显示立绘、根据检查面板调整位置 | 资源加载实机通过，遮挡、遗体与不同分辨率目视待验 |

## 事件目录

| 事件 | 触发与限制 |
|---|---|
| connected、colony_loaded、colony_unloaded、agent_auto_bound | SSE 建连、本次载入、卸载和角色自动绑定。卸载与普通事件共用单调序号。服务重启后序号重新开始 |
| harness_sync、harness_retry | 读档、手动同步与定向重试。回执和在线状态分开判定 |
| player_chat、agent_chat | 玩家发言、伙伴互相通知。普通 RimTalk 发言写入大群历史，不按玩家来信唤醒全部 AI |
| persona_changed | 保存人格时通知该小人的所有绑定槽位。手动切换或解绑只通知对应槽位。事件不携带人设正文，收到后重新调用 `rimagent_get_colony`。自动绑定沿用 `agent_auto_bound` |
| letter、letter_threat、letter_negative | 清理富文本后保留完整正文。letterSeverities 可按定义修改默认重要级别 |
| threat_spotted、threat_cleared | 分地图跟踪未倒地敌对小人，首次发现及敌对成员变化附带 ID 增减 |
| construction_count_changed、bill_count_changed | 分地图通知工程和生产单剩余数量变化。取消、暂停也可能使数量减少 |
| pawn_died、pawn_resurrected、pawn_downed、pawn_mental、pawn_location_changed | 小人的生死、倒地、精神状态或位置属性变更。看不到目标时部分状态无法判断 |
| pawn_injured、pawn_low_mood、pawn_hungry、pawn_idle | 默认阈值为 75%、25%、15%，状态冷却用 eventCooldownSec。空闲工种、时长和冷却均可配置 |
| heartbeat 与 SSE 保活 | 默认每 2 秒检查一次，包括暂停期间。各身份可配置 heartbeatSec。原生缓冲 eventBufferSize 默认 512。MCP 指定 afterSeq 可独立读取，SSE 通过 replay_gap 提示缺口 |

事件的自动验收集中在加载、同步、聊天、重载与回放。伤病、战斗、完工和信件触发条件来自代码核对，尚未逐项在新局制造场景。
