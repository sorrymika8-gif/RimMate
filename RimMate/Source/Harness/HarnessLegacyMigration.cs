using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using RimMate.Core;

namespace RimMate.Harness
{
    internal static partial class HarnessManager
    {
        // The old name is not unique. Only an explicit install can adopt a registration
        // and only with the old ownership marker AND a matching content digest.
        private const string LegacyMarker = ".rimagent-managed";
        private static Regex LegacyCodexBlock => new Regex(ManagedCodexBlock.ToString().Replace("rimmate", "rimagent"));

        private static bool IsLegacyDshPatch(string yaml)
        {
            if (yaml == null || !yaml.StartsWith("# rimagent-managed sha256=", StringComparison.Ordinal)) return false;
            int line = yaml.IndexOf('\n');
            if (line < 0) return false;
            string body = yaml.Substring(line + 1);
            return yaml.Substring(0, line).TrimEnd('\r') == "# rimagent-managed sha256=" + Digest(body)
                && body.StartsWith("- insert:\n    - id: mcp-rimagent\n", StringComparison.Ordinal)
                && body.Contains("\n    - id: rimagent-dsh-autoconnect-")
                && Regex.Matches(body, @"(?m)^    - id: ").Count == 2 && Regex.Matches(body, @"(?m)^- ").Count == 1;
        }

        private static bool ArchiveLegacyAntigravity(IntegrationFiles files)
        {
            string dir = Path.Combine(Path.GetDirectoryName(AntigravityPluginDir), "rimagent");
            string path = Path.Combine(dir, LegacyMarker);
            if (!File.Exists(path)) return false;
            string marker = ReadRegistration(path);
            using var doc = JsonCodec.ParseDoc(marker);
            var root = doc.RootElement;
            if (JsonCodec.GetStr(root, "managedBy") != "rimagent.core" ||
                !string.Equals(JsonCodec.GetStr(root, "managedPluginDir"), dir, StringComparison.OrdinalIgnoreCase) ||
                !root.TryGetProperty("hashes", out var hashes))
                throw new IOException("无法确认旧版 Antigravity 插件来源，已保留原文件");
            var originals = new Dictionary<string, string>();
            foreach (string name in PluginFiles)
            {
                string text = ReadRegistration(Path.Combine(dir, name));
                if (JsonCodec.GetStr(hashes, name) != Digest(text))
                    throw new IOException("旧版 Antigravity 插件已被修改，已保留 " + name);
                originals.Add(name, text);
            }
            originals.Add(LegacyMarker, marker);
            files.Archive(dir, originals);
            return true;
        }

        private static bool ArchiveLegacySkill(IntegrationFiles files)
        {
            string path = Path.Combine(CodexSkillDir, LegacyMarker);
            if (!File.Exists(path) || File.Exists(CodexSkillMarkerPath)) return false;
            string marker = ReadRegistration(path);
            string text = ReadRegistration(CodexSkillPath);
            if (marker.Trim() != "managedBy=rimagent.core\nsha256=" + Digest(text))
                throw new IOException("旧版 rimworld-play 技能有本地改动，已保留原文件");
            files.Archive(CodexSkillDir, new Dictionary<string, string> { ["SKILL.md"] = text, [LegacyMarker] = marker });
            return true;
        }

        private static string ReadRegistration(string path)
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("检测到链接，未迁移 " + path);
            return File.ReadAllText(path, new UTF8Encoding(false, true));
        }

        // A plugin or skill consists of multiple files. Archive only the known files
        // outside discovery folders. Leave custom additions and running binaries alone.
        private sealed class IntegrationFiles : IDisposable
        {
            private readonly Stack<Action> rollback = new Stack<Action>();

            public void EnsureDirectory(string path)
            {
                if (Directory.Exists(path)) return;
                string parent = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(parent)) EnsureDirectory(parent);
                Directory.CreateDirectory(path);
                rollback.Push(() => DeleteIfEmpty(path));
            }

            public void TrackNewBridge(string path) => rollback.Push(() =>
            {
                if (File.Exists(path) && IsStagedBridge(path)) File.Delete(path);
            });

            public void Archive(string dir, Dictionary<string, string> originals)
            {
                string parent = Path.GetDirectoryName(Path.GetDirectoryName(dir));
                string backup = Path.Combine(parent, ".rimmate-backup-" + Guid.NewGuid().ToString("N"));
                foreach (var file in originals)
                {
                    string path = Path.Combine(dir, file.Key);
                    for (string p = Path.GetDirectoryName(path); p != parent; p = Path.GetDirectoryName(p))
                        if ((File.GetAttributes(p) & FileAttributes.ReparsePoint) != 0)
                            throw new IOException("检测到链接，未迁移 " + path);
                    string dest = Path.Combine(backup, file.Key);
                    EnsureDirectory(Path.GetDirectoryName(dest));
                    if (ReadRegistration(path) != file.Value)
                        throw new IOException("旧版配置正在被修改，已停止迁移");
                    File.Move(path, dest);
                    rollback.Push(() => File.Move(dest, path));
                }
                AgentLog.Info("Legacy registration backup: " + backup);
            }

            public bool Write(string path, string content)
            {
                string previous = File.Exists(path) ? ReadRegistration(path) : null;
                EnsureDirectory(Path.GetDirectoryName(path));
                ReplaceText(path, previous, content);
                if (previous == content) return false;
                rollback.Push(() =>
                {
                    if (previous != null) ReplaceText(path, content, previous);
                    else if (ReadRegistration(path) == content) File.Delete(path);
                });
                return true;
            }

            public void Commit() => rollback.Clear();

            public void Dispose()
            {
                while (rollback.Count > 0)
                {
                    try { rollback.Pop()(); }
                    catch (Exception e) { AgentLog.Warn("Registration rollback failed: " + e.Message); }
                }
            }
        }
    }
}
