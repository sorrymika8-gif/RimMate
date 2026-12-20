using System.Linq;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using RimAgent.Actions;
using RimAgent.Core;
using RimAgent.Domain;
using RimAgent.Memory;
using RimAgent.Perception;
using Verse;

namespace RimAgent.Transport
{
    internal sealed class McpEventChannel
    {
        private readonly object sync = new object();
        private readonly Queue<EventRecord> queue = new Queue<EventRecord>();
        private readonly List<TaskCompletionSource<bool>> waiters = new List<TaskCompletionSource<bool>>();
        private long consumed, droppedThrough;
        public long DroppedThrough { get { lock (sync) return droppedThrough; } }

        public string AgentId { get; }

        public McpEventChannel(string agentId)
        {
            AgentId = string.IsNullOrWhiteSpace(agentId) ? "default" : agentId.Trim();
        }

        public int BufferedCount
        {
            get { lock (sync) return queue.Count(e => e.Seq > consumed); }
        }

        public void Enqueue(EventRecord ev)
        {
            if (ev == null) return;
            List<TaskCompletionSource<bool>> toWake = null;
            lock (sync)
            {
                queue.Enqueue(ev);
                while (queue.Count > Math.Max(1, AgentConfig.Current.EventBufferSize)) droppedThrough = queue.Dequeue().Seq;
                if (waiters.Count > 0)
                {
                    toWake = new List<TaskCompletionSource<bool>>(waiters);
                    waiters.Clear();
                }
            }
            if (toWake != null)
            {
                foreach (var tcs in toWake)
                    tcs.TrySetResult(true);
            }
        }

        public async Task<List<EventRecord>> WaitBatchAsync(int timeoutSec, CancellationToken ct, long? after, int limit, int mergeMs)
        {
            var waiter = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (sync)
            {
                if (queue.Any(e => e.Seq > (after ?? consumed)) || timeoutSec == 0) return ReadLocked(after, limit);
                waiters.Add(waiter);
            }
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(timeoutSec));
            using (cts.Token.Register(() => waiter.TrySetResult(false)))
            {
                if (await waiter.Task.ConfigureAwait(false) && mergeMs > 0)
                {
                    try { await Task.Delay(mergeMs, cts.Token).ConfigureAwait(false); }
                    catch (OperationCanceledException) { }
                }
                lock (sync)
                {
                    waiters.Remove(waiter);
                    return ReadLocked(after, limit);
                }
            }
        }

