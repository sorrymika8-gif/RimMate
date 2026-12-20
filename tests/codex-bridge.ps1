#requires -Version 7.4
# Run in a fresh pwsh. Compile just the bridge against an in-memory fake stdio child.
# No project build, desktop processes, real CODEX_HOME, game files or network calls.
$ErrorActionPreference = 'Stop'
$source = Join-Path $PSScriptRoot '..\RimAgent\Source'
$bridge = Get-Content -Raw (Join-Path $source 'Harness\CodexDesktopBridge.cs')
$codec = Get-Content -Raw (Join-Path $source 'Core\JsonCodec.cs')
$http = Get-Content -Raw (Join-Path $source 'Transport\HttpServer.cs')
$filter = $http.Substring($http.IndexOf('public static bool ShouldDeliver('))
$filter = $filter.Substring(0, $filter.IndexOf('private static bool ShouldDeliver('))
$stubs = @'
namespace RimAgent.Memory {
    public class EventRecord {
        public string Type, SessionId, ExcludeAgentId, AgentId;
        public List<string> TargetAgentIds; public object Data;
    }
}
namespace RimAgent.Core {
    public class HarnessConfig { public bool Enabled = true, AllowNewSession = true; public string EffectiveAgentId => AgentId; public string Kind = "codex", Id = "main", AgentId = "gpt"; }
    public class HarnessSessionRecord { public string HarnessId = "main", ConversationId, State; }
    public class AgentConfig {
        public static string RootDir;
        public static bool TestMode;
        public bool AutoStartHarness = true;
        public static int EffectivePort = 28080;
        public static AgentConfig Current = new AgentConfig();
        public HarnessConfig[] Harnesses = { new HarnessConfig() };
    }
    public static class RuntimeHost { public static ColonySession ActiveColony; }
    public static class AgentLog {
        public static ConcurrentQueue<string> Errors = new ConcurrentQueue<string>();
        public static void Warn(string line) => Errors.Enqueue(line);
        public static void Info(string line) { }
    }
}
namespace RimAgent.Domain {
    public class AgentClient { public int ActiveStreams; public DateTime LastSeenUtc; }
    public class ColonySession {
        public string SessionId = Guid.NewGuid().ToString("N"), ColonyId = "same-colony", ColonyName = "Test";
        public CancellationTokenSource End = new CancellationTokenSource();
        public CancellationToken Lifetime => End.Token;
        public ColonySession Agents => this;
        public ColonySession Connections => this;
        public Harness.HarnessConnections.Wake Request = new Harness.HarnessConnections.Wake();
        public Harness.HarnessConnections.Wake Current(string id) => Request;
        public AgentClient Agent = new AgentClient();
        public AgentClient Get(string id) => Agent;
    }
}
namespace RimAgent.Harness {
    public class HarnessConnections {
        public class Wake { public string Id = "1", AgentId = "gpt", Reason = "load"; public bool Manual; }
    }
    public class InstalledDesktopApp { public bool Installed = true; public string AuxBinaryPath = typeof(object).Assembly.Location; }
    public static class InstalledAppLocator { public static InstalledDesktopApp Resolve(HarnessConfig slot) => new InstalledDesktopApp(); }
    public static class HarnessManager {
        public static void ObserveEvent(ColonySession session, EventRecord ev) {}
        public static void RecordStatus(string id, string message) {}
        public static ConcurrentQueue<string> Reports = new ConcurrentQueue<string>();
        public static HarnessSessionRecord Record;
        public static HarnessSessionRecord GetSessionRecord(ColonySession s, string id) => Record;
        public static HarnessSessionRecord ReportSession(ColonySession s, string id, string slot, string thread, string state, string wakeId = null) {
            if (Process.Scenario == "stale-report") return null;
            Record = new HarnessSessionRecord { ConversationId = thread, State = state };
            Reports.Enqueue(s.SessionId + ":" + thread + ":" + state);
            return Record;
        }
    }

