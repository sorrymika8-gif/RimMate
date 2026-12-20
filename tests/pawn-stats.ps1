#requires -Version 7.4
# Exercise the production projectile and stat-card patches without a game process.
$ErrorActionPreference = 'Stop'
$core = Join-Path $PSScriptRoot '..\RimAgent\Source\Core'
$stats = Get-Content -LiteralPath (Join-Path $core 'AgentPawnStats.cs') -Raw
$config = Get-Content -LiteralPath (Join-Path $core 'AgentConfig.cs') -Raw

function Get-StatSection([string]$source, [string]$declaration) {
    $pattern = "(?ms)^(?<indent> +)" + [regex]::Escape($declaration) + "\b.*?^\k<indent>}"
    $found = [regex]::Matches($source, $pattern)
    if ($found.Count -ne 1) { throw "Expected one declaration of $declaration" }
    $found[0].Value
}

Add-Type -TypeDefinition @"
using System;
using System.Linq;
using System.Collections.Generic;
using System.Globalization;
namespace StatChecks {
    $(Get-StatSection $config 'public sealed class PawnMultiplierConfig')
    static class AgentConfig {
        public static readonly Settings Current = new Settings();
        public class Settings { public PawnMultiplierConfig PawnMultipliers = new(); }
    }
    class Pawn {
        public string ThingID => "pawn";
        public float HealthScale => 30;
        public Pawn Faction => this;
        public Pawn def => this;
        public bool isPlayer = true;
        public bool KeepWhenUnbound;
    }
    class ColonySession {
        public bool Bound = true;
        public ColonySession Agents => this;
        public bool IsPawnBoundFast(string id) => Bound && id == "pawn";
    }
    static class RuntimeHost { public static readonly ColonySession ActiveColony = new(); }
    static class CharacterModRegistry {
        public static bool KeepsMultipliersWhenUnboundFast(Pawn p) => p.KeepWhenUnbound;
    }
    static class AgentPawnStats {
        $(Get-StatSection $stats 'public static bool AppliesTo')
        $(Get-StatSection $stats 'private static bool MatchesTargetScope')
        $(Get-StatSection $stats 'public static float GetOutgoingDamageMultiplier')
    }
    class Projectile { public object Launcher; }
    static class Mathf {
        public static int RoundToInt(float value) => (int)Math.Round(value);
        public static int Max(int a, int b) => Math.Max(a, b);
        public static bool Approximately(float a, float b) => Math.Abs(a-b) < 0.00001f;
        public static string ToStringPercent(this float value) =>
            (value * 100).ToString("0.##", CultureInfo.InvariantCulture) + "%";
    }
    static class StatCategoryDefOf { public const int PawnHealth = 1, PawnCombat = 2; }
    record StatDrawEntry(int Category, string Name, string Value, string Report, int Priority);
    $(Get-StatSection $stats 'internal static class ProjectileDamageAmountPatch')
    $(Get-StatSection $stats 'internal static class PawnSpecialDisplayStatsPatch')

    public static class Test {
        public static int Run() {
            var pawn = new Pawn();
            var cfg = AgentConfig.Current.PawnMultipliers;
            var vanilla = new StatDrawEntry(0, "original", "", "", 0);
            int count = 0;
            void Check(string scenario, int expectedDamage, string expectedValue, bool active = true) {
                int damage = 10;
                ProjectileDamageAmountPatch.Postfix(new Projectile { Launcher = pawn }, ref damage);
                var rows = PawnSpecialDisplayStatsPatch.Postfix(new[] { vanilla }, pawn).ToArray();
                var combat = rows.SingleOrDefault(row => row.Category == StatCategoryDefOf.PawnCombat);
                if (damage != expectedDamage || combat?.Value != expectedValue ||
                    !ReferenceEquals(rows.First(), vanilla) ||
                    rows.Any(row => row.Category == StatCategoryDefOf.PawnHealth) != active)
                    throw new Exception(scenario + " damage=" + damage + " display=" + combat?.Value);
                count++;
            }
            Check("default", 10, null);
            cfg.RangedDamage = 2;
            Check("override on default", 20, "2x (200%)");
            cfg.OutgoingDamage = 3;
            Check("override beats general", 20, "2x (200%)");
            cfg.RangedDamage = 1;
            Check("explicit 1x hides row", 10, null);
            cfg.RangedDamage = null;
            cfg.MeleeDamage = 5;
            Check("melee override is independent", 30, "3x (300%)");
            cfg.RangedDamage = 0.5f;
            Check("fractional override", 5, "0.5x (50%)");
            cfg.Enabled = false;
            Check("disabled", 10, null, false);
            cfg.Enabled = true;
            RuntimeHost.ActiveColony.Bound = false;
            Check("unbound", 10, null, false);
            pawn.KeepWhenUnbound = true;
            Check("character opt-in", 5, "0.5x (50%)");
            pawn.isPlayer = false;
            Check("non-player", 10, null, false);
            pawn.isPlayer = true;
            cfg.ApplyCompanionBoostPreset();
            Check("preset clears overrides", 15, "1.5x (150%)");
            return count;
        }
    }
}
"@
$count = [StatChecks.Test]::Run()
Write-Output "[PASS] Ranged damage and pawn stat card ($count headless scenarios)"
