using System;
using System.Globalization;
using System.IO;
using System.Text;
using HarmonyLib;
using RimAgent.Domain;
using RimAgent.Harness;
using RimAgent.Memory;
using RimAgent.Transport;
using RimWorld;
using UnityEngine;
using Verse;

namespace RimAgent.Core
{
    internal static class AgentLog
    {
        private static readonly object Sync = new object();
        private static string logPath;

        private static string PathFile
        {
            get
            {
                if (logPath == null) logPath = Path.Combine(AgentConfig.RootDir, "rimagent.log");
                return logPath;
            }
        }

        public static void Info(string msg)
        {
            Log.Message("[RimAgent] " + msg);
            Write("INFO", msg);
        }

        public static void Warn(string msg)
        {
            Log.Warning("[RimAgent] " + msg);
            Write("WARN", msg);
        }

        public static void Error(string msg)
        {
            Log.Error("[RimAgent] " + msg);
            Write("ERROR", msg);
        }

        private static void Write(string level, string msg)
        {
            try
            {
                lock (Sync)
                {
                    File.AppendAllText(PathFile,
                        DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture) + " [" + level + "] " + msg + "\n",
                        new UTF8Encoding(false));
                }
            }
            catch { }
        }
    }

    [StaticConstructorOnStartup]
    public static class Bootstrap
    {
        static Bootstrap()
        {
            try
            {
                MainThreadDispatcher.CaptureMainThread();
                AgentConfig.Initialize();

                if (AgentConfig.TestMode)
                {
                    Application.runInBackground = true;
                    try { Prefs.RunInBackground = true; } catch { }
                    AgentLog.Info("Test mode active (-rimagent-test): forced runInBackground=true");
                }

                var harmony = new Harmony("rimagent.core");
                harmony.PatchAll(typeof(Bootstrap).Assembly);

                CharacterModRegistry.InitializeFromDefs();
                AgentPawnStats.InitializeStatParts();

                RuntimeHost.StartServer();

                AgentLog.Info("v2.5.0 initialized on port " + AgentConfig.EffectivePort);
            }
            catch (Exception e)
            {
                AgentLog.Error("Bootstrap failed: " + e);
            }
        }
    }

    internal static class RuntimeHost
    {
        // FinalizeInit can run on Verse's loading thread. Never inspect maps there.
        // A completion callback can only mark its own load, even on same-save reload.
        private sealed class LoadCycle
        {
            public readonly Game Game;
            public volatile bool Finished;
            public volatile bool Disposed;
            public readonly StartupStep Bind = new StartupStep("Initialize colony");
            public readonly StartupStep Subscribers = new StartupStep("Attach SSE clients");
            public readonly StartupStep Stats = new StartupStep("Refresh pawn stats");
            public readonly StartupStep Notify = new StartupStep("Notify colony loaded");
            public readonly StartupStep Sync = new StartupStep("Start harnesses");
            public LoadCycle(Game game) => Game = game;
        }

        private static volatile LoadCycle pending;
        private static volatile LoadCycle activeLoad;
        private static long lastMonitorMs;
        private static volatile ColonySession active;
        public static HttpServer Server { get; private set; }
        public static ColonySession ActiveColony => active;

        public static void RegisterLoad(Game game)
        {
            var cycle = new LoadCycle(game);
            pending = cycle;
            LongEventHandler.ExecuteWhenFinished(() => cycle.Finished = true);
        }

        public static void RetireGame(Game game)
        {
            // Dispose may run off-thread. Cancellation and notifications are drained
            // on the next main-thread frame, even while a replacement save is loading.
            var current = activeLoad;
            var next = pending;
            if (current?.Game == game) current.Disposed = true;
            if (next?.Game == game) next.Disposed = true;
        }

        public static void StartServer()
        {
            if (Server != null) return;
            Server = new HttpServer(AgentConfig.EffectivePort);
            Server.OnEventBroadcast += CodexDesktopBridge.OnServerEvent;
            Server.Start();
        }

        private static void Unload()
        {
            ColonySession old = active;
            active = null;
            activeLoad = null;
            if (old == null) return;
            try { RimAgent.Actions.DebugActions.OnUnload(); }
            catch (Exception e) { AgentLog.Warn("Could not restore developer preferences: " + e); }
            try { old.End(); }
            catch (Exception e) { AgentLog.Warn("Session cancellation failed: " + e); }
            ChatRoomService.ResetForUnload();
            long seq = ColonySession.NextEventSeq();
            Server?.BroadcastEvent(new EventRecord
            {
                Seq = seq,
                Id = "ev-unload-" + seq.ToString(CultureInfo.InvariantCulture),
                Ts = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
                Tick = 0,
                ColonyId = old.ColonyId,
                SessionId = old.SessionId,
                Type = "colony_unloaded",
                Severity = "normal",
                Summary = "已退出殖民地「" + old.ColonyName + "」。",
            });
            AgentLog.Info("ColonySession unloaded: " + old.ColonyId);
        }

        private static void Bind(LoadCycle load)
        {
            string cid = ColonySession.ComputeColonyId();
            string cname = Faction.OfPlayer?.Name;
            var session = new ColonySession(cid, cname, load.Game);
            session.Agents.ApplyCharacterModDefaults(session);
            if (AgentConfig.TestMode && !CharacterModRegistry.HasAny && session.Agents.ListAll().Count == 0)
                session.Agents.GetOrCreate("default");

            session.OnEventEmitted += ev =>
            {
                if (ReferenceEquals(session, active)) Server?.BroadcastEvent(ev);
            };
            activeLoad = load;
            lastMonitorMs = Environment.TickCount64;
            active = session;
        }

        private static void ProcessLoad(LoadCycle load, long now)
        {
            if (!load.Bind.Complete && !load.Bind.TryRun(now, () => Bind(load))) return;
            ColonySession session = active;
            if (!load.Subscribers.Complete)
                load.Subscribers.TryRun(now, () => Server?.AttachSubscribers(session));
            // A health/stat cache refresh is optional. Retry it independently of the
            // one-time load notification and synchronization, even for a paused game.
            if (!load.Stats.Complete)
                load.Stats.TryRun(now, () => AgentPawnStats.ApplyRuntimeChanges(rescaleInjuries: false));

            if (!load.Notify.Complete && !load.Notify.TryRun(now, () =>
            {
                session.EmitEvent("colony_loaded", "normal",
                    "已进入殖民地「" + session.ColonyName + "」（colonyId=" + session.ColonyId + "）。",
                    null, new { colonyName = session.ColonyName, boundAgents = session.Agents.ListAll().Count });
                AgentLog.Info("ColonySession loaded: " + session.ColonyId + " (" + session.ColonyName + ") session=" + session.SessionId);
            })) return;

            if (!load.Sync.Complete)
                load.Sync.TryRun(now, () => HarnessManager.OnColonyLoaded(session));
        }

        public static void OnFrameUpdate()
        {
            if (AgentConfig.TestMode && !Application.runInBackground)
                Application.runInBackground = true;

            // Root.Update postfix also runs when Verse skipped its normal work because
            // another thread is loading a map. Playing alone is not a readiness signal.
            if (!MainThreadDispatcher.IsMainThread) return;
            if (activeLoad?.Disposed == true) Unload();
            if (LongEventHandler.AnyEventNowOrWaiting) return;

            LoadCycle load = pending;
            Game game = Current.Game;
            bool playing = game != null && Current.ProgramState == ProgramState.Playing;
            if (active != null && (!playing || active.GameRef != game || activeLoad != load))
                Unload();
            if (!playing)
            {
                if (game == null || Current.ProgramState == ProgramState.Entry) pending = null;
            }
            else if (load != null && !load.Disposed && load.Finished && ReferenceEquals(game, load.Game) && Find.CurrentMap != null)
            {
                long now = Environment.TickCount64;
                if (!load.Sync.Complete || !load.Stats.Complete || !load.Subscribers.Complete)
                    ProcessLoad(load, now);
                if (active != null && now - lastMonitorMs >= Math.Max(1, AgentConfig.Current.MonitorIntervalMs))
                {
                    lastMonitorMs = now;
                    HarnessManager.CheckConnections(active, now);
                    active.TickMonitoring();
                }
            }
            MainThreadDispatcher.Drain(32);
        }
    }

    [HarmonyPatch(typeof(Game), "FinalizeInit")]
    internal static class GameLoadHook
    {
        public static void Postfix(Game __instance) => RuntimeHost.RegisterLoad(__instance);
    }

    [HarmonyPatch(typeof(Game), "Dispose")]
    internal static class GameDisposeHook
    {
        public static void Prefix(Game __instance) => RuntimeHost.RetireGame(__instance);
    }

    // Hook Root.Update AND TickManagerUpdate so HTTP server & MainThreadDispatcher respond on Main Menu AND In-Game.
    [HarmonyPatch(typeof(Root), nameof(Root.Update))]
    public static class RootUpdateHook
    {
        public static void Postfix()
        {
            try { RuntimeHost.OnFrameUpdate(); }
            catch (Exception e) { AgentLog.Error("RootUpdateHook error: " + e); }
        }
    }

    [HarmonyPatch(typeof(TickManager), nameof(TickManager.TickManagerUpdate))]
    public static class TickFallbackHook
    {
        public static void Postfix()
        {
            if (!MainThreadDispatcher.IsMainThread || LongEventHandler.AnyEventNowOrWaiting ||
                RuntimeHost.ActiveColony?.GameRef != Current.Game) return;
            try { MainThreadDispatcher.Drain(32); }
            catch (Exception e) { AgentLog.Error("TickFallbackHook error: " + e); }
        }
    }
}
