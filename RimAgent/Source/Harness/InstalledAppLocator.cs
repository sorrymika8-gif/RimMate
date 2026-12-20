using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using RimAgent.Core;

namespace RimAgent.Harness
{
    internal sealed class InstalledDesktopApp
    {
        public List<InstalledDesktopApp> Candidates { get; set; } = new List<InstalledDesktopApp>();
        public string Version { get; set; } = "";
        public string Kind { get; set; } = ""; // "antigravity" | "dsh" | "codex"
        public bool Installed { get; set; }
        public string DisplayName { get; set; } = "";
        public string ExecutablePath { get; set; } = "";
        public string DesktopProcessPath { get; set; } = ""; // MSIX host, which can differ from the launcher.
        public string AuxBinaryPath { get; set; } = ""; // Antigravity language_server.exe / Codex app\resources\codex.exe
        public string InstallDir { get; set; } = "";
        public string Source { get; set; } = ""; // "Windows Uninstall 注册表" | "Windows AppModel 包注册表"
        internal string PackageFamily { get; set; } = ""; // MSIX name + publisher, independent of version and architecture.
    }

    /// <summary>
    /// Queries Windows official installed-application registries ONLY (no directory guessing, no process fallback, no node.exe).
    /// - Win32/Electron desktop apps: HKCU/HKLM Uninstall registry keys.
    /// - MSIX/Store desktop app (Codex Desktop): HKCU AppModel\Repository\Packages registry key.
    /// </summary>
    internal static class InstalledAppLocator
    {
        private static readonly object Sync = new object();
        private static Dictionary<string, InstalledDesktopApp> cache;
        private static long lastScanMs, lastCheckMs;

        private static readonly (RegistryHive hive, RegistryView view, string subKey)[] UninstallRoots =
        {
            (RegistryHive.CurrentUser, RegistryView.Default, @"Software\Microsoft\Windows\CurrentVersion\Uninstall"),
            (RegistryHive.LocalMachine, RegistryView.Registry64, @"Software\Microsoft\Windows\CurrentVersion\Uninstall"),
            (RegistryHive.LocalMachine, RegistryView.Registry32, @"Software\Microsoft\Windows\CurrentVersion\Uninstall"),
        };

        private const string AppModelPackagesSubKey =
            @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages";

        public static IReadOnlyDictionary<string, InstalledDesktopApp> GetSnapshot(bool forceRefresh = false)
        {
            lock (Sync)
            {
                long now = Environment.TickCount64;
                if (cache == null || forceRefresh || NeedsRefresh(now))
                {
                    cache = QuerySystemRegistries();
                    lastScanMs = lastCheckMs = now;
                }
                return new Dictionary<string, InstalledDesktopApp>(cache, StringComparer.OrdinalIgnoreCase);
            }
        }

        // Resolve is called from IMGUI. Check for removed files at most once per process
        // status interval. A new registration can also leave the old files intact.
        private static bool NeedsRefresh(long now)
        {
            if (now - lastScanMs >= 60000) return true;
            if (now - lastCheckMs < 3000) return false;
            lastCheckMs = now;
            foreach (var app in cache.Values)
                foreach (var item in app.Candidates)
                    if (!File.Exists(item.ExecutablePath) ||
                        (item.DesktopProcessPath.Length != 0 && !File.Exists(item.DesktopProcessPath)) ||
                        (item.AuxBinaryPath.Length != 0 && !File.Exists(item.AuxBinaryPath))) return true;
            return false;
        }

        public static InstalledDesktopApp Lookup(string kind, bool forceRefresh = false)
        {
            string k = (kind ?? "").Trim().ToLowerInvariant();
            var snap = GetSnapshot(forceRefresh);
            return snap.TryGetValue(k, out InstalledDesktopApp app)
                ? app
                : new InstalledDesktopApp { Kind = k, Installed = false };
        }

