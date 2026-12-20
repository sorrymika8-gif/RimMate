using System;
using System.Collections.Generic;
using System.Text.Json;
using RimAgent.Core;
using RimAgent.Domain;

namespace RimAgent.Actions
{
    internal static class SocialActions
    {
        internal static string ParseChat(JsonElement body, out string text, out string room, out List<string> mentions)
        {
            text = JsonCodec.GetStr(body, "text").Trim();
            room = JsonCodec.GetStr(body, "room").Trim();
            mentions = JsonCodec.GetStringList(body, "mentions");
            if (text.Length == 0) return "empty text";
            foreach (string field in new[] { "text", "room", "targetAgentId" })
            {
                if (JsonCodec.TryGetPropCI(body, field, out var supplied) &&
                    (supplied.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(supplied.GetString())))
                    return field + " must be a nonempty string";
            }
            if (room.Length > 0 && room != ChatRoomService.RoomAgents && room != ChatRoomService.RoomColony)
                return "unknown room";

            // Only omission allows a single target or inline mentions to determine the recipients.
            if (JsonCodec.TryGetPropCI(body, "mentions", out var recipients))
            {
                if (recipients.ValueKind != JsonValueKind.Array || mentions.Count == 0 ||
                    recipients.GetArrayLength() != mentions.Count)
                    return "mentions must be a nonempty array of nonempty strings";
            }
            else if (JsonCodec.TryGetPropCI(body, "targetAgentId", out var target))
                mentions.Add("agent:" + Uri.EscapeDataString(target.GetString().Trim()));
            return null;
        }

        public static object Say(ColonySession session, AgentClient client, PawnHandle handle, JsonElement body)
        {
            string invalid = ParseChat(body, out var text, out var room, out var mentions);
            if (invalid != null) return ActionResult.Fail(invalid);
            foreach (string field in new[] { "replyToChatId", "primaryTarget" })
            {
                if (JsonCodec.TryGetPropCI(body, field, out var supplied) &&
                    (supplied.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(supplied.GetString())))
                    return ActionResult.Fail(field + " must be a nonempty string");
            }

            return ChatRoomService.PostAgentMessage(session, client, handle, room, text, mentions,
                parseMentions: JsonCodec.GetBool(body, "parseMentions", true),
                showBubble: JsonCodec.GetNullableBool(body, "showBubble"),
                requestReply: JsonCodec.GetBool(body, "requestReply"),
                preview: JsonCodec.GetBool(body, "preview"),
                replyToChatId: JsonCodec.GetStr(body, "replyToChatId", "").Trim(),
                primaryTarget: JsonCodec.GetStr(body, "primaryTarget", "").Trim());
        }
    }
}
