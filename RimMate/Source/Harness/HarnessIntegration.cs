using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using RimMate.Core;

namespace RimMate.Harness
{
    internal static partial class HarnessManager
    {
        private const string ManagedTomlBegin = "# rimmate-managed-begin";
        private const string ManagedTomlEnd = "# rimmate-managed-end";
        private static string AntigravityBridgeDir => Path.Combine(AntigravityPluginDir, "bin");
        private static string SharedMcpBridgeDir => Path.Combine(AgentConfig.RootDir, "mcp-bridge");
        private static string CodexSkillDir => Path.Combine(CodexHomeDir, "skills", "rimworld-play");
        private static string CodexSkillMarkerPath => Path.Combine(CodexSkillDir, ".rimmate-managed");
        private static string CodexSkillPath => Path.Combine(CodexSkillDir, "SKILL.md");

        public static string CompanionDir
        {
            get
            {
                if (string.IsNullOrWhiteSpace(AgentConfig.ModRootDir))
                    throw new IOException("无法确定当前 RimMate 安装目录");
                return Path.Combine(AgentConfig.ModRootDir, "Companion");
            }
        }

        // Only called by the two explicit buttons. Never write on start, reload, retry or slot edits.
        public static bool InstallLocalIntegration(HarnessConfig cfg, out string detail)
        {
            if (AgentConfig.TestMode || cfg == null) { detail = "当前无法配置桌面接入"; return false; }
            string kind = (cfg.Kind ?? "").Trim().ToLowerInvariant();
            var app = InstalledAppLocator.Resolve(cfg);
            if (!app.Installed) { detail = "未检测到所选桌面应用"; return false; }
            if (kind is "dsh" or "codex" && (cfg.ToolTimeoutSec < 1 || cfg.ToolTimeoutSec > int.MaxValue / 1000))
            {
                detail = "工具超时应为 1 至 2147483 秒";
                return false;
            }
            if ((cfg.AgentId ?? "").IndexOfAny(new[] { '\r', '\n', '\0' }) >= 0)
            {
                detail = "Agent ID 不能含有换行符或空字符";
                return false;
            }
            try
            {
                switch (kind)
                {
                    case "antigravity": return InstallAntigravityDesktopPlugin(cfg, app, out detail);
                    case "dsh": return InstallDshDesktopOverlay(cfg, out detail);
                    case "codex": return InstallCodexDesktopIntegration(cfg, out detail);
                    default: detail = "不支持该桌面应用"; return false;
                }
            }
            catch (Exception e)
            {
                detail = "配置 RimMate 接入失败：" + e.Message;
                AgentLog.Warn(detail);
                return false;
            }
        }

        // One desktop registration can serve several slots. Do not silently repoint it.
        public static bool DisableSlot(HarnessConfig slot, out string detail)
        {
            if (AgentConfig.TestMode || slot == null) { detail = "当前无法移除桌面接入"; return false; }
            if (AgentConfig.Current.Harnesses.Exists(h => h != null && !ReferenceEquals(h, slot) && h.Enabled &&
                string.Equals(h.Kind, slot.Kind, StringComparison.OrdinalIgnoreCase)))
            {
                detail = "其他已启用槽位正在共用此接入。请先取消勾选同一应用的其他槽位。";
                return false;
            }
            try
            {
                switch ((slot.Kind ?? "").Trim().ToLowerInvariant())
                {
                    case "antigravity":
                        if (!IsManagedAntigravityPlugin()) { detail = "未找到 RimMate 托管的插件，保留现有文件"; return false; }
                        CheckAntigravityFiles();
                        DeleteAntigravityPluginDirBestEffort();
                        break;
                    case "dsh":
                        if (!File.Exists(DshHomePatchPath)) { detail = "未找到 RimMate 托管的 DSH 接入"; return false; }
                        CheckDshPatch(File.ReadAllText(DshHomePatchPath, Encoding.UTF8));
                        File.Delete(DshHomePatchPath);
                        CleanupSharedBridgeIfUnused();
                        break;
                    case "codex":
                        bool removed = RemoveManagedCodexBlock(CodexConfigPath);
                        bool skill = RemoveManagedCodexSkill();
                        if (!removed && !skill) { detail = "未找到可移除的 RimMate 托管接入，保留现有配置"; return false; }
                        CodexDesktopBridge.StopAll();
                        CleanupSharedBridgeIfUnused();
                        break;
                    default: detail = "不支持该桌面应用"; return false;
                }
                detail = "已移除 RimMate 接入，保留桌面应用和会话";
                return true;
            }
            catch (Exception e)
            {
                detail = "移除 RimMate 接入失败：" + e.Message;
                AgentLog.Warn(detail);
                return false;
            }
        }

