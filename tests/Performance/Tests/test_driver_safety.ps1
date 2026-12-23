$ErrorActionPreference = 'Stop'
$driver = (Resolve-Path (Join-Path $PSScriptRoot '..\..\..\scripts\Run-Performance.ps1')).Path
$fixturePy = (Resolve-Path (Join-Path $PSScriptRoot 'driver_fixture.py')).Path
$tmp = Join-Path ([IO.Path]::GetTempPath()) ('perf115-driver-safety-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force -Path $tmp | Out-Null
$failures = @()
$sentinel = Join-Path $tmp 'sentinel.txt'
Set-Content -LiteralPath $sentinel -Value 'before' -Encoding UTF8
$sentHash = (Get-FileHash -LiteralPath $sentinel).Hash
function Assert([bool]$cond, [string]$msg) { if (-not $cond) { $script:failures += $msg } }
# Exercise only the counter functions here. No Player or wall clock is involved.
$tree = [System.Management.Automation.Language.Parser]::ParseFile($driver, [ref]$null, [ref]$null)
foreach ($name in @('Read-ProcessPeakAgain', 'Write-ProcessSamples')) {
    $def = $tree.Find({param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -eq $name}, $false)
    . ([scriptblock]::Create($def.Extent.Text))
}
$retryLog = [Collections.Generic.List[object]]::new()
$resourceRows = [Collections.Generic.List[string]]::new()
$resourceRows.Add('0,1,2048,4096,2048')
Write-ProcessSamples $tmp $resourceRows $retryLog
$auditPath = Join-Path $tmp 'process-peak-retries.json'
Assert ((Get-Content -LiteralPath $auditPath -Raw) -eq '[]') 'missing empty peak audit'
foreach ($case in @(@(8192, 1, 8192), @(2048, 4096, 4096), @(2048, 3072, 1024), @(-1, 0, 1024))) {
    $stub = [pscustomobject]@{ PeakWorkingSet64=1024; NextValues=$case; Calls=0 }
    $stub | Add-Member -MemberType ScriptMethod -Name Refresh -Value {
        $n = $this.NextValues[$this.Calls++]
        if ($n -lt 0) { throw 'sample unavailable' }
        $this.PeakWorkingSet64 = $n
    }
    $v = Read-ProcessPeakAgain $stub $retryLog.Count 4096 1024 $retryLog
    Assert ($v -eq $case[2]) 'peak substituted or lost'
    Assert ($stub.Calls -eq $(if ($case[0] -ge 4096 -or $case[0] -lt 0) {1} else {2})) 'wrong retry count'
}
Write-ProcessSamples $tmp $resourceRows $retryLog
$peaks = Get-Content -LiteralPath $auditPath -Raw | ConvertFrom-Json
Assert ($peaks.Count -eq 4 -and $peaks[1].sample -eq 1 -and $peaks[1].initial -eq 1024 -and $peaks[1].working -eq 4096 -and ($peaks[1].peaks -join ',') -eq '2048,4096' -and $peaks[3].peaks[0] -eq -1) 'lost retry observations'
function Run-Driver([string]$Root, [string]$Plan, [int]$Tail = 120, [switch]$Preflight, [switch]$Resume, [int]$Timeout = 30, [string]$Cancel = '', [string]$Clock = '', [string]$ProductManifest = '', [switch]$ProductOnly, [string]$ManagerProfile = '') {
    $params = @{ Root = $Root; Plan = $Plan; TimeoutSeconds = $Timeout; TailSeconds = $Tail }
    if ($Preflight) { $params['PreflightOnly'] = $true }
    if ($ProductOnly) { $params['ProductOnly'] = $true }
    if ($ManagerProfile) { $params['ManagerProfile'] = $ManagerProfile }
    if ($Resume) { $params['Resume'] = $true }
    if ($Cancel) { $params['CancelFile'] = $Cancel }
    if ($Clock) { $params['TestClockFile'] = $Clock }
    if ($ProductManifest) { $params['ProductManifest'] = $ProductManifest }
    $old = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $out = & $driver @params 2>&1
        $code = $LASTEXITCODE
    } catch {
        $out = @($_.Exception.Message); $code = 1
    } finally { $ErrorActionPreference = $old }
    return [pscustomobject]@{ Code = $code; Output = ($out -join "`n") }
}
function Snapshot-Tree([string]$Path) {
    $rows = @(Get-ChildItem -LiteralPath $Path -Recurse -Force -ErrorAction SilentlyContinue | Sort-Object FullName | ForEach-Object {
        $rel = $_.FullName.Substring($Path.Length)
        if ($_.PSIsContainer) { "d|$rel" } else { "f|$rel|$($_.Length)|$((Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash)" }
    })
    return ($rows -join "`n")
}
function Make-Fixture([string]$Root, [string]$Plan, [string]$RunId, [string[]]$Extra = @(), [switch]$CreateRun) {
    $a = @($fixturePy, '--root', $Root, '--plan-out', $Plan, '--run-id', $RunId)
    foreach ($e in $Extra) { $a += @('--extra-run-id', $e) }
    if ($CreateRun) { $a += '--create-run' }
    $out = & python -X utf8 @a 2>&1
    if ($LASTEXITCODE -ne 0) { throw "fixture failed: $out" }
    return ($out | Select-Object -Last 1 | ConvertFrom-Json)
}

$oldTestMode = $env:TW_PERF_DRIVER_TEST
$oldFailLaunch = $env:TW_PERF_TEST_FAIL_LAUNCH_JSON
$oldFailWait = $env:TW_PERF_TEST_FAIL_WAIT_ONCE
$oldSkipKill = $env:TW_PERF_TEST_SKIP_KILL
$oldFailExitReceipt = $env:TW_PERF_TEST_FAIL_EXIT_RECEIPT
$oldFailGuardReceipt = $env:TW_PERF_TEST_FAIL_GUARD_RECEIPT
$oldFailLastGuardReceipt = $env:TW_PERF_TEST_FAIL_LAST_GUARD_RECEIPT
$oldCancelAfter = $env:TW_PERF_TEST_CANCEL_AFTER_RUN
$oldCancelDuring = $env:TW_PERF_TEST_CANCEL_DURING_RUN
$env:TW_PERF_DRIVER_TEST = '1'

