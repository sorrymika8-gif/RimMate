using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text.RegularExpressions;
using HarmonyLib;
using RimMate.Core;
using RimMate.Domain;
using RimMate.Memory;
using RimTalk.UI;
using RimWorld;
using UnityEngine;
using Verse;

namespace RimMate.UI
{
    internal sealed class ChatRoomWindow : Window
    {
        private const string InputControlName = "RimMateChatInputField";
        private const float MinWindowW = 400f;
        private const float MinWindowH = 520f;
        private const float DefaultTopInset = 40f;
        private const float AvatarSize = 48f;
        private static readonly Regex RichMentionHighlight = new Regex(@"(@[^\s@，。！？、,:;；()\[\]{}""'<>]+)", RegexOptions.Compiled);

        // Cached UnityEngine.GUI private caret fields in RimWorld 1.7 (UnityStubs) so programmatic
        // @mention insertion/completion moves the real blinking caret cleanly without select-all flicker.
        private static readonly FieldInfo GuiCaretIndexField = AccessTools.Field(typeof(GUI), "_caretIndex");
        private static readonly FieldInfo GuiSelectAnchorField = AccessTools.Field(typeof(GUI), "_selectAnchor");
        private static readonly FieldInfo GuiSyncedEditorIdField = AccessTools.Field(typeof(GUI), "_syncedEditorId");
        private static readonly FieldInfo GuiSyncedCaretField = AccessTools.Field(typeof(GUI), "_syncedCaret");
        private static readonly FieldInfo GuiSyncedAnchorField = AccessTools.Field(typeof(GUI), "_syncedAnchor");
        private static readonly FieldInfo GuiSelectAllOnFocusIdField = AccessTools.Field(typeof(GUI), "_selectAllOnFocusId");
        private static readonly FieldInfo GuiNameToIdField = AccessTools.Field(typeof(GUI), "_nameToId");

        private string currentRoom = ChatRoomService.RoomAgents;
        private string inputText = "";
        private Vector2 msgScroll = Vector2.zero;
        private Vector2 memberScroll = Vector2.zero;
        private long lastSeenChatVersion = -1;
        private bool scrollToBottomNext = true;
        private int mentionSelectedIdx = 0;
        private int mentionOffset;
        private bool requestReplyOnce;
        private int historyOffset;
        private int cachedOffset = -1;
        private bool viewingLatest = true;
        private List<ChatRecord> feedPage;
        private const int HistoryPageSize = 120;
        private bool inputActive = false;
        private int inputActivatedFrame = -1;
        private int lastExitedInputFrame = -1;
        private bool focusInputNext = false;
        private int cachedInputControlId = 0;
        private int lastCaretIndex = 0;
        private int pendingCaretIndex = -1;
        private int pendingCaretFrames = 0;
        private Rect preferredRect; // Keep temporary command-bar clearance out of saved bounds.
        private bool isDraggingWindow = false;
        private Vector2 dragStartMouseUi = Vector2.zero;
        private Vector2 dragStartWinPos = Vector2.zero;
        private float dragStartPreferredY;
        private bool isResizingWindow = false;
        private Vector2 resizeStartMouseUi = Vector2.zero;
        private Vector2 resizeStartSize = Vector2.zero;

        public bool IsInputActive => inputActive;
        public int LastExitedInputFrame => lastExitedInputFrame;

        private static readonly Color BgWindow = new Color(0.08f, 0.10f, 0.13f, 0.96f);
        private static readonly Color BgTitleBar = new Color(0.13f, 0.17f, 0.24f, 1f);
        private static readonly Color BgHeader = new Color(0.11f, 0.14f, 0.19f, 1f);
        private static readonly Color BgTabActive = new Color(0.20f, 0.36f, 0.56f, 1f);
        private static readonly Color BgTabIdle = new Color(0.14f, 0.17f, 0.22f, 1f);
        private static readonly Color BgMemberBar = new Color(0.10f, 0.12f, 0.16f, 1f);
        private static readonly Color BgFeed = new Color(0.07f, 0.09f, 0.12f, 1f);
        private static readonly Color BgBubblePlayer = new Color(0.17f, 0.42f, 0.64f, 0.96f);
        private static readonly Color BgBubbleOther = new Color(0.16f, 0.19f, 0.25f, 0.96f);
        private static readonly Color BgPopup = new Color(0.12f, 0.15f, 0.21f, 0.98f);
        private static readonly Color BadgeRed = new Color(0.88f, 0.24f, 0.28f, 1f);

        public override Vector2 InitialSize => new Vector2(MinWindowW, MinWindowH);
        protected override float Margin => 6f;

        public ChatRoomWindow()
        {
            doCloseX = false;
            draggable = false; // Handled directly via title-bar screen-space drag for 100% reliable smooth dragging
            resizeable = false; // Handled directly via bottom-right resize grip with strict MinWindowW x MinWindowH floor
            preventCameraMotion = false;
            absorbInputAroundWindow = false;
            focusWhenOpened = false;
            closeOnClickedOutside = false;
            closeOnCancel = false;
            closeOnAccept = false;
            grayOutIfOtherDialogOpen = false;
            // Clicks bring a window to the front of its layer. Stay below GameUI even after a click.
            layer = WindowLayer.GameUI - 1;
            shadowAlpha = 0.6f;
        }

        public static bool IsAnyInputActivelyFocused()
        {
            ChatRoomWindow win = FindOpen();
            if (win == null || !win.inputActive) return false;
            if (Find.WindowStack != null && !Find.WindowStack.GetsInput(win)) return false;
            return true;
        }

        public void ActivateInputFromHotkey()
        {
            EnterInputMode((inputText ?? "").Length);
        }

        public static ChatRoomWindow FindOpen()
        {
            if (Find.WindowStack == null) return null;
            return Find.WindowStack.WindowOfType<ChatRoomWindow>();
        }

        public static ChatRoomWindow EnsureOpen()
        {
            if (Find.WindowStack == null) return null;
            ChatRoomWindow existing = FindOpen();
            if (existing != null) return existing;
            var win = new ChatRoomWindow();
            Find.WindowStack.Add(win);
            return win;
        }

        public static void Toggle()
        {
            if (Find.WindowStack == null) return;
            ChatRoomWindow existing = FindOpen();
            if (existing != null)
            {
                existing.Close(doCloseSound: false);
                return;
            }
            Find.WindowStack.Add(new ChatRoomWindow());
        }

        /// <summary>
        /// Unified entry point called when the player clicks RimTalk's pawn Chat or Colony Announcement button:
        /// opens the mobile chatroom, switches to the matching room, inserts @target, and moves caret to end.
        /// </summary>
        public static void OpenForRimTalkTarget(ColonySession col, Pawn targetPawn, bool isAnnouncement)
        {
            ChatRoomWindow win = EnsureOpen();
            if (win == null) return;

            if (isAnnouncement || targetPawn == null)
            {
                win.SwitchRoom(ChatRoomService.RoomColony);
                win.EnterInputMode(win.inputText.Length);
                return;
            }

            var bound = col?.Agents.FindAllByPawn(targetPawn);
            if (bound != null && bound.Count != 0)
            {
                win.SwitchRoom(ChatRoomService.RoomAgents);
                foreach (var agent in bound) win.PrefillMentionIfAbsent("agent:" + Uri.EscapeDataString(agent.AgentId));
            }
            else
            {
                win.SwitchRoom(ChatRoomService.RoomColony);
                win.PrefillMentionIfAbsent("pawn:" + targetPawn.ThingID);
            }
        }

