using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using RimAgent.Core;
using Verse;

namespace RimAgent.Memory
{
    public sealed class ChatRecord
    {
        public string Id { get; set; }
        public string Ts { get; set; }
        public int Tick { get; set; }
        public string Room { get; set; } = "colony"; // "agents" | "colony"
        public string Speaker { get; set; }
        public string Role { get; set; } // "player" | "agent" | "colonist" | "system"
        public string Source { get; set; } = "chatroom"; // "chatroom" | "rimtalk" | "agent"
        public string AgentId { get; set; }
        public string PawnThingId { get; set; }
        public List<string> TargetAgentIds { get; set; }
        public string ReplyToChatId { get; set; }
        public string TargetAgentId { get; set; } // legacy single target (still populated when single agent mentioned)
        public List<string> Mentions { get; set; } // resolved @mentions for UI & routing
        public string Color { get; set; }
        public string Text { get; set; }
    }

    public sealed class EventRecord
    {
        public long Seq { get; set; }
        public string Id { get; set; }
        public string Ts { get; set; }
        public int Tick { get; set; }
        public string ColonyId { get; set; }
        public string SessionId { get; set; }
        public string Type { get; set; }
        public string Severity { get; set; }
        public string AgentId { get; set; }
        public List<string> TargetAgentIds { get; set; }
        public string ExcludeAgentId { get; set; }
        public string Summary { get; set; }
        public object Data { get; set; }
    }

    internal sealed class MemoryStore
    {
        private readonly object sync = new object();
        private readonly string chatPath;
        private readonly string eventsPath;
        private readonly List<ChatRecord> chatBuffer = new List<ChatRecord>();
        private readonly List<EventRecord> eventBuffer = new List<EventRecord>();
        private readonly Dictionary<string, int> unreadByRoom = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            ["agents"] = 0,
            ["colony"] = 0,
        };
        private const int MaxBuffer = 400;
        private long chatSeq = 0;

        public long ChatVersion { get; private set; } = 0;

        public MemoryStore(string colonyId)
        {
            string colonyDir = Path.Combine(AgentConfig.RootDir, "memory", Sanitize(colonyId));
            Directory.CreateDirectory(colonyDir);
            chatPath = Path.Combine(colonyDir, "chat.jsonl");
            eventsPath = Path.Combine(colonyDir, "events.jsonl");
            LoadTail(chatPath, chatBuffer, MaxBuffer);
            foreach (ChatRecord rec in chatBuffer)
            {
                if (rec != null && string.IsNullOrWhiteSpace(rec.Room))
                    rec.Room = "colony";
            }
            LoadTail(eventsPath, eventBuffer, MaxBuffer);
            ChatVersion = chatBuffer.Count;
        }

        public ChatRecord AppendChat(
            string role,
            string speaker,
            string text,
            string agentId = null,
            string targetAgentId = null,
            string color = null,
            string room = "colony",
            List<string> mentions = null,
            string source = "chatroom",
            string pawnThingId = null,
            bool incrementUnread = false, List<string> targetAgentIds = null, string replyToChatId = null)
        {
            string normRoom = string.Equals(room, "agents", StringComparison.OrdinalIgnoreCase) ? "agents" : "colony";
            var rec = new ChatRecord
            {
                Id = "chat-" + DateTime.UtcNow.Ticks.ToString(CultureInfo.InvariantCulture) + "-" + (++chatSeq),
                Ts = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
                Tick = Find.TickManager != null ? Find.TickManager.TicksGame : 0,
                Room = normRoom,
                Role = role ?? "agent",
                Source = string.IsNullOrWhiteSpace(source) ? "chatroom" : source,
                Speaker = speaker ?? "Agent",
                AgentId = agentId,
                PawnThingId = pawnThingId,
                TargetAgentId = targetAgentId,
                TargetAgentIds = targetAgentIds == null ? null : new List<string>(targetAgentIds),
                ReplyToChatId = replyToChatId,
                Mentions = (mentions != null && mentions.Count > 0) ? new List<string>(mentions) : null,
                Color = color,
                Text = text ?? "",
            };
            lock (sync)
            {
                chatBuffer.Add(rec);
                if (chatBuffer.Count > MaxBuffer) chatBuffer.RemoveAt(0);
                ChatVersion++;
                if (incrementUnread)
                {
                    unreadByRoom[normRoom] = (unreadByRoom.TryGetValue(normRoom, out int cur) ? cur : 0) + 1;
                }
                AppendJsonLine(chatPath, rec);
            }
            return rec;
        }

