# RimAgent 2.5.0 决策逻辑审计

> 本文记录改造前的行为。当前版本见 [221 项处置对照表](resolution.md) 和 [本轮实机结果](../release/agent-control.md)。

2026-12-20　｜　[交互检索](index.html)　·　[CSV 清单](findings.csv)　·　[审计时的核心包](../../dist/RimAgent-Core-2.5.0-open-debug/Mods/RimAgent/)

**77 项**由接口强制决定或附带执行。其中 **54 项**直接影响游戏操作，另 **23 项**涉及事件、聊天、角色与桌面联动。还有 **44 项**是参数缺省、自动代选或玩家可改的默认行为。这里统计的是独立行为，不能把全部记录都当作缺陷。

**建议优先处理**　写入范围扩大、隐式解禁或征召、失败后遗留状态、明确目标被替换。快捷建房、自动选床等便利功能仍可作为可选方式，另给 Agent 精确查询、选择和执行的入口。游戏原生规则、防友伤、归属与本机权限由底层继续负责。

## 先看这七组

### 1　先控制写入范围

仅给一个目标，就只操作那个目标。批量操作显式给范围，出错不猜坐标。 [066](#r066) · [061](#r061) · [075](#r075) · [076](#r076) · [104](#r104) · [078](#r078)

验收建议　先测相邻两张蓝图，再测同格框架。错误坐标、半径 0 和未提供宽高时核对实际影响清单。

### 2　把附带改动拆开

解禁、征召、重置分工、插队和成品去向分别由调用方决定。换绑对伤势的影响提前披露。 [003](#r003) · [010](#r010) · [018](#r018) · [087](#r087) · [088](#r088) · [079](#r079) · [080](#r080) · [170](#r170)

验收建议　用禁用物、不可达目标、已有工单和手动关闭的工种验证，失败后核对所有原状态。

### 3　精确目标不能悄悄换人或换格

给了 ID、坐标或地图就严格核对。想让 Agent 自选时先返回候选、代价和可达性。 [001](#r001) · [023](#r023) · [007](#r007) · [064](#r064) · [074](#r074) · [084](#r084) · [113](#r113) · [159](#r159)

验收建议　目标过期、同名、同类两台工作台、切换地图分别测试。

### 4　把局部最优解改成可选快捷动作

提供具体食物、床、路径、战斗参数和工作提供者接口，旧策略作为有名字的快捷方式保留。 [011](#r011) · [012](#r012) · [014](#r014) · [015](#r015) · [020](#r020) · [024](#r024) · [025](#r025) · [054](#r054) · [055](#r055) · [056](#r056) · [059](#r059) · [060](#r060) · [094](#r094)

验收建议　同一目标比较精确调用与快捷调用，核对实际手段、订单及路径缺口。

### 5　取消多余的入口限制

把可操作对象、游戏本身的拒绝原因和额外过滤理由分开返回。保留防误伤和不覆盖已有物体。 [070](#r070) · [038](#r038) · [100](#r100) · [101](#r101) · [102](#r102) · [105](#r105) · [106](#r106) · [034](#r034) · [083](#r083)

验收建议　用有电线的格子、无电网空地、非当前地图及含特殊文字的正常按钮做对照。

### 6　让结果可核实

区别零变更、部分成功、已排队、完成和未知。感知结果标明分页、遗漏和过滤规则。 [057](#r057) · [060](#r060) · [112](#r112) · [035](#r035) · [042](#r042) · [134](#r134) · [123](#r123) · [130](#r130) · [198](#r198) · [199](#r199)

验收建议　让一段路径中间有障碍，核对未放置的格子和回执。暂停工单不应报告为产品入库。

### 7　把跨群广播和桌面唤醒交给明确设置

显式接收者优先。玩家能单独决定何时启动桌面应用、何时调用 RimTalk 以及是否更新本地路径。 [144](#r144) · [146](#r146) · [147](#r147) · [149](#r149) · [175](#r175) · [177](#r177) · [181](#r181) · [109](#r109) · [110](#r110)

验收建议　关闭读档自启后发言，测试无效点名和两个群交错发言，检查接收者、进程与配置差异。

## 分布与口径

| 范围 | A 强制 | B 默认 | C 信息与能力 | D 保护 | E 提示 | 小计 |
|---|---:|---:|---:|---:|---:|---:|
| 小人与交互 | 23 | 7 | 11 | 5 | 0 | 46 |
| 殖民地操作 | 26 | 15 | 13 | 3 | 0 | 57 |
| 跨模块检查 | 6 | 1 | 1 | 1 | 0 | 9 |
| 查询与地图 | 1 | 1 | 17 | 0 | 0 | 19 |
| 事件与记忆 | 1 | 1 | 9 | 0 | 0 | 11 |
| 聊天与界面 | 7 | 4 | 4 | 0 | 0 | 15 |
| 角色与绑定 | 3 | 10 | 1 | 2 | 0 | 16 |
| 桌面与协议 | 10 | 5 | 15 | 7 | 0 | 37 |
| 提示词与技能 | 0 | 0 | 0 | 0 | 11 | 11 |
| 合计 | 77 | 44 | 71 | 18 | 11 | 221 |

每项按主要效果归一个类别。同一行为横跨 C#、Node 和桌面端时合并，相关源码位置全部保留。一个动作若既改物品禁用状态又决定数量，分两项列出。建议在交互版中选择“游戏操作”查看 54 条子集。

- **A**　调用当前入口时无法单独关闭的决策、拦截、替换、回执判断或副作用。其他入口可能允许绕开。条件只在某种玩法、特定角色包或桌面端生效时，按触发条件理解。
- **B**　可被参数、调用方式或玩家配置改变的默认策略。
- **C**　查询裁剪、固定适配范围和协议差异。很多是功能缺口，未必需要删除。
- **D**　项目已约定的角色规则、数据保护、防误伤、窗口归属和客户端边界。保留保护目的，单独审核是否误拦。
- **E**　提示词给出的工作流，模型可偏离。
- **L**　仅源码树保留的旧脚本，另列 5 项，不计入现行 221 项。构建清单见 [build.ps1](../../build.ps1#L126)。

**范围**　以当前工作区的 [RimAgent 源码](../../RimAgent/Source/)、核心 Def、原生桥、[桌面脚本](../../RimAgentMCP/) 和[随包技能](../../.agents/skills/rimworld-play/SKILL.md) 为准。检查 45 个核心 C# 文件、52 个动作、10 类查询、18 个 MCP 工具和三端接入。角色扩展仅核对它们会触发的核心逻辑。排除角色包自身玩法、测试夹具、纯显示尺寸、普通网络常量和编译副本。相关代码索引覆盖 50 个文件。

**证据边界**　这是静态源码检查。没有重新启动游戏、调用玩家客户端或更改 Mod。代码中的前置判断可以直接核对，实际遇到哪些 Mod 组合和原生行为仍需实机复现。例如 ClaimableBy、CanPlaceBlueprintAt、ValidateTarget 的原生否决没有算成自设策略。只读核对了游戏程序集的部分参数名与默认值。

**已移除的规则**　专用 Debug 工具不再要求玩家聊天凭证、配额或预先开模式。无附近电网可以建台。仍存在的占地、当前地图、建筑类型与其他菜单的过滤规则分别列出。项目根目录 [AGENTS.md](../../AGENTS.md#L5) 的陪玩边界仍写有禁止瞬时建造等旧说明，与当前开放的专用调试接口存在文档差异。该文件不随核心发布。

## 52 个动作索引

以下编号用于快速定位动作专属规则。跨动作的地图、参数、同步和返回值规则另见 047、104、113 和传输部分。

- `say`　[143](#r143) [144](#r144) [145](#r145) [146](#r146) [147](#r147) [148](#r148) [149](#r149) [150](#r150)
- `set_research`　[074](#r074)
- `set_schedule`　[078](#r078)
- `debug_status`　[097](#r097)
- `debug_set_mode`　[098](#r098) [099](#r099) [108](#r108)
- `move_to`　[001](#r001)
- `haul_to`　[002](#r002) [003](#r003) [004](#r004) [006](#r006)
- `wear_apparel`　[003](#r003) [004](#r004) [005](#r005)
- `drop_apparel`　[007](#r007)
- `take_inventory`　[003](#r003) [004](#r004) [005](#r005) [006](#r006)
- `drop_inventory`　[006](#r006) [008](#r008) [009](#r009)
- `eat_food`　[002](#r002) [011](#r011)
- `sleep_in_bed`　[002](#r002) [012](#r012)
- `rescue_colonist`　[002](#r002) [013](#r013) [014](#r014) [015](#r015)
- `tend_colonist`　[013](#r013) [014](#r014) [016](#r016)
- `inspect_menu`　[029](#r029) [036](#r036) [037](#r037) [038](#r038) [039](#r039) [041](#r041) [042](#r042) [043](#r043) [044](#r044) [045](#r045) [107](#r107)
- `exec_menu`　[029](#r029) [036](#r036) [037](#r037) [038](#r038) [039](#r039) [041](#r041) [042](#r042) [043](#r043) [044](#r044) [045](#r045) [107](#r107)
- `inspect_dialog`　[029](#r029) [038](#r038) [039](#r039) [040](#r040) [041](#r041) [042](#r042) [043](#r043) [044](#r044) [045](#r045) [046](#r046) [107](#r107)
- `exec_dialog`　[029](#r029) [038](#r038) [039](#r039) [040](#r040) [041](#r041) [042](#r042) [043](#r043) [044](#r044) [045](#r045) [046](#r046) [107](#r107)
- `set_work`　[087](#r087) [089](#r089) [112](#r112)
- `reset_work`　[087](#r087) [088](#r088)
- `prioritize`　[090](#r090) [091](#r091) [092](#r092) [093](#r093) [094](#r094) [095](#r095) [096](#r096) [104](#r104)
- `place_blueprint`　[048](#r048) [049](#r049) [050](#r050) [051](#r051) [052](#r052)
- `build_room`　[048](#r048) [049](#r049) [050](#r050) [051](#r051) [053](#r053) [054](#r054) [055](#r055) [056](#r056) [057](#r057) [058](#r058) [104](#r104)
- `connect_hidden_power`　[059](#r059) [060](#r060)
- `connect_power`　[059](#r059) [060](#r060)
- `create_growing_zone`　[061](#r061) [062](#r062) [063](#r063) [064](#r064)
- `create_stockpile_zone`　[061](#r061) [062](#r062) [065](#r065)
- `cancel_blueprint`　[066](#r066)
- `designate`　[061](#r061) [067](#r067) [068](#r068)
- `flick`　[069](#r069)
- `debug_build_comms`　[099](#r099) [100](#r100) [101](#r101) [102](#r102) [103](#r103) [108](#r108)
- `craft_personal`　[050](#r050) [079](#r079) [080](#r080) [082](#r082) [083](#r083) [084](#r084) [085](#r085) [086](#r086) [090](#r090)
- `craft_colony`　[050](#r050) [080](#r080) [082](#r082) [083](#r083) [084](#r084) [085](#r085) [086](#r086)
- `remove_bill`　[081](#r081)
- `draft`　[018](#r018)
- `undraft`　[018](#r018)
- `attack_ranged`　[018](#r018) [019](#r019) [021](#r021) [027](#r027) [028](#r028)
- `attack_melee`　[018](#r018) [020](#r020) [021](#r021) [027](#r027) [028](#r028)
- `take_cover`　[004](#r004) [018](#r018) [022](#r022) [023](#r023) [024](#r024)
- `retreat`　[018](#r018) [022](#r022) [023](#r023) [025](#r025)
- `hunt`　[026](#r026)
- `equip_weapon`　[003](#r003) [004](#r004) [005](#r005)
- `drop_weapon`　[009](#r009) [010](#r010)
- `inspect_gizmos`　[070](#r070) [071](#r071) [072](#r072) [073](#r073) [106](#r106)
- `invoke_gizmo`　[027](#r027) [028](#r028) [030](#r030) [031](#r031) [032](#r032) [033](#r033) [034](#r034) [035](#r035) [070](#r070) [071](#r071) [072](#r072) [073](#r073) [105](#r105) [106](#r106)
- `unforbid_area`　[075](#r075) [076](#r076) [104](#r104)
- `forbid_area`　[075](#r075) [076](#r076) [104](#r104)
- `claim_building`　按指定建筑 ID 查找，调用游戏 ClaimableBy 校验，未见额外选楼策略。 [源码](../../RimAgent/Source/Actions/ColonyActions.cs#L202)
- `uninstall_building`　[077](#r077)
- `tame_animal`　[077](#r077)
- `slaughter_animal`　[077](#r077)

## 小人与交互（46）

<a id="r001"></a>

### 001 · A　移动目标不可站立时自动改点

`move_to`

move_to 遇到不可站立的目标，会在半径 3 内另找格子并直接下达移动指令。回执才给实际坐标，无法指定必须原位。

建议　可选精确移动或返回附近可站格，让 Agent 决定落点。

[Actions/PawnActions.cs#L23–37](../../RimAgent/Source/Actions/PawnActions.cs#L23)

<a id="r002"></a>

### 002 · A　四类日常动作在征召时直接拒绝

`haul_to` `eat_food` `sleep_in_bed` `rescue_colonist`

搬运、进食、睡眠、救援先检查 Drafted，征召中均不尝试下单。这是接口前置条件，未证明原版在所有场景都拒绝。

建议　让原版可用性检查返回具体原因，保留显式解除征召动作。

[Actions/PawnActions.cs#L46](../../RimAgent/Source/Actions/PawnActions.cs#L46) · [Actions/PawnActions.cs#L218](../../RimAgent/Source/Actions/PawnActions.cs#L218) · [Actions/PawnActions.cs#L235](../../RimAgent/Source/Actions/PawnActions.cs#L235) · [Actions/PawnActions.cs#L252](../../RimAgent/Source/Actions/PawnActions.cs#L252)

<a id="r003"></a>

### 003 · A　搬运穿戴拿取和装备会自动解禁

`haul_to` `wear_apparel` `take_inventory` `equip_weapon`

发现物品被禁用就执行 SetForbidden(false,false)。搬运甚至先解禁再检查能否到达。任务失败也没有恢复禁用标记。

建议　先返回禁用状态，由 Agent 显式选择解禁，执行失败应恢复由本次更改的标记。

[Actions/PawnActions.cs#L59–66](../../RimAgent/Source/Actions/PawnActions.cs#L59) · [Actions/PawnActions.cs#L101–104](../../RimAgent/Source/Actions/PawnActions.cs#L101) · [Actions/PawnActions.cs#L172–176](../../RimAgent/Source/Actions/PawnActions.cs#L172) · [Actions/CombatActions.cs#L112–115](../../RimAgent/Source/Actions/CombatActions.cs#L112)

<a id="r004"></a>

### 004 · A　取物与掩体筛选固定最高危险容忍度

`haul_to` `wear_apparel` `take_inventory` `equip_weapon` `take_cover`

搬运、穿衣、拿取、装备和寻找掩体用 Danger.Deadly 做可达性检查，无法仅筛选低风险路线。这不等于小人一定会走危险路线。

建议　按操作开放最大危险等级，返回可达性与路径风险。

[Actions/PawnActions.cs#L61](../../RimAgent/Source/Actions/PawnActions.cs#L61) · [Actions/PawnActions.cs#L95](../../RimAgent/Source/Actions/PawnActions.cs#L95) · [Actions/PawnActions.cs#L164–170](../../RimAgent/Source/Actions/PawnActions.cs#L164) · [Actions/CombatActions.cs#L106](../../RimAgent/Source/Actions/CombatActions.cs#L106) · [Actions/CombatActions.cs#L147](../../RimAgent/Source/Actions/CombatActions.cs#L147)

<a id="r005"></a>

### 005 · B　关键词匹配多件物品时直接选最近件

`wear_apparel` `take_inventory` `equip_weapon`

穿衣、放入背包、装备武器按标签或定义名模糊匹配，取直线距离最近的可达物，不比较品质、耐久或路径长度。传 thingId 可精确选择。

建议　保留便捷模式，提供候选及属性供 Agent 选择。

[Actions/PawnActions.cs#L83–98](../../RimAgent/Source/Actions/PawnActions.cs#L83) · [Actions/PawnActions.cs#L150–170](../../RimAgent/Source/Actions/PawnActions.cs#L150) · [Actions/CombatActions.cs#L92–109](../../RimAgent/Source/Actions/CombatActions.cs#L92)

<a id="r006"></a>

### 006 · B　相同数量参数在不同动作含义不同

`haul_to` `take_inventory` `drop_inventory`

搬运和丢背包物品时 count 缺省或非正即整堆。拿入背包时缺省或非正变为 1。超出堆叠一律截到现有数量。

建议　用明确的整堆选项，数量非法时报错，返回请求量和实际量。

[Actions/PawnActions.cs#L51–65](../../RimAgent/Source/Actions/PawnActions.cs#L51) · [Actions/PawnActions.cs#L148–175](../../RimAgent/Source/Actions/PawnActions.cs#L148) · [Actions/PawnActions.cs#L192–208](../../RimAgent/Source/Actions/PawnActions.cs#L192)

<a id="r007"></a>

### 007 · A　脱衣只用关键词取首件

`drop_apparel`

即使工具参数里提供 thingId，drop_apparel 仍只看 keyword，遇到多件匹配便卸下穿戴列表第一件，回执只有名称。

建议　支持按穿戴物 ID 卸下，模糊重名时返回候选。

[Actions/PawnActions.cs#L116–135](../../RimAgent/Source/Actions/PawnActions.cs#L116)

<a id="r008"></a>

### 008 · B　背包丢弃按关键词命中第一堆

`drop_inventory`

未传 thingId 时，drop_inventory 选容器中第一堆匹配物，数量超过该堆也不继续找其他堆。

建议　允许按 ID 明确指定多堆，返回各堆实际变化。

[Actions/PawnActions.cs#L190–207](../../RimAgent/Source/Actions/PawnActions.cs#L190)

<a id="r009"></a>

### 009 · C　丢物位置和武器槽位固定

`drop_inventory` `drop_weapon`

drop_inventory 固定在脚边以 Near 放下。drop_weapon 只操作主武器并以当前位置为落点。没有目标格、槽位选择。

建议　暴露可卸装备及实际掉落位置，按游戏允许范围支持目标格选择。

[Actions/PawnActions.cs#L207–210](../../RimAgent/Source/Actions/PawnActions.cs#L207) · [Actions/CombatActions.cs#L121–129](../../RimAgent/Source/Actions/CombatActions.cs#L121)

<a id="r010"></a>

### 010 · A　丢下主武器时强制设置禁止拾取

`drop_weapon`

drop_weapon 固定调用 TryDropEquipment(held,out _,p.Position,true)。本机游戏程序集确认第 4 个参数名为 forbid。调用方无法让掉落武器立即可取。

建议　开放 forbid 参数，返回掉落实体 ID 和最终禁用状态。

[Actions/CombatActions.cs#L126–129](../../RimAgent/Source/Actions/CombatActions.cs#L126)

<a id="r011"></a>

### 011 · A　进食始终用紧急策略自动找食物

`eat_food`

eat_food 不接收任何目标参数，固定 desperate=true、canRefillDispenser=false，再由游戏计算摄入量。即使同一工具里传了物品 ID 和数量也不会使用。

建议　提供具体食物、份量和可接受的选食条件，自动寻食作为可选项。

[Actions/PawnActions.cs#L214–228](../../RimAgent/Source/Actions/PawnActions.cs#L214) · [Actions/ActionRouter.cs#L52](../../RimAgent/Source/Actions/ActionRouter.cs#L52)

<a id="r012"></a>

### 012 · A　睡眠固定自动选床且无床即失败

`sleep_in_bed`

sleep_in_bed 始终调用 RestUtility.FindBedFor(p)，不接收床 ID 或地点，找不到床就返回失败。

建议　开放床位枚举、指定床和原版支持的休息动作。

[Actions/PawnActions.cs#L231–244](../../RimAgent/Source/Actions/PawnActions.cs#L231) · [Actions/ActionRouter.cs#L53](../../RimAgent/Source/Actions/ActionRouter.cs#L53)

<a id="r013"></a>

### 013 · C　救援和治疗只枚举自由殖民者

`rescue_colonist` `tend_colonist`

这两个专用动作只在 FreeColonistsSpawned 中筛人。救援额外要求其他人、倒地且不在床，显式 ID 也不能越过此筛选。

建议　按动作返回可救治对象及原因，补通用目标接口，不把专用动作范围误认为全游戏限制。

[Actions/PawnActions.cs#L254–265](../../RimAgent/Source/Actions/PawnActions.cs#L254) · [Actions/PawnActions.cs#L284–296](../../RimAgent/Source/Actions/PawnActions.cs#L284)

<a id="r014"></a>

### 014 · B　救援治疗未指定对象就取首人

`rescue_colonist` `tend_colonist`

省略 targetId 时取枚举中第一个符合条件者，不比较伤情、距离。此人没床或治疗任务不可用时直接失败，不再尝试其他人。

建议　返回伤情、可用床位和可达性，支持显式 targetId。

[Actions/PawnActions.cs#L254–269](../../RimAgent/Source/Actions/PawnActions.cs#L254) · [Actions/PawnActions.cs#L284–300](../../RimAgent/Source/Actions/PawnActions.cs#L284)

<a id="r015"></a>

### 015 · A　救援固定自动选床并跳过社交适宜性

`rescue_colonist`

FindBedFor(victim,p,checkSocialProperness:false) 自动选床，找不到就拒单。不能指定救援床或要求考虑社交适宜性。

建议　暴露床位选项和检查条件，让 Agent 选择目标床。

[Actions/PawnActions.cs#L267–275](../../RimAgent/Source/Actions/PawnActions.cs#L267)

<a id="r016"></a>

### 016 · C　治疗动作仅走固定工作提供器

`tend_colonist`

tend_colonist 对选中患者固定调用优先工作 tend，匹配 WorkGiver_Tend，不传药物选择和治疗地点。该路径也会拒绝征召中的施救者。

建议　枚举可用治疗选项和用药信息，允许指定游戏支持的治疗方式。

[Actions/PawnActions.cs#L298–300](../../RimAgent/Source/Actions/PawnActions.cs#L298) · [Actions/WorkActions.cs#L63–86](../../RimAgent/Source/Actions/WorkActions.cs#L63) · [Actions/WorkActions.cs#L265](../../RimAgent/Source/Actions/WorkActions.cs#L265)

<a id="r017"></a>

### 017 · C　普通工作和战斗指令不暴露排队方式

`TryTakeOrderedJob`

移动、进食、攻击等提交 TryTakeOrderedJob(job,JobTag.Misc)，省略 requestQueueing，游戏程序集默认值为 false。MCP 无法明确请求追加到队列。

建议　增加排队、立即执行参数和当前任务反馈，区分游戏是否接受。

[Actions/PawnActions.cs#L32–33](../../RimAgent/Source/Actions/PawnActions.cs#L32) · [Actions/PawnActions.cs#L223–225](../../RimAgent/Source/Actions/PawnActions.cs#L223) · [Actions/CombatActions.cs#L41–44](../../RimAgent/Source/Actions/CombatActions.cs#L41) · [Actions/CombatActions.cs#L57–60](../../RimAgent/Source/Actions/CombatActions.cs#L57) · [Transport/McpToolCatalog.cs#L134–151](../../RimAgent/Source/Transport/McpToolCatalog.cs#L134) · [Transport/McpToolCatalog.cs#L265–278](../../RimAgent/Source/Transport/McpToolCatalog.cs#L265)

<a id="r018"></a>

### 018 · A　攻击找掩体和撤退自动征召

`attack_melee` `attack_ranged` `take_cover` `retreat` `draft` `undraft`

远攻、近战、找掩体、撤退在派发工作前会把未征召者切为征召。派发失败时也不恢复旧状态，成功后也没有自动复原。

建议　暴露是否自动征召及失败恢复选项，回报状态变化。

[Actions/CombatActions.cs#L41–47](../../RimAgent/Source/Actions/CombatActions.cs#L41) · [Actions/CombatActions.cs#L56–63](../../RimAgent/Source/Actions/CombatActions.cs#L56) · [Actions/CombatActions.cs#L161–167](../../RimAgent/Source/Actions/CombatActions.cs#L161) · [Actions/CombatActions.cs#L197–203](../../RimAgent/Source/Actions/CombatActions.cs#L197)

<a id="r019"></a>

### 019 · A　远攻固定排除手动施放武器

`attack_ranged`

attack_ranged 检查时固定 allowManualCastWeapons=false，并把没有合适远程攻击和得到近战招式都报告成未装备远程武器。工作另固定 endIfCantShootTargetFromCurPos=false。

建议　列出可用攻击方式及不可用原因，暴露所选攻击方式和无法原地射击时的处理。

[Actions/CombatActions.cs#L37–44](../../RimAgent/Source/Actions/CombatActions.cs#L37)

<a id="r020"></a>

### 020 · A　近战固定十次和超时间隔

`attack_melee`

attack_melee 直接设置 maxNumMeleeAttacks=10、expiryInterval=2500 tick。动作没有参数可以改变这两个值。

建议　允许指定打击次数和时限，未传时交给原版任务规则。

[Actions/CombatActions.cs#L55–60](../../RimAgent/Source/Actions/CombatActions.cs#L55)

<a id="r021"></a>

### 021 · B　不传目标就攻击最近的活动敌人

`attack_melee` `attack_ranged`

远程与近战省略 targetId 时，只比较活着且未倒地的敌对小人到自己的直线距离，未比较射界、威胁或可达性。传 ID 后按指定实体查找。

建议　保留显式目标，将自动选敌做成可选策略或查询。

[Actions/CombatActions.cs#L231–255](../../RimAgent/Source/Actions/CombatActions.cs#L231)

<a id="r022"></a>

### 022 · B　战术参照缺省时按直线距离选敌

`take_cover` `retreat`

take_cover 和 retreat 没有 targetId 时选最近的未倒地敌对小人。显式传入活着且未倒地的小人 ID 即可用作参照，不限定敌我。

建议　明确说明参照对象语义，返回最终参照的 ID。

[Actions/CombatActions.cs#L206–218](../../RimAgent/Source/Actions/CombatActions.cs#L206)

<a id="r023"></a>

### 023 · A　显式指定的战术参照失效会换人

`take_cover` `retreat`

指定的 targetId 不存在、不是小人、已死亡或倒地时，找掩体和撤退仍会静默改用最近敌人，或在无敌人时走各自的默认策略。

建议　显式目标失效时报告原因，只有调用方允许时才换目标。

[Actions/CombatActions.cs#L140–150](../../RimAgent/Source/Actions/CombatActions.cs#L140) · [Actions/CombatActions.cs#L178–194](../../RimAgent/Source/Actions/CombatActions.cs#L178) · [Actions/CombatActions.cs#L206–218](../../RimAgent/Source/Actions/CombatActions.cs#L206)

<a id="r024"></a>

### 024 · A　找掩体固定搜索半径和评分

`take_cover`

take_cover 将半径限制在 3 至 18 格，默认 12。用对指定参照的遮挡率或周边掩体分，减去距离乘 0.015 后直接走向最高分格，包含当前位置。可以用 move_to 单独选点。

建议　拆出可查询的候选格及遮挡、距离、危险数据，自动选点作为快捷方式。

[Actions/CombatActions.cs#L138–166](../../RimAgent/Source/Actions/CombatActions.cs#L138)

<a id="r025"></a>

### 025 · A　撤退按固定方向和距离选择落点

`retreat`

retreat 默认 12 格，距离限制为 4 至 25。向远离参照的方向直退，重合时固定向正 X，目标距地图边至少 2 格。无参照时去基地中心，落点不可站就在半径 5 内另找。未独立评估沿途威胁。

建议　可用 move_to 精确选点。补充返回撤退候选与风险的查询。

[Actions/CombatActions.cs#L176–202](../../RimAgent/Source/Actions/CombatActions.cs#L176)

<a id="r026"></a>

### 026 · C　狩猎动作只标记无派系动物

`hunt`

hunt 仅对地图上活着且无派系的动物添加 Hunt 标记，不给当前小人派发实际狩猎工作。

建议　明确区分下标记与亲自执行，返回可用的原版工作选项。

[Actions/CombatActions.cs#L66–78](../../RimAgent/Source/Actions/CombatActions.cs#L66)

<a id="r027"></a>

### 027 · D　攻击和危险技能保护己方小人

`attack_melee` `attack_ranged` `invoke_gizmo`

直接攻击拒绝自己和玩家派系小人。危险技能的检查范围若包含施法者或玩家派系小人，也会拒绝。项目明确要求防友伤。

建议　保留项目边界，说明按目标或效果范围检查，不能据此保证弹道全程无误伤。

[Actions/CombatActions.cs#L257–266](../../RimAgent/Source/Actions/CombatActions.cs#L257) · [Actions/AbilityActions.cs#L160–167](../../RimAgent/Source/Actions/AbilityActions.cs#L160)

<a id="r028"></a>

### 028 · A　友伤护栏还覆盖囚犯中立目标与物体

`attack_melee` `attack_ranged` `invoke_gizmo`

战斗和危险技能额外保护殖民地囚犯、非敌对小人及带非敌对派系的物体。无派系动物是小人规则中的例外。影响范围内有自家建筑，也可能阻断施法。

建议　区分项目明确的友军保护、囚犯、中立和建筑策略，并返回触发实体及所属关系。

[Actions/CombatActions.cs#L262–278](../../RimAgent/Source/Actions/CombatActions.cs#L262) · [Actions/AbilityActions.cs#L160–167](../../RimAgent/Source/Actions/AbilityActions.cs#L160) · [Perception/ColonyQuery.cs#L15–17](../../RimAgent/Source/Perception/ColonyQuery.cs#L15)

<a id="r029"></a>

### 029 · A　右键攻击按双语关键词和整格判定

`inspect_menu` `exec_menu` `inspect_dialog` `exec_dialog`

攻击优先级或含攻击、近战、射击、Attack、Melee、Shoot 之一就进入检查。原格内只要有受保护小人即阻断，子菜单也用原格。可能误拦同格其他动作，其他语言和模组标签也可能漏判。

建议　保留禁击友军前提，优先按操作实际类型和目标识别，缺信息时明确告知。

[Actions/PawnActions.cs#L392–413](../../RimAgent/Source/Actions/PawnActions.cs#L392) · [Actions/InteractionActions.cs#L283–284](../../RimAgent/Source/Actions/InteractionActions.cs#L283)

<a id="r030"></a>

### 030 · D　技能仅允许绑定小人自行施放

`invoke_gizmo`

校验按钮所属实体、命令小人和技能持有者都是当前绑定的玩家殖民者，且与所选地图一致。

建议　保留角色控制边界并给出具体哪一项不匹配。

[Actions/AbilityActions.cs#L47–54](../../RimAgent/Source/Actions/AbilityActions.cs#L47)

<a id="r031"></a>

### 031 · C　指定技能只支持本地单目标

`invoke_gizmo`

拒绝世界格、非 Verb_CastAbility 和具有 DestinationSelector 的技能。无需目标的技能默认以自身入队，不能传额外目标。

建议　分别公开支持的选点流程、目标数量及无法适配的原因。

[Actions/AbilityActions.cs#L53–54](../../RimAgent/Source/Actions/AbilityActions.cs#L53) · [Actions/AbilityActions.cs#L58–73](../../RimAgent/Source/Actions/AbilityActions.cs#L58)

<a id="r032"></a>

### 032 · A　所有需选点的技能统一拒绝迷雾格

`invoke_gizmo`

施法在原版目标校验前自行拒绝 Fogged 目标，不区分技能类型。不能据此推断所有技能在原版也必定拒绝。

建议　按技能真实目标规则判断，并明确标记地图可见性限制。

[Actions/AbilityActions.cs#L61–68](../../RimAgent/Source/Actions/AbilityActions.cs#L61)

<a id="r033"></a>

### 033 · A　危险技能按固定效果类型和估算半径拦截

`invoke_gizmo`

敌对技能、默认投射物、喷火、爆炸、发射投射物组件触发保护检查。按定义和投射物、爆炸取最大半径，邻格伤害固定再加 1.5 格。半径非有限或超出径向表范围时直接拒绝。

建议　保留友军保护，按效果组件报告实际形状或估算范围，明确无法预判的情况。

[Actions/AbilityActions.cs#L127–167](../../RimAgent/Source/Actions/AbilityActions.cs#L127)

<a id="r034"></a>

### 034 · A　喷火额外使用游戏自动施法判断

`invoke_gizmo`

对 CompAbilityEffect_FireSpew 额外要求 AICanTargetNow 通过，失败即按火焰路径不安全拒绝，独立于后续玩家目标校验。

建议　分开报告自动施法建议和玩家目标是否合法，保留明确的友伤规则。

[Actions/AbilityActions.cs#L169–174](../../RimAgent/Source/Actions/AbilityActions.cs#L169)

<a id="r035"></a>

### 035 · C　技能回执只看即时状态和窗口数

`invoke_gizmo`

发出指令后只按充能减少、冷却增加、Casting 或匹配任务判断。没有这些证据就返回失败，窗口数增加则推断等待玩家确认，无法可靠区分其他异步效果。

建议　增加待核对状态和后续施法事件，避免将不确定结果当作失败后重复释放。

[Actions/AbilityActions.cs#L75–95](../../RimAgent/Source/Actions/AbilityActions.cs#L75)

<a id="r036"></a>

### 036 · C　右键及后续对话只适配当前地图单人

`inspect_menu` `exec_menu`

右键菜单只用绑定小人构造单人列表，并要求其地图处于当前视图。交互按钮和后续对话也依赖当前地图。

建议　明确说明界面上下文和多人选择限制，提供所需地图与当前地图 ID。

[Actions/PawnActions.cs#L306–314](../../RimAgent/Source/Actions/PawnActions.cs#L306) · [Actions/PawnActions.cs#L344–357](../../RimAgent/Source/Actions/PawnActions.cs#L344) · [Actions/InteractionActions.cs#L133–137](../../RimAgent/Source/Actions/InteractionActions.cs#L133) · [Actions/InteractionActions.cs#L223–227](../../RimAgent/Source/Actions/InteractionActions.cs#L223)

<a id="r037"></a>

### 037 · B　右键同时传实体和坐标时忽略坐标

`inspect_menu` `exec_menu`

有 thingId 时直接取实体当前格，忽略同时提供的 x、z。目标移动后可能对另一格重算整份菜单。只传坐标可固定原格。

建议　允许显式选择跟随实体或核对坐标，不一致时报告变化。

[Actions/PawnActions.cs#L417–434](../../RimAgent/Source/Actions/PawnActions.cs#L417)

<a id="r038"></a>

### 038 · A　菜单仍按调试关键词和方法名隐藏选项

`inspect_menu` `exec_menu` `inspect_dialog` `exec_dialog` `Debug` `DEV`

右键、子菜单和对话遇到空标签、匹配中英文开发者或调试正则、委托类型或方法名含 Debug、DevMode 时会隐藏或拒绝。普通 Command_Action 也受此检查，切换按钮另走分支。专门的 Debug 工具已开放，但此筛选仍在。

建议　保留外部应用边界，将游戏内调试选项标明来源和效果，由 Agent 决定是否使用。

[Actions/InteractionActions.cs#L46–65](../../RimAgent/Source/Actions/InteractionActions.cs#L46) · [Actions/PawnActions.cs#L320–324](../../RimAgent/Source/Actions/PawnActions.cs#L320) · [Actions/PawnActions.cs#L385–388](../../RimAgent/Source/Actions/PawnActions.cs#L385) · [Actions/InteractionActions.cs#L129–132](../../RimAgent/Source/Actions/InteractionActions.cs#L129) · [Actions/InteractionActions.cs#L270–272](../../RimAgent/Source/Actions/InteractionActions.cs#L270)

<a id="r039"></a>

### 039 · D　外部链接与设置操作按名称过滤

`inspect_menu` `exec_menu` `inspect_dialog` `exec_dialog`

同一黑名单还按网址、文件或目录操作、游戏设置相关中英文标签及委托名过滤。对话代码还忽略包含 hyperlink.def 的选项。匹配方法可能覆盖普通模组说明。

建议　保留外部操作边界，区分展示链接与实际打开，过滤时返回原因。

[Actions/InteractionActions.cs#L46–65](../../RimAgent/Source/Actions/InteractionActions.cs#L46) · [Actions/InteractionActions.cs#L270–272](../../RimAgent/Source/Actions/InteractionActions.cs#L270)

<a id="r040"></a>

### 040 · C　后续菜单只追踪少数窗口类型

`inspect_dialog` `exec_dialog`

常规回调只捕获同步打开且运行时类型精确等于 FloatMenu、Dialog_NodeTree、Dialog_NodeTreeWithFactionInfo 的窗口。外交谈判另有专门路径。派生或异步模组弹窗可能回报已执行却无法继续。

建议　提供窗口适配器和未适配结果，保留已执行与可继续的区别。

[Actions/InteractionActions.cs#L90–92](../../RimAgent/Source/Actions/InteractionActions.cs#L90) · [Actions/InteractionActions.cs#L138–149](../../RimAgent/Source/Actions/InteractionActions.cs#L138) · [Actions/InteractionActions.cs#L197–202](../../RimAgent/Source/Actions/InteractionActions.cs#L197) · [Actions/InteractionActions.cs#L296–299](../../RimAgent/Source/Actions/InteractionActions.cs#L296)

<a id="r041"></a>

### 041 · A　接管菜单后更改消失和关闭行为

`inspect_menu` `exec_menu` `inspect_dialog` `exec_dialog`

抓到浮动菜单会将 vanishIfMouseDistant 设为 false，执行选项后若菜单仍在就主动移除，可能改变原本允许连续操作的菜单行为。

建议　绑定窗口时保留原行为或提供明确保持和关闭动作。

[Actions/InteractionActions.cs#L94–101](../../RimAgent/Source/Actions/InteractionActions.cs#L94) · [Actions/InteractionActions.cs#L289–293](../../RimAgent/Source/Actions/InteractionActions.cs#L289)

<a id="r042"></a>

### 042 · C　通讯追踪专门识别势力和原版任务

`inspect_menu` `exec_menu` `inspect_dialog` `exec_dialog`

只从通讯台目标中取 Faction，用清洗后的本地化标签关联。重名变成空映射并拒绝，非势力目标不走此跟踪。选择后要求观察到对应谈判窗口或新的 UseCommsConsole 任务，否则可能下单后仍返回失败。

建议　返回稳定的通信对象标识，支持其他通信对象，并区分动作提交与跟踪失败。

[Actions/InteractionActions.cs#L67–81](../../RimAgent/Source/Actions/InteractionActions.cs#L67) · [Actions/InteractionActions.cs#L114–124](../../RimAgent/Source/Actions/InteractionActions.cs#L114) · [Actions/InteractionActions.cs#L163–195](../../RimAgent/Source/Actions/InteractionActions.cs#L163)

<a id="r043"></a>

### 043 · A　势力通讯预先拒绝排队和繁忙情况

`inspect_menu` `exec_menu` `inspect_dialog` `exec_dialog`

当前工作不可被玩家打断、要求先完成，或队列按键正在触发时，不提交势力通话。代码注释说明原因是无法立即跟踪排队任务。

建议　允许显式选择是否排队，以任务身份跟踪，无法跟踪时返回状态。

[Actions/InteractionActions.cs#L167–171](../../RimAgent/Source/Actions/InteractionActions.cs#L167)

<a id="r044"></a>

### 044 · D　只可操作该小人发起并持有的窗口

`inspect_menu` `exec_menu` `inspect_dialog` `exec_dialog`

已有浮动菜单、节点树或捕获周围输入的窗口时不启动新交互。后续按小人、读档、Agent、地图及窗口输入归属校验，不能任意控制玩家正在浏览的界面。

建议　保留玩家窗口隔离，返回阻挡窗口类型和可继续条件。

[Actions/InteractionActions.cs#L135–137](../../RimAgent/Source/Actions/InteractionActions.cs#L135) · [Actions/InteractionActions.cs#L158–161](../../RimAgent/Source/Actions/InteractionActions.cs#L158) · [Actions/InteractionActions.cs#L223–244](../../RimAgent/Source/Actions/InteractionActions.cs#L223)

<a id="r045"></a>

### 045 · D　通话和后续对话要求严格核对选项

`inspect_menu` `exec_menu` `inspect_dialog` `exec_dialog`

普通右键可按索引或唯一子串执行。势力呼叫强制索引及完整标签。子菜单还要最近读取生成的 dialogId，每次读取都会换 ID，执行前检查节点和选项，调用回调前清除 ID。

建议　保留防止错选和重复提交的校验，考虑提供稳定的选项标识以减少重复传参。

[Actions/PawnActions.cs#L362–382](../../RimAgent/Source/Actions/PawnActions.cs#L362) · [Actions/InteractionActions.cs#L163–166](../../RimAgent/Source/Actions/InteractionActions.cs#L163) · [Actions/InteractionActions.cs#L255–262](../../RimAgent/Source/Actions/InteractionActions.cs#L255) · [Actions/InteractionActions.cs#L281–288](../../RimAgent/Source/Actions/InteractionActions.cs#L281) · [Actions/InteractionActions.cs#L308–310](../../RimAgent/Source/Actions/InteractionActions.cs#L308)

<a id="r046"></a>

### 046 · C　断开通讯标记依赖固定文本形态

`inspect_dialog` `exec_dialog`

只在谈判窗口中把结束树、无动作无链接且文本恰为括号包住本地化 Disconnect 的选项标为 disconnect。其他模组或文本样式可能不标记，并非禁止选择。

建议　提供动作结构、结束对话标志和原始标签，不只依赖固定文本。

[Actions/InteractionActions.cs#L273–278](../../RimAgent/Source/Actions/InteractionActions.cs#L273)


## 殖民地操作（57）

<a id="r047"></a>

### 047 · A　动作分发会创建档案并同步角色

尚未判断动作名及参数是否合法，已按 agentId 查找或新建档案并更新在线状态。有角色包时还会先同步角色默认配置，可能写入配置文件，连状态查询也走这里。

建议　将注册与角色同步移到显式接入或配置变更，普通动作只读绑定。

[Actions/ActionRouter.cs#L16–28](../../RimAgent/Source/Actions/ActionRouter.cs#L16) · [Domain/AgentRegistry.cs#L62–81](../../RimAgent/Source/Domain/AgentRegistry.cs#L62) · [Domain/AgentRegistry.cs#L246–312](../../RimAgent/Source/Domain/AgentRegistry.cs#L246)

<a id="r048"></a>

### 048 · B　未指定或未识别的方向都朝南

`place_blueprint` `build_room` `build_room`

普通蓝图和房间门默认朝南，未识别值也走南向分支。MCP 限定四向，直接请求仍可能将拼写错误当成南。

建议　仅省略时给默认值，未知方向报错。

[Actions/BuildActions.cs#L21–25](../../RimAgent/Source/Actions/BuildActions.cs#L21) · [Actions/BuildActions.cs#L69–70](../../RimAgent/Source/Actions/BuildActions.cs#L69) · [Actions/BuildActions.cs#L119–124](../../RimAgent/Source/Actions/BuildActions.cs#L119) · [Actions/BuildActions.cs#L498–507](../../RimAgent/Source/Actions/BuildActions.cs#L498)

<a id="r049"></a>

### 049 · B　建筑名按别名表和定义顺序选取

`place_blueprint` `build_room`

先把墙、床、火把、锻造台等固定别名改为指定 Def，如 smithy 直指燃料锻造台。未精确命中时优先取第一个匹配物体，之后才模糊匹配地形。

建议　先识别准确 Def，别名或模糊命中多个对象时返回候选。

[Actions/BuildActions.cs#L512–548](../../RimAgent/Source/Actions/BuildActions.cs#L512)

<a id="r050"></a>

### 050 · B　建造和生产共享材料别名与首个匹配

`place_blueprint` `build_room` `craft_personal` `craft_colony`

木、钢、玻璃钢及五种石砖名称被映射到固定原料。材料标签模糊命中多项时沿定义顺序取第一项，不先给出候选。

建议　允许准确 Def 优先，返回可用材料及歧义候选。

[Actions/BuildActions.cs#L551–575](../../RimAgent/Source/Actions/BuildActions.cs#L551) · [Actions/CraftActions.cs#L97–103](../../RimAgent/Source/Actions/CraftActions.cs#L97)

<a id="r051"></a>

### 051 · B　未指定材质时按资源数量选材

`place_blueprint` `build_room`

先取已统计库存中数量最大的可用材质，再查地图上未禁用的散落物堆。统计失败或没有库存时回退到游戏默认材质。不会判断 Agent 是否想保留某种资源。

建议　返回用料和库存快照，将按库存选材作为可选策略。

[Actions/BuildActions.cs#L578–615](../../RimAgent/Source/Actions/BuildActions.cs#L578)

<a id="r052"></a>

### 052 · C　零成本零工时物件仅在当前地图放置

`place_blueprint`

无材质、无成本、无工时的物件走建筑菜单指示器，要求打开目标地图，并可能直接生成物件，该路径不保证生成蓝图。

建议　标明当前视图依赖和实际产物类型，保留指示器的原生放置检查。

[Actions/BuildActions.cs#L39–54](../../RimAgent/Source/Actions/BuildActions.cs#L39)

<a id="r053"></a>

### 053 · A　快捷建房强制缩放并预留边界

`build_room`

省略时外框 6×5，每边直接限制为 3 到 15 格，超出时改值继续执行。即使指定位置，四周至少留 2 格，否则整单拒绝。

建议　返回实际可建范围，超出时明确报错，让 Agent 决定是否缩小或拆分。

[Actions/BuildActions.cs#L64–67](../../RimAgent/Source/Actions/BuildActions.cs#L64) · [Actions/BuildActions.cs#L114–115](../../RimAgent/Source/Actions/BuildActions.cs#L114)

<a id="r054"></a>

### 054 · A　快捷建房固定墙门及地板布局

`build_room`

只做矩形外墙和一扇居中门，固定 Wall 与 Door，两者使用同一个 wallStuff 参数，未指定时分别选材，地板只覆盖内部。可选门边，无法指定偏移、不同门材质或无门。

建议　提供部件清单和相对坐标，固定房型保留为可选模板。单件布局可以改用 place_blueprint。

[Actions/BuildActions.cs#L77–87](../../RimAgent/Source/Actions/BuildActions.cs#L77) · [Actions/BuildActions.cs#L119–138](../../RimAgent/Source/Actions/BuildActions.cs#L119) · [Actions/BuildActions.cs#L150–164](../../RimAgent/Source/Actions/BuildActions.cs#L150)

<a id="r055"></a>

### 055 · B　省略建房坐标只搜固定网格

`build_room`

从小人位置或基地中心按半径 4 到 28、步长 2 扫方环，留图边余量，要求全区支持 Heavy、无建筑或在建物，电线例外。外圈统一按墙检查，直接用首处成功位置，可能漏掉合法地点。

建议　将选址拆为候选查询，可指定范围和地形偏好，已有 x、z 可绕过自动选址。

[Actions/BuildActions.cs#L97–112](../../RimAgent/Source/Actions/BuildActions.cs#L97) · [Actions/BuildActions.cs#L451–495](../../RimAgent/Source/Actions/BuildActions.cs#L451)

<a id="r056"></a>

### 056 · A　家具自动排位且可另选材料

`build_room`

先尝试墙材，不合适时自动换材。自北向南、每排从西向东，跳过门内一格，按南北东西试方向，首个可放位置立即下单。无法逐件指定位置、朝向和材质。

建议　允许每件家具单独给相对位置、朝向和材质，先返回摆放预览。

[Actions/BuildActions.cs#L167–198](../../RimAgent/Source/Actions/BuildActions.cs#L167)

<a id="r057"></a>

### 057 · A　建房缺墙缺门也可报成功

`build_room`

边建边跳过失败格，只要墙、门、地板或家具任一有计数便成功。skipped 只统计外圈拒绝，部分计数未检查实际生成的蓝图，回执只有首个外圈蓝图 ID。

建议　暴露预检和是否允许部分执行，逐格回报成功 ID、缺口和失败原因。

[Actions/BuildActions.cs#L129–165](../../RimAgent/Source/Actions/BuildActions.cs#L129) · [Actions/BuildActions.cs#L175–212](../../RimAgent/Source/Actions/BuildActions.cs#L175)

<a id="r058"></a>

### 058 · B　快捷建房默认整块指定屋顶

`build_room`

roof 缺省为真，只要有任一蓝图计数，即使建筑不完整也把整个外框及内部标成建屋顶。传 false 可避免这次标记。

建议　把屋顶范围作为显式选项，返回已改动的格子。

[Actions/BuildActions.cs#L71](../../RimAgent/Source/Actions/BuildActions.cs#L71) · [Actions/BuildActions.cs#L200–208](../../RimAgent/Source/Actions/BuildActions.cs#L200)

<a id="r059"></a>

### 059 · A　拉线跨度上限固定为八十格

`connect_power` `connect_hidden_power`

明线和暗线都按两轴距离之和检查，超过 80 直接拒绝，不依据地图大小或合法格决定。

建议　按可执行格检查，性能限制采用透明分批并返回剩余路径。

[Actions/BuildActions.cs#L215–238](../../RimAgent/Source/Actions/BuildActions.cs#L215)

<a id="r060"></a>

### 060 · A　电线只走先横后纵的折线

`connect_power` `connect_hidden_power`

两个端点之间一律先沿 X 再沿 Z，不可指定拐点或避让格。遇阻直接跳过，路径断开甚至放置数为零仍返回成功。

建议　允许传路径或拐点，返回断点、已存在电线及实际下单结果。目前也可分段调用，逐段核对。

[Actions/BuildActions.cs#L240–261](../../RimAgent/Source/Actions/BuildActions.cs#L240)

<a id="r061"></a>

### 061 · A　划区和标记默认五乘五并截断尺寸

`create_growing_zone` `create_stockpile_zone` `designate`

种植区、储存区及包括拆除在内的 designate 均默认 5×5，每边限制到 1 至 15，超范围直接改值。只给起点、未传宽高时可能影响其余 24 格，越界部分跳过。

建议　单格操作默认一格，批量范围明确给出，拒绝静默缩放并回报实际覆盖。

[Actions/BuildActions.cs#L264–284](../../RimAgent/Source/Actions/BuildActions.cs#L264) · [Actions/BuildActions.cs#L323–341](../../RimAgent/Source/Actions/BuildActions.cs#L323) · [Actions/BuildActions.cs#L368–391](../../RimAgent/Source/Actions/BuildActions.cs#L368)

<a id="r062"></a>

### 062 · A　划区跳过不合格格并新建残缺区域

`create_growing_zone` `create_stockpile_zone`

矩形内已有区、不可通行或不满足原生划区条件的格子会被跳过。剩余格非空即新建一个区域，不支持选择并入旧区或整批取消，结果只给名称和格数。

建议　暴露每格原因、并入目标区和允许部分执行选项。

[Actions/BuildActions.cs#L273–284](../../RimAgent/Source/Actions/BuildActions.cs#L273) · [Actions/BuildActions.cs#L305–321](../../RimAgent/Source/Actions/BuildActions.cs#L305) · [Actions/BuildActions.cs#L331–346](../../RimAgent/Source/Actions/BuildActions.cs#L331)

<a id="r063"></a>

### 063 · A　种植区统一剔除低肥力格

`create_growing_zone`

选作物前先排除肥力不超过 0.01 的格子，指定植物后再按其原生最低肥力筛选，固定阈值也会影响低肥力兼容植物。

建议　以选中作物和原生规则为准，另报各格肥力信息。

[Actions/BuildActions.cs#L278–284](../../RimAgent/Source/Actions/BuildActions.cs#L278) · [Actions/BuildActions.cs#L305–309](../../RimAgent/Source/Actions/BuildActions.cs#L305)

<a id="r064"></a>

### 064 · B　作物名首个命中直接采用

`create_growing_zone`

把精确 defName 和标签包含放在同一遍循环，较早的模糊结果可抢先于后续精确结果。未给作物时保留游戏默认值。

建议　精确 Def 优先，歧义返回候选并明确显示最终作物。

[Actions/BuildActions.cs#L286–299](../../RimAgent/Source/Actions/BuildActions.cs#L286)

<a id="r065"></a>

### 065 · C　新储存区只能采用默认预设

`create_stockpile_zone`

固定使用 DefaultStockpile，不能在这个接口选择接收物品、优先级或其他储存预设。

建议　暴露储存设置读取和修改接口，允许新建时指定。

[Actions/BuildActions.cs#L323–346](../../RimAgent/Source/Actions/BuildActions.cs#L323)

<a id="r066"></a>

### 066 · A　取消蓝图会连同附近框架一并取消

`cancel_blueprint`

默认半径 3，传参限制为 0 到 15。区域内玩家的蓝图和施工框架全部 Destroy(Cancel)，即使传 thingId 也不按它筛选。半径 0 仍会处理同格全部匹配对象。

建议　支持按 ID 单独取消，批量时明确范围和是否包含框架，先列出目标。

[Actions/BuildActions.cs#L349–365](../../RimAgent/Source/Actions/BuildActions.cs#L349)

<a id="r067"></a>

### 067 · C　区域标记只识别五种行为

`designate`

固定区分砍植物、采收、挖矿、搬运、拆除及少量别名，其他原生或 Mod 标记无入口。

建议　枚举可用指示器和目标类型，按稳定定义调用。

[Actions/BuildActions.cs#L377–383](../../RimAgent/Source/Actions/BuildActions.cs#L377)

<a id="r068"></a>

### 068 · A　区域标记用手写条件筛选并整批执行

`designate`

CutPlant 只认树，普通非树植物不会被标记。采收仅限当下可采，搬运按 EverHaulable，拆除只选玩家可拆建筑，采矿只看可采矿建筑。没有逐目标选择，直接写入标记。

建议　复用对应原生指示器判断，列出可选目标并支持 ID 与排除列表。

[Actions/BuildActions.cs#L393–417](../../RimAgent/Source/Actions/BuildActions.cs#L393)

<a id="r069"></a>

### 069 · A　开关操作固定切换首个可用按钮

`flick`

flick 只查询玩家人工建筑。没有待办开关任务时触发组件第一个可用切换按钮，已存在时沿用既有意图，不接受明确开启、关闭或撤销。

建议　暴露实际值、期望值和待办状态，支持显式目标状态与取消。

[Actions/BuildActions.cs#L425–448](../../RimAgent/Source/Actions/BuildActions.cs#L425)

<a id="r070"></a>

### 070 · A　通用按钮列表按类型和文字隐藏调试项

`invoke_gizmo` `inspect_gizmos` `Debug` `DEV`

只列可见的 Command，过滤 devGizmo 技能及标签或默认标签以 DEV、DEBUG、调试、开发者加冒号开头的按钮。查看和执行共用此过滤，打开开发者模式也不会改变它。

建议　使用按钮元数据区分类型，展示不可执行的原因，按需单独暴露调试命令。

[Actions/ColonyActions.cs#L15–39](../../RimAgent/Source/Actions/ColonyActions.cs#L15)

<a id="r071"></a>

### 071 · D　只能操作当前绑定小人的按钮

`invoke_gizmo` `inspect_gizmos`

查看可通过 thingId 指向其他小人，但执行遇到非绑定小人直接 safety_block，体现伙伴角色控制范围。

建议　保留角色归属校验，查看时标明哪些按钮当前可操作。

[Actions/ColonyActions.cs#L74–79](../../RimAgent/Source/Actions/ColonyActions.cs#L74)

<a id="r072"></a>

### 072 · C　通用按钮只能分派三类命令

`invoke_gizmo` `inspect_gizmos`

仅处理技能、切换按钮和普通动作按钮，其他交互命令即使列表中可见也返回需要交互选取，非技能带瞄准参数会被拒绝。

建议　在查询阶段返回受支持的执行方式和所需参数。

[Actions/ColonyActions.cs#L118–132](../../RimAgent/Source/Actions/ColonyActions.cs#L118)

<a id="r073"></a>

### 073 · B　未指定按钮宿主时选绑定小人

`invoke_gizmo` `inspect_gizmos`

inspect_gizmos 和 invoke_gizmo 没有 thingId 时选择绑定角色，有 ID 时仅在所选地图匹配已生成的对象。

建议　在回执中明确宿主 ID，执行时可要求沿用查询得到的宿主。

[Actions/ColonyActions.cs#L299–316](../../RimAgent/Source/Actions/ColonyActions.cs#L299)

<a id="r074"></a>

### 074 · B　研究关键字不唯一也会切换项目

`set_research`

只看可启动且未完成的项目。优先精确匹配，找不到时使用首个模糊结果，直接替换当前研究。

建议　歧义时列出项目，保留按准确 Def 直接切换。

[Actions/ColonyActions.cs#L135–164](../../RimAgent/Source/Actions/ColonyActions.cs#L135)

<a id="r075"></a>

### 075 · B　禁用和解禁逐轴补齐中心坐标

`forbid_area` `unforbid_area`

省略任一坐标就用绑定小人对应轴，位置无效时改用地图中心。只给一个坐标可得到未明确指定的新中心，默认半径 12。

建议　要求成对坐标或显式中心来源，预览受影响物品。

[Actions/ColonyActions.cs#L177–184](../../RimAgent/Source/Actions/ColonyActions.cs#L177)

<a id="r076"></a>

### 076 · A　禁用和解禁无法只处理一个目标

`forbid_area` `unforbid_area`

半径强制限制为 1 到 30，传 0 也波及邻格。范围内可搬运且带禁用组件的物体全部修改，不读取 thingId、类别或所有权筛选。

建议　支持精确 ID、半径 0 和目标列表，返回实际变更的物品。

[Actions/ColonyActions.cs#L182–199](../../RimAgent/Source/Actions/ColonyActions.cs#L182)

<a id="r077"></a>

### 077 · C　卸载和动物标记按自定类型筛选

`uninstall_building` `tame_animal` `slaughter_animal`

卸载仅搜玩家人工建筑，驯服仅接受无阵营动物，屠宰仅接受玩家动物。直接添加标记，不通过各指示器逐项询问可用性，可能与模组菜单不一致。

建议　保留所有权边界，复用原生指示器并回传不可用原因。

[Actions/ColonyActions.cs#L216–258](../../RimAgent/Source/Actions/ColonyActions.cs#L216)

<a id="r078"></a>

### 078 · B　缺省日程会改午夜且越界时间被改写

`set_schedule`

startHour 缺失用 0，endHour 缺失用起点，assignment 缺失用 Anything，未给任何细项也会设置午夜时段。小时被夹到 0 至 23，结束早于开始时自动跨午夜，包含结束时段。

建议　编辑要求明确时段和活动，校验越界，并列出将修改的小时。

[Actions/ColonyActions.cs#L268–296](../../RimAgent/Source/Actions/ColonyActions.cs#L268)

<a id="r079"></a>

### 079 · A　个人订单固定本人制作并立即尝试插队

`craft_personal`

只检查绑定者活着，倒地、征召或离图时也可能先成功入单。craft_personal 在添加后立即尝试强制优先执行这张单。不能指定仅排单，也不能仅将制作任务委托给另一名小人。未立即开工时订单仍留在工作台。

建议　拆分排单、指定操作者与立即开工选项，分别回报。

[Actions/CraftActions.cs#L13–46](../../RimAgent/Source/Actions/CraftActions.cs#L13) · [Actions/ActionRouter.cs#L24–29](../../RimAgent/Source/Actions/ActionRouter.cs#L24) · [Actions/WorkActions.cs#L66–78](../../RimAgent/Source/Actions/WorkActions.cs#L66)

<a id="r080"></a>

### 080 · A　成品去向绑定个人或集体订单

`craft_personal` `craft_colony`

生产单在个人模式固定 DropOnFloor，在殖民地模式固定 BestStockpile。切换去向必须同时改变人员限制等行为。

建议　独立指定成品存放方式和目标储存区。

[Actions/CraftActions.cs#L23–26](../../RimAgent/Source/Actions/CraftActions.cs#L23) · [Actions/CraftActions.cs#L49–61](../../RimAgent/Source/Actions/CraftActions.cs#L49)

<a id="r081"></a>

### 081 · C　删除生产单依赖会变化的队列序号

`remove_bill`

必须给工作台和非负 index，操作时可选核对配方。同一配方存在多单并重排时，索引和配方仍可能命中错误订单。

建议　查询和删除使用稳定订单 ID，保留索引兼容。

[Actions/CraftActions.cs#L64–85](../../RimAgent/Source/Actions/CraftActions.cs#L64)

<a id="r082"></a>

### 082 · A　生产单只能按次数且被截为一至百次

`craft_personal` `craft_colony`

count 默认 1，范围外直接改数继续下单，传 0 仍会排入一次订单。生产单强制 RepeatCount，不能设做至指定库存或持续生产。

建议　暴露原生重复方式与目标值，拒绝静默改写次数。

[Actions/CraftActions.cs#L89–95](../../RimAgent/Source/Actions/CraftActions.cs#L89) · [Actions/CraftActions.cs#L164–169](../../RimAgent/Source/Actions/CraftActions.cs#L164)

<a id="r083"></a>

### 083 · A　工作台损坏就禁止提前排单

`craft_personal` `craft_colony`

工作台筛选在精确 ID 比对前排除故障工作台，即使计划维修后再生产也无法新建排单，返回找不到可用工作台。

建议　区分能否排单与当前能否开工，交给原生订单系统校验。

[Actions/CraftActions.cs#L105–119](../../RimAgent/Source/Actions/CraftActions.cs#L105)

<a id="r084"></a>

### 084 · B　未指定唯一工作台时取列表首台

`craft_personal` `craft_colony`

若多个工作台支持同一配方，取地图枚举顺序中首个匹配项，不比较电力或队列。不同配方同时命中则会拒绝。

建议　保留 workbenchId 精确选择，提供工作台列表供选择。

[Actions/CraftActions.cs#L105–117](../../RimAgent/Source/Actions/CraftActions.cs#L105) · [Actions/CraftActions.cs#L134–147](../../RimAgent/Source/Actions/CraftActions.cs#L134)

<a id="r085"></a>

### 085 · C　生产失败可能被误报为缺建筑

`craft_personal` `craft_colony`

找不到匹配工作台时只取首个候选配方的第一个 recipeUsers 说明缺少建筑，检索条件过滤、损坏或其他工作台可执行等情况都可能被误解。

建议　按配方列出支持的工作台和被排除的原因。

[Actions/CraftActions.cs#L150–161](../../RimAgent/Source/Actions/CraftActions.cs#L150)

<a id="r086"></a>

### 086 · A　指定生产用料时只允许单种可变原料

`craft_personal` `craft_colony`

stuff 必须被所有可变原料槽接受，否则整单被拒。通过后先禁用所有材料再只允许这一种，无法指定多种可变配料。

建议　支持按原料组设置允许集合并校验各组可行性。

[Actions/CraftActions.cs#L171–184](../../RimAgent/Source/Actions/CraftActions.cs#L171)

<a id="r087"></a>

### 087 · A　修改工作会自动启用并初始化设置

`set_work` `reset_work`

EverWork 为假时，set_work 和 reset_work 都先调用 EnableAndInitialize。

建议　标明是否需要初始化，返回实际变更、跳过原因和零变更状态。

[Actions/WorkActions.cs#L14–41](../../RimAgent/Source/Actions/WorkActions.cs#L14) · [Actions/WorkActions.cs#L44–59](../../RimAgent/Source/Actions/WorkActions.cs#L44)

<a id="r088"></a>

### 088 · A　重置工作会开启所有可做工种

`reset_work`

reset_work 统一把每个未被角色能力禁用的工种设为 3，连原来由玩家设为 0 的工种也会开启，不保存旧分工。

建议　将批量设值、保留关闭工种和恢复上次配置分开。

[Actions/WorkActions.cs#L44–59](../../RimAgent/Source/Actions/WorkActions.cs#L44)

<a id="r089"></a>

### 089 · C　工种优先级采用固定零至四范围

`set_work`

输入层只接受整数 0 到 4，与当前原版约定一致。即使其他模组扩展了可用档位，调用也会在提交前被拦。

建议　保留原版有效范围，对扩展模组读取实际支持的上下限。

[Actions/WorkActions.cs#L23–29](../../RimAgent/Source/Actions/WorkActions.cs#L23) · [Transport/McpToolCatalog.cs#L205–214](../../RimAgent/Source/Transport/McpToolCatalog.cs#L205)

<a id="r090"></a>

### 090 · A　征召状态直接拒绝优先工作

`craft_personal` `prioritize`

prioritize 和内部优先工作方法均在查询具体工作提供者前拒绝已征召角色，个人订单也无法通过此路径立即开工。

建议　核对原生是否允许当前工作，回报征召状态和可用选项，不自动取消征召。

[Actions/WorkActions.cs#L69–79](../../RimAgent/Source/Actions/WorkActions.cs#L69) · [Actions/WorkActions.cs#L133–141](../../RimAgent/Source/Actions/WorkActions.cs#L133)

<a id="r091"></a>

### 091 · A　优先工作固定尝试顺序且吞掉异常

`prioritize`

工作提供者按 priorityInType 降序，首个接单者直接启动任务。调用者无法按完整工作提供者 ID 精确锁定，异常被忽略后还会尝试下一个。

建议　列出候选与拒绝原因，支持精确选择工作提供者并分开记录异常。

[Actions/WorkActions.cs#L81–129](../../RimAgent/Source/Actions/WorkActions.cs#L81)

<a id="r092"></a>

### 092 · C　优先工作只扫描有物件的目标

`prioritize`

prioritize 给坐标时仅遍历该格 Thing，再调用 HasJobOnThing 和 JobOnThing，不支持只有格子目标的工作。还对 DeconstructForBlueprint 专门排除非建筑。

建议　增加原生格子工作枚举和执行，保留能力、可直接下令等原生检查。

[Actions/WorkActions.cs#L86–110](../../RimAgent/Source/Actions/WorkActions.cs#L86) · [Actions/WorkActions.cs#L161–166](../../RimAgent/Source/Actions/WorkActions.cs#L161)

<a id="r093"></a>

### 093 · B　优先工作按物件优先和距离代选

`prioritize`

同时有 thingId 与坐标时直接忽略坐标，未指定物件时按距离平方尝试候选，找到可接任务即执行，失败只留下最后一条原因。

建议　允许先查询候选、指定目标与工种，并回传各候选失败原因。

[Actions/WorkActions.cs#L142–190](../../RimAgent/Source/Actions/WorkActions.cs#L142)

<a id="r094"></a>

### 094 · B　任意工作实际只自动寻找建造目标

`prioritize`

没有目标时 workKind 为 any 或空字符串都只收集玩家施工框架和蓝图。匹配工作类型本可接受任意工种，却拿不到其他任务的目标。

建议　将 any 覆盖到全部可枚举工作，或要求明确目标并说明支持范围。

[Actions/WorkActions.cs#L193–208](../../RimAgent/Source/Actions/WorkActions.cs#L193)

<a id="r095"></a>

### 095 · C　自动寻找工作目标只覆盖内置类别

`prioritize`

护理只看需要治疗的自由殖民者，制作只看有单工作台，另有建造、深钻、搬运、加油、开关、砍伐与采收分支。其余关键词即使能匹配工作提供者也没有自动候选。

建议　按工作提供者动态枚举候选，区分不支持自动寻找和当前没有工作。

[Actions/WorkActions.cs#L193–249](../../RimAgent/Source/Actions/WorkActions.cs#L193)

<a id="r096"></a>

### 096 · B　工种关键词按固定别名和子串扩张

`prioritize`

制作类涵盖烹饪、裁缝和艺术等，深钻可匹配整个采矿类型，砍伐、采收、种植共享宽泛匹配。未识别关键词在工种名和工作提供者名中查子串。

建议　准确工种和工作提供者 ID 优先，别名返回实际命中项后供选择。

[Actions/WorkActions.cs#L251–268](../../RimAgent/Source/Actions/WorkActions.cs#L251)

<a id="r097"></a>

### 097 · C　调试状态只回传全局最后一座通讯台

`rimagent_debug` `debug_status`

所有客户端共享单个 lastConsole，另一位 Agent 建台会覆盖上一座的状态引用。拆除或卸载后不再回报，无法通过此接口按 ID 回查其他通讯台。

建议　增加按 thingId 查询或返回地图内通讯台清单。

[Actions/DebugActions.cs#L12–26](../../RimAgent/Source/Actions/DebugActions.cs#L12) · [Actions/DebugActions.cs#L173–177](../../RimAgent/Source/Actions/DebugActions.cs#L173)

<a id="r098"></a>

### 098 · D　开着上帝模式或调试面板就禁止关闭

`rimagent_debug` `debug_set_mode`

请求将已开启的开发者模式关闭时，代码先判断 godMode 和调试面板，任一处于开启状态就拒绝切换。状态查询未列出这两种阻碍。

建议　状态接口返回依赖和关闭条件，优先使用游戏原生切换逻辑。

[Actions/DebugActions.cs#L34–37](../../RimAgent/Source/Actions/DebugActions.cs#L34)

<a id="r099"></a>

### 099 · D　开发者模式改动默认不写入玩家偏好

`rimagent_debug` `debug_set_mode` `debug_build_comms`

调试建造在需要时临时开启模式并恢复。显式切换也在卸载时恢复，保存偏好时临时回填原开发者模式、详细日志及崩溃重置项。

建议　保留玩家偏好保护，说明生效期限，避免恢复时覆盖明确的玩家变更。

[Actions/DebugActions.cs#L15–19](../../RimAgent/Source/Actions/DebugActions.cs#L15) · [Actions/DebugActions.cs#L38–55](../../RimAgent/Source/Actions/DebugActions.cs#L38) · [Actions/DebugActions.cs#L57–95](../../RimAgent/Source/Actions/DebugActions.cs#L57) · [Actions/DebugActions.cs#L163–182](../../RimAgent/Source/Actions/DebugActions.cs#L163)

<a id="r100"></a>

### 100 · C　调试建造只接受原版通讯台

`rimagent_debug` `debug_build_comms`

写死 ThingDefOf.CommsConsole，并要求 thingClass 与 Building_CommsConsole 完全相同，拒收 def 和 stuff。更换建筑类的兼容模组也可能被挡。

建议　标明专用接口范围，单独验证兼容子类，若扩展其他类型则枚举实际能力。

[Actions/DebugActions.cs#L97–123](../../RimAgent/Source/Actions/DebugActions.cs#L97) · [Transport/McpToolCatalog.cs#L176–189](../../RimAgent/Source/Transport/McpToolCatalog.cs#L176)

<a id="r101"></a>

### 101 · A　调试建台和预览要求玩家正看目标图

`rimagent_debug` `debug_build_comms`

即使绑定角色地图有效，只要与 Find.CurrentMap 不同就拒绝，连预览也需要玩家切图。

建议　按显式地图检查选址，确实依赖当前视图的执行另报限制。

[Actions/DebugActions.cs#L97–102](../../RimAgent/Source/Actions/DebugActions.cs#L97)

<a id="r102"></a>

### 102 · A　调试建台额外要求整块占地近乎全空

`rimagent_debug` `debug_build_comms`

在游戏原生覆盖及蓝图检查前，除特效和污渍外，格内任何对象都会触发 occupied cell，连电线、散落物和植物也包括在内。另要求交互格当前可站且可见。此项来自占地检查，与附近是否有供电网络无关。

建议　保留防覆盖检查，把可共存对象和临时交互障碍分别报告，交由 Agent 选择。

[Actions/DebugActions.cs#L124–141](../../RimAgent/Source/Actions/DebugActions.cs#L124)

<a id="r103"></a>

### 103 · C　电网与风机预览只看固定对象

`rimagent_debug` `debug_build_comms`

只检查游戏返回的单个最佳输电对象且要求属于玩家，风机只查 WindTurbine 定义。该信息不阻止建造，也不等于实际通电状态。只读预览还会报告是否接近玩家电网和遮挡风机。

建议　报告连接候选和可用功率，以风机组件或兼容适配器识别遮挡。

[Actions/DebugActions.cs#L143–161](../../RimAgent/Source/Actions/DebugActions.cs#L143)


## 跨模块检查（9）

<a id="r104"></a>

### 104 · A　部分非法数值被当作省略，转入自动操作

`build_room` `forbid_area` `unforbid_area` `prioritize`

使用 GetInt 或 GetNullableInt 的路径会对小数取整，无法解析的值退回默认值或空。若直接请求传来两条坏坐标，可能转成自动建房、按小人位置解禁或自动选工。严格整数校验的接口不在此列。

建议　区分没传、格式错和越界。写入参数错误时返回字段错误，不自动改目标。

[Core/JsonCodec.cs#L55–72](../../RimAgent/Source/Core/JsonCodec.cs#L55) · [Actions/BuildActions.cs#L66–75](../../RimAgent/Source/Actions/BuildActions.cs#L66) · [Actions/BuildActions.cs#L97–106](../../RimAgent/Source/Actions/BuildActions.cs#L97) · [Actions/ColonyActions.cs#L179–184](../../RimAgent/Source/Actions/ColonyActions.cs#L179) · [Actions/WorkActions.cs#L144–169](../../RimAgent/Source/Actions/WorkActions.cs#L144)

<a id="r105"></a>

### 105 · A　无目标危险技能可能把施法者自己判为误伤

`invoke_gizmo`

无需指定目标时以自己为中心。若技能命中危险分类，含中心的枚举又保护施法者本人，可能在原版派单前直接被挡。是否影响特定 Mod 技能需要实例验证。

建议　保留友伤保护，根据效果能否影响施法者和实际命中集合判断。

[Actions/AbilityActions.cs#L58–73](../../RimAgent/Source/Actions/AbilityActions.cs#L58) · [Actions/AbilityActions.cs#L147–167](../../RimAgent/Source/Actions/AbilityActions.cs#L147)

<a id="r106"></a>

### 106 · C　通用切换按钮与普通按钮的校验不同

`invoke_gizmo` `inspect_gizmos`

按索引执行时，标签核对可省略，有标签时允许子串。Command_Toggle 直接切换，不经过 Command_Action 额外的当前地图、模态窗口和委托检查。

建议　显示命令种类和可执行原因，统一目标与失效检查，明确区分执行路径。

[Actions/ColonyActions.cs#L80–131](../../RimAgent/Source/Actions/ColonyActions.cs#L80) · [Actions/InteractionActions.cs#L129–138](../../RimAgent/Source/Actions/InteractionActions.cs#L129)

<a id="r107"></a>

### 107 · A　顶级右键与子菜单传入不同的下令模式

`inspect_menu` `exec_menu` `inspect_dialog` `exec_dialog`

顶级调用 Chosen 时固定 colonistOrdering 为 false，子菜单取菜单自身的 givesColonistOrders。各 Mod 是否受影响尚未实测。

建议　按菜单原生上下文传参，不把该参数等同于是否排队。

[Actions/InteractionActions.cs#L173–181](../../RimAgent/Source/Actions/InteractionActions.cs#L173) · [Actions/InteractionActions.cs#L286–296](../../RimAgent/Source/Actions/InteractionActions.cs#L286)

<a id="r108"></a>

### 108 · D　永久禁用开发者模式也会禁用只读预览

`rimagent_debug` `debug_set_mode` `debug_build_comms`

RimWorld 永久禁用时，切换和建台都直接返回失败。预览与建造共用前置检查，普通状态仍能读。

建议　尊重玩家永久禁用选择。可把只读选址提取到普通查询中。

[Actions/DebugActions.cs#L28–31](../../RimAgent/Source/Actions/DebugActions.cs#L28) · [Actions/DebugActions.cs#L97–105](../../RimAgent/Source/Actions/DebugActions.cs#L97)

<a id="r109"></a>

### 109 · A　启动时丢弃未知桌面槽并补回指定槽位

加载配置会移除空槽及 kind 不是 antigravity、dsh、codex 的槽，大小写也会影响结果。为空则重建默认项，否则会补缺失的 DSH 和 Codex 并保存。面板不允许移除最后一项。

建议　保留未知项并显示不支持原因。初次初始化与用户主动移除分开处理。

[Core/AgentConfig.cs#L384–412](../../RimAgent/Source/Core/AgentConfig.cs#L384) · [Core/ModSettings.cs#L286–287](../../RimAgent/Source/Core/ModSettings.cs#L286) · [Core/ModSettings.cs#L346–352](../../RimAgent/Source/Core/ModSettings.cs#L346)

<a id="r110"></a>

### 110 · A　打开面板或刷新就可能改写启动路径

探测成功时替换失效路径或部分有效的旧脚本路径，DSH 还可能改进程名。未探测到安装且现有路径失效时清空。修改会自动保存到 RimAgent 自己的配置。

建议　分离探测结果和玩家路径，只有玩家采纳时才覆盖自定义条目。

[Core/ModSettings.cs#L70–78](../../RimAgent/Source/Core/ModSettings.cs#L70) · [Core/ModSettings.cs#L137–145](../../RimAgent/Source/Core/ModSettings.cs#L137) · [Core/AgentConfig.cs#L297–339](../../RimAgent/Source/Core/AgentConfig.cs#L297)

<a id="r111"></a>

### 111 · B　全局读档自启动默认开，单槽默认关

新安装默认槽位关闭。玩家启用某个槽位后，全局 AutoStartHarness 默认允许读档时联动，和玩家发言触发是两套规则。

建议　分别展示读档、消息唤醒和手动同步开关，说明当前会启动谁。

[Core/AgentConfig.cs#L141–147](../../RimAgent/Source/Core/AgentConfig.cs#L141) · [Core/ModSettings.cs#L129–135](../../RimAgent/Source/Core/ModSettings.cs#L129) · [Core/AgentConfig.cs#L421–464](../../RimAgent/Source/Core/AgentConfig.cs#L421)

<a id="r112"></a>

### 112 · A　设置分工忽略部分禁用项仍可报成功

`set_work`

请求里有无法执行的工种时逐项跳过。即使 updated 为 0，仍可能返回 ok=true，需检查 skippedDisabled。

建议　显式区分全部成功、部分成功与无变更，返回每项前后值。

[Actions/WorkActions.cs#L20–40](../../RimAgent/Source/Actions/WorkActions.cs#L20)


## 查询与地图（19）

<a id="r113"></a>

### 113 · A　查询和操作会跟随绑定小人的地图

有 MapHeld 就用它，否则回退到玩家正在看的地图。不能给同一 Agent 的每次请求指定 mapId。绑定失效时现场可能改变。建造等动作不要求绑定小人在场。

建议　允许显式指定地图，写入时核对预期地图并在回执里返回实际地图。

[Perception/ColonyQuery.cs#L21–35](../../RimAgent/Source/Perception/ColonyQuery.cs#L21) · [Perception/ColonyQuery.cs#L292–295](../../RimAgent/Source/Perception/ColonyQuery.cs#L292) · [Perception/MapScanner.cs#L20–25](../../RimAgent/Source/Perception/MapScanner.cs#L20) · [Actions/ActionRouter.cs#L25–29](../../RimAgent/Source/Actions/ActionRouter.cs#L25) · [Actions/ActionRouter.cs#L30–41](../../RimAgent/Source/Actions/ActionRouter.cs#L30)

<a id="r114"></a>

### 114 · C　总览只显示数量最高的 40 种资源

`get_colony` `list_pawns`

只取资源计数器中大于零的条目，以本地化标签为键。低库存资源容易消失，同名资源可能互相覆盖。

建议　保留 defName、总数和分页，明确区分零库存与没查到。

[Perception/ColonyQuery.cs#L25–36](../../RimAgent/Source/Perception/ColonyQuery.cs#L25)

<a id="r115"></a>

### 115 · C　总览混用地图和全世界统计

`get_colony` `list_pawns`

威胁与建设来自选中的地图，colonistCount 使用全世界已知殖民者列表，可含远行队、尸体和世界小人。列表没有像按 ID 查找那样单独深入各类容器。

建议　分别提供在场、存活、异地、容器和死亡统计，给每项标注口径。

[Perception/ColonyQuery.cs#L40–48](../../RimAgent/Source/Perception/ColonyQuery.cs#L40) · [Perception/ColonyQuery.cs#L94–102](../../RimAgent/Source/Perception/ColonyQuery.cs#L94) · [Domain/PawnResolver.cs#L212–257](../../RimAgent/Source/Domain/PawnResolver.cs#L212)

<a id="r116"></a>

### 116 · C　人物详情对不同绑定状态不一致

`get_colony` `list_pawns`

关闭详情时，已绑定小人仍展开，未绑定小人只给摘要。详情只列优先级大于零的工作，主武器和穿戴用名称，库存才给对象 ID。

建议　统一详细度参数，提供禁用原因和装备 ID。

[Perception/ColonyQuery.cs#L106–122](../../RimAgent/Source/Perception/ColonyQuery.cs#L106) · [Perception/ColonyQuery.cs#L184–239](../../RimAgent/Source/Perception/ColonyQuery.cs#L184) · [Perception/ColonyQuery.cs#L268–279](../../RimAgent/Source/Perception/ColonyQuery.cs#L268)

<a id="r117"></a>

### 117 · C　地图查询设统一上限却没有翻页

`rimagent_query`

多数查询默认为 40，限制在 1 至 100，按遍历顺序截取。返回的 count 通常是截取后的数量。power_nets 单独处理。

建议　加游标、总数和是否截断的标记，支持距离或风险排序。

[Perception/ColonyQuery.cs#L285–320](../../RimAgent/Source/Perception/ColonyQuery.cs#L285)

<a id="r118"></a>

### 118 · C　同一个 keyword 只传给部分查询

`rimagent_query`

矿脉、动物、可造武器、物品、研究会用关键词。威胁、工作台、蓝图、区域和电网分支不接收这个参数。

建议　按查询类型公布支持的筛选字段，避免静默忽略。

[Perception/ColonyQuery.cs#L299–318](../../RimAgent/Source/Perception/ColonyQuery.cs#L299)

<a id="r119"></a>

### 119 · C　矿脉按四邻接合并且只给四个样本

`deep_ores`

从地图坐标顺序遍历，先遇到的矿脉优先，同类斜对角不合并。一条矿脉只给前四个采样格。

建议　可请求指定矿脉的格子清单或按参考点排序。

[Perception/ColonyQuery.cs#L324–387](../../RimAgent/Source/Perception/ColonyQuery.cs#L324)

<a id="r120"></a>

### 120 · C　电网摘要和断电列表有固定口径

`power_nets`

按瞬时功率正负数发电和用电组件。断电列表只取玩家已生成、耗电为正且断电的前 30 栋。捕获功率和储能读取异常后仍保留初始值。

建议　返回组件清单、开关和供电原因，读取失败要与零值区分。

[Perception/ColonyQuery.cs#L390–451](../../RimAgent/Source/Perception/ColonyQuery.cs#L390)

<a id="r121"></a>

### 121 · C　威胁列表与警报的统计对象不同

`threats`

只扫已生成的敌对 Pawn，排除死亡、殖民地囚犯、己方与非敌对阵营。总览和事件再排除倒地者，threats 列表仍可含倒地者。敌对建筑不在这个集合里。

建议　暴露阵营、敌意、倒地和目标种类，统一摘要与列表的过滤选项。

[Perception/ColonyQuery.cs#L15–17](../../RimAgent/Source/Perception/ColonyQuery.cs#L15) · [Perception/ColonyQuery.cs#L47–48](../../RimAgent/Source/Perception/ColonyQuery.cs#L47) · [Perception/ColonyQuery.cs#L454–474](../../RimAgent/Source/Perception/ColonyQuery.cs#L454) · [Domain/ColonySession.cs#L160–172](../../RimAgent/Source/Domain/ColonySession.cs#L160)

<a id="r122"></a>

### 122 · C　动物与物品查询各有固定对象范围

`animals` `items`

动物仅含当前地图已生成且活着的动物。物品仅来自 HaulableEver 分组内已生成的物体，不能凭这份清单判定背包、容器或其他地图没有物资。

建议　允许按所在地和持有者查询，回报覆盖范围。

[Perception/ColonyQuery.cs#L477–499](../../RimAgent/Source/Perception/ColonyQuery.cs#L477) · [Perception/ColonyQuery.cs#L653–676](../../RimAgent/Source/Perception/ColonyQuery.cs#L653)

<a id="r123"></a>

### 123 · C　每个工作台只显示前 12 张生产单

`workbenches`

仅查玩家已生成的 Building_WorkTable。即便查询 limit 更大，也只枚举每台前 12 个索引，后续单据难核对。

建议　提供账单总数和单台分页，写入时优先使用稳定 ID。

[Perception/ColonyQuery.cs#L502–540](../../RimAgent/Source/Perception/ColonyQuery.cs#L502)

<a id="r124"></a>

### 124 · C　武器配方只挑一个工作台类型

`craftable_weapons`

只列当前可用、主产物为武器的配方。能找到已建的适用台就取第一个，否则只报首个适用类型。

建议　返回全部可用台和缺少条件，别让单一结果代替选择。

[Perception/ColonyQuery.cs#L543–581](../../RimAgent/Source/Perception/ColonyQuery.cs#L543)

<a id="r125"></a>

### 125 · C　框架与蓝图共享上限且框架优先

`blueprints`

先收集 BuildingFrame，再收集 Blueprint。框架填满上限后可完全看不到蓝图。缺料计算异常被忽略。

建议　按类型筛选、分页，缺料未知单列。

[Perception/ColonyQuery.cs#L584–619](../../RimAgent/Source/Perception/ColonyQuery.cs#L584)

<a id="r126"></a>

### 126 · C　区域查询只给外框和格数

`zones`

空区域被跳过。非矩形区域的凹陷、洞和分散格无法从边界与总数复原。种植作物字段优先填本地化名字。

建议　让调用方取格子或压缩行段，作物同时给 defName。

[Perception/ColonyQuery.cs#L622–650](../../RimAgent/Source/Perception/ColonyQuery.cs#L622)

<a id="r127"></a>

### 127 · C　研究查询隐藏未解锁和已完成项目

`research`

候选跳过已完成与当前不能开始的研究，availableCount 只统计本页。难以倒推前置科研或科技蓝图缺口。

建议　支持查全图谱、前置条件和阻塞原因。

[Perception/ColonyQuery.cs#L679–711](../../RimAgent/Source/Perception/ColonyQuery.cs#L679)

<a id="r128"></a>

### 128 · B　扫描中心缺省时由基地启发式补齐

`rimagent_scan_map`

优先使用绑定小人的位置，否则取己方床和工作台的平均坐标，再退到首名自由殖民者或地图中心。只传一个轴也会补另一个轴。

建议　保留快捷方式，并回报中心的选择依据。

[Perception/MapScanner.cs#L27–34](../../RimAgent/Source/Perception/MapScanner.cs#L27) · [Perception/ColonyQuery.cs#L715–732](../../RimAgent/Source/Perception/ColonyQuery.cs#L715)

<a id="r129"></a>

### 129 · C　扫描半径固定在 4 至 25 且跳过边缘

`rimagent_scan_map`

即使中心在边界，结果仍从 1 到尺寸减 2。最外一圈无法通过此扫描查看。

建议　覆盖合法边界，允许小范围精查和分块读取。

[Perception/MapScanner.cs#L35–40](../../RimAgent/Source/Perception/MapScanner.cs#L35)

<a id="r130"></a>

### 130 · C　地图扫描隐藏电缆并截断附近建筑

`rimagent_scan_map`

按高度层或 defName 包含 Conduit 过滤。附近列表仅前 40 座玩家建筑，另排除墙和非工作台的不可通行建筑。电线规划看不见已有线。

建议　开放电网、墙体、阵营和障碍物图层，支持分页。

[Perception/MapScanner.cs#L12–18](../../RimAgent/Source/Perception/MapScanner.cs#L12) · [Perception/MapScanner.cs#L57–73](../../RimAgent/Source/Perception/MapScanner.cs#L57) · [Perception/MapScanner.cs#L110–119](../../RimAgent/Source/Perception/MapScanner.cs#L110)

<a id="r131"></a>

### 131 · C　地图字符会把近似判断画成确定结果

`rimagent_scan_map`

支撑屋顶的建筑会画成墙。没有 Light 地形承载就标为水或不可建，其余空格画成可建。没有结合具体建筑、雾区或完整占用检查。

建议　把图例改为地形提示，单独提供按建筑的放置预检。

[Perception/MapScanner.cs#L86–99](../../RimAgent/Source/Perception/MapScanner.cs#L86) · [Perception/MapScanner.cs#L103–129](../../RimAgent/Source/Perception/MapScanner.cs#L103)


## 事件与记忆（11）

<a id="r132"></a>

### 132 · C　暂停时跳过监测，全局只看当前地图

每约两秒才跑一次监测。暂停或无当前地图时直接返回，威胁、待建和生产单按玩家当前地图统计，可能与 Agent 所在地图不同。

建议　提供按地图订阅和立即取样，事件附 mapId 与观测时间。

[Core/Bootstrap.cs#L223–246](../../RimAgent/Source/Core/Bootstrap.cs#L223) · [Domain/ColonySession.cs#L77–97](../../RimAgent/Source/Domain/ColonySession.cs#L77) · [Domain/ColonySession.cs#L131–135](../../RimAgent/Source/Domain/ColonySession.cs#L131)

<a id="r133"></a>

### 133 · C　敌情只在从零到有和归零时通知

首次采样或切图先记基线。已有敌人时再增援不会触发 threat_spotted。清除文案由未倒地敌对 Pawn 数归零触发。

建议　附基线和增减目标 ID，提供原始数量及观察范围。

[Domain/ColonySession.cs#L99–115](../../RimAgent/Source/Domain/ColonySession.cs#L99) · [Domain/ColonySession.cs#L160–172](../../RimAgent/Source/Domain/ColonySession.cs#L160)

<a id="r134"></a>

### 134 · C　用计数下降推断完工和生产完成

玩家蓝图与框架全部清零才发 construction_done。未暂停生产单用剩余次数或每单 1 计数，总数减少就发 crafting_done。撤销、暂停也可能触发。

建议　改为数量变化事件，另发带对象 ID 的完工或取消结果。

[Domain/ColonySession.cs#L116–122](../../RimAgent/Source/Domain/ColonySession.cs#L116) · [Domain/ColonySession.cs#L175–201](../../RimAgent/Source/Domain/ColonySession.cs#L175)

<a id="r135"></a>

### 135 · C　巡检间隔写死，两个配置没有接入

心跳可关，但周期固定 90 秒。HeartbeatSec 与 EventCooldownSec 在当前核心中只见定义，改值不控制这些通知。

建议　接通配置或明确废弃，返回实际订阅参数。

[Domain/ColonySession.cs#L124–128](../../RimAgent/Source/Domain/ColonySession.cs#L124) · [Core/AgentConfig.cs#L20–21](../../RimAgent/Source/Core/AgentConfig.cs#L20) · [Core/AgentConfig.cs#L142–143](../../RimAgent/Source/Core/AgentConfig.cs#L142)

<a id="r136"></a>

### 136 · C　伤情、饥饿和心情预警写死阈值

首次采样只建基线。健康低于 75% 冷却 120 秒，心情低于 25% 或饥饿值低于 15% 各冷却 180 秒。位置按状态字符串变化通知。

建议　按需订阅原始变化和阈值，允许分别设置冷却。

[Domain/AgentClient.cs#L76–118](../../RimAgent/Source/Domain/AgentClient.cs#L76) · [Domain/AgentClient.cs#L129–143](../../RimAgent/Source/Domain/AgentClient.cs#L129)

<a id="r137"></a>

### 137 · A　换绑后沿用旧小人的事件基线

同一 AgentClient 改绑只更新档案，观察器未按 pawn ID 重建。上次观察到死亡，换到活人后有机会误报复活，状态冷却也可能沿用。

建议　换绑时重建观察器或按人存放状态。用死亡后切人的场景复现。

[Domain/AgentClient.cs#L23–32](../../RimAgent/Source/Domain/AgentClient.cs#L23) · [Domain/AgentClient.cs#L83–104](../../RimAgent/Source/Domain/AgentClient.cs#L83) · [Domain/AgentClient.cs#L129–143](../../RimAgent/Source/Domain/AgentClient.cs#L129) · [Domain/AgentRegistry.cs#L111–143](../../RimAgent/Source/Domain/AgentRegistry.cs#L111)

<a id="r138"></a>

### 138 · C　固定三种工作名和时间判断空闲

无工作或 Wait_Wander、GotoWander、Wait 被视为空闲，排除征召和不能行动。持续 25 秒才触发，冷却默认 90 秒，至少 30 秒。

建议　同时提供当前工作和持续时长，由订阅方定义空闲。

[Domain/AgentClient.cs#L155–187](../../RimAgent/Source/Domain/AgentClient.cs#L155) · [Core/AgentConfig.cs#L20](../../RimAgent/Source/Core/AgentConfig.cs#L20)

<a id="r139"></a>

### 139 · C　重要来信只认四个定义

只把 ThreatBig、ThreatSmall 标成紧急，NegativeEvent、Death 标为高。其他自定义红信会按普通通知发出。无当前地图或标题为空则跳过。

建议　同时传游戏原始等级、定义和来源，给订阅者配置映射。

[Events/LetterInterceptor.cs#L23–52](../../RimAgent/Source/Events/LetterInterceptor.cs#L23)

<a id="r140"></a>

### 140 · C　来信正文最多保留 260 字符

只从 ChoiceLetter 提取正文，清理标签与空白并截断。事件数据只含定义和标题，不能靠它取回未截断原文。

建议　提供信件 ID、截断标志和按需读取全文。

[Events/LetterInterceptor.cs#L44–67](../../RimAgent/Source/Events/LetterInterceptor.cs#L44)

<a id="r141"></a>

### 141 · C　两群共用最近 400 条聊天窗口

`rimagent_memory`

聊天和事件各自最多缓存 400 条，先取尾部再按房间筛选。心跳占用内存位置但不写入事件文件，旧消息未必能从工具翻到。

建议　提供按房间和时间翻页，避免把缓存窗口说成完整历史。

[Memory/MemoryStore.cs#L58–78](../../RimAgent/Source/Memory/MemoryStore.cs#L58) · [Memory/MemoryStore.cs#L110–120](../../RimAgent/Source/Memory/MemoryStore.cs#L110) · [Memory/MemoryStore.cs#L154–166](../../RimAgent/Source/Memory/MemoryStore.cs#L154) · [Memory/MemoryStore.cs#L170–225](../../RimAgent/Source/Memory/MemoryStore.cs#L170)

<a id="r142"></a>

### 142 · B　同一世界的存档分支共享历史与绑定

`rimagent_memory`

用持续随机值和种子计算 colonyId，记忆目录与配置都以它为键。相同世界的分支若保留这两个值，就会读到另一条进度的历史。独立的 sessionId 仅区分实时会话。

建议　显式标注世界、分支和会话，允许克隆时选择是否继承历史。

[Domain/ColonySession.cs#L138–157](../../RimAgent/Source/Domain/ColonySession.cs#L138) · [Memory/MemoryStore.cs#L64–76](../../RimAgent/Source/Memory/MemoryStore.cs#L64) · [Core/AgentConfig.cs#L212–233](../../RimAgent/Source/Core/AgentConfig.cs#L212)


## 聊天与界面（15）

<a id="r143"></a>

### 143 · B　房间缺省与无效值会静默改变去向

`rimagent_say` `say`

只认两个房间及固定别名。Agent 省略房间沿用最近房间，首次回退到大群。显式填错会退到小群。all 在记忆查询与发言中的含义不同。REST 玩家消息省略房间时还会根据有无点名在小群与大群之间选择。

建议　明确区分省略与错误，返回最终房间及来源。

[Domain/ChatRoomService.cs#L70–94](../../RimAgent/Source/Domain/ChatRoomService.cs#L70) · [Domain/ChatRoomService.cs#L363–364](../../RimAgent/Source/Domain/ChatRoomService.cs#L363) · [Domain/ChatRoomService.cs#L510–515](../../RimAgent/Source/Domain/ChatRoomService.cs#L510) · [Core/Bootstrap.cs#L249–269](../../RimAgent/Source/Core/Bootstrap.cs#L249)

<a id="r144"></a>

### 144 · A　正文里的 @ 会叠加到显式收件人

`rimagent_say` `say`

传了 mentions 或 targetAgentId 仍会扫描全文。引用内容中的 @所有人 等固定中英文别名也能扩大投递范围，保留词优先于同名 Agent。

建议　显式收件人优先，提供关闭正文解析和只预览收件人的选项。

[Domain/ChatRoomService.cs#L46](../../RimAgent/Source/Domain/ChatRoomService.cs#L46) · [Domain/ChatRoomService.cs#L186–215](../../RimAgent/Source/Domain/ChatRoomService.cs#L186) · [Domain/ChatRoomService.cs#L231–260](../../RimAgent/Source/Domain/ChatRoomService.cs#L231) · [Actions/SocialActions.cs#L17–25](../../RimAgent/Source/Actions/SocialActions.cs#L17)

<a id="r145"></a>

### 145 · B　不唯一的点名按顺序替选对象

`rimagent_say` `say`

先按 Agent ID，再从角色别名、角色资料和小人名解析。别名偏向在线对象，显示名允许双向前缀，普通小人允许包含匹配，均可能取首个命中。

建议　用稳定 ID 直达，模糊匹配返回候选。

[Domain/ChatRoomService.cs#L280–342](../../RimAgent/Source/Domain/ChatRoomService.cs#L280) · [Domain/AgentRegistry.cs#L355–371](../../RimAgent/Source/Domain/AgentRegistry.cs#L355)

<a id="r146"></a>

### 146 · A　点名失败可能扩大为全群事件

`rimagent_say` `say`

没有解析出有效目标的普通玩家消息会通知全部 Agent。Agent 消息没有已识别的定向对象时也向同伴广播。只点玩家或普通小人时又可能抑制同伴通知。

建议　区分无点名与点名失败，返回无法解析的目标和实际通知对象。

[Domain/ChatRoomService.cs#L387–406](../../RimAgent/Source/Domain/ChatRoomService.cs#L387) · [Domain/ChatRoomService.cs#L615–644](../../RimAgent/Source/Domain/ChatRoomService.cs#L615)

<a id="r147"></a>

### 147 · A　收到群聊会改变下一次默认回复房间

`rimagent_say` `say`

广播会更新多名接收者的 LastAgentRoom。另一群消息插入后，省略 room 的回复可能跟错对话。

建议　按原消息 ID 回复，保留原始房间并显式返回路由。

[Domain/ChatRoomService.cs#L407–420](../../RimAgent/Source/Domain/ChatRoomService.cs#L407) · [Domain/ChatRoomService.cs#L510–516](../../RimAgent/Source/Domain/ChatRoomService.cs#L510) · [Domain/ChatRoomService.cs#L640–645](../../RimAgent/Source/Domain/ChatRoomService.cs#L640)

<a id="r148"></a>

### 148 · C　普通小人只在当前地图大群中可点名

`rimagent_say` `say`

普通候选来自玩家当前地图上的未绑定、未死亡自由殖民者，小群不加入这些候选。远行队和其他地图的普通小人不出现在此入口。

建议　显示目标所在地和可达性，区分没找到与当前无法派发。

[Domain/ChatRoomService.cs#L126–179](../../RimAgent/Source/Domain/ChatRoomService.cs#L126) · [Domain/ChatRoomService.cs#L217–225](../../RimAgent/Source/Domain/ChatRoomService.cs#L217)

<a id="r149"></a>

### 149 · A　大群文字可能自动触发 RimTalk 对话

`rimagent_say` `say`

非 RimTalk 来源的玩家大群消息点普通小人时逐个派发，未点 Agent 或全体时可作公告。绑定 Agent 在大群点普通小人也会发起对话。可能额外触发模型调用。

建议　把群内发言和请求 NPC 回复做成独立动作，回报派发结果。

[Domain/ChatRoomService.cs#L446–485](../../RimAgent/Source/Domain/ChatRoomService.cs#L446) · [Domain/ChatRoomService.cs#L580–599](../../RimAgent/Source/Domain/ChatRoomService.cs#L580)

<a id="r150"></a>

### 150 · B　多目标聊天只取第一人做气泡元数据

`rimagent_say` `say`

优先取首名普通小人，再取首名 Agent。大群默认尝试显示和写入 RimTalk 叠层，小群由全局开关控制。没有每条消息独立的显示方式。

建议　支持显式主要对象及单条气泡选项，完整保留实际收件人。

[Domain/ChatRoomService.cs#L527–575](../../RimAgent/Source/Domain/ChatRoomService.cs#L527) · [Core/AgentConfig.cs#L145–147](../../RimAgent/Source/Core/AgentConfig.cs#L145)

<a id="r151"></a>

### 151 · A　绑定即接管 RimTalk 对话，未核对在线

直接对绑定小人说话会路由到小群并阻止原生模型。说话方或接收者已绑定时也会阻止相应 RimTalk 请求。离线绑定仍可能导致无人回复。

建议　保留防重复，明确区分接管中、离线和降级策略，交给玩家设置。

[Events/RimTalkBridge.cs#L37–80](../../RimAgent/Source/Events/RimTalkBridge.cs#L37) · [Events/RimTalkBridge.cs#L102–116](../../RimAgent/Source/Events/RimTalkBridge.cs#L102)

<a id="r152"></a>

### 152 · A　仅凭同名即可丢弃普通小人发言

先用说话人名字跨地图找人，再检查是否绑定。名字命中任意客户端的 ID、显示名、备用名或角色 ID 也被排除，可能误伤同名小人。

建议　优先按日志来源和真实 Pawn ID 去重，重名只标注歧义。

[Domain/ChatRoomService.cs#L737–753](../../RimAgent/Source/Domain/ChatRoomService.cs#L737) · [Domain/ChatRoomService.cs#L778–790](../../RimAgent/Source/Domain/ChatRoomService.cs#L778)

<a id="r153"></a>

### 153 · C　普通小人发言只写入大群记忆

从 RimTalk 收到的普通发言写作 colonist 记录，目标名进入 mentions，此处没发对应的实时 agent_chat。

建议　增加可订阅的普通小人发言事件，允许选择是否唤醒。

[Domain/ChatRoomService.cs#L737–775](../../RimAgent/Source/Domain/ChatRoomService.cs#L737)

<a id="r154"></a>

### 154 · C　日志去重达到上限后整批清空

自身日志 ID 超过 512、即时摄取日志 ID 超过 1024 时清空对应集合。旧记录若再被扫描，可能失去去重信息。

建议　按 ID 和时间淘汰最早记录，验证重载与长局重复。

[Domain/ChatRoomService.cs#L96–106](../../RimAgent/Source/Domain/ChatRoomService.cs#L96) · [Domain/ChatRoomService.cs#L693–730](../../RimAgent/Source/Domain/ChatRoomService.cs#L693)

<a id="r155"></a>

### 155 · B　默认接管 RimTalk 的窗口和聊天入口

统一界面默认开启。隐藏原叠层相关入口，原生对话窗口改为打开 RimAgent，绑定目标预填小群，普通目标或公告进入大群。

建议　保留玩家开关，区分只同步聊天与替换窗口。

[Core/AgentConfig.cs#L145–147](../../RimAgent/Source/Core/AgentConfig.cs#L145) · [Events/RimTalkBridge.cs#L149–196](../../RimAgent/Source/Events/RimTalkBridge.cs#L149) · [Events/RimTalkBridge.cs#L222–235](../../RimAgent/Source/Events/RimTalkBridge.cs#L222) · [UI/ChatRoomWindow.cs#L138–165](../../RimAgent/Source/UI/ChatRoomWindow.cs#L138)

<a id="r156"></a>

### 156 · A　读档时自动开窗且当前群自动已读

非测试模式每次新会话主动打开聊天窗。打开、切群和窗口显示过程中会标记当前群已读，不依赖玩家是否读到末尾。

建议　增加记住关闭状态和显式已读策略，避免自动开窗吞掉提醒。

[UI/ChatLauncherHud.cs#L39–54](../../RimAgent/Source/UI/ChatLauncherHud.cs#L39) · [UI/ChatRoomWindow.cs#L199–210](../../RimAgent/Source/UI/ChatRoomWindow.cs#L199) · [UI/ChatRoomWindow.cs#L280–305](../../RimAgent/Source/UI/ChatRoomWindow.cs#L280)

<a id="r157"></a>

### 157 · C　聊天窗口将历史和点名候选截短

当前群只取最近 120 条。点名候选按成员原顺序显示前 6 个，剩余对象需要继续输入过滤。

建议　给历史和候选提供翻页或滚动，保留快速搜索。

[UI/ChatRoomWindow.cs#L750–757](../../RimAgent/Source/UI/ChatRoomWindow.cs#L750) · [UI/ChatRoomWindow.cs#L1196–1254](../../RimAgent/Source/UI/ChatRoomWindow.cs#L1196)


## 角色与绑定（16）

<a id="r158"></a>

### 158 · D　绑定限制玩家人形，身体动作限制可行动

`bind_pawn`

绑定判断要求玩家阵营与 Humanlike，不等于所有场景都校验自由殖民者。CanActOnMap 还要求活着、已生成、有地图、没倒地和精神失常。

建议　保留控制权边界，给查询、菜单和身体动作分别标明需要的状态。

[Domain/AgentRegistry.cs#L94–101](../../RimAgent/Source/Domain/AgentRegistry.cs#L94) · [Domain/PawnResolver.cs#L22–36](../../RimAgent/Source/Domain/PawnResolver.cs#L22) · [Domain/PawnResolver.cs#L123–124](../../RimAgent/Source/Domain/PawnResolver.cs#L123)

<a id="r159"></a>

### 159 · B　姓名绑定未消歧就写入真实 ID

`bind_pawn`

显式绑定可按姓名跨地图查找，重名取先遇到者。没有精确匹配时部分路径会退到首个包含匹配。旧档仅有备用名时还能回填并保存 ID。已有 ID 的常规恢复不会转找同名者。

建议　名称只做搜索，多个命中时返回候选。绑定由 Agent 或玩家指定 ID。

[Domain/PawnResolver.cs#L44–69](../../RimAgent/Source/Domain/PawnResolver.cs#L44) · [Domain/PawnResolver.cs#L260–271](../../RimAgent/Source/Domain/PawnResolver.cs#L260) · [Domain/PawnResolver.cs#L333–400](../../RimAgent/Source/Domain/PawnResolver.cs#L333) · [Domain/AgentRegistry.cs#L84–91](../../RimAgent/Source/Domain/AgentRegistry.cs#L84)

<a id="r160"></a>

### 160 · B　单角色默认归 default，多角色按预设分配

`bind_pawn`

只有一个角色定义时默认目标固定 default。多个时优先 preferredAgentId 和角色 ID。启用的桌面槽还会按 ID 或偏好平台参与配对。

建议　列出匹配依据，允许玩家显式分配，避免同人重复代理。

[Core/CharacterModRegistry.cs#L318–365](../../RimAgent/Source/Core/CharacterModRegistry.cs#L318) · [Domain/AgentRegistry.cs#L220–242](../../RimAgent/Source/Domain/AgentRegistry.cs#L220)

<a id="r161"></a>

### 161 · B　角色自动绑定按种族取最先命中的小人

`bind_pawn`

非手动槽位按既定查找顺序挑人，可能选到异地、容器或最后的死亡候选。找不到时可能记下角色默认名。手动绑定和手动解绑可阻止自动改绑。

建议　将候选及生命状态交给调用方，允许关闭自动绑定。

[Domain/AgentRegistry.cs#L246–313](../../RimAgent/Source/Domain/AgentRegistry.cs#L246) · [Domain/PawnResolver.cs#L131–209](../../RimAgent/Source/Domain/PawnResolver.cs#L131) · [Domain/ColonySession.cs#L89–93](../../RimAgent/Source/Domain/ColonySession.cs#L89)

<a id="r162"></a>

### 162 · B　新到达的角色可替换已存在的自动绑定

`bind_pawn`

扩展调用 NotifyCharacterPawnSpawned 时，只要槽位未被手动固定，就按新 Pawn 直接更新绑定。没有先保留现有活人绑定，也没有走常规切人的伤势处理路径。

建议　先报告冲突，统一走可审计的换绑流程。

[Core/CharacterModRegistry.cs#L369–379](../../RimAgent/Source/Core/CharacterModRegistry.cs#L369) · [Domain/AgentRegistry.cs#L316–344](../../RimAgent/Source/Domain/AgentRegistry.cs#L316)

<a id="r163"></a>

### 163 · B　多个代理同绑时只挑一个代表

`bind_pawn`

没有独占校验。FindByPawn 优先取首个在线者，其次倾向角色同名 ID。在线按有流连接或 120 秒内有活动判断。

建议　返回全部绑定和最近活动，让消息发送方指定接收者。

[Domain/AgentRegistry.cs#L355–373](../../RimAgent/Source/Domain/AgentRegistry.cs#L355) · [Domain/AgentPresence.cs#L12–18](../../RimAgent/Source/Domain/AgentPresence.cs#L12)

<a id="r164"></a>

### 164 · B　换绑会重写显示名和角色元数据

`bind_pawn`

手动绑定预设角色且未给显示名或颜色时会覆盖原样式。普通小人也可能继承名字。解绑清除角色标识并标记为手动，影响之后的自动匹配。

建议　拆开控制关系和展示资料，明确提供保留样式与恢复自动配对选项。

[Domain/AgentRegistry.cs#L111–135](../../RimAgent/Source/Domain/AgentRegistry.cs#L111) · [Domain/AgentRegistry.cs#L171–178](../../RimAgent/Source/Domain/AgentRegistry.cs#L171) · [Domain/AgentRegistry.cs#L186–206](../../RimAgent/Source/Domain/AgentRegistry.cs#L186)

<a id="r165"></a>

### 165 · B　用文本相等推断人设是否随机生成

有角色预设时，空白或被识别为原生随机人格的内容可被预设覆盖。旧档若手写文字恰与内置文本相同，缺少手动保存标记时可能误判。

建议　持久化显式来源和优先级，避免用正文猜选择。

[Core/PawnPersona.cs#L31–53](../../RimAgent/Source/Core/PawnPersona.cs#L31) · [Core/AgentConfig.cs#L239–259](../../RimAgent/Source/Core/AgentConfig.cs#L239)

<a id="r166"></a>

### 166 · D　角色规范强制覆盖姓名、性别、特性与基因

匹配注册角色的小人会被设为女性、Beauty 2、规范名称，Biotech 下切到统一异种。注册种族基础生命改为 1，寿命至少 999999。生成和部分旧档同步时都会执行。

建议　这些是项目明确的人设规范，范围限角色扩展。可由角色包声明，避免无意覆盖玩家改名。

[Core/CharacterPawnNormPatch.cs#L33–76](../../RimAgent/Source/Core/CharacterPawnNormPatch.cs#L33) · [Domain/AgentRegistry.cs#L252–257](../../RimAgent/Source/Domain/AgentRegistry.cs#L252) · [Core/CharacterModRegistry.cs#L223–235](../../RimAgent/Source/Core/CharacterModRegistry.cs#L223)

<a id="r167"></a>

### 167 · A　注册角色肤色强制覆盖为纯白

匹配角色且有 story 就写 skinColorOverride。外观同步也调用此逻辑，玩家和第三方配色会被顶回。

建议　把贴图防染色设为角色包可选功能，避免改写小人自身肤色。

[Core/CharacterPawnNormPatch.cs#L78–83](../../RimAgent/Source/Core/CharacterPawnNormPatch.cs#L78) · [Domain/AgentRegistry.cs#L252–257](../../RimAgent/Source/Domain/AgentRegistry.cs#L252)

<a id="r168"></a>

### 168 · B　抽象角色模板固定年龄、外观与生成参数

模板固定 18 岁，头饰初始概率为零，衣物预算 400 至 800，成瘾概率为零，初始抵抗和意志有固定区间。统一异种定义还指定光头、无须和不老。只影响采用这些定义的角色。

建议　保留模板但允许扩展覆盖，由角色包负责个性，不作为通用动作限制。

[RimAgent/Defs/AI_CharacterBase.xml#L5–38](../../RimAgent/Defs/AI_CharacterBase.xml#L5)

<a id="r169"></a>

### 169 · B　绑定默认触发 30 倍生命和成组倍率

倍率默认开启，生命 30 倍，其余初始为 1。生命范围 0.1 至 500，移速和攻速最高 20，承伤 0.01 至 10，其他常用项最高 100。扩展可选择解绑后仍保留。

建议　这是玩家可配置的玩法规则。查询时返回当前数值、来源和开关。

[Core/AgentConfig.cs#L56–83](../../RimAgent/Source/Core/AgentConfig.cs#L56) · [Core/AgentConfig.cs#L115–128](../../RimAgent/Source/Core/AgentConfig.cs#L115) · [Core/AgentPawnStats.cs#L89–102](../../RimAgent/Source/Core/AgentPawnStats.cs#L89)

<a id="r170"></a>

### 170 · A　降低生命倍率或解除绑定会实际改伤势

提交下降的倍率，或切走后失去大于 1 的加成，会按比例缩放特定伤口的 Severity，最低 0.01。倍率回升不会反向恢复。这是保护降倍率时存活的有意副作用。

建议　保留保护目的，把变更前后数值放进换绑预检和回执。不要直接删掉防猝死逻辑。

[Core/AgentPawnStats.cs#L161–205](../../RimAgent/Source/Core/AgentPawnStats.cs#L161) · [Core/AgentPawnStats.cs#L223–235](../../RimAgent/Source/Core/AgentPawnStats.cs#L223) · [Domain/AgentRegistry.cs#L137–139](../../RimAgent/Source/Domain/AgentRegistry.cs#L137) · [Domain/AgentRegistry.cs#L178–182](../../RimAgent/Source/Domain/AgentRegistry.cs#L178)

<a id="r171"></a>

### 171 · C　多种能力固定共用同一倍率

攻速同时影响近战冷却、远程冷却、瞄准时间，恢复和免疫也联动。输出倍率作用于近战数值和可识别射手的投射物。

建议　返回实际影响的属性清单，按玩家需求分别配置。

[Core/AgentPawnStats.cs#L32–43](../../RimAgent/Source/Core/AgentPawnStats.cs#L32) · [Core/AgentPawnStats.cs#L305–316](../../RimAgent/Source/Core/AgentPawnStats.cs#L305)

<a id="r172"></a>

### 172 · A　读档时按布料颜色猜测旧衣染色

只有挂载此兼容组件的物品会执行。颜色接近布料默认色时停用染色并保留待染请求，无法辨别玩家是否主动染成该颜色。核心单独安装未挂此组件。

建议　按版本和迁移记录执行，避免单凭颜色改动玩家衣物。

[Core/CompLegacyClothTint.cs#L9–22](../../RimAgent/Source/Core/CompLegacyClothTint.cs#L9)

<a id="r173"></a>

### 173 · B　角色提示词导出按同一目标键覆盖

角色遍历中按目标 Agent ID 写入字典，多人指向同一目标时后写者覆盖。文件同步保护非受管改动，但输出内容仍取决于遍历顺序。

建议　发生冲突时列出候选，按绑定关系选择导出对象。

[Core/CharacterModRegistry.cs#L403–437](../../RimAgent/Source/Core/CharacterModRegistry.cs#L403) · [Core/CharacterModRegistry.cs#L459–475](../../RimAgent/Source/Core/CharacterModRegistry.cs#L459)


## 桌面与协议（37）

<a id="r174"></a>

### 174 · A　全局触发会同步所有已启用槽位

自动读档和 HTTP 手动同步都枚举所有已启用槽位，发出同步事件并尝试拉起桌面程序。HTTP 入口没有单槽目标，界面另有单槽触发。

建议　为同步接口提供明确的槽位选择，区分仅上报状态、唤醒和拉起桌面。

[Harness/HarnessManager.cs#L294–317](../../RimAgent/Source/Harness/HarnessManager.cs#L294) · [Transport/HttpServer.cs#L702–706](../../RimAgent/Source/Transport/HttpServer.cs#L702)

<a id="r175"></a>

### 175 · A　关闭读档自启仍可能被玩家发言唤醒

只要槽位已启用且收到匹配的 player_chat，Codex 桥仍可排队并请求唤醒桌面，已运行的 DSH 或 Antigravity 辅助程序也可新开或续接会话。AutoStartHarness 只挡部分自动事件。

建议　由玩家分开控制读档自启、聊天唤醒和后台监听，明确关掉各项的效果。尊重玩家的唤醒设置。

[Harness/CodexDesktopBridge.cs#L433–456](../../RimAgent/Source/Harness/CodexDesktopBridge.cs#L433) · [Harness/CodexDesktopBridge.cs#L664–676](../../RimAgent/Source/Harness/CodexDesktopBridge.cs#L664) · [RimAgentMCP/dsh-autoconnect.mjs#L319–337](../../RimAgentMCP/dsh-autoconnect.mjs#L319) · [RimAgentMCP/auto-connect.ps1#L326–353](../../RimAgentMCP/auto-connect.ps1#L326)

<a id="r176"></a>

### 176 · A　伙伴点名和殖民地大事不触发桌面唤醒

三端唤醒只看 player_chat 和指定同步事件。agent_chat、威胁、人设更新等可发给正在监听的客户端，但不会单独唤醒闲置桌面会话。

建议　公布可订阅事件和来源，按槽位选择唤醒类型，保留自回声过滤。

[Harness/CodexDesktopBridge.cs#L439–449](../../RimAgent/Source/Harness/CodexDesktopBridge.cs#L439) · [RimAgentMCP/dsh-autoconnect.mjs#L15–21](../../RimAgentMCP/dsh-autoconnect.mjs#L15) · [RimAgentMCP/auto-connect.ps1#L345–354](../../RimAgentMCP/auto-connect.ps1#L345)

<a id="r177"></a>

### 177 · A　三端按固定冷却窗口跳过唤醒

聊天使用 3 秒间隔，其他触发多为 20 秒，计时起点各端不同。Codex 与 DSH 还会跳过正在处理中的同步。跳过的是唤醒请求，聊天记录仍可查。

建议　按事件编号合并重复请求，保留窗口内新事件并在空闲后检查。

[Harness/CodexDesktopBridge.cs#L450–455](../../RimAgent/Source/Harness/CodexDesktopBridge.cs#L450) · [Harness/CodexDesktopBridge.cs#L477–499](../../RimAgent/Source/Harness/CodexDesktopBridge.cs#L477) · [RimAgentMCP/dsh-autoconnect.mjs#L218–230](../../RimAgentMCP/dsh-autoconnect.mjs#L218) · [RimAgentMCP/auto-connect.ps1#L271–285](../../RimAgentMCP/auto-connect.ps1#L271)

<a id="r178"></a>

### 178 · A　Codex 用最近活跃推断无需提醒

有活动流或最近 25 秒有 Agent 活动时，聊天和重试不再触发桌面唤醒。提示入队后 25 秒内的玩家发言也不再触发。普通 MCP 查询同样会刷新活动时间。

建议　依据可验证的监听或已读进度判断，单次查询不等同于持续监听。

[Harness/CodexDesktopBridge.cs#L450–455](../../RimAgent/Source/Harness/CodexDesktopBridge.cs#L450) · [Harness/CodexDesktopBridge.cs#L495–497](../../RimAgent/Source/Harness/CodexDesktopBridge.cs#L495) · [Transport/McpHttpHandler.cs#L303–307](../../RimAgent/Source/Transport/McpHttpHandler.cs#L303)

<a id="r179"></a>

### 179 · A　会话运行中就不再投递提醒

DSH 和 Antigravity 若认定目标会话正在运行，仅记录状态，不再发送唤醒提示。同一加载已确认的自动同步和重试也会被跳过，记录会话存在并不证明已读新消息。

建议　分开呈现会话运行状态、接收状态和玩家消息进度，支持手动补投。

[RimAgentMCP/dsh-autoconnect.mjs#L222–240](../../RimAgentMCP/dsh-autoconnect.mjs#L222) · [RimAgentMCP/dsh-autoconnect.mjs#L257–260](../../RimAgentMCP/dsh-autoconnect.mjs#L257) · [RimAgentMCP/auto-connect.ps1#L277–291](../../RimAgentMCP/auto-connect.ps1#L277)

<a id="r180"></a>

### 180 · A　连接尝试按固定三轮收尾

启用自动启动时，首次确认前按 30、60、120 秒间隔重试，末次后再等 120 秒判为未确认。曾确认在线后即使断线，该状态机也停止重试。

建议　允许选择断线重连策略，明确显示已停止自动重试。

[Harness/HarnessConnections.cs#L19–53](../../RimAgent/Source/Harness/HarnessConnections.cs#L19) · [Harness/HarnessManager.cs#L334–352](../../RimAgent/Source/Harness/HarnessManager.cs#L334)

<a id="r181"></a>

### 181 · A　同一桌面多个槽位共享单个连接身份

各客户端只写一个名为 rimagent 的接入，携带本次配置的一个 Agent ID。其他槽位显式使用不同 ID 调 Debug 时可能被连接身份校验拒绝，省略 ID 时又会沿用注册身份。这是连接身份问题，与已删除的聊天凭证无关。

建议　按槽位建立独立连接或显示实际连接身份，保留工具与调用者一致性。

[Harness/HarnessIntegration.cs#L283–320](../../RimAgent/Source/Harness/HarnessIntegration.cs#L283) · [Harness/HarnessIntegration.cs#L410–426](../../RimAgent/Source/Harness/HarnessIntegration.cs#L410) · [Harness/HarnessIntegration.cs#L495–508](../../RimAgent/Source/Harness/HarnessIntegration.cs#L495) · [Transport/McpHttpHandler.cs#L486–488](../../RimAgent/Source/Transport/McpHttpHandler.cs#L486)

<a id="r182"></a>

### 182 · A　Codex 队列有旧提示就不追加

只看前 100 个队列项，发现任意 rimagent- 前缀且上下文校验通过的消息便不再入队。成功发出唤醒请求或投递结果未知时也压制后续自动重试。

建议　按加载及唤醒原因去重，区分成功入队、唤醒请求和实际接收。

[Harness/CodexDesktopBridge.cs#L633–660](../../RimAgent/Source/Harness/CodexDesktopBridge.cs#L633) · [Harness/CodexDesktopBridge.cs#L665–677](../../RimAgent/Source/Harness/CodexDesktopBridge.cs#L665)

<a id="r183"></a>

### 183 · A　DSH 将缓存标记视为会话损坏

只要缓存的系统段 needsRebuild 为真，就把会话加入本插件进程内的失效集合，跳过该会话并可能新建。插件本轮不会复查标记是否恢复。

建议　核验真实恢复结果，保留重试原会话和手动选会话的途径。

[RimAgentMCP/dsh-autoconnect.mjs#L71–84](../../RimAgentMCP/dsh-autoconnect.mjs#L71) · [RimAgentMCP/dsh-autoconnect.mjs#L161–182](../../RimAgentMCP/dsh-autoconnect.mjs#L161) · [RimAgentMCP/dsh-autoconnect.mjs#L262–298](../../RimAgentMCP/dsh-autoconnect.mjs#L262)

<a id="r184"></a>

### 184 · B　DSH 按工作区内同名会话回退

找不到已记 ID 时，在工作区里按殖民地显示名和 Agent ID 组成的标题筛选，先选运行中的，再选最近更新的。标题没有 colonyId，同名存档可能误配。

建议　把存档唯一标识加入关联元数据，候选不唯一时显示候选供选择。

[RimAgentMCP/dsh-autoconnect.mjs#L161–182](../../RimAgentMCP/dsh-autoconnect.mjs#L161) · [RimAgentMCP/dsh-autoconnect.mjs#L205–209](../../RimAgentMCP/dsh-autoconnect.mjs#L205) · [RimAgentMCP/dsh-autoconnect.mjs#L241–248](../../RimAgentMCP/dsh-autoconnect.mjs#L241)

<a id="r185"></a>

### 185 · B　Antigravity 只查首批会话并择一

优先查已记 ID，必要且 RPC 可用时按标签查 20 条，优先第一条运行会话，否则选首项。若无可用会话且未发生未决查询错误，会新建会话。

建议　支持分页和精确匹配，遇到歧义说明选择依据。

[RimAgentMCP/auto-connect.ps1#L141–206](../../RimAgentMCP/auto-connect.ps1#L141) · [RimAgentMCP/auto-connect.ps1#L286–314](../../RimAgentMCP/auto-connect.ps1#L286)

<a id="r186"></a>

### 186 · B　桌面安装候选按遇见顺序或包名字序选

Antigravity 和 DSH 取首个匹配安装项。Codex 按包名字符串倒序寻找首个有效安装，不保证数值版本最新。已识别的应用还可使用有效自定义启动路径。

建议　列出候选与来源，允许指定版本，版本按数字部分比较。

[Harness/InstalledAppLocator.cs#L78–135](../../RimAgent/Source/Harness/InstalledAppLocator.cs#L78) · [Harness/InstalledAppLocator.cs#L205–243](../../RimAgent/Source/Harness/InstalledAppLocator.cs#L205) · [Harness/HarnessManager.cs#L403–405](../../RimAgent/Source/Harness/HarnessManager.cs#L403)

<a id="r187"></a>

### 187 · B　桌面配置总是优先使用本地桥

配置接入时优先复制并使用 stdio 可执行文件，无法准备才退回 HTTP。用户可以复制地址手动配置，但配置按钮不提供传输选择。

建议　让配置入口显示最终传输方式和回退原因，可直接选 HTTP。

[Harness/HarnessIntegration.cs#L169–184](../../RimAgent/Source/Harness/HarnessIntegration.cs#L169) · [Harness/HarnessIntegration.cs#L300–313](../../RimAgent/Source/Harness/HarnessIntegration.cs#L300) · [Harness/HarnessIntegration.cs#L409–450](../../RimAgent/Source/Harness/HarnessIntegration.cs#L409) · [Harness/HarnessIntegration.cs#L495–499](../../RimAgent/Source/Harness/HarnessIntegration.cs#L495)

<a id="r188"></a>

### 188 · B　不同接入端用不同的空身份回退值

Agent ID 为空时，Antigravity、DSH、Codex 分别使用 default、deepseek、gpt。通用地址生成逻辑统一用 default，空值可能对应不同身份。初建槽位也预填这些名字，新槽按序号命名，可在高级设置修改。

建议　将回退值集中到槽位配置，URL、提示和桥进程共用解析结果。

[Harness/HarnessIntegration.cs#L283](../../RimAgent/Source/Harness/HarnessIntegration.cs#L283) · [Harness/HarnessIntegration.cs#L387](../../RimAgent/Source/Harness/HarnessIntegration.cs#L387) · [Harness/HarnessIntegration.cs#L483](../../RimAgent/Source/Harness/HarnessIntegration.cs#L483) · [Harness/HarnessManager.cs#L67–70](../../RimAgent/Source/Harness/HarnessManager.cs#L67) · [Core/AgentConfig.cs#L421–463](../../RimAgent/Source/Core/AgentConfig.cs#L421) · [Core/ModSettings.cs#L364–379](../../RimAgent/Source/Core/ModSettings.cs#L364) · [Core/ModSettings.cs#L270–276](../../RimAgent/Source/Core/ModSettings.cs#L270)

<a id="r189"></a>

### 189 · C　桌面自动配置仅识别三种注册安装

安装检测只支持 Windows 卸载项中的 Antigravity、DeepSeek Harness 和 AppModel 中的 Codex。检测失败时即使配置了启动路径也会先退出桌面启动流程，手动 MCP 连接仍可使用。面板还会阻止开启未探测到的槽位或点击配置接入。

建议　将检测器和启动器分开，明确区分可执行路径与官方安装检测结果。

[Harness/InstalledAppLocator.cs#L22–39](../../RimAgent/Source/Harness/InstalledAppLocator.cs#L22) · [Harness/InstalledAppLocator.cs#L62–72](../../RimAgent/Source/Harness/InstalledAppLocator.cs#L62) · [Harness/HarnessManager.cs#L375–382](../../RimAgent/Source/Harness/HarnessManager.cs#L375) · [Harness/HarnessIntegration.cs#L36–55](../../RimAgent/Source/Harness/HarnessIntegration.cs#L36) · [Core/ModSettings.cs#L194–232](../../RimAgent/Source/Core/ModSettings.cs#L194) · [Core/ModSettings.cs#L311–328](../../RimAgent/Source/Core/ModSettings.cs#L311) · [Core/AgentConfig.cs#L421–463](../../RimAgent/Source/Core/AgentConfig.cs#L421)

<a id="r190"></a>

### 190 · C　桌面运行判断依赖固定进程名称

除 Codex 另查路径外，按槽位进程名判断。DSH 还匹配 DeepSeek Harness、DeepSeekHarness、dsh-desktop，命中便跳过启动，不核查该进程是否已接入当前槽位。

建议　分离进程存在、MCP 可达和 Agent 已连接三种状态。

[Harness/HarnessManager.cs#L200–211](../../RimAgent/Source/Harness/HarnessManager.cs#L200) · [Harness/HarnessManager.cs#L387–401](../../RimAgent/Source/Harness/HarnessManager.cs#L387)

<a id="r191"></a>

### 191 · C　Codex 只续接已保存的有效线程

需要注册安装的内置 app-server。无历史 ID 才启动新线程，已有 ID 非标准 UUID、线程不可读、已归档、临时或 exec 时停止续接，不按同名线程回退。

建议　保留精确定位，明确说明失败原因并提供手动重选或新建入口。

[Harness/CodexDesktopBridge.cs#L503–513](../../RimAgent/Source/Harness/CodexDesktopBridge.cs#L503) · [Harness/CodexDesktopBridge.cs#L560–565](../../RimAgent/Source/Harness/CodexDesktopBridge.cs#L560) · [Harness/CodexDesktopBridge.cs#L602–617](../../RimAgent/Source/Harness/CodexDesktopBridge.cs#L602)

<a id="r192"></a>

### 192 · C　Codex 项目只查看前一百条

关联桌面项目时 project/list 只请求 100 条，未分页。找不到映射时仍使用专用目录，但可能缺少侧栏项目 ID。

建议　按目标根目录分页查找，展示未关联项目的原因。

[Harness/CodexDesktopBridge.cs#L739–758](../../RimAgent/Source/Harness/CodexDesktopBridge.cs#L739) · [Harness/CodexDesktopBridge.cs#L764–786](../../RimAgent/Source/Harness/CodexDesktopBridge.cs#L764)

<a id="r193"></a>

### 193 · C　MCP 只能直接绑定不能主动解绑

同一游戏服务的 REST 有 unbind，18 个 MCP 工具仅提供绑定和改绑。只使用 MCP 的伙伴无法主动释放角色。

建议　补充按当前身份解绑并返回绑定状态的工具。

[Transport/McpToolCatalog.cs#L95–109](../../RimAgent/Source/Transport/McpToolCatalog.cs#L95) · [Transport/HttpServer.cs#L543–556](../../RimAgent/Source/Transport/HttpServer.cs#L543)

<a id="r194"></a>

### 194 · C　聊天与记忆在 MCP 额外截到两百条

`rimagent_memory`

MCP 双端默认 30，最多 200。REST 的聊天和记忆分别默认 50、40，可达底层 400。room 过滤只用于记忆中的聊天，事件仍返回全殖民地内容。

建议　说明作用范围，分开控制事件与聊天条数，提供分页或时间游标。

[Transport/McpHttpHandler.cs#L423–469](../../RimAgent/Source/Transport/McpHttpHandler.cs#L423) · [RimAgentMCP/server.js#L490–498](../../RimAgentMCP/server.js#L490) · [Transport/HttpServer.cs#L601–659](../../RimAgent/Source/Transport/HttpServer.cs#L601)

<a id="r195"></a>

### 195 · C　同身份共享队列，一次等待取空

原生服务按 Agent ID 维护 200 条队列，Node 代理在本进程按 ID 保存 200 条，满后丢最早事件。一次等待取走整批，同一队列的多个等待者可能互相取走消息。

建议　返回最近序号和漏读标志，为多观察者提供游标。

[Transport/McpHttpHandler.cs#L21–48](../../RimAgent/Source/Transport/McpHttpHandler.cs#L21) · [Transport/McpHttpHandler.cs#L98–138](../../RimAgent/Source/Transport/McpHttpHandler.cs#L98) · [RimAgentMCP/server.js#L11–53](../../RimAgentMCP/server.js#L11) · [RimAgentMCP/server.js#L500–517](../../RimAgentMCP/server.js#L500)

<a id="r196"></a>

### 196 · C　实时事件补发仅保留最近一百二十八条

SSE 必须给出正序号才能补发，窗口按全局事件计，先截取再按接收者过滤。原生 MCP 只为已经创建的频道入队，首个调用之前发生的事件不会自动补发。

建议　支持按会话和序号补读，提示超出窗口时查询记忆。

[Transport/HttpServer.cs#L95–97](../../RimAgent/Source/Transport/HttpServer.cs#L95) · [Transport/HttpServer.cs#L175–185](../../RimAgent/Source/Transport/HttpServer.cs#L175) · [Transport/HttpServer.cs#L386–399](../../RimAgent/Source/Transport/HttpServer.cs#L386) · [Transport/McpHttpHandler.cs#L117–138](../../RimAgent/Source/Transport/McpHttpHandler.cs#L117)

<a id="r197"></a>

### 197 · C　等待工具固定超时范围与合并窗口

默认等待 60 秒，限制 1 至 300 秒。新事件唤醒后原生再等约 120 毫秒，Node 再等约 150 毫秒合批，无按事件类型订阅选项。

建议　声明合批语义并暴露事件类型筛选，保留资源上界。

[Transport/McpHttpHandler.cs#L62–90](../../RimAgent/Source/Transport/McpHttpHandler.cs#L62) · [Transport/McpHttpHandler.cs#L336–355](../../RimAgent/Source/Transport/McpHttpHandler.cs#L336) · [RimAgentMCP/server.js#L500–517](../../RimAgentMCP/server.js#L500)

<a id="r198"></a>

### 198 · C　工具风险标签按整个工具名赋值

所有读取工具都被标为幂等，实际 wait_for_event 会取空队列。只有整个 Debug 组被标为破坏性，连只读状态和预览也包含在内，拆卸、屠宰等工具组反而不带此提示。

建议　按实际动作拆分读写工具，事件消费标为非幂等。

[Transport/McpToolCatalog.cs#L53–57](../../RimAgent/Source/Transport/McpToolCatalog.cs#L53) · [Transport/McpToolCatalog.cs#L315–322](../../RimAgent/Source/Transport/McpToolCatalog.cs#L315) · [RimAgentMCP/server.js#L415–431](../../RimAgentMCP/server.js#L415) · [RimAgent/Bridge/RimAgentMcpBridge.cs#L311–317](../../RimAgent/Bridge/RimAgentMcpBridge.cs#L311)

<a id="r199"></a>

### 199 · C　游戏拒绝通常只写在正文里

游戏动作返回 ok=false 时原生和 Node 仍包装成普通文本结果，客户端只看 MCP 的 isError 可能误认成功。原生桥的部分离线错误另标 isError。

建议　统一明确错误标志，并区分已拒绝、结果未知和不可达。

[Transport/McpHttpHandler.cs#L253–273](../../RimAgent/Source/Transport/McpHttpHandler.cs#L253) · [RimAgentMCP/server.js#L560–563](../../RimAgentMCP/server.js#L560) · [RimAgent/Bridge/RimAgentMcpBridge.cs#L388–403](../../RimAgent/Bridge/RimAgentMcpBridge.cs#L388)

<a id="r200"></a>

### 200 · C　桥接失败直接报游戏未运行

健康查询、事件等待和只读工具拿不到有效答复时，桥会直接填 rimworldRunning=false，某些路径还填 inGame=false。仅凭连接失败无法确认进程是否已退出。

建议　分别报告连接、游戏和存档状态，未知项保持未知。

[RimAgent/Bridge/RimAgentMcpBridge.cs#L339–385](../../RimAgent/Bridge/RimAgentMcpBridge.cs#L339) · [RimAgent/Bridge/RimAgentMcpBridge.cs#L400–403](../../RimAgent/Bridge/RimAgentMcpBridge.cs#L400)

<a id="r201"></a>

### 201 · C　动作工具分组和身份作用域不统一

一般动作根据 action 分发，可显式传 agentId。仅 Debug 要求专用工具和连接身份一致，且原生端比较忽略大小写、Node 端严格区分。

建议　明确参数覆盖规则，统一 ID 比较，公开每个工具支持的实际范围。

[Transport/McpHttpHandler.cs#L301–307](../../RimAgent/Source/Transport/McpHttpHandler.cs#L301) · [Transport/McpHttpHandler.cs#L479–505](../../RimAgent/Source/Transport/McpHttpHandler.cs#L479) · [RimAgentMCP/server.js#L433–434](../../RimAgentMCP/server.js#L433) · [RimAgentMCP/server.js#L469–480](../../RimAgentMCP/server.js#L469)

<a id="r202"></a>

### 202 · C　两套查询说明对限额和筛选说法不同

Node 把 limit 解释为通用上限、keyword 描述为普通名称筛选。原生工具说明 power_nets 不受限，并列出可用关键词过滤的查询种类。

建议　两端共用一份声明，说明每类支持哪些参数。

[Transport/McpToolCatalog.cs#L114–116](../../RimAgent/Source/Transport/McpToolCatalog.cs#L114) · [RimAgentMCP/server.js#L169–180](../../RimAgentMCP/server.js#L169)

<a id="r203"></a>

### 203 · C　菜单说明遗漏呼叫势力的精确条件

Node 将 exec_menu 的 labelKeyword 解释为子串，实际呼叫势力要求唯一选项、索引及完整标签同时符合，只读工具说明容易漏传。

建议　将这项条件随菜单选项返回，原生和 Node 说明同步。

[RimAgentMCP/server.js#L216–218](../../RimAgentMCP/server.js#L216) · [Actions/InteractionActions.cs#L163–166](../../RimAgent/Source/Actions/InteractionActions.cs#L163) · [.agents/skills/rimworld-play/SKILL.md#L38](../../.agents/skills/rimworld-play/SKILL.md#L38)

<a id="r204"></a>

### 204 · D　HTTP 仅允许本机及同源访问

监听环回接口，Host 限定本机名称和端口，浏览器携带 Origin 时还检查同源。

建议　保留本机信任边界，不交给模型决定。

[Transport/HttpServer.cs#L123–129](../../RimAgent/Source/Transport/HttpServer.cs#L123) · [Transport/HttpServer.cs#L273–276](../../RimAgent/Source/Transport/HttpServer.cs#L273) · [Transport/HttpServer.cs#L799–807](../../RimAgent/Source/Transport/HttpServer.cs#L799)

<a id="r205"></a>

### 205 · D　定向事件和存档切换隔离

指定身份的流过滤排除者和不匹配目标，未指定身份的共享辅助流可收全集。换档时清理旧局缓存，Node 还拒收会话不匹配的迟到事件。主线程也检查排队请求的原始会话，防止换档后执行。

建议　保留跨档隔离，标明定向通知和历史可见范围的区别。

[Transport/HttpServer.cs#L137–167](../../RimAgent/Source/Transport/HttpServer.cs#L137) · [Transport/HttpServer.cs#L178–185](../../RimAgent/Source/Transport/HttpServer.cs#L178) · [Transport/McpHttpHandler.cs#L125–138](../../RimAgent/Source/Transport/McpHttpHandler.cs#L125) · [RimAgentMCP/server.js#L31–49](../../RimAgentMCP/server.js#L31) · [Core/MainThreadDispatcher.cs#L29–54](../../RimAgent/Source/Core/MainThreadDispatcher.cs#L29)

<a id="r206"></a>

### 206 · D　只让当前 DSH 监听器承担接入

新 DSH 监听流接管工作，旧流查询到的 DSH 槽位被标为未启用，旧监听器或缺少读档标识的会话回执被拒绝。

建议　保留重复监听防护，说明实际配置和当前流可领任务的区别。

[Transport/HttpServer.cs#L349–363](../../RimAgent/Source/Transport/HttpServer.cs#L349) · [Transport/HttpServer.cs#L692–698](../../RimAgent/Source/Transport/HttpServer.cs#L692) · [Harness/HarnessManager.cs#L505–512](../../RimAgent/Source/Harness/HarnessManager.cs#L505)

<a id="r207"></a>

### 207 · D　手工配置和共用接入有移除保护

仅显式面板操作写入或移除桌面配置。有其他同类槽位启用时拒绝移除共享接入，非托管或关键文件已修改时也有保留检查。

建议　保留玩家对外部应用的控制权，出现冲突时显示具体槽位和文件。

[Harness/HarnessIntegration.cs#L35–44](../../RimAgent/Source/Harness/HarnessIntegration.cs#L35) · [Harness/HarnessIntegration.cs#L65–99](../../RimAgent/Source/Harness/HarnessIntegration.cs#L65) · [Harness/HarnessIntegration.cs#L252–279](../../RimAgent/Source/Harness/HarnessIntegration.cs#L252) · [Harness/HarnessIntegration.cs#L534–562](../../RimAgent/Source/Harness/HarnessIntegration.cs#L534)

<a id="r208"></a>

### 208 · D　桌面工作区和主机权限隔离

DSH 不向无工作区的会话投递，Codex 新建会话只使用专用目录，后台协调进程拒绝为玩家批准命令或文件变更。

建议　保留主机边界，与游戏动作是否开放分开处理。

[Harness/CodexDesktopBridge.cs#L180–199](../../RimAgent/Source/Harness/CodexDesktopBridge.cs#L180) · [RimAgentMCP/dsh-autoconnect.mjs#L97–117](../../RimAgentMCP/dsh-autoconnect.mjs#L97) · [Harness/CodexDesktopBridge.cs#L764–786](../../RimAgent/Source/Harness/CodexDesktopBridge.cs#L764)

<a id="r209"></a>

### 209 · D　原生桥不自动重发写入和事件等待

对可能已经生效的操作不自动重发，写入无回执时报告 outcomeUnknown。防止断线后重复建造、发言或消费事件。

建议　保留防重复写入，让 Agent 根据状态判断是否重试。

[RimAgent/Bridge/RimAgentMcpBridge.cs#L311–317](../../RimAgent/Bridge/RimAgentMcpBridge.cs#L311) · [RimAgent/Bridge/RimAgentMcpBridge.cs#L388–399](../../RimAgent/Bridge/RimAgentMcpBridge.cs#L388)

<a id="r210"></a>

### 210 · D　测试专用操作与正常陪玩隔离

测试重载、倍率和角色策略端点受测试模式限制，测试模式下常规桌面自动启动被跳过。

建议　保持测试与正式游戏隔离。

[Transport/HttpServer.cs#L709–778](../../RimAgent/Source/Transport/HttpServer.cs#L709) · [Harness/HarnessManager.cs#L304–317](../../RimAgent/Source/Harness/HarnessManager.cs#L304) · [Harness/CodexDesktopBridge.cs#L433–437](../../RimAgent/Source/Harness/CodexDesktopBridge.cs#L433)


## 提示词与技能（11）

<a id="r211"></a>

### 211 · E　默认全权行动并顺带聊天

技能要求正常行动直接决定、不要向玩家请示并简短搭话。该提示也会影响玩家只想要观察、讨论或沉默时的表现。

建议　允许按本轮玩家意图选择行动、建议或静默。

[Transport/McpToolCatalog.cs#L16–17](../../RimAgent/Source/Transport/McpToolCatalog.cs#L16) · [.agents/skills/rimworld-play/SKILL.md#L13–16](../../.agents/skills/rimworld-play/SKILL.md#L13)

<a id="r212"></a>

### 212 · E　开局固定先查基地和十五条记忆

接入和续接提示都指定先读 get_colony、memory(limit=15)，MCP 还规定感知、行动、发言、等待顺序。实际工具没有此前置条件。

建议　提供加载和唤醒原因，让 Agent 选择查询范围和步骤。

[Transport/McpToolCatalog.cs#L23–28](../../RimAgent/Source/Transport/McpToolCatalog.cs#L23) · [RimAgentMCP/server.js#L530–535](../../RimAgentMCP/server.js#L530) · [Harness/CodexDesktopBridge.cs#L891–894](../../RimAgent/Source/Harness/CodexDesktopBridge.cs#L891) · [RimAgentMCP/auto-connect.ps1#L210–211](../../RimAgentMCP/auto-connect.ps1#L210) · [RimAgentMCP/dsh-autoconnect.mjs#L35–36](../../RimAgentMCP/dsh-autoconnect.mjs#L35)

<a id="r213"></a>

### 213 · E　首次接入固定在伙伴群打招呼

三个桌面端的开场提示都指定确认绑定后在 agents 发言，包括首次由大群玩家发言触发接入时。代码本身没有直接替 Agent 发消息。

建议　提供触发事件、来源房间和已有回复状态，让 Agent 选择是否问候。

[Harness/CodexDesktopBridge.cs#L897–906](../../RimAgent/Source/Harness/CodexDesktopBridge.cs#L897) · [RimAgentMCP/auto-connect.ps1#L214–222](../../RimAgentMCP/auto-connect.ps1#L214) · [RimAgentMCP/dsh-autoconnect.mjs#L39–47](../../RimAgentMCP/dsh-autoconnect.mjs#L39)

<a id="r214"></a>

### 214 · E　提示始终在来信房间回应

MCP 指令和技能均要求同群回复，工具本身可显式切换房间。列出的 gemini、deepseek、gpt 只作示例。

建议　将原群回复写为默认礼仪，保留玩家指定跨群传话的空间。

[Transport/McpToolCatalog.cs#L18–21](../../RimAgent/Source/Transport/McpToolCatalog.cs#L18) · [RimAgentMCP/server.js#L534](../../RimAgentMCP/server.js#L534) · [.agents/skills/rimworld-play/SKILL.md#L29–32](../../.agents/skills/rimworld-play/SKILL.md#L29)

<a id="r215"></a>

### 215 · E　每轮固定监听九十秒并要求持续循环

多端提示要求行动后调用 wait_for_event(timeoutSec=90)，部分明确要求不要提前退出。实际工具可设 1 至 300 秒。

建议　按当前任务、玩家离线和结束意图决定监听时长与停止条件。

[Transport/McpToolCatalog.cs#L28](../../RimAgent/Source/Transport/McpToolCatalog.cs#L28) · [Harness/CodexDesktopBridge.cs#L903–915](../../RimAgent/Source/Harness/CodexDesktopBridge.cs#L903) · [RimAgentMCP/auto-connect.ps1#L220–228](../../RimAgentMCP/auto-connect.ps1#L220) · [RimAgentMCP/dsh-autoconnect.mjs#L44–54](../../RimAgentMCP/dsh-autoconnect.mjs#L44) · [.agents/skills/rimworld-play/SKILL.md#L33](../../.agents/skills/rimworld-play/SKILL.md#L33)

<a id="r216"></a>

### 216 · E　角色变更后要求先刷新再行动

切人、续接或人设更新后，提示必须读取当前 myAgent.systemPrompt，空人设或解绑时放弃旧人设。

建议　保留身份隔离，按版本变化提供新内容，减少无条件重复查询。

[Transport/McpToolCatalog.cs#L22](../../RimAgent/Source/Transport/McpToolCatalog.cs#L22) · [.agents/skills/rimworld-play/SKILL.md#L42–46](../../.agents/skills/rimworld-play/SKILL.md#L42) · [Harness/CodexDesktopBridge.cs#L891–894](../../RimAgent/Source/Harness/CodexDesktopBridge.cs#L891)

<a id="r217"></a>

### 217 · E　技能和外交提示写入具体操作步骤

提示同名技能选择 Command_Ability 并复核冷却。仅问候时要求读完回复后断开，不代为交易或消耗好感。属于任务示例和意图约束，不是全局禁止交易。

建议　将用例步骤与必需参数分开，保留避免越过本轮意图的原则。

[.agents/skills/rimworld-play/SKILL.md#L37–38](../../.agents/skills/rimworld-play/SKILL.md#L37) · [Transport/McpToolCatalog.cs#L135–155](../../RimAgent/Source/Transport/McpToolCatalog.cs#L135)

<a id="r218"></a>

### 218 · E　万能菜单和按钮的提示超出能力

技能将右键菜单与 Gizmo 描述成万能入口。实际按钮先筛选可见 Command，执行只识别特定种类，复杂 Mod 交互未必可用。

建议　按可检查、可执行、需要交互三类说明支持范围。

[.agents/skills/rimworld-play/SKILL.md#L22–23](../../.agents/skills/rimworld-play/SKILL.md#L22) · [Actions/ColonyActions.cs#L33–36](../../RimAgent/Source/Actions/ColonyActions.cs#L33) · [Actions/ColonyActions.cs#L118–133](../../RimAgent/Source/Actions/ColonyActions.cs#L118)

<a id="r219"></a>

### 219 · E　Node 总提示把尝试开工写成立即搬运

工作流称 craft_personal 会立即搬运，实际只尝试插队，失败时生产单可能已成功添加。工具自身的细项说明更准确。

建议　提示读取 startedImmediately 和实际工作，避免重复排单。

[RimAgentMCP/server.js#L533](../../RimAgentMCP/server.js#L533) · [RimAgentMCP/server.js#L331–332](../../RimAgentMCP/server.js#L331) · [Actions/CraftActions.cs#L20–42](../../RimAgent/Source/Actions/CraftActions.cs#L20)

<a id="r220"></a>

### 220 · E　多伙伴提示混淆查询身份与消息路由

技能要求每个查询带自己的 agentId，并把未传 targetAgentId 描述为全员可见。chat、memory 等工具不公开该参数，正文点名和 mentions 仍能改变通知对象。

建议　逐工具注明身份来源，并准确区分群聊可见范围与实时通知。

[.agents/skills/rimworld-play/SKILL.md#L50–53](../../.agents/skills/rimworld-play/SKILL.md#L50) · [Transport/McpToolCatalog.cs#L295–311](../../RimAgent/Source/Transport/McpToolCatalog.cs#L295) · [Domain/ChatRoomService.cs#L615–650](../../RimAgent/Source/Domain/ChatRoomService.cs#L615)

<a id="r221"></a>

### 221 · E　缺少工具时固定提醒重连

接入提示要求只通过 RimAgent 工具陪玩，工具不可见时提醒刷新或重启，不通过终端自行调用。

建议　保留开发与游玩隔离，按实际连接状态给出排查建议。

[Harness/CodexDesktopBridge.cs#L901–915](../../RimAgent/Source/Harness/CodexDesktopBridge.cs#L901) · [RimAgentMCP/auto-connect.ps1#L217–218](../../RimAgentMCP/auto-connect.ps1#L217) · [RimAgentMCP/dsh-autoconnect.mjs#L42–44](../../RimAgentMCP/dsh-autoconnect.mjs#L42) · [.agents/skills/rimworld-play/SKILL.md#L15–16](../../.agents/skills/rimworld-play/SKILL.md#L15)


## 历史脚本（5）

<a id="r222"></a>

### 222 · L　旧版脚本检测禁用后自行清理接入

未打包的旧辅助脚本在特定标记下检查 Mod 是否停用并删除托管文件或配置段。旧 Codex 脚本只匹配 rimagent.core，可能误判带 _steam 后缀的条目。

建议　留在历史归档，迁移说明提示辨识旧脚本。现行托管配置由面板显式管理。

[RimAgentMCP/auto-connect.js#L32–85](../../RimAgentMCP/auto-connect.js#L32) · [RimAgentMCP/codex-autoconnect.mjs#L86–113](../../RimAgentMCP/codex-autoconnect.mjs#L86)

<a id="r223"></a>

### 223 · L　旧版收到发言后同步同类所有槽位

旧脚本只在 SSE 首连时检查自动启动开关，玩家发言、读档和同步事件按所有已启用同类槽位处理，未按点名目标路由。

建议　不要把旧侧车纳入当前包。

[RimAgentMCP/auto-connect.js#L298–309](../../RimAgentMCP/auto-connect.js#L298) · [RimAgentMCP/auto-connect.js#L349–353](../../RimAgentMCP/auto-connect.js#L349) · [RimAgentMCP/codex-autoconnect.mjs#L760–771](../../RimAgentMCP/codex-autoconnect.mjs#L760) · [RimAgentMCP/codex-autoconnect.mjs#L841–844](../../RimAgentMCP/codex-autoconnect.mjs#L841)

<a id="r224"></a>

### 224 · L　旧版 Codex 进程指定工具审批方式

旧脚本启动 app-server 时传入同名 MCP 的默认 approve 选项。当前 C# 桥不再指定这个参数。

建议　保留现行由客户端管理审批的方式。

[RimAgentMCP/codex-autoconnect.mjs#L210–217](../../RimAgentMCP/codex-autoconnect.mjs#L210)

<a id="r225"></a>

### 225 · L　旧版 Codex 按标题接回或另开线程

旧脚本可能创建侧栏项目，从前 100 条线程按标题找回，在部分续接失败时另开线程并主动启动回合。

建议　保留当前精确线程绑定和队列式唤醒。

[RimAgentMCP/codex-autoconnect.mjs#L438–455](../../RimAgentMCP/codex-autoconnect.mjs#L438) · [RimAgentMCP/codex-autoconnect.mjs#L458–484](../../RimAgentMCP/codex-autoconnect.mjs#L458) · [RimAgentMCP/codex-autoconnect.mjs#L603–665](../../RimAgentMCP/codex-autoconnect.mjs#L603)

<a id="r226"></a>

### 226 · L　旧版卸载存档会打断工作回合

旧脚本在卸载存档、退出或连续多次连接失败后对所管理的活跃工作回合发送 turn/interrupt。当前核心包不启动此脚本。

建议　保持旧脚本与发布目录隔离。

[RimAgentMCP/codex-autoconnect.mjs#L777–796](../../RimAgentMCP/codex-autoconnect.mjs#L777) · [RimAgentMCP/codex-autoconnect.mjs#L807–818](../../RimAgentMCP/codex-autoconnect.mjs#L807) · [RimAgentMCP/codex-autoconnect.mjs#L841–850](../../RimAgentMCP/codex-autoconnect.mjs#L841)

