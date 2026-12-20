using System;
using System.Collections.Generic;
using System.Globalization;
using RimMate.Harness;
using RimWorld;
using UnityEngine;
using Verse;

namespace RimMate.Core
{
    public class RimMateMod : Mod
    {
        private enum SettingsTab
        {
            Harnesses = 0,
            PawnMultipliers = 1,
            Chat = 2,
        }

        private static readonly Color TabActiveBg = new Color(0.20f, 0.36f, 0.56f, 1f);
        private static readonly Color TabIdleBg = new Color(0.14f, 0.17f, 0.22f, 1f);
        private static readonly Color RowOddBg = new Color(0.11f, 0.13f, 0.17f, 0.72f);
        private static readonly Color RowEvenBg = new Color(0.14f, 0.17f, 0.22f, 0.72f);

        private SettingsTab activeTab = SettingsTab.Harnesses;
        private Vector2 harnessScrollPos = Vector2.zero;
        private Vector2 multScrollPos = Vector2.zero;
        private string portBuf;
        private readonly HashSet<string> expandedAdvanced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> registrationByKind = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, bool> managedByKind = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> multBuffers = new Dictionary<string, string>(StringComparer.Ordinal);
        private bool scannedOnce = false;

        public RimMateMod(ModContentPack content) : base(content)
        {
            AgentConfig.ModRootDir = content != null ? (content.RootDir ?? "") : "";
            AgentConfig.Initialize();
            portBuf = AgentConfig.Current.Port.ToString();
        }

        public override string SettingsCategory() => "RimMate";

        public override void WriteSettings()
        {
            base.WriteSettings();
            if (int.TryParse(portBuf, out int p) && p >= 1024 && p <= 65535)
            {
                if (p != AgentConfig.Current.Port)
                {
                    AgentConfig.Current.Port = p;
                    Messages.Message("[RimMate] 端口修改将在下次启动游戏时生效。", MessageTypeDefOf.NeutralEvent, false);
                }
            }
            else
            {
                portBuf = AgentConfig.Current.Port.ToString();
                Messages.Message("[RimMate] 端口范围为 1024 到 65535，已保留原设置。", MessageTypeDefOf.RejectInput, false);
            }

            if (AgentConfig.Current.PawnMultipliers == null)
                AgentConfig.Current.PawnMultipliers = new PawnMultiplierConfig();
            AgentConfig.Current.PawnMultipliers.Clamp();
            SyncMultiplierBuffers(AgentConfig.Current.PawnMultipliers);

            AgentConfig.Save();
            AgentPawnStats.ApplyRuntimeChanges(rescaleInjuries: true);
        }

        public override void DoSettingsWindowContents(Rect inRect)
        {
            RimMateConfigData cfg = AgentConfig.Current;
            if (cfg.PawnMultipliers == null) cfg.PawnMultipliers = new PawnMultiplierConfig();
            if (portBuf == null) portBuf = cfg.Port.ToString();
            if (!scannedOnce)
            {
                scannedOnce = true;
                InstalledAppLocator.GetSnapshot(forceRefresh: true);
            }

            // Top tab bar
            Rect tabBar = new Rect(inRect.x, inRect.y, inRect.width, 30f);
            float tabW = Math.Min(250f, (tabBar.width - 16f) / 3f);
            DrawTabButton(
                new Rect(tabBar.x, tabBar.y, tabW, 28f),
                "桌面应用接入 (MCP)",
                activeTab == SettingsTab.Harnesses,
                () => activeTab = SettingsTab.Harnesses);

            PawnMultiplierConfig pm = cfg.PawnMultipliers;
            string multTabLabel = pm.Enabled
                ? ("小人数值倍率（血量 " + FormatMultiplier(pm.HealthScale) + "x）")
                : "小人数值倍率（已关闭）";
            DrawTabButton(
                new Rect(tabBar.x + tabW + 8f, tabBar.y, tabW, 28f),
                tabW < 225f ? "小人数值倍率" : multTabLabel,
                activeTab == SettingsTab.PawnMultipliers,
                () =>
                {
                    activeTab = SettingsTab.PawnMultipliers;
                    SyncMultiplierBuffers(cfg.PawnMultipliers);
                });

            DrawTabButton(new Rect(tabBar.x + tabW * 2f + 16f, tabBar.y, tabW, 28f),
                "聊天与 RimTalk", activeTab == SettingsTab.Chat, () => activeTab = SettingsTab.Chat);

            Widgets.DrawLineHorizontal(inRect.x, inRect.y + 32f, inRect.width);

            Rect body = new Rect(inRect.x, inRect.y + 38f, inRect.width, inRect.height - 38f);
            if (activeTab == SettingsTab.Harnesses)
                DrawHarnessesTab(body, cfg);
            else if (activeTab == SettingsTab.Chat)
                DrawChatTab(body, cfg);
            else
                DrawPawnMultipliersTab(body, cfg);
        }

        private static void DrawTabButton(Rect rect, string label, bool selected, Action onClick)
        {
            Widgets.DrawBoxSolid(rect, selected ? TabActiveBg : TabIdleBg);
            Widgets.DrawHighlightIfMouseover(rect);
            TextAnchor oldAnchor = Text.Anchor;
            Text.Anchor = TextAnchor.MiddleCenter;
            GUI.color = selected ? Color.white : new Color(0.78f, 0.84f, 0.90f);
            Widgets.Label(rect, label);
            GUI.color = Color.white;
            Text.Anchor = oldAnchor;
            if (Widgets.ButtonInvisible(rect))
                onClick?.Invoke();
        }

