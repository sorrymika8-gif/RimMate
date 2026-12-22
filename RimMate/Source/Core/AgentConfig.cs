using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using RimMate.Harness;
using Verse;

namespace RimMate.Core
{
    public sealed class AgentProfile
    {
        public string AgentId { get; set; } = "default";
        public string PawnThingId { get; set; } = "";
        public string FallbackName { get; set; } = "";
        public string DisplayName { get; set; } = "Agent";
        public string ChatColor { get; set; } = "#7DD3FC";
        public string CharacterId { get; set; } = "";
        public string PreferredRaceDefName { get; set; } = "";
        public bool UserBoundManually { get; set; } = false;
        public int IdleCooldownSec { get; set; } = 90;
        public int HeartbeatSec { get; set; } = 90;
    }

    public sealed class HarnessConfig
    {
        public string Id { get; set; } = "antigravity-main";
        public string Kind { get; set; } = "antigravity"; // "antigravity" | "dsh" | "codex"
        public bool Enabled { get; set; } = false;
        public string AgentId { get; set; } = "default";
        public string DisplayName { get; set; } = "Antigravity";
        public string ProcessName { get; set; } = "Antigravity";
        public string ExecutablePath { get; set; } = "";
        public bool WakeOnLoad { get; set; } = true;
        public bool WakeOnChat { get; set; } = true;
        public string WakeEvents { get; set; } = ""; // Additional event names, comma separated.
        public bool WakeWhileListening { get; set; }
        public bool NotifyBusy { get; set; }
        public int WakeCooldownSec { get; set; } = 3;
        public string RetrySeconds { get; set; } = "30,60,120";
        public bool Reconnect { get; set; }
        public bool PreferHttp { get; set; }
        public int ToolTimeoutSec { get; set; } = 360;
        [System.Text.Json.Serialization.JsonExtensionData]
        public Dictionary<string, System.Text.Json.JsonElement> Extra { get; set; }
        public bool AllowNewSession { get; set; } = true;
        [System.Text.Json.Serialization.JsonIgnore]
        public string EffectiveAgentId => string.IsNullOrWhiteSpace(AgentId) ? "default" : AgentId.Trim();
        [System.Text.Json.Serialization.JsonIgnore]
        public bool Supported => (Kind ?? "").Trim().ToLowerInvariant() is "antigravity" or "dsh" or "codex";
    }

    public sealed class HarnessSessionRecord
    {
        public string SessionId { get; set; } = "";
        public string AgentId { get; set; } = "";
        public string HarnessId { get; set; } = "";
        public string ConversationId { get; set; } = "";
        public string State { get; set; } = "unknown";
        public string UpdatedAt { get; set; } = "";
    }

    public sealed class ColonyConfigData
    {
        public string ColonyId { get; set; } = "";
        public string ColonyName { get; set; } = "";
        public List<AgentProfile> Agents { get; set; } = new List<AgentProfile>();
        // true = player save, false = automatic RimTalk roll. Only the source is
        // recorded here. RimTalk's Hediff_Persona owns the actual text.
        public Dictionary<string, bool> PersonaRollOverrides { get; set; } = new Dictionary<string, bool>();
        public Dictionary<string, HarnessSessionRecord> HarnessSessions { get; set; } = new Dictionary<string, HarnessSessionRecord>(StringComparer.OrdinalIgnoreCase);
    }

    public sealed class PawnMultiplierConfig
    {
        public bool Enabled { get; set; } = true;

        public float HealthScale { get; set; } = 30.0f;
        public float WorkSpeed { get; set; } = 1.0f;
        public float MoveSpeed { get; set; } = 1.0f;
        public float CarryingCapacity { get; set; } = 1.0f;
        public float ResearchSpeed { get; set; } = 1.0f;
        public float LearningSpeed { get; set; } = 1.0f;
        public float IncomingDamage { get; set; } = 1.0f;
        public float OutgoingDamage { get; set; } = 1.0f;
        public float? MeleeDamage { get; set; }
        public float? RangedDamage { get; set; }
        public float? MeleeSpeed { get; set; }
        public float? RangedSpeed { get; set; }
        public float? AimSpeed { get; set; }
        public float? Healing { get; set; }
        public float? Immunity { get; set; }
        public float AttackSpeed { get; set; } = 1.0f;
        public float HealingAndImmunity { get; set; } = 1.0f;

