#requires -Version 7.4
# Exercise the production IMGUI method one frame at a time. No Unity, desktop
# clients, real clipboard, registry or config files are involved.
$ErrorActionPreference = 'Stop'
$source = Join-Path $PSScriptRoot '..\RimMate\Source'
$settings = Get-Content -Raw -LiteralPath (Join-Path $source 'Core\ModSettings.cs')
$manager = Get-Content -Raw -LiteralPath (Join-Path $source 'Harness\HarnessManager.cs')
$config = Get-Content -Raw -LiteralPath (Join-Path $source 'Core\AgentConfig.cs')

function Get-PanelMember([string]$code, [string]$name) {
    $pattern = "(?ms)^        (?:public|private|internal) (?:static )?\w+ $name\(.*?^        }"
    $found = [regex]::Matches($code, $pattern)
    if ($found.Count -ne 1) { throw "Expected one method named $name" }
    $found[0].Value
}

Add-Type -TypeDefinition @"
using System;
using System.Collections.Generic;
using System.Linq;
namespace PanelTests {
    $($config.Substring($config.IndexOf('public sealed class HarnessConfig'), $config.IndexOf('public sealed class HarnessSessionRecord') - $config.IndexOf('public sealed class HarnessConfig')))
    class RimMateConfigData {
        public bool AutoStartHarness;
        public List<HarnessConfig> Harnesses = new List<HarnessConfig>();
    }
    static class AgentConfig {
        public const int EffectivePort = 28123;
        public static RimMateConfigData Current = new RimMateConfigData();
        public static List<string> Saves = new List<string>();
        public static void Save() => Saves.Add(string.Join(",", Current.Harnesses.Select(h => h.Id + "=" + h.Enabled)));
        public static int Refreshes;
        public static bool ForgetHarnessSession(Colony colony, HarnessConfig slot) => false;
        $(Get-PanelMember $config CreateDefaultAntigravityHarness)
        $(Get-PanelMember $config CreateDefaultDshHarness)
        $(Get-PanelMember $config CreateDefaultCodexHarness)
    }
    class InstalledDesktopApp {
        public List<InstalledDesktopApp> Candidates = new();
        public string Version = "1";
        public bool Installed = true;
        public string Source = "fixture", ExecutablePath = "fixture.exe";
    }
    static class InstalledAppLocator {
        public static InstalledDesktopApp App = new InstalledDesktopApp();
        public static InstalledDesktopApp Lookup(string kind) => App;
        public static InstalledDesktopApp Resolve(HarnessConfig cfg) => App;
        public static Dictionary<string, InstalledDesktopApp> GetSnapshot(bool forceRefresh) {
            if (forceRefresh) AgentConfig.Refreshes++;
            return new();
        }
    }
    static class CodexDesktopBridge {
        public static List<HarnessConfig> Stopped = new();
        public static void StopSlot(HarnessConfig slot) => Stopped.Add(slot);
    }
    static class HarnessManager {
        $(Get-PanelMember $manager BuildBaseUrl)
        $(Get-PanelMember $manager BuildMcpUrl)
        $(Get-PanelMember $manager NextSlotNumber)
        public static List<HarnessConfig> Launches = new();
        public static void TriggerSingleHarnessFromUi(Colony colony, HarnessConfig slot) => Launches.Add(slot);
        public static bool IsHarnessRunningCached(HarnessConfig h) => false;
        public static string GetStatusMessage(string id) => "未检查";
        // Slots of one app share the integration but have separate Enabled flags.
        public static HashSet<string> Managed = new(StringComparer.OrdinalIgnoreCase);
        public static List<(HarnessConfig Slot, bool Configure)> Changes = new();
        public static bool Succeed = true;
        public static string ManagedConnection(HarnessConfig slot) => "stdio · test";
        public static int IntegrationReads;
        public static bool IsIntegrationInstalled(HarnessConfig h) {
            IntegrationReads++;
            return Managed.Contains(h.Kind);
        }
        public static bool InstallLocalIntegration(HarnessConfig h, out string detail) => Change(h, true, out detail);
        public static bool DisableSlot(HarnessConfig h, out string detail) => Change(h, false, out detail);
        static bool Change(HarnessConfig h, bool configure, out string detail) {
            Changes.Add((h, configure));
            detail = Succeed ? "fixture success" : "fixture failure";
            if (!Succeed) return false;
            if (configure) Managed.Add(h.Kind);
            else Managed.Remove(h.Kind);
            return true;
        }
    }
    static class RuntimeHost { public static Colony ActiveColony => null; }
    class Colony {
        public Colony Connections => this;
        public Colony Agents => this;
        public Colony Get(string id) => null;
        public void Stop(string id) {}
        public bool IsOnline => false;
        public string State(string id, bool online) => "offline";
    }
    record struct Rect(float x, float y, float width, float height) {
        public float xMax => x + width;
        public float yMax => y + height;
        public Rect ContractedBy(float pad) => new(x + pad, y + pad, width - 2 * pad, height - 2 * pad);
    }
    struct Vector2 {}
    record struct Color(float r, float g, float b) { public static Color white => new(1,1,1); }
    static class GUI { public static Color color; }
    static class GUIUtility { public static string systemCopyBuffer = ""; }
    enum GameFont { Tiny, Small }
    static class Text { public static GameFont Font; }
    static class TooltipHandler { public static void TipRegion(Rect rect, string message) {} }
    enum MessageTypeDefOf { RejectInput, NeutralEvent, PositiveEvent }
    static class Messages {
        public static MessageTypeDefOf? Last;
        public static void Message(string msg, MessageTypeDefOf type, bool historical) => Last = type;
    }
    static class Widgets {
        public static List<string> Buttons = new(), Labels = new(), Checkboxes = new();
        public static string Click;
        static bool Consume(string label) {
            if (Click == null || Click != label) return false;
            Click = null;
            return true;
        }
        public static bool ButtonText(Rect r, string label) {
            Buttons.Add(label);
            return Consume(label);
        }
        public static void CheckboxLabeled(Rect r, string label, ref bool value) {
            Checkboxes.Add(label);
            if (Consume(label)) value = !value;
        }
        public static void Label(Rect r, string text) => Labels.Add(text);
        public static string TextField(Rect r, string value) => value;
        public static void BeginScrollView(Rect r, ref Vector2 pos, Rect view) {}
        public static void EndScrollView() {}
        public static void DrawMenuSection(Rect r) {}
    }
    public class Panel {
        Vector2 harnessScrollPos;
        string portBuf = AgentConfig.EffectivePort.ToString();
        readonly HashSet<string> expandedAdvanced = new(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, string> registrationByKind = new(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, bool> managedByKind = new(StringComparer.OrdinalIgnoreCase);
        $(Get-PanelMember $settings DrawHarnessesTab)

        const string Configure = "配置 RimMate 接入", Remove = "移除 RimMate 接入";
        int checks;
        void Check(bool ok, string description) {
            checks++;
            if (!ok) throw new Exception(description);
        }
        void Frame(string click = null) {
            Widgets.Buttons.Clear();
            Widgets.Labels.Clear();
            Widgets.Checkboxes.Clear();
            Widgets.Click = click;
            Messages.Last = null;
            HarnessManager.Changes.Clear();
            DrawHarnessesTab(new Rect(0, 0, 900, 620), AgentConfig.Current);
            if (Widgets.Click != null) throw new Exception("Control not found: " + click);
            if (click != Configure && click != Remove && HarnessManager.Changes.Any())
                throw new Exception("Ordinary panel action changed client integration: " + click);
            foreach (string label in Widgets.Buttons)
                if (new[]{"安装","重装","卸载"}.Any(label.Contains))
                    throw new Exception("Legacy integration button: " + label);
        }
        void ClickIntegration(HarnessConfig slot, bool configure, bool succeed) {
            string button = configure ? Configure : Remove;
            bool previous = slot.Enabled;
            int saves = AgentConfig.Saves.Count;
            HarnessManager.Succeed = succeed;
            Frame(button);
            Check(HarnessManager.Changes.Single() == (slot, configure), button + " targeted wrong slot or operation");
            Check(Widgets.Buttons.Contains(Configure) && Widgets.Buttons.Contains(Remove), "Missing advanced integration button");
            if (succeed) {
                Check(slot.Enabled == configure && Messages.Last == MessageTypeDefOf.PositiveEvent && AgentConfig.Saves.Count > saves &&
                    AgentConfig.Saves.Last() == "dsh-main=False," + slot.Id + "=" + configure, button + " did not persist new state");
            } else {
                Check(slot.Enabled == previous && Messages.Last == MessageTypeDefOf.RejectInput,
                    button + " changed the switch or hid the failure");
            }
            Check(managedByKind.TryGetValue(slot.Kind, out bool cached) && cached == HarnessManager.Managed.Contains(slot.Kind),
                button + " left a stale integration status");
        }
        public int Run() {
            var slots = AgentConfig.Current.Harnesses;
            var saves = AgentConfig.Saves;
            var launches = HarnessManager.Launches;
            var first = AgentConfig.CreateDefaultCodexHarness(agentId: " 伙伴 1&2 ", enabled: true);
            first.NotifyBusy = true; // Preserve an earlier saved value even if the control is unavailable.
            slots.Add(first);
            slots.Add(AgentConfig.CreateDefaultDshHarness());
            HarnessManager.Managed.Add(first.Kind);
            Frame();
            Check(HarnessManager.IntegrationReads == 0, "Collapsed cards read the app integration files");
            Check(!Widgets.Buttons.Contains("复制 MCP 地址"), "Copy button visible before expanding");
            Check(!Widgets.Buttons.Contains(Configure) && !Widgets.Buttons.Contains(Remove), "Integration controls visible before expanding");
            Frame("高级 ▾");
            Frame("复制 MCP 地址");
            const string expected = "http://127.0.0.1:28123/mcp?agentId=%E4%BC%99%E4%BC%B4%201%262";
            Check(GUIUtility.systemCopyBuffer == expected, "Incorrect encoded MCP address");
            Check(Widgets.Labels.Any(l => l.Contains(expected)), "Displayed and copied MCP addresses differ");
            Check(Widgets.Labels.Any(l => l.Contains("自动允许所有 RimMate 工具")), "Codex approval scope not visible before setup");
            Check(!Widgets.Checkboxes.Contains("忙时也投递提醒") && first.NotifyBusy &&
                Widgets.Labels.Any(l => l.Contains("排队")), "Codex should describe its queue and hide the unused busy toggle");
            Check(Widgets.Labels.Contains("工具超时秒数"), "Codex timeout hidden");
            first.AgentId = " ";
            Frame("复制 MCP 地址");
            Check(GUIUtility.systemCopyBuffer == "http://127.0.0.1:28123/mcp?agentId=default", "Missing default agent");
            Frame();
            Check(HarnessManager.IntegrationReads == 1 && managedByKind[first.Kind], "Repeated draws re-read the integration");
            Frame("高级 ▴");
            HarnessManager.Managed.Remove(first.Kind);
            Frame("高级 ▾");
            Frame();
            Frame();
            Check(HarnessManager.IntegrationReads == 2 && !managedByKind[first.Kind], "Reopen did not refresh and cache missing integration");
            Frame("高级 ▴");
            HarnessManager.Managed.Add(first.Kind);
            Frame("高级 ▾");
            Frame();
            Check(HarnessManager.IntegrationReads == 3 && managedByKind[first.Kind], "Reopen did not detect external configuration");
            Check(saves.Count == 0 && launches.Count == 0, "Expand/copy unexpectedly saved or launched");
            first.AgentId = "gpt";
            Frame(first.DisplayName);
            Check(!first.Enabled && saves.Single() == "codex-main=False,dsh-main=False", "Disable was not saved locally");
            Check(CodexDesktopBridge.Stopped.Single() == first, "Disable left the Codex bridge running");
            Check(!Widgets.Buttons.Contains("立即拉起") && launches.Count == 0, "Disabled app offered or triggered launch");
            InstalledAppLocator.App.Installed = false;
            Frame(first.DisplayName);
            Check(!first.Enabled && saves.Count == 1 && launches.Count == 0, "Missing app enabled, saved or launched");
            InstalledAppLocator.App.Installed = true;
            Frame(first.DisplayName);
            Check(first.Enabled && saves.Last() == "codex-main=True,dsh-main=False" && launches.Count == 0, "Enable failed");
            Frame("立即拉起");
            Check(launches.Single() == first, "Launch did not target the enabled slot");
            Frame("移除槽位");
            Check(slots.Single().Id == "dsh-main" && saves.Last() == "dsh-main=False", "Wrong slot removed or saved");
            Check(!first.Enabled && !expandedAdvanced.Contains(first.Id) && launches.Count == 1, "Removal left stale state or launched an app");
            Check(CodexDesktopBridge.Stopped.SequenceEqual(new[] { first, first }), "Removal did not stop the correct slot");
            Frame("高级 ▾");
            Frame();
            Check(Widgets.Buttons.Contains("移除槽位"), "Player cannot remove last slot");
            Check(!Widgets.Labels.Any(l => l.Contains("自动允许所有 RimMate 工具")), "Codex approval notice shown on DSH");
            Frame("忙时也投递提醒");
            Check(slots[0].NotifyBusy && Widgets.Labels.Contains("工具超时秒数"), "DSH busy toggle or timeout missing");
            Frame("+ Codex");
            Check(saves.Last() == "dsh-main=False,codex-2=False" && slots.Last().AgentId == "gpt", "Recreated primary slot lost its identity");
            Check(AgentConfig.Refreshes == 0, "Unexpected refresh while editing slots");
            int reads = HarnessManager.IntegrationReads;
            HarnessManager.Managed.Add(slots[0].Kind);
            slots[0].ExecutablePath = "user-choice.exe";
            Frame("刷新应用列表");
            Check(slots[0].ExecutablePath == "user-choice.exe", "Rescan overwrote custom path");
            Frame();
            Check(AgentConfig.Refreshes == 1 && launches.Count == 1, "Refresh failed or launched an app");
            Check(HarnessManager.IntegrationReads == reads + 1 && managedByKind[slots[0].Kind], "Refresh did not reload the open card once");
            Check(HarnessManager.Managed.Contains(slots[1].Kind), "Local slot changes modified the client integration");

            // Start with an unconfigured app, open Codex then collapse DSH.
            // A handler targeting the first slot must fail even with the right API.
            HarnessManager.Managed.Clear();
            Frame("高级 ▾");
            Frame("高级 ▴");
            var target = slots[1];
            InstalledAppLocator.App.Installed = false;
            Frame(Configure);
            Check(!HarnessManager.Changes.Any() && !target.Enabled && Messages.Last == MessageTypeDefOf.RejectInput,
                "Missing app was not rejected before configuring");
            InstalledAppLocator.App.Installed = true;
            ClickIntegration(target, configure: true, succeed: false);
            ClickIntegration(target, configure: true, succeed: true);
            ClickIntegration(target, configure: true, succeed: false);
            ClickIntegration(target, configure: false, succeed: false);
            Frame(target.DisplayName);
            Check(!target.Enabled && HarnessManager.Managed.Contains(target.Kind), "Local disable removed a managed integration");
            ClickIntegration(target, configure: false, succeed: false);
            Frame(target.DisplayName);
            ClickIntegration(target, configure: false, succeed: true);
            Check(slots.Count == 2 && slots[1] == target && !slots[0].Enabled && launches.Count == 1,
                "Integration button removed a slot, changed a peer or launched an app");
            Frame("配置接入时直连 HTTP");
            Frame("玩家消息唤醒");
            Frame("断线后重新接入");
            Check(target.PreferHttp && !target.WakeOnChat && target.Reconnect && launches.Count == 1,
                "Wake and transport choices triggered or changed another slot");
            var app = InstalledAppLocator.App;
            app.ExecutablePath = @"D:\Current\Codex.exe";
            app.Candidates.Add(app);
            target.ExecutablePath = @"D:\Old\Codex.exe";
            Frame();
            Check(Widgets.Labels.Any(l => l.Contains("已跟随应用更新") && l.Contains(app.ExecutablePath))
                && target.ExecutablePath == @"D:\Old\Codex.exe", "Resolved path hidden or saved path modified");
            Frame("恢复自动识别");
            Frame();
            Check(target.ExecutablePath == "" && !target.Enabled && launches.Count == 1 &&
                !Widgets.Buttons.Any(l => l.StartsWith("采用候选")), "Auto mode pinned the only version or enabled the slot");
            app.Candidates.Add(new InstalledDesktopApp { ExecutablePath = @"D:\Other\Codex.exe" });
            Frame("采用候选 2/2   1   fixture");
            Check(target.ExecutablePath == @"D:\Other\Codex.exe", "Cannot select a second installation");
            Frame("恢复自动识别");
            Check(target.ExecutablePath == "" && !target.Enabled && launches.Count == 1, "Manual selection did not reset");
            Frame("高级 ▴");
            slots.Clear();
            var ag = AgentConfig.CreateDefaultAntigravityHarness();
            slots.Add(ag);
            Frame("高级 ▾");
            Frame("忙时也投递提醒");
            Check(ag.NotifyBusy && !Widgets.Labels.Contains("工具超时秒数"), "Antigravity busy toggle or timeout mismatch");
            ag.Kind = " Antigravity ";
            Frame("忙时也投递提醒");
            Check(!ag.NotifyBusy && !Widgets.Labels.Contains("工具超时秒数"), "Antigravity kind normalization mismatch");
            slots.Clear();
            Frame("+ Antigravity");
            Frame("+ DeepSeek Harness");
            Frame("+ Codex");
            Check(slots.Select(s => s.AgentId).SequenceEqual(new[]{"default","deepseek","gpt"}), "Primary slots do not match bound characters");
            Frame("+ Codex");
            Check(slots.Last().AgentId == "gpt-4", "Additional slot reused primary identity");
            slots.Clear();
            slots.Add(AgentConfig.CreateDefaultDshHarness(agentId: " GPT "));
            Frame("+ Codex");
            Check(slots.Last().AgentId == "gpt-2", "Occupied default was reused");
            return checks;
        }
    }
}
"@
$count = [PanelTests.Panel]::new().Run()
Write-Output "PASS harness panel ($count checks, headless widget simulation)"
