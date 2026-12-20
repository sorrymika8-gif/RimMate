# RimAgent 离网调试实机测试

这个夹具仅用于独立的 RimWorld 1.7 快速开局。在临时地图上查找两块远离电网的空地后，夹具通过 RimAgent 的 `fixture_debug_sites` 事件报告坐标。它不发玩家消息、不绑定角色、不生成电线或建筑。两个脚本客户端通过正式的 MCP 桥执行全部调试动作。请勿将夹具加入发布包或正式游戏目录。

## 准备独立副本

在项目根目录使用 PowerShell 7.4。将 `$testGame` 指向已安装待测 RimAgent 核心的隔离游戏副本。

```powershell
$build = Join-Path $env:TEMP ('rimagent-chat-build-' + [guid]::NewGuid().ToString('N'))
$fixture = & .\tests\fixtures\ChatDebug\build.ps1 -OutputRoot $build -RimWorld $testGame -RimAgentDll (Join-Path $testGame 'Mods\RimAgent\Assemblies\RimAgent.dll')
$saveRoot = Join-Path $env:TEMP ('rimagent-chat-fixture-' + [guid]::NewGuid().ToString('N'))
```

将输出的 `ChatDebugFixture` 目录复制到隔离副本的 Mods 下。在新建的 `$saveRoot\Config\ModsConfig.xml` 中依次启用 Harmony、Core、RimTalk、RimAgent 和 `rimagent.tests.chatdebug`。不启用角色包。初始偏好设置为 `devMode=False`、`runInBackground=True`。使用全新的测试目录，保持 TEMP 不变。

选择一个空闲测试端口，例如 28446。用 `-quicktest -rimagent-test -rimagent-chat-fixture "-savedatafolder=$saveRoot" -rimagent-port=28446` 启动隔离副本。启动后在同一 PowerShell 环境中运行下列命令。

```powershell
$env:E2E_BRIDGE = Join-Path $testGame 'Mods\RimAgent\Companion\RimAgentMcp.exe'
$env:RIMAGENT_PORT = '28446'
$env:RIMAGENT_DATA_DIR = Join-Path $saveRoot 'RimAgent'
node tests/fixtures/ChatDebug/verify.mjs
```

## 验收

脚本核对两个客户端对应同一局游戏、夹具事件来自本次临时目录、历史中没有玩家发言。执行调试动作时只传动作名和操作参数。

| 场景 | 预期结果 |
| --- | --- |
| `default` 和 `gpt` 分别在两处空地反复预览，穿插越界预览和越界建造 | 越界请求失败后能直接重试。合法预览均返回 `hasPowerConnection=false`，无实际建筑，开发者模式保持关闭 |
| `default` 连续建两座通讯台 | 两个建筑 ID 不同。两端都能回读刚建好的通讯台及坐标，`powered` 和 `usable` 均为假。每次建造后开发者模式都恢复关闭 |
| 任一客户端在已有通讯台的位置再次预览或建造 | 返回占地错误。另一块可用空地仍能正常预览和建造 |
| 两个客户端轮流打开和关闭开发者模式 | 每次切换两端读到的状态一致，最终恢复关闭，最后一座通讯台仍可回读 |

该脚本只验证游戏接口行为。实际模型如何理解玩家意图、通讯台通电与势力通话另行测试。复测时使用新的临时目录。