        public void Clamp()
        {
            HealthScale = ClampVal(HealthScale, 0.1f, 500f, 30.0f);
            WorkSpeed = ClampVal(WorkSpeed, 0.1f, 100f, 1.0f);
            MoveSpeed = ClampVal(MoveSpeed, 0.1f, 20f, 1.0f);
            CarryingCapacity = ClampVal(CarryingCapacity, 0.1f, 100f, 1.0f);
            ResearchSpeed = ClampVal(ResearchSpeed, 0.1f, 100f, 1.0f);
            LearningSpeed = ClampVal(LearningSpeed, 0.1f, 100f, 1.0f);
            IncomingDamage = ClampVal(IncomingDamage, 0.01f, 10f, 1.0f);
            OutgoingDamage = ClampVal(OutgoingDamage, 0.1f, 100f, 1.0f);
            float? Override(float? v, float max) => v.HasValue ? ClampVal(v.Value, 0.1f, max, 1f) : null;
            MeleeDamage = Override(MeleeDamage, 100f);
            RangedDamage = Override(RangedDamage, 100f);
            MeleeSpeed = Override(MeleeSpeed, 20f);
            RangedSpeed = Override(RangedSpeed, 20f);
            AimSpeed = Override(AimSpeed, 20f);
            Healing = Override(Healing, 100f);
            Immunity = Override(Immunity, 100f);
            AttackSpeed = ClampVal(AttackSpeed, 0.1f, 20f, 1.0f);
            HealingAndImmunity = ClampVal(HealingAndImmunity, 0.1f, 100f, 1.0f);
        }

        public void ResetToDefault()
        {
            Enabled = true;
            HealthScale = 30.0f;
            WorkSpeed = 1.0f;
            MoveSpeed = 1.0f;
            CarryingCapacity = 1.0f;
            ResearchSpeed = 1.0f;
            LearningSpeed = 1.0f;
            IncomingDamage = 1.0f;
            MeleeDamage = RangedDamage = MeleeSpeed = RangedSpeed = AimSpeed = Healing = Immunity = null;
            OutgoingDamage = 1.0f;
            AttackSpeed = 1.0f;
            HealingAndImmunity = 1.0f;
        }

        public void ResetToVanillaOneX()
        {
            Enabled = true;
            HealthScale = 1.0f;
            WorkSpeed = 1.0f;
            MoveSpeed = 1.0f;
            CarryingCapacity = 1.0f;
            ResearchSpeed = 1.0f;
            LearningSpeed = 1.0f;
            IncomingDamage = 1.0f;
            MeleeDamage = RangedDamage = MeleeSpeed = RangedSpeed = AimSpeed = Healing = Immunity = null;
            OutgoingDamage = 1.0f;
            AttackSpeed = 1.0f;
            HealingAndImmunity = 1.0f;
        }

        public void ApplyCompanionBoostPreset()
        {
            Enabled = true;
            HealthScale = 30.0f;
            WorkSpeed = 2.0f;
            MoveSpeed = 1.5f;
            CarryingCapacity = 2.0f;
            ResearchSpeed = 1.5f;
            LearningSpeed = 2.0f;
            IncomingDamage = 0.5f;
            MeleeDamage = RangedDamage = MeleeSpeed = RangedSpeed = AimSpeed = Healing = Immunity = null;
            OutgoingDamage = 1.5f;
            AttackSpeed = 1.3f;
            HealingAndImmunity = 2.0f;
        }

        private static float ClampVal(float v, float min, float max, float fallback)
        {
            if (float.IsNaN(v) || float.IsInfinity(v)) return fallback;
            if (v < min) return min;
            if (v > max) return max;
            return v;
        }
    }

