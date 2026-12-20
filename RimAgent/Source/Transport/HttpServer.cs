using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using RimAgent.Actions;
using RimAgent.Core;
using RimAgent.Domain;
using RimAgent.Harness;
using RimAgent.Memory;
using RimAgent.Perception;
using Verse;

namespace RimAgent.Transport
{
    internal sealed class SseSubscriber : IDisposable
    {
        public string Id { get; } = Guid.NewGuid().ToString("N");
        public string AgentId { get; }
        private readonly TcpClient client;
        private readonly NetworkStream stream;
        private readonly SemaphoreSlim writeLock = new SemaphoreSlim(1, 1);
        private int disposed;
        private AgentClient attached;
        private readonly object presenceLock = new object();

        public void Attach(ColonySession session)
        {
            if (AgentId.Length == 0) return; // shared desktop sidecars are not agent activity
            lock (presenceLock)
            {
                if (session != null && (disposed != 0 || !ReferenceEquals(session, RuntimeHost.ActiveColony))) return;
                var next = session?.Agents.Get(AgentId);
                if (ReferenceEquals(next, attached)) return;
                attached?.AdjustStreams(-1);
                attached = next;
                attached?.AdjustStreams(1);
            }
        }

        // Connected alone describes the last I/O. An aborted SSE stream may have
        // a pending FIN when a new colony session is about to inherit listeners.
        public bool IsAlive
        {
            get
            {
                if (disposed != 0) return false;
                try
                {
                    var socket = client.Client;
                    return socket != null && socket.Connected && !(socket.Poll(0, SelectMode.SelectRead) && socket.Available == 0);
                }
                catch (SocketException) { return false; }
                catch (ObjectDisposedException) { return false; }
            }
        }

        public SseSubscriber(TcpClient client, NetworkStream stream, string agentId)
        {
            this.client = client;
            this.stream = stream;
            AgentId = string.IsNullOrWhiteSpace(agentId) ? "" : agentId.Trim();
        }

        public async Task<bool> TryWriteAsync(string payload)
        {
            if (disposed != 0) return false;
            try
            {
                byte[] bytes = Encoding.UTF8.GetBytes(payload);
                await writeLock.WaitAsync().ConfigureAwait(false);
                try
                {
                    if (disposed != 0) return false;
                    await stream.WriteAsync(bytes, 0, bytes.Length).ConfigureAwait(false);
                    await stream.FlushAsync().ConfigureAwait(false);
                    return true;
                }
                finally { writeLock.Release(); }
            }
            catch
            {
                Dispose();
                return false;
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            Attach(null);
            try { stream.Dispose(); } catch { }
            try { client.Dispose(); } catch { }
            try { writeLock.Dispose(); } catch { }
        }
    }

    internal sealed class HttpServer : IDisposable
    {
        private readonly int port;
        private TcpListener listener;
        private CancellationTokenSource cts;
        private readonly ConcurrentDictionary<string, SseSubscriber> subscribers = new ConcurrentDictionary<string, SseSubscriber>();
        private readonly ConcurrentQueue<EventRecord> recentEvents = new ConcurrentQueue<EventRecord>();
        private readonly McpHttpHandler mcpHandler = new McpHttpHandler();
        private static int MaxRecent => Math.Max(1, AgentConfig.Current.EventBufferSize);
        private string ciSaveName;

        // Each managed DSH stream gets a fresh id. Older Cordis plugins may
        // survive a hot reload and keep receiving events until desktop exit.
        private const string DshHeader = "X-RimAgent-Dsh-Listener";
        private SseSubscriber dshListener;

        private bool IsDshListener(HttpReq req)
        {
            var current = Volatile.Read(ref dshListener);
            return current != null && req.Headers.TryGetValue(DshHeader, out string id)
                && id == current.Id && current.IsAlive;
        }

        public event Action<EventRecord> OnEventBroadcast;

        public int SubscriberCount => subscribers.Count;
        public bool IsRunning { get; private set; }

        public HttpServer(int port)
        {
            this.port = port;
        }

        public void Start()
        {
            if (IsRunning) return;
            cts = new CancellationTokenSource();
            listener = new TcpListener(IPAddress.Loopback, port);
            listener.ExclusiveAddressUse = true;
            listener.Start();
            IsRunning = true;

            Task.Run(() => AcceptLoopAsync(cts.Token));
            Task.Run(() => KeepAliveLoopAsync(cts.Token));
            Log.Message("[RimAgent] HTTP + SSE server listening on http://127.0.0.1:" + port);
        }

        public static bool ShouldDeliver(EventRecord ev, string subscriberAgentId)
        {
            if (ev == null) return false;
            string subAid = string.IsNullOrWhiteSpace(subscriberAgentId) ? "" : subscriberAgentId.Trim();

            // Suppress echo back to the speaking agent (e.g. agent_chat)
            if (!string.IsNullOrEmpty(ev.ExcludeAgentId) && !string.IsNullOrEmpty(subAid) &&
                string.Equals(ev.ExcludeAgentId, subAid, StringComparison.OrdinalIgnoreCase))
                return false;

            // Multi-target @mentions routing (e.g. @gemini @gpt)
            if (ev.TargetAgentIds != null && ev.TargetAgentIds.Count > 0 && !string.IsNullOrEmpty(subAid))
            {
                bool matched = false;
                for (int i = 0; i < ev.TargetAgentIds.Count; i++)
                {
                    if (string.Equals(ev.TargetAgentIds[i], subAid, StringComparison.OrdinalIgnoreCase))
                    {
                        matched = true;
                        break;
                    }
                }
                if (!matched) return false;
                return true;
            }

            // Legacy single-target routing: deliver if global event OR matches subscriber's AgentId OR subscriber listens to all
            if (!string.IsNullOrEmpty(ev.AgentId) && !string.IsNullOrEmpty(subAid) &&
                !string.Equals(ev.AgentId, subAid, StringComparison.OrdinalIgnoreCase))
                return false;
            return true;
        }

