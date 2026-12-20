#requires -Version 7.4
# Exercise the developer-mode handler and preference restoration without a game or user profile.
$ErrorActionPreference = 'Stop'
$src = Join-Path $PSScriptRoot '../RimAgent/Source'
$debugSource = Get-Content -LiteralPath "$src/Actions/DebugActions.cs" -Raw
$codec = Get-Content -LiteralPath "$src/Core/JsonCodec.cs" -Raw
$mode = $debugSource.Substring(0, $debugSource.IndexOf('public static object BuildComms('))
$statusStart = $debugSource.IndexOf('public static object Status(')
$mode += $debugSource.Substring($statusStart, $debugSource.IndexOf('public static object Build(') - $statusStart)
$fixtures = @'
        private static object ConsoleInfo(Building_CommsConsole b) => new { mapId = b.Map.uniqueID, thingId = b.ThingID };
    }
    static class ActionResult {
        public static object Ok(string message, object data) => data;
        public static object Fail(string message, object data = null) => message;
    }
}
namespace HarmonyLib { class HarmonyPatch: Attribute { public HarmonyPatch(Type t, string s) {} } }
namespace LudeonTK { class Dialog_DevPalette {} }
namespace RimWorld {
    static class DevModePermanentlyDisabledUtility { public static bool Disabled; }
    class Faction { public static readonly Faction OfPlayer = new(); }
    class Building_CommsConsole {
        public bool Spawned = true;
        public Map Map;
        public Faction Faction = Faction.OfPlayer;
        public string ThingID = "console";
    }
}
namespace Verse {
    class Map {
        public int uniqueID;
        public Map listerThings => this;
        public List<Building_CommsConsole> AllThings = new();
    }
    static class DebugSettings { public static bool godMode = false; }
    static class Find { public static WindowStack WindowStack = new(); }
    class WindowStack {
        public bool IsOpen(Type t) => false;
    }
    public class PrefsData { public bool devMode, logVerbose, resetModsConfigOnCrash; }
    static class Prefs {
        public static PrefsData State = new();
        public static bool DevMode {
            get => State.devMode;
            set {
                State.devMode = value;
                if (!value) { State.logVerbose = false; State.resetModsConfigOnCrash = true; }
            }
        }
        public static bool LogVerbose {get => State.logVerbose; set => State.logVerbose = value;}
        public static bool ResetModsConfigOnCrash {get => State.resetModsConfigOnCrash; set => State.resetModsConfigOnCrash = value;}
        public static void Save() {}
    }
}
namespace RimAgent.Actions {
    using System.Reflection;
    public class DebugModeCheck {
        static int count;
        static void Check(bool ok, string name) {
            if (!ok) throw new Exception("Failed: " + name);
            count++;
        }
        static object Set(bool enabled, Map map = null) =>
            DebugActions.SetMode(map, JsonSerializer.SerializeToElement(new { enabled }));

        public static int Run() {
            var status = JsonSerializer.SerializeToElement(DebugActions.Status(null), JsonCodec.Options);
            Check(!status.GetProperty("devMode").GetBoolean() &&
                !status.TryGetProperty("authorized", out _) && !status.TryGetProperty("buildUsed", out _) &&
                !status.TryGetProperty("playerMessages", out _), "status only reports game state");
            DevModePermanentlyDisabledUtility.Disabled = true;
            Check(Set(true) is string && !Prefs.DevMode, "permanent opt-out");
            DevModePermanentlyDisabledUtility.Disabled = false;
            Check(DebugActions.SetMode(null, JsonSerializer.SerializeToElement(new { enabled = "invalid" })) is string &&
                !Prefs.DevMode, "invalid inputs leave preferences untouched");

            var preview = DebugActions.SetMode(null, JsonSerializer.SerializeToElement(new { enabled = true, preview = true }));
            Check(!(preview is string) && !Prefs.DevMode, "mode preview is read-only");
            for (int i=0; i<3; i++) {
                Check(!(Set(true) is string) && Prefs.DevMode, "direct enable");
                Check(!(Set(true) is string) && Prefs.DevMode, "idempotent enable");
                Check(!(Set(false) is string) && !Prefs.DevMode, "direct disable");
            }
            Set(true);
            var patch = typeof(DebugActions).GetNestedType("SavePlayerPreferences",BindingFlags.NonPublic);
            var flags = BindingFlags.NonPublic | BindingFlags.Static;
            object[] args = {Prefs.State, null};
            patch.GetMethod("Prefix",flags).Invoke(null,args);
            Check(!Prefs.DevMode, "save original preferences");
            patch.GetMethod("Finalizer",flags).Invoke(null,args);
            Check(Prefs.DevMode, "restore temporary state");
            DebugSettings.godMode = true;
            Check(Set(false) is string && Prefs.DevMode, "do not close mode under an active god tool");
            DebugSettings.godMode = false;
            DebugActions.OnUnload();
            Check(!Prefs.DevMode, "restore on unload");

            Prefs.DevMode = Prefs.LogVerbose = true;
            Prefs.ResetModsConfigOnCrash = false;
            Set(false);
            Check(!Prefs.DevMode, "mode off with original mode on");
            DebugActions.OnUnload();
            Check(Prefs.DevMode && Prefs.LogVerbose && !Prefs.ResetModsConfigOnCrash, "restore original developer settings");

            var a = new Map { uniqueID = 11 };
            var b = new Map { uniqueID = 22 };
            var console = new Building_CommsConsole { Map = a };
            a.AllThings.Add(console);
            typeof(DebugActions).GetField("lastConsole", flags).SetValue(null, console);
            var other = JsonSerializer.SerializeToElement(Set(false, b), JsonCodec.Options);
            Check(other.GetProperty("mapId").GetInt32() == 22 && !other.TryGetProperty("console", out _) &&
                other.GetProperty("consoles").GetArrayLength() == 0, "mode change returned a console from another map");
            Check(DebugActions.Status(b, console.ThingID) is string, "console lookup escaped the requested map");
            var local = JsonSerializer.SerializeToElement(Set(true, a), JsonCodec.Options);
            Check(local.GetProperty("console").GetProperty("mapId").GetInt32() == 11 &&
                local.GetProperty("consoles").GetArrayLength() == 1, "missing local player console");
            console.Faction = new Faction();
            var foreign = JsonSerializer.SerializeToElement(Set(true, a), JsonCodec.Options);
            Check(!foreign.TryGetProperty("console", out _) && foreign.GetProperty("consoles").GetArrayLength() == 0,
                "foreign console disclosed after ownership changed");
            DebugActions.OnUnload();
            return count;
        }
    }
}
'@
$source = $mode + $fixtures
$source += [Environment]::NewLine + 'namespace RimAgent.Core {' + [Environment]::NewLine +
    $codec.Substring(0, $codec.IndexOf('namespace RimAgent.Core')) +
    $codec.Substring($codec.IndexOf('internal static class JsonCodec'))
Add-Type -TypeDefinition $source -Language CSharp
$count = [RimAgent.Actions.DebugModeCheck]::Run()
Write-Output "[PASS] Direct debug calls and preference restoration ($count headless checks)"