# 1) TailSeconds below 120 must fail before touching root/files.
$p1 = Join-Path $tmp 'p1.json'
Set-Content -LiteralPath $p1 -Value '{"schema":"titanworlds-perf115-plan-v1","runs":[{"runId":"ok-run","build":"29659","scenario":"S0","mode":"M0","slot":"stress-staged"}]}' -Encoding UTF8
$r = Run-Driver (Join-Path $tmp 'missing') $p1 119
Assert ($r.Code -ne 0 -and $r.Output -match 'TailSeconds must be >= 120') 'tail<120 not rejected'
# 2) Unsafe paths / traversal / outside-root fixture rejected by shared validation.
foreach ($case in @(
    @('unsafe-runid', '{"runId":"../escape","build":"29659","scenario":"S0","mode":"M0","slot":"stress-staged"}', 'Unsafe runId'),
    @('unsafe-slot', '{"runId":"ok-run","build":"29659","scenario":"S0","mode":"M0","slot":"../stress"}', 'Unsafe slot'),
    @('unsafe-window', '{"runId":"ok-run","build":"29659","scenario":"S0","mode":"M0","slot":"stress-staged","windowNames":"window0,../bad"}', 'Unsafe windowName'),
    @('outside-fixture', '{"runId":"ok-run","build":"29659","scenario":"S0","mode":"M0","slot":"stress-staged","fixtureSpec":"C:\\Windows\\win.ini"}', 'outside isolated root')
)) {
    $pl = Join-Path $tmp ($case[0] + '.json')
    Set-Content -LiteralPath $pl -Value ('{"schema":"titanworlds-perf115-plan-v1","runs":[' + $case[1] + ']}') -Encoding UTF8
    $r = Run-Driver $tmp $pl 120
    Assert ($r.Code -ne 0 -and $r.Output -match [regex]::Escape($case[2])) ($case[0] + ' not rejected: ' + $r.Output)
}
Assert ((Get-FileHash -LiteralPath $sentinel).Hash -eq $sentHash) 'sentinel changed'
Assert (-not (Test-Path -LiteralPath (Join-Path $tmp '29659'))) 'invalid plans created directories'

# 3) Read-only PreflightOnly on a non-interactive style fixture leaves every file unchanged.
$rootPre = Join-Path $tmp 'preflight-root'; $planPre = Join-Path $tmp 'preflight-plan.json'
$null = Make-Fixture $rootPre $planPre 'dev-new-run'
$cleanBefore = Snapshot-Tree $rootPre
$clean = Run-Driver $rootPre $planPre -Preflight -ProductOnly
Assert ($clean.Code -ne 0 -and $clean.Output -match 'ProductOnly requires') 'A measurement cannot skip the probe with ProductOnly'
$cleanPlan = Join-Path $tmp 'clean-only.json'
$cleanObj = Get-Content $planPre -Raw | ConvertFrom-Json
$cleanObj.runs[0].scenario = 'Clean'
$cleanObj.runs[0].mode = 'FIX'
$cleanObj | ConvertTo-Json -Depth 15 | Set-Content -LiteralPath $cleanPlan
$clean = Run-Driver $rootPre $cleanPlan -Preflight
Assert ($clean.Code -ne 0 -and $clean.Output -match 'Clean plans require') 'A clean install cannot use a probe'
$clean = Run-Driver $rootPre $planPre -Preflight -ManagerProfile $tmp
Assert ($clean.Code -ne 0 -and $clean.Output -match 'profile requires -ProductOnly') 'Client overlay on a measurement must fail'
$clean = Run-Driver $rootPre $cleanPlan -Preflight -ProductOnly -ManagerProfile $tmp
Assert ($clean.Code -ne 0 -and $clean.Output -match 'outside isolated root') 'Client profile escape accepted'
Assert ((Snapshot-Tree $rootPre) -ceq $cleanBefore) 'Refused product-only preflight mutated its input'
$before = Snapshot-Tree $rootPre
$r = Run-Driver $rootPre $planPre 120 -Preflight
Assert ($r.Code -eq 0) "preflight new run failed: $($r.Output)"
Assert ($r.Output -match '"runCount": 1') 'preflight runCount not 1'
$after = Snapshot-Tree $rootPre
Assert ($before -eq $after) 'PreflightOnly modified files/directories'

$sampleFile = Join-Path $rootPre 'samples\samples-manifest.json'
$sampleText = [IO.File]::ReadAllText($sampleFile)
$sideFile = Join-Path $rootPre 'samples\test-slot\test-slot.dsv.twmeta'
$originalBytes = [IO.File]::ReadAllBytes($sideFile)
try {
    $anchorPlan = Join-Path $tmp 'anchor-only.json'
    $cleanObj.runs[0].scenario = 'Archive'
    $cleanObj | ConvertTo-Json -Depth 15 | Set-Content -LiteralPath $anchorPlan
    $doc = Get-Content -LiteralPath $sideFile -Raw | ConvertFrom-Json -AsHashtable
    $doc['schema'] = 'titanworlds-p5-virtual-anchor-savemeta'
    $doc['schemaVersion'] = 1
    $doc['contract'] = @{ contractSha256 = $doc['contractSha256'] }
    $doc.Remove('contractSha256')
    $doc | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath $sideFile
    $sampleDoc = $sampleText | ConvertFrom-Json
    $sampleDoc.'test-slot'.sidecarSha256 = (Get-FileHash $sideFile).Hash.ToLowerInvariant()
    $sampleDoc | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath $sampleFile
    $r = Run-Driver $rootPre $anchorPlan -Preflight
    Assert ($r.Code -eq 0) "dedicated P5 archive not recognized: $($r.Output)"
    $r = Run-Driver $rootPre $planPre -Preflight
    Assert ($r.Code -ne 0 -and $r.Output -match 'contract hash invalid') 'ordinary measurement accepted P5 header'
} finally {
    [IO.File]::WriteAllBytes($sideFile, $originalBytes)
    [IO.File]::WriteAllText($sampleFile, $sampleText, [Text.UTF8Encoding]::new($false))
}
try {
    [IO.File]::WriteAllText($sampleFile, $sampleText.Replace('29151', '29659'))
    $r = Run-Driver $rootPre $planPre 120 -Preflight
    Assert ($r.Code -ne 0 -and $r.Output -match 'writerBuild mismatch') 'incorrect save writer accepted'
} finally { [IO.File]::WriteAllText($sampleFile, $sampleText) }

