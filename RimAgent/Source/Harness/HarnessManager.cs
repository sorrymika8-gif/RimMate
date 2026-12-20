using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using RimAgent.Core;
using RimAgent.Domain;

namespace RimAgent.Harness
{
    /// <summary>
    /// Desktop discovery and session synchronization never edit client settings.
    /// Only explicit panel actions enter HarnessIntegration.cs.
    /// </summary>
    internal static partial class HarnessManager
    {
        private static readonly ConcurrentDictionary<string, string> StatusMessages =
            new ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private static readonly ConcurrentDictionary<string, (bool running, long checkedAtMs)> ProcCache =
            new ConcurrentDictionary<string, (bool running, long checkedAtMs)>(StringComparer.OrdinalIgnoreCase);
        private static readonly ConcurrentDictionary<string, bool> ProcRefreshInFlight =
            new ConcurrentDictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        // A managed registration and live agent traffic are independent.
        private const string ManagedYamlHeader = "# rimagent-managed";
        private static string UserProfileDir => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) ?? "";
        private static string AntigravityPluginDir => Path.Combine(UserProfileDir, ".gemini", "config", "plugins", "rimagent");
        private static string AntigravityManagedMarkerPath => Path.Combine(AntigravityPluginDir, ".rimagent-managed");
        private static string DshHomeDir
        {
            get
            {
                string env = Environment.GetEnvironmentVariable("DSH_HOME");
                return !string.IsNullOrWhiteSpace(env) ? env : Path.Combine(UserProfileDir, ".dsh");
            }
        }

        private static string DshHomePatchPath => Path.Combine(DshHomeDir, "cordis.patch.yml");

        private static string CodexHomeDir
        {
            get
            {
                string env = Environment.GetEnvironmentVariable("CODEX_HOME");
                return !string.IsNullOrWhiteSpace(env) ? env : Path.Combine(UserProfileDir, ".codex");
            }
        }

        private static string CodexConfigPath => Path.Combine(CodexHomeDir, "config.toml");
        private static string BuildBaseUrl()
        {
            return "http://127.0.0.1:" + AgentConfig.EffectivePort;
        }

        public static string BuildMcpUrl(string agentId)
        {
            string aid = string.IsNullOrWhiteSpace(agentId) ? "default" : agentId.Trim();
            return BuildBaseUrl() + "/mcp?agentId=" + Uri.EscapeDataString(aid);
        }

