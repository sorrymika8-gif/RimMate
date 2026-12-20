# Colony 接口新增和变化

下列变更沿用 agentId 与 mapId。preview 布尔值表示只读检查，allowPartial 默认 false。预检有缺口时默认不提交整批，提交后原生复检失败可能已有部分变更，按回执检查已完成目标后再决定是否重试。允许部分执行时仍以 ok=false 报告整批未完成。

## rimagent_build

- place_blueprint 和 debug_build 支持 stuff 字符串精确选材。stuffPolicy 字符串可为 default 或 mostStock，分别使用游戏默认材质或库存最多的材质。
- build_room 默认矩形外框 6×5。wallStuff 和 doorStuff 是字符串，省略门材料时沿用 wallStuff。doorSide 增加 None，doorOffset 整数从西或南边缘起算，0 为角落。roof 布尔值默认 false。parts 对象数组中每项给出 def、dx、dz 和可选的 rot、stuff。相对西南角的布局须落在室内。furniture 字符串数组仅用于自动排布。坐标可省略并预览，searchRadius 整数默认 28，返回首个有完整候选的搜索环。省略坐标实际建造需显式 autoSite=true。
- 两种拉线动作均接受完整路径 path 对象数组，每点包含整数 x、z，相邻折点须轴对齐。也可仅给端点，zFirst 布尔值默认 false。
- 创建区域默认 1×1，指定整数 zoneId 表示扩展已有区。stockpile_settings 动作也使用 zoneId。storagePriority 是优先级名字符串，allowedDefs 字符串数组整体替换允许物品，空数组清空。仅给 zoneId 读取当前设置。
- designate 省略 kind 列出支持的指示器，目标可给 thingId 字符串、thingIds 字符串数组或 x,z 起始格和矩形尺寸。excludeIds 字符串数组排除目标。cancel_blueprint 按 ID 或 x,z 和 radius 取消，默认半径 0，含框架需 includeFrames=true。
- flick 仅传 thingId 查询开关和待办，布尔值 enabled 指定期望开关，cancelPending=true 取消待办。

## rimagent_colony 和 rimagent_debug

- forbid_area、unforbid_area 支持 thingId、thingIds 或 x,z 加可选的 radius，默认 0。set_schedule 需 startHour 与 assignment，endHour 默认 startHour，闭区间可跨午夜。
- invoke_gizmo 使用 index 时需同时给出完整 labelKeyword。也可只传能唯一匹配的 labelKeyword。inspect_gizmos 提供命令类型和受限原因。
- debug_build 需要建筑 def、x、z，可给 stuff、stuffPolicy、rot 和 preview。debug_build_comms 保留通讯台简写。debug_status 可按 thingId 查通讯台，默认回传当前地图的玩家通讯台列表。预览不切换模式。

## rimagent_prioritize 和 rimagent_work

- prioritize 支持字符串 workGiver、workKind、targetKind（thing、cell 或 any）。thingId 和坐标互斥。preview 返回候选，整数 offset、limit 分页，默认分别为 0 和 100。预览不调用会清理工作台订单的原生派工方法。明确要求 autoSelect=true 可按当前页距离和工作优先级自动选择。
- set_work 用 priorities 对象。reset_work 必须给整数 priority 或布尔值 restorePrevious=true。默认保留已关闭工种，includeOff=true 才包含。initialize=true 允许启用尚未初始化的分工。恢复仅影响同一局该角色上一次改动过的工种。

## rimagent_craft

- craft_personal 默认只限本人，craft_colony 默认不限。两者均只排单并选择 BestStockpile，可用布尔值 restrictToSelf 和 startNow 分别控制人员限制和是否立即派工。
- storeMode 字符串支持 BestStockpile、DropOnFloor、SpecificStockpile。指定储存区时需要整数 zoneId。repeatMode 支持 RepeatCount、Forever 和 TargetCount，整数 count 表示次数或目标库存，Forever 不传次数。
- ingredients 对象按从 0 开始的原料组序号映射到允许的 ThingDef 名字符串数组。原生订单的所有组共用一个筛选器，不可表达的组合会报错。
- remove_bill 须给 workbenchId 与 billId，若仅传 index 则同时给 recipe 核对，双传须一致。