# 4) Resume uses full strict validation: changed feed/conflict/camera/CSV must reject and never overwrite.
$rootRes = Join-Path $tmp 'resume-root'; $planRes = Join-Path $tmp 'resume-plan.json'
$fx = Make-Fixture $rootRes $planRes 'dev-ok-run' -CreateRun
$beforeRun = Snapshot-Tree $rootRes
$r = Run-Driver $rootRes $planRes 120 -Preflight -Resume
Assert ($r.Code -eq 0 -and $r.Output -match 'SKIP dev-ok-run') "unchanged Resume did not skip: $($r.Output)"
foreach ($mutation in @(
    @('feed', @{ feedIntervalTicks = 999 }),
    @('conflict', @{ diagnosticSmeltConflict = $true }),
    @('camera', @{ cameraPreset = 'far' }),
    @('window', @{ windowSeconds = 0.09 }),
    @('threads', @{ requestedWorkers = 8 }),
    @('feedClearDuringPause', @{ feedClearDuringPause = $true }),
    @('feedStopTick', @{ feedStopTick = 11520 }),
    @('feedResumeTick', @{ feedResumeTick = 12800 })
)) {
    $pj = Get-Content -LiteralPath $planRes -Raw | ConvertFrom-Json
    foreach ($p in $mutation[1].Keys) {
        $pj.runs[0] | Add-Member -NotePropertyName $p -NotePropertyValue $mutation[1][$p] -Force
    }
    $mp = Join-Path $tmp ("resume-" + $mutation[0] + '.json')
    $pj | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath $mp -Encoding UTF8
    $r = Run-Driver $rootRes $mp 120 -Preflight -Resume
    Assert ($r.Code -ne 0) ("Resume wrongly accepted " + $mutation[0] + ': ' + $r.Output)
}
# Missing CSV must reject Resume as well.
$csv = Get-ChildItem -LiteralPath (Join-Path $rootRes '29659\S0\dev-ok-run') -Filter 'window0.frames.csv' | Select-Object -First 1
$csvBytes = [IO.File]::ReadAllBytes($csv.FullName)
Remove-Item -LiteralPath $csv.FullName -Force
$r = Run-Driver $rootRes $planRes 120 -Preflight -Resume
Assert ($r.Code -ne 0) 'Resume accepted missing frames CSV'
[IO.File]::WriteAllBytes($csv.FullName, $csvBytes)
$afterRun = Snapshot-Tree $rootRes
Assert ($beforeRun -eq $afterRun) 'Resume tests changed existing run files'

# 5) Nested plugin and existing conflicting archive reject before mutation (sentinel untouched).
$rootPlug = Join-Path $tmp 'plugin-root'; $planPlug = Join-Path $tmp 'plugin-plan.json'
$null = Make-Fixture $rootPlug $planPlug 'dev-plug-run'
New-Item -ItemType Directory -Force -Path (Join-Path $rootPlug '29659\game\BepInEx\plugins\nested') | Out-Null
Set-Content -LiteralPath (Join-Path $rootPlug '29659\game\BepInEx\plugins\nested\x.dll') -Value 'x' -Encoding UTF8
$snapPlug = Snapshot-Tree $rootPlug
$r = Run-Driver $rootPlug $planPlug 120 -Preflight
Assert ($r.Code -ne 0 -and $r.Output -match 'unknown/nested plugin') "nested plugin not rejected: $($r.Output)"
Assert ($snapPlug -eq (Snapshot-Tree $rootPlug)) 'plugin preflight changed files'
$rootConflict = Join-Path $tmp 'conflict-root'; $planConflict = Join-Path $tmp 'conflict-plan.json'
$null = Make-Fixture $rootConflict $planConflict 'dev-conflict-run'
$saveDir = Join-Path $rootConflict '29659\profile\Dyson Sphere Program\Save'
New-Item -ItemType Directory -Force -Path $saveDir | Out-Null
Set-Content -LiteralPath (Join-Path $saveDir 'test-slot.dsv') -Value 'different-existing-save' -Encoding UTF8
$snapConflict = Snapshot-Tree $rootConflict
$r = Run-Driver $rootConflict $planConflict 120 -Preflight
Assert ($r.Code -ne 0 -and $r.Output -match 'Refusing to overwrite existing different save') "target conflict not rejected: $($r.Output)"
Assert ($snapConflict -eq (Snapshot-Tree $rootConflict)) 'target conflict preflight changed files'

# 6) Simulated process + fake clock: first succeeds, second launch.json write fails after start.
$csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$fakeSrc = Join-Path $tmp 'fake_dsp.cs'; $fakeExe = Join-Path $tmp 'fake_dsp.exe'
@'
using System; using System.IO; using System.Threading;
class P {
  static int Main(string[] args) {
    string dir = null;
    foreach (var a in args) if (a.StartsWith("--tw-perf-run=")) dir = a.Substring("--tw-perf-run=".Length);
    if (dir == null) return 2;
    if (dir.Contains("slow")) Thread.Sleep(5000);
    if (dir.Contains("fail-launch")) Thread.Sleep(5000);
    if (dir.Contains("delayed")) Thread.Sleep(1500);
    if (dir.Contains("ok") || dir.Contains("delayed")) {
      try { File.WriteAllText(Path.Combine(dir, "run-probe-report.json"), "{\"status\":\"PASS\",\"stage\":\"complete\",\"failure\":null}"); } catch {}
      return 0;
    }
    return 7;
  }
}
'@ | Set-Content -LiteralPath $fakeSrc -Encoding UTF8
& $csc /nologo /target:exe "/out:$fakeExe" $fakeSrc | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'fake process compile failed' }