        private static bool IsManagedAntigravityPlugin()
        {
            try
            {
                if (!File.Exists(AntigravityManagedMarkerPath)) return false;
                using var marker = JsonCodec.ParseDoc(File.ReadAllText(AntigravityManagedMarkerPath, Encoding.UTF8));
                return JsonCodec.GetStr(marker.RootElement, "managedBy") == "rimagent.core" &&
                    string.Equals(JsonCodec.GetStr(marker.RootElement, "managedPluginDir"), AntigravityPluginDir,
                        StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        public static bool IsIntegrationInstalled(HarnessConfig cfg)
        {
            if (AgentConfig.TestMode || cfg == null) return false;
            string kind = (cfg.Kind ?? "").Trim().ToLowerInvariant();
            if (kind == "antigravity")
            {
                return IsManagedAntigravityPlugin() && File.Exists(Path.Combine(AntigravityPluginDir, "plugin.json"))
                    && File.Exists(Path.Combine(AntigravityPluginDir, "mcp_config.json"))
                    && File.Exists(Path.Combine(AntigravityPluginDir, "sidecars", "auto-connect", "sidecar.json"));
            }
            if (kind == "dsh")
            {
                return File.Exists(DshHomePatchPath) && IsManagedYamlFile(DshHomePatchPath);
            }
            if (kind == "codex")
            {
                return HasManagedCodexConfig(CodexConfigPath);
            }
            return false;
        }

        // Read only the RimAgent-owned block. The agent ID in it can differ from this slot.
        public static string ManagedConnection(HarnessConfig h)
        {
            try
            {
                string kind = h.Kind.Trim().ToLowerInvariant();
                string raw = kind == "codex" ? ManagedCodexBlock.Match(File.ReadAllText(CodexConfigPath)).Value :
                    kind == "dsh" ? File.ReadAllText(DshHomePatchPath) : File.ReadAllText(Path.Combine(AntigravityPluginDir, "mcp_config.json"));
                var url = Regex.Match(raw, @"/mcp\?agentId=([^'""\s]+)");
                if (url.Success) return "HTTP · " + Uri.UnescapeDataString(url.Groups[1].Value);
                if (kind == "dsh")
                {
                    var arg = Regex.Match(raw, @"'--agent-id'\s+-\s*'((?:''|[^'])*)'");
                    if (arg.Success) return "stdio · " + arg.Groups[1].Value.Replace("''", "'");
                }
                else
                {
                    var arg = Regex.Match(raw, @"""--agent-id""\s*,\s*(""(?:\\.|[^""\\])*"")");
                    if (arg.Success) return "stdio · " + JsonCodec.Deserialize<string>(arg.Groups[1].Value);
                }
            }
            catch { }
            return "未知";
        }

        public static int NextSlotNumber(List<HarnessConfig> slots, string kind, string agentPrefix)
        {
            int n = slots.Count + 1;
            while (slots.Exists(h => h != null &&
                (string.Equals(h.Id, kind + "-" + n, StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(h.AgentId, agentPrefix + "-" + n, StringComparison.OrdinalIgnoreCase)))) n++;
            return n;
        }

        private static readonly Regex ManagedCodexBlock = new Regex(
            @"(?m)^# rimagent-managed-begin[^\r\n]*\r?\n\[mcp_servers\.rimagent\]\r?\n" +
            @"(?:(?!(?:# rimagent-managed-|\[(?!projects\.)))[^\r\n]*\r?\n)*# rimagent-managed-end[ \t]*(?:\r?\n|\z)");

        private static bool HasManagedCodexConfig(string path)
        {
            try
            {
                if (!File.Exists(path)) return false;
                string raw = File.ReadAllText(path, Encoding.UTF8);
                return ManagedCodexBlock.IsMatch(raw);
            }
            catch { return false; }
        }

        private static bool IsManagedYamlFile(string path)
        {
            try
            {
                using (var sr = new StreamReader(path, Encoding.UTF8))
                {
                    string firstLine = sr.ReadLine() ?? "";
                    return firstLine == ManagedYamlHeader || firstLine.StartsWith(ManagedYamlHeader + " sha256=", StringComparison.Ordinal) ||
                        firstLine.StartsWith(ManagedYamlHeader + " (auto-cleaned when RimAgent is disabled", StringComparison.Ordinal);
                }
            }
            catch { return false; }
        }

        public static bool IsHarnessRunningCached(HarnessConfig cfg)
        {
            if (cfg == null) return false;
            string key = cfg.Id ?? (cfg.Kind + ":" + cfg.ProcessName);
            long now = Environment.TickCount64;
            bool cachedVal = false;
            bool stale = true;
            if (ProcCache.TryGetValue(key, out var entry))
            {
                cachedVal = entry.running;
                stale = (now - entry.checkedAtMs) > 3000L;
            }
            if (stale && ProcRefreshInFlight.TryAdd(key, true))
            {
                HarnessConfig captured = cfg;
                Task.Run(() =>
                {
                    try
                    {
                        bool alive = IsHarnessRunningSync(captured);
                        ProcCache[key] = (alive, Environment.TickCount64);
                    }
                    finally
                    {
                        ProcRefreshInFlight.TryRemove(key, out _);
                    }
                });
            }
            return cachedVal;
        }

        public static bool IsHarnessRunningSync(HarnessConfig cfg)
        {
            if (cfg == null) return false;
            return ProbeDesktop(InstalledAppLocator.Resolve(cfg), out _) == true;
        }

        private static string NormalizeImagePath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return "";
            string full = Path.GetFullPath(path.Trim());
            return full.StartsWith(@"\\?\", StringComparison.Ordinal) ? full.Substring(4) : full;
        }

        // Codex Desktop and its resources\codex.exe app-server have the same process name.
        // null means a candidate could not be inspected. Never launch again on that evidence.
        private static bool? ProbeDesktop(InstalledDesktopApp app, out string exePath)
        {
            exePath = "";
            Process[] candidates = null;
            try
            {
                if (!File.Exists(app.ExecutablePath?.Trim())) return false;
                string target = NormalizeImagePath(app.ExecutablePath);
                if (target.EndsWith(@"\resources\codex.exe", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(target, NormalizeImagePath(app.AuxBinaryPath), StringComparison.OrdinalIgnoreCase))
                    return false;
                exePath = target;

                // The registered MSIX launcher can start a differently named desktop host.
                string expected = string.IsNullOrWhiteSpace(app.DesktopProcessPath)
                    ? exePath : NormalizeImagePath(app.DesktopProcessPath);
                candidates = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(expected));
                bool unknown = false;
                foreach (Process p in candidates)
                {
                    try
                    {
                        if (p.HasExited) continue;
                        string image = NormalizeImagePath(p.MainModule?.FileName);
                        if (string.Equals(image, expected, StringComparison.OrdinalIgnoreCase)) return true;
                        if (image.Length == 0) unknown = true;
                    }
                    catch
                    {
                        try { if (p.HasExited) continue; } catch { }
                        unknown = true;
                    }
                }
                return unknown ? (bool?)null : false;
            }
            catch { return null; }
            finally
            {
                if (candidates != null)
                    foreach (Process p in candidates)
                        try { p.Dispose(); } catch { }
            }
        }

        public static string GetStatusMessage(string harnessId) =>
            !string.IsNullOrWhiteSpace(harnessId) && StatusMessages.TryGetValue(harnessId, out var message)
                ? message : "未检查";

        internal static void RecordStatus(string harnessId, string message)
        {
            if (string.IsNullOrWhiteSpace(harnessId)) return;
            StatusMessages[harnessId] = message ?? "";
        }

        public static void OnColonyLoaded(ColonySession session)
        {
            if (AgentConfig.Current.AutoStartHarness) SyncColonyHarnesses(session, automatic: true);
        }

        public static object SyncColonyHarnesses(ColonySession session, bool automatic = false, string harnessId = null)
        {
            if (session == null || !ReferenceEquals(session, RuntimeHost.ActiveColony) || session.Lifetime.IsCancellationRequested)
                return new { ok = false, error = "no active colony" };

            harnessId = string.IsNullOrEmpty(harnessId) ? null : harnessId;
            var slots = AgentConfig.Current.Harnesses.FindAll(h => h != null && h.Supported && h.Enabled &&
                (!automatic || (AgentConfig.Current.AutoStartHarness && h.WakeOnLoad)) &&
                (harnessId == null || string.Equals(h.Id, harnessId, StringComparison.OrdinalIgnoreCase)));
            if (harnessId != null && slots.Count != 1)
                return new { ok = false, error = "unknown, disabled or ambiguous harnessId", harnessId };

            foreach (var cfg in slots)
                RequestWake(session, cfg, automatic ? "读档" : "手动同步", !automatic);
            return new { ok = true, triggered = slots.Count, colonyId = session.ColonyId,
                colonyName = session.ColonyName, dryRun = AgentConfig.TestMode };
        }

        private static void RequestWake(ColonySession session, HarnessConfig cfg, string reason, bool manual)
        {
            if (!cfg.Enabled || !cfg.Supported || string.IsNullOrWhiteSpace(cfg.Id)) return;
            var request = new HarnessConnections.Wake { Reason = reason, AgentId = cfg.EffectiveAgentId, Manual = manual };
            if (!AgentConfig.TestMode)
                session.Connections.Begin(cfg.Id, Environment.TickCount64, cfg.RetrySeconds, request);
            EmitWake(session, cfg, request, 0);
        }

        private static void EmitWake(ColonySession session, HarnessConfig cfg, HarnessConnections.Wake request, int attempt)
        {
            session.EmitEvent(attempt == 0 ? "harness_sync" : "harness_retry", "normal",
                cfg.DisplayName + " · " + request.Reason, request.AgentId,
                new { harnessId = cfg.Id, agentId = request.AgentId, wakeId = request.Id,
                      reason = request.Reason, automatic = !request.Manual, attempt },
                targetAgentIds: new List<string> { request.AgentId });
            if (!AgentConfig.TestMode && !request.Delivered) StartDesktop(session, cfg, request);
        }

        public static void TriggerSingleHarnessFromUi(ColonySession session, HarnessConfig cfg)
        {
            if (cfg == null || !cfg.Enabled || !cfg.Supported || AgentConfig.TestMode) return;
            if (session == null) StartDesktop(null, cfg);
            else RequestWake(session, cfg, "手动同步", true);
        }

        private static bool WantsEvent(HarnessConfig h, string type)
        {
            if (type == "player_chat") return h.WakeOnChat;
            foreach (string item in (h.WakeEvents ?? "").Split(',', '，', ' '))
                if (item.Length > 0 && string.Equals(item, type, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        // Keep event policy in one place. The sidecars consume a scoped wake, never a raw chat trigger.
        internal static void ObserveEvent(ColonySession session, RimAgent.Memory.EventRecord ev)
        {
            if (!AgentConfig.Current.AutoStartHarness || ev.Type is "colony_loaded" or "colony_unloaded" or "harness_sync" or "harness_retry") return;
            foreach (var h in AgentConfig.Current.Harnesses)
            {
                if (h == null || string.IsNullOrWhiteSpace(h.Id) || !h.Supported || !h.Enabled || !WantsEvent(h, ev.Type)) continue;
                string aid = h.EffectiveAgentId;
                if (!Transport.HttpServer.ShouldDeliver(ev, aid)) continue;
                if (!h.WakeWhileListening && session.Agents.Get(aid)?.ActiveStreams > 0) continue;
                string reason = ev.Type + " #" + ev.Seq;
                if (ev.Type is "player_chat" or "agent_chat" && ev.Data != null)
                {
                    using var data = JsonCodec.ParseDoc(JsonCodec.Serialize(ev.Data));
                    string room = JsonCodec.GetStr(data.RootElement, "room", "");
                    if (room is "agents" or "colony") reason += " · " + room;
                }
                session.Connections.Suggest(h.Id, aid, ev.Seq, reason);
            }
        }

        public static void CheckConnections(ColonySession session, long now)
        {
            if (AgentConfig.TestMode || session.Lifetime.IsCancellationRequested) return;
            foreach (var h in AgentConfig.Current.Harnesses)
            {
                if (h == null || string.IsNullOrWhiteSpace(h.Id)) continue;
                var request = session.Connections.Current(h.Id);
                if (!h.Enabled || !h.Supported || (!AgentConfig.Current.AutoStartHarness && request?.Manual != true))
                {
                    session.Connections.Stop(h.Id);
                    continue;
                }
                var agent = session.Agents.Get(h.EffectiveAgentId);
                string reason = session.Connections.Take(h.Id, h.EffectiveAgentId, now, h.WakeCooldownSec);
                if (reason != null && AgentConfig.Current.AutoStartHarness &&
                    WantsEvent(h, reason.Split(' ')[0]) && (h.WakeWhileListening || !(agent?.ActiveStreams > 0)))
                {
                    RequestWake(session, h, reason, false);
                    continue;
                }
                int retry = session.Connections.Poll(h.Id, agent?.IsOnline == true, now,
                    AgentConfig.Current.AutoStartHarness && h.Reconnect);
                if (retry < 0)
                    AgentLog.Warn("Harness [" + h.Id + "] connection not confirmed, retries stopped.");
                if (retry <= 0 || !AgentConfig.Current.AutoStartHarness || request == null || request.AgentId != h.EffectiveAgentId) continue;
                EmitWake(session, h, request, retry);
            }
        }

        private static readonly ConcurrentDictionary<string, byte> Launching = new ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase);
        private static void StartDesktop(ColonySession session, HarnessConfig cfg, HarnessConnections.Wake request = null)
        {
            string appKey = cfg.Kind.Trim() + ":" + (cfg.ExecutablePath ?? "").Trim();
            if (!cfg.Enabled || !Launching.TryAdd(appKey, 0)) return;
            Task.Run(() =>
            {
                try
                {
                    var wake = session?.Connections.Current(cfg.Id);
                    if (session != null && (wake == null || wake != request || wake.Delivered || wake.AgentId != cfg.EffectiveAgentId ||
                        (!wake.Manual && !AgentConfig.Current.AutoStartHarness))) return;
                    if (cfg.Enabled && session?.Lifetime.IsCancellationRequested != true) SyncDesktopAppHarness(session, cfg);
                }
                catch (Exception e)
                {
                    AgentLog.Warn("Harness sync failed [" + cfg.Id + "]: " + e.Message);
                    RecordStatus(cfg.Id, "同步失败: " + e.Message);
                }
                finally { Launching.TryRemove(appKey, out _); }
            });
        }

        private static void SyncDesktopAppHarness(ColonySession session, HarnessConfig cfg)
        {
            InstalledDesktopApp app = InstalledAppLocator.Resolve(cfg);
            if (!app.Installed)
            {
                RecordStatus(cfg.Id, "未找到有效的桌面程序，检查自定义路径或系统登记");
                return;
            }

            // The Codex bridge is triggered once by the scoped event, never a second time here.
            if (session?.Lifetime.IsCancellationRequested == true) return;
            bool? running = ProbeDesktop(app, out string exePath);
            if (!running.HasValue)
            {
                RecordStatus(cfg.Id, "无法核实桌面进程路径，已跳过重复启动");
                AgentLog.Warn("Harness [" + cfg.Kind + ":" + cfg.AgentId + "] cannot inspect desktop process, skipped launch.");
                return;
            }
            if (running.Value)
            {
                RecordStatus(cfg.Id, (cfg.DisplayName ?? cfg.Kind) + " 桌面进程运行中");
                AgentLog.Info("Harness [" + cfg.Kind + ":" + cfg.AgentId + "] desktop app already running.");
                return;
            }

            if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
            {
                RecordStatus(cfg.Id, "系统登记的可执行文件不存在");
                return;
            }

            if (!cfg.Enabled || session?.Lifetime.IsCancellationRequested == true) return;
            Process.Start(new ProcessStartInfo
            {
                FileName = exePath,
                UseShellExecute = true,
                WorkingDirectory = Path.GetDirectoryName(exePath) ?? "",
            });
            RecordStatus(cfg.Id, "已拉起 " + (cfg.DisplayName ?? cfg.Kind) + " 桌面版");
            AgentLog.Info("Harness [" + cfg.Kind + ":" + cfg.AgentId + "] launched desktop app: " + exePath);
        }

        public static HarnessSessionRecord GetSessionRecord(ColonySession session, string agentId)
        {
            OwnedSessions(session).TryGetValue(agentId, out var record);
            return record;
        }

        private static HarnessConfig FindOwner(string harnessId, string agentId)
        {
            if (string.IsNullOrWhiteSpace(harnessId) || string.IsNullOrWhiteSpace(agentId)) return null;
            var slots = AgentConfig.Current.Harnesses.FindAll(h => h != null &&
                string.Equals(h.Id, harnessId, StringComparison.OrdinalIgnoreCase));
            if (slots.Count != 1 || !slots[0].Supported ||
                !string.Equals(slots[0].EffectiveAgentId, agentId, StringComparison.OrdinalIgnoreCase)) return null;
            return slots[0];
        }

        private static Dictionary<string, HarnessSessionRecord> OwnedSessions(ColonySession session)
        {
            var owned = new Dictionary<string, HarnessSessionRecord>(StringComparer.OrdinalIgnoreCase);
            // A previous load may reuse the same colony's conversation only with a known owner.
            foreach (var pair in AgentConfig.GetHarnessSessions(session?.ColonyId))
            {
                var record = pair.Value;
                if (record != null && string.Equals(record.AgentId, pair.Key, StringComparison.OrdinalIgnoreCase) &&
                    FindOwner(record.HarnessId, pair.Key) != null) owned[pair.Key] = record;
            }
            return owned;
        }

        public static HarnessSessionRecord ReportExternalSession(ColonySession session, string agentId, string harnessId,
            string conversationId, string state, string reportedSessionId, string wakeId, bool isDshListener)
        {
            if (session == null || string.IsNullOrWhiteSpace(reportedSessionId) || reportedSessionId != session.SessionId ||
                string.IsNullOrWhiteSpace(conversationId) || string.IsNullOrWhiteSpace(wakeId)) return null;
            var slot = FindOwner(harnessId, agentId?.Trim());
            if (slot == null || !slot.Enabled) return null;
            string kind = slot.Kind.Trim().ToLowerInvariant();
            if (kind != "antigravity" && !(kind == "dsh" && isDshListener)) return null;
            return ReportSession(session, slot.EffectiveAgentId, slot.Id, conversationId.Trim(), state, wakeId);
        }

        public static HarnessSessionRecord ReportSession(ColonySession session, string agentId, string harnessId,
            string conversationId, string state, string wakeId = null)
        {
            if (session == null || session.Lifetime.IsCancellationRequested || session != RuntimeHost.ActiveColony ||
                string.IsNullOrWhiteSpace(conversationId) || string.IsNullOrWhiteSpace(agentId) ||
                string.IsNullOrWhiteSpace(harnessId)) return null;
            state = string.IsNullOrWhiteSpace(state) ? "running" : state.Trim();
            // Serialize receipts so a lost response can be acknowledged without rewriting the mapping.
            lock (session.Connections)
            {
                if (!string.IsNullOrEmpty(wakeId))
                {
                    var wake = session.Connections.Current(harnessId);
                    if (wake == null || wake.Id != wakeId || !string.Equals(wake.AgentId, agentId, StringComparison.OrdinalIgnoreCase))
                        return null;
                    if (wake.Delivered)
                    {
                        var existing = GetSessionRecord(session, agentId);
                        return existing?.SessionId == session.SessionId && existing.HarnessId == harnessId &&
                            existing.ConversationId == conversationId && existing.State == state ? existing : null;
                    }
                }
                var rec = new HarnessSessionRecord
                {
                    SessionId = session.SessionId, AgentId = agentId, HarnessId = harnessId,
                    ConversationId = conversationId, State = state,
                    UpdatedAt = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
                };
                if (!AgentConfig.TryStoreSession(session, rec)) return null;
                session.Connections.Acknowledge(harnessId, wakeId);
                RecordStatus(harnessId, rec.State == "running" ? "会话忙，未投递提醒" : "桌面回执 " + rec.State + "（未确认已读）");
                return rec;
            }
        }

        public static object BuildInstalledSnapshot(bool forceRefresh = false)
        {
            var snap = InstalledAppLocator.GetSnapshot(forceRefresh);
            var items = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            foreach (var kvp in snap)
            {
                InstalledDesktopApp app = kvp.Value;
                items[kvp.Key] = new
                {
                    kind = app.Kind,
                    installed = app.Installed,
                    displayName = app.DisplayName,
                    executablePath = app.ExecutablePath,
                    auxBinaryPath = app.AuxBinaryPath,
                    source = app.Source,
                    candidates = app.Candidates,
                };
            }
            return new { ok = true, updatedConfig = false, apps = items };
        }

        public static object RescanAndAutoFill()
        {
            return BuildInstalledSnapshot(forceRefresh: true);
        }

        public static object BuildDesiredSnapshot(ColonySession session, bool isDshListener)
        {
            var cfg = AgentConfig.Current;
            var harnessItems = new List<object>();
            foreach (HarnessConfig h in cfg.Harnesses)
            {
                if (h == null) continue;
                InstalledDesktopApp app = InstalledAppLocator.Resolve(h);
                var request = session?.Connections.Current(h.Id ?? "");
                bool pending = h.Supported && h.Enabled && request != null && request.AgentId == h.EffectiveAgentId &&
                    !request.Delivered && (request.Manual || cfg.AutoStartHarness);
                bool managed = IsIntegrationInstalled(h);
                harnessItems.Add(new
                {
                    id = h.Id,
                    kind = (h.Kind ?? "").Trim().ToLowerInvariant(),
                    // Old DSH plugins only inspect enabled. Give work to the current
                    // stream even if a leftover plugin connects before the new one.
                    configuredEnabled = h.Enabled,
                    enabled = h.Supported && h.Enabled && (isDshListener || !string.Equals(h.Kind?.Trim(), "dsh", StringComparison.OrdinalIgnoreCase)),
                    installed = app.Installed,
                    installSource = app.Source,
                    agentId = h.EffectiveAgentId,
                    wakeId = pending ? request.Id : "",
                    wakeReason = pending ? request.Reason : "",
                    wakeManual = pending && request.Manual,
                    wakeOnLoad = h.WakeOnLoad,
                    wakeOnChat = h.WakeOnChat,
                    wakeEvents = h.WakeEvents,
                    wakeWhileListening = h.WakeWhileListening,
                    notifyBusy = h.NotifyBusy,
                    allowNewSession = h.AllowNewSession,
                    retrySeconds = h.RetrySeconds,
                    reconnect = h.Reconnect,
                    wakeCooldownSec = h.WakeCooldownSec,
                    displayName = h.DisplayName,
                    processName = h.ProcessName,
                    executablePath = h.ExecutablePath,
                    resolvedPath = app.ExecutablePath,
                    auxBinaryPath = app.AuxBinaryPath,
                    mcpUrl = BuildMcpUrl(h.EffectiveAgentId),
                    integrationInstalled = managed,
                    integrationMode = managed ? "managed" : "manual",
                    managedConnection = managed ? ManagedConnection(h) : null,
                    processRunning = IsHarnessRunningCached(h),
                    connectionState = session?.Connections.State(h.Id ?? "", session.Agents.Get(h.EffectiveAgentId)?.IsOnline == true) ?? "idle",
                    lastMessage = GetStatusMessage(h.Id),
                });
            }

            return new
            {
                ok = true,
                testMode = AgentConfig.TestMode,
                autoStartHarness = cfg.AutoStartHarness,
                inGame = session != null,
                sessionId = session?.SessionId,
                port = AgentConfig.EffectivePort,
                colonyId = session?.ColonyId,
                colonyName = session?.ColonyName,
                harnesses = harnessItems,
                sessions = OwnedSessions(session),
            };
        }

    }
}