        private void PrefillMentionIfAbsent(string token)
        {
            if (string.IsNullOrWhiteSpace(token))
            {
                EnterInputMode(inputText.Length);
                return;
            }
            string mention = "@" + token;
            if (!ChatRoomService.ContainsMention(inputText, token))
            {
                string sep = (inputText.Length > 0 && !inputText.EndsWith(" ", StringComparison.Ordinal)) ? " " : "";
                inputText = inputText + sep + mention + " ";
            }
            EnterInputMode(inputText.Length);
        }

        protected override void SetInitialSizeAndPosition()
        {
            RimMateConfigData cfg = AgentConfig.Current;
            float maxW = Math.Max(MinWindowW, Verse.UI.screenWidth - 24f);
            float maxH = Math.Max(MinWindowH, Verse.UI.screenHeight - 60f);
            float w = cfg.ChatWindowW >= MinWindowW ? Mathf.Clamp(cfg.ChatWindowW, MinWindowW, maxW) : MinWindowW;
            float h = cfg.ChatWindowH >= MinWindowH ? Mathf.Clamp(cfg.ChatWindowH, MinWindowH, maxH) : Math.Min(MinWindowH, maxH);
            // Default to bottom-left above the main tab bar (matching RimTalk's native position)
            float defaultX = 16f;
            float defaultY = Math.Max(DefaultTopInset, Verse.UI.screenHeight - h - 46f);
            float x = cfg.ChatWindowX >= 0f ? Mathf.Clamp(cfg.ChatWindowX, 8f, Math.Max(8f, Verse.UI.screenWidth - w - 8f)) : defaultX;
            float y = cfg.ChatWindowY >= 0f ? Mathf.Clamp(cfg.ChatWindowY, 8f, Math.Max(8f, Verse.UI.screenHeight - h - 44f)) : defaultY;
            preferredRect = new Rect(x, y, w, h);
            UpdateWindowBounds();
        }

        public override void PreOpen()
        {
            base.PreOpen();
            RimMateConfigData cfg = AgentConfig.Current;
            currentRoom = ChatRoomService.NormalizeRoom(cfg.LastChatRoom, ChatRoomService.RoomAgents);
            ChatRoomService.ActiveUiRoom = null;
            ColonySession col = RuntimeHost.ActiveColony;
            if (col != null)
            {
                ChatRoomService.SyncExistingRimTalkHistory(col);
            }
            scrollToBottomNext = true;
            lastSeenChatVersion = -1;
            ExitInputMode();
        }

        public override void PostClose()
        {
            ExitInputMode();
            base.PostClose();
            ChatRoomService.ActiveUiRoom = null;
            SaveWindowBounds();
        }

        public override void Notify_ClickOutsideWindow()
        {
            base.Notify_ClickOutsideWindow();
            if (inputActive)
                ExitInputMode();
        }

        public override void ExtraOnGUI()
        {
            base.ExtraOnGUI();
            // Architect draws its command grid in ExtraOnGUI, before lower layers run.
            UpdateWindowBounds();
            if (!inputActive) return;

            if (Find.WindowStack != null && !Find.WindowStack.GetsInput(this))
            {
                ExitInputMode();
                return;
            }

            if (Time.frameCount == inputActivatedFrame) return;

            Event ev = Event.current;
            Vector2 mouseUi = Verse.UI.MousePositionOnUIInverted;
            bool clickedOutside = (ev != null && ev.rawType == EventType.MouseDown && !windowRect.Contains(mouseUi))
                || ((Input.GetMouseButtonDown(0) || Input.GetMouseButtonDown(1) || Input.GetMouseButtonDown(2))
                    && !windowRect.Contains(mouseUi));
            if (clickedOutside)
            {
                ExitInputMode();
                return;
            }

            if (ev != null && ev.type == EventType.KeyDown && ev.keyCode == KeyCode.Escape && !IsImeComposing())
            {
                ExitInputMode();
                ev.Use();
            }
        }

        private void SaveWindowBounds()
        {
            try
            {
                RimMateConfigData cfg = AgentConfig.Current;
                cfg.ChatWindowX = preferredRect.x;
                cfg.ChatWindowY = preferredRect.y;
                cfg.ChatWindowW = preferredRect.width;
                cfg.ChatWindowH = preferredRect.height;
                cfg.LastChatRoom = currentRoom;
                AgentConfig.Save();
            }
            catch { }
        }

        private void SwitchRoom(string room)
        {
            string norm = ChatRoomService.NormalizeRoom(room, ChatRoomService.RoomAgents);
            if (currentRoom == norm) return;
            ExitInputMode();
            currentRoom = norm;
            requestReplyOnce = false;
            historyOffset = 0;
            ChatRoomService.ActiveUiRoom = null;
            scrollToBottomNext = true;
            lastSeenChatVersion = -1;
            mentionSelectedIdx = 0;
            AgentConfig.Current.LastChatRoom = currentRoom;
            AgentConfig.Save();
        }

        public override void DoWindowContents(Rect inRect)
        {
            ColonySession col = RuntimeHost.ActiveColony;
            if (col == null)
            {
                Close(doCloseSound: false);
                return;
            }

            ChatRoomService.ActiveUiRoom = null;

            if (inputActive && Find.WindowStack != null && !Find.WindowStack.GetsInput(this))
            {
                ExitInputMode();
            }

            // Background
            Widgets.DrawBoxSolid(inRect, BgWindow);

            bool inputFocused = inputActive && GUI.GetNameOfFocusedControl() == InputControlName;
            if (inputActive && !inputFocused && !focusInputNext && pendingCaretFrames <= 0 && Time.frameCount > inputActivatedFrame + 2)
            {
                // Sync state if focus moved away to another control or window
                ExitInputMode();
            }

            if (inputFocused && pendingCaretFrames <= 0)
            {
                lastCaretIndex = ReadCurrentCaretIndex(inputText.Length);
            }
            int activeCaret = Mathf.Clamp(
                pendingCaretIndex >= 0 ? pendingCaretIndex : (inputFocused ? ReadCurrentCaretIndex(inputText.Length) : lastCaretIndex),
                0,
                inputText.Length);

            List<ChatRoomMember> members = ChatRoomService.ListMembers(col, currentRoom, includeAllOption: true);
            int atIndex = -1;
            int tokenEndIndex = activeCaret;
            List<ChatRoomMember> mentionCandidates = inputActive
                ? FindMentionCandidates(members, activeCaret, out atIndex, out tokenEndIndex)
                : new List<ChatRoomMember>();
            bool popupOpen = inputActive && mentionCandidates.Count > 0;

            // Pre-compute layout rects so clicks outside input controls exit typing mode cleanly
            Rect titleRect = new Rect(inRect.x, inRect.y, inRect.width, 26f);
            Rect headerRect = new Rect(inRect.x, titleRect.yMax + 2f, inRect.width, 32f);
            Rect memberBarRect = new Rect(inRect.x, headerRect.yMax + 2f, inRect.width, 32f);
            float inputAreaH = 44f;
            Rect feedRect = new Rect(inRect.x, memberBarRect.yMax + 2f, inRect.width, Math.Max(80f, inRect.height - (memberBarRect.yMax - inRect.y) - inputAreaH - 6f));
            Rect inputBarRect = new Rect(inRect.x, feedRect.yMax + 4f, inRect.width, inputAreaH - 4f);
            Rect gripRect = new Rect(inRect.xMax - 16f, inRect.yMax - 16f, 16f, 16f);
            Rect popRect = popupOpen ? CalcMentionPopupRect(inputBarRect, mentionCandidates.Count) : Rect.zero;

            if (inputActive && Time.frameCount != inputActivatedFrame)
            {
                Event ev = Event.current;
                if (ev != null && (ev.type == EventType.MouseDown || OriginalEventUtility.EventType == EventType.MouseDown))
                {
                    Vector2 mp = ev.mousePosition;
                    bool inInputBar = inputBarRect.Contains(mp) && !gripRect.Contains(mp);
                    bool inPopup = popupOpen && popRect.Contains(mp);
                    bool inMemberLeftClick = memberBarRect.Contains(mp) && ev.button == 0;
                    if (!inInputBar && !inPopup && !inMemberLeftClick)
                    {
                        ExitInputMode();
                        inputFocused = false;
                        popupOpen = false;
                    }
                }
            }

            HandleKeyboardEvents(col, inputActive, inputFocused, popupOpen, mentionCandidates, atIndex, tokenEndIndex);

            // 0. Dedicated draggable title bar
            Widgets.DrawBoxSolid(titleRect, BgTitleBar);
            DrawTitleBarAndDragHandle(titleRect);

            // 1. Room tab bar
            Widgets.DrawBoxSolid(headerRect, BgHeader);
            DrawRoomTabs(headerRect, col);

            // 2. Member quick-@ strip
            Widgets.DrawBoxSolid(memberBarRect, BgMemberBar);
            DrawMemberStrip(memberBarRect, members);

            // 3. Message feed
            Widgets.DrawBoxSolid(feedRect, BgFeed);
            DrawMessageFeed(feedRect, col);

            // 4. Bottom input bar
            DrawInputBar(inputBarRect, col);

            // 5. @mention autocomplete popup floating above input bar
            if (popupOpen && inputActive)
            {
                DrawMentionPopup(popRect, mentionCandidates, atIndex, tokenEndIndex);
            }

            // 6. Bottom-right resize grip
            DrawAndHandleResizeGrip(gripRect);
        }