$rootFault = Join-Path $tmp 'fault-root'; $planFault = Join-Path $tmp 'fault-plan.json'
$null = Make-Fixture $rootFault $planFault 'drv-ok-run' -Extra @('drv-fail-launch-run')
Copy-Item -LiteralPath $fakeExe -Destination (Join-Path $rootFault '29659\game\TWPerfTestStub.exe') -Force
$clock = Join-Path $tmp 'clock.txt'
Set-Content -LiteralPath $clock -Value '2026-12-17T00:00:00.0000000Z' -Encoding UTF8
$env:TW_PERF_TEST_FAIL_LAUNCH_JSON = 'drv-fail-launch-run'
$r = Run-Driver $rootFault $planFault 120 -Clock $clock
$env:TW_PERF_TEST_FAIL_LAUNCH_JSON = ''
Assert ($r.Code -ne 0) 'fault batch unexpectedly succeeded'
$lastReceiptPath = Join-Path $rootFault 'setup\last-guard-receipt.json'
Assert (Test-Path -LiteralPath $lastReceiptPath) 'fault guard receipt missing'
if (Test-Path -LiteralPath $lastReceiptPath) {
    $gr = Get-Content -LiteralPath $lastReceiptPath -Raw | ConvertFrom-Json
    $exits = @($gr.exits)
    Assert ($exits.Count -eq 2) 'fault receipt exits not 2'
    if ($exits.Count -eq 2) {
        Assert ($exits[1].error -match 'simulated launch.json write failure') 'launch.json fault not recorded in guard exit'
        Assert ($gr.error -match 'simulated launch.json write failure') 'launch.json fault not recorded as guard batch error'
        Assert ($gr.remainingProcesses -eq 0) 'fault receipt remaining processes not 0'
        Assert ($gr.schema -eq 'titanworlds-perf115-guard-v1') 'fault receipt schema mismatch'
        Assert ($gr.batchId -match '^[0-9]{8}-[0-9]{9}-[0-9a-f]{8}$') 'fault batchId format mismatch'
        $end = [DateTime]::Parse($gr.guardBatchEndUtc, [Globalization.CultureInfo]::InvariantCulture, [Globalization.DateTimeStyles]::RoundtripKind).ToUniversalTime()
        $last = [DateTime]::MinValue
        foreach ($ex in $exits) {
            $dt = [DateTime]::Parse($ex.exitedUtc, [Globalization.CultureInfo]::InvariantCulture, [Globalization.DateTimeStyles]::RoundtripKind).ToUniversalTime()
            if ($dt -gt $last) { $last = $dt }
        }
        Assert ((($end - $last).TotalSeconds -ge 119.999)) 'fault guard tail below 120s'
    }
}
Assert (-not (Get-Process TWPerfTestStub -ErrorAction SilentlyContinue)) 'fake DSPGAME still alive after fault batch'

# 7) Timeout/cancel path with simulated clock and slow fake process.
$rootTimeout = Join-Path $tmp 'timeout-root'; $planTimeout = Join-Path $tmp 'timeout-plan.json'
$null = Make-Fixture $rootTimeout $planTimeout 'drv-slow-run'
Copy-Item -LiteralPath $fakeExe -Destination (Join-Path $rootTimeout '29659\game\TWPerfTestStub.exe') -Force
$clock2 = Join-Path $tmp 'clock2.txt'
Set-Content -LiteralPath $clock2 -Value '2026-12-17T00:00:00.0000000Z' -Encoding UTF8
$r = Run-Driver $rootTimeout $planTimeout 120 -Timeout 1 -Clock $clock2
Assert ($r.Code -ne 0) 'timeout batch unexpectedly succeeded'
$tlast = Join-Path $rootTimeout 'setup\last-guard-receipt.json'
Assert (Test-Path -LiteralPath $tlast) 'timeout guard receipt missing'
if (Test-Path -LiteralPath $tlast) {
    $tgr = Get-Content -LiteralPath $tlast -Raw | ConvertFrom-Json
    $texits = @($tgr.exits)
    Assert ($texits.Count -eq 1 -and $texits[0].timedOut -eq $true) 'timeout not recorded'
}

# 8) Batch lock rejects a second active batch.
$rootLock = Join-Path $tmp 'lock-root'; $planLock = Join-Path $tmp 'lock-plan.json'
$null = Make-Fixture $rootLock $planLock 'drv-lock-run'
$lockFile = Join-Path $rootLock 'setup\batch.lock'
$job = Start-Job -ScriptBlock { param($p) $fs = [IO.File]::Open($p, [IO.FileMode]::OpenOrCreate, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None); Start-Sleep -Seconds 8; $fs.Dispose() } -ArgumentList $lockFile
Start-Sleep -Milliseconds 1200
try {
    $r = Run-Driver $rootLock $planLock 120 -Preflight
    Assert ($r.Code -ne 0 -and $r.Output -match 'batch.lock held') 'batch lock overlap not rejected'
} finally {
    Stop-Job $job -ErrorAction SilentlyContinue; Remove-Job $job -Force -ErrorAction SilentlyContinue
}

