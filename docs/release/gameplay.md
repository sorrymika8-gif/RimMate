# 陪玩功能与验收清单

**当前目录提供 19 个 MCP 工具、10 类地图查询和 54 个动作。** 动作总数含 `say`、`prioritize` 和 4 个 Debug 动作。回执只证明所述步骤，派工、施工、生产和施法均需回查结果。

## 覆盖口径

验收列保留既有脚本范围和历史实机观察，不代表本轮新增选项均已实测。支持 `preview=true` 的操作可先预检。批量操作默认遇到预检缺口不提交，允许部分执行时传 `allowPartial=true`。`ok=false` 时仍应检查逐项结果，避免重试已完成的部分。

- **脚本** 表示 [实机脚本](../../tests/e2e/run.mjs) 对普通场景有明确断言。**条件** 需要随机局满足条件。**拒绝** 只验证错误或安全路径。**待测** 表示仍需准备对应场景。脚本中有用例不代表这次一定运行了该分支，实际结果以当次记录为准。
- [离线测试](../../tests/gameplay-contract.test.mjs) 可复核工具契约。它将 C# 目录声明与游戏路由、Node 实际返回的工具名、参数类型、枚举、必填字段和只读提示逐项比较。还以本地模拟 HTTP 服务验证 Node 代理转发、角色识别、调试工具隔离、跨读档队列和断流。复测命令为 `node --test tests/gameplay-contract.test.mjs`。
- [C# 工具目录](../../RimAgent/Source/Transport/McpToolCatalog.cs) 由原生 HTTP MCP 和 Windows stdio 桥共用。可选 [Node 代理](../../RimAgentMCP/server.js) 通过 HTTP 和 SSE 访问同一游戏。目录声明由客户端解释，服务端根据 [动作路由](../../RimAgent/Source/Actions/ActionRouter.cs) 实际执行。MCP 按工具核对动作，写操作只能使用已连接身份。
- `agentId` 默认使用客户端接入的 ID，未指定时为 `default`。查询、扫描和一般动作优先使用所绑角色所在地图，无可用地图时尝试当前地图。移动、个人操作和战斗还要求小人活着、在地图上、未倒地、未精神失常。地图管理动作可能在没有绑定小人的情况下生效。跨地图和远行时先复核 `mapId`。
- 旧名称 `move`、`attack`、`equip`、`create_zone`、`add_bill` 不在当前路由中。使用下表的明确名称。REST 动作统一发到 `POST /api/v1/actions`，需要显式提供 `action`。

## 入口及返回值

| 工具 | 需求、参数与实现 | 验收 |
|---|---|---|
| `rimagent_health` | 无参数。检查服务、读档状态、速度、会话和 Agent 通道，连接状态字段依所用传输而异 | 脚本，含 HTTP MCP 和原生 stdio |
| `rimagent_get_colony` | 可传 `agentId,mapId`。查看当前地图的时间、天气、库存、威胁、施工和角色状态。基地中心是估计值。 | 脚本 |
| `rimagent_list_pawns` | `detailed` 默认关。返回名字、ThingID、地图、坐标、存活状态、位置/载体、生命、心情、饥饿、休息、工作、征召等。详细模式或已绑定小人另含物品、服装、技能、特征、优先级和倍率相关属性 | 脚本，容器、远行队和遗体待测 |
| `rimagent_bind_pawn` | `pawn` 填确切 ThingID 或唯一昵称。可传 `displayName,chatColor`。绑定会持久化并应用已配置的倍率。 | 脚本，含切换和解绑 |
| `rimagent_unbind_pawn` | 解除当前客户端的绑定，按配置回落绑定专属倍率，保留受伤保护 | 脚本，核对解绑状态 |
| `rimagent_query` | `kind` 必填，可传 `mapId,keyword,offset,limit,agentId`。详见下表。 | 脚本逐一查 10 类结果是否成功，空结果也会通过 |
| `rimagent_scan_map` | 可传 `mapId` 和成对的 `x,z`。`radius` 默认 15，0 表示单格，自动裁到图边。`P` 标记蓝图和施工框架。同格已有建成建筑时优先显示建筑，电缆不遮挡框架。`includeCells=true` 返回地形、物体和通行性，实际能否放置以建造预检为准。 | 脚本检查网格和 `@`。边缘裁切、障碍物和电缆分类需目视 |
| `rimagent_say` | 动作 `say`。`text` 必填。建议明示 `room` 为 `agents` 或 `colony`。`mentions[]` 和 `targetAgentId` 指定点名，显式名单优先。可传 `replyToChatId,primaryTarget,parseMentions,showBubble,requestReply`，可用 `preview` 预览。 | 脚本，双群隔离、点名、气泡和回声 |
| `rimagent_chat` | `room` 默认 `agents`，也可选 `colony`。返回成员、未读数和历史。`offset,limit` 分页，默认每页 30 条。 | 脚本 |
| `rimagent_memory` | `room` 默认 `all`，可按群筛聊天。可用 `sessionId` 筛选事件，支持 `offset,limit` 分页，默认每页 30 条。 | 脚本 |
| `rimagent_wait_for_event` | `timeoutSec` 默认 60，传 0 轮询。默认消费通道队列，显式 `afterSeq` 可不消费地读取并按 `nextSeq` 翻页。检查 `droppedThrough` 判断是否丢失历史，`mergeMs` 控制合并时间。 | 脚本，含 HTTP MCP 与原生 stdio |

其余 8 个动作工具按下面的职责分组。动作名称对应 `action` 字段，只有 `rimagent_prioritize` 和上面的 `rimagent_say` 由 MCP 自动填动作名。

## 地图查询

见 [ColonyQuery.cs](../../RimAgent/Source/Perception/ColonyQuery.cs) 和 [MapScanner.cs](../../RimAgent/Source/Perception/MapScanner.cs)。`limit` 默认 40，必须为正整数。`offset` 从 0 开始，各类查询均支持 `keyword`。

| kind | 返回信息 | 实玩时应核对 |
|---|---|---|
| `deep_ores` | 默认四方向连通，`diagonal` 可含对角。坐标均值、总量及最多 4 个样本，`includeCells` 返回完整矿格。 | 均值可能不在矿上，下钻以样本格为准 |
| `power_nets` | 电网功率、储能、电池、发电设备、用电设备和传输节点，另列未通电的我方建筑。 | 未通电可能是手动关闭 |
| `threats` | 敌对小人和敌对动物的身份、派系、位置、生命和武器，`includeDowned` 控制倒地目标。 | 未覆盖敌方炮塔、环境灾害或整张世界地图 |
| `animals` | 动物 ID、坐标、我方驯养和食人状态。按简称或定义名筛选 | `tamed=false` 也可能是商队动物 |
| `workbenches` | 我方工作台、可用状态、生产单的 `billId`、索引、配方、重复模式与剩余次数。 | 移除前重新查询，避免其他玩家或 AI 调整顺序 |
| `craftable_weapons` | 已解锁武器配方、产物、可用工作台种类和是否建有该类工作台。按配方定义名或产品标签筛选 | 有工作台仍可能缺电、缺料或缺技能 |
| `blueprints` | 施工框架和蓝图，含 ID、位置与仍需送达的材料。可按 `phase=frame` 或 `phase=blueprint` 筛选。 | 未送达数量与仓库短缺数量不同 |
| `zones` | 区域 ID、类型、标签、格数、作物和外接矩形，`includeCells` 返回实际覆盖格。 | 外接矩形内可能有空洞 |
| `items` | 可搬物品 ID、堆数、武器及禁用标志和位置。`includeHeld` 可包括持有物。 | 小人背包另查详细角色资料 |
| `research` | 当前项目和可开始项目的费用与进度。可用 `includeLocked,includeFinished` 包括锁定或已完成项目。 | 解锁、选中、完成分三个阶段 |

## 54 个动作的参数和验收

### 日常操作 · `rimagent_pawn`

[PawnActions.cs](../../RimAgent/Source/Actions/PawnActions.cs) 与 [InteractionActions.cs](../../RimAgent/Source/Actions/InteractionActions.cs) 提供 14 个动作。绝大多数由游戏任务系统排队，`thingId` 与 `keyword` 同时提供时须同时匹配。物品解禁需 `unforbid=true`。派工支持 `queue`，预检可按 `maxDanger` 指定路径危险容忍度。

| 动作 | 所需参数及行为 | 验收 |
|---|---|---|
| `move_to` | 精确前往 `x,z`。传 `preview=true,radius` 可查询附近候选落点。 | 脚本，含双角色并发 |
| `haul_to` | 指定 `thingId` 或唯一 `keyword` 和目的地 `x,z`。数量默认 1，整堆传 `wholeStack=true`。 | 拒绝，目标格越界。实际搬运至目的地待测 |
| `wear_apparel` | 用 `thingId` 或唯一 `keyword` 选服装，`strategy=nearest` 可显式就近选择。 | 拒绝，不存在的服装。换装效果待测 |
| `drop_apparel` | 用 `thingId` 或唯一 `keyword` 选已穿服装。 | 拒绝，指定服装未穿戴。实际脱下待测 |
| `take_inventory` | `thingId` 或 `keyword`，可传 `count`，默认 1。检查可搬运、可达和预留 | 条件，地图有样本物资 |
| `drop_inventory` | 指定 `thingId` 或唯一 `keyword`，默认 1 件，可传 `count` 或 `wholeStack`。批量用 `stacks[]` 逐堆指定 ID、数量。可指定脚下或相邻可达的 `x,z`。 | 拒绝，背包没有指定物品。实际丢弃待测 |
| `eat_food` | 指定 `thingId` 或唯一关键字，也可传 `strategy=vanilla` 让游戏选餐。可指定 `count,desperate,canRefillDispenser`。 | 拒绝，未绑定角色。实际进食与饮食限制待测 |
| `sleep_in_bed` | 指定 `bedId`、`thingId`、地面休息坐标 `x,z` 或 `strategy=vanilla`。支持 `checkSocialProperness`。 | 拒绝，未绑定角色。实际占床和休息待测 |
| `rescue_colonist` | 用 `targetId` 选倒地且未上床的伤员，再给 `bedId` 或 `strategy=vanilla`。可预览伤员和床位。 | 拒绝，没有符合条件的倒地目标。送医待测 |
| `tend_colonist` | 用 `targetId` 指定伤员，`medicineId` 可填药品 ID、`none` 或 `vanilla`，并遵守病患医疗设置。 | 拒绝，没有符合条件的待治疗目标。用药和治疗质量待测 |
| `inspect_menu` | `thingId` 或 `x,z`，读取右键列表、索引和禁用状态。通讯台额外返回势力定义、名称、关系值 | 实机，识别粗野的猪猡联盟 |
| `exec_menu` | 同一目标可用唯一 `labelKeyword`，指定 `index` 须同时给完整标签。呼叫势力需索引和完整标签，同名联系人用 `commTargetId`。支持 `keepMenuOpen`。 | 实机，启动通讯台工作 |
| `inspect_dialog` | 查询本代理在当前地图触发的子菜单或对话。呼叫途中返回 `pending`，接通后返回 `open`、文本、`dialogId`、`interactive` 和选项 | 实机，读到原版外交回复 |
| `exec_dialog` | 可交互后传最新 `dialogId,index,labelKeyword`，完整标签须一致。只问候时选标有 `disconnect=true` 的选项。可用 `dialogId,closeMenu=true` 关闭自己的浮动菜单。 | 实机，断开并拒绝过期和重复选择 |

### 工作 · `rimagent_work` 和 `rimagent_prioritize`

[WorkActions.cs](../../RimAgent/Source/Actions/WorkActions.cs) 提供 3 个动作。

| 动作 | 所需参数及行为 | 验收 |
|---|---|---|
| `set_work` | `priorities` 按工种定义名给整数，原版 0 关闭，1 最高，4 最低。`initialize=true` 才允许初始化，回执区分前后值、实际生效值和禁用原因。 | 脚本，回读工作设置 |
| `reset_work` | 显式传 `priority` 进行批量设置，默认保留关闭工种，`includeOff=true` 包含关闭项。或传 `restorePrevious=true` 恢复本局该角色上一次改动的工种。 | 脚本，要求更新至少一项，回读建造优先级为 3 |
| `prioritize` | 选择 `thingId` 或 `x,z`，按需给 `workKind,workGiver,targetKind`。`preview` 分页列候选，实际下单再核对是否有工作。`autoSelect=true` 可从当前页自动选择。能否征召时执行由工作提供者决定。 | 脚本只验证施工派单及防止误派拆除，其他工种待测 |

### 建造与区域 · `rimagent_build`

[BuildActions.cs](../../RimAgent/Source/Actions/BuildActions.cs) 提供 10 个动作。`stuffPolicy` 默认使用游戏默认材料，`mostStock` 显式选择统计库存最多的允许材料。房间和矩形区域以 `x,z` 为最小坐标，沿正方向延伸。方向用 `South,North,East,West`。

| 动作 | 所需参数及行为 | 验收 |
|---|---|---|
| `place_blueprint` | `def,x,z`，可传材料 `stuff` 和朝向 `rot`，默认向南。检查定义、研究、材料和位置。零材料零工时的制作点等使用原版建造菜单逻辑，需要打开当前地图 | 脚本，木凳蓝图、非法目标拒绝和制作点落地。朝向待目视 |
| `build_room` | 矩形模板默认 6×5，须有内部空间。省略坐标可预览候选，自动提交需 `autoSite=true`。支持 `searchRadius,wallStuff,doorStuff,doorSide,doorOffset,floorDef`，无门用 `None`。`parts[]` 给 `def,dx,dz,rot,stuff` 指定室内布局，`furniture[]` 为自动排布。仅 `roof=true` 且房型完整时标屋顶。 | 脚本，5×5 自动选址与门墙 |
| `connect_hidden_power` | 用 `x1,z1,x2,z2` 铺暗线，可传 `zFirst=true` 先沿 z 轴。也可用含端点的 `path[]` 指定正交折线，逐格检查已有线路和断点。 | 脚本检查存在蓝图，未验证电网连通 |
| `connect_power` | 同上，铺明线蓝图 | 拒绝，线段端点越界。真实通电待测 |
| `create_growing_zone` | `x,z` 起始，`width,height` 默认 1×1，可指定 `plant` 或 `zoneId` 扩区。按原生指示器和作物最低肥力逐格判断。 | 脚本，稻田创建和回读。实际播种待测 |
| `create_stockpile_zone` | `x,z` 起始，宽高默认各 1。可传 `zoneId` 扩区，支持下方储存设置。 | 脚本，单格创建、查询范围核验 |
| `stockpile_settings` | `zoneId` 读取设置，`storagePriority` 指定优先级，`allowedDefs[]` 整体替换允许物品，空数组清空 | 拒绝，未知区域 |
| `cancel_blueprint` | 传 `thingId`、`thingIds[]` 或 `x,z,radius`。半径默认 0，只有 `includeFrames=true` 才包含框架，建议先预览。 | 脚本，半径 0 重复取消。材料返还待测 |
| `designate` | 省略 `kind` 查看支持的原生指示器。按 `thingId`、`thingIds[]` 或 `x,z,width,height` 标记，默认 1×1，`excludeIds[]` 排除目标。 | 拒绝，越界拆除。合法标记范围和数量待测 |
| `flick` | `thingId` 查询当前、期望状态与待办。`enabled` 指定状态，`cancelPending=true` 取消待办。 | 拒绝，指定建筑不存在。开关、执行和通电状态待测 |

### 生产 · `rimagent_craft`

[CraftActions.cs](../../RimAgent/Source/Actions/CraftActions.cs) 提供 3 个动作。用 `recipe` 选唯一配方，工作台不唯一时传 `workbenchId`。`repeatMode` 可为 `RepeatCount`、`TargetCount` 或 `Forever`，前两者用正整数 `count`，默认 1。`storeMode` 可为 `BestStockpile`、`DropOnFloor` 或带 `zoneId` 的 `SpecificStockpile`。可用 `stuff` 限定单种材料，或用 `ingredients` 按从 0 起的原料组指定允许列表，重叠组须能用原生共享筛选器表达。

| 动作 | 行为 | 验收 |
|---|---|---|
| `craft_personal` | 默认只限绑定小人，成品放最佳储存区，默认仅排单。`restrictToSelf,startNow` 分别控制制作者限制和立即派工。 | 脚本 `-TestBills`，实机校验委派人、落地方式和工作台配方次数。完工及存放待测 |
| `craft_colony` | 默认不限定制作者。支持与个人单相同的制作者、开工、重复和储存选项。 | 脚本 `-TestBills`，实机校验储存模式和同台两张各做三次的生产单。实际入库待测 |
| `remove_bill` | 传 `workbenchId,billId`。仅用索引时须同时给 `recipe`，优先用稳定 ID 区分同配方生产单。 | 脚本 `-TestBills`，缺标识、配方不符均拒绝，删除后回读剩一张。相同配方的并发重排待测 |

### 战斗与武器 · `rimagent_combat`

[CombatActions.cs](../../RimAgent/Source/Actions/CombatActions.cs) 提供 9 个动作。攻击与战术移动不自动改变征召状态。近战和远程攻击的预览与执行共用保护判断。指定 `targetId` 并设置 `allowNeutral=true` 可选择中立目标，自身、我方、盟友及我方羁押的小人仍受保护。无派系野生动物仍可被明确选为目标。直接攻击护栏无法消除弹道误伤、爆炸波及、Mod 自定义攻击或玩家后续操作造成的伤害。

| 动作 | 所需参数及行为 | 验收 |
|---|---|---|
| `draft` | 无参数，征召 | 脚本 |
| `undraft` | 无参数，解除征召 | 脚本 |
| `attack_ranged` | 指定 `targetId` 或 `strategy=nearest`。可传 `maxAttacks,expiryTicks,allowManualCastWeapons,endIfCantShootTargetFromCurPos`。 | 拒绝，验证对友方的远程攻击被拦截，且不会征召。实弹命中待测 |
| `attack_melee` | 指定 `targetId` 或 `strategy=nearest`，可给 `maxAttacks,expiryTicks`。 | 拒绝，验证对友方的近战攻击被拦截，且不会征召。命中敌方待测 |
| `take_cover` | 指定 `x,z`，或用 `strategy=bestCover` 在 `radius` 内选择。可用 `targetId` 指明参照。 | 脚本，回执不保证抵达 |
| `retreat` | 指定 `x,z`，或用 `strategy=away` 和 `targetId,distance` 远离目标，`strategy=base` 从估计的基地中心向外选最近可达格，遵守 `maxDanger`。搜索半径取 `distance`，默认和上限均为 12。找不到可达格时拒绝下单。 | 脚本比对预览和下单坐标，路径和火线待观察 |
| `hunt` | `targetId` 指定无派系野生动物。默认下标记，`huntMode=job` 为绑定小人派发已有标记的狩猎任务。 | 拒绝，狩猎我方人类。商队动物和野生目标待测 |
| `equip_weapon` | 用 `thingId` 或唯一 `keyword` 选武器，也可显式 `strategy=nearest`。 | 拒绝，目标武器不存在。换装待测 |
| `drop_weapon` | 放下武器，多件时指定 `thingId` 或唯一 `keyword`。可指定相邻 `x,z` 和 `forbid`。 | 拒绝，未绑定角色。实际放下武器待测 |

### 殖民地管理 · `rimagent_colony`

[ColonyActions.cs](../../RimAgent/Source/Actions/ColonyActions.cs) 提供 10 个动作。

| 动作 | 所需参数及行为 | 验收 |
|---|---|---|
| `inspect_gizmos` | 可传 `thingId`，默认所绑小人。列出指令栏按钮、禁用原因、开关，以及标准能力的射程、影响范围、充能、冷却和施法状态 | 实机，区分两个同名鸣霄按钮 |
| `invoke_gizmo` | 明确宿主 `thingId`，用 `index` 和完整 `labelKeyword` 或唯一关键词。目标用 `x,z` 或 `targetId`，本地二次选点用 `destX,destZ` 或 `destId`。回查 `ability.lastOrder`、充能和施法时刻。普通按钮与开关统一检查玩家窗口和外部操作。 | 实机，鸣霄选点施放、误选和友伤拦截。世界地图与自定义选点器尚未接入 |
| `set_research` | `project` 优先精确匹配定义名，多个匹配项返回候选。 | 条件，存在可开始项目时 |
| `unforbid_area` | 按 `thingId`、`thingIds[]` 或成对的 `x,z` 与可选 `radius` 解除物品禁用，半径默认 0。 | 脚本，只检查回执 |
| `forbid_area` | 同上，将范围内物品设为禁用 | 拒绝，中心越界。目标范围和实际禁用待测 |
| `claim_building` | `thingId`，认领允许玩家认领的建筑 | 拒绝，建筑不存在。合法认领待测 |
| `uninstall_building` | `thingId`，为可打包的我方建筑下卸载标记 | 拒绝，建筑不存在。实际拆包搬运待测 |
| `tame_animal` | `targetId`，为无派系野生动物下驯服标记 | 拒绝，驯服我方人类。野生目标待测 |
| `slaughter_animal` | `targetId`，为我方已驯养动物下屠宰标记 | 拒绝，屠宰我方人类。有效标记仅在隔离测试档验收 |
| `set_schedule` | 必须给 `startHour,assignment`，`endHour` 默认同一小时。0–23 时，含首尾并可跨夜，逐小时回报。 | 脚本，22 时至次日 5 时共 8 小时 |

### 调试工具 · `rimagent_debug`

Agent 结合玩家意图和上下文决定是否调试。可直接调用，不需要先查询状态、引用聊天消息、提交会话凭证或进入设置授权。预览、重试、切换模式和建造均不限次数。普通施工仍使用蓝图和小人工作流程。

| 动作 | 参数与结果 |
|---|---|
| `debug_status` | 返回开发者模式、永久禁用、上帝模式、调试面板状态及所选地图的玩家通讯台列表。可用 `thingId` 回查。 |
| `debug_set_mode` | 布尔 `enabled` 控制全局开发者模式。执行成功后按 `debug_status` 的规则返回所选地图的我方通讯台，不带入其他地图的上次选择。保护玩家已打开的调试工具，离开存档恢复原偏好，尊重玩家后续手动修改。 |
| `debug_build_comms` | `x,z` 直接建通讯台，可给 `rot`。预览报告交互格、可共存物件、候选电网、`hasPowerConnection` 和 `blocksWindTurbine`。 |
| `debug_build` | `def,x,z` 指定玩家可建造建筑，支持 `stuff,stuffPolicy,rot`。建造可临时切换开发者模式，结束后恢复。预览不切换模式 |

离网地点能先建台再接电。若希望立刻呼叫，优先选有电网且不遮挡风机的位置，建成后核对 `powered` 和 `usable`。可用 `mapId` 选择已加载地图。占地须可见且不会覆盖已有物体，原生规则允许共存的线缆可以保留。游戏永久禁用开发者模式时仍能预览，不能切换模式或实际调试建造。

**注意**　[调试接口](../../RimAgent/Source/Actions/DebugActions.cs) 对已接入的客户端直接开放，已建成的建筑会留在存档中。只连接受信任的应用。见[双客户端无消息实机测试](../../tests/fixtures/ChatDebug/README.md)。

详见[鼠托邦两条实机用例及复测入口](interactions.md)。

## 后续复查

1. **误操作边界。** 使用临时档，先让未征召角色对自己、队友、商队动物发出攻击或狩猎请求。检查返回拒绝、征召状态不变、没有新增标记。再查野生食人动物是否出现在威胁和事件中。右键菜单按游戏元数据和实际任务目标检查，仍须核对第三方菜单。
2. **食物与材料。** 在已解锁的精炼厂分别用模糊的化合燃料名、明确的木材配方、错误材料和错误工作台测试。核对生产单、工人、次数及实际消耗。移除前重新读取工作台并传 `billId`，防止同配方订单因并发调整交换位置。
3. **真实工序。** 看一间屋从下蓝图、送料、施工到完工，随后开关、断电再复电。验证无效坐标不会创建区域或拆除地图角落的建筑。工作完成还取决于寻路、预留、技能、材料和其他玩家指令。
4. **存档和地图切换。** 在地图 A 绑定小人，查看地图 B 时试读菜单，确认提示切回。换档后验证角色、聊天、排队事件和工作台 ID 没有沿用旧局。持久化历史仍归同一殖民地，实时事件按本次载入隔离。
