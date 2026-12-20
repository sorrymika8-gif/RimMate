#requires -Version 7.2
param([string]$Source = (Join-Path $PSScriptRoot '..\RimAgent\Source\Harness\HarnessManager.cs'))
$ErrorActionPreference = 'Stop'
if (-not $IsWindows) { throw 'This test uses Windows paths.' }
$sourceText = Get-Content -LiteralPath $Source -Encoding utf8 -Raw
function Get-TestSlice([string]$Start, [string]$End) {
    $i = $sourceText.IndexOf($Start, [StringComparison]::Ordinal)
    $j = $sourceText.IndexOf($End, [StringComparison]::Ordinal)
    if ($i -lt 0 -or $j -le $i) { throw "Missing production method boundary $Start" }
    $sourceText.Substring($i, $j - $i)
}
# No production app locator, process API, filesystem lookup or client launch.
$unit = Get-TestSlice 'using System;' 'private const string ManagedYamlHeader'
$unit += Get-TestSlice 'public static bool IsHarnessRunningCached(' 'public static void OnColonyLoaded('
$unit += Get-TestSlice 'private static void SyncDesktopAppHarness(' 'public static HarnessSessionRecord GetSessionRecord('
$unit += @'
    }
    class File {
        internal static bool Exists(string path) => !string.IsNullOrWhiteSpace(path) && path != @"C:\missing.exe";
    }
    class InstalledDesktopApp {
        internal bool Installed = true;
        internal string ExecutablePath, AuxBinaryPath, DesktopProcessPath;
    }
    static class InstalledAppLocator {
        internal static InstalledDesktopApp App = new InstalledDesktopApp();
        internal static InstalledDesktopApp Resolve(HarnessConfig cfg) {
            if (string.IsNullOrWhiteSpace(cfg.ExecutablePath)) return App;
            return new InstalledDesktopApp { ExecutablePath = cfg.ExecutablePath.Trim(), AuxBinaryPath = App.AuxBinaryPath };
        }
    }
    class Process {
        internal static Process[] Items;
        internal static string Started, Name;
        internal static int Count, Disposed;
        internal readonly string FileName;
        internal bool HasExited;
        internal Process(string path, bool exited = false) { FileName = path; HasExited = exited; }
        internal Process MainModule => FileName == "denied" ? throw new UnauthorizedAccessException() : this;
        internal static Process[] GetProcessesByName(string name) {
            Name = name;
            return Items ?? throw new InvalidOperationException();
        }
        public void Dispose() { Disposed++; }
        public static void Start(ProcessStartInfo info) { Started = info.FileName; Count++; }
    }
    public static partial class ProcessTests {
        public static string Run() => HarnessManager.Verify();
    }
    internal static partial class HarnessManager {
        public static string Verify() {
            const string desktop = @"C:\Apps\app\Codex.exe", cli = @"C:\Apps\app\resources\codex.exe";
            const string custom = @"D:\Other\My Desktop.exe";
            var app = InstalledAppLocator.App;
            app.ExecutablePath = desktop;
            app.AuxBinaryPath = cli;
            var cfg = new HarnessConfig();
            int checks = 0;
            void Check(string name, bool ok) { if (!ok) throw new Exception(name); checks++; }
            Check("status before first launch", GetStatusMessage(cfg.Id) == "未检查");
            void Case(string name, bool online, string launch, params Process[] items) {
                Process.Items = items;
                Process.Started = null;
                Process.Count = Process.Disposed = 0;
                Check(name + " status", IsHarnessRunningSync(cfg) == online);
                SyncDesktopAppHarness(null, cfg);
                Check(name + " launch", Process.Started == launch && Process.Count == (launch == null ? 0 : 1));
                Check(name + " disposal", Process.Disposed == 2 * (items?.Length ?? 0));
            }
            Case("two workers", false, desktop, new Process(cli), new Process(cli));
            Case("desktop among workers", true, null, new Process(cli), new Process(@"\\?\C:\APPS\app\codex.EXE"), new Process(cli));
            app.DesktopProcessPath = @"C:\Apps\app\ChatGPT.exe";
            Case("MSIX launcher host", true, null, new Process(app.DesktopProcessPath));
            Check("host basename", Process.Name == "ChatGPT");
            Case("unrelated package", false, desktop, new Process(@"C:\Other\app\ChatGPT.exe"));
            Case("cold launcher", false, desktop);
            cfg.ExecutablePath = custom;
            Case("manual path before manifest", true, null, new Process(custom));
            cfg.ExecutablePath = "";
            app.DesktopProcessPath = "";
            Case("unrelated image", false, desktop, new Process(@"C:\Tools\codex.exe"));
            Case("exited desktop", false, desktop, new Process(desktop, true));
            Case("read denied", false, null, new Process("denied"));
            SyncDesktopAppHarness(null, cfg);
            Check("skip repeated start", Process.Count == 0 && GetStatusMessage(cfg.Id).Contains("已跳过重复启动"));
            Check("status scoped to slot", GetStatusMessage("TEST") == GetStatusMessage(cfg.Id) &&
                GetStatusMessage("other") == "未检查");
            Case("denied then known desktop", true, null, new Process("denied"), new Process(desktop));
            Case("missing module", false, null, new Process(null));
            Case("enumeration failed", false, null, null);
            cfg.ExecutablePath = " " + custom + " ";
            Case("manual path", true, null, new Process(custom));
            Check("manual basename", Process.Name == "My Desktop");
            Case("manual missing process", false, custom);
            cfg.ExecutablePath = @"C:\missing.exe";
            Case("stale override", false, null);
            cfg.ExecutablePath = cli;
            Case("stored CLI", false, null);
            app.ExecutablePath = cli;
            Case("CLI-only package", false, null);
            app.AuxBinaryPath = "";
            Case("old CLI path", false, null);
            cfg.Kind = "antigravity";
            cfg.ProcessName = "Antigravity";
            cfg.ExecutablePath = @"C:\Applications\Antigravity.exe";
            Case("other desktop", true, null, new Process(cfg.ExecutablePath));
            Case("unrelated executable", false, cfg.ExecutablePath, new Process(@"C:\Other\Antigravity.exe"));
            Check("unchanged name filter", Process.Name == "Antigravity");
            return checks + " checks passed";
        }
    }
}
namespace RimAgent.Core {
    class HarnessConfig {
        public string Kind = "codex", ProcessName = "Codex", ExecutablePath = "", Id = "test", DisplayName = "test", AgentId = "a";
        public bool Enabled = true;
    }
    static class AgentLog { public static void Info(string text) {} public static void Warn(string text) {} }
}
namespace RimAgent.Domain { class ColonySession { public System.Threading.CancellationToken Lifetime => default; } }
'@
Add-Type -TypeDefinition $unit
[RimAgent.Harness.ProcessTests]::Run()