# 9) Cancel after first successful run: second planned run never launches; receipt records cancellation.
$rootCancel = Join-Path $tmp 'cancel-root'; $planCancel = Join-Path $tmp 'cancel-plan.json'
$null = Make-Fixture $rootCancel $planCancel 'drv-ok-run' -Extra @('drv-extra-run')
Copy-Item -LiteralPath $fakeExe -Destination (Join-Path $rootCancel '29659\game\TWPerfTestStub.exe') -Force
$clockCancel = Join-Path $tmp 'clock3.txt'
Set-Content -LiteralPath $clockCancel -Value '2026-12-17T00:00:00.0000000Z' -Encoding UTF8
$cancelPath = Join-Path $tmp 'cancel.flag'
$env:TW_PERF_TEST_CANCEL_AFTER_RUN = 'drv-ok-run'
try {
    $r = Run-Driver $rootCancel $planCancel 120 -Clock $clockCancel -Cancel $cancelPath
} finally { $env:TW_PERF_TEST_CANCEL_AFTER_RUN = '' }
Assert ($r.Code -ne 0) 'cancelled batch unexpectedly succeeded'
Assert (Test-Path -LiteralPath $cancelPath) 'cancel hook did not write cancel file'
$cReceiptPath = Join-Path $rootCancel 'setup\last-guard-receipt.json'
Assert (Test-Path -LiteralPath $cReceiptPath) 'cancel guard receipt missing'
if (Test-Path -LiteralPath $cReceiptPath) {
    $cgr = Get-Content -LiteralPath $cReceiptPath -Raw | ConvertFrom-Json
    Assert ($cgr.cancelled -eq $true) 'cancel receipt cancelled not true'
    Assert (@($cgr.exits).Count -eq 1 -and @($cgr.exits)[0].runId -eq 'drv-ok-run') 'cancel exits wrong'
    Assert ($cgr.error -match 'cancelled') 'cancel error missing from receipt'
}
Assert (-not (Test-Path -LiteralPath (Join-Path $rootCancel '29659\S0\drv-extra-run'))) 'cancelled batch launched extra run'

# 10) Wait failure + still-alive process: never record the current time as exit; hold guard until real exit, then 120s tail.
$rootWait = Join-Path $tmp 'wait-root'; $planWait = Join-Path $tmp 'wait-plan.json'
$null = Make-Fixture $rootWait $planWait 'drv-delayed-run'
Copy-Item -LiteralPath $fakeExe -Destination (Join-Path $rootWait '29659\game\TWPerfTestStub.exe') -Force
$clockWait = Join-Path $tmp 'clock4.txt'
Set-Content -LiteralPath $clockWait -Value '2026-12-17T00:00:00.0000000Z' -Encoding UTF8
$env:TW_PERF_TEST_SKIP_KILL = 'drv-delayed-run'
$env:TW_PERF_TEST_FAIL_WAIT_ONCE = 'drv-delayed-run'
try {
    $r = Run-Driver $rootWait $planWait 120 -Timeout 1 -Clock $clockWait
} finally { $env:TW_PERF_TEST_SKIP_KILL = ''; $env:TW_PERF_TEST_FAIL_WAIT_ONCE = '' }
Assert ($r.Code -ne 0) 'wait-failure batch unexpectedly succeeded'
$wReceiptPath = Join-Path $rootWait 'setup\last-guard-receipt.json'
Assert (Test-Path -LiteralPath $wReceiptPath) 'wait-failure guard receipt missing'
if (Test-Path -LiteralPath $wReceiptPath) {
    $wgr = Get-Content -LiteralPath $wReceiptPath -Raw | ConvertFrom-Json
    Assert (@($wgr.exits).Count -eq 1) 'wait-failure exits not 1'
    if (@($wgr.exits).Count -eq 1) {
        $wex = @($wgr.exits)[0]
        Assert ($wex.error -match 'WaitForExit|still alive|timed out') 'wait failure not recorded in exit'
        $ws = [DateTime]::Parse($wex.startedUtc, [Globalization.CultureInfo]::InvariantCulture, [Globalization.DateTimeStyles]::RoundtripKind).ToUniversalTime()
        $wx = [DateTime]::Parse($wex.exitedUtc, [Globalization.CultureInfo]::InvariantCulture, [Globalization.DateTimeStyles]::RoundtripKind).ToUniversalTime()
        $we = [DateTime]::Parse($wgr.guardBatchEndUtc, [Globalization.CultureInfo]::InvariantCulture, [Globalization.DateTimeStyles]::RoundtripKind).ToUniversalTime()
        Assert ((($wx - $ws).TotalSeconds -ge 1.75)) ('exit time was faked at timeout instead of actual delayed exit: ' + (($wx - $ws).TotalSeconds))
        Assert ((($we - $wx).TotalSeconds -ge 119.999)) 'delayed-exit guard tail below 120s'
    }
    Assert ($wgr.remainingProcesses -eq 0) 'wait-failure remaining processes not 0'
}
Assert (-not (Get-Process TWPerfTestStub -ErrorAction SilentlyContinue)) 'delayed fake DSPGAME still alive'

# 11) Exit receipt write failure: non-zero failure, guard receipt still records the real exit and error.
$rootExitFail = Join-Path $tmp 'exitfail-root'; $planExitFail = Join-Path $tmp 'exitfail-plan.json'
$null = Make-Fixture $rootExitFail $planExitFail 'drv-ok-run'
Copy-Item -LiteralPath $fakeExe -Destination (Join-Path $rootExitFail '29659\game\TWPerfTestStub.exe') -Force
$clockExitFail = Join-Path $tmp 'clock5.txt'
Set-Content -LiteralPath $clockExitFail -Value '2026-12-17T00:00:00.0000000Z' -Encoding UTF8
$env:TW_PERF_TEST_FAIL_EXIT_RECEIPT = 'drv-ok-run'
try {
    $r = Run-Driver $rootExitFail $planExitFail 120 -Clock $clockExitFail
} finally { $env:TW_PERF_TEST_FAIL_EXIT_RECEIPT = '' }
Assert ($r.Code -ne 0) 'exit-receipt-write-failure batch unexpectedly succeeded'
$efReceiptPath = Join-Path $rootExitFail 'setup\last-guard-receipt.json'
Assert (Test-Path -LiteralPath $efReceiptPath) 'exit-receipt-write-failure guard receipt missing'
if (Test-Path -LiteralPath $efReceiptPath) {
    $efgr = Get-Content -LiteralPath $efReceiptPath -Raw | ConvertFrom-Json
    Assert ($efgr.error -match 'simulated process-exited write failure') 'exit receipt failure not recorded in guard receipt'
    Assert (@($efgr.exits).Count -eq 1) 'exit receipt failure exit count wrong'
}

