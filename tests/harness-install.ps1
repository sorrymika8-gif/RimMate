#requires -Version 7.4
# Compile the real discovery and explicit installation methods in an isolated
# profile. No desktop processes, registry access, real home or game files.
$ErrorActionPreference = 'Stop'
$source = Join-Path $PSScriptRoot '..\RimAgent\Source'
$manager = Get-Content -Raw -LiteralPath (Join-Path $source 'Harness\HarnessManager.cs')
$integration = Get-Content -Raw -LiteralPath (Join-Path $source 'Harness\HarnessIntegration.cs')
$codec = Get-Content -Raw -LiteralPath (Join-Path $source 'Core\JsonCodec.cs')
$config = Get-Content -Raw -LiteralPath (Join-Path $source 'Core\AgentConfig.cs')
$bootstrap = Get-Content -Raw -LiteralPath (Join-Path $source 'Core\Bootstrap.cs')
$panel = Get-Content -Raw -LiteralPath (Join-Path $source 'Core\ModSettings.cs')
$sidecar = Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot '..\RimAgentMCP\auto-connect.ps1')
if (($manager + $integration + $bootstrap + $panel) -match 'UninstallAllManagedIntegrations|RefreshInstalledSkillPrompts|ModsConfigDisableCleanupHook') {
    throw "Unexpected automatic installer or cleanup hook: $($Matches[0])"
}
if (($manager + $bootstrap) -match '\b(?:InstallLocalIntegration|UninstallLocalIntegration|DisableSlot)\s*\(') {
    throw "Startup, sync and retries must not modify registrations: $($Matches[0])"
}
$clickBlock = [regex]::Match($panel, '(?s)if\s*\(add\s*\|\|\s*clear\)\s*\{.*?if\s*\(ok\)\s*\{\s*h.Enabled\s*=\s*add\s*;')
foreach ($op in 'InstallLocalIntegration', 'DisableSlot') {
    $call = "HarnessManager\.$op\s*\("
    if ([regex]::Matches($panel, $call).Count -ne 1 -or $clickBlock.Value -notmatch $call) {
        throw "$op must run only inside the explicit integration buttons"
    }
}
if ($integration -match 'Process\.Start\s*\(|System\.Environment\.|RegistryKey\.') {
    throw "Unexpected process or non-isolated profile access: $($Matches[0])"
}
if ($manager -match '\b(File\.(Write|Append|Replace|Copy|Delete|Move|Create)|Directory\.(Delete|CreateDirectory|Move)|StreamWriter\b)') {
    throw "Client discovery must be read-only: $($Matches[0])"
}
if ($sidecar -match 'Remove-Item|Set-Content|Add-Content|Out-File|\]::(Delete|WriteAll|AppendAll|Move|Copy)') {
    throw "Sidecar must not write to or clean player files: $($Matches[0])"
}
$fixtures = @"
namespace Verse { public static class GenFilePaths { public static string SaveDataFolderPath; } }
namespace RimAgent.Domain { public class NoColony {} }
namespace RimAgent.Core {
    public static class AgentLog { public static void Info(string msg) {} public static void Warn(string msg) {} }
    public static class CharacterModRegistry {
        public static string BuildSkillSystemPromptSection(string a, string h) => "Persona " + a;
    }
    public class AgentConfig {
        public static int EffectivePort = 28082;
        public static bool TestMode;
        public static string RootDir, ModRootDir;
        public static AgentConfig Current = new AgentConfig();
        public List<HarnessConfig> Harnesses = new List<HarnessConfig>();
        public static void Save() {}
    }
    $($config.Substring($config.IndexOf('public sealed class HarnessConfig'), $config.IndexOf('public sealed class HarnessSessionRecord') - $config.IndexOf('public sealed class HarnessConfig')))
}
namespace RimAgent.Harness {
    internal static class Environment {
        public static string Home;
        public enum SpecialFolder { UserProfile, System }
        public static string GetFolderPath(SpecialFolder _) => Home;
        public static string GetEnvironmentVariable(string name) => null;
    }
    public static class CodexDesktopBridge { public static void StopAll() {} }
    internal class InstalledDesktopApp {
        public bool Installed = true;
        public string ExecutablePath = "fixture", AuxBinaryPath = "";
    }
    internal static class InstalledAppLocator {
        public static InstalledDesktopApp Resolve(HarnessConfig cfg) => new InstalledDesktopApp();
    }
}
"@
$prefix = $manager.Substring(0, $manager.IndexOf('public static bool IsHarnessRunningCached('))
$code = "using System.Text.Json; using System.Text.Encodings.Web; using System.Text.Json.Serialization; using System.Security.Cryptography; using Verse;" +
    $prefix + "}}" +
    $integration.Substring($integration.IndexOf('namespace RimAgent.Harness')) +
    $codec.Substring($codec.IndexOf('namespace RimAgent.Core')) + $fixtures