        private static bool ShouldDeliver(EventRecord ev, SseSubscriber sub)
        {
            return sub != null && ShouldDeliver(ev, sub.AgentId);
        }

        public void BroadcastEvent(EventRecord ev)
        {
            if (ev == null) return;
            if (ev.Type == "colony_unloaded")
            {
                AttachSubscribers(null);
                recentEvents.Clear();
            }
            if (ev.Type == "colony_loaded") recentEvents.Clear();
            recentEvents.Enqueue(ev);
            while (recentEvents.Count > MaxRecent) recentEvents.TryDequeue(out _);

            // Publish directly to built-in Streamable HTTP MCP event channels
            try { mcpHandler.PublishEvent(ev); } catch { }
            try { OnEventBroadcast?.Invoke(ev); }
            catch (Exception e) { AgentLog.Warn("Desktop event delivery failed: " + e.Message); }

            string sse = "id: " + ev.Seq.ToString(CultureInfo.InvariantCulture) + "\n" +
                         "event: " + (ev.Type ?? "event") + "\n" +
                         "data: " + JsonCodec.Serialize(ev) + "\n\n";

            foreach (var kvp in subscribers)
            {
                SseSubscriber sub = kvp.Value;
                if (!ShouldDeliver(ev, sub)) continue;

                // Enter the per-client write queue in emission order. Independent
                // thread-pool work items could deliver sync before colony_loaded.
                _ = WriteEventAsync(sub, sse);
            }
        }

        private async Task WriteEventAsync(SseSubscriber sub, string sse)
        {
            if (!await sub.TryWriteAsync(sse).ConfigureAwait(false)) RemoveSubscriber(sub);
        }

        private async Task AcceptLoopAsync(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    TcpClient tcp = await listener.AcceptTcpClientAsync().ConfigureAwait(false);
                    _ = Task.Run(() => HandleClientAsync(tcp, token));
                }
                catch (ObjectDisposedException) { break; }
                catch (SocketException) { if (token.IsCancellationRequested) break; }
                catch (Exception e)
                {
                    if (!token.IsCancellationRequested)
                        Log.Warning("[RimAgent] AcceptLoop error: " + e.Message);
                }
            }
        }

