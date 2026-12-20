# 小人动作接口约定

沿用所有 action 名。EatFood、SleepInBed、DropWeapon 接收 (handle, body)，HuntAnimal 接收 (map, handle, body)。

- 移动、搬运、穿脱、取物、进食、睡眠、救护、攻击、打猎、掩体和撤退均可用 `preview:bool` 查询，用 `queue:bool` 请求原版队列。直接丢弃武器和背包物品可预览，立即生效。候选使用 `offset,limit:int`，返回总数和下一页。路径预检可指定 `maxDanger:string`，值为 None、Some、Deadly，省略沿用原版小人危险容忍。实际行走由游戏调度。
- `move_to` 精确 x,z，半径 radius:int 可预览附近落点。take_cover / retreat 精确 x,z 或显式 strategy 选择 bestCover / away / base。可传 targetId 作参照，失效不替换。radius、distance 是正整数，预览返回候选。攻击与战术动作均不变更征召状态。
- 物品、食物和装备使用 thingId 或 keyword，重复匹配返回候选，可显式 strategy=nearest。禁用物品须显式 unforbid:bool。haul_to、take_inventory、drop_inventory 的 count 为正整数，默认 1，整堆用 wholeStack:true，不可同时传。drop_inventory 可用 stacks 数组，每项 {thingId:string,count?:int,wholeStack?:bool}。drop_inventory 和 drop_weapon 的 x,z 可指定相邻位置，武器另可传 forbid:bool，默认 false。
- eat_food 用 thingId 和可选 count，或 strategy=vanilla，desperate、canRefillDispenser 为可选 bool。sleep_in_bed 用 bedId、thingId、原地休息的 x,z 或 strategy=vanilla。rescue_colonist 用 targetId 与 bedId，自动选床须 strategy=vanilla。两者支持 checkSocialProperness:bool。tend_colonist 用 targetId，medicineId 取具体药物 ID、none 或 vanilla。
- attack_melee、attack_ranged 用 targetId 或 strategy=nearest。可传 maxAttacks、expiryTicks 两个正整数。远攻支持 allowManualCastWeapons、endIfCantShootTargetFromCurPos 两个 bool。allowNeutral:bool 仅覆盖中立目标，友军和己方囚犯继续受保护。huntMode 取 designate 或 job，后者为绑定小人派原版狩猎任务。
- inspect_menu / exec_menu 同传 thingId 与 x,z 会验证位置。通讯支持 commTargetId:string 与 queue:bool。exec_menu、invoke_gizmo、exec_dialog 可用 keepMenuOpen:bool 暂停所属浮动菜单的鼠标离开消失，exec_dialog 可显式 closeMenu:bool 关闭自己的浮动菜单。inspect_dialog 选项含 debug、blockedReason、resolveTree。exec_dialog 仍要求 dialogId、index 和完整 labelKeyword。
- draft、undraft、exec_menu、exec_dialog、invoke_gizmo 也接受 preview 预检。只有关闭所属浮动菜单而不作选择时，exec_dialog 可单独用 dialogId 和 closeMenu=true。
- exec_menu 指定 index 时必须带 inspect_menu 返回的完整 labelKeyword。枚举右键候选时跳过原版自动删除不可完成账单，离开枚举时恢复期间检查的生产单暂停位，实际回调沿用原版规则。
- invoke_gizmo 本地二次选点使用 destX、destZ 两个整数或 destId 字符串。首次施法回执的 order.orderId 可对照 inspect_gizmos 中的 ability.lastOrder，异步证据不足时先查充能、冷却、上次施法时刻和任务。世界地图及自定义选点器尚未接入。
- 战斗、右键菜单和主动技能的 allowNeutral 只放行中立目标。直接攻击按真实实体保护，范围伤害预检按原生目标、火焰路径及溅射估算。预检不能模拟之后的走位或任意模组效果。
