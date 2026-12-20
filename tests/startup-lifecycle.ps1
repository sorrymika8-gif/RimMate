#requires -Version 7.4
# Run in a fresh pwsh. Compile the production load hook, RuntimeHost and StartupStep
# against deterministic substitutes. No game DLLs, HTTP sockets, file writes or desktop clients.
$ErrorActionPreference = 'Stop'
$core = Join-Path $PSScriptRoot '..\RimAgent\Source\Core'
$bootstrap = Get-Content -LiteralPath (Join-Path $core 'Bootstrap.cs') -Raw
$step = Get-Content -LiteralPath (Join-Path $core 'StartupStep.cs') -Raw
$begin = $bootstrap.IndexOf('internal static class RuntimeHost')
$end = $bootstrap.IndexOf('[HarmonyPatch(typeof(Root)')
if ($begin -lt 0 -or $end -le $begin) { throw 'RuntimeHost or GameLoadHook source boundary changed' }
$runtime = $bootstrap.Substring($begin, $end - $begin)
$imports = $bootstrap.Substring(0, $bootstrap.IndexOf('namespace RimAgent.Core'))

$doubles = @'
using System.Collections.Generic;
using System.Threading;
using RimAgent.Core;
namespace HarmonyLib {
    public sealed class HarmonyPatch : Attribute { public HarmonyPatch(Type target, string method) {} }
}
namespace UnityEngine { public static class Application { public static bool runInBackground; } }
namespace RimAgent.Actions {
    public static class DebugActions {
        public static int Cleanups;
        public static void OnUnload() => Cleanups++;
    }
}
namespace RimWorld {
    public class Faction { public static Faction OfPlayer = new Faction(); public string Name = "Test"; }
}
namespace Verse {
    public enum ProgramState { Entry, Playing }
    public class Game {}
    public static class Current { public static Game Game; public static ProgramState ProgramState; }
    public static class Find {
        public static object Map;
        public static int Reads;
        public static object CurrentMap { get { Reads++; return Map; } }
    }
    public static class LongEventHandler {
        public static bool AnyEventNowOrWaiting;
        public static Action Callback;
        public static void ExecuteWhenFinished(Action action) => Callback = action;
    }
}
namespace RimAgent.Memory {
    public class ChatRecord {}
    public class EventRecord {
        public long Seq, Tick;
        public string Id, Ts, ColonyId, SessionId, Type, Severity, Summary;
    }
}
namespace RimAgent.Core {
    // Shadow the real clock so all backoff assertions run without timers or game ticks.
    internal static class Environment { public static long TickCount64; }
    public static class MainThreadDispatcher {
        public static bool IsMainThread = true;
        public static int Drains;
        public static void Drain(int limit) => Drains++;
    }
    public static class AgentLog {
        public static List<string> Warnings = new List<string>();
        public static void Info(string msg) {}
        public static void Warn(string msg) => Warnings.Add(msg);
    }
    public static class AgentConfig { public static Settings Current = new Settings(); public class Settings { public int MonitorIntervalMs = 2000; } public static bool TestMode; public static int EffectivePort => 0; }
    public static class CharacterModRegistry { public static bool HasAny => true; }
    public static class AgentPawnStats {
        public static void ApplyRuntimeChanges(bool rescaleInjuries) => Probe.Hit("stats");
    }
    public static class Probe {
        public static Dictionary<string, int> Failures = new Dictionary<string, int>();
        static Dictionary<string, int> calls = new Dictionary<string, int>();
        public static int Calls(string name) => calls.GetValueOrDefault(name);
        public static void Hit(string name) {
            calls[name] = Calls(name) + 1;
            if (Failures.GetValueOrDefault(name) > 0) {
                Failures[name]--;
                throw new NullReferenceException("Injected " + name);
            }
        }
    }
}
namespace RimAgent.Domain {
    public static class ChatRoomService {
        public const string RoomAgents = "agents", RoomColony = "colony";
        public static void ResetForUnload() {}
        public static ChatRecord PostPlayerMessage(ColonySession col, string room, string text,
            List<string> mentions, bool fromRimTalk, bool parseMentions, bool requestReply) => new ChatRecord();
    }
    public class ColonySession {
        internal static long NextEventSeq() => 1;
        public static string ComputeColonyId() { Probe.Hit("identify"); return "same-colony"; }
        public readonly string ColonyId, ColonyName, SessionId = Guid.NewGuid().ToString("N");
        public readonly Game GameRef;
        public ColonySession(string id, string name, Game game) { ColonyId = id; ColonyName = name; GameRef = game; }
        public ColonySession Agents => this;
        public void ApplyCharacterModDefaults(ColonySession s) => Probe.Hit("bind");
        public void GetOrCreate(string id) {}
        public List<string> ListAll() => new List<string>();
        public void TickMonitoring() {}
        public event Action<EventRecord> OnEventEmitted;
        public void EmitEvent(string type, string severity = "", string summary = "", string agentId = null, object data = null) {
            Probe.Hit(type);
            OnEventEmitted?.Invoke(new EventRecord { Type = type, ColonyId = ColonyId, SessionId = SessionId });
        }
        readonly CancellationTokenSource lifetime = new CancellationTokenSource();
        public CancellationToken Lifetime => lifetime.Token;
        public int Ends;
        public void End() { Ends++; lifetime.Cancel(); }
    }
}
namespace RimAgent.Harness {
    public static class CodexDesktopBridge { public static void OnServerEvent(EventRecord ev) {} }
    public static class HarnessManager {
        public static void OnColonyLoaded(ColonySession session) {
            Probe.Hit("start");
            session.EmitEvent("harness_sync");
        }
        public static void CheckConnections(ColonySession session, long now) => Probe.Hit("poll");
    }
}
namespace RimAgent.Transport {
    public class HttpServer {
        public HttpServer(int port) {}
        public void Start() {}
        public event Action<EventRecord> OnEventBroadcast;
        public List<EventRecord> Events = new List<EventRecord>();
        public void AttachSubscribers(ColonySession session) => Probe.Hit("attach");
        public void BroadcastEvent(EventRecord ev) { Events.Add(ev); OnEventBroadcast?.Invoke(ev); }
    }
}
'@