        public static InstalledDesktopApp Resolve(HarnessConfig cfg)
        {
            if (!cfg.Supported) return new InstalledDesktopApp { Kind = cfg.Kind };
            string kind = cfg.Kind.Trim().ToLowerInvariant();
            var app = Lookup(kind);
            string path = cfg.ExecutablePath?.Trim().Replace('/', '\\') ?? "";
            if (path.Length == 0) return app;
            var custom = new InstalledDesktopApp { Kind = cfg.Kind, ExecutablePath = path, Source = "指定路径" };
            if (!IsLocalPath(path) || !path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
                (kind == "codex" && path.EndsWith(@"\resources\codex.exe", StringComparison.OrdinalIgnoreCase)))
                return custom;
            foreach (var candidate in app.Candidates)
                if (string.Equals(candidate.ExecutablePath, path, StringComparison.OrdinalIgnoreCase)) return candidate;

            // Early releases saved the resolved WindowsApps path. Follow only that
            // package family, even if Windows hasn't deleted the retired files yet.
            // A missing portable/custom install must not silently launch another app.
            if (kind == "codex" && SavedCodexFamily(path) is string family)
                return app.Candidates.Find(c => family.Equals(c.PackageFamily, StringComparison.OrdinalIgnoreCase)) ?? custom;

            if (!File.Exists(path)) return custom;
            string dir = Path.GetDirectoryName(path);
            custom.Installed = true;
            custom.InstallDir = dir;
            string aux = kind == "codex" ? Path.Combine(dir, "resources", "codex.exe")
                : kind == "antigravity" ? Path.Combine(dir, "resources", "bin", "language_server.exe") : "";
            if (File.Exists(aux)) custom.AuxBinaryPath = aux;
            return custom;
        }

        private static bool IsLocalPath(string path) =>
            Path.IsPathFullyQualified(path) && path[0] != '\\' && path[0] != '/';