        private static void DrawChatTab(Rect rect, RimMateConfigData cfg)
        {
            float y = rect.y + 8f;
            bool Option(string label, bool value)
            {
                Widgets.CheckboxLabeled(new Rect(rect.x, y, rect.width - 8f, 26f), label, ref value);
                y += 34f;
                return value;
            }
            cfg.AutoOpenChat = Option("读档自动打开聊天窗口（F8 可开关）", cfg.AutoOpenChat);
            cfg.AutoMarkRead = Option("滚动到最新消息时自动标记已读", cfg.AutoMarkRead);
            cfg.ShowAgentRoomBubbles = Option("AI 伙伴群默认显示地图气泡", cfg.ShowAgentRoomBubbles);
            cfg.UnifyRimTalkUi = Option("使用 RimMate 聊天窗口替换 RimTalk 的聊天入口", cfg.UnifyRimTalkUi);
            cfg.RimTalkWhenOffline = Option("绑定的伙伴全部离线时，允许 RimTalk 代答", cfg.RimTalkWhenOffline);
            cfg.AllowRimTalkReply = Option("允许伙伴在大群明确请求 RimTalk 回复（可能产生模型调用）", cfg.AllowRimTalkReply);
            cfg.EmitColonistChat = Option("向订阅者发送普通殖民者发言事件 colonist_chat", cfg.EmitColonistChat);
            Widgets.Label(new Rect(rect.x, y, rect.width - 8f, 80f),
                "大群发言默认只发消息。玩家可在标题栏单次请求小人回复。群内点名仅改变通知对象。");
        }

