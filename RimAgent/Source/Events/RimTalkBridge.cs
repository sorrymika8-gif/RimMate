using System;
using System.Reflection;
using HarmonyLib;
using RimAgent.Core;
using RimAgent.Domain;
using RimAgent.UI;
using RimTalk.Data;
using RimTalk.Service;
using RimTalk.Source.Data;
using RimTalk.UI;
using Verse;

namespace RimAgent.Events
{
    /// <summary>
    /// Bridges RimTalk's native player-to-pawn dialogue and colony announcements into RimAgent's two-tier chat rooms:
    /// - Talking to a RimAgent-bound pawn via RimTalk's native chat button routes into the "agents" room (@thatAgent),
    ///   displays the player's line in RimTalk's Overlay history, and skips RimTalk's own LLM call.
    /// - Colony announcements (isAnnouncement=true) route into the "colony" room while letting ordinary colonists react via RimTalk.
    /// - Ordinary non-bound colonist replies spoken via RimTalk are mirrored into the "colony" room.
    /// </summary>
    [HarmonyPatch(typeof(CustomDialogueService), nameof(CustomDialogueService.DispatchDialogue))]
    public static class RimTalkPlayerDialogueHook
    {
        public static bool Prefix(Pawn initiator, Pawn recipient, string message, bool isAnnouncement, string imageBase64)
        {
            try
            {
                if (ChatRoomService.IsDispatchingToRimTalk) return true;

                ColonySession col = RuntimeHost.ActiveColony;
                if (col == null) return true;

                string text = (message ?? "").Trim();
                if (text.Length == 0) return true;

                if (isAnnouncement)
                {
                    if (col.Agents.ListAll().Count > 0)
                    {
                        ChatRoomService.PostPlayerMessage(col, ChatRoomService.RoomColony, text, null,
                            fromRimTalk: true);
                        AgentLog.Info("RimTalk announcement routed to colony chatroom: " + text);
                    }
                    return true;
                }

                Pawn targetPawn = recipient ?? initiator;
                var bound = col.Agents.FindAllByPawn(targetPawn);
                if (bound.Count == 0)
                {
                    // Ordinary colonist direct chat via RimTalk UI -> mirror player's line into colony room and let RimTalk reply
                    if (targetPawn != null)
                    {
                        ChatRoomService.PostPlayerMessage(
                            col,
                            ChatRoomService.RoomColony,
                            text,
                            new[] { "pawn:" + targetPawn.ThingID },
                            fromRimTalk: true);
                    }
                    return true;
                }

                if (!ChatRoomService.ControlsRimTalkPawn(col, targetPawn)) return true;

                // Record player's line into RimTalk's ApiHistory for consistency
                try
                {
                    int convId = ApiHistory.NextConversationId();
                    ApiHistory.AddUserHistory(initiator, recipient, text, TalkType.User, convId);
                    Overlay.NotifyLogUpdated();
                }
                catch (Exception ex)
                {
                    AgentLog.Warn("RimTalk AddUserHistory failed: " + ex.Message);
                }

                var ids = bound.ConvertAll(a => "agent:" + Uri.EscapeDataString(a.AgentId));
                return ChatRoomService.PostPlayerMessage(col, ChatRoomService.RoomAgents, text, ids, fromRimTalk: true) == null;
            }
            catch (Exception e)
            {
                AgentLog.Warn("RimTalkPlayerDialogueHook error: " + e.Message);
                return true;
            }
        }
    }

    /// <summary>
    /// Prevents RimTalk's own built-in LLM from speaking on behalf of RimAgent-controlled colonists
    /// (e.g. during random chitchat or announcements), while keeping all other colonists 100% normal.
    /// </summary>
    [HarmonyPatch(typeof(TalkService), nameof(TalkService.GenerateTalk))]
    public static class RimTalkSuppressBoundPawnLlmHook
    {
        public static bool Prefix(TalkRequest talkRequest, ref bool __result)
        {
            try
            {
                ColonySession col = RuntimeHost.ActiveColony;
                if (col == null || talkRequest == null) return true;

                Pawn speaker = talkRequest.Initiator;
                if (!ChatRoomService.IsDispatchingToRimTalk && ChatRoomService.ControlsRimTalkPawn(col, speaker))
                {
                    __result = false;
                    return false;
                }

                // Prevent RimTalk multi-turn conversations from puppeteering a bound AI agent as a responder
                Pawn recipient = talkRequest.Recipient;
                if (ChatRoomService.ControlsRimTalkPawn(col, recipient))
                {
                    __result = false;
                    return false;
                }
            }
            catch (Exception e)
            {
                AgentLog.Warn("RimTalkSuppressBoundPawnLlmHook error: " + e.Message);
            }
            return true;
        }
    }