$cases = @'
namespace RimAgent.Harness {
    public static class RegistrationTests {
        static int checks;
        static void Check(bool ok, string name) {
            checks++;
            if (!ok) throw new Exception(name);
        }
        static void Write(string path, string value) {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, value);
        }
        static string Snapshot(string root) {
            var paths = Directory.GetFileSystemEntries(root, "*", SearchOption.AllDirectories);
            Array.Sort(paths, StringComparer.Ordinal);
            var sb = new StringBuilder();
            foreach (string path in paths) {
                sb.AppendLine(path);
                if (File.Exists(path)) sb.AppendLine(Convert.ToBase64String(File.ReadAllBytes(path)))
                    .AppendLine(File.GetLastWriteTimeUtc(path).Ticks.ToString());
            }
            return sb.ToString();
        }
        static string ag => Path.Combine(Environment.Home, ".gemini", "config", "plugins", "rimagent");
        static string ds => Path.Combine(Environment.Home, ".dsh", "cordis.patch.yml");
        static string cx => Path.Combine(Environment.Home, ".codex", "config.toml");
        static string skill => Path.Combine(Environment.Home, ".codex", "skills", "rimworld-play");
        static string companion => Path.Combine(AgentConfig.ModRootDir, "Companion");
        static List<HarnessConfig> slots => AgentConfig.Current.Harnesses;

        static void SetUp(string root, string label) {
            Environment.Home = Path.Combine(root, label, "O'Neil 测试");
            GenFilePaths.SaveDataFolderPath = Path.Combine(root, label, "游戏 O'Neil");
            AgentConfig.RootDir = Path.Combine(GenFilePaths.SaveDataFolderPath, "RimAgent");
            AgentConfig.ModRootDir = Path.Combine(root, label, "mod");
            AgentConfig.Current.Harnesses = new List<HarnessConfig> {
                new HarnessConfig { Enabled = true },
                new HarnessConfig { Kind = "dsh", AgentId = "deepseek", Id = "dsh-main", Enabled = true },
                new HarnessConfig { Kind = "codex", AgentId = "gpt", Id = "codex-main", Enabled = true }
            };
            Write(Path.Combine(companion, "skills/rimworld-play/SKILL.md"), "fixture");
            File.WriteAllText(Path.Combine(companion, "auto-connect.ps1"), "# 本地伴生程序\n", new UTF8Encoding(true));
            Write(Path.Combine(companion, "dsh-autoconnect.mjs"), "fixture");
        }

