# 角色包、存档与小人数值核对表

**三角色都具备独立开局、自动降临和人设绑定。** 四包的 XML 与贴图离线检查通过。工坊首发前还需核对立绘和预览的再分发授权，核心条目创建后再将它的真实链接补进角色前置。本文按代码和本次离线验证记录，实机结果以同批候选包的冒烟记录为准。

## 依赖和资源

| 目录 | PackageId | 直接依赖与顺序 | 对应角色、桌面和多角色默认 Agent ID | 本地预览与透明立绘 |
|---|---|---|---|---|
| `RimAgent` | `rimagent.core` | Harmony、RimTalk 在前。Bubbles 仅有顺序声明 | 不强制安装角色包 | 本轮补充 640×640 核心预览，保留 AI 基因型图标 |
| `GeminiGirl` | `rimagent.geminigirl` | Harmony、HAR、RimAgent 在前 | gemini · Antigravity · `default` | 640×360，立绘 572×958 |
| `DSWhaleGirl` | `ds.whale.girl` | 同上 | deepseek · DeepSeek Harness · `deepseek` | 640×360，立绘 567×1016 |
| `GPTDragonGirl` | `rimagent.gptdragongirl` | 同上 | gpt · Codex 桌面版 · `gpt` | 640×360，立绘 1143×2048 |

- 四包都声明 RimWorld 1.7。三角色的编译引用均指向核心 `RimAgent.dll`。HAR 指 Humanoid Alien Races。RimTalk 由核心引入，在三角色说明中也已标明。
- 逐个解析 4 份 About 和 28 份 Def XML。31 个具名具体定义无重复，种族、身体、头型、渲染树、必穿服装、角色、剧本、派系、事件引用核对通过。已填的前置工坊 ID 与本地安装的 Harmony、RimTalk、HAR 的包名及 1.7 声明吻合。
- 最终包的 59 张 PNG 全部可解码。核对了 52 个自有贴图引用，包括南、北、东三个方向和专用体型服装。三张角色立绘都有从全透明到不透明的 alpha。其余为 4 张预览与 3 张角色旧图标。资源能读取，画面是否穿模、遮挡需看游戏。
- 三包均标注 ZipZipPipe，白龙娘还标注 Pixiv 作品 148186519。工作区没有随附再发布许可证明，无法据此判断授权状态。核心首次发布后，将真实工坊 URL 填入三个 `About/About.xml` 的 `rimagent.core` 依赖项，核对工坊页面的必需物品。保留原有 PackageId。

## 编辑小人的人格

选中小人，从 RimTalk 原生入口打开人格编辑窗口。改好后点「保存」，再按正常方式保存游戏。直接关窗会放弃草稿。

人设优先级从高到低为玩家主动保存的人格、角色包预设、RimTalk 自动生成的人格。玩家点「随机生成」再点「保存」也算主动选择。清除后保存可恢复角色包预设。普通小人沿用 RimTalk 原生行为，换绑后读取新小人的人格。

人设正文由 RimTalk 随小人保存，RimAgent 只记录来源。旧配置中的 `replaceRandomPersona` 不再影响优先级。已有来源记录的旧档按记录处理，即使换了语言或模板文字也能识别。没有记录时，能匹配当前内置模板的内容按自动生成处理，其他非空文字保留。若旧档中手选的模板与自动模板完全相同且没有记录，重新选择并保存一次即可。

## 角色功能与覆盖