    /// <summary>
    /// Mirrors ordinary colonist dialogue spoken via RimTalk into the colony-wide ("colony") chat room
    /// while skipping entries already pushed by RimAgent itself.
    /// </summary>
    [HarmonyPatch(typeof(TalkHistory), nameof(TalkHistory.AddSpoken))]
    public static class RimTalkSpokenMirrorHook
    {
        public static void Postfix(Guid id)
        {
            try
            {
                ChatRoomService.IngestRimTalkSpoken(id);
            }
            catch (Exception e)
            {
                AgentLog.Warn("RimTalkSpokenMirrorHook error: " + e.Message);
            }
        }
    }

    /// <summary>
    /// Unifies RimTalk's screen Overlay display with RimAgent's mobile ChatRoomWindow:
    /// hides RimTalk's separate Overlay log box when UnifyRimTalkUi is enabled (while keeping
    /// in-world RimTalk speech bubbles and all RimTalk AI logic 100% active).
    /// </summary>
    [HarmonyPatch(typeof(OverlayPatch), "DrawOverlay")]
    public static class RimTalkUnifyOverlayPatchHook
    {
        public static bool Prefix()
        {
            try
            {
                if (AgentConfig.Current.UnifyRimTalkUi && RuntimeHost.ActiveColony != null)
                    return false;
            }
            catch { }
            return true;
        }
    }

    [HarmonyPatch(typeof(Overlay), nameof(Overlay.MapComponentOnGUI))]
    public static class RimTalkUnifyOverlayComponentHook
    {
        public static bool Prefix()
        {
            try
            {
                if (AgentConfig.Current.UnifyRimTalkUi && RuntimeHost.ActiveColony != null)
                    return false;
            }
            catch { }
            return true;
        }
    }

    /// <summary>
    /// Redirects RimTalk's bottom MainTab launcher to toggle our unified RimAgent ChatRoomWindow.
    /// </summary>
    [HarmonyPatch(typeof(OverlayTabLauncher), nameof(OverlayTabLauncher.PostOpen))]
    public static class RimTalkUnifyTabLauncherHook
    {
        public static bool Prefix(OverlayTabLauncher __instance)
        {
            try
            {
                if (AgentConfig.Current.UnifyRimTalkUi && RuntimeHost.ActiveColony != null)
                {
                    ChatRoomWindow.Toggle();
                    __instance?.Close(doCloseSound: false);
                    return false;
                }
            }
            catch (Exception e)
            {
                AgentLog.Warn("RimTalkUnifyTabLauncherHook error: " + e.Message);
            }
            return true;
        }
    }

    /// <summary>
    /// Intercepts RimTalk's pawn-level CustomDialogueWindow (Chat / Colony Announcement Gizmo)
    /// and redirects directly into the unified ChatRoomWindow with the matching room and @mention pre-filled.
    /// </summary>
    [HarmonyPatch(typeof(WindowStack), nameof(WindowStack.Add))]
    public static class RimTalkUnifyDialogueWindowHook
    {
        private static readonly FieldInfo RecipientField = AccessTools.Field(typeof(CustomDialogueWindow), "_recipient");
        private static readonly FieldInfo InitiatorField = AccessTools.Field(typeof(CustomDialogueWindow), "_initiator");
        private static readonly FieldInfo ModeField = AccessTools.Field(typeof(CustomDialogueWindow), "_mode");

        public static bool Prefix(Window window)
        {
            try
            {
                if (!AgentConfig.Current.UnifyRimTalkUi) return true;
                ColonySession col = RuntimeHost.ActiveColony;
                if (col == null) return true;
                if (!(window is CustomDialogueWindow dlg)) return true;

                Pawn recipient = RecipientField?.GetValue(dlg) as Pawn;
                Pawn initiator = InitiatorField?.GetValue(dlg) as Pawn;
                object modeObj = ModeField?.GetValue(dlg);
                bool isAnnounce = modeObj != null && string.Equals(modeObj.ToString(), "Announce", StringComparison.OrdinalIgnoreCase);

                Pawn target = recipient ?? initiator;
                if (!isAnnounce && target != null && col.Agents.FindByPawn(target) != null &&
                    !ChatRoomService.ControlsRimTalkPawn(col, target)) return true;
                ChatRoomWindow.OpenForRimTalkTarget(col, target, isAnnounce);
                return false;
            }
            catch (Exception e)
            {
                AgentLog.Warn("RimTalkUnifyDialogueWindowHook error: " + e.Message);
                return true;
            }
        }
    }
}