        private void DrawTitleBarAndDragHandle(Rect titleRect)
        {
            bool showBubbleBtn = currentRoom == ChatRoomService.RoomAgents;
            const float logButtonW = 42f, bubbleButtonW = 60f, gap = 4f;
            float rightW = 2f + bubbleButtonW + gap + logButtonW + 8f;
            Rect dragRect = new Rect(titleRect.x, titleRect.y, Math.Max(120f, titleRect.width - rightW), titleRect.height);

            if (isDraggingWindow || Mouse.IsOver(dragRect))
            {
                Widgets.DrawBoxSolid(dragRect, new Color(0.18f, 0.24f, 0.34f, 0.9f));
            }

            Text.Font = GameFont.Tiny;
            Text.Anchor = TextAnchor.MiddleLeft;
            GUI.color = inputActive ? new Color(0.48f, 0.86f, 1f) : new Color(0.84f, 0.92f, 1f);
            string titleText = inputActive ? "≡  打字中 · Enter发送 · Esc退出" : "≡  RimMate 聊天室（按住拖动）";
            Rect titleLabel = new Rect(dragRect.x + 8f, dragRect.y, dragRect.width - 12f, dragRect.height);
            if (Text.CalcSize(titleText).x > titleLabel.width)
            {
                TooltipHandler.TipRegion(dragRect, titleText);
                titleText = inputActive ? "≡  打字中 · Enter发送" : "≡  RimMate 聊天室";
            }
            Widgets.Label(titleLabel, titleText);
            GUI.color = Color.white;
            Text.Anchor = TextAnchor.UpperLeft;

            float rx = dragRect.xMax + 2f;
            if (showBubbleBtn)
            {
                Rect bubbleBtn = new Rect(rx, titleRect.y + 2f, bubbleButtonW, 22f);
                bool showBubbles = AgentConfig.Current.ShowAgentRoomBubbles;
                GUI.color = showBubbles ? new Color(0.55f, 0.95f, 0.65f) : new Color(0.75f, 0.80f, 0.88f);
                if (Widgets.ButtonText(bubbleBtn, showBubbles ? "气泡:开" : "气泡:关"))
                {
                    ExitInputMode();
                    AgentConfig.Current.ShowAgentRoomBubbles = !showBubbles;
                    AgentConfig.Save();
                }
                GUI.color = Color.white;
                TooltipHandler.TipRegion(bubbleBtn, "开启后，AI 伙伴群里的发言也会同步显示为地图小人头顶的 RimTalk 气泡；关闭则保持纯手机群聊。");
                rx = bubbleBtn.xMax + gap;
            }

            else
            {
                Rect replyBtn = new Rect(rx, titleRect.y + 2f, bubbleButtonW, 22f);
                if (Widgets.ButtonText(replyBtn, requestReplyOnce ? "求回复" : "仅发送"))
                    requestReplyOnce = !requestReplyOnce;
                TooltipHandler.TipRegion(replyBtn, "求回复仅作用于下一条。会请求点名的普通小人回应，未点名时会发起公告，可能产生模型调用。");
                rx = replyBtn.xMax + gap;
            }

            Rect logBtn = new Rect(rx, titleRect.y + 2f, logButtonW, 22f);
            GUI.color = new Color(0.76f, 0.84f, 0.94f);
            if (Widgets.ButtonText(logBtn, "日志"))
            {
                ExitInputMode();
                OpenRimTalkDebugWindow();
            }
            GUI.color = Color.white;
            TooltipHandler.TipRegion(logBtn, "打开 RimTalk 调试与 API 日志面板");
            Text.Font = GameFont.Small;

            HandleTitleBarDrag(dragRect);
        }

        private void HandleTitleBarDrag(Rect dragRect)
        {
            Event ev = Event.current;
            if (ev == null) return;

            Vector2 mouseUi = Verse.UI.MousePositionOnUIInverted;

            if (ev.type == EventType.MouseDown && ev.button == 0 && dragRect.Contains(ev.mousePosition))
            {
                ExitInputMode();
                isDraggingWindow = true;
                dragStartMouseUi = mouseUi;
                dragStartWinPos = windowRect.position;
                dragStartPreferredY = preferredRect.y;
                ev.Use();
                return;
            }

            if (isDraggingWindow)
            {
                if (!Input.GetMouseButton(0) || ev.rawType == EventType.MouseUp)
                {
                    isDraggingWindow = false;
                    SaveWindowBounds();
                    if (ev.type == EventType.MouseUp) ev.Use();
                    return;
                }

                Vector2 delta = mouseUi - dragStartMouseUi;
                preferredRect.x = dragStartWinPos.x + delta.x;
                preferredRect.y = delta.y == 0f ? dragStartPreferredY : dragStartWinPos.y + delta.y;
                UpdateWindowBounds();
                if (ev.type == EventType.MouseDrag) ev.Use();
            }
        }