    // This local type shadows System.Diagnostics.Process inside the bridge namespace.
    public class Process : IDisposable {
        public static volatile string Scenario;
        public const string Existing = "00000000-0000-4000-a000-000000000001";
        public const string NewThread = "00000000-0000-4000-a000-000000000002";
        public static int Starts, Live, Queues, Turns, Forks, ReadCalls, Cli, Resumes, Wakes, Lists;
        public static string WakeUri, LastText, ProjectId;
        bool creator;
        public static ConcurrentDictionary<string, JsonElement> ServerResponses = new();
        public static int HostChanges;
        readonly BlockingCollection<string> replies = new BlockingCollection<string>();
        int exited;
        public static Process Start(ProcessStartInfo info) {
            if (info.FileName.StartsWith("codex://")) {
                if (!info.UseShellExecute || info.WindowStyle != ProcessWindowStyle.Hidden || Live != 0)
                    Interlocked.Increment(ref HostChanges);
                WakeUri = info.FileName;
                Interlocked.Increment(ref Wakes);
                if (Scenario == "no-protocol") throw new IOException("missing protocol");
                return null;
            }
            if (info.ArgumentList.Count > 0) {
                if (info.ArgumentList[0] == "app") { Interlocked.Increment(ref HostChanges); return null; }
                Interlocked.Increment(ref Cli);
                return new Process { exited = 1 };
            }
            if (info.Arguments != "app-server --stdio") Interlocked.Increment(ref HostChanges);
            Interlocked.Increment(ref Starts);
            Interlocked.Increment(ref Live);
            return new Process();
        }
        public bool HasExited => exited != 0;
        public int ExitCode => 0;
        public void BeginOutputReadLine() { }
        public void BeginErrorReadLine() { }
        public Task WaitForExitAsync(CancellationToken token) => Task.CompletedTask;
        public Process StandardInput => this;
        public Process StandardOutput => this;
        public TextReader StandardError => TextReader.Null;
        public void Close() => Kill();
        public bool WaitForExit(int timeout) => HasExited;
        public string NewLine { get; set; }
        public void Flush() { }
        public string ReadLine() => replies.TryTake(out string line, Timeout.Infinite) ? line : null;
        public void Kill() {
            if (Interlocked.Exchange(ref exited, 1) == 0) {
                Interlocked.Decrement(ref Live);
                replies.CompleteAdding();
            }
        }
        public void Dispose() => Kill();
        public void WriteLine(string line) {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            if (!root.TryGetProperty("id", out var id)) return;
            if (!root.TryGetProperty("method", out _)) {
                ServerResponses[id.GetString()] = root.Clone();
                return;
            }
            object result = new {};
            string rejection = null;
            switch (root.GetProperty("method").GetString()) {
                case "project/list":
                    bool next = root.GetProperty("params").TryGetProperty("cursor", out var cursor) && cursor.GetString() == "next";
                    result = new {
                        data = new[] { new { id = next ? "owned" : "other", roots = new[] { new {
                            path = next ? Path.Combine(AgentConfig.RootDir, "codex-workspace") : AgentConfig.RootDir
                        } } } },
                        nextCursor = Scenario == "linked" && !next ? "next" : ""
                    };
                    break;
                case "project/create":
                case "thread/name/set": Interlocked.Increment(ref HostChanges); break;
                case "thread/metadata/update":
                    ProjectId = root.GetProperty("params").GetProperty("projectId").GetString();
                    Interlocked.Increment(ref HostChanges);
                    break;
                case "initialize":
                    foreach (string method in new[] {"item/commandExecution/requestApproval", "item/fileChange/requestApproval",
                        "item/permissions/requestApproval", "mcpServer/elicitation/request", "item/tool/requestUserInput", "unknownApproval"})
                        replies.Add(JsonCodec.Serialize(new { id = method, method, @params = new {
                            permissions = new { network = new { enabled = true } }, questions = new[] { new { id = "q" } }
                        } }));
                    break;
                case "thread/list":
                    Interlocked.Increment(ref Lists);
                    result = new { data = new [] { new { id = Existing, cwd = AgentConfig.RootDir,
                        name = "RimAgent · Test (gpt)" } } };
                    break;
                case "thread/read":
                    Interlocked.Increment(ref ReadCalls);
                    if (Scenario == "stall") return;
                    if (Scenario == "reject") rejection = "temporarily unavailable";
                    var read = root.GetProperty("params");
                    if (read.GetProperty("includeTurns").GetBoolean()) Interlocked.Increment(ref HostChanges);
                    result = new { thread = new {
                        id = Scenario == "wrong" ? NewThread : read.GetProperty("threadId").GetString(),
                        preview = Scenario == "foreign" ? "【RimAgent 自动接入】（colonyId=other，agentId=gpt）" : "",
                        path = Scenario == "archived" ? "home/archived_sessions/old.jsonl" : "home/sessions/thread.jsonl"
                    } };
                    break;
                case "thread/start":
                    creator = true;
                    Interlocked.Increment(ref Forks);
                    if (root.GetProperty("params").GetProperty("cwd").GetString() != Path.Combine(AgentConfig.RootDir, "codex-workspace"))
                        Interlocked.Increment(ref HostChanges);
                    result = new { thread = new { id = NewThread } };
                    break;
                case "thread/resume": Interlocked.Increment(ref Resumes); break;
                case "thread/queue/list":
                    if (Scenario == "queue-error") rejection = "temporary queue failure";
                    if (Scenario == "replaced") RuntimeHost.ActiveColony.Request = new HarnessConnections.Wake { Id = "new" };
                    string target = Scenario == "foreign-queue" ? "other" : "same-colony";
                    result = new { data = new [] { new {
                        clientUserMessageId = Scenario == "pending" || Scenario == "foreign-queue" ? "rimagent-1" : "player",
                        input = new [] { new { text = "【RimAgent 存档续接】（colonyId=" + target + "，agentId=gpt）" } }
                    } } };
                    break;
                case "thread/queue/add":
                    if (creator || Live != 1 || HarnessManager.Record?.ConversationId != root.GetProperty("params").GetProperty("threadId").GetString())
                        Interlocked.Increment(ref HostChanges);
                    LastText = root.GetProperty("params").GetProperty("input")[0].GetProperty("text").GetString();
                    Interlocked.Increment(ref Queues);
                    if (Scenario == "lost-ack") { Kill(); return; }
                    if (Scenario == "refuse") rejection = "method not found";
                    break;
                case "turn/start": Interlocked.Increment(ref Turns); break;
            }
            replies.Add(rejection == null ? JsonCodec.Serialize(new { id, result }) :
                JsonCodec.Serialize(new { id, error = new { message = rejection } }));
        }
    }