        public int GetUnreadCount(string room)
        {
            string norm = string.Equals(room, "agents", StringComparison.OrdinalIgnoreCase) ? "agents" : "colony";
            lock (sync)
            {
                return unreadByRoom.TryGetValue(norm, out int cur) ? cur : 0;
            }
        }

        public int GetTotalUnreadCount()
        {
            lock (sync)
            {
                int total = 0;
                foreach (int v in unreadByRoom.Values) total += v;
                return total;
            }
        }

        public void MarkRoomRead(string room)
        {
            string norm = string.Equals(room, "agents", StringComparison.OrdinalIgnoreCase) ? "agents" : "colony";
            lock (sync)
            {
                unreadByRoom[norm] = 0;
            }
        }

        // Heartbeats are delivered live by ColonySession. An offset must identify
        // the same row whether Page reads the in-memory tail or the full log.
        private static bool IsHeartbeat(EventRecord rec) =>
            string.Equals(rec.Type, "heartbeat", StringComparison.OrdinalIgnoreCase);

        public void AppendEvent(EventRecord rec)
        {
            if (rec == null || IsHeartbeat(rec)) return;
            lock (sync)
            {
                eventBuffer.Add(rec);
                if (eventBuffer.Count > MaxBuffer) eventBuffer.RemoveAt(0);
                AppendJsonLine(eventsPath, rec);
            }
        }

        public ChatRecord FindChat(string id) => Page(chatBuffer, chatPath, 1, 0, r => r.Id == id).FirstOrDefault();

        public List<ChatRecord> GetRecentChat(int limit = 50, string room = null, int offset = 0)
        {
            bool all = string.IsNullOrWhiteSpace(room) || string.Equals(room, "all", StringComparison.OrdinalIgnoreCase);
            return Page(chatBuffer, chatPath, limit, offset,
                r => all || string.Equals(string.IsNullOrWhiteSpace(r.Room) ? "colony" : r.Room, room, StringComparison.OrdinalIgnoreCase));
        }

        public List<EventRecord> GetRecentEvents(int limit = 50, int offset = 0, string sessionId = null, string agentId = null) =>
            Page(eventBuffer, eventsPath, limit, offset,
                r => (string.IsNullOrEmpty(sessionId) || r.SessionId == sessionId) &&
                     (string.IsNullOrEmpty(agentId) || Transport.HttpServer.ShouldDeliver(r, agentId)));

        // Page from the most recent matching row. Keep chronological order inside each page.
        private List<T> Page<T>(List<T> buffer, string path, int limit, int offset, Func<T, bool> match)
        {
            if (limit < 1 || offset < 0) throw new ArgumentOutOfRangeException();
            lock (sync)
            {
                var rows = buffer.Where(match).ToList();
                long needed = (long)offset + limit;
                if (rows.Count < needed && buffer.Count == MaxBuffer)
                    rows = ReadRows<T>(path).Where(match).TakeLast((int)Math.Min(int.MaxValue, needed)).ToList();
                int end = Math.Max(0, rows.Count - offset), start = Math.Max(0, end - limit);
                return rows.GetRange(start, end - start);
            }
        }

        private static IEnumerable<T> ReadRows<T>(string path)
        {
            if (!File.Exists(path)) yield break;
            foreach (string line in File.ReadLines(path, Encoding.UTF8))
            {
                T obj;
                try { obj = JsonCodec.Deserialize<T>(line); }
                catch (System.Text.Json.JsonException) { continue; }
                if (obj is EventRecord ev && IsHeartbeat(ev)) continue;
                if (obj != null) yield return obj;
            }
        }

        private static void LoadTail<T>(string path, List<T> target, int max)
        {
            try { target.AddRange(ReadRows<T>(path).TakeLast(max)); }
            catch (Exception e) { Log.Warning("[RimAgent] MemoryStore load failed (" + path + "): " + e.Message); }
        }

        private static void AppendJsonLine<T>(string path, T obj)
        {
            try
            {
                string line = JsonCodec.Serialize(obj);
                File.AppendAllText(path, line + "\n", new UTF8Encoding(false));
            }
            catch (Exception e)
            {
                Log.Warning("[RimAgent] MemoryStore append failed: " + e.Message);
            }
        }

        private static string Sanitize(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return "unknown";
            var sb = new StringBuilder(s.Length);
            foreach (char c in s)
            {
                if (char.IsLetterOrDigit(c) || c == '-' || c == '_') sb.Append(c);
                else sb.Append('_');
            }
            return sb.ToString();
        }
    }
}