    public sealed class RimMateConfigData
    {
        public int Port { get; set; } = 28080;
        public int EventBufferSize { get; set; } = 512;
        public int? WorkPriorityMax { get; set; }
        public int MonitorIntervalMs { get; set; } = 2000;
        public int IdleAfterSec { get; set; } = 25;
        public List<string> IdleJobs { get; set; } = new List<string> { "Wait_Wander", "GotoWander", "Wait" };
        public float InjuryThreshold { get; set; } = 0.75f;
        public float MoodThreshold { get; set; } = 0.25f;
        public float HungerThreshold { get; set; } = 0.15f;
        public Dictionary<string, string> LetterSeverities { get; set; } = new Dictionary<string, string>
        {
            ["ThreatBig"] = "urgent", ["ThreatSmall"] = "urgent", ["NegativeEvent"] = "high", ["Death"] = "high"
        };
        public string MemoryBranch { get; set; } = "";
        public bool RestoreLegacyClothTint { get; set; }
        public bool ForceWhiteCharacterTint { get; set; }
        public bool AutoBindCharacters { get; set; } = true;
        public bool AutoOpenChat { get; set; } = true;
        public bool AutoMarkRead { get; set; } = true;
        public bool AllowRimTalkReply { get; set; }
        public bool RimTalkWhenOffline { get; set; }
        public bool EmitColonistChat { get; set; }
        public int EventCooldownSec { get; set; } = 20;
        public bool EnableHeartbeat { get; set; } = true;
        public bool AutoStartHarness { get; set; } = true;
        public bool UnifyRimTalkUi { get; set; } = true;
        public bool ShowAgentRoomBubbles { get; set; } = false;
        public string LastChatRoom { get; set; } = "agents";
        public float ChatWindowX { get; set; } = -1f;
        public float ChatWindowY { get; set; } = -1f;
        public float ChatWindowW { get; set; } = 410f;
        public float ChatWindowH { get; set; } = 560f;
        public PawnMultiplierConfig PawnMultipliers { get; set; } = new PawnMultiplierConfig();
        public List<HarnessConfig> Harnesses { get; set; } = AgentConfig.CreateDefaultHarnesses();
        public Dictionary<string, ColonyConfigData> Colonies { get; set; } = new Dictionary<string, ColonyConfigData>(StringComparer.OrdinalIgnoreCase);
    }

    internal static class AgentConfig
    {
        private static readonly object Sync = new object();
        private static RimMateConfigData cached;

        public static bool TestMode { get; private set; }
        public static int EffectivePort { get; private set; } = 28080;
        public static string ModRootDir { get; set; } = "";

        public static string RootDir
        {
            get
            {
                string dir = Path.Combine(GenFilePaths.SaveDataFolderPath, "RimMate");
                Directory.CreateDirectory(dir);
                return dir;
            }
        }

        public static string ConfigPath => Path.Combine(RootDir, "config.json");

        public static void Initialize()
        {
            lock (Sync)
            {
                LoadInternal();

                TestMode = GenCommandLine.CommandLineArgPassed("rimmate-test");
                EffectivePort = cached.Port;

                if (GenCommandLine.TryGetCommandLineArg("rimmate-port", out string portStr) &&
                    int.TryParse(portStr, out int cliPort) && cliPort >= 1024 && cliPort <= 65535)
                {
                    EffectivePort = cliPort;
                }
                else if (TestMode)
                {
                    EffectivePort = 28081;
                }
            }
        }

        public static RimMateConfigData Current
        {
            get
            {
                lock (Sync)
                {
                    if (cached == null) LoadInternal();
                    return cached;
                }
            }
        }

