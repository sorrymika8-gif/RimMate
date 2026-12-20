# RimMate — AI 殖民者伙伴

![RimMate Cover](RimMate/About/Preview.png)

把外部 AI Agent 接入 **RimWorld 1.7**，让它附身你的殖民者，真正下场和你聊天、建家、干活、打袭击。

*当前仅支持简体中文，后续补充多语言本地化。*

---

## 它能做什么？

RimMate 通过本机 MCP 协议与 HTTP + SSE 接口，把 AI 从“只会发对话气泡的旁观者”变成真正参与原版玩法的伙伴殖民者——可直接绑定任意现有小人，支持单 AI 或多名 AI 同场协作，既能自主行动，也能听从你的指挥。

### 1. 多 AI 同群聊天
三名鼠族殖民者刚落地，在 RimMate 伙伴群里商量怎么安家。每位 AI 都可以绑定现有殖民者，也能加入殖民地大群。

![01-鼠族新家](docs/media/01-鼠族新家.gif)

### 2. 听令干活与日常采集
在伙伴群里点名雏菊，她会标记两棵柚木并动手砍树。咖啡豆也来帮忙，两人一共收获了 124 根原木。

![02-群聊伐木](docs/media/02-群聊伐木.gif)

### 3. 自主规划与建房施工
雏菊在空地上规划了一间 7×7 的木屋，门朝东，里面摆一张单人床。等她在群里报喜时，屋里已经多了一位不请自来的房客。

![03-木制单人宿舍](docs/media/03-木制单人宿舍.gif)

### 4. 换装、征召与出击作战
咖啡豆从开局物资里拾起鼠族轻弩，接受征召，到西南边的树林里瞄准野兽射击。

![04-拾弩征召射击](docs/media/04-拾弩征召射击.gif)

### 5. 施放主动技能并汇报结果
在「鼠托邦」，龙娘对蓝花楹施放了「教化」。这次蓝花楹没有改信，原信仰认可度从 68% 降到了 56%。

![05-龙娘教化蓝花楹](docs/media/05-龙娘教化蓝花楹.gif)

### 6. 外交通讯与按需 Debug 辅助
在「鼠托邦」的沙滩上，龙娘按玩家要求用 Debug 建起地热发电机和通讯台，通电后呼叫猪猡族的斯库阿-利波格联盟。

![06-地热供电与猪猡通讯](docs/media/06-地热供电与猪猡通讯.gif)

---

## 使用说明