        static void CheckDiscovery(string root) {
            SetUp(root, "manual");
            foreach (var h in slots) Check(!HarnessManager.IsIntegrationInstalled(h), "false positive on empty " + h.Kind);
            Check(!Directory.Exists(Environment.Home), "created profile");
            Write(Path.Combine(ag, "plugin.json"), "{}");
            Write(Path.Combine(ag, "mcp_config.json"), "{}");
            Write(Path.Combine(ag, "sidecars", "auto-connect", "sidecar.json"), "{}");
            Write(Path.Combine(ag, "skills", "custom.md"), "手写内容");
            Write(Path.Combine(ag, ".rimagent-managed"), "bad marker");
            Write(ds, "# player settings\n");
            Write(cx, "[mcp_servers.rimagent] # player section\nurl='manual'\n");
            Write(Path.Combine(skill, "SKILL.md"), "player skill");
            var before = Snapshot(root);
            foreach (var h in slots) Check(!HarnessManager.IsIntegrationInstalled(h), "treated manual as managed " + h.Kind);
            Check(Snapshot(root) == before, "changed player's files");
            foreach (var h in slots) {
                Check(!HarnessManager.InstallLocalIntegration(h, out _), "overwrote manual " + h.Kind);
                Check(!HarnessManager.DisableSlot(h, out _), "reported manual registration removed " + h.Kind);
                Check(h.Enabled, "unexpected slot change on manual " + h.Kind);
                Check(Snapshot(root) == before, "manual registration changed for " + h.Kind);
            }
            Write(Path.Combine(ag, ".rimagent-managed"), JsonCodec.Serialize(new { managedBy = "rimagent.core", managedPluginDir = ag }));
            Write(ds, "# rimagent-managed\n# keep this\n");
            Write(cx, "# 中文\r\n# rimagent-managed-begin\r\n[mcp_servers.rimagent]\r\nurl='legacy'\r\n# rimagent-managed-end\r\n");
            before = Snapshot(root);
            foreach (var h in slots) Check(HarnessManager.IsIntegrationInstalled(h), "missed legacy marker " + h.Kind);
            Check(Snapshot(root) == before, "modified a legacy file");
            Check(HarnessManager.BuildMcpUrl(null) == "http://127.0.0.1:28082/mcp?agentId=default", "default slot");
            Check(HarnessManager.BuildMcpUrl(" a +&? ") == "http://127.0.0.1:28082/mcp?agentId=a%20%2B%26%3F", "escaped slot");
            slots[2].AgentId = "gpt-4";
            Check(HarnessManager.NextSlotNumber(slots, "codex", "gpt") == 5, "slot ID collision");
        }

