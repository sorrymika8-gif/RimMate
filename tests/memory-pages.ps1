#requires -Version 7.4
# Run in a fresh pwsh. Use the production store and event routing, with a private log directory.
$ErrorActionPreference = 'Stop'
$source = Join-Path $PSScriptRoot '../RimAgent/Source'
$http = Get-Content -LiteralPath "$source/Transport/HttpServer.cs" -Raw
$start = $http.IndexOf('public static bool ShouldDeliver(')
$delivery = $http.Substring($start, $http.IndexOf('private static bool ShouldDeliver(') - $start)
$fixture = @'
using System;
using System.IO;
using System.Linq;
using RimAgent.Memory;
namespace Verse {
    public class Clock { public int TicksGame => 0; }
    public static class Find { public static Clock TickManager => null; }
    public static class Log { public static void Warning(string message) => throw new Exception(message); }
}
namespace RimAgent.Core { public static class AgentConfig { public static string RootDir; } }
namespace RimAgent.Transport { static class HttpServer {
'@ + $delivery + @'
}}
public static class HistoryChecks {
    public static void Run(string path) {
        RimAgent.Core.AgentConfig.RootDir = path;
        var store = new MemoryStore("check");
        for (int i = 1; i <= 400; i++)
            store.AppendEvent(new EventRecord { Seq = i, Type = "letter", AgentId = i % 2 == 0 ? "b" : "a", SessionId = "first" });
        store.AppendEvent(new EventRecord { Seq = 401, Type = "heartbeat" });
        var file = Path.Combine(path, "memory", "check", "events.jsonl");
        if (File.ReadLines(file).Count() != 400) throw new Exception("Heartbeat reached the log");
        CheckPage(store, 200, 0, 201, 200);
        CheckPage(store, 200, 200, 1, 200);
        CheckPage(store, 200, 400, 0, 0);
        CheckPage(store, 401, 0, 1, 400);
        store.AppendEvent(new EventRecord { Seq = 402, Type = "letter", SessionId = "second" });
        store.AppendEvent(new EventRecord { Seq = 403, Type = "HEARTBEAT" });
        CheckPage(store, 200, 400, 1, 1);
        CheckFiltered(store);
        File.AppendAllText(file, "{\"seq\":404,\"type\":\"heartbeat\"}\n");
        var loaded = new MemoryStore("check");
        CheckPage(loaded, 200, 400, 1, 1);
        CheckPage(loaded, 1, 0, 402, 1);
        CheckFiltered(loaded);
        var chat = loaded.AppendChat("agent", "test", "heartbeat", room:"agents");
        if (loaded.ChatVersion != 1 || loaded.FindChat(chat.Id)?.Text != "heartbeat")
            throw new Exception("Event filtering affected chat");
    }
    static void CheckPage(MemoryStore store, int limit, int offset, int first, int count) {
        var actual = store.GetRecentEvents(limit, offset).Select(e => e.Seq);
        if (!actual.SequenceEqual(Enumerable.Range(first, count).Select(n => (long)n)))
            throw new Exception($"History drift at limit={limit} offset={offset}");
    }
    static void CheckFiltered(MemoryStore store) {
        var page = store.GetRecentEvents(100, 100, "first", "a");
        if (!page.Select(e => e.Seq).SequenceEqual(Enumerable.Range(0,100).Select(n => 2L*n+1)))
            throw new Exception("Filtered page crossed a session or agent boundary");
    }
}
'@
$root = [IO.Directory]::CreateTempSubdirectory('rimagent-history-').FullName
try {
    $test = Join-Path $root 'HistoryChecks.cs'
    Set-Content -LiteralPath $test -Value $fixture -Encoding utf8
    Add-Type -Path "$source/Core/JsonCodec.cs","$source/Memory/MemoryStore.cs",$test
    [HistoryChecks]::Run($root)
    Write-Output '[PASS] Event history across the 400-row cache boundary, heartbeat, filters, reload and chat'
} finally {
    $dir = (Resolve-Path -LiteralPath $root).ProviderPath
    if ($dir -eq $root -and [IO.Path]::GetFileName($dir) -like 'rimagent-history-*' -and !(Get-Item -LiteralPath $dir).LinkType) {
        Remove-Item -LiteralPath $dir -Recurse -Force
    }
}