        private List<EventRecord> ReadLocked(long? after, int limit)
        {
            var batch = queue.Where(e => e.Seq > (after ?? consumed)).Take(limit).ToList();
            if (!after.HasValue && batch.Count > 0) consumed = batch[batch.Count - 1].Seq;
            return batch;
        }
    }

    /// <summary>
    /// Built-in MCP Streamable HTTP (2025-03-26) JSON-RPC 2.0 handler served directly at /mcp.
    /// Eliminates any external node.exe or stdio proxy process for desktop harnesses.
    /// </summary>
    internal sealed class McpHttpHandler
    {
        private readonly ConcurrentDictionary<string, McpEventChannel> channels =
            new ConcurrentDictionary<string, McpEventChannel>(StringComparer.OrdinalIgnoreCase);

        private static readonly object[] ToolsList = McpToolCatalog.BuildToolsSchema();

        public McpEventChannel GetOrCreateChannel(string agentId)
        {
            string key = string.IsNullOrWhiteSpace(agentId) ? "default" : agentId.Trim();
            return channels.GetOrAdd(key, id => new McpEventChannel(id));
        }

        public void PublishEvent(EventRecord ev)
        {
            if (ev == null) return;
            foreach (var kvp in channels)
            {
                McpEventChannel ch = kvp.Value;
                if (HttpServer.ShouldDeliver(ev, ch.AgentId))
                {
                    ch.Enqueue(ev);
                }
            }
            // A waiter from the departing game may still be coalescing its last batch.
            // New clients must never drain the previous save's buffered messages.
            if (ev.Type == "colony_unloaded") channels.Clear();
        }

        public async Task<(int status, string body, string sessionId)> HandlePostAsync(
            string defaultAgentId,
            string incomingSessionId,
            string body,
            CancellationToken ct)
        {
            string sessionId = !string.IsNullOrWhiteSpace(incomingSessionId)
                ? incomingSessionId.Trim()
                : Guid.NewGuid().ToString("N");
            string fallbackAgent = string.IsNullOrWhiteSpace(defaultAgentId) ? "default" : defaultAgentId.Trim();
            GetOrCreateChannel(fallbackAgent);

            JsonDocument doc;
            try
            {
                doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body);
            }
            catch (Exception ex)
            {
                string err = JsonCodec.Serialize(new
                {
                    jsonrpc = "2.0",
                    id = (object)null,
                    error = new { code = -32700, message = "Parse error: " + ex.Message },
                });
                return (400, err, sessionId);
            }

            using (doc)
            {
                JsonElement root = doc.RootElement;
                if (root.ValueKind == JsonValueKind.Array)
                {
                    var responses = new List<object>();
                    foreach (JsonElement item in root.EnumerateArray())
                    {
                        object resp = await HandleSingleMessageAsync(item, fallbackAgent, ct).ConfigureAwait(false);
                        if (resp != null) responses.Add(resp);
                    }
                    if (responses.Count == 0) return (202, "", sessionId);
                    return (200, JsonCodec.Serialize(responses), sessionId);
                }

                if (root.ValueKind != JsonValueKind.Object)
                {
                    string err = JsonCodec.Serialize(new
                    {
                        jsonrpc = "2.0",
                        id = (object)null,
                        error = new { code = -32600, message = "Invalid JSON-RPC request" },
                    });
                    return (400, err, sessionId);
                }

                object single = await HandleSingleMessageAsync(root, fallbackAgent, ct).ConfigureAwait(false);
                if (single == null) return (202, "", sessionId);
                return (200, JsonCodec.Serialize(single), sessionId);
            }
        }

        private async Task<object> HandleSingleMessageAsync(JsonElement msg, string defaultAgentId, CancellationToken ct)
        {
            if (msg.ValueKind != JsonValueKind.Object) return null;

            bool hasId = msg.TryGetProperty("id", out JsonElement idEl) &&
                         idEl.ValueKind != JsonValueKind.Null &&
                         idEl.ValueKind != JsonValueKind.Undefined;
            object idObj = hasId ? ExtractIdValue(idEl) : null;
            string method = JsonCodec.GetStr(msg, "method", "");

            // Notification (no id) -> acknowledge with 202 and no JSON-RPC response body
            if (!hasId) return null;

            JsonElement paramsEl = default;
            bool hasParams = msg.TryGetProperty("params", out paramsEl) && paramsEl.ValueKind == JsonValueKind.Object;

            try
            {
                if (method == "initialize")
                {
                    string clientProto = hasParams ? JsonCodec.GetStr(paramsEl, "protocolVersion", "2025-03-26") : "2025-03-26";
                    if (string.IsNullOrWhiteSpace(clientProto)) clientProto = "2025-03-26";
                    string instructions = McpToolCatalog.BaseInstructions;
                    return new
                    {
                        jsonrpc = "2.0",
                        id = idObj,
                        result = new
                        {
                            protocolVersion = clientProto,
                            capabilities = new { tools = new { } },
                            serverInfo = new { name = McpToolCatalog.ServerName, version = McpToolCatalog.ServerVersion },
                            instructions,
                        },
                    };
                }

                if (method == "ping")
                    return new { jsonrpc = "2.0", id = idObj, result = new { } };

                if (method == "tools/list")
                    return new { jsonrpc = "2.0", id = idObj, result = new { tools = ToolsList } };

                if (method == "resources/list")
                    return new { jsonrpc = "2.0", id = idObj, result = new { resources = Array.Empty<object>() } };

                if (method == "resources/templates/list")
                    return new { jsonrpc = "2.0", id = idObj, result = new { resourceTemplates = Array.Empty<object>() } };

                if (method == "prompts/list")
                    return new { jsonrpc = "2.0", id = idObj, result = new { prompts = Array.Empty<object>() } };

                if (method == "tools/call")
                {
                    string toolName = hasParams ? JsonCodec.GetStr(paramsEl, "name", "") : "";
                    JsonElement argsEl = (hasParams && paramsEl.TryGetProperty("arguments", out JsonElement a) && a.ValueKind == JsonValueKind.Object)
                        ? a.Clone()
                        : JsonDocument.Parse("{}").RootElement.Clone();

                    object output = await ExecuteToolAsync(toolName, argsEl, defaultAgentId, ct).ConfigureAwait(false);
                    JsonElement value = JsonSerializer.SerializeToElement(output, JsonCodec.Options);
                    bool failed = value.ValueKind == JsonValueKind.Object && value.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.False;
                    string textPayload = value.GetRawText();
                    return new
                    {
                        jsonrpc = "2.0",
                        id = idObj,
                        result = new
                        {
                            isError = failed,
                            content = new object[]
                            {
                                new { type = "text", text = textPayload },
                            },
                        },
                    };
                }

                return new
                {
                    jsonrpc = "2.0",
                    id = idObj,
                    error = new { code = -32601, message = "Method not found: " + method },
                };
            }
            catch (Exception ex)
            {
                return new
                {
                    jsonrpc = "2.0",
                    id = idObj,
                    error = new { code = -32000, message = ex.Message },
                };
            }
        }

        private static object ExtractIdValue(JsonElement idEl)
        {
            if (idEl.ValueKind == JsonValueKind.Number && idEl.TryGetInt64(out long n)) return n;
            if (idEl.ValueKind == JsonValueKind.String) return idEl.GetString();
            return idEl.ToString();
        }

        private async Task<object> ExecuteToolAsync(string name, JsonElement args, string defaultAgentId, CancellationToken ct)
        {
            string agentId = JsonCodec.GetStr(args, "agentId", defaultAgentId).Trim();
            if (agentId.Length == 0) agentId = defaultAgentId;
            bool read = name is "rimagent_health" or "rimagent_list_pawns" or "rimagent_get_colony" or "rimagent_query" or "rimagent_scan_map" or "rimagent_chat" or "rimagent_memory" or "rimagent_wait_for_event";
            if (!read && !string.Equals(agentId, defaultAgentId, StringComparison.OrdinalIgnoreCase))
                return new { ok = false, error = "agent_id_mismatch: use the connected agent" };
            string invalid = JsonCodec.ValidateFields(args, "x z radius mapId offset limit timeoutSec mergeMs", "detailed includeCells");
            if (invalid != null) return new { ok = false, error = invalid };
            int offset = JsonCodec.GetInt(args, "offset");
            if (offset < 0 || JsonCodec.GetInt(args, "limit", 1) <= 0)
                return new { ok = false, error = "limit must be positive and offset nonnegative" };
            int? mapId = JsonCodec.GetNullableInt(args, "mapId");
            if (name is "rimagent_chat" or "rimagent_memory")
            {
                string room = JsonCodec.GetStr(args, "room").ToLowerInvariant();
                if (room != "" && room != "agents" && room != "colony" && !(room == "all" && name == "rimagent_memory"))
                    return new { ok = false, error = "unknown room" };
            }
            McpEventChannel ch = GetOrCreateChannel(agentId);
            var caller = RuntimeHost.ActiveColony?.Agents.Get(name == "rimagent_wait_for_event" ? agentId : defaultAgentId);
            if (name != "rimagent_health") caller?.Touch();

            if (name == "rimagent_health")
            {
                return await MainThreadDispatcher.RunAsync(() =>
                {
                    ColonySession col = RuntimeHost.ActiveColony;
                    TickManager tm = Current.Game != null ? Current.Game.tickManager : null;
                    return (object)new
                    {
                        ok = true,
                        name = "RimAgent",
                        version = McpToolCatalog.ServerVersion,
                        transport = "streamable-http",
                        port = AgentConfig.EffectivePort,
                        inGame = col != null,
                        sessionId = col?.SessionId,
                        colonyId = col?.ColonyId,
                        colonyName = col?.ColonyName,
                        tick = tm != null ? tm.TicksGame : 0,
                        paused = tm != null && tm.Paused,
                        speed = tm != null ? tm.CurTimeSpeed.ToString() : "None",
                        mcpAgentId = agentId,
                        bufferedEvents = ch.BufferedCount,
                        agents = col != null ? col.Agents.ListAll().Count : 0,
                    };
                }).ConfigureAwait(false);
            }

            if (name == "rimagent_wait_for_event")
            {
                int timeoutSec = JsonCodec.GetInt(args, "timeoutSec", 60), mergeMs = JsonCodec.GetInt(args, "mergeMs", 120);
                long? after = null;
                if (JsonCodec.TryGetPropCI(args, "afterSeq", out var seq))
                {
                    if (!long.TryParse(seq.ToString(), out long value) || value < 0) return new { ok = false, error = "invalid afterSeq" };
                    after = value;
                }
                if (timeoutSec < 0 || timeoutSec > 2147483 || mergeMs < 0)
                    return new { ok = false, error = "invalid timeoutSec or mergeMs" };
                caller?.AdjustStreams(1);
                try
                {
                    int size = JsonCodec.GetInt(args, "limit", int.MaxValue);
                    var batch = await ch.WaitBatchAsync(timeoutSec, ct, after, size, mergeMs).ConfigureAwait(false);
                    return new { triggered = batch.Count > 0, agentId, timeoutSec, transport = "streamable-http",
                        nextSeq = batch.Count > 0 ? (long?)batch.Last().Seq : after, droppedThrough = ch.DroppedThrough,
                        events = batch.Select(ev => new { @event = ev.Type, data = ev }).ToArray() };
                }
                finally
                {
                    caller?.AdjustStreams(-1);
                }
            }

            if (RuntimeHost.ActiveColony == null)
                return new { ok = false, error = "not in a loaded colony save yet" };

            switch (name)
            {
                case "rimagent_get_colony":
                    return await MainThreadDispatcher.RunAsync(() =>
                    {
                        ColonySession col = RuntimeHost.ActiveColony;
                        if (col == null) return (object)new { ok = false, error = "colony unloaded" };
                        if (mapId.HasValue && ColonyQuery.ResolveMap(mapId, null) == null) return (object)new { ok = false, error = "mapId not loaded" };
                        return new
                        {
                            colony = ColonyQuery.BuildColonyOverview(col, agentId, mapId),
                            myAgent = ColonyQuery.GetAgentPawnDetail(col, agentId),
                        };
                    }).ConfigureAwait(false);

                case "rimagent_list_pawns":
                    bool detailed = JsonCodec.GetBool(args, "detailed", false);
                    return await MainThreadDispatcher.RunAsync(() =>
                    {
                        ColonySession col = RuntimeHost.ActiveColony;
                        if (col == null) return (object)new { ok = false, error = "colony unloaded" };
                        return new { ok = true, pawns = ColonyQuery.ListColonists(col, detailed) };
                    }).ConfigureAwait(false);

                case "rimagent_unbind_pawn":
                    return await MainThreadDispatcher.RunAsync(() =>
                    {
                        var col = RuntimeHost.ActiveColony;
                        if (col == null) return (object)new { ok = false, error = "colony unloaded" };
                        bool changed = col.Agents.Unbind(agentId);
                        return new { ok = true, changed, agentId };
                    }).ConfigureAwait(false);

                case "rimagent_bind_pawn":
                    return await MainThreadDispatcher.RunAsync(() =>
                    {
                        ColonySession col = RuntimeHost.ActiveColony;
                        if (col == null) return (object)new { ok = false, error = "colony unloaded" };
                        string pawn = JsonCodec.GetStr(args, "pawn", "");
                        string displayName = JsonCodec.GetStr(args, "displayName", "");
                        string color = JsonCodec.GetStr(args, "chatColor", "");
                        try
                        {
                            AgentClient bound = col.Agents.Bind(agentId, pawn, displayName, color);
                            return (object)new { ok = true, agent = ColonyQuery.GetAgentPawnDetail(col, bound.AgentId) };
                        }
                        catch (Exception ex)
                        {
                            return new { ok = false, error = ex.Message };
                        }
                    }).ConfigureAwait(false);

                case "rimagent_query":
                    return await MainThreadDispatcher.RunAsync(() =>
                    {
                        ColonySession col = RuntimeHost.ActiveColony;
                        if (col == null) return (object)new { ok = false, error = "colony unloaded" };
                        using JsonDocument merged = MergeWithField(args, "agentId", agentId);
                        return ColonyQuery.ExecuteQuery(col, merged.RootElement);
                    }).ConfigureAwait(false);

                case "rimagent_scan_map":
                    return await MainThreadDispatcher.RunAsync(() =>
                    {
                        ColonySession col = RuntimeHost.ActiveColony;
                        if (col == null) return (object)new { ok = false, error = "colony unloaded" };
                        int? x = JsonCodec.GetNullableInt(args, "x");
                        int? z = JsonCodec.GetNullableInt(args, "z");
                        int r = JsonCodec.GetInt(args, "radius", 15);
                        return MapScanner.Scan(col, agentId, x, z, r, mapId, JsonCodec.GetBool(args, "includeCells"));
                    }).ConfigureAwait(false);

                case "rimagent_chat":
                {
                    string room = ChatRoomService.NormalizeRoom(JsonCodec.GetStr(args, "room", ChatRoomService.RoomAgents), ChatRoomService.RoomAgents);
                    int limit = JsonCodec.GetInt(args, "limit", 30);
                    return await MainThreadDispatcher.RunAsync(() =>
                    {
                        ColonySession col = RuntimeHost.ActiveColony;
                        if (col == null) return (object)new { ok = false, error = "colony unloaded" };
                        var membersOut = new List<object>();
                        foreach (ChatRoomMember m in ChatRoomService.ListMembers(col, room, includeAllOption: true))
                        {
                            membersOut.Add(new
                            {
                                displayName = m.DisplayName,
                                mentionToken = m.MentionToken,
                                role = m.Role,
                                agentId = m.AgentId,
                                pawnThingId = m.PawnThingId,
                                isOnline = m.IsOnline, location = m.Location, canReceive = m.CanReceive,
                            });
                        }
                        return (object)new
                        {
                            ok = true,
                            room,
                            roomName = ChatRoomService.GetRoomDisplayName(room),
                            unread = col.Memory.GetUnreadCount(room),
                            members = membersOut,
                            messages = col.Memory.GetRecentChat(limit, room, offset),
                        };
                    }).ConfigureAwait(false);
                }

                case "rimagent_memory":
                {
                    int limit = JsonCodec.GetInt(args, "limit", 30);
                    string room = ChatRoomService.NormalizeMemoryRoom(JsonCodec.GetStr(args, "room", ""));
                    ColonySession col = RuntimeHost.ActiveColony;
                    if (col == null) return new { ok = false, error = "colony unloaded" };
                    return new
                    {
                        ok = true,
                        colonyId = col.ColonyId,
                        colonyName = col.ColonyName,
                        room,
                        chat = col.Memory.GetRecentChat(limit, room, offset),
                        events = col.Memory.GetRecentEvents(limit, offset, JsonCodec.GetStr(args, "sessionId"), agentId),
                    };
                }

                case "rimagent_prioritize":
                    return await RunActionAsync(args, agentId, "prioritize").ConfigureAwait(false);

                case "rimagent_say":
                    return await RunActionAsync(args, agentId, "say").ConfigureAwait(false);

                case "rimagent_pawn":
                case "rimagent_colony":
                case "rimagent_debug":
                case "rimagent_work":
                case "rimagent_build":
                case "rimagent_craft":
                case "rimagent_combat":
                    string action = JsonCodec.GetStr(args, "action").Trim().ToLowerInvariant();
                    if (!McpToolCatalog.AcceptsAction(ToolsList, name, action))
                        return new { ok = false, error = "action is not in " + name };
                    return await RunActionAsync(args, agentId, null, name == "rimagent_debug").ConfigureAwait(false);

                default:
                    throw new InvalidOperationException("Unknown tool: " + name);
            }
        }

        private static async Task<object> RunActionAsync(JsonElement args, string agentId, string forceAction, bool debugTool = false)
        {
            return await MainThreadDispatcher.RunAsync(() =>
            {
                ColonySession col = RuntimeHost.ActiveColony;
                if (col == null) return (object)new { ok = false, error = "colony unloaded" };
                using JsonDocument merged = MergeActionArgs(args, agentId, forceAction);
                string action = JsonCodec.GetStr(merged.RootElement, "action").Trim();
                if (action.StartsWith("debug_", StringComparison.OrdinalIgnoreCase) != debugTool)
                    return (object)new { ok = false, error = "debug actions require the dedicated rimagent_debug tool" };
                return ActionRouter.Execute(col, merged.RootElement);
            }).ConfigureAwait(false);
        }

        private static JsonDocument MergeWithField(JsonElement src, string key, string val)
        {
            var dict = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
            if (src.ValueKind == JsonValueKind.Object)
            {
                foreach (JsonProperty p in src.EnumerateObject())
                    dict[p.Name] = p.Value;
            }
            using var valDoc = JsonDocument.Parse(JsonCodec.Serialize(val));
            dict[key] = valDoc.RootElement.Clone();
            return JsonDocument.Parse(JsonCodec.Serialize(dict));
        }

        private static JsonDocument MergeActionArgs(JsonElement src, string agentId, string forceAction)
        {
            var dict = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            if (src.ValueKind == JsonValueKind.Object)
            {
                foreach (JsonProperty p in src.EnumerateObject())
                    dict[p.Name] = p.Value.Clone();
            }
            dict["agentId"] = agentId;
            if (!string.IsNullOrWhiteSpace(forceAction))
                dict["action"] = forceAction;
            return JsonDocument.Parse(JsonCodec.Serialize(dict));
        }
    }
}
