using System;
using HarmonyLib;
using RimAgent.Core;
using RimAgent.Domain;
using RimWorld;
using UnityEngine;
using Verse;

namespace RimAgent.UI
{
    /// <summary>
    /// Optionally opens the unified RimAgent mobile ChatRoomWindow once a colony save loads,
    /// handles safe Enter-to-chat activation when no blocking dialog/tab is open, and provides F8 toggle.
    /// Zero save-file footprint.
    /// </summary>
    [HarmonyPatch(typeof(MapInterface), nameof(MapInterface.MapInterfaceOnGUI_BeforeMainTabs))]
    internal static class ChatLauncherHud
    {
        private static ColonySession lastAutoOpenedSession;

        public static void Postfix()
        {
            try
            {
                if (Current.ProgramState != ProgramState.Playing)
                {
                    lastAutoOpenedSession = null;
                    return;
                }

                ColonySession col = RuntimeHost.ActiveColony;
                if (col == null)
                {
                    lastAutoOpenedSession = null;
                    return;
                }

                // Only check at entry. Closing the window keeps it closed for this load.
                if (!AgentConfig.TestMode && !ReferenceEquals(lastAutoOpenedSession, col))
                {
                    // WindowStack can become available a frame after the colony.
                    // Remember this load only when opening succeeded or the player opted out.
                    if (AgentConfig.Current.AutoOpenChat && ChatRoomWindow.EnsureOpen() == null) return;
                    lastAutoOpenedSession = col;
                }

                Event ev = Event.current;
                if (ev == null || ev.type != EventType.KeyDown) return;

                // F8 is also available when the bottom-right controls are hidden.
                if (ev.keyCode == KeyCode.F8
                    && GUIUtility.keyboardControl == 0
                    && string.IsNullOrEmpty(GUI.GetNameOfFocusedControl())
                    && !ChatRoomWindow.IsAnyInputActivelyFocused())
                {
                    ChatRoomWindow.Toggle();
                    ev.Use();
                    return;
                }

                // Press Enter to start chatting when chatroom is open & idle and no other dialog/tab is active
                if ((ev.keyCode == KeyCode.Return || ev.keyCode == KeyCode.KeypadEnter)
                    && !ev.control && !ev.alt && !ev.shift && !ev.command)
                {
                    ChatRoomWindow chatWin = ChatRoomWindow.FindOpen();
                    if (CanActivateChatByEnter(chatWin))
                    {
                        chatWin.ActivateInputFromHotkey();
                        ev.Use();
                    }
                }
            }
            catch (Exception e)
            {
                Log.WarningOnce("[RimAgent] ChatLauncherHud failed: " + e.Message, 7731942);
            }
        }

        private static bool CanActivateChatByEnter(ChatRoomWindow chatWin)
        {
            if (chatWin == null || !chatWin.IsOpen || chatWin.IsInputActive) return false;
            if (chatWin.LastExitedInputFrame == Time.frameCount) return false;
            if (GUIUtility.keyboardControl != 0 || !string.IsNullOrEmpty(GUI.GetNameOfFocusedControl())) return false;

            WindowStack ws = Find.WindowStack;
            if (ws == null || ws.AnySearchWidgetFocused || !ws.GetsInput(chatWin)) return false;

            var windows = ws.Windows;
            for (int i = 0; i < windows.Count; i++)
            {
                Window w = windows[i];
                if (w == null || ReferenceEquals(w, chatWin)) continue;

                // Any dialog/modal/popup/float menu or non-inspect MainTab blocks Enter-to-chat
                if (w.layer >= WindowLayer.Dialog) return false;
                if (w is FloatMenu) return false;
                if (w.absorbInputAroundWindow || w.forcePause || w.closeOnAccept || w.forceCatchAcceptAndCancelEventEvenIfUnfocused)
                    return false;
                if (w is MainTabWindow && !(w is MainTabWindow_Inspect))
                    return false;
            }

            return true;
        }
    }

    // Share the vanilla controls row so the launcher never floats over orders or inspect tabs.
    [HarmonyPatch(typeof(PlaySettings), nameof(PlaySettings.DoPlaySettingsGlobalControls))]
    internal static class ChatReopenButton
    {
        public static void Postfix(WidgetRow row, bool worldView)
        {
            if (worldView || row == null || Current.ProgramState != ProgramState.Playing ||
                Find.WindowStack == null || RuntimeHost.ActiveColony == null || ChatRoomWindow.FindOpen() != null) return;
            int unread = RuntimeHost.ActiveColony.Memory.GetTotalUnreadCount();
            string caption = unread > 0 ? "聊天 " + unread : "聊天";
            if (row.ButtonText(caption, "打开 RimAgent 聊天窗口（F8）"))
                ChatRoomWindow.EnsureOpen();
        }
    }

    /// <summary>
    /// While the player is explicitly typing in ChatRoomWindow, mark RimWorld's search-widget focus flag
    /// so Space (pause), 1/2/3/4 (speed), WASD, and other KeyBindingDef hotkeys never trigger accidentally.
    /// When the chatroom is in idle mode, this returns untouched so all game hotkeys work normally.
    /// </summary>
    [HarmonyPatch(typeof(WindowStack), nameof(WindowStack.AnySearchWidgetFocused), MethodType.Getter)]
    internal static class ChatInputSuppressesGameHotkeysPatch
    {
        public static void Postfix(ref bool __result)
        {
            if (!__result && ChatRoomWindow.IsAnyInputActivelyFocused())
            {
                __result = true;
            }
        }
    }
}