        public static ColonyConfigData GetOrCreateColonyConfig(string colonyId, string colonyName)
        {
            lock (Sync)
            {
                if (cached == null) LoadInternal();
                if (!cached.Colonies.TryGetValue(colonyId, out ColonyConfigData col) || col == null)
                {
                    col = new ColonyConfigData
                    {
                        ColonyId = colonyId,
                        ColonyName = colonyName ?? "Colony",
                        Agents = new List<AgentProfile>(),
                    };
                    cached.Colonies[colonyId] = col;
                    SaveInternal();
                }
                else if (!string.IsNullOrWhiteSpace(colonyName) && col.ColonyName != colonyName)
                {
                    col.ColonyName = colonyName;
                    SaveInternal();
                }
                return col;
            }
        }

        // A recorded source survives changes to the game's language and template catalog.
        // Without a record only a recognized stock template is considered automatic.
        internal static bool UseCharacterDefault(string key, bool isRoll, bool savedByPlayer)
        {
            var session = RuntimeHost.ActiveColony;
            lock (Sync)
            {
                if (session == null || !ReferenceEquals(session, RuntimeHost.ActiveColony) ||
                    !Current.Colonies.TryGetValue(session.ColonyId, out var col)) return isRoll;
                var rolls = col.PersonaRollOverrides ??= new Dictionary<string, bool>();
                if (rolls.TryGetValue(key, out bool manual))
                {
                    if (!savedByPlayer || manual) return !manual;
                }
                else if (!savedByPlayer && !isRoll) return false;
                if (MainThreadDispatcher.IsMainThread)
                {
                    rolls[key] = savedByPlayer;
                    SaveInternal();
                }
                return !savedByPlayer;
            }
        }

        // Copy under the same lock used by SaveInternal. The HTTP serializer enumerates
        // this snapshot after the lock is released, while desktop bridges can still report.
        public static Dictionary<string, HarnessSessionRecord> GetHarnessSessions(string colonyId)
        {
            lock (Sync)
            {
                if (colonyId != null && Current.Colonies.TryGetValue(colonyId, out var cfg))
                    return new Dictionary<string, HarnessSessionRecord>(cfg.HarnessSessions, StringComparer.OrdinalIgnoreCase);
                return new Dictionary<string, HarnessSessionRecord>(StringComparer.OrdinalIgnoreCase);
            }
        }

        public static bool TryStoreSession(Domain.ColonySession session, HarnessSessionRecord record)
        {
            lock (Sync)
            {
                if (session.Lifetime.IsCancellationRequested || !ReferenceEquals(session, RuntimeHost.ActiveColony))
                    return false;
                GetOrCreateColonyConfig(session.ColonyId, session.ColonyName).HarnessSessions[record.AgentId] = record;
                SaveInternal();
                return true;
            }
        }

        public static void Save()
        {
            lock (Sync)
            {
                SaveInternal();
            }
        }

        public static bool ForgetHarnessSession(Domain.ColonySession session, HarnessConfig slot)
        {
            lock (Sync)
            {
                if (session == null || session.Lifetime.IsCancellationRequested ||
                    !ReferenceEquals(session, RuntimeHost.ActiveColony) ||
                    !Current.Colonies.TryGetValue(session.ColonyId, out var col) ||
                    !col.HarnessSessions.TryGetValue(slot.EffectiveAgentId, out var rec) ||
                    !string.Equals(rec?.HarnessId, slot.Id, StringComparison.OrdinalIgnoreCase)) return false;
                col.HarnessSessions[slot.EffectiveAgentId] = new HarnessSessionRecord
                {
                    HarnessId = slot.Id, AgentId = slot.EffectiveAgentId, State = "new_requested", SessionId = session.SessionId
                };
                SaveInternal();
                return true;
            }
        }

