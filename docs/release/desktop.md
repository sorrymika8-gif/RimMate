# 桌面接入与玩家配置

打开「Mod 设置 → RimMate → 桌面应用接入 → 高级」。**没有旧配置的全新安装默认关闭三个槽位。** 从旧版导入的配置可能已有启用的槽位，建议在读档前核对。配置和移除按钮用于管理 MCP 注册和配套文件，保留桌面应用、其他服务与已有会话。

## 首次接入

1. 为每位伙伴指定独立的 Agent ID。空白身份统一回退为 `default`。启动路径留空即可自动识别系统登记的桌面程序。有多个安装时可点「采用候选」切换，也可手填本地 `.exe` 的完整路径。点「刷新应用列表」只更新检测结果，点「恢复自动识别」清空指定路径。
2. 点「配置 RimMate 接入」。成功后自动勾选当前槽位。默认优先使用随包提供的 `RimMateMcp.exe`，不可用时回退到本机 HTTP。勾选「配置接入时直连 HTTP」可直接使用 HTTP。DSH 和 Codex 可在配置前设置工具超时秒数。Antigravity 不使用此项，旧配置中的无效超时值也不会阻止接入。
3. 按客户端提示登录和授权。应用尚未识别新配置时，刷新 MCP 或重启相应客户端。载入存档后点「立即拉起」，可让客户端调用 `rimmate_get_colony` 核对殖民地和绑定小人。主菜单中的「立即拉起」只启动应用。
4. 也可用「复制 MCP 地址」在本机客户端自行添加名为 `rimmate` 的 Streamable HTTP 服务，例如 `http://127.0.0.1:28080/mcp?agentId=gpt`。手动连接时可保持全部槽位关闭。

**同一款桌面应用的多个槽位共用一个托管的 `rimmate` 注册。** 「共享接入」显示注册所用的传输和 Agent ID。再次配置会更新所有共用者的默认身份。省略 Agent ID 时工具会沿用连接身份，要求调用者一致的操作（如 Debug）可能拒绝另一个槽位的 ID。需要独立身份时，请在各自独立的客户端配置中使用对应的 MCP 地址。

## 从 RimAgent 升级

停用旧核心，启用 `rimmate.core`。角色包如有依赖，也要切换到适配 RimMate 的版本。请保留原始数据和存档备份。开启 Biotech 时，读档会把缺失的旧基因型 `RimAgent_AI_Xenotype` 解析到 `RimMate_AI_Xenotype`，无需手动编辑存档。

首次正常启动且尚无 `RimMate/config.json` 时，游戏会识别同一数据目录中的 `RimAgent/config.json`。符合旧版 v2 格式时，会导入配置、角色绑定和已知殖民地缺失的 `chat.jsonl`、`events.jsonl` 文件。旧文件保留。已有新配置时跳过自动导入。旧桌面会话关联、脚本和客户端注册不随游戏数据导入。

**桌面端需逐个配置。** 在「高级」里核对 Agent ID，点「配置 RimMate 接入」，再刷新 MCP 或完全退出并重开对应应用。配置时可迁移带有旧托管标记且内容校验通过的接入。手写、改过或归属不明的文件请先核对面板提示，避免误删其他同名服务。手动接入时使用 `rimmate` 服务、`rimmate_*` 工具和新版 `RimMateMcp.exe` 或复制的 HTTP 地址。

## 旧数据合并与槽位修复

如果已有新配置却缺少旧记录，可在源码仓库根目录用 PowerShell 7.4 以上版本运行[迁移脚本](../../scripts/migrate-rimagent.ps1)。默认查找 Windows 用户目录下的 `AppData\LocalLow\Ludeon Studios\RimWorld by Ludeon Studios`。使用自定义数据路径时给两条命令都加上 `-SaveData '数据根目录'`，该目录应包含 `RimAgent\config.json`。

仅合并缺失数据时，去掉下面命令中的两个 `-Restore` 选项。需要其中一项时只保留对应选项。

```powershell
# 先预览，核对将要更改的身份和文件
pwsh -NoProfile -File .\scripts\migrate-rimagent.ps1 -RestoreKnownSlots -RestoreAppearance

# 退出 RimWorld 后应用与预览相同的选项
pwsh -NoProfile -File .\scripts\migrate-rimagent.ps1 -RestoreKnownSlots -RestoreAppearance -Apply
```

