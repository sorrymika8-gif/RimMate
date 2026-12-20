# 聊天窗读档回归

此测试只在隔离的 RimWorld 1.7 快速开局中运行。构建脚本只编译独立探针，不启动游戏，也不向正式 Mod 目录写文件。

1. 运行 `$fixture = & .\tests\fixtures\ChatLauncher\build.ps1 -OutputRoot (Join-Path $env:TEMP ('rimagent-launcher-' + [guid]::NewGuid().ToString('N'))) -RimWorld $testGame`。把输出目录复制到隔离游戏的 Mods 下。
2. 在新的临时存档目录启用 Harmony、游戏本体、RimTalk、RimAgent，再加载 `rimagent.tests.chatlauncher`。RimAgent/config.json 设为 `{"autoStartHarness":false,"harnesses":[]}`。使用独立的 RimAgent 端口。
3. 给隔离游戏传入 `-quicktest -rimagent-ui-probe -savedatafolder=<独立目录> -rimagent-port=<测试端口>`。省略 `-rimagent-test`，使启动过程走正式的自动开窗逻辑。
4. 检查独立目录下的 `chat-launcher.txt`。预期出现 `ALL PASS`。可在另一个新目录的配置中明确设置 `"autoOpenChat":false`，启动时加上 `-rimagent-expect-closed`，再核对偏好是否生效。

常规测试验证首个聊天窗口完成绘制且中心可接收鼠标输入、关闭后连续 45 帧保持关闭、原生控制栏绘制聊天按钮，模拟该控件返回点击后验证实际回调开窗，再验证切换方法能够再次显示。关闭偏好测试从无窗口状态开始。探针未模拟真实按键或点击，也未验证玩家自定义界面布局。