    public static class BridgeTest {
        static ColonySession session => RuntimeHost.ActiveColony;
        static void Check(bool valid, string why) {
            if (!valid) throw new Exception(why + " | " + string.Join(", ", AgentLog.Errors));
        }
        static void Wait(Func<bool> ready, string why) => Check(SpinWait.SpinUntil(ready, 4000), why);
        static void Send(string kind, string to = null, string sid = null) =>
            CodexDesktopBridge.OnServerEvent(new EventRecord { Type = kind, SessionId = sid ?? session.SessionId,
                Data = kind == "harness_retry" && to == null ? null : new { harnessId = "main", wakeId = session.Request.Id },
                TargetAgentIds = to == null ? null : new List<string> { to } });
        static void Load(string scenario) {
            session?.End.Cancel();
            Process.Scenario = scenario;
            HarnessManager.Record = new HarnessSessionRecord { ConversationId = Process.Existing };
            RuntimeHost.ActiveColony = new ColonySession();
        }
        static void ExpireCooldown() {
            var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static;
            var slots = (System.Collections.IDictionary)typeof(CodexDesktopBridge).GetField("Slots", flags).GetValue(null);
            object state = slots[session.SessionId + ":gpt"];
            var busy = state.GetType().GetField("InFlight");
            Wait(() => (int)busy.GetValue(state) == 0, "operation not finished");

        }
        public static void Run(string root) {
            AgentConfig.RootDir = root;
            try {
                var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static;
                foreach (string method in new[] { "BuildBootstrapPrompt", "BuildResumePrompt" }) {
                    var slot = new HarnessConfig { AgentId = "custom" };
                    var prompt = (string)typeof(CodexDesktopBridge).GetMethod(method, flags).Invoke(null,
                        new object[] { "home", "c", slot, "load" });
                    Check(prompt.Contains("rimagent_get_colony(agentId=\"custom\")") && prompt.Contains("myAgent.systemPrompt") &&
                        prompt.Contains("persona_changed"), method + " did not direct the agent to its current pawn");
                }
                Load("queued");
                AgentConfig.TestMode = true;
                Send("harness_sync");
                Send("player_chat", "gpt");
                AgentConfig.TestMode = false;
                Send("colony_loaded");
                Send("harness_sync", "another");
                Send("harness_retry");
                Send("harness_retry", "another");
                Send("player_chat", "another");
                Send("harness_sync", null, "stale");
                Thread.Sleep(100);
                Check(Process.Starts == 0, "unexpected trigger");
                for (int i = 0; i < 10; i++) Send("harness_sync");
                Wait(() => HarnessManager.Reports.Count == 1, "missing queue receipt");
                Wait(() => Process.Wakes == 1, "desktop wake missing");
                Check(Process.WakeUri == "codex://threads/wake/" + Process.Existing && Process.LastText.Contains("存档续接"),
                    "wrong desktop thread or prompt");
                var answers = Process.ServerResponses;
                Check(answers.Count == 6, "unanswered server requests");
                foreach (var name in new[] {"item/commandExecution/requestApproval", "item/fileChange/requestApproval"})
                    Check(answers[name].GetProperty("result").GetProperty("decision").GetString() == "decline", "granted " + name);
                Check(!answers["item/permissions/requestApproval"].GetProperty("result").GetProperty("permissions").EnumerateObject().Any(),
                    "unexpected permission grant");
                Check(answers["mcpServer/elicitation/request"].GetProperty("result").GetProperty("action").GetString() == "decline", "elicitation accepted");
                Check(!answers["item/tool/requestUserInput"].GetProperty("result").GetProperty("answers").EnumerateObject().Any(),
                    "user choice fabricated");
                Check(answers["unknownApproval"].TryGetProperty("error", out _), "unknown approval accepted");
                Check(AgentLog.Errors.IsEmpty, "unexpected bridge error");
                ExpireCooldown();
                Send("harness_retry", "gpt");
                Send("player_chat", "gpt");
                Thread.Sleep(100);
                Check(Process.Starts == 1 && Process.Queues == 1 && Process.Live == 0 &&
                    HarnessManager.Reports.TryPeek(out var queued) && queued == session.SessionId + ":" + Process.Existing + ":queued",
                    "queued status overwritten or duplicate sent");

                Load("reject");
                Send("harness_sync");
                Wait(() => AgentLog.Errors.Count == 1, "missing thread read failure");
                ExpireCooldown();
                Process.Scenario = "queue-error";
                Send("harness_retry", "gpt");
                Wait(() => AgentLog.Errors.Count == 2, "missing queue failure");
                ExpireCooldown();
                Process.Scenario = "queued";
                Send("harness_retry", "gpt");
                Wait(() => Process.Wakes == 2, "explicit rejection not retried");
                Check(Process.Live == 0 && Process.Queues == 2, "queued thread still owned by helper");

                int calls = Process.ReadCalls;
                Load("stall");
                Send("harness_sync");
                Wait(() => Process.ReadCalls > calls, "stalled RPC not reached");
                Load("pending");
                Check(Process.Live == 0, "old worker survived reload");
                Send("harness_sync", "gpt");
                Wait(() => Process.Wakes == 3, "chat could not wake reloaded session");
                Check(Process.Live == 0 && Process.Queues == 2, "old load leaked worker or duplicate");

                Load("lost-ack");
                Send("harness_sync");
                Wait(() => AgentLog.Errors.Count == 3 && Process.Queues == 3, "lost response not detected");
                ExpireCooldown();
                Send("harness_retry", "gpt");
                Thread.Sleep(100);
                Check(Process.HostChanges == 0, "changed desktop projects, existing thread metadata or approval settings");
                Check(Process.Forks == 0 && Process.Cli == 0 && Process.Queues == 3 && HarnessManager.Reports.Count == 3,
                    "unconfirmed send replayed, false positive, or duplicate thread created");

                foreach (var scenario in new[] { "foreign", "foreign-queue", "archived", "wrong", "invalid" }) {
                    int errors = AgentLog.Errors.Count;
                    Load(scenario);
                    if (scenario == "invalid") HarnessManager.Record.ConversationId = "bad/../uri?query=true";
                    Send("harness_sync");
                    Wait(() => AgentLog.Errors.Count == errors + 1, "failed to refuse " + scenario);
                }
                Check(Process.Queues == 3 && Process.Wakes == 3 && Process.Live == 0, "failed to isolate conversations");

                Load("no-protocol");
                Send("harness_sync");
                Wait(() => AgentLog.Errors.Count == 9, "wake failure not reported");
                ExpireCooldown();
                Process.Scenario = "pending";
                Send("harness_retry", "gpt");
                Wait(() => Process.Wakes == 5, "did not re-wake pending queue");
                Check(Process.Queues == 4, "repeated prompt on wake retry");

                calls = Process.ReadCalls;
                Load("stall");
                Send("harness_sync");
                Wait(() => Process.ReadCalls > calls, "slot stop fixture not started");
                var slotConfig = AgentConfig.Current.Harnesses[0];
                slotConfig.Enabled = false;
                CodexDesktopBridge.StopSlot(slotConfig);
                Check(Process.Live == 0, "disabled slot retained a process");
                slotConfig.Enabled = true;

                Load("new");
                HarnessManager.Record = null;
                Send("harness_sync");
                Wait(() => Process.Wakes == 6, "missing new thread wake");
                Check(Process.WakeUri == "codex://threads/wake/" + Process.NewThread && Process.LastText.Contains("自动接入"),
                    "new save adopted a namesake");
                Check(Process.Forks == 1 && Process.Queues == 5 && Process.Live == 0 && Process.HostChanges == 1,
                    "creator was reused, misplaced, leaked or not named exactly once");
                ExpireCooldown();
                session.Request = new HarnessConnections.Wake { Id = "2", Reason = "player_chat #2", Manual = true };
                Process.Scenario = "pending";
                Send("harness_sync", "gpt");
                Wait(() => Process.Wakes == 7, "stale pending item suppressed a new wake");
                Check(Process.Queues == 6 && Process.LastText.Contains("player_chat #2"), "new wake was lost");

                Load("refuse");
                int before = AgentLog.Errors.Count;
                Send("harness_sync");
                Wait(() => AgentLog.Errors.Count > before, "queue rejection not reported");
                ExpireCooldown();
                Check(Process.Cli == 0 && Process.Wakes == 7 && Process.Queues == 7, "queue rejection caused another delivery");

                Load("linked");
                HarnessManager.Record = null;
                Send("harness_sync");
                Wait(() => Process.Wakes == 8, "dedicated project missing");
                Check(Process.ProjectId == "owned" && Process.HostChanges == 3, "wrong project or modified sidebar");

                Load("replaced");
                calls = Process.ReadCalls;
                Send("harness_sync");
                Wait(() => Process.ReadCalls > calls, "superseded wake not exercised");
                ExpireCooldown();
                Check(Process.Queues == 8 && Process.Wakes == 8, "superseded wake sent");

                Load("stale-report");
                Send("harness_sync");
                Wait(() => Process.Queues == 9, "stale receipt not exercised");
                ExpireCooldown();
                Check(Process.Wakes == 8, "refused receipt still woke desktop");
                Check(Process.Turns == 0 && Process.Resumes == 0 && Process.Lists == 0 && Process.Cli == 0,
                    "bridge attempted to resume, run a turn or search by title");
            }
            finally {
                session?.End.Cancel();
                CodexDesktopBridge.StopAll();
            }
        }
    }
}
'@
$all = "using System.Linq; using System.Text.Encodings.Web; using System.Text.Json.Serialization;" + $bridge + $codec.Substring($codec.IndexOf('namespace RimAgent.Core')) +
    "namespace RimAgent.Transport { public static class HttpServer { $filter } }" + $stubs
Add-Type -TypeDefinition $all
$oldHome = $env:CODEX_HOME
$tempRoot = [IO.Directory]::CreateTempSubdirectory('rimagent-test-').FullName
try {
    $env:CODEX_HOME = $tempRoot
    [RimAgent.Harness.BridgeTest]::Run($tempRoot)
    Write-Output 'PASS Codex bridge isolation, queue and wake, cancellation, missing protocol, retries and lost acknowledgements'
}
finally {
    $env:CODEX_HOME = $oldHome
    $workDir = Join-Path $tempRoot 'codex-workspace'
    if ([IO.Directory]::Exists($workDir)) { [IO.Directory]::Delete($workDir) }
    [IO.Directory]::Delete($tempRoot)
}