- 默认合并保留新配置已有值，补齐缺失的设置、无冲突的角色资料和历史记录。旧目录保持原样。覆盖已有文件时，脚本把原文件备份到 `RimMate/before-rimagent-<标识>/`，并输出备份路径。脚本不改写游戏存档或桌面注册。
- `-RestoreKnownSlots` 仅适用于曾删除并按下表顺序重建槽位、且表中原身份仍有角色资料的情况。若编号身份已有人物资料、同类槽位有多个或目标身份被占用，脚本会停止。成功修复后，相关身份在各殖民地的桌面会话关联会清空。桌面应用内的历史对话仍保留。请重新配置接入，需要新对话时开启「允许新建会话」。
- `-RestoreAppearance` 用旧配置中的三个开关覆盖新值，包括修复旧衣服染色、角色白色着色和伙伴群气泡。已在新版本单独调整过这些开关时，可省略此项。

| 桌面应用 | 槽位 ID | 编号身份 | 恢复为 |
|---|---|---|---|
| Antigravity | `antigravity-1` | `agent-1` | `default` |
| DeepSeek Harness | `dsh-2` | `deepseek-2` | `deepseek` |
| Codex | `codex-3` | `gpt-3` | `gpt` |

## 接入检查

1. 客户端应列出 `rimmate_health` 和 `rimmate_get_colony` 等工具。若仍只列出旧工具，确认已配置新接入并刷新客户端。不要靠反复删除和新建槽位恢复连接。
2. 读档后，不传 `agentId` 调用 `rimmate_health`。检查 `inGame`、`colonyName` 和 `mcpAgentId`。若面板显示「身份不符」，把槽位 Agent ID 与原绑定核对后重新配置。改端口后先重启游戏，再重新配置各客户端。
3. 不传 `agentId` 调用 `rimmate_get_colony`，核对 `myAgent.agentId`、`bound`、`found` 和 `pawn`。若返回 `agent not registered`，先排查身份错位。确认确实需要新绑定时，再用 `rimmate_list_pawns` 和 `rimmate_bind_pawn` 选择目标小人。
4. 在伙伴群点名一位伙伴，核对目标客户端是否收到消息、是否从正确身份在原群回复。仅有进程运行或状态 `queued` 仍需检查工具调用和回信。

## 什么时候会唤醒

关闭「允许自动拉起已启用槽位」后，新版联动只接受手动同步，读档、聊天、后台事件与断线均不会自动拉起伙伴。关闭此开关不会关闭正在运行的应用或现有监听。开启后，在各槽位的「高级」中选择触发条件。

| 选项 | 行为 |
|---|---|
| 读档唤醒、玩家消息唤醒 | 分别控制读档与收到玩家消息时的自动唤醒。保留点名过滤 |
| 额外唤醒事件 | 填写逗号分隔的事件名，例如 `agent_chat,threat_spotted,persona_changed`。普通小人的 `colonist_chat` 需先在「聊天与 RimTalk」开启发言事件。不会用伙伴自己的发言唤醒自己 |
| 已在监听也唤醒 | 默认已连接事件流时不追加事件提醒，普通工具查询不算持续监听 |
| 忙时也投递提醒 | DSH 与 Antigravity 默认只报告会话忙，勾选后可尝试投递。手动同步可补投。Codex 显示「会话忙时，提醒排队」，由桌面队列处理，不提供此开关 |
| 冷却秒数 | 按槽位合并短时间内的事件，保留最新提醒。设为 0 可关闭冷却，原始聊天仍保留 |
| 重试间隔秒数、断线后重新接入 | 默认按 30、60、120 秒的间隔重试，留空关闭重试。曾经确认在线的伙伴掉线后是否重连另行选择 |
| 允许新建会话 | 关闭后找不到匹配会话时停止。若已有记录无法续接，可开启此项，在对应存档点「下次新建会话」后重新同步。旧会话保留 |

桌面进程运行、提示入队、伙伴在线和实际读到消息是不同状态。唤醒仅提供存档、身份和触发原因，由伙伴依据玩家意图决定是否行动、问候或监听。**唤醒和模型回复可能消耗额度**，角色人设、殖民地与聊天内容可能发送给模型服务商。

## Codex 更新与自定义安装

RimMate 按应用名发现 Codex，无需指定版本号。旧配置中指向 `WindowsApps\OpenAI.Codex_*\app\Codex.exe` 或 `ChatGPT.exe` 的路径在原安装注销后，会跟随相同应用名和发布者的系统登记。面板显示「已跟随应用更新」及实际路径。原路径和勾选状态保留，已关闭的槽位需自行勾选。打开面板可点「刷新应用列表」立即重新检测。

普通 Windows 安装也可通过卸载注册表中的 Codex 桌面名称、程序位置和同目录下的 `resources\codex.exe` 识别。便携版或未登记的安装可直接指定桌面程序。请勿将启动路径设为 `resources\codex.exe`，它是桥接所用的内置命令行程序。自定义目录失效时请修正路径或恢复自动识别。能启动桌面程序的版本仍需提供兼容的 app-server 和唤醒协议，才能自动接收提醒。

## 更新旧配置与移除