# 12) Guard receipt write failure: non-zero, lock released, no success message.
$rootGuardFail = Join-Path $tmp 'guardfail-root'; $planGuardFail = Join-Path $tmp 'guardfail-plan.json'
$null = Make-Fixture $rootGuardFail $planGuardFail 'drv-ok-run'
Copy-Item -LiteralPath $fakeExe -Destination (Join-Path $rootGuardFail '29659\game\TWPerfTestStub.exe') -Force
$clockGuardFail = Join-Path $tmp 'clock6.txt'
Set-Content -LiteralPath $clockGuardFail -Value '2026-12-17T00:00:00.0000000Z' -Encoding UTF8
$env:TW_PERF_TEST_FAIL_GUARD_RECEIPT = '1'
try {
    $r = Run-Driver $rootGuardFail $planGuardFail 120 -Clock $clockGuardFail
} finally { $env:TW_PERF_TEST_FAIL_GUARD_RECEIPT = '' }
Assert ($r.Code -ne 0) 'guard-receipt-write-failure batch unexpectedly succeeded'
Assert ($r.Output -notmatch 'DONE .* guard tail satisfied') 'guard receipt failure reported success'
Assert ($r.Output -match 'simulated guard receipt write failure') ('guard receipt failure not surfaced: ' + $r.Output)
$gLock = Join-Path $rootGuardFail 'setup\batch.lock'
try {
    $fs = [IO.File]::Open($gLock, [IO.FileMode]::OpenOrCreate, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None)
    $fs.Dispose()
} catch { $failures += 'guard receipt failure left batch.lock held' }

# 13) Cancel detected while the owned process is still running sets batch cancelled=true and exit cancelled=true.
$rootMid = Join-Path $tmp 'midcancel-root'; $planMid = Join-Path $tmp 'midcancel-plan.json'
$null = Make-Fixture $rootMid $planMid 'drv-slow-run'
Copy-Item -LiteralPath $fakeExe -Destination (Join-Path $rootMid '29659\game\TWPerfTestStub.exe') -Force
$clockMid = Join-Path $tmp 'clock7.txt'
Set-Content -LiteralPath $clockMid -Value '2026-12-17T00:00:00.0000000Z' -Encoding UTF8
$midCancelPath = Join-Path $tmp 'midcancel.flag'
$env:TW_PERF_TEST_CANCEL_DURING_RUN = 'drv-slow-run'
try {
    $r = Run-Driver $rootMid $planMid 120 -Timeout 30 -Clock $clockMid -Cancel $midCancelPath
} finally { $env:TW_PERF_TEST_CANCEL_DURING_RUN = '' }
Assert ($r.Code -ne 0) 'mid-run cancel batch unexpectedly succeeded'
Assert (Test-Path -LiteralPath $midCancelPath) 'mid-run cancel hook did not write cancel file'
$mReceiptPath = Join-Path $rootMid 'setup\last-guard-receipt.json'
Assert (Test-Path -LiteralPath $mReceiptPath) 'mid-run cancel guard receipt missing'
if (Test-Path -LiteralPath $mReceiptPath) {
    $mgr = Get-Content -LiteralPath $mReceiptPath -Raw | ConvertFrom-Json
    Assert ($mgr.cancelled -eq $true) 'mid-run cancel top-level cancelled not true'
    Assert (@($mgr.exits).Count -eq 1) 'mid-run cancel exit count not 1'
    if (@($mgr.exits).Count -eq 1) {
        $mex = @($mgr.exits)[0]
        Assert ($mex.cancelled -eq $true) 'mid-run cancel exit.cancelled not true'
        Assert ($mex.error -match 'cancelled') 'mid-run cancel error missing'
    }
    Assert ($mgr.error -match 'cancelled') 'mid-run cancel batch error missing'
    Assert ($mgr.remainingProcesses -eq 0) 'mid-run cancel remaining processes not 0'
}
Assert (-not (Get-Process TWPerfTestStub -ErrorAction SilentlyContinue)) 'mid-cancel fake DSPGAME still alive'

# 14) last-guard-receipt write failure after unique receipt write must persist error into unique receipt and fail non-zero.
$rootLastFail = Join-Path $tmp 'lastfail-root'; $planLastFail = Join-Path $tmp 'lastfail-plan.json'
$null = Make-Fixture $rootLastFail $planLastFail 'drv-ok-run'
Copy-Item -LiteralPath $fakeExe -Destination (Join-Path $rootLastFail '29659\game\TWPerfTestStub.exe') -Force
$clockLastFail = Join-Path $tmp 'clock8.txt'
Set-Content -LiteralPath $clockLastFail -Value '2026-12-17T00:00:00.0000000Z' -Encoding UTF8
$env:TW_PERF_TEST_FAIL_LAST_GUARD_RECEIPT = '1'
try {
    $r = Run-Driver $rootLastFail $planLastFail 120 -Clock $clockLastFail
} finally { $env:TW_PERF_TEST_FAIL_LAST_GUARD_RECEIPT = '' }
Assert ($r.Code -ne 0) 'last-guard-receipt failure unexpectedly succeeded'
Assert ($r.Output -match 'simulated last-guard-receipt write failure') ('last receipt failure not surfaced: ' + $r.Output)
$lastFailReceipts = @(Get-ChildItem -LiteralPath (Join-Path $rootLastFail 'setup\guard-receipts') -Filter '*.json' -ErrorAction SilentlyContinue |
    Where-Object { (Get-Content -LiteralPath $_.FullName -Raw) -match 'simulated last-guard-receipt write failure' })