        private void DrawAndHandleResizeGrip(Rect gripRect)
        {
            bool hover = Mouse.IsOver(gripRect);

            GUI.color = (isResizingWindow || hover)
                ? new Color(0.75f, 0.88f, 1f, 0.95f)
                : new Color(0.45f, 0.54f, 0.66f, 0.72f);
            Text.Font = GameFont.Tiny;
            Text.Anchor = TextAnchor.LowerRight;
            Widgets.Label(gripRect, "◢");
            Text.Anchor = TextAnchor.UpperLeft;
            Text.Font = GameFont.Small;
            GUI.color = Color.white;
            TooltipHandler.TipRegion(gripRect, "按住拖拽缩放聊天室大小（最小 " + (int)MinWindowW + "×" + (int)MinWindowH + "）");

            Event ev = Event.current;
            if (ev == null) return;

            Vector2 mouseUi = Verse.UI.MousePositionOnUIInverted;

            if (ev.type == EventType.MouseDown && ev.button == 0 && gripRect.Contains(ev.mousePosition))
            {
                ExitInputMode();
                isResizingWindow = true;
                isDraggingWindow = false;
                resizeStartMouseUi = mouseUi;
                resizeStartSize = preferredRect.size;
                ev.Use();
                return;
            }

            if (isResizingWindow)
            {
                if (!Input.GetMouseButton(0) || ev.rawType == EventType.MouseUp)
                {
                    isResizingWindow = false;
                    SaveWindowBounds();
                    if (ev.type == EventType.MouseUp) ev.Use();
                    return;
                }

                Vector2 delta = mouseUi - resizeStartMouseUi;
                float maxW = Math.Max(MinWindowW, Verse.UI.screenWidth - preferredRect.x - 4f);
                float maxH = Math.Max(MinWindowH, Verse.UI.screenHeight - preferredRect.y - 40f);
                preferredRect.width = Mathf.Clamp(resizeStartSize.x + delta.x, MinWindowW, maxW);
                preferredRect.height = Mathf.Clamp(resizeStartSize.y + delta.y, MinWindowH, maxH);
                UpdateWindowBounds();
                if (ev.type == EventType.MouseDrag) ev.Use();
            }
        }

        private void UpdateWindowBounds()
        {
            float maxScreenW = Math.Max(MinWindowW, Verse.UI.screenWidth - 8f);
            float maxScreenH = Math.Max(MinWindowH, Verse.UI.screenHeight - 48f);
            preferredRect.width = Mathf.Clamp(preferredRect.width, MinWindowW, maxScreenW);
            preferredRect.height = Mathf.Clamp(preferredRect.height, MinWindowH, maxScreenH);
            float maxX = Math.Max(4f, Verse.UI.screenWidth - preferredRect.width - 4f);
            float maxY = Math.Max(4f, Verse.UI.screenHeight - preferredRect.height - 40f);
            preferredRect.x = Mathf.Clamp(preferredRect.x, 4f, maxX);
            preferredRect.y = Mathf.Clamp(preferredRect.y, 4f, maxY);

            // Gizmos and the inspect tab strip are drawn directly, before any GUI.Window.
            // Keep the chat's drawing and hit area clear of both, even with no gizmos.
            windowRect = preferredRect;
            float bottom = Verse.UI.screenHeight - GizmoGridDrawer.HeightDrawnRecently;
            IInspectPane pane = Find.WindowStack?.WindowOfType<IInspectPane>();
            if (pane is Window panel && windowRect.xMin < panel.windowRect.xMax
                && pane.AnythingSelected && pane.CurTabs != null)
            {
                bottom = Mathf.Min(bottom, pane.PaneTopY - InspectPaneUtility.TabHeight);
            }
            bottom -= 4f;
            if (windowRect.yMax <= bottom) return;
            float top = Mathf.Min(DefaultTopInset, preferredRect.y);
            windowRect.y = Mathf.Max(top, bottom - preferredRect.height);
            windowRect.height = Mathf.Max(0f, bottom - windowRect.y);
        }

        private void HandleKeyboardEvents(
            ColonySession col,
            bool isTypingActive,
            bool inputFocused,
            bool popupOpen,
            List<ChatRoomMember> candidates,
            int atIndex,
            int tokenEndIndex)
        {
            Event ev = Event.current;
            if (ev == null || ev.type != EventType.KeyDown || (!isTypingActive && !inputFocused)) return;

            bool imeComposing = IsImeComposing();

            if (popupOpen)
            {
                if (ev.keyCode == KeyCode.DownArrow)
                {
                    mentionSelectedIdx = (mentionSelectedIdx + 1) % candidates.Count;
                    ev.Use();
                    return;
                }
                if (ev.keyCode == KeyCode.UpArrow)
                {
                    mentionSelectedIdx = (mentionSelectedIdx - 1 + candidates.Count) % candidates.Count;
                    ev.Use();
                    return;
                }
                if (!imeComposing && (ev.keyCode == KeyCode.Tab || ev.keyCode == KeyCode.Return || ev.keyCode == KeyCode.KeypadEnter))
                {
                    if (Time.frameCount == inputActivatedFrame && (ev.keyCode == KeyCode.Return || ev.keyCode == KeyCode.KeypadEnter))
                        return;
                    int idx = Mathf.Clamp(mentionSelectedIdx, 0, candidates.Count - 1);
                    ApplyMentionCandidate(candidates[idx], atIndex, tokenEndIndex);
                    ev.Use();
                    return;
                }
                if (!imeComposing && ev.keyCode == KeyCode.Escape)
                {
                    ExitInputMode();
                    ev.Use();
                    return;
                }
            }
            else if (ev.keyCode == KeyCode.Return || ev.keyCode == KeyCode.KeypadEnter)
            {
                if (imeComposing || Time.frameCount == inputActivatedFrame) return;
                if (!ev.shift)
                {
                    if (string.IsNullOrWhiteSpace(inputText))
                        ExitInputMode();
                    else
                        SendCurrentInput(col);
                    ev.Use();
                    return;
                }
            }
            else if (ev.keyCode == KeyCode.Escape)
            {
                if (imeComposing) return;
                ExitInputMode();
                ev.Use();
            }
        }

        private void DrawRoomTabs(Rect rect, ColonySession col)
        {
            float tabW = (rect.width - 16f) * 0.5f;

            Rect agentsTab = new Rect(rect.x + 6f, rect.y + 3f, tabW, 26f);
            Rect colonyTab = new Rect(agentsTab.xMax + 4f, rect.y + 3f, tabW, 26f);

            DrawSingleTab(agentsTab, "AI 伙伴群", col.Memory.GetUnreadCount(ChatRoomService.RoomAgents), currentRoom == ChatRoomService.RoomAgents, () => SwitchRoom(ChatRoomService.RoomAgents));
            DrawSingleTab(colonyTab, "殖民地大群", col.Memory.GetUnreadCount(ChatRoomService.RoomColony), currentRoom == ChatRoomService.RoomColony, () => SwitchRoom(ChatRoomService.RoomColony));
        }

        private static void OpenRimTalkDebugWindow()
        {
            try
            {
                if (Find.WindowStack == null) return;
                DebugWindow existing = Find.WindowStack.WindowOfType<DebugWindow>();
                if (existing != null) existing.Close(doCloseSound: false);
                else Find.WindowStack.Add(new DebugWindow());
            }
            catch (Exception e)
            {
                AgentLog.Warn("OpenRimTalkDebugWindow failed: " + e.Message);
            }
        }

        private static void DrawSingleTab(Rect r, string label, int unread, bool active, Action onClick)
        {
            Widgets.DrawBoxSolid(r, active ? BgTabActive : BgTabIdle);
            if (Mouse.IsOver(r))
                Widgets.DrawHighlight(r);

            Text.Font = GameFont.Small;
            Text.Anchor = TextAnchor.MiddleCenter;
            GUI.color = active ? Color.white : new Color(0.74f, 0.80f, 0.88f);
            Widgets.Label(r, label);
            GUI.color = Color.white;
            Text.Anchor = TextAnchor.UpperLeft;

            if (unread > 0)
            {
                string badgeText = unread > 99 ? "99+" : unread.ToString();
                float bw = Math.Max(18f, badgeText.Length * 7f + 8f);
                Rect badge = new Rect(r.xMax - bw - 3f, r.y + 2f, bw, 16f);
                Widgets.DrawBoxSolid(badge, BadgeRed);
                Text.Font = GameFont.Tiny;
                Text.Anchor = TextAnchor.MiddleCenter;
                Widgets.Label(badge, badgeText);
                Text.Anchor = TextAnchor.UpperLeft;
                Text.Font = GameFont.Small;
            }

            if (Widgets.ButtonInvisible(r))
                onClick?.Invoke();
        }