升级 Mod 不会自动改写客户端文件。新版仅处理与本次读档、槽位和唤醒请求匹配的回执，DSH 和 Antigravity 的旧脚本也需要同步更新。旧版伴生脚本可能仍按旧规则唤醒，早期测试脚本还可能带有自动清理逻辑。先停用旧脚本，确认原有手动修改已备份，再对需要更新的应用点一次「配置 RimMate 接入」。早期托管文件可能缺少内容校验。玩家自建的配置与脚本需自行更新。改端口后先重启游戏，改身份、传输或工具超时后也需重新配置相应客户端。

临时暂停联动可取消勾选。勾选、删槽、读档、重试及禁用 Mod 都不会增删托管接入。需要清理时先停用同一应用的其他槽位，再点「移除 RimMate 接入」。移除后当前槽位保留并停用。可继续移除槽位，包括最后一项。玩家主动删除的槽位不会在下次启动时补回。

## 配置范围

| 应用 | 点「配置 RimMate 接入」后 | 保护措施 |
|---|---|---|
| Antigravity | 在 `.gemini/config/plugins/rimmate` 中配置 MCP 插件、桥和 PowerShell 伴生脚本 | 已有手写同名插件时跳过。仅处理已知的托管文件，保留其他文件 |
| DeepSeek Harness | 在 DSH 主目录写入 `cordis.patch.yml`，加载 MCP 和 Cordis 插件。首次联动可注册 RimMate 自己的 `dsh-workspace` | 保留手写或已修改的补丁。移除时保留工作区和会话 |
| Codex Desktop | 在 Codex 主目录的 `config.toml` 中为 `rimmate` 服务的所有工具设置免审批。可选技能放在 `skills/rimworld-play` | 保留手写服务和技能、项目信任、沙盒及其他 MCP 服务的审批设置。移除接入时一并清除该规则，保留其他配置及文件编码 |

**Codex 会自动允许该服务当前和后续新增的工具**，包括小人操作、建造、战斗和调试。游戏内的身份校验与防误伤规则仍然生效。此设置适用于共享该接入的所有槽位，支持 stdio 和 HTTP。

旧版托管接入（包括仅调试工具免审批的版本）需重新点一次「配置 RimMate 接入」，再刷新 Codex 的 MCP 配置或重启 Codex。手动接入可在自己的 `[mcp_servers.rimmate]` 段内设置 `default_tools_approval_mode = "approve"`。单独为某个工具指定的审批规则优先于服务默认值。

新版托管文件及配置段带有内容校验，遇到手动改写时保留用户内容。桌面端正在使用的可执行文件可能留下缓存。自定义启动路径仍需相应桌面版的配套组件，例如 Codex 内置的 app-server。

## 更名前的离线验证记录

本轮通过隔离目录、模拟进程、模拟控件与协议替身验证桌面接入逻辑。**本轮未在真实桌面应用中重做三端登录、拉起与模型回复验收。** 游戏测试模式可以核对定向事件，但会跳过实际启动应用。以下检查可通过 `pwsh -NoProfile -File scripts/test-harness.ps1` 和 `pwsh -NoProfile -File tests/harness-wake.ps1` 复跑。

| 检查 | 本轮结果 |
|---|---|
| [桌面识别](../../tests/harness-locator.ps1) | 62 项隔离检查通过，覆盖旧包注销、安装残留、运行中更新、多个发布者、Win32 注册及指定路径 |
| [面板](../../tests/harness-panel.ps1)与[托管配置](../../tests/harness-install.ps1) | 65 项面板及 198 项隔离配置检查通过，覆盖按钮行为、共享身份、stdio 和 HTTP、Codex 服务免审批、旧版迁移、保留手动修改及移除后的文件恢复。未操作系统剪贴板 |
| [唤醒策略](../../tests/harness-wake.ps1)与[连接状态](../../tests/harness-connections.ps1) | 总开关、按槽位定向、监听状态、事件合并、重连及手动同步通过 |
| [Antigravity](../../tests/antigravity-sidecar.ps1) | Windows PowerShell 5.1 和 PowerShell 7 各 36 项通过。只续接明确绑定的对话 ID，无法验证时停止 |
| [DSH](../../tests/dsh-autoconnect.test.mjs) | 29 项通过。限定工作区与对话 ID，不再按标题或上次读档的缓存认领会话。恢复失败保留原会话 |
| [Codex 桥](../../tests/codex-bridge.ps1)与[桌面进程](../../tests/codex-process.ps1) | 模拟 JSON-RPC 覆盖同名隔离、队列去重、停用、唤醒失败及未知回执。进程识别 66 项通过 |