Assert ($lastFailReceipts.Count -eq 1) 'last-guard-receipt failure unique receipt missing persisted error'
if ($lastFailReceipts.Count -eq 1) {
    $lgr = Get-Content -LiteralPath $lastFailReceipts[0].FullName -Raw | ConvertFrom-Json
    Assert ($lgr.error -match 'simulated last-guard-receipt write failure') 'unique receipt lacks persisted write error'
}
$lLock = Join-Path $rootLastFail 'setup\batch.lock'
try {
    $lfs = [IO.File]::Open($lLock, [IO.FileMode]::OpenOrCreate, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None)
    $lfs.Dispose()
} catch { $failures += 'last-receipt failure left batch.lock held' }

# 15) Explicit tested-products manifest: candidate selection/preflight/launch plus single-variable rejections.
$rootPm = Join-Path $tmp 'products-root'; $planPm = Join-Path $tmp 'products-plan.json'
$null = Make-Fixture $rootPm $planPm 'drv-prod-ok-run'
$planObj = Get-Content -LiteralPath $planPm -Raw | ConvertFrom-Json
$planObj.runs[0] | Add-Member -NotePropertyName product -NotePropertyValue 'candidate-1.1.5-test' -Force
$planObj | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath $planPm -Encoding UTF8
$basePath = Join-Path $rootPm 'samples\TitanWorlds-1.1.4.dll'
$candPath = Join-Path $rootPm 'samples\TitanWorlds-1.1.5-test.dll'
[IO.File]::WriteAllText($candPath, "candidate-product-bytes`n", (New-Object System.Text.UTF8Encoding($false)))
$baseSha = (Get-FileHash -LiteralPath $basePath -Algorithm SHA256).Hash.ToLowerInvariant()
$candSha = (Get-FileHash -LiteralPath $candPath -Algorithm SHA256).Hash.ToLowerInvariant()
$probePathPm = Join-Path $rootPm 'build\probe29659\TitanWorlds.PerformanceProbe.dll'
$probeShaPm = (Get-FileHash -LiteralPath $probePathPm -Algorithm SHA256).Hash.ToLowerInvariant()
$asmPathPm = Join-Path $rootPm '29659\game\DSPGAME_Data\Managed\Assembly-CSharp.dll'
$asmShaPm = (Get-FileHash -LiteralPath $asmPathPm -Algorithm SHA256).Hash.ToLowerInvariant()
$pmPath = Join-Path $rootPm 'probe-builds.json'
$pmObj = Get-Content -LiteralPath $pmPath -Raw | ConvertFrom-Json -AsHashtable
$pmObj['builds']['29659']['dllSha256'] = $probeShaPm
$pmObj['builds']['29659']['gameAssemblySha256'] = $asmShaPm
$pmObj['builds']['29659']['productSha256'] = $baseSha
foreach ($rec in @($pmObj['builds']['29659']['builds'])) { $rec['dllSha256'] = $probeShaPm }
$pmObj | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath $pmPath -Encoding UTF8
function Write-ProductManifest([string]$Path, [string]$BaselineSha, [string]$CandidateSha, [string[]]$Allowed, [string]$ProbeVersion = 'perf115-probe-1.1.0-r8', [string]$CompiledAgainst = 'baseline-1.1.4', [string]$ProbeDll = $probeShaPm, [string]$ProbeProductSha = $baseSha) {
    $m = [ordered]@{
        schema = 'titanworlds-perf115-tested-products-v1'
        products = [ordered]@{
            'baseline-1.1.4' = [ordered]@{ version = '1.1.4'; dllSha256 = $BaselineSha; zipSha256 = $null; sourceCommit = ('1' * 40); role = 'baseline'; sampleFile = 'TitanWorlds-1.1.4.dll' }
            'candidate-1.1.5-test' = [ordered]@{ version = '1.1.5'; dllSha256 = $CandidateSha; zipSha256 = $null; sourceCommit = ('2' * 40); role = 'candidate'; sampleFile = 'TitanWorlds-1.1.5-test.dll' }
        }
        probeBindings = @([ordered]@{ probeVersion = $ProbeVersion; sourceCommit = [string]$pmObj['sourceCommit']; sourceSha256 = [string]$pmObj['sourceSha256']; compiledAgainst = $CompiledAgainst; products = @($Allowed); builds = [ordered]@{ '29659' = $ProbeDll } })
    }
    $m | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath $Path -Encoding UTF8
}
$productManifestPath = Join-Path $rootPm 'setup\tested-products.json'
Write-ProductManifest $productManifestPath $baseSha $candSha @('baseline-1.1.4', 'candidate-1.1.5-test')
$snapPm = Snapshot-Tree $rootPm
$r = Run-Driver $rootPm $planPm 120 -Preflight -ProductManifest $productManifestPath
Assert ($r.Code -eq 0) "candidate manifest preflight failed: $($r.Output)"
Assert ($r.Output -match '"productId": "candidate-1.1.5-test"' -or $r.Output -match '"productId":"candidate-1.1.5-test"') ('candidate productId missing from preflight: ' + $r.Output)
Assert ($r.Output -match '"productVersion": "1.1.5"' -or $r.Output -match '"productVersion":"1.1.5"') ('candidate version missing from preflight: ' + $r.Output)
Assert ($r.Output -match $candSha) 'candidate hash missing from preflight'
Assert ($snapPm -eq (Snapshot-Tree $rootPm)) 'candidate manifest preflight changed files'
# Missing manifest with a non-baseline selector must fail.
$r = Run-Driver $rootPm $planPm 120 -Preflight
Assert ($r.Code -ne 0 -and $r.Output -match 'requires -ProductManifest') "product selector without manifest not rejected: $($r.Output)"
# Unknown product id rejected.
$planUnknown = Join-Path $tmp 'products-plan-unknown.json'
$po = Get-Content -LiteralPath $planPm -Raw | ConvertFrom-Json
$po.runs[0].product = 'unknown-product'
$po | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath $planUnknown -Encoding UTF8
$r = Run-Driver $rootPm $planUnknown 120 -Preflight -ProductManifest $productManifestPath
Assert ($r.Code -ne 0 -and $r.Output -match 'missing from tested-products manifest') "unknown product not rejected: $($r.Output)"
# Wrong candidate hash in manifest vs bytes rejected.
$badHashManifest = Join-Path $tmp 'products-bad-hash.json'
Write-ProductManifest $badHashManifest $baseSha ('f' * 64) @('baseline-1.1.4', 'candidate-1.1.5-test')
$r = Run-Driver $rootPm $planPm 120 -Preflight -ProductManifest $badHashManifest
Assert ($r.Code -ne 0 -and $r.Output -match 'Product DLL hash mismatch') "product hash tamper not rejected: $($r.Output)"
# Binding missing candidate, wrong probe version, wrong compiled-against manifest product.
foreach ($case in @(
    @('binding-products', @('baseline-1.1.4'), 'perf115-probe-1.1.0-r8'),
    @('binding-version', @('baseline-1.1.4', 'candidate-1.1.5-test'), 'perf115-probe-0.0.0')
)) {
    $badPath = Join-Path $tmp ("products-" + $case[0] + '.json')
    Write-ProductManifest $badPath $baseSha $candSha $case[1] $case[2]
    $r = Run-Driver $rootPm $planPm 120 -Preflight -ProductManifest $badPath
    Assert ($r.Code -ne 0 -and $r.Output -match 'unique probe binding') ($case[0] + ' not rejected: ' + $r.Output)
}
$pmBadCompiled = Get-Content -LiteralPath $pmPath -Raw | ConvertFrom-Json -AsHashtable
$pmBadCompiled['builds']['29659']['productSha256'] = $candSha
$pmBadCompiledPath = Join-Path $tmp 'probe-builds-bad-compiled.json'
# Driver reads probe-builds.json from root only, so temporarily patch root after snapshot restore.
$pmSaved = [IO.File]::ReadAllBytes($pmPath)
$pmBadCompiled | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath $pmPath -Encoding UTF8
$r = Run-Driver $rootPm $planPm 120 -Preflight -ProductManifest $productManifestPath
[IO.File]::WriteAllBytes($pmPath, $pmSaved)
Assert ($r.Code -ne 0 -and $r.Output -match 'compiled-against product mismatch') "compiled-against mismatch not rejected: $($r.Output)"
# Full guarded launch in fake process test mode: installs candidate DLL and probes with candidate version/hash.
Copy-Item -LiteralPath $fakeExe -Destination (Join-Path $rootPm '29659\game\TWPerfTestStub.exe') -Force
$clockProd = Join-Path $tmp 'clock-products.txt'
Set-Content -LiteralPath $clockProd -Value '2026-12-17T00:00:00.0000000Z' -Encoding UTF8
$r = Run-Driver $rootPm $planPm 120 -Clock $clockProd -ProductManifest $productManifestPath
Assert ($r.Code -eq 0) "candidate launch failed: $($r.Output)"
$stagedProduct = Join-Path $rootPm '29659\game\BepInEx\plugins\TitanWorlds.dll'
Assert ((Test-Path -LiteralPath $stagedProduct) -and ((Get-FileHash -LiteralPath $stagedProduct -Algorithm SHA256).Hash.ToLowerInvariant() -eq $candSha)) 'candidate DLL was not staged'
$prodRunDir = Join-Path $rootPm '29659\S0\drv-prod-ok-run'
$iniText = Get-Content -LiteralPath (Join-Path $prodRunDir 'probe-config.ini') -Raw
Assert ($iniText -match ('expectedProductSha=' + $candSha) -and $iniText -match 'expectedProductVersion=1\.1\.5') 'probe config product expectation mismatch'
$launchProd = Get-Content -LiteralPath (Join-Path $prodRunDir 'launch.json') -Raw | ConvertFrom-Json
Assert ($launchProd.productId -eq 'candidate-1.1.5-test' -and $launchProd.productVersion -eq '1.1.5' -and $launchProd.productSha256 -eq $candSha) 'launch product identity mismatch'
Assert ($launchProd.productManifestSha256 -eq (Get-FileHash -LiteralPath $productManifestPath -Algorithm SHA256).Hash.ToLowerInvariant()) 'launch product manifest hash mismatch'