        private async Task KeepAliveLoopAsync(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                try { await Task.Delay(15000, token).ConfigureAwait(false); }
                catch { break; }

                foreach (var kvp in subscribers)
                {
                    SseSubscriber sub = kvp.Value;
                    bool ok = await sub.TryWriteAsync(": ping\n\n").ConfigureAwait(false);
                    if (!ok) RemoveSubscriber(sub);
                }
            }
        }

        private void RemoveSubscriber(SseSubscriber sub)
        {
            if (subscribers.TryRemove(sub.Id, out _))
            {
                Interlocked.CompareExchange(ref dshListener, null, sub);
                sub.Dispose();
            }
        }

        public void AttachSubscribers(ColonySession session)
        {
            foreach (var sub in subscribers.Values)
            {
                if (!sub.IsAlive) RemoveSubscriber(sub);
                else sub.Attach(session);
            }
        }

        private async Task HandleClientAsync(TcpClient tcp, CancellationToken token)
        {
            NetworkStream stream = null;
            bool keepOpenForSse = false;
            try
            {
                tcp.NoDelay = true;
                stream = tcp.GetStream();
                using var readTimeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                readTimeout.CancelAfter(10000);
                HttpReq req = await ReadRequestAsync(stream, readTimeout.Token).ConfigureAwait(false);
                if (req == null) return;
                if (!IsLocalRequest(req))
                {
                    await WriteJsonAsync(stream, 403, "{\"ok\":false,\"error\":\"Local client required\"}").ConfigureAwait(false);
                    return;
                }

                if (req.Method == "OPTIONS")
                {
                    await WriteJsonAsync(stream, 204, "").ConfigureAwait(false);
                    return;
                }

                // Built-in Streamable HTTP MCP endpoint (/mcp) — zero external node.exe required!
                if (req.Path == "/mcp" || req.Path == "/mcp/")
                {
                    if (req.Method == "POST")
                    {
                        req.Query.TryGetValue("agentId", out string qAid);
                        if (string.IsNullOrWhiteSpace(qAid))
                            req.Headers.TryGetValue("x-rimagent-id", out qAid);
                        req.Headers.TryGetValue("mcp-session-id", out string inSid);
                        var (mcpStatus, mcpBody, outSid) = await mcpHandler.HandlePostAsync(qAid, inSid, req.Body, token).ConfigureAwait(false);
                        await WriteJsonAsync(stream, mcpStatus, mcpBody, outSid).ConfigureAwait(false);
                        return;
                    }
                    if (req.Method == "DELETE")
                    {
                        await WriteJsonAsync(stream, 200, "{\"ok\":true}").ConfigureAwait(false);
                        return;
                    }
                    // GET /mcp -> 405 per Streamable HTTP spec when standalone SSE push isn't offered
                    await WriteJsonAsync(stream, 405, "{\"ok\":false,\"error\":\"Use POST /mcp for Streamable HTTP MCP\"}").ConfigureAwait(false);
                    return;
                }

                // SSE endpoint: long-lived connection
                if (req.Method == "GET" && req.Path == "/api/v1/events/stream")
                {
                    await HandleSseAsync(tcp, stream, req).ConfigureAwait(false);
                    keepOpenForSse = true;
                    return;
                }

                (int status, object payload) = await RouteAsync(req).ConfigureAwait(false);
                string json = JsonCodec.Serialize(payload);
                await WriteJsonAsync(stream, status, json).ConfigureAwait(false);
            }
            catch (Exception e) when (e is JsonException || e is InvalidDataException)
            {
                if (stream != null)
                    try { await WriteJsonAsync(stream, 400, JsonCodec.Serialize(new { ok = false, error = e.Message })).ConfigureAwait(false); } catch { }
            }
            catch (TimeoutException te)
            {
                if (stream != null)
                {
                    try { await WriteJsonAsync(stream, 504, JsonCodec.Serialize(new { ok = false, error = te.Message })).ConfigureAwait(false); } catch { }
                }
            }
            catch (Exception e)
            {
                if (stream != null && !keepOpenForSse)
                {
                    try { await WriteJsonAsync(stream, 500, JsonCodec.Serialize(new { ok = false, error = e.Message })).ConfigureAwait(false); } catch { }
                }
            }
            finally
            {
                if (!keepOpenForSse)
                {
                    try { stream?.Dispose(); } catch { }
                    try { tcp.Dispose(); } catch { }
                }
            }
        }

        private async Task HandleSseAsync(TcpClient tcp, NetworkStream stream, HttpReq req)
        {
            req.Query.TryGetValue("agentId", out string agentId);
            var sub = new SseSubscriber(tcp, stream, agentId);
            bool claim = sub.AgentId.Length == 0 && req.Headers.TryGetValue(DshHeader, out string mode)
                && mode == "subscribe";
            string headers =
                "HTTP/1.1 200 OK\r\n" +
                "Content-Type: text/event-stream; charset=utf-8\r\n" +
                "Cache-Control: no-cache\r\n" +
                "Connection: keep-alive\r\n" +
                (claim ? DshHeader + ": " + sub.Id + "\r\n" : "") +
                "\r\n";

            if (claim) Interlocked.Exchange(ref dshListener, sub);
            if (!await sub.TryWriteAsync(headers).ConfigureAwait(false))
            {
                Interlocked.CompareExchange(ref dshListener, null, sub);
                sub.Dispose();
                return;
            }
            subscribers[sub.Id] = sub;
            sub.Attach(RuntimeHost.ActiveColony);

            // Send initial connected banner
            ColonySession col = RuntimeHost.ActiveColony;
            string ready = "event: connected\ndata: " + JsonCodec.Serialize(new
            {
                ok = true,
                inGame = col != null,
                colonyId = col?.ColonyId,
                sessionId = col?.SessionId,
                colonyName = col?.ColonyName,
                agentId = sub.AgentId,
            }) + "\n\n";
            if (!await sub.TryWriteAsync(ready).ConfigureAwait(false)) { RemoveSubscriber(sub); return; }

            // Replay missed events if Last-Event-ID header or sinceSeq query param provided
            long sinceSeq = 0;
            if (req.Headers.TryGetValue("last-event-id", out string lei)) long.TryParse(lei, out sinceSeq);
            else if (req.Query.TryGetValue("sinceSeq", out string sq)) long.TryParse(sq, out sinceSeq);
            if (sinceSeq > 0)
            {
                var snapshot = recentEvents.ToArray();
                if (snapshot.Length > 0 && sinceSeq < snapshot[0].Seq - 1)
                    await sub.TryWriteAsync("event: replay_gap\ndata: " + JsonCodec.Serialize(new { sinceSeq, oldestSeq = snapshot[0].Seq }) + "\n\n").ConfigureAwait(false);
                foreach (EventRecord ev in snapshot)
                {
                    if (ev.Seq <= sinceSeq) continue;
                    if (!ShouldDeliver(ev, sub)) continue;
                    string sse = "id: " + ev.Seq.ToString(CultureInfo.InvariantCulture) + "\n" +
                                 "event: " + (ev.Type ?? "event") + "\n" +
                                 "data: " + JsonCodec.Serialize(ev) + "\n\n";
                    if (!await sub.TryWriteAsync(sse).ConfigureAwait(false))
                    {
                        RemoveSubscriber(sub);
                        return;
                    }
                }
            }
        }

        private async Task<(int, object)> RouteAsync(HttpReq req)
        {
            // Health check (always works, even on Main Menu!)
            if (req.Method == "GET" && req.Path == "/api/v1/health")
            {
                object data = await MainThreadDispatcher.RunAsync(() =>
                {
                    ColonySession col = RuntimeHost.ActiveColony;
                    var charSummary = new List<object>();
                    foreach (AgentCharacterDef cd in CharacterModRegistry.All)
                    {
                        charSummary.Add(new
                        {
                            characterId = cd.characterId,
                            displayName = cd.displayName,
                            raceDefName = cd.raceDefName,
                            defaultPawnName = cd.defaultPawnName,
                            effectiveAgentId = CharacterModRegistry.ResolveTargetAgentId(cd),
                            hasSystemPrompt = !string.IsNullOrWhiteSpace(cd.systemPrompt),
                            hasPortrait = !string.IsNullOrWhiteSpace(cd.portraitTexPath),
                        });
                    }
                    TickManager tm = Current.Game != null ? Current.Game.tickManager : null;
                    return (object)new
                    {
                        ok = true,
                        name = "RimAgent",
                        version = McpToolCatalog.ServerVersion,
                        port,
                        testMode = AgentConfig.TestMode,
                        inGame = col != null,
                        sessionId = col?.SessionId,
                        colonyId = col?.ColonyId,
                        colonyName = col?.ColonyName,
                        tick = tm != null ? tm.TicksGame : 0,
                        paused = tm != null && tm.Paused,
                        speed = tm != null ? tm.CurTimeSpeed.ToString() : "None",
                        sseSubscribers = SubscriberCount,
                        agents = col != null ? col.Agents.ListAll().Count : 0,
                        characterMods = charSummary,
                    };
                }).ConfigureAwait(false);
                return (200, data);
            }

            // Registered character mods & injected system prompts (works on Main Menu AND In-Game!)
            if (req.Method == "GET" && req.Path == "/api/v1/characters")
            {
                var items = new List<object>();
                foreach (AgentCharacterDef cd in CharacterModRegistry.All)
                    items.Add(CharacterModRegistry.SerializeDef(cd));
                return (200, new { ok = true, count = items.Count, characters = items });
            }

            // Harness automation desired state & installed desktop app registry lookup (works on Main Menu AND In-Game!)
            if (req.Method == "GET" && req.Path == "/api/v1/harness/desired")
            {
                return (200, HarnessManager.BuildDesiredSnapshot(RuntimeHost.ActiveColony, IsDshListener(req)));
            }

            if (req.Method == "GET" && req.Path == "/api/v1/harness/installed")
            {
                return (200, HarnessManager.BuildInstalledSnapshot(forceRefresh: false));
            }

            if (req.Method == "POST" && req.Path == "/api/v1/harness/rescan")
            {
                return (200, HarnessManager.RescanAndAutoFill());
            }

            // All remaining endpoints require an active colony session
            if (RuntimeHost.ActiveColony == null)
                return (503, new { ok = false, error = "not in a loaded colony save yet" });

            if (req.Method == "GET" && req.Path == "/api/v1/colony")
            {
                req.Query.TryGetValue("agentId", out string aid);
                object data = await MainThreadDispatcher.RunAsync(() =>
                {
                    ColonySession col = RuntimeHost.ActiveColony;
                    if (col == null) return (object)new { ok = false, error = "colony unloaded" };
                    int? requested = null;
                    if (req.Query.TryGetValue("mapId", out string raw))
                    {
                        if (!int.TryParse(raw, out int id) || ColonyQuery.ResolveMap(id, null) == null)
                            return (object)new { ok = false, error = "mapId not loaded" };
                        requested = id;
                    }
                    return new { ok = true, colony = ColonyQuery.BuildColonyOverview(col, string.IsNullOrEmpty(aid) ? "default" : aid, requested) };
                }).ConfigureAwait(false);
                return (200, data);
            }

            if (req.Method == "GET" && req.Path == "/api/v1/pawns")
            {
                bool detailed = req.Query.TryGetValue("detailed", out string d) && (d == "1" || d.Equals("true", StringComparison.OrdinalIgnoreCase));
                object data = await MainThreadDispatcher.RunAsync(() =>
                {
                    ColonySession col = RuntimeHost.ActiveColony;
                    if (col == null) return (object)new { ok = false, error = "colony unloaded" };
                    return new { ok = true, pawns = ColonyQuery.ListColonists(col, detailed) };
                }).ConfigureAwait(false);
                return (200, data);
            }

            if (req.Method == "GET" && req.Path.StartsWith("/api/v1/agents/", StringComparison.Ordinal))
            {
                string agentId = Uri.UnescapeDataString(req.Path.Substring("/api/v1/agents/".Length));
                object data = await MainThreadDispatcher.RunAsync(() =>
                {
                    ColonySession col = RuntimeHost.ActiveColony;
                    if (col == null) return (object)new { ok = false, error = "colony unloaded" };
                    return new { ok = true, agent = ColonyQuery.GetAgentPawnDetail(col, agentId) };
                }).ConfigureAwait(false);
                return (200, data);
            }

            if (req.Method == "POST" && req.Path == "/api/v1/agents/bind")
            {
                using JsonDocument doc = JsonCodec.ParseDoc(req.Body);
                JsonElement root = doc.RootElement.Clone();
                object data = await MainThreadDispatcher.RunAsync(() =>
                {
                    ColonySession col = RuntimeHost.ActiveColony;
                    if (col == null) return (object)new { ok = false, error = "colony unloaded" };
                    string agentId = JsonCodec.GetStr(root, "agentId", "default");
                    string pawn = JsonCodec.GetStr(root, "pawn", "");
                    string displayName = JsonCodec.GetStr(root, "displayName", "");
                    string color = JsonCodec.GetStr(root, "chatColor", "");
                    try
                    {
                        AgentClient bound = col.Agents.Bind(agentId, pawn, displayName, color);
                        return new { ok = true, agent = ColonyQuery.GetAgentPawnDetail(col, bound.AgentId) };
                    }
                    catch (Exception e)
                    {
                        return new { ok = false, error = e.Message };
                    }
                }).ConfigureAwait(false);
                return (200, data);
            }

            if (req.Method == "POST" && req.Path == "/api/v1/agents/unbind")
            {
                using JsonDocument doc = JsonCodec.ParseDoc(req.Body);
                JsonElement root = doc.RootElement.Clone();
                object data = await MainThreadDispatcher.RunAsync(() =>
                {
                    ColonySession col = RuntimeHost.ActiveColony;
                    if (col == null) return (object)new { ok = false, error = "colony unloaded" };
                    string agentId = JsonCodec.GetStr(root, "agentId", "default");
                    bool ok = col.Agents.Unbind(agentId);
                    return (object)new { ok, agentId };
                }).ConfigureAwait(false);
                return (200, data);
            }

            if (req.Method == "POST" && req.Path == "/api/v1/query")
            {
                using JsonDocument doc = JsonCodec.ParseDoc(req.Body);
                JsonElement root = doc.RootElement.Clone();
                object data = await MainThreadDispatcher.RunAsync(() =>
                {
                    ColonySession col = RuntimeHost.ActiveColony;
                    if (col == null) return (object)new { ok = false, error = "colony unloaded" };
                    return ColonyQuery.ExecuteQuery(col, root);
                }).ConfigureAwait(false);
                return (200, data);
            }

            if (req.Method == "POST" && req.Path == "/api/v1/map/scan")
            {
                using JsonDocument doc = JsonCodec.ParseDoc(req.Body);
                JsonElement root = doc.RootElement.Clone();
                object data = await MainThreadDispatcher.RunAsync(() =>
                {
                    ColonySession col = RuntimeHost.ActiveColony;
                    if (col == null) return (object)new { ok = false, error = "colony unloaded" };
                    string agentId = JsonCodec.GetStr(root, "agentId", "default");
                    int? x = JsonCodec.GetNullableInt(root, "x");
                    int? z = JsonCodec.GetNullableInt(root, "z");
                    int r = JsonCodec.GetInt(root, "radius", 15);
                    string invalid = JsonCodec.ValidateFields(root, "x z radius mapId", "includeCells");
                    if (invalid != null) return (object)new { ok = false, error = invalid };
                    return MapScanner.Scan(col, agentId, x, z, r, JsonCodec.GetNullableInt(root, "mapId"), JsonCodec.GetBool(root, "includeCells"));
                }).ConfigureAwait(false);
                return (200, data);
            }

            if (req.Method == "POST" && req.Path == "/api/v1/actions")
            {
                using JsonDocument doc = JsonCodec.ParseDoc(req.Body);
                JsonElement root = doc.RootElement.Clone();
                object data = await MainThreadDispatcher.RunAsync(() =>
                {
                    ColonySession col = RuntimeHost.ActiveColony;
                    if (col == null) return (object)new { ok = false, error = "colony unloaded" };
                    return ActionRouter.Execute(col, root);
                }).ConfigureAwait(false);
                return (200, data);
            }

            if (req.Method == "GET" && req.Path == "/api/v1/chat")
            {
                int limit = 50;
                int offset = 0;
                if ((req.Query.TryGetValue("limit", out string ls) && !int.TryParse(ls, out limit)) ||
                    (req.Query.TryGetValue("offset", out string os) && !int.TryParse(os, out offset)) || limit < 1 || offset < 0)
                    return (400, new { ok = false, error = "invalid limit/offset" });
                req.Query.TryGetValue("room", out string rawRoom);
                if (!string.IsNullOrEmpty(rawRoom) && rawRoom != "agents" && rawRoom != "colony") return (400, new { ok = false, error = "unknown room" });
                string room = ChatRoomService.NormalizeRoom(rawRoom, ChatRoomService.RoomAgents);
                object data = await MainThreadDispatcher.RunAsync(() =>
                {
                    ColonySession col = RuntimeHost.ActiveColony;
                    if (col == null) return (object)new { ok = false, error = "colony unloaded" };
                    var membersOut = new List<object>();
                    foreach (ChatRoomMember m in ChatRoomService.ListMembers(col, room, includeAllOption: true))
                    {
                        membersOut.Add(new
                        {
                            key = m.Key,
                            displayName = m.DisplayName,
                            mentionToken = m.MentionToken,
                            role = m.Role,
                            agentId = m.AgentId,
                            pawnThingId = m.PawnThingId,
                            color = m.ColorHex,
                            isOnline = m.IsOnline, location = m.Location, canReceive = m.CanReceive,
                        });
                    }
                    return (object)new
                    {
                        ok = true,
                        room,
                        roomName = ChatRoomService.GetRoomDisplayName(room),
                        unread = col.Memory.GetUnreadCount(room),
                        unreadByRoom = new
                        {
                            agents = col.Memory.GetUnreadCount(ChatRoomService.RoomAgents),
                            colony = col.Memory.GetUnreadCount(ChatRoomService.RoomColony),
                        },
                        members = membersOut,
                        messages = col.Memory.GetRecentChat(limit, room, offset),
                    };
                }).ConfigureAwait(false);
                return (200, data);
            }

            if (req.Method == "GET" && req.Path == "/api/v1/memory")
            {
                int limit = 40;
                int offset = 0;
                if ((req.Query.TryGetValue("limit", out string ls) && !int.TryParse(ls, out limit)) ||
                    (req.Query.TryGetValue("offset", out string os) && !int.TryParse(os, out offset)) || limit < 1 || offset < 0)
                    return (400, new { ok = false, error = "invalid limit/offset" });
                req.Query.TryGetValue("room", out string room);
                if (!string.IsNullOrEmpty(room) && room != "agents" && room != "colony" && room != "all") return (400, new { ok = false, error = "unknown room" });
                room = ChatRoomService.NormalizeMemoryRoom(room);
                ColonySession col = RuntimeHost.ActiveColony;
                if (col == null) return (503, new { ok = false, error = "colony unloaded" });
                return (200, new
                {
                    ok = true,
                    colonyId = col.ColonyId,
                    colonyName = col.ColonyName,
                    room,
                    chat = col.Memory.GetRecentChat(limit, room, offset),
                    events = col.Memory.GetRecentEvents(limit, offset, req.Query.GetValueOrDefault("sessionId"), req.Query.GetValueOrDefault("agentId")),
                });
            }

            if (req.Method == "POST" && req.Path == "/api/v1/player/chat")
            {
                using JsonDocument doc = JsonCodec.ParseDoc(req.Body);
                JsonElement root = doc.RootElement.Clone();
                object data = await MainThreadDispatcher.RunAsync(() =>
                {
                    ColonySession col = RuntimeHost.ActiveColony;
                    if (col == null) return (object)new { ok = false, error = "colony unloaded" };
                    string invalid = JsonCodec.ValidateFields(root, "", "parseMentions requestReply");
                    if (invalid != null) return (object)new { ok = false, error = invalid };
                    invalid = SocialActions.ParseChat(root, out var text, out var room, out var mentions);
                    if (invalid != null) return (object)new { ok = false, error = invalid };
                    var rec = ChatRoomService.PostPlayerMessage(col, room, text, mentions,
                        parseMentions: JsonCodec.GetBool(root, "parseMentions", true),
                        requestReply: JsonCodec.GetBool(root, "requestReply"));
                    if (rec == null) return (object)new { ok = false, error = "invalid room or unresolved recipients" };
                    return new { ok = true, chat = rec };
                }).ConfigureAwait(false);
                return (200, data);
            }

            if (req.Method == "POST" && req.Path == "/api/v1/harness/sessions")
            {
                using JsonDocument doc = JsonCodec.ParseDoc(req.Body);
                JsonElement root = doc.RootElement.Clone();
                ColonySession col = RuntimeHost.ActiveColony;
                string agentId = JsonCodec.GetStr(root, "agentId", "");
                string harnessId = JsonCodec.GetStr(root, "harnessId", "");
                string conversationId = JsonCodec.GetStr(root, "conversationId", "");
                string state = JsonCodec.GetStr(root, "state", "running");
                string loadId = JsonCodec.GetStr(root, "sessionId", "");
                var rec = HarnessManager.ReportExternalSession(col, agentId, harnessId, conversationId, state, loadId,
                    JsonCodec.GetStr(root, "wakeId", ""), IsDshListener(req));
                if (rec == null) return (409, new { ok = false, error = "invalid slot, agent, conversation, load, wake or DSH listener" });
                return (200, new { ok = true, session = rec });
            }

            if (req.Method == "POST" && req.Path == "/api/v1/harness/trigger")
            {
                ColonySession col = RuntimeHost.ActiveColony;
                using JsonDocument doc = JsonCodec.ParseDoc(req.Body);
                string harnessId = JsonCodec.GetStr(doc.RootElement, "harnessId", "");
                object result = await MainThreadDispatcher.RunAsync(() => HarnessManager.SyncColonyHarnesses(col, harnessId: harnessId)).ConfigureAwait(false);
                return (200, result);
            }

            // Strictly gated to -rimagent-test CI harness only (never exposed in real gameplay)
            if (AgentConfig.TestMode && req.Path == "/api/v1/test/reload" && req.Method == "POST")
            {
                // Fixed CI directory and generated filename only. The request cannot
                // choose a save, read a player file, or enable this on a normal game.
                object result = await MainThreadDispatcher.RunAsync(() =>
                {
                    if (!GenCommandLine.CommandLineArgPassed("quicktest") ||
                        !GenCommandLine.CommandLineArgPassed("rimagent-test-reload") ||
                        new DirectoryInfo(GenFilePaths.SaveDataFolderPath).Name != "rimagent-ci-sandbox")
                        return (object)new { ok = false };
                    if (ciSaveName == null)
                    {
                        string name = "RimAgentCI-" + Guid.NewGuid().ToString("N");
                        GameDataSaveLoader.SaveGame(name);
                        if (!File.Exists(GenFilePaths.FilePathForSavedGame(name)))
                            return (object)new { ok = false, error = "CI save failed" };
                        ciSaveName = name;
                    }
                    GameDataSaveLoader.LoadGame(ciSaveName);
                    return (object)new { ok = true };
                }, 30000).ConfigureAwait(false);
                return (200, result);
            }

            if (AgentConfig.TestMode && req.Path == "/api/v1/test/multipliers")
            {
                if (req.Method == "GET")
                {
                    return (200, new { ok = true, multipliers = AgentConfig.Current.PawnMultipliers });
                }
                if (req.Method == "POST")
                {
                    using JsonDocument doc = JsonCodec.ParseDoc(req.Body);
                    JsonElement root = doc.RootElement.Clone();
                    object data = await MainThreadDispatcher.RunAsync(() =>
                    {
                        PawnMultiplierConfig m = AgentConfig.Current.PawnMultipliers ?? (AgentConfig.Current.PawnMultipliers = new PawnMultiplierConfig());
                        bool? en = JsonCodec.GetNullableBool(root, "enabled");
                        if (en.HasValue) m.Enabled = en.Value;
                        float? v;
                        if ((v = JsonCodec.GetNullableFloat(root, "healthScale")).HasValue) m.HealthScale = v.Value;
                        if ((v = JsonCodec.GetNullableFloat(root, "workSpeed")).HasValue) m.WorkSpeed = v.Value;
                        if ((v = JsonCodec.GetNullableFloat(root, "moveSpeed")).HasValue) m.MoveSpeed = v.Value;
                        if ((v = JsonCodec.GetNullableFloat(root, "carryingCapacity")).HasValue) m.CarryingCapacity = v.Value;
                        if ((v = JsonCodec.GetNullableFloat(root, "researchSpeed")).HasValue) m.ResearchSpeed = v.Value;
                        if ((v = JsonCodec.GetNullableFloat(root, "learningSpeed")).HasValue) m.LearningSpeed = v.Value;
                        if ((v = JsonCodec.GetNullableFloat(root, "incomingDamage")).HasValue) m.IncomingDamage = v.Value;
                        if ((v = JsonCodec.GetNullableFloat(root, "outgoingDamage")).HasValue) m.OutgoingDamage = v.Value;
                        if ((v = JsonCodec.GetNullableFloat(root, "attackSpeed")).HasValue) m.AttackSpeed = v.Value;
                        if ((v = JsonCodec.GetNullableFloat(root, "healingAndImmunity")).HasValue) m.HealingAndImmunity = v.Value;

                        m.Clamp();
                        AgentConfig.Save();
                        AgentPawnStats.ApplyRuntimeChanges(rescaleInjuries: true);
                        return (object)new { ok = true, multipliers = m };
                    }).ConfigureAwait(false);
                    return (200, data);
                }
            }

            if (AgentConfig.TestMode && req.Method == "POST" && req.Path == "/api/v1/test/character-policy")
            {
                using JsonDocument doc = JsonCodec.ParseDoc(req.Body);
                JsonElement root = doc.RootElement.Clone();
                object data = await MainThreadDispatcher.RunAsync(() =>
                {
                    string characterId = JsonCodec.GetStr(root, "characterId", "");
                    bool? keep = JsonCodec.GetNullableBool(root, "keepMultipliersWhenUnbound");
                    if (string.IsNullOrWhiteSpace(characterId) || !keep.HasValue)
                        return (object)new { ok = false, error = "characterId and keepMultipliersWhenUnbound required" };
                    bool ok = CharacterModRegistry.SetKeepMultipliersWhenUnbound(characterId, keep.Value);
                    AgentCharacterDef def = CharacterModRegistry.FindByCharacterId(characterId);
                    return (object)new { ok, character = CharacterModRegistry.SerializeDef(def) };
                }).ConfigureAwait(false);
                return (200, data);
            }

            return (404, new { ok = false, error = "not found: " + req.Method + " " + req.Path });
        }

        private sealed class HttpReq
        {
            public string Method;
            public string Path;
            public Dictionary<string, string> Query = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            public Dictionary<string, string> Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            public string Body = "";
        }

        private bool IsLocalRequest(HttpReq req)
        {
            if (!req.Headers.TryGetValue("host", out string host)) return false;
            string suffix = ":" + port.ToString(CultureInfo.InvariantCulture);
            if (host != "127.0.0.1" + suffix && !host.Equals("localhost" + suffix, StringComparison.OrdinalIgnoreCase))
                return false;
            // Native MCP clients send no Origin. Browser requests must be same-origin.
            return !req.Headers.TryGetValue("origin", out string origin)
                || origin.Equals("http://" + host, StringComparison.OrdinalIgnoreCase);
        }

        private static async Task<HttpReq> ReadRequestAsync(NetworkStream stream, CancellationToken ct)
        {
            var ms = new MemoryStream();
            byte[] buf = new byte[4096];
            int headerEnd = -1;

            while (headerEnd < 0)
            {
                int n = await stream.ReadAsync(buf, 0, buf.Length, ct).ConfigureAwait(false);
                if (n <= 0) return null;
                ms.Write(buf, 0, n);
                if (ms.Length > 65536) throw new InvalidDataException("HTTP headers too large");

                byte[] arr = ms.ToArray();
                for (int i = 0; i <= arr.Length - 4; i++)
                {
                    if (arr[i] == '\r' && arr[i + 1] == '\n' && arr[i + 2] == '\r' && arr[i + 3] == '\n')
                    {
                        headerEnd = i;
                        break;
                    }
                }
            }

            byte[] all = ms.ToArray();
            string headerText = Encoding.ASCII.GetString(all, 0, headerEnd);
            string[] lines = headerText.Split(new[] { "\r\n" }, StringSplitOptions.None);
            if (lines.Length == 0) return null;

            string[] reqLine = lines[0].Split(' ');
            if (reqLine.Length < 2) return null;

            var req = new HttpReq { Method = reqLine[0].ToUpperInvariant() };
            string rawUrl = reqLine[1];
            int qIdx = rawUrl.IndexOf('?');
            if (qIdx >= 0)
            {
                req.Path = rawUrl.Substring(0, qIdx);
                ParseQuery(rawUrl.Substring(qIdx + 1), req.Query);
            }
            else
            {
                req.Path = rawUrl;
            }

            for (int i = 1; i < lines.Length; i++)
            {
                int colon = lines[i].IndexOf(':');
                if (colon <= 0) continue;
                string k = lines[i].Substring(0, colon).Trim().ToLowerInvariant();
                string v = lines[i].Substring(colon + 1).Trim();
                if ((k == "origin" || k == "host" || k == "content-length" || k == "transfer-encoding") && req.Headers.ContainsKey(k))
                    throw new InvalidDataException("Duplicate HTTP header");
                req.Headers[k] = v;
            }

            int contentLen = 0;
            if (req.Headers.TryGetValue("content-length", out string clStr)
                && (!int.TryParse(clStr, NumberStyles.None, CultureInfo.InvariantCulture, out contentLen) || contentLen > 256 * 1024))
                throw new InvalidDataException("Invalid or excessive HTTP content length");

            bool isChunked = req.Headers.TryGetValue("transfer-encoding", out string te);
            if (isChunked && (clStr != null || !te.Equals("chunked", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("Unsupported HTTP transfer encoding");

            int bodyStart = headerEnd + 4;
            int alreadyRead = all.Length - bodyStart;
            if (isChunked)
            {
                req.Body = await ReadChunkedBodyAsync(stream, all, bodyStart, alreadyRead, ct).ConfigureAwait(false);
            }
            else if (contentLen > 0)
            {
                byte[] bodyBytes = new byte[contentLen];
                int copied = Math.Min(alreadyRead, contentLen);
                if (copied > 0) Buffer.BlockCopy(all, bodyStart, bodyBytes, 0, copied);
                int offset = copied;
                while (offset < contentLen)
                {
                    int n = await stream.ReadAsync(bodyBytes, offset, contentLen - offset, ct).ConfigureAwait(false);
                    if (n <= 0) throw new InvalidDataException("Incomplete HTTP body");
                    offset += n;
                }
                req.Body = Encoding.UTF8.GetString(bodyBytes, 0, offset);
            }
            return req;
        }

        private static async Task<string> ReadChunkedBodyAsync(NetworkStream stream, byte[] initialBuf, int startOffset, int initialLen, CancellationToken ct)
        {
            var raw = new MemoryStream();
            if (initialLen > 0) raw.Write(initialBuf, startOffset, initialLen);
            var decoded = new MemoryStream();
            byte[] tmp = new byte[4096];
            int pos = 0;

            while (true)
            {
                int crlf = FindCrlf(raw, pos);
                while (crlf < 0)
                {
                    int n = await stream.ReadAsync(tmp, 0, tmp.Length, ct).ConfigureAwait(false);
                    if (n <= 0) throw new InvalidDataException("Missing chunk terminator");
                    raw.Position = raw.Length;
                    raw.Write(tmp, 0, n);
                    if (raw.Length > 512 * 1024) throw new InvalidDataException("Chunked HTTP body too large");
                    crlf = FindCrlf(raw, pos);
                }

                byte[] arr = raw.GetBuffer();
                string sizeLine = Encoding.ASCII.GetString(arr, pos, crlf - pos).Trim();
                int semi = sizeLine.IndexOf(';');
                if (semi >= 0) sizeLine = sizeLine.Substring(0, semi).Trim();
                if (!int.TryParse(sizeLine, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int chunkSize)
                    || chunkSize < 0 || chunkSize > 256 * 1024 - decoded.Length)
                    throw new InvalidDataException("Invalid or excessive chunk size");

                pos = crlf + 2;
                while (raw.Length - pos < chunkSize + 2)
                {
                    int n = await stream.ReadAsync(tmp, 0, tmp.Length, ct).ConfigureAwait(false);
                    if (n <= 0) throw new InvalidDataException("Incomplete chunk");
                    raw.Position = raw.Length;
                    raw.Write(tmp, 0, n);
                    if (raw.Length > 512 * 1024) throw new InvalidDataException("Chunked HTTP body too large");
                }

                if (raw.GetBuffer()[pos + chunkSize] != '\r' || raw.GetBuffer()[pos + chunkSize + 1] != '\n')
                    throw new InvalidDataException("Missing chunk delimiter");
                if (chunkSize == 0) break;
                decoded.Write(raw.GetBuffer(), pos, chunkSize);
                pos += chunkSize + 2;
            }

            return Encoding.UTF8.GetString(decoded.ToArray());
        }

        private static int FindCrlf(MemoryStream ms, int start)
        {
            byte[] buf = ms.GetBuffer();
            int len = (int)ms.Length;
            for (int i = start; i <= len - 2; i++)
            {
                if (buf[i] == '\r' && buf[i + 1] == '\n') return i;
            }
            return -1;
        }

        private static void ParseQuery(string qs, Dictionary<string, string> target)
        {
            foreach (string part in qs.Split('&'))
            {
                if (string.IsNullOrEmpty(part)) continue;
                int eq = part.IndexOf('=');
                if (eq < 0) target[Uri.UnescapeDataString(part)] = "";
                else target[Uri.UnescapeDataString(part.Substring(0, eq))] = Uri.UnescapeDataString(part.Substring(eq + 1));
            }
        }

        private static async Task WriteJsonAsync(NetworkStream stream, int status, string body, string mcpSessionId = null)
        {
            string reason = status == 200 ? "OK" : status == 202 ? "Accepted" : status == 204 ? "No Content" : status == 400 ? "Bad Request" : status == 404 ? "Not Found" : status == 405 ? "Method Not Allowed" : status == 503 ? "Service Unavailable" : status == 504 ? "Gateway Timeout" : "Error";
            byte[] bodyBytes = Encoding.UTF8.GetBytes(body ?? "");
            string headers =
                "HTTP/1.1 " + status + " " + reason + "\r\n" +
                "Content-Type: application/json; charset=utf-8\r\n" +
                "Content-Length: " + bodyBytes.Length + "\r\n" +
                (string.IsNullOrEmpty(mcpSessionId) ? "" : ("Mcp-Session-Id: " + mcpSessionId + "\r\n")) +
                "Connection: close\r\n\r\n";
            byte[] hdrBytes = Encoding.ASCII.GetBytes(headers);
            await stream.WriteAsync(hdrBytes, 0, hdrBytes.Length).ConfigureAwait(false);
            if (bodyBytes.Length > 0)
                await stream.WriteAsync(bodyBytes, 0, bodyBytes.Length).ConfigureAwait(false);
            await stream.FlushAsync().ConfigureAwait(false);
        }

        public void Dispose()
        {
            IsRunning = false;
            try { cts?.Cancel(); } catch { }
            try { listener?.Stop(); } catch { }
            foreach (var kvp in subscribers) kvp.Value.Dispose();
            subscribers.Clear();
        }
    }
}
