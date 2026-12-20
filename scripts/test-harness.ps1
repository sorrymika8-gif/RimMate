#requires -Version 7.4
# Offline only. Each test compiles its own fixtures with the same type names.
$ErrorActionPreference = 'Stop'
$tests = Join-Path (Split-Path -Parent $PSScriptRoot) 'tests'
$pwsh = Join-Path $PSHOME 'pwsh.exe'
foreach ($name in 'startup-lifecycle', 'character-registry', 'chat-header', 'pawn-identity',
    'memory-pages', 'legacy-data', 'pawn-stats', 'debug-mode', 'pawn-orders', 'combat-map',
    'harness-connections', 'harness-wake', 'harness-install', 'harness-locator',
    'harness-panel', 'codex-bridge', 'codex-process', 'antigravity-sidecar') {
    & $pwsh -NoProfile -NonInteractive -File (Join-Path $tests "$name.ps1")
    if ($LASTEXITCODE -ne 0) { throw "$name failed" }
}
# Check the same legacy host used by Antigravity on Windows.
& "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -NonInteractive -File (Join-Path $tests 'antigravity-sidecar.ps1')
if ($LASTEXITCODE -ne 0) { throw 'Antigravity sidecar on Windows PowerShell failed' }
& node --test (Join-Path $tests 'dsh-autoconnect.test.mjs') (Join-Path $tests 'gameplay-contract.test.mjs') (Join-Path $tests 'stdio-bridge.test.mjs')
if ($LASTEXITCODE -ne 0) { throw 'Node regression failed' }
