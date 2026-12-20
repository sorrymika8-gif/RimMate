#requires -Version 7.4
# Run in a fresh pwsh. Exercise production matching and live pawn prompts with
# in-memory substitutions. No Unity, desktop profile or real prompt files.
$ErrorActionPreference = 'Stop'
$core = Join-Path $PSScriptRoot '..\RimAgent\Source\Core'
$source = Get-Content -LiteralPath (Join-Path $core 'CharacterModRegistry.cs') -Raw
$stats = Get-Content -LiteralPath (Join-Path $core 'AgentPawnStats.cs') -Raw
function Get-CharacterMethod([string]$code, [string]$first) {
    $i = $code.IndexOf($first, [StringComparison]::Ordinal)
    if ($i -lt 0) { throw "Missing method $first" }
    $j = $code.IndexOf("`n        }", $i, [StringComparison]::Ordinal)
    if ($j -lt 0) { throw "Missing closing brace for $first" }
    return $code.Substring($i, $j + 10 - $i)
}
$identity = Get-CharacterMethod $source 'public static string ResolveTargetAgentId'
$resolve = Get-CharacterMethod $source 'public static AgentCharacterDef ResolveForAgent'
$enumerate = Get-CharacterMethod $stats 'internal static IEnumerable<Pawn> EnumeratePlayerPawns'
$rescale = Get-CharacterMethod $stats 'private static void RescaleInjuries'
$commit = Get-CharacterMethod $stats 'public static void ApplyRuntimeChanges'
$unbind = Get-CharacterMethod $stats 'public static void HandlePawnUnbound'
$skill = Get-CharacterMethod $source 'public static string BuildSkillSystemPromptSection'
$fixtures=@'
using System;
using System.Collections.Generic;
using System.Linq;

