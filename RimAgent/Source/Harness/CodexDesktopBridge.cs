using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using RimAgent.Core;
using RimAgent.Domain;
using RimAgent.Memory;

namespace RimAgent.Harness
{
    /// <summary>
    /// Native C# Codex Desktop auto-connect bridge (zero node.exe required).
    /// Launches Codex Desktop's bundled `app\resources\codex.exe app-server --stdio`,
    /// queues companion prompts for Desktop without taking over its threads,
    /// and reacts to harness_sync, targeted harness_retry and player_chat events.
    /// </summary>
    internal static class CodexDesktopBridge
    {
        // A JSON-RPC rejection is a known failure. A lost response may have committed the request.
        private sealed class RpcRejectedException : Exception
        {
            public RpcRejectedException(string message) : base(message) { }
        }

        private sealed class RpcClient : IDisposable
        {
            private readonly CancellationToken lifetime;
            private readonly string cliPath;
            private readonly string cwd;
            private readonly string agentId;
            private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonElement>> pending =
                new ConcurrentDictionary<int, TaskCompletionSource<JsonElement>>();
            private readonly object writeLock = new object();

            private Process proc;
            private int seq = 0;
            private int closed = 0;

            public bool IsAlive
            {
                get
                {
                    if (lifetime.IsCancellationRequested || Volatile.Read(ref closed) != 0 || proc == null) return false;
                    try { return !proc.HasExited; }
                    catch { return false; }
                }
            }

            public RpcClient(string cliPath, string cwd, string agentId, CancellationToken lifetime)
            {
                this.lifetime = lifetime;
                this.cliPath = cliPath;
                this.cwd = cwd;
                this.agentId = agentId;
            }

            public void Start()
            {
                Directory.CreateDirectory(cwd);
                var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
                var psi = new ProcessStartInfo
                {
                    FileName = cliPath,
                    Arguments = "app-server --stdio",
                    WorkingDirectory = cwd,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardInputEncoding = utf8NoBom,
                    StandardOutputEncoding = utf8NoBom,
                    StandardErrorEncoding = utf8NoBom,
                };
                psi.Environment["RIMAGENT_URL"] = "http://127.0.0.1:" + AgentConfig.EffectivePort;
                psi.Environment["RIMAGENT_ID"] = agentId;

                lifetime.ThrowIfCancellationRequested();
                if (Volatile.Read(ref closed) != 0) throw new ObjectDisposedException(nameof(RpcClient));
                proc = Process.Start(psi);
                if (proc == null) throw new InvalidOperationException("Failed to start codex.exe app-server");
                // Cancellation may have raced Process.Start. The caller disposes even on startup failure.
                lifetime.ThrowIfCancellationRequested();
                if (Volatile.Read(ref closed) != 0) throw new ObjectDisposedException(nameof(RpcClient));
                proc.StandardInput.NewLine = "\n";

                Task.Run(() => ReadStdoutLoop());
                Task.Run(() => ReadStderrLoop());
            }