        private void DrawMemberStrip(Rect rect, List<ChatRoomMember> members)
        {
            Text.Font = GameFont.Tiny;
            float totalW = 6f;
            var widths = new List<float>(members.Count);
            foreach (ChatRoomMember m in members)
            {
                string chip = "@" + m.DisplayName;
                float w = Math.Max(46f, Text.CalcSize(chip).x + (m.Role == "agent" ? 20f : 12f));
                widths.Add(w);
                totalW += w + 4f;
            }

            Rect view = new Rect(0f, 0f, Math.Max(rect.width - 2f, totalW), rect.height - 2f);
            Widgets.BeginScrollView(rect, ref memberScroll, view, showScrollbars: false);
            float x = 4f;
            for (int i = 0; i < members.Count; i++)
            {
                ChatRoomMember m = members[i];
                float w = widths[i];
                Rect chipRect = new Rect(x, 4f, w, 24f);
                Color chipBg = m.Role == "all"
                    ? new Color(0.28f, 0.24f, 0.14f, 0.9f)
                    : (m.Role == "agent" ? new Color(0.16f, 0.22f, 0.30f, 0.95f) : new Color(0.15f, 0.17f, 0.20f, 0.9f));
                Widgets.DrawBoxSolid(chipRect, chipBg);
                if (Mouse.IsOver(chipRect))
                    Widgets.DrawHighlight(chipRect);

                Color txtColor = ChatRoomService.ParseHexColor(m.ColorHex, Color.white);
                GUI.color = txtColor;
                Text.Anchor = TextAnchor.MiddleCenter;
                string prefix = m.Role == "agent" ? (m.IsOnline ? "● " : "○ ") : "";
                Widgets.Label(chipRect, prefix + "@" + m.DisplayName);
                GUI.color = Color.white;
                Text.Anchor = TextAnchor.UpperLeft;

                TooltipHandler.TipRegion(chipRect, m.Pawn != null
                    ? "左键点击插入 @" + m.MentionToken + "；右键定位镜头到该角色"
                    : "左键点击插入 @" + m.MentionToken);

                if (Event.current != null && Event.current.type == EventType.MouseDown && Mouse.IsOver(chipRect))
                {
                    if (Event.current.button == 1 && m.Pawn != null)
                    {
                        ExitInputMode();
                        CameraJumper.TryJumpAndSelect(m.Pawn);
                        Event.current.Use();
                    }
                    else if (Event.current.button == 0)
                    {
                        InsertMentionToken(m.MentionToken);
                        Event.current.Use();
                    }
                }
                x += w + 4f;
            }
            Widgets.EndScrollView();
            Text.Font = GameFont.Small;
        }

        private void DrawMessageFeed(Rect feedRect, ColonySession col)
        {
            long ver = col.Memory.ChatVersion;
            if (feedPage == null || cachedOffset != historyOffset || (historyOffset == 0 && ver != lastSeenChatVersion))
            {
                feedPage = col.Memory.GetRecentChat(HistoryPageSize + 1, currentRoom, historyOffset);
                cachedOffset = historyOffset;
                scrollToBottomNext = historyOffset == 0 && (viewingLatest || lastSeenChatVersion < 0 || scrollToBottomNext);
                if (historyOffset == 0) lastSeenChatVersion = ver;
            }
            var msgs = feedPage;
            int start = msgs.Count > HistoryPageSize ? 1 : 0;
            if (start > 0 || historyOffset > 0 || !AgentConfig.Current.AutoMarkRead)
            {
                float width = (feedRect.width - 16f) / 4f;
                bool PageButton(int index, string label) => Widgets.ButtonText(new Rect(
                    feedRect.x + 4f + index * (width + 2f), feedRect.y + 2f, width, 22f), label);
                if (start > 0 && PageButton(0, "更早")) { historyOffset += HistoryPageSize; msgScroll.y = 0f; }
                if (historyOffset > 0 && PageButton(1, "较新")) { historyOffset -= HistoryPageSize; msgScroll.y = 0f; }
                if (historyOffset > 0 && PageButton(2, "最新")) { historyOffset = 0; viewingLatest = true; }
                if (!AgentConfig.Current.AutoMarkRead && PageButton(3, "标已读")) col.Memory.MarkRoomRead(currentRoom);
                feedRect.y += 26f;
                feedRect.height -= 26f;
            }

            float innerW = feedRect.width - 18f;
            float BubbleWidthLimit(ChatRecord message)
            {
                bool isPlayer = string.Equals(message.Role, "player", StringComparison.OrdinalIgnoreCase);
                return Math.Max(140f, innerW - (isPlayer ? 62f : AvatarSize + 30f));
            }

            var rowHeights = new float[msgs.Count];
            float totalH = 10f;
            Text.Font = GameFont.Small;
            for (int i = start; i < msgs.Count; i++)
            {
                string bodyText = FormatDisplayText(msgs[i]);
                float textW = Math.Min(BubbleWidthLimit(msgs[i]) - 18f, Math.Max(48f, Text.CalcSize(bodyText).x + 12f));
                float textH = Math.Max(20f, Text.CalcHeight(bodyText, textW) + 4f);
                float rowH = 18f + textH + 14f + 8f;
                rowHeights[i] = rowH;
                totalH += rowH;
            }

            if (msgs.Count == 0)
            {
                Text.Anchor = TextAnchor.MiddleCenter;
                GUI.color = new Color(0.55f, 0.62f, 0.72f);
                string emptyHint = currentRoom == ChatRoomService.RoomAgents
                    ? "这里是【AI 伙伴群】\n只有你和已接入的 AI 伙伴能看见消息\n试试输入 @ 或点上方成员开始聊天吧"
                    : "这里是【殖民地大群】\n所有 AI 伙伴和 RimTalk 普通殖民者统一在此显示\n可用 @名字 指定找谁对话";
                Widgets.Label(feedRect.ContractedBy(18f), emptyHint);
                GUI.color = Color.white;
                Text.Anchor = TextAnchor.UpperLeft;
                return;
            }

            if (scrollToBottomNext)
            {
                msgScroll.y = Math.Max(0f, totalH - feedRect.height + 24f);
                scrollToBottomNext = false;
            }

            Rect viewRect = new Rect(0f, 0f, innerW, Math.Max(feedRect.height - 2f, totalH));
            Widgets.BeginScrollView(feedRect, ref msgScroll, viewRect);

            float y = 6f;
            for (int i = start; i < msgs.Count; i++)
            {
                ChatRecord rec = msgs[i];
                float rowH = rowHeights[i];
                if (y + rowH >= msgScroll.y - 40f && y <= msgScroll.y + feedRect.height + 40f)
                {
                    DrawSingleMessage(new Rect(4f, y, innerW - 8f, rowH - 6f), rec, BubbleWidthLimit(rec));
                }
                y += rowH;
            }

            Widgets.EndScrollView();
            viewingLatest = historyOffset == 0 && (cachedOffset != 0 || msgScroll.y + feedRect.height >= totalH - 2f);
            if (AgentConfig.Current.AutoMarkRead && cachedOffset == 0 && viewingLatest)
            {
                ChatRoomService.ActiveUiRoom = currentRoom;
                col.Memory.MarkRoomRead(currentRoom);
            }
        }