本地 HTTP 接口位于 `/api/v1/harness/`。用 GET `installed`、`desired` 查看候选与状态。POST `rescan` 只刷新候选。POST `trigger` 可传 `{"harnessId":"codex-main"}` 定向同步，省略时同步全部已启用的受支持槽位。伴生客户端通过 POST `sessions` 回传 `sessionId`、`wakeId`、`harnessId`、`agentId` 和 `conversationId`。相同回执可重试，过期或无归属的回执返回 HTTP 409。Codex 仅由内置桥确认。缺少有效上游响应时，桥返回连接不可达，游戏进程与存档状态未知。

## 历史桌面验收（RC6 至 RC8）

2026 年 12 月 19 日，使用已登录的 Windows 客户端、独立 RimWorld 1.7 快速开局、Harmony、RimTalk 和纯核心包。启动前新建空数据目录，没有复制原有的 `RimAgent/config.json`。当时三个槽位首次均未勾选，旧版自动填入了启动路径。已暂存原有的 RimAgent 托管接入，客户端登录态和其他服务保留。

在真实游戏界面进入「Mod 设置 → RimAgent → 桌面应用接入 → 高级」，逐个点「配置 RimAgent 接入」和「立即拉起」。测试关闭了自动读档联动。玩家消息通过游戏的 `POST /api/v1/player/chat` 进入 AI 伙伴群，每次只启用目标槽位或在唤醒前预置问题。要求当次回答结束后停止。客户端已有登录状态，未测试首次登录或手动授权页。

| 版本和应用 | 启动情况 | 游戏内核对结果 |
|---|---|---|
| RC6 · DeepSeek Harness | 从应用菜单正常退出，确认无进程后由面板拉起 | `DSH-483`，New Arrivals，Singleton |
| RC6 · Antigravity | 确认无进程后由面板拉起 | `AG-726`，New Arrivals，Lopez |
| RC6 · Codex | 桌面宿主原本在运行，后台桥新建回合 | `CX-591`，New Arrivals，Sky |
| RC7 · Codex | 第二个全新数据目录。面板调用桌面启动器，原有宿主仍在运行 | `CX-847`，New Arrivals，Hitomi |

[四条实机回执和时间](harness-live.csv)来自两局的游戏事件、会话回执与聊天记录。每条都核验了当次载入标识、会话 ID、发言方、群组、独立口令和殖民地名。DSH 和 Antigravity 在收到玩家消息后新建会话。Codex 先在群里留下测试问题，再点「立即拉起」。第二次 Codex 日志曾报告刷新模型列表超时，随后仍成功回复。两局均未发现引擎错误。

### Codex 会话写入权

独立的 app-server 如果直接续接旧会话并启动长期监听，桌面端会显示“已在另一个应用中打开”。新版桥接器只读取已绑定 ID 的元数据。ID 不可用或人设接入消息中的殖民地、Agent 与当前绑定不符时停止同步，不按标题另找同名会话。

新建时先让创建进程退出，再用独立的短时进程排队。本轮改为分页查看队列，同一唤醒 ID 已有待处理消息时只请求唤醒，其他旧提醒不会压住新请求。桌面端通过 `codex://threads/wake/<会话 UUID>` 在后台加载会话。状态 `queued` 只表示已排队，伙伴是否上线以 MCP 活动为准。若客户端未注册该协议，可在 Codex 中手动打开原会话。

此前使用独立的 `CODEX_HOME` 和离线模型配置实测本地 app-server。连续两次加载共创建一条会话、排队一次，桥接结束后未持有写锁。测试拦截了桌面唤醒请求，实际登录客户端的回信需单独验证。

### Codex 桌面进程识别

RC6 只比较进程名，可能将 `app/resources/codex.exe` 当成桌面程序。RC7 改用启动器路径后又会漏掉本机实际运行的桌面宿主。该 MSIX 的主应用是 `app/ChatGPT.exe`，入口 `app/Codex.exe` 只是启动器。宿主启动时间早于当时的测试，且承载开发会话，因此 **Codex 从完全关闭状态启动仍未验证**。

RC8 从 Windows 已登记的 Codex 安装包中读取应用清单，按包内宿主的完整路径核实进程，保留自定义路径，不把命令行进程用于桌面启动。当时的进程回归 61 项通过，RC8 实际游戏也正确识别了正在运行的宿主。RC8 的自动化回归不开启外部模型，表中的真实回信来自 RC6 和 RC7。

### 测试收尾

已恢复测试前的托管接入及伴生文件，复核客户端与正式游戏共 12 个原文件的 SHA-256，全部一致。正式游戏安装、存档和原路径缓存未被清空。先前打开的 Antigravity 和 DSH 已恢复运行。测试产生的独立模型会话、专用工作区和本地测试记录保留，未删除玩家历史。仍需在可退出宿主的独立环境验证 Codex 冷启动、跨存档桌面续接和首次授权。
