using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using RimAgent.Core;
using RimAgent.Memory;
using RimTalk.Data;
using RimTalk.Service;
using RimTalk.Source.Data;
using RimTalk.UI;
using RimWorld;
using UnityEngine;
using Verse;

namespace RimAgent.Domain
{
    internal sealed class ChatRoomMember
    {
        public string Key { get; set; } = "";
        public string DisplayName { get; set; } = "";
        public string MentionToken { get; set; } = "";
        public string Role { get; set; } = "colonist"; // "all" | "agent" | "colonist" | "player"
        public string AgentId { get; set; } = "";
        public string PawnThingId { get; set; } = "";
        public Pawn Pawn { get; set; }
        public string ColorHex { get; set; } = "#CBD5E1";
        public bool IsOnline { get; set; }
        public bool CanReceive { get; set; }
        public string Location { get; set; } = "";
    }

    internal sealed class MentionResolution
    {
        public bool MentionAll { get; set; }
        public bool MentionPlayer { get; set; }
        public List<string> AgentIds { get; } = new List<string>();
        public List<Pawn> Colonists { get; } = new List<Pawn>();
        public List<string> Unresolved { get; } = new List<string>();
        public Dictionary<string, string[]> Candidates { get; } = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        public List<string> DisplayLabels { get; } = new List<string>();

        public bool HasAnyExplicitTarget => MentionAll || MentionPlayer || AgentIds.Count > 0 || Colonists.Count > 0;
    }

    internal static class ChatRoomService
    {
        public const string RoomAgents = "agents";
        public const string RoomColony = "colony";

