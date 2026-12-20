#requires -Version 7.4
# Exercise actual slot selection, event policy and retry loop. No game, network,
# registry, player configuration, helper processes or desktop applications.
$ErrorActionPreference = 'Stop'
$source = Join-Path $PSScriptRoot '..\RimAgent\Source'
function Read-HarnessSourceRegion([string]$File, [string]$Start, [string]$End) {
    $raw = Get-Content -LiteralPath (Join-Path $source $File) -Raw
    $index = $raw.IndexOf($Start, [StringComparison]::Ordinal)
    if ($index -lt 0) { throw "Missing source boundary $Start" }
    $section = $raw.Substring($index)
    if ($End) { $section = $section.Substring(0, $section.IndexOf($End, [StringComparison]::Ordinal)) }
    return $section
}
$fixture = @"
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using System.Text.Encodings.Web;
using System.Text.Json.Serialization;
using RimAgent.Memory;
using RimAgent.Core;
using RimAgent.Domain;
using RimAgent.Harness;
$(Read-HarnessSourceRegion 'Harness/HarnessConnections.cs' 'namespace RimAgent.Harness')
$(Read-HarnessSourceRegion 'Core/JsonCodec.cs' 'namespace RimAgent.Core')
namespace RimAgent.Transport {
    static class HttpServer {
        $(Read-HarnessSourceRegion 'Transport/HttpServer.cs' 'public static bool ShouldDeliver' 'private static bool ShouldDeliver')
    }
}
namespace RimAgent.Core {
    $(Read-HarnessSourceRegion 'Core/AgentConfig.cs' 'public sealed class HarnessConfig' 'public sealed class ColonyConfigData')
    class AgentConfig {
        public static AgentConfig Current = new();
        public static HarnessSessionRecord Last;
        public static int Writes;
        public static Dictionary<string, HarnessSessionRecord> Records = new(StringComparer.OrdinalIgnoreCase);
        public static Dictionary<string, HarnessSessionRecord> GetHarnessSessions(string colony) => new(Records);
        public static bool TryStoreSession(ColonySession session, HarnessSessionRecord record) {
            if (RuntimeHost.ActiveColony != session) return false;
            Writes++;
            Last = Records[record.AgentId] = record;
            return true;
        }
        public static bool TestMode = false;
        public bool AutoStartHarness = false;
        public List<HarnessConfig> Harnesses = new();
    }
    static class RuntimeHost { public static ColonySession ActiveColony = new(); }
    static class AgentLog { public static void Warn(string message) {} }
}
namespace RimAgent.Memory {
    class EventRecord {
        public string Type, AgentId, ExcludeAgentId;
        public object Data;
        public long Seq;
        public List<string> TargetAgentIds;
    }
}
namespace RimAgent.Domain {
    class ColonySession {
        public string ColonyId = "home", ColonyName = "Test", SessionId = "load";
        public System.Threading.CancellationToken Lifetime => default;
        public HarnessConnections Connections = new();
        public List<EventRecord> Events = new();
        public ColonySession Agents => this;
        public ColonySession Get(string id) => this;
        public int ActiveStreams = 0;
        public bool IsOnline = true; // ordinary traffic by itself is not an active listener
        public void EmitEvent(string type, string severity, string summary, string agentId,
            object data, List<string> targetAgentIds) {
            Events.Add(new EventRecord { Type = type, AgentId = agentId, Data = data, TargetAgentIds = targetAgentIds });
        }
    }
}
namespace RimAgent.Harness {
    static class HarnessManager {
        public static List<string> Launches = new();
        static void StartDesktop(ColonySession session, HarnessConfig slot, HarnessConnections.Wake request = null) => Launches.Add(slot.Id);
        static void RecordStatus(string id, string status) {}
        $(Read-HarnessSourceRegion 'Harness/HarnessManager.cs' 'public static void OnColonyLoaded' 'private static readonly ConcurrentDictionary<string, byte> Launching')
        $(Read-HarnessSourceRegion 'Harness/HarnessManager.cs' 'public static HarnessSessionRecord GetSessionRecord' 'public static object BuildInstalledSnapshot')
    }
}
"@
$cases = @'
public static class WakeCases {
    public static void Run() {
        var s = RuntimeHost.ActiveColony;
        var config = AgentConfig.Current;
        var launch = HarnessManager.Launches;
        var first = new HarnessConfig { Id = "first", Kind = "dsh", AgentId = "a", Enabled = true };
        var second = new HarnessConfig { Id = "second", Kind = "Codex", AgentId = "b", Enabled = true, WakeOnLoad = false };
        config.Harnesses.AddRange(new[] { first, second, new HarnessConfig { Kind = "custom", Enabled = true } });
        long seq = 0;
        void Check(bool ok, string reason) { if (!ok) throw new Exception(reason); }
        void Event(string type, string target, string exclude = null) {
            HarnessManager.ObserveEvent(s, new EventRecord {
                Type = type, Seq = ++seq, ExcludeAgentId = exclude, TargetAgentIds = new List<string> { target },
                Data = new { room = "agents" }
            });
        }
        HarnessManager.OnColonyLoaded(s);
        Event("player_chat", "a");
        HarnessManager.CheckConnections(s, 10);
        Check(launch.Count == 0 && s.Events.Count == 0, "automatic wake while disabled");
        HarnessManager.SyncColonyHarnesses(s, harnessId: "missing");
        Check(launch.Count == 0, "bad id triggered a global wake");
        HarnessManager.SyncColonyHarnesses(s, harnessId: "second");
        Check(launch.Count == 1 && launch[0] == "second" && s.Connections.Current("second").Manual, "manual sync");
        config.AutoStartHarness = true;
        HarnessManager.OnColonyLoaded(s);
        Check(launch.Count == 2 && launch[1] == "first" && s.Events[1].TargetAgentIds[0] == "a", "per-slot load");
        first.WakeOnChat = false;
        Event("player_chat", "a");
        Event("agent_chat", "b");
        HarnessManager.CheckConnections(s, 2000);
        Check(launch.Count == 2, "disabled event leaked");
        second.WakeEvents = "agent_chat, threat_spotted";
        Event("agent_chat", "b", "b");
        HarnessManager.CheckConnections(s, 4000);
        Check(launch.Count == 2, "echo");
        Event("agent_chat", "b", "a");
        HarnessManager.CheckConnections(s, 6000);
        Check(launch.Count == 3 && s.Connections.Current("second").Reason.Contains("agents"), "target or room lost");
        Event("threat_spotted", "b");
        HarnessManager.CheckConnections(s, 8000);
        Check(launch.Count == 3, "cooldown");
        HarnessManager.CheckConnections(s, 10000);
        Check(launch.Count == 4, "new event dropped");
        s.ActiveStreams = 1;
        Event("player_chat", "b");
        HarnessManager.CheckConnections(s, 14000);
        Check(launch.Count == 4, "already listening");
        second.WakeWhileListening = true;
        Event("player_chat", "b");
        HarnessManager.CheckConnections(s, 18000);
        Check(launch.Count == 5, "explicit listening choice ignored");
        AgentConfig.TestMode = true;
        HarnessManager.SyncColonyHarnesses(s);
        Check(launch.Count == 5 && s.Events.Count == 7, "test mode launched a real app or lost dry-run events");

        AgentConfig.TestMode = false;
        var record = new HarnessSessionRecord { SessionId = "old", AgentId = "a", HarnessId = "", ConversationId = "old-thread" };
        AgentConfig.Records["a"] = record;
        Check(HarnessManager.GetSessionRecord(s, "a") == null, "old thread without owner");
        record.HarnessId = "missing";
        Check(HarnessManager.GetSessionRecord(s, "a") == null, "removed owner exposed");
        record.HarnessId = "second";
        Check(HarnessManager.GetSessionRecord(s, "a") == null, "wrong slot exposed");
        record.HarnessId = "first";
        record.AgentId = "b";
        Check(HarnessManager.GetSessionRecord(s, "a") == null, "wrong agent exposed");
        record.AgentId = "a";
        Check(HarnessManager.GetSessionRecord(s, "a") == record, "legitimate reload lost");
        string wake = s.Connections.Current(first.Id).Id;
        HarnessSessionRecord Report(string load = "load", string slot = "first", string agent = "a",
            string thread = "thread", bool listener = true, string wakeId = null) =>
            HarnessManager.ReportExternalSession(s, agent, slot, thread, "running", load, wakeId ?? wake, listener);
        Check(Report(load: null) == null && Report(load: "") == null && Report(load: "old") == null, "missing or old load");
        Check(Report(slot: "") == null && Report(slot: "unknown") == null && Report(thread: " ") == null, "invalid slot or thread");
        Check(Report(agent: "") == null && Report(agent: "b") == null, "missing or wrong agent");
        Check(Report(listener: false) == null, "non-owner DSH listener");
        Check(Report(wakeId: "") == null && Report(wakeId: "old") == null, "unverified active wake");
        first.Enabled = false;
        Check(Report() == null, "disabled slot");
        first.Enabled = true;
        config.Harnesses.Add(first);
        Check(Report() == null, "ambiguous slot");
        config.Harnesses.RemoveAt(config.Harnesses.Count - 1);
        Check(AgentConfig.Last == null && !s.Connections.Current(first.Id).Delivered, "invalid receipt updated mapping");
        Check(Report(slot: "FIRST", agent: "A")?.HarnessId == "first" && AgentConfig.Last.AgentId == "a" &&
            s.Connections.Current(first.Id).Delivered, "valid owner receipt");
        Check(Report() == AgentConfig.Last && AgentConfig.Writes == 1, "lost acknowledgement rewrote mapping");
        Check(Report(thread: "other") == null && Report(listener: false) == null && AgentConfig.Writes == 1,
            "delivered wake used to change session or bypass ownership");
        Check(Report(slot: "second", agent: "b", wakeId: s.Connections.Current("second").Id) == null,
            "external client claimed native Codex thread");
        s.Connections.Stop(first.Id);
        Check(Report() == null && Report(wakeId: "") == null, "receipt without a pending wake");
        first.Kind = "antigravity";
        HarnessManager.SyncColonyHarnesses(s, harnessId: first.Id);
        string newWake = s.Connections.Current(first.Id).Id;
        System.Threading.Tasks.Parallel.For(0, 8, _ =>
            Check(Report(listener: false, wakeId: newWake)?.State == "running", "valid Antigravity receipt"));
        Check(AgentConfig.Writes == 2, "concurrent copies rewrote the receipt");
        Check(HarnessManager.ReportSession(s, "b", "second", "native", "created")?.SessionId == s.SessionId,
            "in-process thread creation lost");
        second.Enabled = false;
        s.IsOnline = false;
        int priorLaunches = launch.Count, priorEvents = s.Events.Count;
        HarnessManager.CheckConnections(s, Environment.TickCount64 + 40000);
        Check(s.Events.Count == priorEvents + 1 && s.Events[^1].Type == "harness_retry" && launch.Count == priorLaunches,
            "retry relaunched a desktop that already acknowledged the wake");
    }
}
'@
Add-Type -TypeDefinition ($fixture + [Environment]::NewLine + $cases)
[WakeCases]::Run()
Write-Output '[PASS] Scoped wake policy, delivery, listener options, cooldown, dry runs and receipt ownership'
