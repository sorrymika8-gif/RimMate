#requires -Version 7.4
# Compile the production locator and slot type. Only the XML manifests use disk.
$ErrorActionPreference = 'Stop'
if (-not $IsWindows) { throw 'This test uses Windows paths.' }
$source = Join-Path $PSScriptRoot '..\RimAgent\Source'
$locator = Get-Content -Raw -LiteralPath (Join-Path $source 'Harness\InstalledAppLocator.cs')
$config = Get-Content -Raw -LiteralPath (Join-Path $source 'Core\AgentConfig.cs')
$slot = $config.Substring($config.IndexOf('public sealed class HarnessConfig'), $config.IndexOf('public sealed class HarnessSessionRecord') - $config.IndexOf('public sealed class HarnessConfig'))
$fixture = @'
namespace RimAgent.Core {
    static class AgentLog { public static void Warn(string message) => throw new Exception(message); }
}
namespace RimAgent.Harness {
    // Shadow the Windows APIs in this namespace. Never read real packages or probe network paths.
    static class Environment {
        internal static long TickCount64 = 100;
        internal static string NewLine => System.Environment.NewLine;
    }
    static class Registry { internal static RegistryKey CurrentUser = new(); }
    sealed class RegistryKey : IDisposable {
        internal readonly Dictionary<string, RegistryKey> Keys = new(StringComparer.OrdinalIgnoreCase);
        internal readonly Dictionary<string, string> Values = new(StringComparer.OrdinalIgnoreCase);
        internal static RegistryKey OpenBaseKey(RegistryHive hive, RegistryView view) =>
            hive == RegistryHive.CurrentUser ? Registry.CurrentUser : new RegistryKey();
        internal RegistryKey OpenSubKey(string name, bool writable = false) => Keys.GetValueOrDefault(name);
        internal string[] GetSubKeyNames() => new List<string>(Keys.Keys).ToArray();
        internal string GetValue(string name) => Values.GetValueOrDefault(name);
        internal RegistryKey Add(string name) => Keys[name] = new RegistryKey();
        public void Dispose() { }
    }
    static class File {
        internal static readonly HashSet<string> Present = new(StringComparer.OrdinalIgnoreCase);
        internal static bool Exists(string path) => Present.Contains(path);
    }
    public static class LocatorTests {
        static int checks;
        static readonly List<string> failures = new();
        static void Check(bool ok, string name) {
            checks++;
            if (!ok) failures.Add(name);
        }
        static InstalledDesktopApp Resolve(string path) {
            var cfg = new HarnessConfig { Kind = "codex", Id = "test", AgentId = "gpt", ExecutablePath = path };
            var app = InstalledAppLocator.Resolve(cfg);
            Check(cfg.ExecutablePath == path && !cfg.Enabled, "Resolve changed the saved slot: " + path);
            return app;
        }
        static void AddPackage(RegistryKey packages, string name, string root, string host = "app/ChatGPT.exe") {
            packages.Add(name).Values["PackageRootFolder"] = root;
            Directory.CreateDirectory(root);
            string manifest = Path.Combine(root, "AppxManifest.xml");
            System.IO.File.WriteAllText(manifest,
                $"<Package><Applications><Application Id='App' Executable='{host}'/></Applications></Package>");
            File.Present.Add(manifest);
            File.Present.Add(Path.Combine(root, host.Replace('/', '\\')));
            File.Present.Add(Path.Combine(root, @"app\resources\codex.exe"));
            if (host != "app/resources/codex.exe") File.Present.Add(Path.Combine(root, @"app\Codex.exe"));
        }
        static void AddWin32(RegistryKey uninstall, string label, string dir, bool withServer = true) {
            var key = uninstall.Add(label);
            key.Values["DisplayName"] = label;
            key.Values["InstallLocation"] = dir;
            File.Present.Add(Path.Combine(dir, "Codex.exe"));
            if (withServer) File.Present.Add(Path.Combine(dir, @"resources\codex.exe"));
        }
        public static int Run(string temp) {
            var packages = Registry.CurrentUser.Add(@"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages");
            var uninstall = Registry.CurrentUser.Add(@"Software\Microsoft\Windows\CurrentVersion\Uninstall");
            string oldName = "OpenAI.Codex_26.1215.2850.0_x64__2p2nqsd0c76g0";
            string oldRoot = Path.Combine(temp, "WindowsApps", oldName);
            string oldExe = Path.Combine(oldRoot, @"app\Codex.exe");
            AddPackage(packages, oldName, oldRoot, "app/Codex.exe");
            Check(Resolve("").ExecutablePath == oldExe, "initial registered launcher");
            Check(Resolve(oldExe).DesktopProcessPath == oldExe, "initial manifest host");

            // The Store can unregister an old version before cleaning up its files.
            packages.Keys.Clear();
            string current = Path.Combine(temp, "自定义安装位置", "release");
            string desktop = Path.Combine(current, @"app\Codex.exe");
            string host = Path.Combine(current, @"app\ChatGPT.exe");
            string server = Path.Combine(current, @"app\resources\codex.exe");
            AddPackage(packages, "OpenAI.Codex_preview_arm64__2p2nqsd0c76g0", current);
            AddPackage(packages, "OpenAI.CodexPrimaryRuntime_99.0_x64__other", Path.Combine(temp, "runtime"));
            AddPackage(packages, "Other.Codex_99.0_x64__other", Path.Combine(temp, "other"));
            AddPackage(packages, "OpenAI.Codex_99.0_x64__cli", Path.Combine(temp, "cli"), "app/resources/codex.exe");
            Environment.TickCount64 += 61000;
            var automatic = Resolve("");
            Check(automatic.Installed && automatic.ExecutablePath == desktop && automatic.Candidates.Count == 1,
                "refresh should discover only the registered desktop");
            Check(automatic.DesktopProcessPath == host && automatic.AuxBinaryPath == server, "manifest and app-server");
            var leftover = Resolve(oldExe);
            Check(leftover.Installed && leftover.ExecutablePath == desktop && leftover.DesktopProcessPath == host &&
                leftover.AuxBinaryPath == server, "unregistered package still on disk overrode the updated desktop");
            File.Present.Remove(oldExe);
            var missing = Resolve(oldExe);
            Check(missing.Installed && missing.ExecutablePath == desktop && missing.DesktopProcessPath == host &&
                missing.AuxBinaryPath == server, "missing legacy launcher did not follow the registered desktop");
            Check(Resolve(Path.Combine(oldRoot, @"app\ChatGPT.exe").Replace('\\', '/')).ExecutablePath == desktop,
                "legacy host path with alternate separators");
            Check(!Resolve(Path.Combine(oldRoot, @"app\resources\codex.exe")).Installed, "stale CLI redirected");
            Check(!Resolve(oldExe.Replace("2p2nqsd0c76g0", "anotherPublisher")).Installed, "cross-publisher redirect");

            string second = Path.Combine(temp, "other publisher");
            AddPackage(packages, "OpenAI.Codex_3000.3_x64__other", second, "app/Codex.exe");
            AddWin32(uninstall, "Codex", @"D:\Second");
            InstalledAppLocator.GetSnapshot(forceRefresh: true);
            Check(Resolve(oldExe).ExecutablePath == desktop, "legacy path switched publisher with multiple installs");
            Check(Resolve(@"D:\Second\Codex.exe").ExecutablePath == @"D:\Second\Codex.exe", "explicit second copy ignored");
            Check(Resolve("").Candidates.Count == 3, "lost candidates for manual selection");
            packages.Keys.Remove("OpenAI.Codex_3000.3_x64__other");
            File.Present.Remove(Path.Combine(second, @"app\Codex.exe"));
            Environment.TickCount64 += 3100;
            Check(Resolve("").ExecutablePath == desktop && Resolve("").Candidates.Count == 2, "removed package still cached");
            uninstall.Keys.Clear();

            string custom = @"D:\自定义\My Desktop.exe";
            File.Present.Add(custom);
            File.Present.Add(@"D:\自定义\resources\codex.exe");
            var manual = Resolve(custom);
            Check(manual.Installed && manual.ExecutablePath == custom && manual.AuxBinaryPath == @"D:\自定义\resources\codex.exe",
                "custom desktop was overridden");
            Check(!Resolve(@"D:\Removed\Codex.exe").Installed, "unrelated missing custom path");
            Check(!Resolve(server).Installed, "app-server accepted as desktop");
            Check(!Resolve(Path.Combine(oldRoot, @"app\resources\codex.exe")).Installed, "legacy app-server redirected");
            Check(!Resolve(Path.Combine(temp, "WindowsApps", "OpenAI.CodexPrimaryRuntime_1", @"app\Codex.exe")).Installed,
                "unrelated package path redirected");
            string network = @"\\host\WindowsApps\" + oldName + @"\app\Codex.exe";
            File.Present.Add(network);
            Check(!Resolve(network).Installed, "network path accepted or redirected");

            packages.Keys.Clear();
            AddWin32(uninstall, "Codex CLI", @"D:\CLI");
            AddWin32(uninstall, "Other Codex Desktop", @"D:\Other");
            AddWin32(uninstall, "OpenAI Codex", @"D:\MissingServer", withServer: false);
            InstalledAppLocator.GetSnapshot(forceRefresh: true);
            Check(!Resolve("").Installed, "unrelated Win32 app or desktop without app-server selected");
            Check(!Resolve(oldExe).Installed, "stale launcher with no replacement");
            foreach (string name in new[] { "Codex", "OpenAI Codex", "Codex Desktop", "OpenAI Codex 0.8.2",
                    "Codex Desktop 108.2", "Codex (OpenAI)", "Codex Desktop Preview", "Codex Portable" }) {
                uninstall.Keys.Clear();
                string dir = Path.Combine(@"D:\Programs", name);
                AddWin32(uninstall, name, dir);
                InstalledAppLocator.GetSnapshot(forceRefresh: true);
                var found = Resolve("");
                Check(found.Installed && found.ExecutablePath == Path.Combine(dir, "Codex.exe") &&
                    found.AuxBinaryPath == Path.Combine(dir, @"resources\codex.exe"), "Win32 discovery: " + name);
            }
            uninstall.Keys.Clear();
            var icon = uninstall.Add("custom icon");
            icon.Values["DisplayName"] = "OpenAI Codex";
            icon.Values["DisplayIcon"] = "\"D:\\Custom\\ChatGPT.exe\",0";
            File.Present.Add(@"D:\Custom\ChatGPT.exe");
            File.Present.Add(@"D:\Custom\resources\codex.exe");
            InstalledAppLocator.GetSnapshot(forceRefresh: true);
            Check(Resolve("").ExecutablePath == @"D:\Custom\ChatGPT.exe", "Win32 display icon with host and icon index");
            icon.Values["DisplayIcon"] = @"\\some-host\files\Codex.exe";
            File.Present.Add(icon.Values["DisplayIcon"]);
            File.Present.Add(@"\\some-host\files\resources\codex.exe");
            InstalledAppLocator.GetSnapshot(forceRefresh: true);
            Check(!Resolve("").Installed, "network path from registry");
            if (failures.Count > 0) throw new Exception(string.Join(Environment.NewLine, failures));
            return checks;
        }
    }
}
'@
Add-Type -TypeDefinition ($locator + "namespace RimAgent.Core { $slot }" + $fixture)
$temp = [IO.Directory]::CreateTempSubdirectory('rimagent-locator-').FullName
try {
    $count = [RimAgent.Harness.LocatorTests]::Run($temp)
    Write-Output "PASS desktop discovery ($count checks, isolated registry and executables)"
} finally {
    if ([IO.Path]::GetFileName($temp) -like 'rimagent-locator-*' -and
        [IO.Path]::GetDirectoryName($temp) -eq [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath())) {
        Remove-Item -LiteralPath $temp -Recurse -Force
    }
}