        private static readonly Regex MentionRegex = new Regex(@"@((?:(?:agent|pawn):)?[^\s@，。！？、,：:;；()\[\]{}""'<>]+)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly ConcurrentDictionary<Guid, byte> OwnRimTalkLogIds = new ConcurrentDictionary<Guid, byte>();
        private static readonly ConcurrentDictionary<Guid, byte> IngestedRimTalkLogIds = new ConcurrentDictionary<Guid, byte>();
        private static int logAdds;

        [ThreadStatic]
        private static bool dispatchingToRimTalk;

        public static bool IsDispatchingToRimTalk => dispatchingToRimTalk;

        /// <summary>
        /// Active room currently being viewed in the in-game chat window (null if window is closed).
        /// Used to decide whether incoming messages increment the room's unread badge.
        /// </summary>
        public static string ActiveUiRoom { get; set; }

        internal static void ResetForUnload()
        {
            logAdds = 0;
            OwnRimTalkLogIds.Clear();
            IngestedRimTalkLogIds.Clear();
            ActiveUiRoom = null;
        }

        internal static string NormalizeMemoryRoom(string room) =>
            string.IsNullOrWhiteSpace(room) || string.Equals(room.Trim(), "all", StringComparison.OrdinalIgnoreCase)
                ? "all" : NormalizeRoom(room);

        public static string NormalizeRoom(string room, string fallback = RoomColony)
        {
            if (string.IsNullOrWhiteSpace(room)) return fallback;
            string r = room.Trim().ToLowerInvariant();
            if (r == "agents" || r == "agent" || r == "ai" || r == "team" || r == "private" || r == "小群" || r == "ai群")
                return RoomAgents;
            if (r == "colony" || r == "all" || r == "group" || r == "public" || r == "大群" || r == "全员")
                return RoomColony;
            return fallback;
        }

        public static string GetRoomDisplayName(string room)
        {
            return NormalizeRoom(room) == RoomAgents ? "AI 伙伴群" : "殖民地大群";
        }

        private static bool ShouldCountUnread(string room) =>
            !AgentConfig.Current.AutoMarkRead || !string.Equals(ActiveUiRoom, room, StringComparison.OrdinalIgnoreCase);

        // Retain IDs as long as RimTalk can replay them, including a reopened chat window.
        private static void PruneLogIds()
        {
            if (System.Threading.Interlocked.Increment(ref logAdds) % 512 != 0) return;
            try
            {
                var history = ApiHistory.GetAll();
                if (history == null) return;
                var active = new HashSet<Guid>(history.Where(row => row != null).Select(row => row.Id));
                foreach (var id in OwnRimTalkLogIds.Keys)
                    if (!active.Contains(id)) OwnRimTalkLogIds.TryRemove(id, out _);
                foreach (var id in IngestedRimTalkLogIds.Keys)
                    if (!active.Contains(id)) IngestedRimTalkLogIds.TryRemove(id, out _);
            }
            catch (Exception e) { AgentLog.Warn("RimTalk log pruning failed: " + e.Message); }
        }

        public static void RegisterOwnRimTalkLog(Guid logId)
        {
            if (logId == Guid.Empty) return;
            OwnRimTalkLogIds[logId] = 1;
            PruneLogIds();
        }

        public static bool IsOwnRimTalkLog(Guid logId)
        {
            return logId != Guid.Empty && OwnRimTalkLogIds.ContainsKey(logId);
        }

        public static List<ChatRoomMember> ListMembers(ColonySession session, string room, bool includeAllOption = true)
        {
            string normRoom = NormalizeRoom(room);
            var list = new List<ChatRoomMember>();
            if (includeAllOption)
            {
                list.Add(new ChatRoomMember
                {
                    Key = "all",
                    DisplayName = "所有人",
                    MentionToken = "所有人",
                    Role = "all",
                    CanReceive = true,
                    ColorHex = "#FBBF24",
                    IsOnline = true,
                });
            }

            if (session == null) return list;

            var boundPawnIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (AgentClient client in session.Agents.ListAll())
            {
                if (client?.Profile == null) continue;
                PawnHandle h = client.ResolvePawn();
                Pawn p = h != null ? h.Pawn : null;
                if (p != null && !string.IsNullOrEmpty(p.ThingID))
                    boundPawnIds.Add(p.ThingID);

                string label = !string.IsNullOrWhiteSpace(client.Profile.DisplayName)
                    ? client.Profile.DisplayName.Trim()
                    : (p != null ? p.LabelShort : client.AgentId);
                string token = "agent:" + Uri.EscapeDataString(client.AgentId);

                list.Add(new ChatRoomMember
                {
                    Key = "agent:" + client.AgentId,
                    DisplayName = label,
                    MentionToken = token,
                    Role = "agent",
                    AgentId = client.AgentId,
                    PawnThingId = p?.ThingID ?? client.Profile.PawnThingId ?? "",
                    Pawn = p,
                    ColorHex = string.IsNullOrWhiteSpace(client.Profile.ChatColor) ? "#7DD3FC" : client.Profile.ChatColor,
                    IsOnline = client.IsOnline,
                    CanReceive = client.IsOnline,
                    Location = h?.Location ?? "unbound",
                });
            }

            if (normRoom == RoomColony)
            {
                void AddPawn(Pawn p, string location)
                {
                    if (p == null || p.Dead || !p.IsFreeColonist || !boundPawnIds.Add(p.ThingID)) return;
                    bool reachable = p.Spawned && p.Map == Find.CurrentMap && !p.Downed;
                    list.Add(new ChatRoomMember
                    {
                        Key = "pawn:" + p.ThingID,
                        DisplayName = (p.LabelShort ?? p.Name?.ToStringShort ?? p.ThingID).Trim(),
                        MentionToken = "pawn:" + p.ThingID,
                        Role = "colonist",
                        PawnThingId = p.ThingID,
                        Pawn = p,
                        ColorHex = "#CBD5E1",
                        IsOnline = reachable,
                        CanReceive = reachable,
                        Location = location,
                    });
                }
                if (Find.Maps != null)
                    foreach (Map map in Find.Maps)
                        if (map?.mapPawns?.FreeColonists != null)
                            foreach (Pawn p in map.mapPawns.FreeColonists)
                                AddPawn(p, map == Find.CurrentMap ? "on_map" : "other_map:" + map.uniqueID);
                if (Find.WorldObjects?.Caravans != null)
                    foreach (var caravan in Find.WorldObjects.Caravans)
                        if (caravan?.Faction == Faction.OfPlayer)
                            foreach (Pawn p in caravan.PawnsListForReading) AddPawn(p, "in_caravan");
            }

            return list;
        }

        public static MentionResolution ResolveMentions(
            ColonySession session,
            string room,
            string text,
            IEnumerable<string> explicitMentions = null, bool parseMentions = true)
        {
            var res = new MentionResolution();
            var tokens = new List<string>();
            if (explicitMentions != null)
                foreach (string token in explicitMentions)
                {
                    string trimmed = token?.Trim().TrimStart('@') ?? "";
                    if (trimmed.Length == 0) res.Unresolved.Add(token ?? "");
                    else tokens.Add(trimmed);
                }
            if (tokens.Count == 0 && parseMentions && !string.IsNullOrEmpty(text))
                foreach (Match match in MentionRegex.Matches(text)) tokens.Add(match.Groups[1].Value);
            if (tokens.Count == 0 || session == null) return res;
            var members = ListMembers(session, room, false);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool NameMatches(ChatRoomMember m, string token)
            {
                if (Eq(m.DisplayName, token) || Eq(m.Pawn?.LabelShort, token) || Eq(m.Pawn?.Name?.ToStringFull, token)) return true;
                if (m.Role != "agent") return false;
                var profile = session.Agents.Get(m.AgentId)?.Profile;
                if (Eq(profile?.CharacterId, token)) return true;
                foreach (var def in CharacterModRegistry.All)
                    if (Eq(def.characterId, profile?.CharacterId) && def.mentionAliases?.Exists(a => Eq(a, token)) == true) return true;
                return false;
            }
            foreach (string token in tokens)
            {
                bool typed = token.StartsWith("agent:", StringComparison.OrdinalIgnoreCase) ||
                             token.StartsWith("pawn:", StringComparison.OrdinalIgnoreCase);
                var matches = members.FindAll(m => typed ? Eq(m.MentionToken, token) || Eq(m.Key, token) :
                    Eq(m.AgentId, token) || Eq(m.PawnThingId, token));
                if (!typed && matches.Count == 0)
                {
                    switch (token.ToLowerInvariant())
                    {
                        case "all": case "everyone": case "所有人": case "全体": case "大家": case "全体成员":
                            if (!res.MentionAll) res.DisplayLabels.Add("所有人");
                            res.MentionAll = true;
                            continue;
                        case "player": case "玩家": case "指挥官": case "老板":
                            if (!res.MentionPlayer) res.DisplayLabels.Add("玩家");
                            res.MentionPlayer = true;
                            continue;
                    }
                    matches = members.FindAll(m => NameMatches(m, token));
                }
                if (matches.Count != 1)
                {
                    res.Unresolved.Add(token);
                    if (matches.Count == 0 && !typed)
                        matches = members.FindAll(m => m.DisplayName.IndexOf(token, StringComparison.OrdinalIgnoreCase) >= 0 ||
                            m.AgentId.IndexOf(token, StringComparison.OrdinalIgnoreCase) >= 0);
                    res.Candidates[token] = matches.Select(m => m.MentionToken).ToArray();
                    continue;
                }
                var found = matches[0];
                if (!seen.Add(found.Key)) continue;
                if (found.Role == "agent") res.AgentIds.Add(found.AgentId);
                else res.Colonists.Add(found.Pawn);
                res.DisplayLabels.Add(found.DisplayName);
            }
            return res;
        }

        private static bool Eq(string a, string b)
        {
            return !string.IsNullOrWhiteSpace(a) && string.Equals(a.Trim(), b, StringComparison.OrdinalIgnoreCase);
        }

        internal static bool ContainsMention(string text, string token)
        {
            foreach (Match match in MentionRegex.Matches(text ?? ""))
                if (Eq(match.Groups[1].Value, token)) return true;
            return false;
        }

        /// <summary>
        /// Posts a player chat message into either the AI companion room ("agents") or colony-wide room ("colony"),
        /// routes SSE notifications according to @mentions, and bridges colony-room speech to RimTalk when appropriate.
        /// </summary>
        public static ChatRecord PostPlayerMessage(
            ColonySession session,
            string room,
            string text,
            IEnumerable<string> explicitMentions = null,
            bool fromRimTalk = false, bool parseMentions = true, bool requestReply = false)
        {
            if (session == null) return null;
            string cleanText = (text ?? "").Trim();
            if (cleanText.Length == 0) return null;

            string normRoom = string.IsNullOrWhiteSpace(room) ? RoomAgents : NormalizeRoom(room, null);
            if (normRoom == null) return null;
            MentionResolution mentions = ResolveMentions(session, normRoom, cleanText, explicitMentions, parseMentions);
            if (mentions.Unresolved.Count != 0) return null;
            string legacySingleAgent = (!mentions.MentionAll && mentions.AgentIds.Count == 1)
                ? mentions.AgentIds[0]
                : null;

            bool unread = ShouldCountUnread(normRoom) && fromRimTalk;
            List<string> targetAgentIds = mentions.MentionAll || !mentions.HasAnyExplicitTarget ? null : mentions.AgentIds;
            ChatRecord rec = session.Memory.AppendChat(
                role: "player",
                speaker: "玩家",
                text: cleanText,
                agentId: null,
                targetAgentId: legacySingleAgent,
                color: "#FFFFFF",
                room: normRoom,
                mentions: mentions.DisplayLabels,
                source: fromRimTalk ? "rimtalk" : "chatroom",
                pawnThingId: null,
                incrementUnread: unread, targetAgentIds: targetAgentIds);

            if (targetAgentIds == null || targetAgentIds.Count > 0)
            {
                string roomTag = "[" + GetRoomDisplayName(normRoom) + "]";
                session.EmitEvent(
                    type: "player_chat",
                    severity: "high",
                    summary: roomTag + " 玩家说：" + cleanText,
                    agentId: legacySingleAgent,
                    data: new
                    {
                        chatId = rec.Id,
                        room = normRoom,
                        roomName = GetRoomDisplayName(normRoom),
                        text = cleanText,
                        targetAgentId = legacySingleAgent,
                        targetAgentIds,
                        mentions = mentions.DisplayLabels,
                        mentionAll = mentions.MentionAll,
                        fromRimTalk,
                    },
                    excludeAgentId: null,
                    targetAgentIds: targetAgentIds);
            }

            if (!fromRimTalk && normRoom == RoomColony && requestReply)
                DispatchReplies(null, cleanText, mentions);
            return rec;
        }

        private static List<object> DispatchReplies(Pawn initiator, string text, MentionResolution mentions)
        {
            var result = new List<object>();
            if (dispatchingToRimTalk) return result;
            try
            {
                dispatchingToRimTalk = true;
                void Send(Pawn target)
                {
                    string pawnId = target?.ThingID;
                    if (target != null && (target.Dead || !target.Spawned || target.Map != Find.CurrentMap || target.Downed ||
                        (initiator != null && initiator.Map != target.Map)))
                    {
                        result.Add(new { pawnId, dispatched = false, reason = "unavailable" });
                        return;
                    }
                    try
                    {
                        CustomDialogueService.DispatchDialogue(initiator, target, text, target == null, null);
                        result.Add(new { pawnId, dispatched = true });
                    }
                    catch (Exception e) { result.Add(new { pawnId, dispatched = false, reason = e.Message }); }
                }
                foreach (Pawn target in mentions.Colonists) Send(target);
                if (mentions.Colonists.Count == 0 && (mentions.MentionAll || !mentions.HasAnyExplicitTarget)) Send(null);
            }
            finally { dispatchingToRimTalk = false; }
            return result;
        }

        /// <summary>
        /// Posts an AI Agent message into a room, handles @mention routing to other agents & colonists,
        /// and optionally mirrors to RimTalk bubbles/Overlay.
        /// </summary>
        public static object PostAgentMessage(
            ColonySession session,
            AgentClient client,
            PawnHandle handle,
            string requestedRoom,
            string text,
            IEnumerable<string> explicitMentions = null,
            bool parseMentions = true, bool? showBubble = null, bool requestReply = false,
            bool preview = false, string replyToChatId = null, string primaryTarget = null)
        {
            string cleanText = (text ?? "").Trim();
            if (cleanText.Length == 0)
                return new { ok = false, error = "empty text" };

            ChatRecord reply = null;
            if (!string.IsNullOrWhiteSpace(replyToChatId))
            {
                reply = session.Memory.FindChat(replyToChatId);
                if (reply == null) return new { ok = false, error = "unknown replyToChatId", replyToChatId };
            }
            bool explicitRoom = !string.IsNullOrWhiteSpace(requestedRoom);
            string normRoom = explicitRoom ? NormalizeRoom(requestedRoom, null) : reply?.Room ?? RoomAgents;
            if (normRoom != RoomColony && normRoom != RoomAgents)
                return new { ok = false, error = "unknown room", requestedRoom };
            string roomSource = explicitRoom ? "explicit" : reply != null ? "replyToChatId" : "default";
            MentionResolution mentions = ResolveMentions(session, normRoom, cleanText, explicitMentions, parseMentions);
            if (mentions.Unresolved.Count > 0)
                return new { ok = false, error = "unknown or ambiguous mention", room = normRoom, roomSource,
                    unresolved = mentions.Unresolved, candidates = mentions.Candidates };
            var peerTargets = mentions.MentionAll || !mentions.HasAnyExplicitTarget ? null :
                mentions.AgentIds.FindAll(id => !Eq(id, client.AgentId));
            bool notifyPeers = peerTargets == null || peerTargets.Count > 0;
            var targetPawnIds = mentions.Colonists.Select(p => p.ThingID).ToArray();
            if (requestReply && (normRoom != RoomColony || !AgentConfig.Current.AllowRimTalkReply ||
                handle?.Pawn == null || !handle.Pawn.Spawned || handle.Pawn.Map != Find.CurrentMap))
                return new { ok = false, error = "RimTalk reply requires colony room, enabled setting and a local bound pawn" };
            if (requestReply && mentions.HasAnyExplicitTarget && !mentions.MentionAll && mentions.Colonists.Count == 0)
                return new { ok = false, error = "No RimTalk colonist selected" };

            string speaker = client.Profile.DisplayName;
            if (string.IsNullOrWhiteSpace(speaker) && handle?.Pawn != null) speaker = handle.Pawn.LabelShort;
            if (string.IsNullOrWhiteSpace(speaker)) speaker = client.AgentId;

            string legacyTargetAgent = (!mentions.MentionAll && mentions.AgentIds.Count == 1)
                ? mentions.AgentIds[0]
                : null;

            // A multi-target message has no implicit primary recipient.
            var primary = mentions;
            if (!string.IsNullOrWhiteSpace(primaryTarget))
            {
                primary = ResolveMentions(session, normRoom, null, new[] { primaryTarget }, false);
                if (primary.Unresolved.Count > 0 || primary.AgentIds.Count + primary.Colonists.Count != 1 ||
                    (!mentions.MentionAll && !primary.AgentIds.Any(mentions.AgentIds.Contains) && !primary.Colonists.Any(mentions.Colonists.Contains)))
                    return new { ok = false, error = "primaryTarget must identify a recipient", primaryTarget };
            }
            Pawn recipientPawn = null;
            string recipientLabel = null;
            if (!primary.MentionAll && !primary.MentionPlayer && primary.AgentIds.Count + primary.Colonists.Count == 1)
            {
                recipientPawn = primary.Colonists.Count == 1 ? primary.Colonists[0] :
                    session.Agents.Get(primary.AgentIds[0])?.ResolvePawn()?.Pawn;
                recipientLabel = primary.DisplayLabels[0];
            }

            bool wantWorldBubbles = showBubble ?? (normRoom == RoomColony || AgentConfig.Current.ShowAgentRoomBubbles);
            if (preview)
                return new { ok = true, preview, room = normRoom, roomSource, replyToChatId = reply?.Id,
                    targetAgentIds = peerTargets, targetPawnIds, broadcast = peerTargets == null, notifyPeers,
                    mentions = mentions.DisplayLabels, requestReply, primaryTarget = recipientLabel, showBubble = wantWorldBubbles };
            bool bubbleShown = false;
            bool rimTalkOverlaySent = false;

            if (wantWorldBubbles)
            {
                int convId = ApiHistory.NextConversationId();
                TalkType talkType = recipientPawn != null ? TalkType.Chitchat : TalkType.Announcement;
                rimTalkOverlaySent = PushToRimTalkOverlay(handle?.Pawn, recipientPawn, speaker, recipientLabel, cleanText, convId, talkType);

                if (handle != null && handle.Found && handle.Pawn != null && handle.Pawn.Spawned && handle.MapHeld != null)
                {
                    Pawn p = handle.Pawn;
                    try
                    {
                        SpeechBubbleDrawer.AddBubble(p, cleanText, convId, InteractionType.Chat, talkType, false);
                        bubbleShown = true;
                    }
                    catch (Exception e)
                    {
                        AgentLog.Warn("SpeechBubbleDrawer.AddBubble failed: " + e.Message);
                    }

                    if (!bubbleShown)
                    {
                        Color color = ParseHexColor(client.Profile.ChatColor, new Color(0.49f, 0.83f, 0.99f));
                        MoteMaker.ThrowText(p.DrawPos + new Vector3(0f, 0f, 0.9f), p.Map, "【" + speaker + "】" + cleanText, color, 9f);
                        bubbleShown = true;
                    }
                }
            }

            var replyDispatches = requestReply ? DispatchReplies(handle.Pawn, cleanText, mentions) : null;
            bool unread = ShouldCountUnread(normRoom);
            ChatRecord rec = session.Memory.AppendChat(
                role: "agent",
                speaker: speaker,
                text: cleanText,
                agentId: client.AgentId,
                targetAgentId: legacyTargetAgent,
                color: client.Profile.ChatColor,
                room: normRoom,
                mentions: mentions.DisplayLabels,
                source: "agent",
                pawnThingId: handle?.Pawn?.ThingID ?? client.Profile.PawnThingId,
                incrementUnread: unread, targetAgentIds: peerTargets, replyToChatId: reply?.Id);

            if (notifyPeers)
            {
                string singlePeer = (peerTargets != null && peerTargets.Count == 1) ? peerTargets[0] : null;
                string roomTag = "[" + GetRoomDisplayName(normRoom) + "]";
                string mentionTag = mentions.DisplayLabels.Count > 0
                    ? (" [@" + string.Join(" @", mentions.DisplayLabels) + "]")
                    : "";
                session.EmitEvent(
                    type: "agent_chat",
                    severity: "normal",
                    summary: roomTag + " " + speaker + mentionTag + "说：" + cleanText,
                    agentId: singlePeer,
                    data: new
                    {
                        chatId = rec.Id,
                        room = normRoom,
                        roomName = GetRoomDisplayName(normRoom),
                        speaker,
                        speakerAgentId = client.AgentId,
                        replyToChatId = reply?.Id,
                        targetPawnIds,
                        targetAgentId = singlePeer,
                        targetAgentIds = peerTargets,
                        mentions = mentions.DisplayLabels,
                        text = cleanText,
                    },
                    excludeAgentId: client.AgentId,
                    targetAgentIds: peerTargets);
            }

            return new
            {
                ok = true,
                message = bubbleShown
                    ? ("said in " + normRoom + " + RimTalk bubble as " + speaker)
                    : ("said in " + normRoom + " chatroom as " + speaker),
                data = new
                {
                    chatId = rec.Id,
                    room = normRoom,
                    mentions = mentions.DisplayLabels,
                    bubbleShown,
                    rimTalkOverlaySent,
                    location = handle?.Location ?? "unknown",
                    targetAgentId = legacyTargetAgent,
                    roomSource,
                    replyToChatId = reply?.Id,
                    targetAgentIds = peerTargets,
                    targetPawnIds,
                    notifyPeers,
                    broadcast = peerTargets == null,
                    primaryTarget = recipientLabel,
                    replyDispatches,
                },
            };
        }

        /// <summary>
        /// Captures non-agent colonist dialogue spoken via RimTalk and mirrors it into the "colony" group chat.
        /// </summary>
        public static void IngestRimTalkSpoken(Guid apiLogId)
        {
            if (apiLogId == Guid.Empty) return;
            if (IsOwnRimTalkLog(apiLogId)) return;
            if (!IngestedRimTalkLogIds.TryAdd(apiLogId, 1)) return;
            PruneLogIds();

            ColonySession session = RuntimeHost.ActiveColony;
            if (session == null) return;

            try
            {
                ApiLog log = ApiHistory.GetApiLog(apiLogId);
                if (log == null) return;
                IngestRimTalkApiLog(session, log, allowUnread: true);
            }
            catch (Exception e)
            {
                AgentLog.Warn("IngestRimTalkSpoken error: " + e.Message);
            }
        }

        public static void SyncExistingRimTalkHistory(ColonySession session)
        {
            if (session == null) return;
            try
            {
                IEnumerable<ApiLog> all = ApiHistory.GetAll();
                if (all == null) return;
                foreach (ApiLog log in all)
                {
                    if (log == null || log.Id == Guid.Empty) continue;
                    if (IsOwnRimTalkLog(log.Id)) continue;
                    if (log.SpokenTick <= 0 && log.SpokenTime == null) continue;
                    if (!IngestedRimTalkLogIds.TryAdd(log.Id, 1)) continue;
                    IngestRimTalkApiLog(session, log, allowUnread: false);
                }
            }
            catch (Exception e)
            {
                AgentLog.Warn("SyncExistingRimTalkHistory error: " + e.Message);
            }
        }

        private static void IngestRimTalkApiLog(ColonySession session, ApiLog log, bool allowUnread)
        {
            if (session == null || log == null) return;
            string text = (log.Response ?? "").Trim();
            if (text.Length == 0) return;

            string rawName = (log.Name ?? "").Trim();
            // RimTalk may emit another speaker's turn. Only trust an unambiguous pawn on this request.
            var participants = new[] { log.TalkRequest?.Initiator, log.TalkRequest?.Recipient };
            Pawn actualSpeakerPawn = participants[0];
            if (!string.IsNullOrEmpty(rawName))
            {
                var matches = participants.Where(p => p != null &&
                    (Eq(p.LabelShort, rawName) || Eq(p.Name?.ToStringFull, rawName) || Eq(p.ThingID, rawName))).Distinct().ToList();
                actualSpeakerPawn = matches.Count == 1 ? matches[0] : null;
            }
            if (ControlsRimTalkPawn(session, actualSpeakerPawn)) return;

            string speaker = !string.IsNullOrEmpty(rawName)
                ? rawName
                : (actualSpeakerPawn?.LabelShort ?? "殖民者");

            var mentions = new List<string>();
            if (!string.IsNullOrWhiteSpace(log.TargetName))
                mentions.Add(log.TargetName.Trim());

            bool unread = allowUnread && ShouldCountUnread(RoomColony);
            var rec = session.Memory.AppendChat(
                role: "colonist",
                speaker: speaker,
                text: text,
                agentId: null,
                targetAgentId: null,
                color: "#CBD5E1",
                room: RoomColony,
                mentions: mentions,
                source: "rimtalk",
                pawnThingId: actualSpeakerPawn?.ThingID,
                incrementUnread: unread);
            if (allowUnread && AgentConfig.Current.EmitColonistChat)
                session.EmitEvent("colonist_chat", "normal", speaker + "说：" + text,
                    data: new { chatId = rec.Id, room = RoomColony, speaker, text, pawnThingId = actualSpeakerPawn?.ThingID,
                        speakerUnverified = actualSpeakerPawn == null, mentions, source = "rimtalk" });
        }

        internal static bool ControlsRimTalkPawn(ColonySession session, Pawn pawn)
        {
            if (session == null || pawn == null) return false;
            var agents = session.Agents.FindAllByPawn(pawn);
            return agents.Count > 0 && (!AgentConfig.Current.RimTalkWhenOffline || agents.Exists(a => a.IsOnline));
        }

        private static bool PushToRimTalkOverlay(
            Pawn initiator,
            Pawn recipient,
            string speaker,
            string targetName,
            string text,
            int convId,
            TalkType talkType)
        {
            if (initiator == null) return false;
            try
            {
                var talkReq = new TalkRequest(text, initiator, recipient, talkType);
                ApiLog apiLog = ApiHistory.AddRequest(talkReq, Channel.Stream);
                if (apiLog == null) return false;

                RegisterOwnRimTalkLog(apiLog.Id);
                apiLog.ConversationId = convId;
                ApiLog updatedLog = ApiHistory.AddResponse(apiLog.Id, text, speaker, "Chat", null, 0, targetName) ?? apiLog;
                updatedLog.SpokenTick = Find.TickManager != null ? Find.TickManager.TicksGame : 0;
                updatedLog.SpokenTime = DateTime.Now;

                TalkHistory.AddSpoken(apiLog.Id);
                Overlay.NotifyLogUpdated();
                return true;
            }
            catch (Exception e)
            {
                AgentLog.Warn("PushToRimTalkOverlay failed: " + e.Message);
                return false;
            }
        }

        public static Color ParseHexColor(string hex, Color fallback)
        {
            if (string.IsNullOrWhiteSpace(hex)) return fallback;
            string s = hex.Trim().TrimStart('#');
            if (s.Length != 6) return fallback;
            try
            {
                byte r = Convert.ToByte(s.Substring(0, 2), 16);
                byte g = Convert.ToByte(s.Substring(2, 2), 16);
                byte b = Convert.ToByte(s.Substring(4, 2), 16);
                return new Color(r / 255f, g / 255f, b / 255f);
            }
            catch { return fallback; }
        }
    }
}