        private void DrawSingleMessage(Rect rowRect, ChatRecord rec, float maxBubbleW)
        {
            bool isPlayer = string.Equals(rec.Role, "player", StringComparison.OrdinalIgnoreCase);
            string displayBody = FormatDisplayText(rec);
            string richBody = HighlightMentions(displayBody);

            Text.Font = GameFont.Small;
            float measuredW = Text.CalcSize(displayBody).x + 12f;
            float textW = Math.Min(maxBubbleW - 18f, Math.Max(48f, measuredW));
            float textH = Math.Max(20f, Text.CalcHeight(displayBody, textW) + 4f);
            float bubbleW = textW + 18f;
            float bubbleH = textH + 12f;

            string timeStr = FormatLocalTime(rec.Ts);

            if (isPlayer)
            {
                Text.Font = GameFont.Tiny;
                Text.Anchor = TextAnchor.MiddleRight;
                GUI.color = new Color(0.68f, 0.78f, 0.90f);
                Widgets.Label(new Rect(rowRect.x, rowRect.y, rowRect.width - 4f, 16f), timeStr + "  我");
                GUI.color = Color.white;
                Text.Anchor = TextAnchor.UpperLeft;

                Rect bubble = new Rect(rowRect.xMax - bubbleW - 2f, rowRect.y + 18f, bubbleW, bubbleH);
                Widgets.DrawBoxSolid(bubble, BgBubblePlayer);
                Text.Font = GameFont.Small;
                Widgets.Label(new Rect(bubble.x + 9f, bubble.y + 6f, textW, textH + 4f), richBody);
                return;
            }

            // Historical messages keep their original pawn across renames and rebinds.
            Pawn speakerPawn = PawnResolver.FindById(rec.PawnThingId);
            Rect avatarRect = new Rect(rowRect.x + 2f, rowRect.y + 2f, AvatarSize, AvatarSize);
            DrawAvatar(avatarRect, speakerPawn, rec);
            if (speakerPawn != null && Widgets.ButtonInvisible(avatarRect))
            {
                ExitInputMode();
                CameraJumper.TryJumpAndSelect(speakerPawn);
            }

            float contentX = avatarRect.xMax + 8f;
            Color nameColor = ChatRoomService.ParseHexColor(rec.Color, new Color(0.75f, 0.85f, 0.95f));
            string roleBadge = string.Equals(rec.Role, "agent", StringComparison.OrdinalIgnoreCase)
                ? " [AI]"
                : (string.Equals(rec.Source, "rimtalk", StringComparison.OrdinalIgnoreCase) ? " [RimTalk]" : "");

            Text.Font = GameFont.Tiny;
            GUI.color = nameColor;
            Widgets.Label(new Rect(contentX, rowRect.y, rowRect.xMax - contentX, 16f),
                (rec.Speaker ?? "成员") + roleBadge + "  " + timeStr);
            GUI.color = Color.white;

            Rect leftBubble = new Rect(contentX, rowRect.y + 18f, bubbleW, bubbleH);
            Widgets.DrawBoxSolid(leftBubble, BgBubbleOther);
            Widgets.DrawBoxSolid(new Rect(leftBubble.x, leftBubble.y, 2.5f, leftBubble.height), nameColor);

            Text.Font = GameFont.Small;
            Widgets.Label(new Rect(leftBubble.x + 10f, leftBubble.y + 6f, textW, textH + 4f), richBody);
        }

        private static void DrawAvatar(Rect rect, Pawn pawn, ChatRecord rec)
        {
            Color borderColor = ChatRoomService.ParseHexColor(rec?.Color, new Color(0.45f, 0.55f, 0.68f));
            Widgets.DrawBoxSolid(rect, new Color(0.14f, 0.17f, 0.22f, 1f));

            bool drawn = false;
            if (pawn != null)
            {
                Texture2D charTex = CharacterModRegistry.GetPortraitTexture(pawn, out _);
                if (charTex != null && charTex.width > 0 && charTex.height > 0)
                {
                    // Frame the head and shoulders on tall character art. Keep square icons intact.
                    float aspect = (float)charTex.width / charTex.height;
                    bool fullBody = aspect < 0.75f;
                    float height = Math.Min(aspect, fullBody ? 0.23f : 1f);
                    float width = height / aspect;
                    Rect uv = new Rect((1f - width) * 0.5f, (fullBody ? 0.98f : 1f) - height, width, height);
                    GUI.DrawTextureWithTexCoords(rect.ContractedBy(1f), charTex, uv, alphaBlend: true);
                    drawn = true;
                }
                else
                {
                    try
                    {
                        RenderTexture rt = PortraitsCache.Get(pawn, new Vector2(64f, 64f), Rot4.South,
                            new Vector3(0f, 0f, 0.21f), 2.65f, healthStateOverride: PawnHealthState.Mobile);
                        if (rt != null)
                        {
                            GUI.DrawTexture(rect.ContractedBy(1f), rt, ScaleMode.ScaleToFit, alphaBlend: true);
                            drawn = true;
                        }
                    }
                    catch { }
                }
            }

            if (!drawn)
            {
                Text.Font = GameFont.Small;
                Text.Anchor = TextAnchor.MiddleCenter;
                GUI.color = borderColor;
                string initial = !string.IsNullOrWhiteSpace(rec?.Speaker) ? rec.Speaker.Substring(0, 1).ToUpperInvariant() : "?";
                Widgets.Label(rect, initial);
                GUI.color = Color.white;
                Text.Anchor = TextAnchor.UpperLeft;
            }

            GUI.color = borderColor;
            Widgets.DrawBox(rect, 1);
            GUI.color = Color.white;
        }

        private void DrawInputBar(Rect rect, ColonySession col)
        {
            float sendW = 58f;
            float atBtnW = 28f;
            float gripReserveW = 16f;
            Rect atBtnRect = new Rect(rect.x + 4f, rect.y + 4f, atBtnW, 30f);
            Rect fieldRect = new Rect(atBtnRect.xMax + 4f, rect.y + 4f, Math.Max(80f, rect.width - sendW - atBtnW - gripReserveW - 20f), 30f);
            Rect sendRect = new Rect(fieldRect.xMax + 4f, rect.y + 4f, sendW, 30f);

            if (Widgets.ButtonText(atBtnRect, "@"))
            {
                InsertAtCursor("@");
            }
            TooltipHandler.TipRegion(atBtnRect, "插入 @ 指定成员");

            if (!inputActive)
            {
                DrawIdleInputSlot(fieldRect);
            }
            else
            {
                DrawActiveInputField(fieldRect);
            }

            if (Widgets.ButtonText(sendRect, "发送"))
            {
                if (!string.IsNullOrWhiteSpace(inputText))
                    SendCurrentInput(col);
                else if (inputActive)
                    ExitInputMode();
            }
        }