| 需求 | 实现 | 验证与边界 |
|---|---|---|
| 核心不硬编码具体角色 | `Core/CharacterModRegistry.cs` 从 `AgentCharacterDef` 读名称、服装所属种族、优先级、提示、聊天色、立绘和应用偏好；按优先级、定义名排序 | 三份角色定义优先级依次 10、20、30。空注册表与多角色分派已有回归 |
| 单角与多角接入 | 默认开启 autoBindCharacters。单角色与多角色都按角色包声明的 ID 分派，只在匹配唯一时自动绑定。同款桌面应用的其他槽位不会自动获得该角色 | Gemini 的预设槽位为 `default`，DeepSeek 为 `deepseek`，GPT 为 `gpt`。保留已有绑定与手动解绑 |
| 人设来源与技能 | 桌面技能记录槽位 ID，通过 `rimagent_get_colony` 读取小人的 `myAgent.systemPrompt`。角色包预设仍可通过 `/api/v1/characters` 查询 | 核心不再把预设写入配置或导出为 JSON、Markdown。旧导出文件保留，修改它们不会改变小人人设。通过 RimTalk 原生入口编辑 |
| 人工智能、18 岁、女性、沉鱼落雁、规范名字 | `RimAgent/Defs/AI_CharacterBase.xml` 提供共享 `RimAgent_AIPawnKindBase`。各包 `Race.xml` 含寿命 999999、基础生命 1。生成补丁 `CharacterPawnNormPatch` 和注册表兜底性别、Beauty 2、名字及种族数值。开启 `forceWhiteCharacterTint` 后，对已注册的角色使用纯白覆色，避免肤色改变预绘贴图的颜色 | 核对 XML，实机脚本检查性别、名字、种族标签、特征、寿命与血量。对已绑定专属角色的周期性校正可能恢复玩家修改的角色名 |
| Biotech 可选 | `MayRequire` 控制基因型定义。移除抽象基类中无 DLC 仍被解析的 `XenotypeChance`，由 `CharacterPawnNormPatch` 在 Biotech 生效时应用 `RimAgent_AI_Xenotype`，含 Ageless、无发、无须基因。未启用时保留 HAR 种族配置 | 无 DLC 时断言没有基因型字段，同时审查 Player.log 的交叉引用错误 |
| 专属开局 | 三包 `Scenario_Faction.xml` 各提供一个玩家派系和开局，六选一空投。含银 800、包装食品 30、工业药 20、零部件 30、步枪、钢刀、钢 450、木材 300，鲸鱼娘另有生米 150 | 解析静态配置。快速测试不会逐个走开局界面，单独核验起始角色和装备 |
| 自动加入与避免重复 | 三包 `Source/ArrivalIncident.cs` 在玩家有基地时按 60 tick 间隔检查。gemini 和 gpt 最早 120 tick，deepseek 最早 240 tick。识别已有同种族玩家小人、遗体、远行队和世界小人；空投后发信并通知注册表 | 快速测试可检查角色到达与默认绑定。读档后的重复降临、已阵亡或处于特殊载具内仍要核对；触发异常会记录错误并标记已处理 |
| 专属衣物和旧档颜色 | 三种服装各需 50 布，覆盖躯干与腿部，禁用原料染色。开启 `restoreLegacyClothTint` 后，读档时仅清除专属衣物上残留的布料原色，保留其他染色和待染请求 | 两个外观选项默认关闭。若玩家故意染成与布料相同的颜色，修色时无法区分来源 |
| 外观和立绘 | 三包 `Source/RenderNodes.cs` 提供头部偏移与行走摇摆；`UI/InspectPortraitPatch.cs` 单选角色或遗体时绘制立绘，打开检查页签时移位；聊天头像也读取注册表 | `-rimagent-test` 下角色启动自检包含定义、立绘和基础生命。仍需目视检查小分辨率、四向行走、换装、卧床与选中遗体 |
| 存档兼容 | 核心绑定和消息在存档外保存。三个角色包各有 `GameComponent.ExposeData` 写入 `arrivalHandled`，并引入物种、服装和派系定义 | 核心的存档说明只适用于核心自身。启用或移除角色包前保留备份。已将该提示补入角色说明 |

## 十项倍率

分组设置仍沿用原面板。配置 pawnMultipliers 另支持 meleeDamage、rangedDamage、meleeSpeed、rangedSpeed、aimSpeed、healing 和 immunity，未指定时继承原分组。应用预设会清除单项覆盖。