        private void DrawHarnessesTab(Rect inRect, RimMateConfigData cfg)
        {
            // Top summary & quick controls
            Rect topBar = new Rect(inRect.x, inRect.y, inRect.width, 66f);

            bool autoStart = cfg.AutoStartHarness;
            Widgets.CheckboxLabeled(
                new Rect(topBar.x, topBar.y, Math.Max(260f, topBar.width - 150f), 26f),
                "允许自动拉起已启用槽位（关闭后仅手动，触发条件见高级）",
                ref autoStart);
            cfg.AutoStartHarness = autoStart;

            if (Widgets.ButtonText(new Rect(topBar.xMax - 142f, topBar.y, 142f, 26f), "刷新应用列表"))
            {
                managedByKind.Clear();
                var snap = InstalledAppLocator.GetSnapshot(forceRefresh: true);
                int found = 0;
                foreach (var kvp in snap) if (kvp.Value.Installed) found++;
                Messages.Message("[RimMate] 已从系统应用列表刷新：检测到 " + found + " 个可用桌面应用", MessageTypeDefOf.NeutralEvent, false);
            }

            Widgets.Label(new Rect(topBar.x, topBar.y + 36f, 108f, 24f), "服务 / MCP 端口:");
            portBuf = Widgets.TextField(new Rect(topBar.x + 110f, topBar.y + 34f, 70f, 24f), portBuf);

            Widgets.Label(new Rect(topBar.x + 194f, topBar.y + 34f, Math.Max(180f, topBar.width - 194f), 24f),
                "按 F8 开关聊天窗口，收起后可点击地图右下角「聊天」。显示与回复选项见「聊天与 RimTalk」。");

            // Harness cards
            Rect listOuter = new Rect(inRect.x, inRect.y + 74f, inRect.width, inRect.height - 110f);
            float viewH = 8f;
            for (int i = 0; i < cfg.Harnesses.Count; i++)
            {
                HarnessConfig h = cfg.Harnesses[i];
                if (h == null) continue;
                bool adv = expandedAdvanced.Contains(h.Id ?? "");
                viewH += (adv ? 384f : 72f) + 8f;
            }
            viewH = Math.Max(listOuter.height, viewH);
            Rect viewRect = new Rect(0f, 0f, listOuter.width - 20f, viewH);

            Widgets.BeginScrollView(listOuter, ref harnessScrollPos, viewRect);
            float y = 4f;
            int removeIdx = -1;

            for (int i = 0; i < cfg.Harnesses.Count; i++)
            {
                HarnessConfig h = cfg.Harnesses[i];
                if (h == null) continue;

                string slotKey = h.Id ?? ("slot-" + i);
                bool advOpen = expandedAdvanced.Contains(slotKey);
                float cardH = advOpen ? 384f : 72f;

                Rect card = new Rect(0f, y, viewRect.width, cardH);
                Widgets.DrawMenuSection(card);
                Rect inner = card.ContractedBy(8f);

                InstalledDesktopApp appInfo = InstalledAppLocator.Resolve(h);
                bool appInstalled = appInfo.Installed;
                bool followsUpdate = appInstalled && !string.IsNullOrWhiteSpace(h.ExecutablePath) &&
                    !string.Equals(appInfo.ExecutablePath, h.ExecutablePath.Trim().Replace('/', '\\'), StringComparison.OrdinalIgnoreCase);
                bool running = HarnessManager.IsHarnessRunningCached(h);

                // Slot changes belong to RimMate. Never edit the desktop application's configuration.
                bool en = h.Enabled;
                GUI.color = appInstalled ? Color.white : new Color(0.62f, 0.65f, 0.70f);
                Widgets.CheckboxLabeled(new Rect(inner.x, inner.y, 195f, 24f), h.DisplayName ?? h.Id, ref en);
                GUI.color = Color.white;

                if (en != h.Enabled)
                {
                    if (en && (!appInstalled || !h.Supported))
                    {
                        Messages.Message("[RimMate] 未检测到 " + (h.DisplayName ?? h.Kind) + " 桌面应用。", MessageTypeDefOf.RejectInput, false);
                    }
                    else
                    {
                        h.Enabled = en;
                        if (!en)
                        {
                            CodexDesktopBridge.StopSlot(h);
                            RuntimeHost.ActiveColony?.Connections.Stop(h.Id ?? "");
                        }
                        AgentConfig.Save();
                    }
                }

                // Badges
                GUI.color = appInstalled ? new Color(0.55f, 0.95f, 0.65f) : new Color(0.92f, 0.52f, 0.45f);
                Rect instRect = new Rect(inner.x + 202f, inner.y + 2f, 78f, 22f);
                Widgets.Label(instRect, appInstalled ? "✓ 可启动" : "✗ 不可用");
                if (appInstalled)
                    TooltipHandler.TipRegion(instRect, (followsUpdate ? "已按应用名称跟随更新。原路径仍保留在高级设置中。\n" : "") +
                        appInfo.Source + "\n" + appInfo.ExecutablePath);

                GUI.color = running ? new Color(0.55f, 0.95f, 0.65f) : new Color(0.82f, 0.78f, 0.56f);
                Widgets.Label(new Rect(inner.x + 284f, inner.y + 2f, Math.Max(60f, inner.width - 464f), 22f), running ? "● 进程运行中" : "○ 未确认进程");
                GUI.color = Color.white;

                if (appInstalled && h.Enabled && Widgets.ButtonText(new Rect(inner.xMax - 172f, inner.y, 92f, 24f), "立即拉起"))
                {
                    AgentConfig.Save();
                    HarnessManager.TriggerSingleHarnessFromUi(RuntimeHost.ActiveColony, h);
                    Messages.Message("[RimMate] 已触发 " + h.DisplayName + " 同步", MessageTypeDefOf.NeutralEvent, false);
                }

                if (Widgets.ButtonText(new Rect(inner.xMax - 74f, inner.y, 74f, 24f), advOpen ? "高级 ▴" : "高级 ▾"))
                {
                    if (advOpen) expandedAdvanced.Remove(slotKey);
                    else
                    {
                        expandedAdvanced.Add(slotKey);
                        managedByKind.Remove(h.Kind ?? "");
                    }
                }

                // Row 2: Clean one-line summary (auto-detected path or status)
                string lastMessage = HarnessManager.GetStatusMessage(h.Id);
                GUI.color = new Color(0.72f, 0.82f, 0.92f);
                Text.Font = GameFont.Tiny;
                var colony = RuntimeHost.ActiveColony;
                string state = colony?.Connections.State(h.Id ?? "", colony.Agents.Get(h.EffectiveAgentId)?.IsOnline == true);
                string badge = state switch
                {
                    "connected" => "伙伴在线",
                    "connecting" => "等待伙伴接入",
                    "unconfirmed" => "未收到伙伴响应，重试已停止",
                    "offline" => "伙伴离线",
                    _ => "",
                };
                string summaryLine = (badge.Length > 0 ? badge + " | " : "") +
                    (string.IsNullOrEmpty(lastMessage) || lastMessage == "未检查" ? "" : lastMessage + " | ") +
                    (!h.Supported ? "不支持的应用类型 " + h.Kind + "，已保留此槽位" :
                     !appInstalled ? "启动路径不可用。可在高级设置指定本地 .exe，留空使用系统登记路径。" :
                     (followsUpdate ? "已跟随应用更新" : appInfo.Source) + "  " + appInfo.ExecutablePath);
                Widgets.Label(new Rect(inner.x, inner.y + 32f, inner.width, 22f), summaryLine);
                Text.Font = GameFont.Small;
                GUI.color = Color.white;

                // Optional collapsible Advanced section
                if (advOpen)
                {
                    string kind = h.Kind?.Trim().ToLowerInvariant();
                    bool isCodex = kind == "codex";
                    float r3 = inner.y + 62f;
                    Widgets.Label(new Rect(inner.x, r3 + 2f, 62f, 22f), "Agent ID:");
                    h.AgentId = Widgets.TextField(new Rect(inner.x + 64f, r3, 130f, 24f), h.AgentId ?? "");

                    GUI.color = new Color(0.68f, 0.76f, 0.85f);
                    Text.Font = GameFont.Tiny;
                    Widgets.Label(new Rect(inner.x + 206f, r3 + 4f, Math.Max(160f, inner.width - 206f), 20f),
                        isCodex ? "配置接入后，Codex 会自动允许所有 RimMate 工具。" :
                            "勾选只控制联动。下方两个接入按钮只管理 RimMate，不会移除应用。");
                    Text.Font = GameFont.Small;
                    GUI.color = Color.white;

                    float r4 = inner.y + 92f;
                    Widgets.Label(new Rect(inner.x, r4 + 2f, 62f, 22f), "启动路径:");
                    h.ExecutablePath = Widgets.TextField(new Rect(inner.x + 64f, r4, Math.Max(100f, inner.width - 172f), 24f), h.ExecutablePath ?? "");

                    if (Widgets.ButtonText(new Rect(inner.xMax - 100f, r4, 100f, 24f), "移除槽位"))
                        removeIdx = i;

                    float r5 = inner.y + 120f;
                    string mcpUrl = HarnessManager.BuildMcpUrl(h.EffectiveAgentId);
                    Rect urlRect = new Rect(inner.x, r5 + 2f, inner.width - 148f, 20f);
                    GUI.color = new Color(0.65f, 0.74f, 0.84f);
                    Text.Font = GameFont.Tiny;
                    Widgets.Label(urlRect, "MCP 地址  " + mcpUrl);
                    TooltipHandler.TipRegion(urlRect, mcpUrl);
                    Text.Font = GameFont.Small;
                    GUI.color = Color.white;
                    if (Widgets.ButtonText(new Rect(inner.xMax - 140f, r5, 140f, 24f), "复制 MCP 地址"))
                    {
                        GUIUtility.systemCopyBuffer = mcpUrl;
                        Messages.Message("[RimMate] 已复制 MCP 地址。", MessageTypeDefOf.NeutralEvent, false);
                    }

                    // Changes to a client's registration require an explicit click, independent of slot edits.
                    float r6 = inner.y + 150f;
                    Rect configure = new Rect(inner.x, r6, 162f, 26f);
                    Rect remove = new Rect(inner.x + 172f, r6, 162f, 26f);
                    string configureTip = "添加或更新此应用的 RimMate MCP 和配套接入文件，并启用当前槽位。同一应用的槽位共享配置。";
                    if (isCodex)
                        configureTip += "\nCodex 将自动允许此服务的所有工具，包括小人操作、建造、战斗和调试。其他 MCP 服务的审批设置不变。";
                    TooltipHandler.TipRegion(configure, configureTip);
                    TooltipHandler.TipRegion(remove, "只移除 RimMate 管理的接入并停用当前槽位。保留桌面应用、手动配置及会话。");
                    bool add = Widgets.ButtonText(configure, "配置 RimMate 接入");
                    bool clear = Widgets.ButtonText(remove, "移除 RimMate 接入");
                    if (add || clear)
                    {
                        string detail;
                        bool ok;
                        if (add && !appInstalled)
                        {
                            ok = false;
                            detail = "未检测到 " + (h.DisplayName ?? h.Kind) + " 桌面应用。";
                        }
                        else
                        {
                            ok = add ? HarnessManager.InstallLocalIntegration(h, out detail)
                                     : HarnessManager.DisableSlot(h, out detail);
                        }
                        if (ok)
                        {
                            h.Enabled = add;
                            AgentConfig.Save();
                        }
                        managedByKind.Remove(h.Kind ?? "");
                        Messages.Message("[RimMate] " + detail, ok ? MessageTypeDefOf.PositiveEvent : MessageTypeDefOf.RejectInput, false);
                    }
                    // IMGUI draws repeatedly. Read registration files once per application on expansion or refresh.
                    if (!managedByKind.TryGetValue(h.Kind ?? "", out bool managed))
                    {
                        managedByKind[h.Kind ?? ""] = managed = HarnessManager.IsIntegrationInstalled(h);
                        registrationByKind[h.Kind ?? ""] = managed ? HarnessManager.ManagedConnection(h) : "";
                    }
                    Text.Font = GameFont.Tiny;
                    string connection = managed ? registrationByKind[h.Kind ?? ""] : "";
                    bool mismatch = managed && connection.Contains(" · ") &&
                        !connection.EndsWith(" · " + h.EffectiveAgentId, StringComparison.OrdinalIgnoreCase);
                    if (mismatch) GUI.color = new Color(1f, 0.73f, 0.35f);
                    Widgets.Label(new Rect(inner.x + 344f, r6 + 4f, Math.Max(0f, inner.width - 344f), 20f),
                        mismatch ? "身份不符，当前接入 " + connection + "，请重新配置" :
                        managed ? "共享接入  " + connection : "未检测到托管接入，可手动复制地址");
                    GUI.color = Color.white;
                    Text.Font = GameFont.Small;

                    float third = inner.width / 3f;
                    bool Toggle(int row, int col, string label, bool value)
                    {
                        Widgets.CheckboxLabeled(new Rect(inner.x + col * third, r6 + row * 30f, third - 12f, 24f), label, ref value);
                        return value;
                    }
                    h.WakeOnLoad = Toggle(1, 0, "读档唤醒", h.WakeOnLoad);
                    h.WakeOnChat = Toggle(1, 1, "玩家消息唤醒", h.WakeOnChat);
                    h.WakeWhileListening = Toggle(1, 2, "已在监听也唤醒", h.WakeWhileListening);
                    h.AllowNewSession = Toggle(2, 0, "允许新建会话", h.AllowNewSession);
                    if (isCodex)
                        Widgets.Label(new Rect(inner.x + third, r6 + 62f, third - 12f, 24f), "会话忙时，提醒排队");
                    else if (kind is "antigravity" or "dsh")
                        h.NotifyBusy = Toggle(2, 1, "忙时也投递提醒", h.NotifyBusy);
                    h.Reconnect = Toggle(2, 2, "断线后重新接入", h.Reconnect);
                    Rect eventsLabel = new Rect(inner.x, r6 + 92f, 118f, 24f);
                    Widgets.Label(eventsLabel, "额外唤醒事件");
                    TooltipHandler.TipRegion(eventsLabel, "填写事件名，用逗号分隔。可选 agent_chat、threat_spotted、persona_changed、heartbeat 等。保留点名与自回声过滤。");
                    h.WakeEvents = Widgets.TextField(new Rect(inner.x + 120f, r6 + 90f, inner.width - 120f, 24f), h.WakeEvents ?? "");
                    Widgets.Label(new Rect(inner.x, r6 + 122f, 84f, 24f), "冷却秒数");
                    if (int.TryParse(Widgets.TextField(new Rect(inner.x + 86f, r6 + 120f, 64f, 24f), h.WakeCooldownSec.ToString()), out int cooldown))
                        h.WakeCooldownSec = Math.Max(0, cooldown);
                    Widgets.Label(new Rect(inner.x + 160f, r6 + 122f, 200f, 24f), "重试间隔秒数（空为关闭）");
                    h.RetrySeconds = Widgets.TextField(new Rect(inner.x + 360f, r6 + 120f, inner.width - 360f, 24f), h.RetrySeconds ?? "");
                    h.PreferHttp = Toggle(5, 0, "配置接入时直连 HTTP", h.PreferHttp);
                    if (kind is "dsh" or "codex")
                    {
                        Widgets.Label(new Rect(inner.x + third, r6 + 152f, 100f, 24f), "工具超时秒数");
                        if (int.TryParse(Widgets.TextField(new Rect(inner.x + third + 108f, r6 + 150f, third - 120f, 24f), h.ToolTimeoutSec.ToString()), out int timeout))
                            h.ToolTimeoutSec = timeout;
                    }
                    if (colony != null && h.AllowNewSession && Widgets.ButtonText(new Rect(inner.x + third * 2f, r6 + 150f, third - 12f, 24f), "下次新建会话"))
                    {
                        bool reset = AgentConfig.ForgetHarnessSession(colony, h);
                        if (reset)
                        {
                            CodexDesktopBridge.StopSlot(h);
                            colony.Connections.Stop(h.Id);
                        }
                        Messages.Message(reset ? "下次同步将新建会话，原会话保留。" : "当前存档没有此槽位的会话记录。", MessageTypeDefOf.NeutralEvent, false);
                    }
                    var candidates = InstalledAppLocator.Lookup(h.Kind).Candidates;
                    if (candidates.Count > 0 && !string.IsNullOrWhiteSpace(h.ExecutablePath))
                    {
                        var reset = new Rect(inner.x, r6 + 180f, 124f, 24f);
                        TooltipHandler.TipRegion(reset, "清空指定路径，使用系统登记的桌面程序。更新应用后自动识别。");
                        if (Widgets.ButtonText(reset, "恢复自动识别"))
                            h.ExecutablePath = "";
                    }
                    if (candidates.Count > 1)
                    {
                        int index = string.IsNullOrWhiteSpace(h.ExecutablePath) ? 0 :
                            candidates.FindIndex(a => string.Equals(a.ExecutablePath, h.ExecutablePath.Trim(), StringComparison.OrdinalIgnoreCase));
                        var candidate = candidates[(index + 1) % candidates.Count];
                        var adopt = new Rect(inner.x + 132f, r6 + 180f, inner.width - 132f, 24f);
                        TooltipHandler.TipRegion(adopt, candidate.Source + "\n" + candidate.ExecutablePath + "\n清空路径可恢复自动选择。");
                        if (Widgets.ButtonText(adopt, "采用候选 " + ((index + 1) % candidates.Count + 1) + "/" + candidates.Count +
                            "   " + candidate.Version + "   " + candidate.Source))
                            h.ExecutablePath = candidate.ExecutablePath;
                    }
                }

                y += cardH + 8f;
            }

            if (removeIdx >= 0)
            {
                var removed = cfg.Harnesses[removeIdx];
                removed.Enabled = false;
                CodexDesktopBridge.StopSlot(removed);
                RuntimeHost.ActiveColony?.Connections.Stop(removed.Id ?? "");
                expandedAdvanced.Remove(removed.Id ?? "");
                cfg.Harnesses.RemoveAt(removeIdx);
                AgentConfig.Save();
            }

            Widgets.EndScrollView();

            // Bottom subtle multi-slot add buttons
            Rect footer = new Rect(inRect.x, inRect.yMax - 28f, inRect.width, 26f);
            GUI.color = new Color(0.75f, 0.82f, 0.90f);
            Widgets.Label(new Rect(footer.x, footer.y + 3f, 150f, 22f), "多开槽位（可选）：");
            GUI.color = Color.white;

            // Recreating the first slot must keep its usual pawn identity. Only
            // additional slots (or an occupied ID) need a numbered identity.
            void AddSlot(HarnessConfig slot, string prefix)
            {
                int idx = HarnessManager.NextSlotNumber(cfg.Harnesses, slot.Kind, prefix);
                slot.Id = slot.Kind + "-" + idx;
                if (cfg.Harnesses.Exists(other => other != null &&
                    (string.Equals(other.Kind?.Trim(), slot.Kind, StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(other.EffectiveAgentId, slot.AgentId, StringComparison.OrdinalIgnoreCase))))
                    slot.AgentId = prefix + "-" + idx;
                slot.DisplayName += " #" + idx;
                cfg.Harnesses.Add(slot);
                AgentConfig.Save();
            }
            if (Widgets.ButtonText(new Rect(footer.x + 150f, footer.y, 120f, 24f), "+ Antigravity"))
                AddSlot(AgentConfig.CreateDefaultAntigravityHarness(), "agent");
            if (Widgets.ButtonText(new Rect(footer.x + 276f, footer.y, 138f, 24f), "+ DeepSeek Harness"))
                AddSlot(AgentConfig.CreateDefaultDshHarness(), "deepseek");
            if (Widgets.ButtonText(new Rect(footer.x + 420f, footer.y, 110f, 24f), "+ Codex"))
                AddSlot(AgentConfig.CreateDefaultCodexHarness(), "gpt");
        }

        private void DrawPawnMultipliersTab(Rect inRect, RimMateConfigData cfg)
        {
            PawnMultiplierConfig m = cfg.PawnMultipliers;
            bool changed = false;

            // Top controls & quick presets
            Rect topBar = new Rect(inRect.x, inRect.y, inRect.width, 66f);

            bool enabled = m.Enabled;
            Widgets.CheckboxLabeled(new Rect(topBar.x, topBar.y, 240f, 26f), "启用 Agent 小人数值倍率", ref enabled);
            if (enabled != m.Enabled)
            {
                m.Enabled = enabled;
                changed = true;
            }

            Rect scopeHintRect = new Rect(topBar.x + 252f, topBar.y + 4f, Math.Max(220f, topBar.width - 252f), 22f);
            GUI.color = new Color(0.72f, 0.82f, 0.92f);
            Text.Font = GameFont.Tiny;
            Widgets.Label(scopeHintRect, "仅对当前被 Agent 绑定控制的小人生效，切走或解绑自动回落 1x（角色 Mod 可自行配置是否保留）");
            Text.Font = GameFont.Small;
            GUI.color = Color.white;

            // Preset buttons row
            float py = topBar.y + 34f;
            Widgets.Label(new Rect(topBar.x, py + 2f, 74f, 22f), "快捷预设:");

            if (Widgets.ButtonText(new Rect(topBar.x + 76f, py, 146f, 24f), "默认 (30x血 / 其余1x)"))
            {
                m.ResetToDefault();
                SyncMultiplierBuffers(m);
                changed = true;
            }
            if (Widgets.ButtonText(new Rect(topBar.x + 228f, py, 126f, 24f), "原版平衡 (全 1x)"))
            {
                m.ResetToVanillaOneX();
                SyncMultiplierBuffers(m);
                changed = true;
            }
            if (Widgets.ButtonText(new Rect(topBar.x + 360f, py, 100f, 24f), "轻松陪玩"))
            {
                m.ApplyCompanionBoostPreset();
                SyncMultiplierBuffers(m);
                changed = true;
            }

            GUI.color = new Color(0.68f, 0.78f, 0.88f);
            Text.Font = GameFont.Tiny;
            Widgets.Label(new Rect(topBar.x + 472f, py + 4f, Math.Max(100f, topBar.width - 472f), 20f),
                "拖动滑块或在右侧直接输入任意倍率（支持超出滑块上限）");
            Text.Font = GameFont.Small;
            GUI.color = Color.white;

            // Scrollable multiplier rows
            Rect listOuter = new Rect(inRect.x, inRect.y + 72f, inRect.width, inRect.height - 104f);
            const int RowCount = 10;
            const float RowH = 44f;
            const float RowGap = 4f;
            float viewH = Math.Max(listOuter.height, RowCount * (RowH + RowGap) + 8f);
            Rect viewRect = new Rect(0f, 0f, listOuter.width - 20f, viewH);

            Widgets.BeginScrollView(listOuter, ref multScrollPos, viewRect);
            float y = 2f;
            int rowIdx = 0;

            float health = m.HealthScale;
            if (DrawMultiplierRow(viewRect.width, ref y, rowIdx++, m.Enabled, "HealthScale",
                "生命值倍率", "默认 30x",
                "缩放各身体部位的最大生命值（Pawn.HealthScale）。原先在角色 Mod 中写死为 30 倍，现可自由调节（0.1x ~ 500x）。降低倍率时会自动按比例安全缩放当前已受伤部位，不会导致小人暴毙。",
                ref health, 0.5f, 100f, 0.5f, 0.1f, 500f, 1.0f, higherIsBetter: true))
            {
                m.HealthScale = health;
                changed = true;
            }

            float incomingDmg = m.IncomingDamage;
            if (DrawMultiplierRow(viewRect.width, ref y, rowIdx++, m.Enabled, "IncomingDamage",
                "受到伤害倍率", "越低越肉",
                "缩放小人承受的所有伤害（IncomingDamageFactor）。例如 0.5x 表示减伤 50%，0.1x 表示仅受 10% 伤害，2x 表示承受双倍伤害（0.01x ~ 10x）。",
                ref incomingDmg, 0.05f, 5.0f, 0.05f, 0.01f, 10f, 1.0f, higherIsBetter: false))
            {
                m.IncomingDamage = incomingDmg;
                changed = true;
            }

            float outgoingDmg = m.OutgoingDamage;
            if (DrawMultiplierRow(viewRect.width, ref y, rowIdx++, m.Enabled, "OutgoingDamage",
                "输出伤害倍率", m.MeleeDamage.HasValue || m.RangedDamage.HasValue ? "已设置单项倍率" : "近战 + 远程",
                "近战和远程弹道伤害的默认倍率（0.1x ~ 100x）。配置文件中的 meleeDamage、rangedDamage 分别优先，滑块只影响未单独设置的项目。切换快捷预设会清除单项设置。",
                ref outgoingDmg, 0.25f, 10.0f, 0.05f, 0.1f, 100f, 1.0f, higherIsBetter: true))
            {
                m.OutgoingDamage = outgoingDmg;
                changed = true;
            }

            float atkSpd = m.AttackSpeed;
            if (DrawMultiplierRow(viewRect.width, ref y, rowIdx++, m.Enabled, "AttackSpeed",
                "攻击速度倍率", m.MeleeSpeed.HasValue || m.RangedSpeed.HasValue || m.AimSpeed.HasValue ? "已设置单项倍率" : "冷却 ÷ 倍率",
                "近战冷却、远程冷却和瞄准用时分别除以倍率（0.1x ~ 20x）。配置文件中的 meleeSpeed、rangedSpeed、aimSpeed 分别优先，滑块只影响未单独设置的项目。切换快捷预设会清除单项设置。",
                ref atkSpd, 0.25f, 5.0f, 0.05f, 0.1f, 20f, 1.0f, higherIsBetter: true))
            {
                m.AttackSpeed = atkSpd;
                changed = true;
            }

            float moveSpd = m.MoveSpeed;
            if (DrawMultiplierRow(viewRect.width, ref y, rowIdx++, m.Enabled, "MoveSpeed",
                "移动速度倍率", "MoveSpeed",
                "缩放小人的步行与战斗机动速度（MoveSpeed）（0.1x ~ 20x）。",
                ref moveSpd, 0.25f, 5.0f, 0.05f, 0.1f, 20f, 1.0f, higherIsBetter: true))
            {
                m.MoveSpeed = moveSpd;
                changed = true;
            }

            float workSpd = m.WorkSpeed;
            if (DrawMultiplierRow(viewRect.width, ref y, rowIdx++, m.Enabled, "WorkSpeed",
                "全局工作速度倍率", "建造/挖矿/制作等",
                "缩放小人的全局工作速度（WorkSpeedGlobal），覆盖建造、挖矿、种植、烹饪、锻造、裁缝、手工制作等全部劳作（0.1x ~ 100x）。",
                ref workSpd, 0.25f, 10.0f, 0.05f, 0.1f, 100f, 1.0f, higherIsBetter: true))
            {
                m.WorkSpeed = workSpd;
                changed = true;
            }

            float researchSpd = m.ResearchSpeed;
            if (DrawMultiplierRow(viewRect.width, ref y, rowIdx++, m.Enabled, "ResearchSpeed",
                "研究速度倍率", "额外叠加",
                "缩放研究与扫描速度（ResearchSpeed），会在全局工作速度倍率的基础上额外叠加（0.1x ~ 100x）。",
                ref researchSpd, 0.25f, 10.0f, 0.05f, 0.1f, 100f, 1.0f, higherIsBetter: true))
            {
                m.ResearchSpeed = researchSpd;
                changed = true;
            }

            float carryCap = m.CarryingCapacity;
            if (DrawMultiplierRow(viewRect.width, ref y, rowIdx++, m.Enabled, "CarryingCapacity",
                "搬运负重倍率", "单次搬运量",
                "缩放小人单次可搬运物资的上限（CarryingCapacity）（0.1x ~ 100x）。",
                ref carryCap, 0.25f, 10.0f, 0.05f, 0.1f, 100f, 1.0f, higherIsBetter: true))
            {
                m.CarryingCapacity = carryCap;
                changed = true;
            }

            float learnSpd = m.LearningSpeed;
            if (DrawMultiplierRow(viewRect.width, ref y, rowIdx++, m.Enabled, "LearningSpeed",
                "技能学习倍率", "经验获取速度",
                "缩放所有技能的经验获取速率（GlobalLearningFactor）（0.1x ~ 100x）。",
                ref learnSpd, 0.25f, 10.0f, 0.05f, 0.1f, 100f, 1.0f, higherIsBetter: true))
            {
                m.LearningSpeed = learnSpd;
                changed = true;
            }

            float healImm = m.HealingAndImmunity;
            if (DrawMultiplierRow(viewRect.width, ref y, rowIdx++, m.Enabled, "HealingAndImmunity",
                "恢复与免疫倍率", m.Healing.HasValue || m.Immunity.HasValue ? "已设置单项倍率" : "自愈 + 抗病",
                "伤口自然愈合和疾病免疫产生速度的默认倍率（0.1x ~ 100x）。配置文件中的 healing、immunity 分别优先，滑块只影响未单独设置的项目。切换快捷预设会清除单项设置。",
                ref healImm, 0.25f, 10.0f, 0.05f, 0.1f, 100f, 1.0f, higherIsBetter: true))
            {
                m.HealingAndImmunity = healImm;
                changed = true;
            }

            Widgets.EndScrollView();

            if (changed)
            {
                m.Clamp();
                AgentPawnStats.ApplyRuntimeChanges(rescaleInjuries: false);
            }

            // Bottom live scope preview footer
            Rect footer = new Rect(inRect.x, inRect.yMax - 26f, inRect.width, 24f);
            Text.Font = GameFont.Tiny;
            GUI.color = new Color(0.72f, 0.84f, 0.94f);
            string footerText;
            if (Current.ProgramState == ProgramState.Playing)
            {
                List<string> affected = AgentPawnStats.ListCurrentlyAffectedPawnNames();
                footerText = affected.Count > 0
                    ? ("当前生效小人（" + affected.Count + "）：" + string.Join("、", affected) + "  |  调整即时生效，关闭设置自动保存")
                    : (m.Enabled
                        ? "当前存档暂无生效小人（绑定 Agent 控制任意殖民者后自动生效）  |  关闭设置自动保存"
                        : "数值倍率总开关已关闭，所有小人使用原版 1x 基准  |  关闭设置自动保存");
            }
            else
            {
                footerText = "当前位于主菜单，进档后将按以上设置自动对目标小人实时生效  |  关闭设置自动保存";
            }
            Widgets.Label(footer, footerText);
            Text.Font = GameFont.Small;
            GUI.color = Color.white;
        }

        private bool DrawMultiplierRow(
            float width,
            ref float y,
            int rowIndex,
            bool masterEnabled,
            string key,
            string title,
            string subtitle,
            string tooltip,
            ref float value,
            float sliderMin,
            float sliderMax,
            float sliderStep,
            float hardMin,
            float hardMax,
            float resetValue,
            bool higherIsBetter)
        {
            const float RowH = 44f;
            Rect row = new Rect(0f, y, width, RowH);
            Widgets.DrawBoxSolid(row, (rowIndex % 2 == 0) ? RowEvenBg : RowOddBg);
            Widgets.DrawHighlightIfMouseover(row);
            TooltipHandler.TipRegion(row, tooltip);

            Rect inner = row.ContractedBy(8f, 5f);
            bool modified = false;

            float dim = masterEnabled ? 1f : 0.55f;

            // Left label block
            float labelW = 196f;
            GUI.color = new Color(1f, 1f, 1f, dim);
            Widgets.Label(new Rect(inner.x, inner.y, labelW, 20f), title);

            Text.Font = GameFont.Tiny;
            GUI.color = new Color(0.66f, 0.76f, 0.86f, dim);
            Widgets.Label(new Rect(inner.x, inner.y + 18f, labelW, 16f), subtitle);
            Text.Font = GameFont.Small;

            // Right numeric controls block
            float rightW = 152f;
            float sliderX = inner.x + labelW + 10f;
            float sliderW = Math.Max(120f, inner.width - labelW - rightW - 22f);

            // Slider (clamped view; only writes back if user actually moved slider so >sliderMax typed values stay intact)
            GUI.color = new Color(1f, 1f, 1f, dim);
            float sliderCur = Mathf.Clamp(value, sliderMin, sliderMax);
            float sliderNext = Widgets.HorizontalSlider(
                new Rect(sliderX, inner.y + 8f, sliderW, 22f),
                sliderCur,
                sliderMin,
                sliderMax,
                middleAlignment: true,
                label: null,
                leftAlignedLabel: FormatMultiplier(sliderMin) + "x",
                rightAlignedLabel: FormatMultiplier(sliderMax) + "x",
                roundTo: sliderStep);

            if (!Mathf.Approximately(sliderNext, sliderCur))
            {
                value = Mathf.Clamp(sliderNext, hardMin, hardMax);
                multBuffers[key] = FormatMultiplier(value);
                modified = true;
            }

            // Direct numeric TextField
            if (!multBuffers.TryGetValue(key, out string buf) || buf == null)
            {
                buf = FormatMultiplier(value);
                multBuffers[key] = buf;
            }

            float rightX = inner.xMax - rightW;
            Color valueColor = GetValueHighlightColor(value, higherIsBetter, dim);
            GUI.color = valueColor;
            string nextBuf = Widgets.TextField(new Rect(rightX, inner.y + 5f, 68f, 24f), buf);
            if (nextBuf != buf)
            {
                multBuffers[key] = nextBuf;
                if (float.TryParse(nextBuf.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float parsed)
                    && !float.IsNaN(parsed) && !float.IsInfinity(parsed) && parsed > 0f)
                {
                    float clamped = Mathf.Clamp(parsed, hardMin, hardMax);
                    if (!Mathf.Approximately(clamped, value))
                    {
                        value = clamped;
                        modified = true;
                    }
                }
            }

            Widgets.Label(new Rect(rightX + 72f, inner.y + 7f, 18f, 22f), "x");
            GUI.color = new Color(1f, 1f, 1f, dim);

            Rect resetRect = new Rect(rightX + 94f, inner.y + 5f, 56f, 24f);
            if (Widgets.ButtonText(resetRect, FormatMultiplier(resetValue) + "x"))
            {
                if (!Mathf.Approximately(value, resetValue))
                {
                    value = resetValue;
                    modified = true;
                }
                multBuffers[key] = FormatMultiplier(resetValue);
            }
            TooltipHandler.TipRegion(resetRect, "恢复原版基准 " + FormatMultiplier(resetValue) + "x");

            GUI.color = Color.white;
            y += RowH + 4f;
            return modified;
        }

        private static Color GetValueHighlightColor(float val, bool higherIsBetter, float alpha)
        {
            if (Mathf.Approximately(val, 1.0f))
                return new Color(1f, 1f, 1f, alpha);

            bool isBuff = higherIsBetter ? (val > 1.0f) : (val < 1.0f);
            return isBuff
                ? new Color(0.55f, 0.94f, 0.72f, alpha)
                : new Color(0.98f, 0.78f, 0.45f, alpha);
        }

        private void SyncMultiplierBuffers(PawnMultiplierConfig m)
        {
            if (m == null) return;
            multBuffers["HealthScale"] = FormatMultiplier(m.HealthScale);
            multBuffers["IncomingDamage"] = FormatMultiplier(m.IncomingDamage);
            multBuffers["OutgoingDamage"] = FormatMultiplier(m.OutgoingDamage);
            multBuffers["AttackSpeed"] = FormatMultiplier(m.AttackSpeed);
            multBuffers["MoveSpeed"] = FormatMultiplier(m.MoveSpeed);
            multBuffers["WorkSpeed"] = FormatMultiplier(m.WorkSpeed);
            multBuffers["ResearchSpeed"] = FormatMultiplier(m.ResearchSpeed);
            multBuffers["CarryingCapacity"] = FormatMultiplier(m.CarryingCapacity);
            multBuffers["LearningSpeed"] = FormatMultiplier(m.LearningSpeed);
            multBuffers["HealingAndImmunity"] = FormatMultiplier(m.HealingAndImmunity);
        }

        private static string FormatMultiplier(float v)
        {
            return v.ToString("0.##", CultureInfo.InvariantCulture);
        }
    }
}
