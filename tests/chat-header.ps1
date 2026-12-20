#requires -Version 7.4
# Exercise the two chat headers without loading the game.
$ErrorActionPreference = 'Stop'
$source = Get-Content -LiteralPath "$PSScriptRoot/../RimAgent/Source/UI/ChatRoomWindow.cs" -Raw
$titleStart = $source.IndexOf('private void DrawTitleBarAndDragHandle(')
$title = $source.Substring($titleStart, $source.IndexOf('private void HandleTitleBarDrag(') - $titleStart)
$fixtures = @'
using System;
using System.Collections.Generic;
public class ChatHeaderTest {
    record struct Rect(float x, float y, float width, float height) { public float xMax => x + width; }
    record struct Color(float r, float g, float b, float a = 1f) { public static Color white => default; }
    enum TextAnchor { MiddleLeft, UpperLeft }
    enum GameFont { Tiny, Small }
    static class GUI { public static Color color; }
    static class Text {
        public static GameFont Font;
        public static TextAnchor Anchor;
        public static Rect CalcSize(string s) => new(s.Length * 13, 0, 0, 0);
    }
    static class Widgets {
        public static List<(Rect rect, string label)> Buttons = new();
        public static string Click;
        public static bool ButtonText(Rect rect, string label) { Buttons.Add((rect, label)); return label == Click; }
        public static void DrawBoxSolid(Rect r, Color c) {}
        public static void Label(Rect r, string s) { Check(Text.CalcSize(s).x <= r.width, "title clipped"); }
    }
    static class Mouse { public static bool IsOver(Rect r) => false; }
    static class TooltipHandler { public static void TipRegion(Rect r, string s) {} }
    static class AgentConfig {
        public static Config Current = new();
        public class Config { public bool ShowAgentRoomBubbles; }
        public static int Saves;
        public static void Save() => Saves++;
    }
    static class ChatRoomService {
        public const string RoomAgents = "agents", RoomColony = "colony";
    }
    string currentRoom;
    bool inputActive, isDraggingWindow = false, requestReplyOnce;
    int logs;
    void ExitInputMode() => inputActive = false;
    void OpenRimTalkDebugWindow() => logs++;
    void HandleTitleBarDrag(Rect drag) {
        float right = drag.xMax;
        foreach (var (b, _) in Widgets.Buttons) {
            Check(b.x > right && b.xMax <= 388, "overlapping or clipped button");
            right = b.xMax;
        }
        Check(right == 380 && Widgets.Buttons[0].rect.x == drag.xMax + 2, "unused space in header");
    }
'@
$cases = @'
    static void Check(bool ok, string why) { if (!ok) throw new Exception(why); }
    public void Run() {
        void Draw(string room, string click) {
            currentRoom = room;
            Widgets.Click = click;
            inputActive = true;
            Widgets.Buttons.Clear();
            DrawTitleBarAndDragHandle(new Rect(0,0,388,26));
            Check((!inputActive || click == "仅发送") && Widgets.Buttons.Count == 2, "chat focus or controls");
            Check(Widgets.Buttons[^1].label == "日志", "missing log button");
        }
        Draw("agents", "气泡:关");
        Check(AgentConfig.Current.ShowAgentRoomBubbles && AgentConfig.Saves == 1, "bubble toggle failed");
        Draw("agents", "日志");
        Check(Widgets.Buttons[0].label == "气泡:开" && logs == 1, "agents header");
        Draw("colony", "仅发送");
        Check(requestReplyOnce, "colony opt-in failed");
        Draw("colony", "日志");
        Check(logs == 2 && AgentConfig.Saves == 1, "colony header");
    }
}
'@
Add-Type -TypeDefinition ($fixtures + [Environment]::NewLine + $title + $cases)
[ChatHeaderTest]::new().Run()
Write-Output '[PASS] Bubble toggle, logs, chat focus and minimum-size header layout in both rooms'