        private void DrawIdleInputSlot(Rect fieldRect)
        {
            bool hover = Mouse.IsOver(fieldRect);
            Widgets.DrawBoxSolid(fieldRect, hover ? new Color(0.13f, 0.17f, 0.23f, 0.98f) : new Color(0.10f, 0.12f, 0.16f, 0.96f));
            GUI.color = hover ? new Color(0.42f, 0.62f, 0.86f, 0.95f) : new Color(0.24f, 0.30f, 0.40f, 0.90f);
            Widgets.DrawBox(fieldRect, 1);

            string draft = inputText ?? "";
            bool hasDraft = draft.Length > 0;
            Text.Font = GameFont.Small;
            Text.Anchor = TextAnchor.MiddleLeft;
            GUI.color = hasDraft ? new Color(0.80f, 0.86f, 0.94f) : new Color(0.52f, 0.60f, 0.70f);
            float rightPad = hasDraft ? 40f : 8f;
            Rect textRect = new Rect(fieldRect.x + 8f, fieldRect.y, Math.Max(20f, fieldRect.width - 8f - rightPad), fieldRect.height);
            string display = hasDraft ? draft : (fieldRect.width >= 190f ? "按 Enter 或点击输入消息..." : "Enter / 点击输入...");
            Widgets.Label(textRect, display.Truncate(textRect.width));

            if (hasDraft)
            {
                Text.Font = GameFont.Tiny;
                Text.Anchor = TextAnchor.MiddleRight;
                GUI.color = new Color(0.95f, 0.78f, 0.36f, 0.9f);
                Widgets.Label(new Rect(fieldRect.xMax - 38f, fieldRect.y, 32f, fieldRect.height), "草稿");
                Text.Font = GameFont.Small;
            }

            GUI.color = Color.white;
            Text.Anchor = TextAnchor.UpperLeft;
            TooltipHandler.TipRegion(fieldRect, "点击或按 Enter 开始打字；发送、按 Esc 或点击外部会立即退出输入并归还游戏快捷键");

            Event ev = Event.current;
            if (ev != null && ev.type == EventType.MouseDown && ev.button == 0 && fieldRect.Contains(ev.mousePosition))
            {
                EnterInputMode(draft.Length);
                ev.Use();
            }
        }

        private void DrawActiveInputField(Rect fieldRect)
        {
            if (pendingCaretFrames > 0 && pendingCaretIndex >= 0)
            {
                // Apply focus & caret before TextField runs so TextFieldImpl sees the exact target caret on this pass
                if (focusInputNext)
                {
                    GUI.FocusControl(InputControlName);
                    focusInputNext = false;
                }
                ApplyCaretIndex(pendingCaretIndex);
            }

            GUI.SetNextControlName(InputControlName);
            string prevText = inputText ?? "";
            string nextText = Widgets.TextField(fieldRect, prevText);
            inputText = nextText ?? "";

            // Clear visual focus ring so player immediately knows keyboard input belongs to chat
            GUI.color = new Color(0.32f, 0.74f, 1f, 0.95f);
            Widgets.DrawBox(fieldRect.ExpandedBy(1f), 2);
            GUI.color = Color.white;

            if (GUI.GetNameOfFocusedControl() == InputControlName && GUIUtility.keyboardControl > 0)
            {
                cachedInputControlId = GUIUtility.keyboardControl;
            }

            if (focusInputNext)
            {
                GUI.FocusControl(InputControlName);
                focusInputNext = false;
                if (pendingCaretIndex >= 0)
                    ApplyCaretIndex(pendingCaretIndex);
            }

            // Re-assert target caret right after TextField & FocusControl so FocusControl's _selectAllOnFocusId never hijacks it
            if (pendingCaretFrames > 0 && pendingCaretIndex >= 0)
            {
                if (GUI.GetNameOfFocusedControl() == InputControlName)
                {
                    ApplyCaretIndex(pendingCaretIndex);
                    lastCaretIndex = Mathf.Clamp(pendingCaretIndex, 0, inputText.Length);
                    if (Event.current != null && Event.current.type == EventType.Repaint)
                    {
                        pendingCaretFrames--;
                        if (pendingCaretFrames <= 0)
                            pendingCaretIndex = -1;
                    }
                }
                else
                {
                    GUI.FocusControl(InputControlName);
                    ApplyCaretIndex(pendingCaretIndex);
                }
            }
            else if (GUI.GetNameOfFocusedControl() == InputControlName)
            {
                lastCaretIndex = ReadCurrentCaretIndex(inputText.Length);
            }
        }

        private void EnterInputMode(int caretPos)
        {
            inputActive = true;
            inputActivatedFrame = Time.frameCount;
            ScheduleFocusAndCaret(caretPos);
        }

        private void ExitInputMode()
        {
            bool wasActive = inputActive;
            inputActive = false;
            focusInputNext = false;
            pendingCaretIndex = -1;
            pendingCaretFrames = 0;
            mentionSelectedIdx = 0;
            lastCaretIndex = Mathf.Clamp(lastCaretIndex, 0, (inputText ?? "").Length);
            if (wasActive)
                lastExitedInputFrame = Time.frameCount;
            ClearInputKeyboardFocus();
        }

        private void ClearInputKeyboardFocus()
        {
            bool isOurs = GUI.GetNameOfFocusedControl() == InputControlName
                || (cachedInputControlId > 0 && GUIUtility.keyboardControl == cachedInputControlId);
            if (isOurs)
            {
                GUI.FocusControl(null);
                if (cachedInputControlId > 0 && GUIUtility.keyboardControl == cachedInputControlId)
                    GUIUtility.keyboardControl = 0;
            }
        }

        private static bool IsImeComposing()
        {
            try
            {
                return !string.IsNullOrEmpty(UnityStubs.Internal.ImeComposition.Text);
            }
            catch
            {
                return false;
            }
        }

        private int ResolveInputControlId()
        {
            if (GUI.GetNameOfFocusedControl() == InputControlName && GUIUtility.keyboardControl > 0)
            {
                cachedInputControlId = GUIUtility.keyboardControl;
                return cachedInputControlId;
            }
            try
            {
                if (GuiNameToIdField?.GetValue(null) is Dictionary<string, int> map &&
                    map.TryGetValue(InputControlName, out int mappedId) && mappedId > 0)
                {
                    cachedInputControlId = mappedId;
                    return mappedId;
                }
            }
            catch { }
            return cachedInputControlId;
        }

        private int ReadCurrentCaretIndex(int fallbackLen)
        {
            try
            {
                if (GuiCaretIndexField != null && GuiCaretIndexField.GetValue(null) is int guiCaret)
                    return Mathf.Clamp(guiCaret, 0, fallbackLen);
            }
            catch { }

            try
            {
                int ctrlId = ResolveInputControlId();
                if (ctrlId > 0 && GUIUtility.QueryStateObject(typeof(TextEditor), ctrlId) is TextEditor te)
                    return Mathf.Clamp(te.cursorIndex, 0, fallbackLen);
            }
            catch { }

            return fallbackLen;
        }

        private void ApplyCaretIndex(int index)
        {
            int clamped = Mathf.Clamp(index, 0, (inputText ?? "").Length);
            int ctrlId = ResolveInputControlId();

            try
            {
                if (ctrlId > 0 && GUIUtility.GetStateObject(typeof(TextEditor), ctrlId) is TextEditor te)
                {
                    te.text = inputText ?? "";
                    te.cursorIndex = clamped;
                    te.selectIndex = clamped;
                }
            }
            catch { }

            try
            {
                // Keep UnityStubs GUI static caret fields synchronized with the real input control's TextEditor
                // and clear _selectAllOnFocusId set by GUI.FocusControl so caret lands cleanly at the end of @name
                GuiSelectAllOnFocusIdField?.SetValue(null, 0);
                GuiCaretIndexField?.SetValue(null, clamped);
                GuiSelectAnchorField?.SetValue(null, clamped);
                if (ctrlId > 0)
                {
                    GuiSyncedEditorIdField?.SetValue(null, ctrlId);
                    GuiSyncedCaretField?.SetValue(null, clamped);
                    GuiSyncedAnchorField?.SetValue(null, clamped);
                }
            }
            catch { }
        }

        private void ScheduleFocusAndCaret(int caretPos)
        {
            int clamped = Mathf.Clamp(caretPos, 0, (inputText ?? "").Length);
            lastCaretIndex = clamped;
            pendingCaretIndex = clamped;
            pendingCaretFrames = 3;
            focusInputNext = true;
            ApplyCaretIndex(clamped);
        }