        private static string CodexFamily(string fullName)
        {
            const string prefix = "OpenAI.Codex_";
            if (!fullName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return null;
            int publisher = fullName.LastIndexOf('_') + 1;
            return publisher > prefix.Length && publisher < fullName.Length ? prefix + fullName.Substring(publisher) : null;
        }

        private static string SavedCodexFamily(string path)
        {
            if (!path.EndsWith(@"\app\Codex.exe", StringComparison.OrdinalIgnoreCase) &&
                !path.EndsWith(@"\app\ChatGPT.exe", StringComparison.OrdinalIgnoreCase)) return null;
            string root = Path.GetDirectoryName(Path.GetDirectoryName(path));
            if (!string.Equals(Path.GetFileName(Path.GetDirectoryName(root)), "WindowsApps", StringComparison.OrdinalIgnoreCase))
                return null;
            return CodexFamily(Path.GetFileName(root));
        }

        private static Version NumericVersion(string raw)
        {
            string prefix = Regex.Match(raw ?? "", @"\d+(?:\.\d+){0,3}").Value;
            return Version.TryParse(prefix.Contains('.') ? prefix : prefix + ".0", out var v) ? v : new Version();
        }

        private static void AddCandidate(Dictionary<string, InstalledDesktopApp> result, InstalledDesktopApp candidate)
        {
            var entries = result[candidate.Kind].Candidates;
            if (!entries.Exists(x => string.Equals(x.ExecutablePath, candidate.ExecutablePath, StringComparison.OrdinalIgnoreCase)))
                entries.Add(candidate);
        }

        private static Dictionary<string, InstalledDesktopApp> QuerySystemRegistries()
        {
            var result = new Dictionary<string, InstalledDesktopApp>(StringComparer.OrdinalIgnoreCase)
            {
                ["antigravity"] = new InstalledDesktopApp { Kind = "antigravity", DisplayName = "Antigravity" },
                ["dsh"] = new InstalledDesktopApp { Kind = "dsh", DisplayName = "DeepSeek Harness" },
                ["codex"] = new InstalledDesktopApp { Kind = "codex", DisplayName = "Codex" },
            };

            QueryAppModelCodex(result);
            QueryUninstallDesktopApps(result);
            foreach (var entry in new List<InstalledDesktopApp>(result.Values))
            {
                entry.Candidates.Sort((a, b) =>
                {
                    // Versions only order equivalent candidates, never qualify an install.
                    if (entry.Kind == "codex")
                    {
                        int byServer = (b.AuxBinaryPath.Length > 0).CompareTo(a.AuxBinaryPath.Length > 0);
                        if (byServer != 0) return byServer;
                        int byPackage = (b.PackageFamily.Length > 0).CompareTo(a.PackageFamily.Length > 0);
                        if (byPackage != 0) return byPackage;
                    }
                    int byVersion = NumericVersion(b.Version).CompareTo(NumericVersion(a.Version));
                    return byVersion != 0 ? byVersion : StringComparer.OrdinalIgnoreCase.Compare(a.ExecutablePath, b.ExecutablePath);
                });
                if (entry.Candidates.Count == 0) continue;
                var best = entry.Candidates[0];
                result[entry.Kind] = new InstalledDesktopApp
                {
                    Kind = best.Kind, Installed = true, Source = best.Source, DisplayName = best.DisplayName, PackageFamily = best.PackageFamily,
                    Version = best.Version, ExecutablePath = best.ExecutablePath, DesktopProcessPath = best.DesktopProcessPath,
                    AuxBinaryPath = best.AuxBinaryPath, InstallDir = best.InstallDir, Candidates = entry.Candidates,
                };
            }

            return result;
        }

        private static void QueryUninstallDesktopApps(Dictionary<string, InstalledDesktopApp> result)
        {
            foreach (var (hive, view, subKey) in UninstallRoots)
            {
                try
                {
                    using RegistryKey baseKey = RegistryKey.OpenBaseKey(hive, view);
                    using RegistryKey uninstallKey = baseKey.OpenSubKey(subKey, writable: false);
                    if (uninstallKey == null) continue;

                    foreach (string name in uninstallKey.GetSubKeyNames())
                    {
                        try
                        {
                            using RegistryKey appKey = uninstallKey.OpenSubKey(name, writable: false);
                            if (appKey == null) continue;
                            var candidate = ReadWin32Desktop(appKey);
                            if (candidate == null) continue;
                            candidate.Source = "Windows Uninstall 注册表 " + hive + " " + view;
                            AddCandidate(result, candidate);
                        }
                        catch { }
                    }
                }
                catch (Exception e)
                {
                    AgentLog.Warn("InstalledAppLocator Uninstall query error: " + e.Message);
                }
            }
        }

        private static InstalledDesktopApp ReadWin32Desktop(RegistryKey key)
        {
            string name = (key.GetValue("DisplayName") as string ?? "").Trim();
            string kind, exe, aux = "";
            if (name.IndexOf("Antigravity", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                kind = "antigravity";
                exe = ExtractExeFromUninstallKey(key, "Antigravity.exe");
                if (exe.Length == 0) return null;
                aux = Path.Combine(Path.GetDirectoryName(exe), "resources", "bin", "language_server.exe");
            }
            else if (name.IndexOf("DeepSeek Harness", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                kind = "dsh";
                exe = ExtractExeFromUninstallKey(key, "DeepSeek Harness.exe");
                if (exe.Length == 0) return null;
            }
            else if (Regex.IsMatch(name, @"^(?:OpenAI[ .]+)?Codex(?: Desktop)?(?:$|\s+(?:v?\d|\(|Preview\b|Beta\b|Portable\b))",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            {
                // Win32 installs don't have an MSIX identity. Require both the desktop
                // entry and its own app-server, never just another codex.exe on PATH.
                kind = "codex";
                exe = "";
                foreach (string fileName in new[] { "ChatGPT.exe", "Codex.exe", "Codex Desktop.exe" })
                {
                    string path = ExtractExeFromUninstallKey(key, fileName);
                    if (path.Length == 0 || path.Replace('/', '\\').EndsWith(@"\resources\codex.exe", StringComparison.OrdinalIgnoreCase))
                        continue;
                    aux = Path.Combine(Path.GetDirectoryName(path), "resources", "codex.exe");
                    if (!File.Exists(aux)) continue;
                    exe = path;
                    break;
                }
                if (exe.Length == 0) return null;
            }
            else return null;

            return new InstalledDesktopApp
            {
                Version = key.GetValue("DisplayVersion") as string ?? "",
                Kind = kind, Installed = true, DisplayName = name, ExecutablePath = exe,
                AuxBinaryPath = File.Exists(aux) ? aux : "", InstallDir = Path.GetDirectoryName(exe),
            };
        }

        private static string ExtractExeFromUninstallKey(RegistryKey appKey, string expectedExeName)
        {
            string icon = CleanRegistryPath(appKey.GetValue("DisplayIcon") as string);
            if (IsLocalPath(icon) &&
                string.Equals(Path.GetFileName(icon), expectedExeName, StringComparison.OrdinalIgnoreCase) &&
                File.Exists(icon))
            {
                return icon;
            }

            string installLoc = CleanRegistryPath(appKey.GetValue("InstallLocation") as string);
            if (IsLocalPath(installLoc))
            {
                string candidate = Path.Combine(installLoc, expectedExeName);
                if (File.Exists(candidate)) return candidate;
            }

            return "";
        }

        private static string CleanRegistryPath(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            string s = raw.Trim();
            // Strip icon index suffix like ",0"
            int comma = s.LastIndexOf(',');
            if (comma > 0)
            {
                string after = s.Substring(comma + 1).Trim();
                if (int.TryParse(after, out _))
                    s = s.Substring(0, comma).Trim();
            }
            s = s.Trim('"', '\'');
            return s;
        }

        private static string CodexDesktopHost(string packageRoot, string launcher)
        {
            // The MSIX package can expose Codex.exe as a launcher for app/ChatGPT.exe.
            // Only accept a known desktop entry in this registered package.
            try
            {
                var manifest = new System.Xml.XmlDocument { XmlResolver = null };
                manifest.Load(Path.Combine(packageRoot, "AppxManifest.xml"));
                foreach (System.Xml.XmlElement item in manifest.GetElementsByTagName("Application"))
                {
                    string exe = item.GetAttribute("Executable").Replace('/', '\\');
                    if (!string.Equals(exe, @"app\ChatGPT.exe", StringComparison.OrdinalIgnoreCase)
                        && !string.Equals(exe, @"app\Codex.exe", StringComparison.OrdinalIgnoreCase)) continue;
                    string path = Path.Combine(packageRoot, exe);
                    if (File.Exists(path)) return path;
                }
            }
            catch (Exception e) { AgentLog.Warn("Codex desktop manifest: " + e.Message); }
            return File.Exists(launcher) ? launcher : "";
        }

        private static void QueryAppModelCodex(Dictionary<string, InstalledDesktopApp> result)
        {
            try
            {
                using RegistryKey pkgRoot = Registry.CurrentUser.OpenSubKey(AppModelPackagesSubKey, writable: false);
                if (pkgRoot == null) return;

                var matches = new List<(string pkgName, string rootDir)>();
                foreach (string subName in pkgRoot.GetSubKeyNames())
                {
                    // Match official Codex desktop MSIX package (OpenAI.Codex_*), excluding runtime helper packages
                    if (!subName.StartsWith("OpenAI.Codex_", StringComparison.OrdinalIgnoreCase)) continue;
                    try
                    {
                        using RegistryKey pkgKey = pkgRoot.OpenSubKey(subName, writable: false);
                        string rootFolder = (pkgKey?.GetValue("PackageRootFolder") as string ?? "").Trim();
                        if (IsLocalPath(rootFolder))
                            matches.Add((subName, rootFolder));
                    }
                    catch { }
                }

                foreach (var m in matches)
                {
                    string desktopExe = Path.Combine(m.rootDir, "app", "Codex.exe");
                    string cliExe = Path.Combine(m.rootDir, "app", "resources", "codex.exe");
                    string host = CodexDesktopHost(m.rootDir, desktopExe);
                    if (!string.IsNullOrEmpty(host))
                    {
                        AddCandidate(result, new InstalledDesktopApp
                        {
                            Version = m.pkgName.Split('_')[1],
                            PackageFamily = CodexFamily(m.pkgName) ?? "",
                            Kind = "codex",
                            Installed = true,
                            DisplayName = "Codex Desktop",
                            ExecutablePath = File.Exists(desktopExe) ? desktopExe : host,
                            DesktopProcessPath = host,
                            AuxBinaryPath = File.Exists(cliExe) ? cliExe : "",
                            InstallDir = m.rootDir,
                            Source = "Windows AppModel 包注册表",
                        });
                    }
                }
            }
            catch (Exception e)
            {
                AgentLog.Warn("InstalledAppLocator AppModel query error: " + e.Message);
            }
        }
    }
}