$checks = @'
namespace RimAgent.Core {
    public static class LifecycleTests {
        static ColonySession Active => RuntimeHost.ActiveColony;
        static List<EventRecord> Events => RuntimeHost.Server.Events;
        static void Check(bool ok, string why) {
            if (!ok) throw new Exception(why + " | warnings: " + string.Join(" | ", AgentLog.Warnings));
        }
        static void Frame(long advance = 0) {
            Environment.TickCount64 += advance;
            RuntimeHost.OnFrameUpdate();
        }
        static Action Register(Game game) {
            Current.Game = game;
            Current.ProgramState = ProgramState.Playing;
            MainThreadDispatcher.IsMainThread = false;
            GameLoadHook.Postfix(game);
            MainThreadDispatcher.IsMainThread = true;
            return LongEventHandler.Callback;
        }
        static void ExpectEvents(ColonySession session, params string[] types) {
            var actual = Events.FindAll(e => e.SessionId == session.SessionId).ConvertAll(e => e.Type);
            Check(string.Join(",", actual) == string.Join(",", types), "Unexpected events: " + string.Join(",", actual));
        }
        static void ExpectEnded(ColonySession session) {
            Check(RimAgent.Actions.DebugActions.Cleanups > 0, "Unload must restore debug preferences");
            RimAgent.Actions.DebugActions.Cleanups--;
            Check(session.Ends == 1 && session.Lifetime.IsCancellationRequested, "Unload must cancel exactly once");
            session.EmitEvent("late_event");
            ExpectEvents(session, "colony_loaded", "harness_sync", "colony_unloaded");
        }
        public static void Run() {
            RuntimeHost.StartServer();
            Find.Map = new object();
            Current.Game = new Game();
            Current.ProgramState = ProgramState.Playing;
            Frame(); // Playing, but FinalizeInit has not run.
            int drains = MainThreadDispatcher.Drains;
            LongEventHandler.AnyEventNowOrWaiting = true;
            Action obsolete = Register(Current.Game);
            Action finish = Register(new Game());
            obsolete();
            Frame();
            Check(MainThreadDispatcher.Drains == drains, "Dispatched work during asynchronous loading");
            LongEventHandler.AnyEventNowOrWaiting = false;
            Frame(); // A stale callback must not ready the second cycle.
            LongEventHandler.AnyEventNowOrWaiting = true;
            finish();
            Frame(); // More long events are pending, even though the callback ran.
            LongEventHandler.AnyEventNowOrWaiting = false;
            MainThreadDispatcher.IsMainThread = false;
            Frame();
            MainThreadDispatcher.IsMainThread = true;
            Check(Find.Reads == 0 && Probe.Calls("identify") == 0 && Active == null, "Early game/map access");
            Find.Map = null;
            Frame();
            Check(Active == null && Events.Count == 0, "Activated before the map became available");

            Find.Map = new object();
            Probe.Failures["stats"] = 2;
            Frame();
            var first = Active;
            Check(first?.GameRef == Current.Game, "Delayed callback did not activate the current game");
            ExpectEvents(first, "colony_loaded", "harness_sync");
            Frame(999);
            Check(Probe.Calls("stats") == 1, "Stats retried too early");
            Frame(1);
            Frame(1999);
            Check(Probe.Calls("stats") == 2, "Missing retry or incorrect backoff");
            Frame(1);
            Frame(5000);
            Check(Probe.Calls("stats") == 3 && Probe.Calls("poll") > 0, "Stats or monitoring did not recover");
            Check(Active == first && Probe.Calls("bind") == 1, "Stats failure recreated the session");
            ExpectEvents(first, "colony_loaded", "harness_sync");

            // Reload the same colony. Fail one step at a time before it commits.
            Action reload = Register(new Game());
            Frame();
            ExpectEnded(first);
            Check(Active == null, "Old session survived a reload");
            finish();
            Frame();
            Check(Active == null, "A stale callback resumed an unloaded session");
            reload();
            Probe.Failures["bind"] = Probe.Failures["colony_loaded"] = Probe.Failures["start"] = 1;
            Frame();
            Frame(999);
            Check(Active == null && Probe.Calls("bind") == 2, "Failed bind was published or retried too early");
            Frame(1);
            var second = Active;
            Check(second != null && second.SessionId != first.SessionId && second.ColonyId == first.ColonyId,
                "Same-save reload needs a fresh session");
            ExpectEvents(second);
            Frame(1000);
            ExpectEvents(second, "colony_loaded");
            Frame(1000);
            Frame(60000);
            Check(Active == second && Probe.Calls("bind") == 3 && Probe.Calls("stats") == 4,
                "Notification or harness failure repeated completed steps");
            ExpectEvents(second, "colony_loaded", "harness_sync");

            // Even a repeated FinalizeInit on the same Game reference is a distinct load.
            Register(Current.Game)();
            Probe.Failures["attach"] = 1;
            Frame();
            var third = Active;
            Check(third != null && third != second, "Subscriber failure suppressed or reused the session");
            ExpectEnded(second);
            ExpectEvents(third, "colony_loaded", "harness_sync");
            Frame(5000);
            Check(Active == third && Probe.Calls("bind") == 4, "Subscriber failure replaced an active session");
            Check(Probe.Calls("attach") == 4, "Failed subscriber attachment was not retried independently");
            ExpectEvents(third, "colony_loaded", "harness_sync");

            // A finished callback for a different Game cannot activate a new map.
            Action abandoned = Register(new Game());
            var abandonedGame = Current.Game;
            Current.Game = new Game();
            int reads = Find.Reads;
            abandoned();
            Frame();
            Check(Active == null && Find.Reads == reads, "An obsolete game activated an unrelated world");
            Current.Game = abandonedGame;
            abandoned = Register(abandonedGame);
            Current.ProgramState = ProgramState.Entry;
            Frame();
            abandoned();
            Current.ProgramState = ProgramState.Playing;
            Frame();
            Check(Active == null, "A callback revived an abandoned load after returning to the menu");
            Current.Game = null;
            Frame();
            ExpectEnded(third);
            Check(Events.Count == 9, "Unexpected broadcasts outside the active session");
        }
    }
}
'@

$source = $imports + $doubles + "`nnamespace RimAgent.Core {`n" + $runtime + "`n}`n" +
    $step.Substring($step.IndexOf('namespace RimAgent.Core')) + "`n" + $checks
Add-Type -TypeDefinition $source -Language CSharp
[RimAgent.Core.LifecycleTests]::Run()
Write-Output '[PASS] RuntimeHost load gates, retries, same-save reload, event ordering and cancellation'