1. **前置依赖**：先启用 [Harmony](https://steamcommunity.com/sharedfiles/filedetails/?id=2009463077) 和 [RimTalk](https://steamcommunity.com/sharedfiles/filedetails/?id=3551203752)（排在 RimMate 之前；如使用 Interaction Bubbles 也请排在前面）。
2. **一键配置桌面端**：新装默认关闭桌面联动。Windows 下进入 **Mod 设置 → RimMate → 桌面应用接入 → 高级**，点击「配置 RimMate 接入」即可为支持的桌面端配好连接。
3. **手动连接 MCP**：也可以在同一页面点击「复制 MCP 地址」（默认 `http://127.0.0.1:28080/mcp?agentId=default`），手动配置到其他本机 MCP 客户端（无需额外安装 Node.js）。
4. **开始游玩**：载入存档后按 `F8` 开关聊天窗口即可对话；想自定义小人性格，可直接用 RimTalk 原生人格编辑窗口修改并保存。
5. **卸载清理**：想彻底移除联动配置时，在对应槽位点「移除 RimMate 接入」，不会影响你的桌面应用和已有会话。

## 从 RimAgent 升级

1. 在 Mod 列表中停用旧核心，启用 `rimmate.core`。若使用角色包，请同时更新到支持 RimMate 的版本。保留原数据目录和存档备份。
2. 首次正常启动时，如果还没有 `RimMate/config.json`，核心会从可识别的 RimAgent v2 配置导入设置、绑定和对应的聊天、事件记录。旧文件保留，客户端注册和旧桌面会话关联不会自动迁移。
3. 已有新配置但缺少历史记录时，按[旧数据合并与槽位修复](docs/release/desktop.md#旧数据合并与槽位修复)先预览。只有需要恢复指定编号槽位和旧外观设置时，才在关闭游戏后执行 `pwsh -NoProfile -File .\scripts\migrate-rimagent.ps1 -RestoreKnownSlots -RestoreAppearance -Apply`。
4. 读档前，在每个要使用的桌面槽位核对 Agent ID，点「配置 RimMate 接入」，再刷新 MCP 或重启对应客户端。手动接入的客户端请更新服务名、工具名和桥接程序路径。读档后用 `rimmate_get_colony` 核对小人。

## 注意事项

- 在配置 RimMate 接入时，Mod 会向接入的 Harness 写入一个 `skill` 文件（及配套接入配置），用来帮助 Harness 正确使用 RimMate。
- 如果桌面端已启动而小人仍离线，先核对注册身份和角色绑定。只看到应用运行或消息入队时，按[桌面接入检查](docs/release/desktop.md#接入检查)排查。
- 六段 GIF 均为 RimWorld 实机录制。对话和指令按脚本演示，画面经过剪辑和加速，实际响应时间取决于模型和运行环境。
- 前四段录自全新的鼠族殖民地，未加载 AI 娘角色 Mod。最后两段录自「鼠托邦」，使用了独立的角色 Mod。RimMate 核心不包含这些角色。

## FAQ

- **Q：我想要 Agent 切换控制的角色怎么做？**
  直接在聊天栏告诉 Agent 切换到对应角色即可。
- **Q：支持中途加入（或移除）吗？**
  支持。RimMate 核心不向存档写入自定义数据，可直接中途加入现有存档，也支持中途移除（增删 Mod 前照例建议备份存档；如果绑定小人开了高血量倍率且正处于重伤状态，移除前建议先解绑或等伤势恢复）。
- **Q：是否兼容其他 Mod？**
  理论上兼容。本质上是通过 MCP 查询游戏内对应的行为接口，最坏的情况也就是找不到特定 Mod 的接口，或者对应指令让 Agent 无法执行而已。
- **Q：推荐什么模型？**
  自然是越高级越好。我使用的是 **Gemini 4 Neon**、**GPT-6.3 Astra** 以及 **DeepSeek V4.1F 1214**。
- **Q：Token 消耗情况如何？**
  说实话，我平时用的是 GPT Pro 和 Gemini Ultra 档位，本身没什么感知，具体消耗情况还需要大家实测反馈。
- **Q：所有 Harness 平台都可以接入吗？**
  不是。目前原生支持 **Codex**、**Antigravity（反重力）**、**DeepSeek Harness**。后续会继续支持其他 Harness 平台，但因为 Anthropic 封号严重，**Claude Code 暂没有接入计划**。
- **Q：绑定小人默认 30 倍血太肉了怎么办？**
  这是防 AI 反应慢暴毙的默认值。去 **Mod 设置 → RimMate → 小人数值倍率** 一键点「原版平衡 (全 1x)」或关掉总开关即可，解绑也会自动回落 1x。

---

## 开发与构建

### 目录结构

| 路径 | 说明 |
|---|---|
| `RimMate/` | 通用核心 Mod 源码与资源（PackageId: `rimmate.core`），含 `Source/`、`Bridge/`、`About/`、`Defs/`、`Textures/` |
| `RimMateMCP/` | 桌面端伴生脚本（`auto-connect.ps1`、`dsh-autoconnect.mjs`）与可选独立 Node stdio MCP 代理（`server.js`） |
| `.agents/skills/rimworld-play/` | 随包分发给 Harness 的陪玩技能文档 `SKILL.md` |
| `scripts/` | 打包、校验、离线测试与实机 E2E 脚本 |
| `tests/` | 离线单元测试与实机 E2E 回归套件 |
| `docs/workshop/` | 创意工坊定稿文案（Markdown & Steam BBCode） |
| `docs/release/` & `docs/audit/` | 发布清单、接口说明、验收记录与代码审查记录 |

### 从源码构建

需要 Windows、已安装 RimWorld 1.7（含 Harmony 与 RimTalk）、.NET SDK（用于 Roslyn 编译）以及系统自带 .NET Framework 4.x `csc.exe`（用于编译 `RimMateMcp.exe`）：

```powershell
# 仅编译核心（不安装到游戏目录）
.\build.ps1 -NoInstall -RimWorld "D:\SteamLibrary\steamapps\common\RimWorld"

# 编译并安装到游戏 Mods\RimMate 目录
.\build.ps1 -RimWorld "D:\SteamLibrary\steamapps\common\RimWorld"

# 如 Harmony / RimTalk 位于自定义路径，可显式传入：
.\build.ps1 -RimWorld "<RimWorld路径>" -HarmonyDll "<0Harmony.dll路径>" -RimTalkDll "<RimTalk.dll路径>"
```

### 测试与打包

```powershell
# 运行全部离线单元测试（PowerShell 7.4+ 与 Node.js）
pwsh -NoProfile -File .\scripts\test-harness.ps1

# 运行实机隔离沙盒 E2E（不要在游戏运行中执行）
.\scripts\ci-e2e.ps1 -WithoutBiotech

# 构建核心发布包（输出至 dist/，附带 SHA-256 清单）
pwsh -NoProfile -File .\scripts\package-workshop.ps1 -CoreOnly
```

查看[桌面接入](docs/release/desktop.md)、[工具与动作](docs/release/gameplay.md)和[打包复验](docs/release/workshop.md)。更名前的候选包与验收记录保存在[历史发布清单](docs/release/README.md)。