            private void ReadStdoutLoop()
            {
                try
                {
                    string line;
                    while ((line = proc.StandardOutput.ReadLine()) != null)
                    {
                        string trimmed = line.Trim();
                        if (!trimmed.StartsWith("{", StringComparison.Ordinal)) continue;
                        JsonDocument doc;
                        try { doc = JsonDocument.Parse(trimmed); }
                        catch { continue; }

                        using (doc)
                        {
                            JsonElement root = doc.RootElement;
                            bool hasId = root.TryGetProperty("id", out JsonElement idEl) && idEl.ValueKind != JsonValueKind.Null;
                            bool hasMethod = root.TryGetProperty("method", out JsonElement mEl) && mEl.ValueKind == JsonValueKind.String;

                            if (hasId && !hasMethod)
                            {
                                if (idEl.TryGetInt32(out int reqId) && pending.TryRemove(reqId, out var tcs))
                                {
                                    if (root.TryGetProperty("error", out JsonElement errEl) && errEl.ValueKind != JsonValueKind.Null)
                                    {
                                        string errMsg = errEl.ValueKind == JsonValueKind.Object
                                            ? JsonCodec.GetStr(errEl, "message", errEl.ToString())
                                            : errEl.ToString();
                                        tcs.TrySetException(new RpcRejectedException(errMsg));
                                    }
                                    else if (root.TryGetProperty("result", out JsonElement resEl))
                                    {
                                        tcs.TrySetResult(resEl.Clone());
                                    }
                                    else
                                    {
                                        tcs.TrySetResult(JsonDocument.Parse("{}").RootElement.Clone());
                                    }
                                }
                                continue;
                            }

                            if (hasId && hasMethod)
                            {
                                ReplyServerRequest(idEl, mEl.GetString() ?? "");
                                continue;
                            }
                        }
                    }
                }
                catch { }
                finally
                {
                    HandleClose(new InvalidOperationException("codex app-server exited"));
                }
            }

            private void ReadStderrLoop()
            {
                try
                {
                    string line;
                    while ((line = proc.StandardError.ReadLine()) != null)
                    {
                        string t = line.Trim();
                        if (t.Length > 0 && (t.IndexOf("error", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                             t.IndexOf("failed", StringComparison.OrdinalIgnoreCase) >= 0))
                        {
                            AgentLog.Warn("[CodexBridge stderr] " + (t.Length > 300 ? t.Substring(0, 300) : t));
                        }
                    }
                }
                catch { }
            }

            private void ReplyServerRequest(JsonElement idEl, string method)
            {
                try
                {
                    object idVal = idEl.ValueKind == JsonValueKind.Number && idEl.TryGetInt64(out long n)
                        ? (object)n
                        : idEl.ToString();

                    // The rimagent MCP server has its own tool policy. A headless
                    // companion cannot grant desktop privileges or answer for the player.
                    object resultObj;
                    if (method == "item/permissions/requestApproval")
                        resultObj = new { permissions = new { }, scope = "turn" };
                    else if (method == "item/commandExecution/requestApproval" || method == "item/fileChange/requestApproval")
                        resultObj = new { decision = "decline" };
                    else if (method == "mcpServer/elicitation/request")
                        resultObj = new { action = "decline" };
                    else if (method == "item/tool/requestUserInput")
                        resultObj = new { answers = new { } };
                    else
                    {
                        SendRaw(new { jsonrpc = "2.0", id = idVal,
                            error = new { code = -32601, message = "Unsupported request in RimAgent companion" } });
                        return;
                    }
                    AgentLog.Info("[CodexBridge] No interactive approval for " + method);

                    SendRaw(new { jsonrpc = "2.0", id = idVal, result = resultObj });
                }
                catch (Exception e)
                {
                    AgentLog.Warn("[CodexBridge] ReplyServerRequest failed (" + method + "): " + e.Message);
                }
            }

            public void Notify(string method, object paramObj)
            {
                try { SendRaw(new { jsonrpc = "2.0", method, @params = paramObj ?? new { } }); }
                catch { }
            }

            public async Task<JsonElement> RequestAsync(string method, object paramObj, int timeoutMs = 30000)
            {
                if (!IsAlive) throw new InvalidOperationException("Codex app-server is not running");
                int id = Interlocked.Increment(ref seq);
                var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
                pending[id] = tcs;

                try
                {
                    SendRaw(new { jsonrpc = "2.0", id, method, @params = paramObj ?? new { } });
                }
                catch (Exception e)
                {
                    pending.TryRemove(id, out _);
                    throw new InvalidOperationException("Failed sending " + method + ": " + e.Message, e);
                }

                using var cts = new CancellationTokenSource(timeoutMs);
                using (cts.Token.Register(() =>
                {
                    if (pending.TryRemove(id, out var p))
                        p.TrySetException(new TimeoutException("Codex app-server timeout on " + method));
                }))
                {
                    return await tcs.Task.ConfigureAwait(false);
                }
            }

            private void SendRaw(object payload)
            {
                string json = JsonCodec.Serialize(payload);
                lock (writeLock)
                {
                    if (!IsAlive) throw new InvalidOperationException("Codex app-server stdin closed");
                    proc.StandardInput.WriteLine(json);
                    proc.StandardInput.Flush();
                }
            }

            private void HandleClose(Exception err)
            {
                if (Interlocked.Exchange(ref closed, 1) != 0) return;
                foreach (var kvp in pending)
                {
                    if (pending.TryRemove(kvp.Key, out var tcs))
                        tcs.TrySetException(err);
                }
            }

            // An empty thread is not visible in thread/list yet. Let the creator flush its
            // metadata and release the writer before a different process touches the queue.
            public void FinishCreation()
            {
                Process owned = proc;
                if (owned == null) throw new OperationCanceledException();
                owned.StandardInput.Close();
                if (!owned.WaitForExit(3000))
                    throw new TimeoutException("Codex thread creator did not exit in time");
            }

            public void Dispose()
            {
                HandleClose(new ObjectDisposedException(nameof(RpcClient)));
                // Only the stdio app-server spawned by this bridge. Desktop owns its own process.
                Process owned = Interlocked.Exchange(ref proc, null);
                if (owned == null) return;
                try { if (!owned.HasExited) owned.Kill(); } catch { }
                try { owned.Dispose(); } catch { }
            }
        }