入口为 Mod 设置中的「小人数值倍率」。`Core/AgentConfig.cs` 负责预设和范围，`Core/ModSettings.cs` 负责总开关、滑块、直接输入、单项重置、预设与生效名单，`Core/AgentPawnStats.cs` 负责运行时数值和缓存。下表为直接输入的限制，滑块仅覆盖常用区间。原版平衡预设全部为 1 倍。

| 项目 | 默认 | 轻松陪玩 | 范围 | 计算位置 |
|---|---:|---:|---:|---|
| 生命 | 30 | 30 | 0.1–500 | `Pawn.HealthScale` |
| 工作 | 1 | 2 | 0.1–100 | `WorkSpeedGlobal` |
| 移速 | 1 | 1.5 | 0.1–20 | `MoveSpeed` |
| 搬运 | 1 | 2 | 0.1–100 | `CarryingCapacity` |
| 研究 | 1 | 1.5 | 0.1–100 | `ResearchSpeed`，另叠加工作倍率 |
| 学习 | 1 | 2 | 0.1–100 | `GlobalLearningFactor` |
| 承伤 | 1 | 0.5 | 0.01–10 | `IncomingDamageFactor` |
| 输出 | 1 | 1.5 | 0.1–100 | 近战 `MeleeDamageFactor` 和小人发射的 `Projectile.DamageAmount` |
| 攻速 | 1 | 1.3 | 0.1–20 | 近战、远程冷却与瞄准延迟除以倍率 |
| 恢复与免疫 | 1 | 2 | 0.1–100 | `InjuryHealingFactor` 与 `ImmunityGainSpeed` |

- **远程输出**　若配置了 `rangedDamage`，它优先于总倍率 `outgoingDamage`。小人详情与弹道使用相同的生效倍率，等于 1 倍时隐藏该行。总倍率 3 或 1、远程倍率 2 时，详情都显示 2 倍。
- **绑定范围**　绑定中的小人受倍率影响。最后一个绑定解除后默认回到 1 倍。三个角色的 `keepMultipliersWhenUnbound` 均为 false。扩展包可通过定义或 `SetKeepMultipliersWhenUnbound` 主动保留。
- **降倍率保护**　提交设置或最终解绑导致生命倍率下降时，按比例缩放有部位的 `Hediff_Injury`。本次复用 `PawnResolver.ListAllKnownColonists` 统一枚举，纳入世界小人并按 ThingID 去重，跳过已死亡者。疾病及其他非伤口状态不在缩放范围。真实重伤、载具或跨图转运场景仍需存档副本验证。
- **自动检查边界**　`tests/e2e/run.mjs` 有倍率隔离、切换、角色 30→7.5→30、解绑、保留策略和重新绑定检查。属性断言不等同于实弹命中、免疫进度或受伤后解绑的全过程验证。

## 复验

在项目根目录运行 `pwsh -NoProfile -File tests/character-registry.ps1`。本次 20 项断言通过。脚本抽取生产源码中的匹配、技能、角色枚举及伤口缩放方法，以模拟小人验证，不会访问真实桌面配置。实机需要角色开关 `-WithGeminiGirl -WithDSWhaleGirl -WithGPTDragonGirl`，启用 `-TestReload` 可额外核对同档重载后的会话。三角色和单角色分别检查相同的 ID 匹配规则。

人格专项测试使用独立的游戏副本。运行 `pwsh -NoProfile -File scripts/ci-e2e.ps1 -RimWorld <副本目录> -TestPersona`，会自动启用白龙娘和读档测试。另加 `-WithDSWhaleGirl -WithGeminiGirl` 可检查多角色的随机模板。默认同时检查关闭外观修复时的颜色保留。加上 `-WithAppearanceFixes` 可验证纯白覆色、读档修色及待染请求。测试程序集只在这次运行中装入副本，通过原生窗口的按钮逻辑执行保存、取消和清除，不调用在线模型。