        private List<ChatRoomMember> FindMentionCandidates(
            List<ChatRoomMember> members,
            int caretPos,
            out int atIndex,
            out int tokenEndIndex)
        {
            atIndex = -1;
            tokenEndIndex = caretPos;
            var result = new List<ChatRoomMember>();
            if (string.IsNullOrEmpty(inputText)) return result;

            int clampedCaret = Mathf.Clamp(caretPos, 0, inputText.Length);
            int lastAt = clampedCaret > 0 ? inputText.LastIndexOf('@', clampedCaret - 1) : -1;
            if (lastAt < 0) return result;

            string fragment = inputText.Substring(lastAt + 1, clampedCaret - lastAt - 1);
            if (fragment.IndexOfAny(new[] { ' ', '\t', '\r', '\n', '，', '。', '！', '？' }) >= 0)
                return result;

            atIndex = lastAt;
            tokenEndIndex = clampedCaret;
            string q = fragment.Trim();
            foreach (ChatRoomMember m in members)
            {
                if (q.Length == 0
                    || m.DisplayName.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0
                    || m.MentionToken.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0
                    || m.AgentId.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    result.Add(m);
                }
            }
            return result;
        }

        private static Rect CalcMentionPopupRect(Rect inputBarRect, int candidateCount)
        {
            int showCount = Math.Min(6, candidateCount);
            float rowH = 24f;
            float popH = showCount * rowH + 8f;
            float popW = Math.Min(230f, inputBarRect.width - 16f);
            return new Rect(inputBarRect.x + 34f, inputBarRect.y - popH - 2f, popW, popH);
        }

        private void DrawMentionPopup(Rect popRect, List<ChatRoomMember> candidates, int atIndex, int tokenEndIndex)
        {
            int showCount = Math.Min(6, candidates.Count);
            float rowH = 24f;

            Widgets.DrawBoxSolid(popRect, BgPopup);
            GUI.color = new Color(0.32f, 0.45f, 0.65f, 1f);
            Widgets.DrawBox(popRect, 1);
            GUI.color = Color.white;

            mentionSelectedIdx = Mathf.Clamp(mentionSelectedIdx, 0, candidates.Count - 1);
            mentionOffset = Mathf.Clamp(mentionOffset, Math.Max(0, mentionSelectedIdx - showCount + 1),
                Math.Min(mentionSelectedIdx, candidates.Count - showCount));
            Event ev = Event.current;
            if (ev != null && ev.type == EventType.ScrollWheel && Mouse.IsOver(popRect))
            {
                mentionOffset = Mathf.Clamp(mentionOffset + Math.Sign(ev.delta.y), 0, candidates.Count - showCount);
                mentionSelectedIdx = Mathf.Clamp(mentionSelectedIdx, mentionOffset, mentionOffset + showCount - 1);
                ev.Use();
            }
            Text.Font = GameFont.Small;

            for (int i = mentionOffset; i < mentionOffset + showCount; i++)
            {
                ChatRoomMember m = candidates[i];
                Rect row = new Rect(popRect.x + 4f, popRect.y + 4f + (i - mentionOffset) * rowH, popRect.width - 8f, rowH);
                bool hover = Mouse.IsOver(row);
                if (hover && ev?.type == EventType.MouseMove) mentionSelectedIdx = i;
                TooltipHandler.TipRegion(row, "@" + m.MentionToken + "  " + m.Location + (m.CanReceive ? "" : " · 暂不可达"));
                if (i == mentionSelectedIdx)
                    Widgets.DrawBoxSolid(row, new Color(0.22f, 0.36f, 0.56f, 0.9f));

                Color c = ChatRoomService.ParseHexColor(m.ColorHex, Color.white);
                GUI.color = c;
                string tag = m.Role == "all" ? "全员" : (m.Role == "agent" ? "AI" : "殖民者");
                Widgets.Label(new Rect(row.x + 6f, row.y + 2f, row.width - 52f, row.height), "@" + m.DisplayName);
                GUI.color = new Color(0.65f, 0.72f, 0.82f);
                Text.Font = GameFont.Tiny;
                Text.Anchor = TextAnchor.MiddleRight;
                Widgets.Label(new Rect(row.xMax - 48f, row.y, 44f, row.height), tag);
                Text.Anchor = TextAnchor.UpperLeft;
                Text.Font = GameFont.Small;
                GUI.color = Color.white;

                if (Widgets.ButtonInvisible(row))
                {
                    ApplyMentionCandidate(m, atIndex, tokenEndIndex);
                }
            }
        }

        private void ApplyMentionCandidate(ChatRoomMember member, int atIndex, int tokenEndIndex)
        {
            if (member == null) return;
            string cur = inputText ?? "";
            int start = Mathf.Clamp(atIndex, 0, cur.Length);
            int end = Mathf.Clamp(tokenEndIndex, start, cur.Length);
            string before = cur.Substring(0, start);
            string after = cur.Substring(end);
            string inserted = "@" + member.MentionToken + (after.StartsWith(" ", StringComparison.Ordinal) ? "" : " ");
            inputText = before + inserted + after;
            mentionSelectedIdx = 0;
            EnterInputMode(before.Length + inserted.Length);
        }

        private void InsertMentionToken(string token)
        {
            if (string.IsNullOrWhiteSpace(token)) return;
            InsertAtCursor("@" + token + " ");
        }

        private void InsertAtCursor(string snippet)
        {
            if (string.IsNullOrEmpty(snippet)) return;
            string cur = inputText ?? "";
            int pos = inputActive ? Mathf.Clamp(lastCaretIndex, 0, cur.Length) : cur.Length;
            string before = cur.Substring(0, pos);
            string after = cur.Substring(pos);
            if (before.EndsWith("@", StringComparison.Ordinal) && snippet.StartsWith("@", StringComparison.Ordinal))
            {
                snippet = snippet.Substring(1);
            }
            string leadSpace = (before.Length > 0 && !before.EndsWith(" ", StringComparison.Ordinal) && snippet.StartsWith("@", StringComparison.Ordinal))
                ? " "
                : "";
            string inserted = leadSpace + snippet;
            inputText = before + inserted + after;
            EnterInputMode(before.Length + inserted.Length);
        }

        private void SendCurrentInput(ColonySession col)
        {
            string text = (inputText ?? "").Trim();
            if (text.Length == 0 || col == null) return;
            if (ChatRoomService.PostPlayerMessage(col, currentRoom, text, null, fromRimTalk: false, requestReply: requestReplyOnce) == null)
            {
                Messages.Message("点名未找到或重名，消息尚未发送。可从候选中选择具体对象。", MessageTypeDefOf.RejectInput, false);
                return;
            }
            inputText = "";
            requestReplyOnce = false;
            historyOffset = 0;
            viewingLatest = true;
            scrollToBottomNext = true;
            ExitInputMode();
        }

        private static string FormatDisplayText(ChatRecord rec)
        {
            if (rec == null) return "";
            string body = rec.Text ?? "";
            if (rec.Mentions != null && rec.Mentions.Count > 0 && body.IndexOf('@') < 0)
            {
                return "@" + string.Join(" @", rec.Mentions) + " " + body;
            }
            return body;
        }

        private static string HighlightMentions(string text)
        {
            if (string.IsNullOrEmpty(text) || text.IndexOf('@') < 0) return text ?? "";
            return RichMentionHighlight.Replace(text, "<color=#FDE047>$1</color>");
        }

        private static string FormatLocalTime(string iso)
        {
            if (string.IsNullOrWhiteSpace(iso)) return "";
            if (DateTime.TryParse(iso, out DateTime dt))
                return dt.ToLocalTime().ToString("HH:mm");
            return "";
        }
    }
}