        private static string Digest(string content)
        {
            using var sha = SHA256.Create();
            return Convert.ToHexString(sha.ComputeHash(Encoding.UTF8.GetBytes(content)));
        }

        // Reject a linked target or a concurrent edit by the desktop app.
        private static void ReplaceText(string path, string previous, string next)
        {
            // Windows PowerShell 5.1 needs a BOM to recognize UTF-8 in the companion script.
            bool script = path.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase);
            if (previous == next && !script) return;
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string tmp = path + ".rimmate-" + Guid.NewGuid().ToString("N");
            try
            {
                bool bom = false;
                if (previous != null)
                {
                    using var input = File.OpenRead(path);
                    int first = input.ReadByte();
                    if (first == 0xff || first == 0xfe)
                        throw new IOException("文件编码不是 UTF-8，已保留原配置");
                    bom = first == 0xef && input.ReadByte() == 0xbb && input.ReadByte() == 0xbf;
                    if (previous == next && bom) return;
                }
                File.WriteAllText(tmp, next, new UTF8Encoding(bom || script));
                if (previous == null) File.Move(tmp, path);
                else
                {
                    if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0 ||
                        File.ReadAllText(path, new UTF8Encoding(false, true)) != previous)
                        throw new IOException("配置已被其他程序修改或为链接，已停止写入");
                    File.Replace(tmp, path, null);
                }
            }
            finally { if (File.Exists(tmp)) File.Delete(tmp); }
        }

        private static string ComputeShortSha256(string filePath)
        {
            using (var sha = SHA256.Create())
            using (var fs = File.OpenRead(filePath))
            {
                byte[] hash = sha.ComputeHash(fs);
                var sb = new StringBuilder(8);
                for (int i = 0; i < 4 && i < hash.Length; i++)
                    sb.Append(hash[i].ToString("x2", CultureInfo.InvariantCulture));
                return sb.ToString();
            }
        }

        private static string StageMcpBridgeExecutable(string targetDir, IntegrationFiles files = null)
        {
            string src = Path.Combine(CompanionDir, "RimMateMcp.exe");
            if (!File.Exists(src)) return "";
            try
            {
                string rev = ComputeShortSha256(src);
                string path = Path.Combine(targetDir, "RimMateMcp-" + rev + ".exe");
                if (files == null) Directory.CreateDirectory(targetDir);
                else files.EnsureDirectory(targetDir);
                if (!File.Exists(path))
                {
                    File.Copy(src, path, overwrite: false);
                    files?.TrackNewBridge(path);
                }
                return ComputeShortSha256(path) == rev ? path : "";
            }
            catch (Exception e)
            {
                AgentLog.Warn("Cannot stage MCP bridge, using local HTTP: " + e.Message);
                return "";
            }
        }

        private static void DeleteIfEmpty(string path)
        {
            if (Directory.Exists(path) && Directory.GetFileSystemEntries(path).Length == 0)
                Directory.Delete(path, recursive: false);
        }

        private static void DeleteAntigravityPluginDirBestEffort()
        {
            if (!IsManagedAntigravityPlugin()) return;
            // Never recurse through a desktop user's directory. Leave unrelated
            // additions and locked bridge copies alone.
            string sidecars = Path.Combine(AntigravityPluginDir, "sidecars");
            string sidecar = Path.Combine(sidecars, "auto-connect");
            File.Delete(Path.Combine(AntigravityPluginDir, "plugin.json"));
            File.Delete(Path.Combine(AntigravityPluginDir, "mcp_config.json"));
            foreach (string name in new[] { "sidecar.json", "auto-connect.ps1" })
                File.Delete(Path.Combine(sidecar, name));
            DeleteIfEmpty(sidecar);
            DeleteIfEmpty(sidecars);
            if (Directory.Exists(AntigravityBridgeDir))
            {
                foreach (string f in Directory.GetFiles(AntigravityBridgeDir, "RimMateMcp-*.exe"))
                {
                    if (!IsStagedBridge(f)) continue;
                    try { File.Delete(f); } catch { }
                }
                DeleteIfEmpty(AntigravityBridgeDir);
            }
            if (Directory.Exists(AntigravityBridgeDir) && Array.Exists(Directory.GetFiles(AntigravityBridgeDir), IsStagedBridge))
                return; // A locked executable can be retried later with the ownership marker intact.
            File.Delete(AntigravityManagedMarkerPath);
            DeleteIfEmpty(AntigravityPluginDir);
        }

        private static bool IsStagedBridge(string path) =>
            Regex.IsMatch(Path.GetFileName(path), @"^RimMateMcp-[0-9a-f]{8}\.exe$", RegexOptions.IgnoreCase) &&
            string.Equals(Path.GetFileNameWithoutExtension(path), "RimMateMcp-" + ComputeShortSha256(path), StringComparison.OrdinalIgnoreCase);

        private static void CleanupSharedBridgeIfUnused()
        {
            try
            {
                if (!Directory.Exists(SharedMcpBridgeDir)) return;
                bool dshInstalled = File.Exists(DshHomePatchPath) && IsManagedYamlFile(DshHomePatchPath);
                bool codexInstalled = HasManagedCodexConfig(CodexConfigPath);
                if (dshInstalled || codexInstalled) return;

                foreach (string f in Directory.GetFiles(SharedMcpBridgeDir, "RimMateMcp-*.exe"))
                {
                    if (!IsStagedBridge(f)) continue;
                    try { File.Delete(f); } catch { }
                }
                if (Directory.GetFileSystemEntries(SharedMcpBridgeDir).Length == 0)
                    Directory.Delete(SharedMcpBridgeDir, recursive: false);
            }
            catch { }
        }

        private static readonly string[] PluginFiles = {
            "plugin.json", "mcp_config.json", "sidecars/auto-connect/auto-connect.ps1", "sidecars/auto-connect/sidecar.json"
        };

        private static void CheckAntigravityFiles()
        {
            if (File.Exists(AntigravityManagedMarkerPath))
            {
                using var marker = JsonCodec.ParseDoc(File.ReadAllText(AntigravityManagedMarkerPath, Encoding.UTF8));
                if (marker.RootElement.TryGetProperty("hashes", out var hashes))
                {
                    foreach (string name in PluginFiles)
                    {
                        string path = Path.Combine(AntigravityPluginDir, name);
                        if (File.Exists(path) && JsonCodec.GetStr(hashes, name) != Digest(File.ReadAllText(path, Encoding.UTF8)))
                            throw new IOException("Antigravity 插件文件已被修改，已保留 " + name);
                    }
                }
                else if (!marker.RootElement.TryGetProperty("modRootDir", out _))
                    throw new IOException("无法确认旧版插件来源，已保留原文件");
            }
        }

        private static bool InstallAntigravityDesktopPlugin(HarnessConfig cfg, InstalledDesktopApp app, out string detail)
        {
            if (Directory.Exists(AntigravityPluginDir) && !IsManagedAntigravityPlugin() &&
                Directory.GetFileSystemEntries(AntigravityPluginDir).Length != 0)
            {
                detail = "检测到非托管的 Antigravity 同名插件，已保留原目录";
                AgentLog.Warn("Refused to overwrite unmanaged Antigravity plugin.");
                return false;
            }
            if (!File.Exists(Path.Combine(CompanionDir, "auto-connect.ps1")))
            {
                detail = "缺少 Companion/auto-connect.ps1，无法配置接入";
                return false;
            }
            string agentId = cfg.EffectiveAgentId;
            string sidecarDir = Path.Combine(AntigravityPluginDir, "sidecars", "auto-connect");
            CheckAntigravityFiles();
            using var files = new IntegrationFiles();
            bool migrated = ArchiveLegacyAntigravity(files);
            files.EnsureDirectory(sidecarDir);
            string stagedBridgeExe = cfg.PreferHttp ? null : StageMcpBridgeExecutable(AntigravityBridgeDir, files);
            bool anyChanged = false;

            string pj = JsonCodec.Serialize(new
            {
                name = "rimmate",
                displayName = "RimMate",
                version = "2.5.0",
                description = "Always-online native Stdio MCP bridge + PowerShell sidecar for RimMate RimWorld mod (zero node.exe).",
            }, pretty: true);
            anyChanged |= files.Write(Path.Combine(AntigravityPluginDir, "plugin.json"), pj);

            object rimmateServerCfg = !string.IsNullOrEmpty(stagedBridgeExe)
                ? (object)new
                {
                    command = stagedBridgeExe,
                    args = new[]
                    {
                        "--url", BuildBaseUrl(),
                        "--agent-id", agentId,
                    },
                }
                : new
                {
                    url = BuildMcpUrl(agentId),
                };

            string mcpJson = JsonCodec.Serialize(new
            {
                mcpServers = new Dictionary<string, object>
                {
                    ["rimmate"] = rimmateServerCfg,
                },
            }, pretty: true);
            anyChanged |= files.Write(Path.Combine(AntigravityPluginDir, "mcp_config.json"), mcpJson);

            string srcAutoPs1 = Path.Combine(CompanionDir, "auto-connect.ps1");
            if (File.Exists(srcAutoPs1))
            {
                string localSidecarScript = Path.Combine(sidecarDir, "auto-connect.ps1");
                anyChanged |= files.Write(localSidecarScript, File.ReadAllText(srcAutoPs1, Encoding.UTF8));
                string psExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System) ?? @"C:\Windows\System32",
                    @"WindowsPowerShell\v1.0\powershell.exe");
                if (!File.Exists(psExe)) psExe = "powershell.exe";

                string sidecarJson = JsonCodec.Serialize(new
                {
                    display_name = "RimMate Auto-Connect",
                    description = "Connects RimMate saves to Antigravity Desktop conversations (zero node.exe).",
                    command = psExe,
                    args = new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", localSidecarScript },
                    env = new Dictionary<string, string>
                    {
                        ["RIMMATE_URL"] = BuildBaseUrl(),
                        ["RIMMATE_LANG_SERVER"] = app.AuxBinaryPath ?? "",
                    },
                    restart_policy = "always",
                }, pretty: true);
                anyChanged |= files.Write(Path.Combine(sidecarDir, "sidecar.json"), sidecarJson);
            }

            var hashes = new Dictionary<string, string>();
            foreach (string name in PluginFiles)
                hashes[name] = Digest(File.ReadAllText(Path.Combine(AntigravityPluginDir, name), Encoding.UTF8));
            anyChanged |= files.Write(AntigravityManagedMarkerPath, JsonCodec.Serialize(new
            {
                managedBy = "rimmate.core",
                managedPluginDir = AntigravityPluginDir,
                hashes,
            }, pretty: true));
            files.Commit();

            detail = !string.IsNullOrEmpty(stagedBridgeExe)
                ? "已写入 Antigravity 桌面版常驻 MCP 桥接插件（零 Node.js + 原生 Sidecar）"
                : "已写入 Antigravity 桌面版直连插件（Streamable HTTP MCP + 原生 Sidecar）";
            detail += TransportDetail(cfg, stagedBridgeExe);
            if (migrated) detail += "，已迁移旧版插件，请重启 Antigravity";
            if (anyChanged)
                AgentLog.Info("Installed/updated Antigravity plugin (bridge=" + (!string.IsNullOrEmpty(stagedBridgeExe) ? Path.GetFileName(stagedBridgeExe) : "http") + ") -> " + AntigravityPluginDir);
            return true;
        }

        private static void CheckDshPatch(string yaml)
        {
            int line = yaml.IndexOf('\n');
            if (line >= 0)
            {
                string head = yaml.Substring(0, line).TrimEnd('\r');
                string body = yaml.Substring(line + 1);
                if (head == ManagedYamlHeader + " sha256=" + Digest(body)) return;
                // Earlier builds emitted two Cordis entries and no digest. Reject extra entries or trailing edits.
                if (head.StartsWith(ManagedYamlHeader + " (auto-cleaned when RimMate is disabled; bridge=", StringComparison.Ordinal) &&
                    body.StartsWith("- insert:\n    - id: mcp-rimmate\n", StringComparison.Ordinal) &&
                    body.EndsWith("        workspaceTitle: 'RimMate'\n", StringComparison.Ordinal) &&
                    Regex.Matches(body, @"(?m)^    - id: ").Count == 2 && Regex.Matches(body, @"(?m)^- ").Count == 1)
                    return;
            }
            throw new IOException("DSH 的 cordis.patch.yml 为手写配置或已被修改，已保留原文件");
        }

        private static bool InstallDshDesktopOverlay(HarnessConfig cfg, out string detail)
        {
            string agentId = cfg.EffectiveAgentId;
            Directory.CreateDirectory(DshHomeDir);
            string previous = File.Exists(DshHomePatchPath) ? File.ReadAllText(DshHomePatchPath, Encoding.UTF8) : null;
            bool migrated = IsLegacyDshPatch(previous);
            if (previous != null && !migrated) CheckDshPatch(previous);

            string dshWorkDir = Path.Combine(AgentConfig.RootDir, "dsh-workspace");
            Directory.CreateDirectory(dshWorkDir);

            string srcDshBridge = Path.Combine(CompanionDir, "dsh-autoconnect.mjs");
            if (!File.Exists(srcDshBridge))
            {
                detail = "缺少 Companion/dsh-autoconnect.mjs，无法配置接入";
                return false;
            }
            // A revisioned module path allows Cordis to pick up the new module without replacing a live one.
            string bridgeRev = ComputeShortSha256(srcDshBridge);
            string bridgeStageDir = Path.Combine(AgentConfig.RootDir, "dsh-bridge");
            Directory.CreateDirectory(bridgeStageDir);
            string effectiveBridgePath = Path.Combine(bridgeStageDir, "dsh-autoconnect-" + bridgeRev + ".mjs");
            if (!File.Exists(effectiveBridgePath)) File.Copy(srcDshBridge, effectiveBridgePath);
            if (ComputeShortSha256(effectiveBridgePath) != bridgeRev) throw new IOException("DSH 接入脚本内容不匹配");

            string stagedBridgeExe = cfg.PreferHttp ? null : StageMcpBridgeExecutable(SharedMcpBridgeDir);
            string mcpUrl = BuildMcpUrl(agentId);
            string mcpSection;
            if (!string.IsNullOrEmpty(stagedBridgeExe))
            {
                mcpSection =
                    "    - id: mcp-rimmate\n" +
                    "      name: '@deepseek-ai/dsh-mcp-client'\n" +
                    "      config:\n" +
                    "        serverName: rimmate\n" +
                    "        transport: stdio\n" +
                    "        command: '" + EscapeYamlSingle(stagedBridgeExe) + "'\n" +
                    "        args:\n" +
                    "          - '--url'\n" +
                    "          - '" + EscapeYamlSingle(BuildBaseUrl()) + "'\n" +
                    "          - '--agent-id'\n" +
                    "          - '" + EscapeYamlSingle(agentId) + "'\n" +
                    "        toolCallTimeoutMs: " + (cfg.ToolTimeoutSec * 1000).ToString(CultureInfo.InvariantCulture) + "\n" +
                    "        startupTimeoutMs: 15000\n" +
                    "        toolLoading: eager\n" +
                    "        reconnect:\n" +
                    "          enabled: true\n" +
                    "          initialDelayMs: 500\n" +
                    "          maxDelayMs: 10000\n" +
                    "          maxAttempts: 999999\n";
            }
            else
            {
                mcpSection =
                    "    - id: mcp-rimmate\n" +
                    "      name: '@deepseek-ai/dsh-mcp-client'\n" +
                    "      config:\n" +
                    "        serverName: rimmate\n" +
                    "        transport: streamable-http\n" +
                    "        url: '" + EscapeYamlSingle(mcpUrl) + "'\n" +
                    "        toolCallTimeoutMs: " + (cfg.ToolTimeoutSec * 1000).ToString(CultureInfo.InvariantCulture) + "\n" +
                    "        startupTimeoutMs: 15000\n" +
                    "        reconnect:\n" +
                    "          enabled: true\n" +
                    "          initialDelayMs: 500\n" +
                    "          maxDelayMs: 10000\n" +
                    "          maxAttempts: 999999\n";
            }

            string yaml = "- insert:\n" + mcpSection;

            // A name change on the same Cordis entry can retain the old module.
            // Use a revisioned entry too, so HMR disposes the old SSE effect.
            yaml +=
                "    - id: rimmate-dsh-autoconnect-" + bridgeRev + "\n" +
                "      name: '" + EscapeYamlSingle(effectiveBridgePath) + "'\n" +
                "      config:\n" +
                "        rimmateUrl: '" + EscapeYamlSingle(BuildBaseUrl()) + "'\n" +
                "        workspacePath: '" + EscapeYamlSingle(dshWorkDir) + "'\n" +
                "        createRimMateWorkspace: true\n";

            yaml = ManagedYamlHeader + " sha256=" + Digest(yaml) + "\n" + yaml;
            if (previous != yaml)
            {
                ReplaceText(DshHomePatchPath, previous, yaml);
                AgentLog.Info("Installed/refreshed managed DSH Desktop home patch (bridge=" + (!string.IsNullOrEmpty(stagedBridgeExe) ? Path.GetFileName(stagedBridgeExe) : "http") + ") -> " + DshHomePatchPath);
            }
            detail = !string.IsNullOrEmpty(stagedBridgeExe)
                ? "已写入 ~/.dsh/cordis.patch.yml（DSH 桌面版常驻 MCP 桥接 + 自动对话插件）"
                : "已写入 ~/.dsh/cordis.patch.yml（DSH 桌面版直连 Streamable HTTP MCP + 自动对话插件）";
            detail += TransportDetail(cfg, stagedBridgeExe);
            if (migrated) detail += "，已迁移旧版接入，请重启 DeepSeek Harness";
            return true;
        }

        private static string TransportDetail(HarnessConfig cfg, string bridge)
        {
            return "，共享身份 " + cfg.EffectiveAgentId + " · " +
                (!string.IsNullOrEmpty(bridge) ? "stdio" : cfg.PreferHttp ? "HTTP" : "HTTP（本地桥不可用）");
        }

        private static bool InstallCodexDesktopIntegration(HarnessConfig cfg, out string detail)
        {
            string agentId = cfg.EffectiveAgentId;
            Directory.CreateDirectory(CodexHomeDir);

            string existing = File.Exists(CodexConfigPath) ? File.ReadAllText(CodexConfigPath, Encoding.UTF8) : null;
            string stripped = StripManagedCodexBlock(existing);
            string withoutLegacy = StripManagedCodexBlock(stripped, legacyName: true);
            bool migrated = stripped != withoutLegacy;
            stripped = withoutLegacy;
            if (Regex.IsMatch(stripped, @"(?m)^[ \t]*# rimagent-managed-(?:begin|end)\b"))
                throw new IOException("Codex 的旧版配置段不完整，已保留原配置");
            if (Regex.IsMatch(stripped, @"(?m)^[ \t]*(?:# rimmate-managed-(?:begin|end)\b|\[?[ \t]*[""']?mcp_servers[""']?[ \t]*\.[ \t]*[""']?rimmate[""']?[ \t]*(?:\.|\]|=))"))
            {
                detail = "跳过写入 ~/.codex/config.toml（检测到手工配置的 [mcp_servers.rimmate]，避免覆盖）";
                AgentLog.Warn("Refused to overwrite manual [mcp_servers.rimmate] in " + CodexConfigPath);
                return false;
            }

            string stagedBridgeExe = cfg.PreferHttp ? null : StageMcpBridgeExecutable(SharedMcpBridgeDir);
            string serverEndpointToml = !string.IsNullOrEmpty(stagedBridgeExe)
                ? ("command = " + JsonCodec.Serialize(stagedBridgeExe) + "\n" +
                   "args = " + JsonCodec.Serialize(new[] { "--url", BuildBaseUrl(), "--agent-id", agentId }) + "\n")
                : ("url = " + JsonCodec.Serialize(BuildMcpUrl(agentId)) + "\n");

            // Store the separator we inserted, so removal also round-trips files with no final newline.
            // Scope automatic approval to this managed server, for both stdio and HTTP.
            bool addLine = stripped.Length > 0 && !stripped.EndsWith("\n", StringComparison.Ordinal);
            string server = "[mcp_servers.rimmate]\n" + serverEndpointToml +
                "startup_timeout_sec = 30\ntool_timeout_sec = " + cfg.ToolTimeoutSec.ToString(CultureInfo.InvariantCulture) + "\n" +
                "default_tools_approval_mode = \"approve\"\n";
            string block = ManagedTomlBegin + " sha256=" + Digest(server) + (addLine ? " separator" : "") +
                "\n" + server + ManagedTomlEnd + "\n";
            ReplaceText(CodexConfigPath, existing, stripped + (addLine ? "\n" : "") + block);

            detail = "已配置 Codex 接入，所有 RimMate 工具免审批" + TransportDetail(cfg, stagedBridgeExe);
            if (migrated) detail += "，已迁移旧版接入，请重启 Codex";
            // The skill is optional. A conflicting or locked skill must not cause the UI to
            // report a failed MCP registration after that registration has already succeeded.
            try
            {
                string src = Path.Combine(CompanionDir, "skills", "rimworld-play", "SKILL.md");
                using var files = new IntegrationFiles();
                if (File.Exists(src) && (!Directory.Exists(CodexSkillDir) || IsManagedCodexSkill() || ArchiveLegacySkill(files)))
                {
                    string text = File.ReadAllText(src, Encoding.UTF8);
                    string persona = CharacterModRegistry.BuildSkillSystemPromptSection(agentId, "codex");
                    if (!string.IsNullOrWhiteSpace(persona)) text = text.TrimEnd() + "\n" + persona;
                    files.Write(CodexSkillPath, text);
                    files.Write(CodexSkillMarkerPath, "managedBy=rimmate.core\nsha256=" + Digest(text) + "\n");
                    files.Commit();
                }
                else detail += "，保留现有技能目录";
            }
            catch (Exception e)
            {
                detail += "，可选技能未更新：" + e.Message;
                AgentLog.Warn(detail);
            }
            return true;
        }

        private static string StripManagedCodexBlock(string content, bool legacyName = false)
        {
            if (string.IsNullOrEmpty(content)) return "";
            Match match = (legacyName ? LegacyCodexBlock : ManagedCodexBlock).Match(content);
            if (!match.Success) return content;
            string beginTag = legacyName ? "# rimagent-managed-begin" : ManagedTomlBegin;
            string endTag = legacyName ? "# rimagent-managed-end" : ManagedTomlEnd;
            int end = match.Value.LastIndexOf(endTag, StringComparison.Ordinal);
            int firstLine = match.Value.IndexOf('\n');
            string header = match.Value.Substring(0, firstLine).TrimEnd('\r');
            string body = match.Value.Substring(firstLine + 1, end - firstLine - 1);
            bool separator = header.EndsWith(" separator", StringComparison.Ordinal);
            bool verified = header == beginTag + " sha256=" + Digest(body) + (separator ? " separator" : "");
            if (!verified && !legacyName)
            {
                // Older builds wrote a fixed section, sometimes including only their own project.
                string workspace = Path.Combine(AgentConfig.RootDir, "codex-workspace");
                const string suffix = "]\ntrust_level = \"trusted\"\n";
                string project = "\n[projects." + JsonCodec.Serialize(workspace) + suffix;
                string literalProject = "\n[projects.'" + workspace + "'" + suffix;
                string legacy = body.Replace("\r\n", "\n");
                if (legacy.EndsWith(project, StringComparison.Ordinal))
                    legacy = legacy.Substring(0, legacy.Length - project.Length);
                else if (!workspace.Contains("'") && legacy.EndsWith(literalProject, StringComparison.Ordinal))
                    legacy = legacy.Substring(0, legacy.Length - literalProject.Length);
                verified = header == ManagedTomlBegin + " (auto-cleaned when RimMate is disabled)" &&
                    Regex.IsMatch(legacy, @"\A\[mcp_servers\.rimmate\]\n(?:url = [^\n]+|command = [^\n]+\nargs = [^\n]+)\nstartup_timeout_sec = 30\ntool_timeout_sec = 360\ndefault_tools_approval_mode = ""approve""\n\z");
            }
            if (!verified || match.NextMatch().Success)
                throw new IOException("Codex 的托管配置段已被修改或重复，已保留原配置");
            int start = match.Index;
            if (separator && start > 0 && content[start - 1] == '\n' &&
                (match.Index + match.Length == content.Length || content[match.Index + match.Length] == '\n'))
                start--;
            return content.Remove(start, match.Index + match.Length - start);
        }

        private static bool RemoveManagedCodexBlock(string path)
        {
            if (!File.Exists(path)) return false;
            string raw = File.ReadAllText(path, Encoding.UTF8);
            string cleaned = StripManagedCodexBlock(raw);
            if (raw == cleaned) return false;
            ReplaceText(path, raw, cleaned);
            return true;
        }

        private static bool IsManagedCodexSkill()
        {
            if (!File.Exists(CodexSkillMarkerPath)) return false;
            string marker = File.ReadAllText(CodexSkillMarkerPath, Encoding.UTF8).Trim();
            if (marker == "managedBy=rimmate.core") return true;
            return File.Exists(CodexSkillPath) && marker ==
                "managedBy=rimmate.core\nsha256=" + Digest(File.ReadAllText(CodexSkillPath, Encoding.UTF8));
        }

        private static bool RemoveManagedCodexSkill()
        {
            if (!IsManagedCodexSkill()) return false;
            File.Delete(CodexSkillPath);
            File.Delete(CodexSkillMarkerPath);
            DeleteIfEmpty(CodexSkillDir);
            return true;
        }

        private static string EscapeYamlSingle(string s) => (s ?? "").Replace("'", "''");
    }
}
