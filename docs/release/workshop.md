# RimMate 核心发布与复验

**核心包只包含 `rimmate.core`。** 上传时选择已校验候选包中的 `Mods/RimMate` 目录。角色包和内部兼容测试档案不在上架范围。本页脚本只做本地检查、构建或测试，不会向 Steam 提交内容。

## 1　核对实际游戏目录

在项目根目录使用 PowerShell 7.4 或更高版本。若还没有候选包，先按第 4 节构建。输入包含 `Mods` 和 `SHA256SUMS.txt` 的候选包根目录。下面两条校验分别检查候选本身和本地安装目录。游戏上传使用选中 Mod 的本地文件。

```powershell
$rc = (Resolve-Path -LiteralPath (Read-Host 'RimMate 候选包根目录')).Path
$game = 'D:\SteamLibrary\steamapps\common\RimWorld'
$mods = Join-Path $game 'Mods'
.\scripts\verify-workshop.ps1 -Candidate $rc -CoreOnly
.\scripts\verify-workshop.ps1 -Candidate $rc -CoreOnly -ModsDirectory $mods
```

每次更换候选包后都需重新核对安装目录。更名前的 [RimAgent 2.5.0 历史清单](README.md)记录了当时开发机上 11 个文件匹配的结果，仅适用于当时的版本。

## 2　确认发布范围与前置

1. 使用干净游戏副本或先备份本地的 RimMate。备份放在游戏扫描范围外。复制单包中的整个 `Mods/RimMate` 到发布副本的 `Mods` 目录。不要合并旧脚本。清单、源码、日志和用户配置不进 Mod 目录。
2. 在游戏内核对选中的本地条目为 RimMate，版本与候选包 `About/About.xml` 一致，支持 1.7。停用旧核心，先加载 Harmony 和 RimTalk。核心不要求 HAR、Biotech 或专用角色包。
3. 首发单包无需预填核心自己的工坊 ID。若游戏目录中已有 `About/PublishedFileId.txt`，先确认关联的条目。完成首发后应保存这个文件供同一条目更新使用。
4. 确认预览、描述、依赖和新装默认设置。经用户明确决定发布后再在游戏里操作。发布后的订阅下载、桥接程序与脚本完整性仍需从订阅副本检查。

## 3　复验已打包的版本

先将 `$game` 改为装有匹配核心文件的独立测试副本。纯核心测试不加载 HAR 和三个角色包。脚本先校验文件，再分别关闭、开启 Biotech。只有基础游戏时可加 `-Biotech Off`。

```powershell
$game = Read-Host '独立 RimWorld 测试副本的根目录'
.\scripts\test-harness.ps1
.\scripts\smoke-workshop.ps1 -Candidate $rc -RimWorld $game -CoreOnly
```

若需复现三角色验收，在测试副本启用 Biotech、HAR 并安装三个角色包。项目目录需保留编译时生成的 `RimMate/build.rsp` 和对应的依赖文件。两次运行分别开启和关闭外观修复。脚本仅在测试副本的 Assemblies 目录临时加入探针 DLL。

```powershell
$options = @('-SkipBuild', '-WithGeminiGirl', '-WithDSWhaleGirl', '-WithGPTDragonGirl',
             '-TestPersona', '-TestReload', '-TestBills')
pwsh -NoProfile -File .\scripts\ci-e2e.ps1 -RimWorld $game @options -WithAppearanceFixes
pwsh -NoProfile -File .\scripts\ci-e2e.ps1 -RimWorld $game @options
.\scripts\verify-workshop.ps1 -Candidate $rc -CoreOnly -ModsDirectory (Join-Path $game 'Mods')
```

测试使用 `%TEMP%\rimmate-ci-sandbox`，每次重置该测试目录的 RimMate 状态，不加载玩家存档。游戏可能轮转默认 Player.log。已有游戏进程时脚本不会启动第二个实例。

## 4　重新打包

从当前源码构建测试包，采用 [RimMate 预览图](../../RimMate/About/Preview.png)。复验通过后用 `-FromCandidate` 复制同一套文件生成发布清单。两次输出均须使用新目录。

```powershell
$stage = Join-Path $env:TEMP ('RimMate-test-' + [guid]::NewGuid())
.\scripts\package-workshop.ps1 -CoreOnly -Destination $stage
# 将 $stage\Mods\RimMate 复制到测试副本，使用第 3 节命令复验，-Candidate 指向 $stage。通过后执行下一行。
.\scripts\package-workshop.ps1 -CoreOnly -FromCandidate $stage
```

重新编译后按新清单复验。构建机需按 [build.ps1](../../build.ps1) 核对游戏、Harmony、RimTalk、.NET 和 Node 路径。

## 5　人工验收顺序

[历史三端实机接入记录](desktop.md)包含四条回信。仍需单独验证 Codex 桌面完全退出后的冷启动。

| 场景 | 通过标准 |
|---|---|
| 新客户端冷启动 | 关闭手工安装的同名副本，订阅下载后能加载。新配置不会自动拉起任何桌面程序。高级页可复制地址，勾选、取消、移除槽位、读档、禁用 Mod 都不改写客户端配置。核对[旧版脚本注意事项](desktop.md) |
| 真实桌面接入 | 逐个点击「配置 RimMate 接入」，核对定向问候，完成一次实时查询并在游戏内回复。同档重载沿用目标会话，读另一档不串消息。点击「移除 RimMate 接入」后检查应用、其他服务和已有会话。另验复制地址手动连接 |
| 聊天界面 | 两个群的未读、中文输入法、点名补全、头像定位和设置滚动在常用缩放下可用。RimTalk 真人对话无重复或错房间 |
| 调试对话 | 在测试档中让 Agent 根据上下文决定是否调试，检查可反复选址、离网建造和连续建造。确认玩家要求正常施工时仍走蓝图流程，明确拒绝时不调用调试 |
| 执行与安全 | 木材制燃料核实消耗，生产单完工入库，蓝图变成建筑，伤员降倍率后伤势正确，队友与商队误击拦截。验证第三方右键菜单 |
| 数据迁移 | 按[升级步骤](desktop.md#从-rimagent-升级)验证首次启动自动导入。已有新配置时，先预览再在测试副本应用合并。核对历史、绑定和外观开关。逐端重新配置并核对 `rimmate_health` 与 `rimmate_get_colony` 返回的身份 |
| 存档兼容 | 用副本核对新旧基因型、旧绑定、多地图、远行、载具、阵亡和换档。记录已有警告，比较重载前后的关系与小人 ID。不要在玩家主档做破坏性验证 |