namespace CharacterChecks {
public class AgentCharacterDef { public string characterId, preferredAgentId, preferredHarnessKind, defName, systemPrompt, displayName, raceDefName, defaultPawnName; }
public class RimAgentConfigData {
    public PawnMultiplierConfig PawnMultipliers = new PawnMultiplierConfig();
}
public static class AgentConfig { public static RimAgentConfigData Current=new RimAgentConfigData(); public static void Save() {} }
public class PawnMultiplierConfig { public bool Enabled=true; public float HealthScale=30f; public void Clamp() {} }
public enum ProgramState { Playing }
public static class Current { public static ProgramState ProgramState=ProgramState.Playing; }
public static class Mathf { public static float Max(float a,float b)=>Math.Max(a,b); }
public class Hediff { public float Severity=60f; }
public class Hediff_Injury : Hediff { public object Part; }
public class InjurySet {
    public List<Hediff> hediffs = new List<Hediff> {new Hediff_Injury{Part=new object()}, new Hediff_Injury(), new Hediff()};
    public void DirtyCache() {}
}
public class Health { public InjurySet hediffSet=new InjurySet(); }
public class Pawn {
    public bool Dead, Bound;
    public string id;
    public Health health=new Health();
    public float Wound=>health.hediffSet.hediffs[0].Severity;
}
public static class PawnResolver {
    public static readonly List<Pawn> Known = new List<Pawn> {
        new Pawn{id="world",Bound=true}, new Pawn{id="corpse",Dead=true,Bound=true}, new Pawn{id="caravan"}
    };
    public static List<Pawn> ListAllKnownColonists()=>Known;
}
public static class CheckPrompts {
    static object Sync=new object();
    static List<AgentCharacterDef> Registered=new List<AgentCharacterDef>();
    static float committedHealthScale=30f;
    static void ClearAllStatCaches() {}
    static void ClearStatCachesForPawn(Pawn p) {}
    static bool AppliesTo(Pawn p)=>p.Bound && AgentConfig.Current.PawnMultipliers.Enabled;
    static bool MatchesTargetScope(Pawn p)=>p.Bound;
    public static int Count;
    static void Check(bool ok,string message) {
        if (!ok) throw new Exception(message);
        Count++;
    }
    public static void Run() {
        var gemini=new AgentCharacterDef {characterId="gemini",preferredAgentId="default",preferredHarnessKind="antigravity",systemPrompt="cat"};
        var deepseek=new AgentCharacterDef {characterId="deepseek",preferredAgentId="deepseek",preferredHarnessKind="dsh",systemPrompt="whale"};
        var gpt=new AgentCharacterDef {characterId="gpt",preferredAgentId="gpt",preferredHarnessKind="codex",systemPrompt="dragon"};
        Check(ResolveForAgent("default")==null,"empty registry");
        Registered.Add(gpt);
        Check(ResolveForAgent("default")==null && ResolveTargetAgentId(gpt)=="gpt","no implicit default");
        Check(ResolveForAgent("GPT")==gpt && ResolveForAgent("custom")==null, "explicit slot only");
        Check(ResolveForAgent("deepseek")==null && ResolveForAgent("other")==null, "unrelated client claimed");
        var ambiguous = new AgentCharacterDef { characterId="other", preferredAgentId="gpt" };
        Registered.Add(ambiguous);
        Check(ResolveForAgent("gpt")==null, "ambiguous ID must not select the first character");
        Registered.Remove(ambiguous);
        Check(BuildSkillSystemPromptSection("gpt","codex").Contains("agentId=`gpt`"), "solo codex ID");
        Check(BuildSkillSystemPromptSection("custom","codex").Contains("agentId=`custom`"), "custom codex ID");
        Check(!BuildSkillSystemPromptSection("deepseek","dsh").Contains("dragon"), "mismatched skill");
        Registered.Insert(0, deepseek);
        Check(ResolveForAgent("default")==null, "two named personas cannot occupy an unrelated default slot");
        var guide = BuildSkillSystemPromptSection("default","antigravity");
        Check(guide.Contains("myAgent.systemPrompt") && guide.Contains("persona_changed")
            && !guide.Contains("dragon") && !guide.Contains("whale"), "only live pawn prompts, never static presets");
        Registered.Insert(0, gemini);
        Check(ResolveForAgent("default")==gemini && ResolveForAgent("gpt")==gpt && ResolveForAgent("deepseek")==deepseek, "multi");
        Check(ResolveForAgent("custom")==null && ResolveForAgent("other")==null,"harness");
        Check(!BuildSkillSystemPromptSection("gpt","codex").Contains("dragon"), "static preset pinned to skill");
        Check(string.Join(",",EnumeratePlayerPawns().Select(p=>p.id))=="world,caravan","world + caravan retained, dead excluded");
        Pawn world = PawnResolver.Known[0];
        AgentConfig.Current.PawnMultipliers.HealthScale=7.5f;
        ApplyRuntimeChanges(false);
        Check(world.Wound==60f, "preview must not rescale injuries");
        ApplyRuntimeChanges(true);
        Check(world.Wound==15f, "off-map wound should scale by 7.5 / 30");
        Check(PawnResolver.Known[1].Wound==60f && PawnResolver.Known[2].Wound==60f, "dead and unbound isolation");
        Check(world.health.hediffSet.hediffs.Skip(1).All(h=>h.Severity==60f), "non-injury and missing part isolation");
        ApplyRuntimeChanges(true);
        HandlePawnUnbound(world, 7.5f);
        Check(world.Wound==15f, "repeated commit and partial unbinding preserve severity");
        world.Bound=false;
        HandlePawnUnbound(world, 7.5f);
        Check(Math.Abs(world.Wound-2f)<0.001f, "final unbind returns to 1x");
    }
'@
$methods = $identity, $resolve, $enumerate, $skill, $rescale, $commit, $unbind
Add-Type -TypeDefinition ($fixtures + "`n" + ($methods -join "`n") + "`n}}")
[CharacterChecks.CheckPrompts]::Run()
Write-Output "[PASS] Character registry and live persona ($([CharacterChecks.CheckPrompts]::Count) assertions)"