        // One operation at a time per agent and load, even when reloading the same colony.
        private sealed class SessionSlot
        {
            public RpcClient Client;
            public int InFlight;
            public bool Registered;
            public volatile bool Stopped;
            public readonly SemaphoreSlim Gate = new SemaphoreSlim(1, 1);
            public string SuppressWakeId;
            public string QueuedWakeId;

            public void Stop()
            {
                Stopped = true;
                Interlocked.Exchange(ref Client, null)?.Dispose();
            }

            public void Close(RpcClient client)
            {
                Interlocked.CompareExchange(ref Client, null, client);
                client.Dispose();
            }
        }

        private static readonly ConcurrentDictionary<string, SessionSlot> Slots =
            new ConcurrentDictionary<string, SessionSlot>(StringComparer.OrdinalIgnoreCase);

        private static bool IsCurrent(ColonySession session) =>
            session != null && !session.Lifetime.IsCancellationRequested &&
            ReferenceEquals(session, RuntimeHost.ActiveColony);

        public static void OnServerEvent(EventRecord ev)
        {
            if (ev == null || AgentConfig.TestMode) return;
            ColonySession session = RuntimeHost.ActiveColony;
            if (!IsCurrent(session) || ev.SessionId != session.SessionId) return;

            bool retry = ev.Type == "harness_retry";
            if (!retry && ev.Type != "harness_sync")
            {
                HarnessManager.ObserveEvent(session, ev);
                return;
            }
            using var data = JsonCodec.ParseDoc(JsonCodec.Serialize(ev.Data));
            string slotId = JsonCodec.GetStr(data.RootElement, "harnessId");
            string wakeId = JsonCodec.GetStr(data.RootElement, "wakeId");
            foreach (HarnessConfig h in AgentConfig.Current.Harnesses)
            {
                if (h == null || !h.Enabled || !string.Equals(h.Kind?.Trim(), "codex", StringComparison.OrdinalIgnoreCase)) continue;
                if (slotId != h.Id || !RimAgent.Transport.HttpServer.ShouldDeliver(ev, h.EffectiveAgentId)) continue;
                var request = session.Connections.Current(slotId);
                if (request == null || request.Id != wakeId || request.AgentId != h.EffectiveAgentId) continue;
                Task.Run(() => SyncSlotAsync(session, h, request));
            }
        }