# Compile the real recipient resolver with a small roster. No game or mod configuration is used.
$domain = Get-Content -LiteralPath "$PSScriptRoot/../RimAgent/Source/Domain/ChatRoomService.cs" -Raw
$classes = $domain.Substring($domain.IndexOf('internal sealed class ChatRoomMember'))
$classes = $classes.Substring(0, $classes.IndexOf('private static readonly ConcurrentDictionary'))
$resolver = $domain.Substring($domain.IndexOf('public static MentionResolution ResolveMentions('))
$resolver = $resolver.Substring(0, $resolver.IndexOf('/// <summary>'))
$roster = @'
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
class Pawn {
    public string ThingID, LabelShort, ToStringFull;
    public Pawn Name => this;
}
class ColonySession {
    public ColonySession Agents => this;
    public ColonySession Profile => this;
    public ColonySession Get(string id) => new ColonySession();
    public string CharacterId => "model";
    public string FallbackName => "alias";
}
class CharacterModRegistry {
    public string characterId = "model";
    public List<string> mentionAliases = new() { "pet" };
    public static CharacterModRegistry[] All = { new CharacterModRegistry() };
}
'@
$checks = @'
    private static List<ChatRoomMember> ListMembers(ColonySession session, string room, bool all) {
        var result = new List<ChatRoomMember>();
        foreach (string id in new[] { "a", "ab", "all", "name with space" }) {
            result.Add(new ChatRoomMember {
                Key = "agent:" + id, MentionToken = "agent:" + Uri.EscapeDataString(id),
                Role = "agent", DisplayName = "shared", AgentId = id,
            });
        }
        if (room == "colony") {
            var pawn = new Pawn { ThingID = "Human1", LabelShort = "shared", ToStringFull = "shared 1" };
            result.Add(new ChatRoomMember {
                Key = "pawn:Human1", MentionToken = "pawn:Human1", DisplayName = "shared",
                PawnThingId = pawn.ThingID, Pawn = pawn,
            });
        }
        return result;
    }
}
public class RoutingCases {
    static void Check(bool ok, string what) { if (!ok) throw new Exception(what); }
    public static void Run() {
        var s = new ColonySession();
        MentionResolution Resolve(string text, string[] explicitTargets = null, bool parse = true) =>
            ChatRoomService.ResolveMentions(s, "colony", text, explicitTargets, parse);
        var a = Resolve("引用 @所有人", new[] { "agent:a" });
        Check(!a.MentionAll && a.AgentIds.Single() == "a", "body expanded recipient set");
        Check(Resolve("@all").AgentIds.Single() == "all", "reserved alias shadowed stable id");
        Check(Resolve("@agent:name%20with%20space").AgentIds.Single() == "name with space", "escaped id lost");
        Check(Resolve("@pawn:Human1").Colonists.Single().ThingID == "Human1", "pawn id was not preserved");
        Check(Resolve("@shared").Candidates["shared"].Length == 5, "ambiguous namesake was silently selected");
        Check(Resolve("@pet").Candidates["pet"].Length == 4, "character alias silently selected");
        Check(Resolve("@alias").Candidates["alias"].Length == 0, "outdated pawn name still routed");
        Check(!ChatRoomService.ContainsMention("@agent:ab", "agent:a"), "agent ID prefix suppressed a different mention");
        Check(!ChatRoomService.ContainsMention("@pawn:Human10", "pawn:Human1"), "pawn ID prefix suppressed a different mention");
        Check(ChatRoomService.ContainsMention("请 @agent:a，看看", "agent:a"), "existing mention would be duplicated");
        Check(Resolve("@agent:no-such-id").Unresolved.Count == 1, "unknown recipient became a broadcast");
        Check(Resolve("@shar").Unresolved.Count == 1, "prefix became an exact match");
        Check(!Resolve("@所有人", parse:false).HasAnyExplicitTarget, "disabled parsing still active");
        Check(Resolve("@所有人").MentionAll, "explicit broadcast missing");
        Check(Resolve("@a @ab @a").AgentIds.SequenceEqual(new[] { "a", "ab" }), "deduplication lost route");
    }
}
'@
Add-Type -TypeDefinition ($roster + [Environment]::NewLine + $classes + $resolver + $checks)
[RoutingCases]::Run()
Write-Output '[PASS] Stable IDs, ambiguous names, unknown recipients, parsing and explicit delivery'