        private static void LoadInternal()
        {
            if (!File.Exists(ConfigPath) && !GenCommandLine.CommandLineArgPassed("rimmate-test"))
            {
                try
                {
                    var imported = LegacyDataMigration.Run(GenFilePaths.SaveDataFolderPath, apply: true,
                        mergeExisting: false, restoreAppearance: false, repairs: null);
                    if (imported.Length > 0)
                        Log.Message("[RimMate] Imported legacy data from RimAgent. Original files preserved. " +
                            "Reconfigure desktop integrations in RimMate settings.");
                }
                catch (Exception e)
                {
                    Log.Warning("[RimMate] Legacy import skipped. Original files preserved: " + e.Message);
                }
            }
            try
            {
                if (File.Exists(ConfigPath))
                {
                    string raw = File.ReadAllText(ConfigPath, Encoding.UTF8);
                    cached = JsonCodec.Deserialize<RimMateConfigData>(raw)
                        ?? throw new InvalidDataException("Empty RimMate config");
                }
            }
            catch (Exception e)
            {
                // Never replace a player's unreadable settings with generated defaults.
                string backup = ConfigPath + ".invalid-" + Guid.NewGuid().ToString("N");
                File.Copy(ConfigPath, backup);
                Log.Warning("[RimMate] Could not load config.json. Preserved in " + backup + ": " + e.Message);
            }

            if (cached == null)
            {
                cached = new RimMateConfigData();
                SaveInternal();
            }
            if (cached.Colonies == null)
                cached.Colonies = new Dictionary<string, ColonyConfigData>(StringComparer.OrdinalIgnoreCase);
            if (cached.PawnMultipliers == null)
                cached.PawnMultipliers = new PawnMultiplierConfig();
            cached.PawnMultipliers.Clamp();
            foreach (ColonyConfigData col in cached.Colonies.Values)
            {
                if (col == null) continue;
                col.Agents ??= new List<AgentProfile>();
                var normalized = new Dictionary<string, HarnessSessionRecord>(StringComparer.OrdinalIgnoreCase);
                if (col.HarnessSessions != null)
                    foreach (var pair in col.HarnessSessions) normalized[pair.Key] = pair.Value;
                col.HarnessSessions = normalized;
            }
            // A saved empty list means that the player removed every slot.
            cached.Harnesses ??= new List<HarnessConfig>();

            if (cached.Port < 1024 || cached.Port > 65535)
                cached.Port = 28080;
        }

        public static HarnessConfig CreateDefaultAntigravityHarness(string id = "antigravity-main", string agentId = "default", string displayName = "Antigravity", bool enabled = false)
        {
            return new HarnessConfig
            {
                Id = id,
                Kind = "antigravity",
                Enabled = enabled,
                AgentId = agentId,
                DisplayName = displayName,
                ProcessName = "Antigravity",
                ExecutablePath = "",
            };
        }

        public static HarnessConfig CreateDefaultDshHarness(string id = "dsh-main", string agentId = "deepseek", string displayName = "DeepSeek Harness", bool enabled = false)
        {
            return new HarnessConfig
            {
                Id = id,
                Kind = "dsh",
                Enabled = enabled,
                AgentId = agentId,
                DisplayName = displayName,
                ProcessName = "DeepSeek Harness",
                ExecutablePath = "",
            };
        }

        public static HarnessConfig CreateDefaultCodexHarness(string id = "codex-main", string agentId = "gpt", string displayName = "Codex", bool enabled = false)
        {
            return new HarnessConfig
            {
                Id = id,
                Kind = "codex",
                Enabled = enabled,
                AgentId = agentId,
                DisplayName = displayName,
                ProcessName = "Codex",
                ExecutablePath = "",
            };
        }

        public static List<HarnessConfig> CreateDefaultHarnesses()
        {
            return new List<HarnessConfig>
            {
                CreateDefaultAntigravityHarness(enabled: false),
                CreateDefaultDshHarness(),
                CreateDefaultCodexHarness(),
            };
        }

        private static void SaveInternal()
        {
            try
            {
                string json = JsonCodec.Serialize(cached, pretty: true);
                string temp = ConfigPath + ".tmp";
                File.WriteAllText(temp, json, new UTF8Encoding(false));
                File.Move(temp, ConfigPath, overwrite: true);
            }
            catch (Exception e)
            {
                Log.Warning("[RimMate] Failed to save config.json: " + e.Message);
            }
        }
    }
}