        public static void StopSlot(HarnessConfig slot)
        {
            var session = RuntimeHost.ActiveColony;
            if (session == null || !string.Equals(slot?.Kind, "codex", StringComparison.OrdinalIgnoreCase)) return;
            string id = slot.EffectiveAgentId;
            if (Slots.TryRemove(session.SessionId + ":" + id, out var state)) state.Stop();
        }

        public static void StopAll()
        {
            foreach (var entry in Slots)
                if (Slots.TryRemove(entry)) entry.Value.Stop();
        }

        private static async Task SyncSlotAsync(ColonySession session, HarnessConfig slot, HarnessConnections.Wake request)
        {
            if (!slot.Enabled || !IsCurrent(session)) return;
            string agentId = request.AgentId;
            string key = session.SessionId + ":" + agentId;
            SessionSlot state = Slots.GetOrAdd(key, _ => new SessionSlot());
            await state.Gate.WaitAsync().ConfigureAwait(false);
            Interlocked.Exchange(ref state.InFlight, 1);
            try
            {
                if (!state.Registered)
                {
                    state.Registered = true;
                    session.Lifetime.Register(() =>
                    {
                        Slots.TryRemove(new KeyValuePair<string, SessionSlot>(key, state));
                        state.Stop();
                    });
                }
                if (!slot.Enabled || !IsCurrent(session) || state.Stopped || state.SuppressWakeId == request.Id ||
                    session.Connections.Current(slot.Id)?.Id != request.Id ||
                    slot.EffectiveAgentId != agentId || (!request.Manual && !AgentConfig.Current.AutoStartHarness)) return;

                string colonyId = session.ColonyId;
                string colonyName = string.IsNullOrWhiteSpace(session.ColonyName) ? "RimWorld 殖民地" : session.ColonyName;
                InstalledDesktopApp app = InstalledAppLocator.Resolve(slot);
                if (!app.Installed || string.IsNullOrWhiteSpace(app.AuxBinaryPath) || !File.Exists(app.AuxBinaryPath))
                {
                    HarnessManager.RecordStatus(slot.Id, "缺少桌面程序或同目录内置的 Codex app-server");
                    return;
                }
                string workDir = Path.Combine(AgentConfig.RootDir, "codex-workspace");
                Directory.CreateDirectory(workDir);
                string title = "RimAgent · " + colonyName + " (" + agentId + ")";
                var saved = HarnessManager.GetSessionRecord(session, agentId);
                if (saved != null && !string.Equals(saved.HarnessId, slot.Id, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Agent already belongs to a different harness slot");
                await QueueForDesktopAsync(session, slot, app.AuxBinaryPath, workDir, saved, title, colonyName, colonyId, agentId, request, state)
                    .ConfigureAwait(false);
            }
            catch (Exception e)
            {
                if (IsCurrent(session) && !state.Stopped)
                {
                    HarnessManager.RecordStatus(slot.Id, "Codex 同步失败 " + e.Message);
                    AgentLog.Warn("[CodexBridge] SyncSlot(" + key + ") failed: " + e.Message);
                }
            }
            finally
            {
                Interlocked.Exchange(ref state.InFlight, 0);
                state.Gate.Release();
            }
        }

        private static async Task<RpcClient> ConnectAsync(SessionSlot state, string cliPath, string workDir,
                                                         string agentId, CancellationToken lifetime)
        {
            var client = new RpcClient(cliPath, workDir, agentId, lifetime);
            Interlocked.Exchange(ref state.Client, client)?.Dispose();
            try
            {
                if (state.Stopped) throw new OperationCanceledException();
                client.Start();
                await client.RequestAsync("initialize", new
                {
                    clientInfo = new { name = "Codex Desktop", title = "Codex Desktop", version = "2.5.0" },
                    capabilities = new { experimentalApi = true },
                }, 20000).ConfigureAwait(false);
                client.Notify("initialized", new { });
                return client;
            }
            catch
            {
                state.Close(client);
                throw;
            }
        }

        private static async Task QueueForDesktopAsync(
            ColonySession session, HarnessConfig slot, string cliPath, string workDir, HarnessSessionRecord saved, string title,
            string colonyName, string colonyId, string agentId, HarnessConnections.Wake request, SessionSlot state)
        {
            void CheckCurrent(bool requireWake = true)
            {
                if (!slot.Enabled || !IsCurrent(session) || state.Stopped || slot.EffectiveAgentId != agentId ||
                    (requireWake && session.Connections.Current(slot.Id)?.Id != request.Id) ||
                    (!request.Manual && !AgentConfig.Current.AutoStartHarness)) throw new OperationCanceledException();
            }

            // Bind exclusively by the saved colony + agent record. Display names are neither
            // unique nor stable, and another save can use exactly the same workspace and title.
            string threadId = saved?.ConversationId;
            bool fresh = string.IsNullOrWhiteSpace(threadId);
            if (fresh)
            {
                if (!slot.AllowNewSession) throw new InvalidOperationException("No saved thread and creation is off");
                var creator = await ConnectAsync(state, cliPath, workDir, agentId, session.Lifetime).ConfigureAwait(false);
                try
                {
                    string projectId = await FindWorkspaceProjectIdAsync(creator, workDir, session.Lifetime).ConfigureAwait(false);
                    CheckCurrent();
                    JsonElement started;
                    try
                    {
                        started = await creator.RequestAsync("thread/start", new
                        {
                            cwd = workDir, ephemeral = false, threadSource = "user",
                        }).ConfigureAwait(false);
                    }
                    catch (RpcRejectedException) { throw; }
                    catch
                    {
                        state.SuppressWakeId = request.Id;
                        throw;
                    }
                    threadId = started.TryGetProperty("thread", out var th) ? JsonCodec.GetStr(th, "id", "") : "";
                    if (!Guid.TryParseExact(threadId, "D", out _))
                    {
                        state.SuppressWakeId = request.Id;
                        throw new InvalidOperationException("Invalid thread/start id");
                    }
                    // Keep the new thread even if a later wake supersedes this one during creation.
                    CheckCurrent(requireWake: false);
                    if (HarnessManager.ReportSession(session, agentId, slot.Id, threadId, "created") == null) return;
                    await ApplyVisibilityMetadataAsync(creator, threadId, title, projectId).ConfigureAwait(false);
                    await creator.RequestAsync("thread/unsubscribe", new { threadId }, 5000).ConfigureAwait(false);
                    creator.FinishCreation();
                }
                finally { state.Close(creator); }
            }

            CheckCurrent();
            if (!Guid.TryParseExact(threadId, "D", out var id))
                throw new InvalidOperationException("Invalid saved Codex thread id");
            var client = await ConnectAsync(state, cliPath, workDir, agentId, session.Lifetime).ConfigureAwait(false);
            try
            {
                // A read works even before the first turn has made a new thread visible in list.
                // Never resume here. A long-running companion turn would lock Desktop out.
                JsonElement read = await client.RequestAsync("thread/read", new { threadId, includeTurns = false }, 15000)
                    .ConfigureAwait(false);
                if (!read.TryGetProperty("thread", out var thread) ||
                    !string.Equals(JsonCodec.GetStr(thread, "id", ""), threadId, StringComparison.OrdinalIgnoreCase) ||
                    JsonCodec.GetBool(thread, "ephemeral", false) ||
                    JsonCodec.GetStr(thread, "source", "") == "exec" ||
                    JsonCodec.GetStr(thread, "path", "").Replace('\\', '/').Contains("/archived_sessions/", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Saved Codex thread unavailable. No substitute selected.");

                string marker = "colonyId=" + colonyId + "，agentId=" + agentId + "）";
                string preview = JsonCodec.GetStr(thread, "preview", "");
                void ValidateTarget(string text)
                {
                    // Previews may be truncated. Only compare a complete RimAgent header.
                    if (!text.StartsWith("【RimAgent ", StringComparison.Ordinal)) return;
                    int start = text.IndexOf("colonyId=", StringComparison.Ordinal);
                    int end = start < 0 ? -1 : text.IndexOf('）', start);
                    if (end >= 0 && text.Substring(start, end - start + 1) != marker)
                        throw new InvalidOperationException("Saved thread belongs to another RimAgent colony or agent");
                }
                ValidateTarget(preview);

                // A wake can fail independently of enqueueing. Re-wake pending sync on reload
                // without appending another prompt, and leave all player messages untouched.
                string messageId = "rimagent-" + request.Id;
                bool pending = state.QueuedWakeId == request.Id;
                var cursors = new HashSet<string>(StringComparer.Ordinal);
                string cursor = null;
                do
                {
                    CheckCurrent();
                    var queue = await client.RequestAsync("thread/queue/list", new { threadId, limit = 100, cursor }, 15000)
                        .ConfigureAwait(false);
                    foreach (var item in queue.GetProperty("data").EnumerateArray())
                    {
                        string queuedId = JsonCodec.GetStr(item, "clientUserMessageId", "");
                        if (!queuedId.StartsWith("rimagent-", StringComparison.Ordinal)) continue;
                        foreach (var input in item.GetProperty("input").EnumerateArray())
                            ValidateTarget(JsonCodec.GetStr(input, "text", ""));
                        if (queuedId == messageId) pending = true;
                    }
                    cursor = JsonCodec.GetStr(queue, "nextCursor", "");
                    if (cursor.Length > 0 && !cursors.Add(cursor)) throw new InvalidOperationException("Repeated queue cursor");
                } while (cursor.Length > 0);
                CheckCurrent();
                if (!pending)
                {
                    bool bootstrap = fresh || (saved?.State == "created" && string.IsNullOrWhiteSpace(preview));
                    string reason = request.Reason;
                    string prompt = bootstrap ? BuildBootstrapPrompt(colonyName, colonyId, slot, reason)
                                              : BuildResumePrompt(colonyName, colonyId, slot, reason);
                    try
                    {
                        await client.RequestAsync("thread/queue/add", new
                        {
                            threadId,
                            clientUserMessageId = messageId,
                            input = new object[] { new { type = "text", text = prompt, text_elements = Array.Empty<object>() } },
                        }, 15000).ConfigureAwait(false);
                    }
                    catch (RpcRejectedException) { throw; }
                    catch
                    {
                        state.SuppressWakeId = request.Id; // Delivery unknown. Don't automatically replay it.
                        throw;
                    }
                }
                state.QueuedWakeId = request.Id;
            }
            finally { state.Close(client); }

            CheckCurrent();
            if (HarnessManager.ReportSession(session, agentId, slot.Id, threadId, "queued", wakeId: request.Id) == null) return;
            try
            {
                // The registered Desktop handler consumes the queue in its own app-server.
                // Only a validated UUID enters the URI. No prompt, token, or working directory.
                Process.Start(new ProcessStartInfo
                {
                    FileName = "codex://threads/wake/" + id.ToString("D"),
                    UseShellExecute = true,
                    WindowStyle = ProcessWindowStyle.Hidden,
                })?.Dispose();
                state.SuppressWakeId = request.Id;
                HarnessManager.RecordStatus(slot.Id, "提示已入队，已请求唤醒桌面（未确认已读）");
                AgentLog.Info("[CodexBridge] Queued and requested Desktop wake for " + threadId);
            }
            catch (Exception e)
            {
                HarnessManager.RecordStatus(slot.Id, "提示已入队，桌面唤醒失败");
                AgentLog.Warn("[CodexBridge] Queued but could not wake Desktop. Open thread " + threadId + " in Codex: " + e.Message);
            }
        }

        private static async Task<string> FindWorkspaceProjectIdAsync(RpcClient client, string workDir, CancellationToken lifetime)
        {
            // Only link a project that already lists the dedicated companion workspace.
            string workspace = NormalizeWinPath(workDir);
            try
            {
                var cursors = new HashSet<string>(StringComparer.Ordinal);
                string cursor = null;
                do
                {
                    lifetime.ThrowIfCancellationRequested();
                    JsonElement listed = await client.RequestAsync("project/list", new { limit = 100, cursor }, 15000).ConfigureAwait(false);
                    if (!listed.TryGetProperty("data", out var projects) || projects.ValueKind != JsonValueKind.Array) return "";
                    foreach (var project in projects.EnumerateArray())
                    {
                        string id = JsonCodec.GetStr(project, "id", "");
                        if (string.IsNullOrWhiteSpace(id) || !project.TryGetProperty("roots", out var roots) ||
                            roots.ValueKind != JsonValueKind.Array) continue;
                        foreach (var root in roots.EnumerateArray())
                            if (NormalizeWinPath(JsonCodec.GetStr(root, "path", "")) == workspace) return id;
                    }
                    cursor = JsonCodec.GetStr(listed, "nextCursor", "");
                    if (cursor.Length > 0 && !cursors.Add(cursor)) throw new InvalidOperationException("Repeated project cursor");
                } while (cursor.Length > 0);
            }
            catch (Exception ex) when (!lifetime.IsCancellationRequested)
            {
                AgentLog.Warn("[CodexBridge] Project association unavailable: " + ex.Message);
            }
            return "";
        }

        private static async Task ApplyVisibilityMetadataAsync(RpcClient client, string threadId, string title, string projectId)
        {
            if (client == null || string.IsNullOrEmpty(threadId)) return;
            for (int attempt = 0; attempt < 5; attempt++)
            {
                if (!client.IsAlive) return;
                bool nameOk = false;
                bool projOk = string.IsNullOrEmpty(projectId);
                try { await client.RequestAsync("thread/name/set", new { threadId, name = title }, 10000).ConfigureAwait(false); nameOk = true; } catch { }
                if (!string.IsNullOrEmpty(projectId))
                {
                    try { await client.RequestAsync("thread/metadata/update", new { threadId, projectId }, 10000).ConfigureAwait(false); projOk = true; } catch { }
                }
                if (nameOk && projOk) return;
                await Task.Delay(400).ConfigureAwait(false);
            }
        }

        private static string SyncPawnPrompt(string agentId)
        {
            return "游戏操作仅用 RimAgent MCP 工具。请勿修改源码或通过终端、脚本绕过接口。" +
                   "可通过 `rimagent_get_colony(agentId=\"" + agentId + "\")` 查看当前绑定与 myAgent.systemPrompt，按需查询记忆与事件。" +
                   "persona_changed 或绑定变动后以当前小人为准，不沿用旧人设。人设仅用于游戏扮演。结合玩家意图自行决定是否行动、回复或监听。";
        }

        private static string BuildBootstrapPrompt(string colonyName, string colonyId, HarnessConfig slot, string reason)
        {
            return "【RimAgent 自动接入 · " + reason + "】殖民地「" + colonyName + "」（colonyId=" + colonyId + "，agentId=" +
                slot.EffectiveAgentId + "）。\n" + SyncPawnPrompt(slot.EffectiveAgentId);
        }

        private static string BuildResumePrompt(string colonyName, string colonyId, HarnessConfig slot, string reason)
        {
            return "【RimAgent 存档续接 · " + reason + "】殖民地「" + colonyName + "」（colonyId=" + colonyId + "，agentId=" +
                slot.EffectiveAgentId + "）。\n" + SyncPawnPrompt(slot.EffectiveAgentId);
        }

        private static string NormalizeWinPath(string p)
        {
            if (string.IsNullOrWhiteSpace(p)) return "";
            string s = p.Trim();
            if (s.StartsWith(@"\\?\", StringComparison.Ordinal)) s = s.Substring(4);
            return s.Replace('/', '\\').TrimEnd('\\').ToLowerInvariant();
        }
    }
}