$tmpItem = Get-Item -LiteralPath $tmp
if ($tmpItem.Parent.FullName.TrimEnd('\') -ne [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\') -or
    $tmpItem.Name -notmatch '^perf115-driver-safety-[0-9a-f]{32}$' -or ($tmpItem.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
    throw 'Unexpected driver fixture cleanup path'
}
Remove-Item -LiteralPath $tmpItem.FullName -Recurse -Force -ErrorAction SilentlyContinue
$env:TW_PERF_DRIVER_TEST = $oldTestMode
$env:TW_PERF_TEST_FAIL_LAUNCH_JSON = $oldFailLaunch
$env:TW_PERF_TEST_FAIL_WAIT_ONCE = $oldFailWait
$env:TW_PERF_TEST_SKIP_KILL = $oldSkipKill
$env:TW_PERF_TEST_FAIL_EXIT_RECEIPT = $oldFailExitReceipt
$env:TW_PERF_TEST_FAIL_GUARD_RECEIPT = $oldFailGuardReceipt
$env:TW_PERF_TEST_FAIL_LAST_GUARD_RECEIPT = $oldFailLastGuardReceipt
$env:TW_PERF_TEST_CANCEL_AFTER_RUN = $oldCancelAfter
$env:TW_PERF_TEST_CANCEL_DURING_RUN = $oldCancelDuring
if ($failures.Count -gt 0) { Write-Output ('driver safety FAIL: ' + ($failures -join '; ')); exit 1 }
Write-Output 'driver safety PASS'
