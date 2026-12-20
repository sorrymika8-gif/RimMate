# Run with pwsh in a fresh process. Compile the actual state classes without RimWorld.
$ErrorActionPreference = 'Stop'
$src = Join-Path (Split-Path -Parent $PSScriptRoot) 'RimAgent/Source'
$cases = @"
namespace RimAgent.Harness {
    public static class ConnectionCases {
        public static void Run() {
            var c = new HarnessConnections();
            var p = new Domain.AgentPresence();
            void Check(bool pass, string message) {
                if (!pass) throw new System.Exception(message);
            }
            Check(!p.IsOnline && c.State("a", false) == "idle", "new load inherited presence");
            c.Begin("a", 0); c.Begin("b", 0);
            Check(c.State("a", false) == "connecting", "process start is not agent contact");
            Check(c.Poll("a", false, 29999) == 0, "premature retry");
            Check(c.Poll("a", false, 30000) == 1, "missing first retry");
            Check(c.Poll("a", false, 30000) == 0, "duplicate retry");
            Check(c.Poll("b", true, 30000) == 0 && c.State("b", true) == "connected", "isolation");
            Check(c.Poll("a", false, 89999) == 0 && c.Poll("a", false, 90000) == 2, "backoff 2");
            Check(c.Poll("a", false, 209999) == 0 && c.Poll("a", false, 210000) == 3, "backoff 3");
            Check(c.Poll("a", false, 330000) == -1 && c.Poll("a", false, 900000) == 0, "bounded timeout");
            Check(c.State("a", false) == "unconfirmed", "missing timeout state");
            Check(c.Poll("a", true, 900001) == 0 && c.State("a", true) == "connected", "late confirmation");
            Check(c.State("b", false) == "offline" && c.Poll("b", false, 900002) == 0, "no unsolicited restart");
            c.Begin("b", 900003);
            Check(c.Poll("b", false, 930003) == 1, "manual retry");
            c.Begin("custom", 10, "1,2");
            Check(c.Poll("custom", false, 1010) == 1 && c.Poll("custom", false, 3010) == 2, "custom retry");
            c.Poll("custom", true, 3011);
            Check(c.Poll("custom", false, 3012, true) == 0 && c.Poll("custom", false, 4012, true) == 1, "reconnect");
            c.Begin("no", 0, "");
            Check(c.Poll("no", false, 50000) == 0 && c.Poll("no", false, 120000) == -1, "disabled retries");
            var req = new HarnessConnections.Wake { Reason = "chat", AgentId = "agent", Manual = true };
            c.Begin("w", 0, "2", req);
            c.Acknowledge("w", "unrelated");
            Check(!c.Current("w").Delivered, "stale receipt consumed new wake");
            c.Acknowledge("w", req.Id);
            Check(c.Current("w").Delivered, "missing acknowledgement");
            c.Suggest("w", "agent", 1, "first");
            Check(c.Take("w", "agent", 0, 3) == "first", "initial wake");
            c.Suggest("w", "agent", 2, "next");
            c.Suggest("w", "agent", 3, "last");
            c.Suggest("w", "agent", 2, "duplicate");
            Check(c.Take("w", "agent", 2000, 3) == null && c.Take("w", "agent", 3000, 3) == "last", "coalescing");
            c.Suggest("w", "agent", 4, "old");
            Check(c.Take("w", "other", 6000, 3) == null, "stale identity leak");
            c.Stop("w");
            Check(c.Current("w") == null && c.State("w", false) == "idle", "disabled slot retained work");
            p.AdjustStreams(1);
            Check(p.OnlineAt(p.LastSeenUtc.AddSeconds(500)), "stream expired");
            p.AdjustStreams(-1);
            Check(p.Streams == 0 && p.OnlineAt(p.LastSeenUtc.AddSeconds(119)), "missing activity window");
            Check(!p.OnlineAt(p.LastSeenUtc.AddSeconds(120)), "inactive agent marked online");
            System.Threading.Tasks.Parallel.For(0, 2000, _ => p.AdjustStreams(1));
            Check(p.Streams == 2000, "lost stream increment");
            System.Threading.Tasks.Parallel.For(0, 2000, _ => p.AdjustStreams(-1));
            Check(p.Streams == 0 && p.IsOnline, "bad stream close or presence");
        }
    }
}
"@
$source = Get-Content -LiteralPath (Join-Path $src 'Harness/HarnessConnections.cs') -Raw -Encoding UTF8
$presence = Get-Content -LiteralPath (Join-Path $src 'Domain/AgentPresence.cs') -Raw -Encoding UTF8
Add-Type -TypeDefinition ('using System.Threading; ' + $source + $presence.Substring($presence.IndexOf('namespace RimAgent.Domain')) + $cases)
[RimAgent.Harness.ConnectionCases]::Run()
Write-Output '[PASS] scoped retries, confirmation, timeout, rearm, presence, concurrent streams'