        static void CheckEditedFiles(HarnessConfig slot, string path, string changed) {
            byte[] original = File.ReadAllBytes(path);
            Write(path, changed);
            string before = Snapshot(Environment.Home);
            Check(!HarnessManager.InstallLocalIntegration(slot, out _), "updated player edit " + slot.Kind);
            Check(!HarnessManager.DisableSlot(slot, out _), "removed player edit " + slot.Kind);
            Check(Snapshot(Environment.Home) == before && slot.Enabled, "player edits or slot changed " + slot.Kind);
            File.WriteAllBytes(path, original);
        }
        const string ServerApproval = "default_tools_approval_mode = \"approve\"\n";
        static void CheckCodexPermissions(string block) {
            Check(block.Contains("\n[mcp_servers.rimagent]\n") &&
                block.EndsWith("\n" + ServerApproval + "# rimagent-managed-end\n", StringComparison.Ordinal),
                "missing managed server-wide approval");
            string rest = block.Remove(block.LastIndexOf(ServerApproval, StringComparison.Ordinal), ServerApproval.Length);
            Check(!rest.Contains("approval") && !rest.Contains("trust_level") && !rest.Contains("sandbox"),
                "changed other Codex permissions");
        }
        static void CheckLegacyProject(string root) {
            SetUp(root, "legacy");
            AgentConfig.RootDir = Path.Combine(root, "旧版", "RimAgent");
            var workspace = Path.Combine(AgentConfig.RootDir, "codex-workspace");
            const string user = "# 保留玩家的项目\n[projects.'D:\\other']\ntrust_level = \"trusted\"\n";
            string old = user + "# rimagent-managed-begin (auto-cleaned when RimAgent is disabled)\n" +
                "[mcp_servers.rimagent]\ncommand = 'old.exe'\nargs = ['--data-dir', 'old']\n" +
                "startup_timeout_sec = 30\ntool_timeout_sec = 360\ndefault_tools_approval_mode = \"approve\"\n\n" +
                "[projects.'" + workspace + "']\ntrust_level = \"trusted\"\n# rimagent-managed-end\n";
            Write(cx, old);
            CheckEditedFiles(slots[2], cx, old.Replace(workspace, workspace + "-other"));
            Check(HarnessManager.InstallLocalIntegration(slots[2], out var why), "legacy upgrade failed " + why);
            var updated = File.ReadAllText(cx);
            Check(updated.StartsWith(user, StringComparison.Ordinal) && !updated.Contains("old.exe") &&
                !updated.Contains(workspace), "unsafe legacy migration");
            CheckCodexPermissions(updated.Substring(user.Length));
        }
        static void CheckCodexUpgrade(string root, bool debugOnly) {
            SetUp(root, debugOnly ? "codex-debug-upgrade" : "codex-upgrade");
            const string user = "[mcp_servers.other]\nurl = 'http://localhost:1234'\ndefault_tools_approval_mode = \"prompt\"\n";
            string server = "[mcp_servers.rimagent]\nurl = \"http://127.0.0.1:28082/mcp?agentId=gpt\"\n" +
                "startup_timeout_sec = 30\ntool_timeout_sec = 360\n" +
                (debugOnly ? "tools.rimagent_debug.approval_mode = \"approve\"\n" : "");
            string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(server)));
            Write(cx, user + "# rimagent-managed-begin sha256=" + hash + "\n" + server + "# rimagent-managed-end\n");
            Check(HarnessManager.InstallLocalIntegration(slots[2], out var why), "upgrade failed " + why);
            string updated = File.ReadAllText(cx);
            Check(updated.StartsWith(user, StringComparison.Ordinal), "changed another server's permissions");
            CheckCodexPermissions(updated.Substring(user.Length));
            CheckEditedFiles(slots[2], cx, updated.Replace(ServerApproval, ServerApproval.Replace("approve", "prompt")));
            Check(HarnessManager.DisableSlot(slots[2], out _) && File.ReadAllText(cx) == user,
                "removing upgraded block changed other permissions");
        }
        static void CheckDshUpgrade(string root) {
            SetUp(root, "dsh-upgrade");
            string old = "# rimagent-managed (auto-cleaned when RimAgent is disabled; bridge=old)\n" +
                "- insert:\n    - id: mcp-rimagent\n    - id: rimagent-dsh-autoconnect\n" +
                "      config:\n        workspaceTitle: 'RimAgent'\n";
            Write(ds, old);
            CheckEditedFiles(slots[1], ds, old.Replace("'RimAgent'", "'player'"));
            Check(HarnessManager.InstallLocalIntegration(slots[1], out var why), "legacy DSH upgrade failed " + why);
            var updated = File.ReadAllText(ds);
            Check(updated.StartsWith("# rimagent-managed sha256=") && updated.Contains("createRimAgentWorkspace: true")
                && !updated.Contains("workspaceTitle:"), "legacy DSH patch not upgraded");
        }
        static void CheckRoundTrip(string root, bool useBridge) {
            SetUp(root, useBridge ? "stdio" : "http");
            if (useBridge) Write(Path.Combine(companion, "RimAgentMcp.exe"), "inert fixture, never run");
            string userToml = "description = '''first\n\n\nlast'''\n# 保留空行与空格   \r\n\r\n";
            if (!useBridge) userToml += "# no final newline";
            Directory.CreateDirectory(Path.GetDirectoryName(cx));
            File.WriteAllText(cx, userToml, new UTF8Encoding(!useBridge));
            string originalTomlBytes = Convert.ToBase64String(File.ReadAllBytes(cx));
            string skillPath = Path.Combine(skill, "SKILL.md");
            if (!useBridge) Write(skillPath, "player skill");
            var original = Snapshot(root);
            AgentConfig.TestMode = true;
            foreach (var h in slots) Check(!HarnessManager.InstallLocalIntegration(h, out _), "test install " + h.Kind);
            Check(Snapshot(root) == original, "test mode install wrote files");
            AgentConfig.TestMode = false;
            // The Antigravity plugin has no timeout setting. Its old value cannot block setup.
            slots[0].ToolTimeoutSec = useBridge ? 0 : int.MaxValue;
            foreach (var h in new[] { slots[1], slots[2] }) {
                foreach (var invalid in new[] { 0, int.MaxValue / 1000 + 1 }) {
                    h.ToolTimeoutSec = invalid;
                    Check(!HarnessManager.InstallLocalIntegration(h, out var reason) && reason.Contains("工具超时") &&
                        Snapshot(root) == original, "invalid timeout accepted or files touched for " + h.Kind);
                }
                h.ToolTimeoutSec = 420;
            }
            foreach (var h in slots) {
                h.Enabled = false;
                Check(HarnessManager.InstallLocalIntegration(h, out string why), "install " + h.Kind + " " + why);
                Check(!h.Enabled, "installer toggled slot " + h.Kind);
                h.Enabled = true; // UI commits the toggle only after a successful operation.
                Check(HarnessManager.IsIntegrationInstalled(h), "not detected after install " + h.Kind);
                Check(HarnessManager.ManagedConnection(h) == (useBridge ? "stdio · " : "HTTP · ") + h.EffectiveAgentId,
                    "incorrect shared MCP identity " + h.Kind + ": " + HarnessManager.ManagedConnection(h));
            }

            var agMcp = Path.Combine(ag, "mcp_config.json");
            using var doc = JsonCodec.ParseDoc(File.ReadAllText(agMcp));
            var agServer = doc.RootElement.GetProperty("mcpServers").GetProperty("rimagent");
            string yaml = File.ReadAllText(ds), toml = File.ReadAllText(cx);
            string script = Path.Combine(ag, "sidecars/auto-connect/auto-connect.ps1");
            Check(File.Exists(script), "missing Antigravity sidecar");
            Check(Convert.ToBase64String(File.ReadAllBytes(script)) ==
                Convert.ToBase64String(File.ReadAllBytes(Path.Combine(companion, "auto-connect.ps1"))),
                "Antigravity sidecar lost UTF-8 BOM required by Windows PowerShell 5.1");
            Check(yaml.Contains("createRimAgentWorkspace: true"), "DSH dedicated workspace opt-in missing");
            Check(!yaml.Contains("workspaceTitle:"), "unused DSH workspace title emitted");
            Check(yaml.Contains("toolCallTimeoutMs: 420000\n") && toml.Contains("tool_timeout_sec = 420\n"),
                "timeout not applied to DSH and Codex");
            Check(yaml.Contains("127.0.0.1:28082") && toml.Contains("127.0.0.1:28082"), "wrong endpoint port");
            Check(toml.StartsWith(userToml, StringComparison.Ordinal), "changed user TOML on install");
            CheckCodexPermissions(toml.Substring(userToml.Length));
            string shared = Path.Combine(AgentConfig.RootDir, "mcp-bridge");
            if (useBridge) {
                string command = agServer.GetProperty("command").GetString();
                Check(!agServer.GetRawText().Contains("--data-dir") && !yaml.Contains("--data-dir") && !toml.Contains("--data-dir"),
                    "desktop bridge should not need exported character prompts");
                Check(File.Exists(command) && command.StartsWith(ag, StringComparison.OrdinalIgnoreCase), "missing Antigravity bridge");
                Check(yaml.Contains("transport: stdio") && yaml.Contains("RimAgentMcp-"), "missing DSH bridge");
                Check(toml.Contains("RimAgentMcp-") && toml.Contains("O'Neil"), "wrong Codex bridge path");
                Check(Directory.GetFiles(shared, "RimAgentMcp-*.exe").Length == 1, "expected one shared bridge");
            } else {
                Check(agServer.GetProperty("url").GetString() == HarnessManager.BuildMcpUrl("default"), "Antigravity HTTP");
                Check(yaml.Contains("transport: streamable-http") && yaml.Contains(HarnessManager.BuildMcpUrl("deepseek")), "DSH HTTP");
                Check(toml.Contains(HarnessManager.BuildMcpUrl("gpt")), "Codex HTTP");
                Check(File.ReadAllText(skillPath) == "player skill", "unexpected skill overwrite");
            }
            // An earlier staged copy may have lost only its BOM. A refresh can
            // repair the encoding without accepting edits to the script itself.
            File.WriteAllText(script, File.ReadAllText(script), new UTF8Encoding(false));
            foreach (var h in slots)
                Check(HarnessManager.InstallLocalIntegration(h, out _), "refresh " + h.Kind);
            Check(BitConverter.ToString(File.ReadAllBytes(script), 0, 3) == "EF-BB-BF", "refresh failed to repair missing BOM");
            Check(File.ReadAllText(ds) == yaml && File.ReadAllText(cx) == toml, "non-idempotent refresh");
            Write(Path.Combine(ag, "custom.txt"), "player");
            Write(Path.Combine(skill, "custom.txt"), "player");
            var mounted = Snapshot(root);
            AgentConfig.TestMode = true;
            foreach (var h in slots) Check(!HarnessManager.DisableSlot(h, out _), "test removal " + h.Kind);
            Check(Snapshot(root) == mounted, "test mode removal wrote files");
            AgentConfig.TestMode = false;
            foreach (var h in slots.ToArray()) {
                var sibling = new HarnessConfig { Id = h.Id + "-2", Kind = h.Kind, AgentId = h.AgentId + "-2", Enabled = true };
                slots.Add(sibling);
                Check(!HarnessManager.DisableSlot(h, out _), "removed shared connection " + h.Kind);
                Check(h.Enabled && sibling.Enabled && Snapshot(root) == mounted, "shared state changed " + h.Kind);
                slots.Remove(sibling);
            }
            CheckEditedFiles(slots[0], agMcp, "{\"mcpServers\":{\"player\":{}}}");
            CheckEditedFiles(slots[1], ds, yaml + "\n# player additions\n- insert: []\n");
            CheckEditedFiles(slots[2], cx, toml.Replace("# rimagent-managed-end", "player = true\n# rimagent-managed-end"));
            foreach (var h in slots) {
                Check(HarnessManager.DisableSlot(h, out string why), "uninstall " + h.Kind + " " + why);
                Check(h.Enabled && !HarnessManager.IsIntegrationInstalled(h), "wrong state after removal " + h.Kind);
                if (useBridge && h.Kind == "dsh")
                    Check(Directory.GetFiles(shared, "RimAgentMcp-*.exe").Length == 1, "lost Codex bridge while removing DSH");
            }
            Check(!File.Exists(agMcp) && !File.Exists(Path.Combine(ag, "plugin.json")), "left Antigravity registration");
            Check(!File.Exists(ds), "left managed DSH patch");
            Check(File.ReadAllText(cx) == userToml, "TOML changed after removal");
            Check(Convert.ToBase64String(File.ReadAllBytes(cx)) == originalTomlBytes, "changed TOML BOM or final newline");
            Check(File.ReadAllText(Path.Combine(ag, "custom.txt")) == "player", "removed player plugin files");
            Check(File.ReadAllText(Path.Combine(skill, "custom.txt")) == "player", "removed player skill files");
            if (!useBridge) Check(File.ReadAllText(skillPath) == "player skill", "removed hand-written skill");
            Check(!Directory.Exists(shared) || Directory.GetFiles(shared, "RimAgentMcp-*.exe").Length == 0, "left unused bridge");
        }
        public static int Run(string root) {
            CheckDiscovery(root);
            CheckLegacyProject(root);
            CheckCodexUpgrade(root, false);
            CheckCodexUpgrade(root, true);
            CheckRoundTrip(root, true);
            CheckRoundTrip(root, false);
            CheckDshUpgrade(root);
            return checks;
        }
    }
}
'@
Add-Type -TypeDefinition ($code + $cases)
$root = Join-Path $PSScriptRoot ('fixture-' + [Guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($root) | Out-Null
try {
    $count = [RimAgent.Harness.RegistrationTests]::Run($root)
    Write-Output "PASS explicit desktop integration and read-only detection ($count checks, isolated profiles)"
} finally {
    $target = (Resolve-Path -LiteralPath $root).Path
    if ([IO.Path]::GetDirectoryName($target) -eq $PSScriptRoot -and [IO.Path]::GetFileName($target) -match '^fixture-[a-f0-9]{32}$') {
        Remove-Item -LiteralPath $target -Recurse -Force
    }
}
