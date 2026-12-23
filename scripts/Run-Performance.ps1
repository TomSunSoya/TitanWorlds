param(
    [Parameter(Mandatory = $true)][string]$Root,
    [Parameter(Mandatory = $true)][string]$Plan,
    [switch]$PreflightOnly,
    [switch]$ProductOnly,
    [switch]$BatchPlayer,
    [string]$ManagerProfile = "",
    [switch]$Resume,
    [string]$Filter = "",
    [int]$TimeoutSeconds = 1800,
    [double]$TailSeconds = 120,
    [string]$CancelFile = "",
    [string]$TestClockFile = "",
    [string]$ProductManifest = ""
)
$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$Root = [IO.Path]::GetFullPath($Root)
$Plan = [IO.Path]::GetFullPath($Plan)
$analyzer = Join-Path $repoRoot 'tests\Performance\Analysis\perf115_analysis.py'
$expectedProductSha = '1a4821bfcb2c50f45d9648ebc497aaa8616609b665bc5c55c8774c888a467a7e'
$expectedAssemblies = @{
    '29659' = '35475698c4f8212fb67e2345f1c4427c3e6953be0ab3d049cd5af61fca6df67c'
    '29151' = 'ef314425dade51f529f184f07be136cd3c2660a6a81515603c7226fbe7ab1d8c'
}
$expectedGameVersions = @{ '29659' = '0.10.35.29659'; '29151' = '0.10.35.29151' }
$expectedProductVersion = '1.1.4'
$ProductManifestPath = if ($ProductManifest) { [IO.Path]::GetFullPath($ProductManifest) } else { '' }
$script:ProductManifestObj = $null
$script:ProductManifestSha = $null
$script:ResolvedProducts = @{}
$testMode = ($env:TW_PERF_DRIVER_TEST -eq '1')
# Never launch or wait on a real player when exercising the synthetic driver.
$processName = if ($testMode) { 'TWPerfTestStub' } else { 'DSPGAME' }
$exeName = "$processName.exe"
$windowStyle = if ($testMode -or $BatchPlayer) { 'Hidden' } else { 'Normal' }
if ($BatchPlayer -and ($ProductOnly -or $ManagerProfile)) { throw 'Batch mode requires the automatic probe' }
$script:TestClockEnabled = $false
$script:TestClock = [DateTime]::UtcNow

function Fail([string]$Message) { throw $Message }
function Get-Sha256([string]$Path) {
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) { Fail "File missing for hash: $Path" }
    (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
}
function Get-NowUtc {
    if ($script:TestClockEnabled) { return $script:TestClock }
    return [DateTime]::UtcNow
}
# The OS peak can briefly lag the working set on a growing process. Preserve
# the sample, retry only that auxiliary counter and log every attempt. A
# failed retry leaves the original inconsistency visible to strict validation.
function Read-ProcessPeakAgain($Process, [int]$Index, [long]$Working, [long]$Initial, $Retries) {
    $attempts = [Collections.Generic.List[long]]::new()
    $result = $Initial
    for ($attempt = 0; $attempt -lt 2; $attempt++) {
        try {
            $Process.Refresh()
            $peak = [long]$Process.PeakWorkingSet64
        } catch {
            $attempts.Add(-1)
            break
        }
        $attempts.Add($peak)
        if ($peak -ge $Working) { $result = $peak; break }
    }
    $Retries.Add([ordered]@{ sample = $Index; working = $Working; initial = $Initial; peaks = $attempts.ToArray() })
    return $result
}
function Write-ProcessSamples([string]$Folder, $Lines, $Retries) {
    if ($Lines.Count -eq 0) { return }
    $utf8 = [Text.UTF8Encoding]::new($false)
    $audit = ConvertTo-Json -InputObject ($Retries.ToArray()) -Depth 4 -Compress
    [IO.File]::WriteAllText((Join-Path $Folder 'process-peak-retries.json'), $audit, $utf8)
    $rows = @('offset_ms,cpu_ms_total,working_set_bytes,private_bytes,peak_working_set_bytes') + $Lines.ToArray()
    [IO.File]::WriteAllLines((Join-Path $Folder 'process-resources.csv'), [string[]]$rows, $utf8)
}
function Set-TestClock([DateTime]$Value) {
    if ($script:TestClockEnabled) { $script:TestClock = $Value }
}
function Wait-UntilUtc([DateTime]$Target) {
    if ($script:TestClockEnabled) {
        if ($script:TestClock -lt $Target) { $script:TestClock = $Target }
        return
    }
    while ([DateTime]::UtcNow -lt $Target) { Start-Sleep -Milliseconds 250 }
}
function Write-JsonFile([string]$Path, $Value) {
    $tmp = "$Path.tmp"
    $Value | ConvertTo-Json -Depth 16 | Set-Content -LiteralPath $tmp -Encoding UTF8
    if (Test-Path -LiteralPath $Path) { Remove-Item -LiteralPath $Path -Force }
    Move-Item -LiteralPath $tmp -Destination $Path
}
function Read-Json([string]$Path) {
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) { Fail "File missing: $Path" }
    return (Get-Content -LiteralPath $Path -Raw -Encoding UTF8 | ConvertFrom-Json)
}
function Initialize-ProductManifest {
    if (-not $ProductManifestPath) { return }
    if (-not (Test-Path -LiteralPath $ProductManifestPath -PathType Leaf)) { Fail "Product manifest missing: $ProductManifestPath" }
    $obj = Read-Json $ProductManifestPath
    if ([string]$obj.schema -cne 'titanworlds-perf115-tested-products-v1') { Fail 'Product manifest schema mismatch' }
    if ($null -eq $obj.products -or -not ($obj.products.PSObject.Properties | Measure-Object).Count) { Fail 'Product manifest products missing' }
    $baseline = $obj.products.'baseline-1.1.4'
    if ($null -eq $baseline -or [string]$baseline.version -cne $expectedProductVersion -or ([string]$baseline.dllSha256) -notmatch '^[0-9a-fA-F]{64}$') {
        Fail 'Product manifest baseline malformed'
    }
    if (-not $testMode -and ([string]$baseline.dllSha256).ToLowerInvariant() -ne $expectedProductSha) {
        Fail 'Product manifest baseline differs from frozen 1.1.4'
    }
    if ($null -eq $obj.probeBindings -or @($obj.probeBindings).Count -lt 1) { Fail 'Product manifest probeBindings missing' }
    foreach ($b in @($obj.probeBindings)) {
        if (-not $b.probeVersion -or ([string]$b.sourceCommit) -notmatch '^[0-9a-fA-F]{40}$' -or ([string]$b.sourceSha256) -notmatch '^[0-9a-fA-F]{64}$') { Fail 'Product manifest probe binding malformed' }
        if (-not $b.compiledAgainst -or $null -eq $obj.products.($b.compiledAgainst)) { Fail 'Product manifest probe binding compiledAgainst missing' }
        if ($null -eq $b.products -or @($b.products).Count -eq 0) { Fail 'Product manifest probe binding products missing' }
        foreach ($productKey in @($b.products)) { if ($null -eq $obj.products.($productKey)) { Fail "Product manifest probe binding references unknown product $productKey" } }
        foreach ($prop in $b.builds.PSObject.Properties) {
            if ($prop.Name -notin @('29659', '29151') -or ([string]$prop.Value) -notmatch '^[0-9a-fA-F]{64}$') { Fail 'Product manifest probe binding build hash invalid' }
        }
    }
    $script:ProductManifestObj = $obj
    $script:ProductManifestSha = Get-Sha256 $ProductManifestPath
}
function Resolve-Product($Run) {
    if ($null -eq $script:ProductManifestObj) {
        return [ordered]@{ id = 'baseline-1.1.4'; version = $expectedProductVersion; dllSha256 = $expectedProductSha; role = 'baseline'; sampleFile = 'TitanWorlds-1.1.4.dll'; sourceCommit = $null; zipSha256 = $null }
    }
    $productKey = if ($Run.PSObject.Properties['product'] -and $Run.product) { [string]$Run.product } else { 'baseline-1.1.4' }
    if ($script:ResolvedProducts.ContainsKey($productKey)) { return $script:ResolvedProducts[$productKey] }
    $prop = $script:ProductManifestObj.products.PSObject.Properties[$productKey]
    if ($null -eq $prop) { Fail "Product $productKey missing from tested-products manifest" }
    $p = $prop.Value
    $ver = [string]$p.version
    $sha = ([string]$p.dllSha256).ToLowerInvariant()
    $role = [string]$p.role
    $sample = [string]$p.sampleFile
    if (-not $ver -or $ver -notmatch '^[A-Za-z0-9][A-Za-z0-9._+-]{0,31}$') { Fail "Invalid product version for $productKey" }
    if ($sha -notmatch '^[0-9a-f]{64}$') { Fail "Invalid product dllSha256 for $productKey" }
    if ($role -notin @('baseline', 'candidate', 'fallback', 'diagnostic')) { Fail "Invalid product role for $productKey" }
    if (-not $sample -or $sample -in @('.', '..') -or $sample -match '[\\/:*?"<>|]') { Fail "Invalid product sampleFile for $productKey" }
    if ($p.zipSha256 -and ([string]$p.zipSha256) -notmatch '^[0-9a-fA-F]{64}$') { Fail "Invalid product zipSha256 for $productKey" }
    if ($p.sourceCommit -and ([string]$p.sourceCommit) -notmatch '^[0-9a-fA-F]{40}$') { Fail "Invalid product sourceCommit for $productKey" }
    $entry = [ordered]@{ id = $productKey; version = $ver; dllSha256 = $sha; role = $role; sampleFile = $sample; sourceCommit = [string]$p.sourceCommit; zipSha256 = [string]$p.zipSha256 }
    $script:ResolvedProducts[$productKey] = $entry
    return $entry
}
function Write-Ini([string]$Path, $Values) {
    $lines = foreach ($k in $Values.Keys) { "$k=$($Values[$k])" }
    [IO.File]::WriteAllLines($Path, [string[]]$lines, (New-Object System.Text.UTF8Encoding($false)))
}
function Read-RealOptions([string]$Path) {
    [ordered]@{
        sha256 = (Get-Sha256 $Path)
        writeTimeUtc = [IO.File]::GetLastWriteTimeUtc($Path).ToString('o')
        unixNs = ([IO.File]::GetLastWriteTimeUtc($Path).ToFileTimeUtc() - 116444736000000000L) * 100L
        attributes = [int][IO.File]::GetAttributes($Path)
    }
}
function Assert-SafeName([string]$Value, [string]$Kind) {
    if ([string]::IsNullOrWhiteSpace($Value)) { Fail "Missing $Kind" }
    if ($Value -in @('.', '..') -or $Value -match '[\\/:*?"<>|]' -or $Value -notmatch '^[A-Za-z0-9][A-Za-z0-9_.-]{0,127}$') { Fail "Unsafe $Kind : $Value" }
    return $Value
}
function Assert-WithinRoot([string]$Candidate, [string]$Label, [switch]$AllowRoot) {
    $full = [IO.Path]::GetFullPath($Candidate)
    $rootFull = [IO.Path]::GetFullPath($Root)
    $inside = $full.Equals($rootFull, [StringComparison]::OrdinalIgnoreCase) -or $full.StartsWith($rootFull + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)
    if (-not $inside -or (-not $AllowRoot -and $full.Equals($rootFull, [StringComparison]::OrdinalIgnoreCase))) { Fail "$Label outside isolated root: $Candidate" }
    $cur = $full
    while ($cur.Length -ge $rootFull.Length) {
        $item = Get-Item -LiteralPath $cur -Force -ErrorAction SilentlyContinue
        if ($null -ne $item -and (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0)) { Fail "$Label reparse point rejected: $Candidate" }
        $parent = Split-Path -Parent $cur
        if ([string]::IsNullOrEmpty($parent) -or $parent -eq $cur) { break }
        $cur = $parent
    }
    return $full
}
function Assert-CleanManager([string]$Game, [string]$Hash) {
    $profileRoot = Assert-WithinRoot $ManagerProfile 'client profile'
    $bep = Assert-WithinRoot (Join-Path $profileRoot 'BepInEx') 'client loader'
    $manifest = Assert-WithinRoot (Join-Path $profileRoot 'mods.yml') 'client package record'
    if (!(Test-Path -LiteralPath $manifest -PathType Leaf)) { Fail 'Missing client package record' }
    if (@(Get-ChildItem -LiteralPath $bep -Recurse -Force |
          Where-Object { $_.Attributes -band [IO.FileAttributes]::ReparsePoint }).Count) {
        Fail 'Unexpected link in client profile'
    }
    $dlls = @(Get-ChildItem -LiteralPath $bep -Recurse -Filter '*.dll' -File -Force)
    $plugins = @(Get-ChildItem -LiteralPath (Join-Path $bep 'plugins') -Recurse -Filter '*.dll' -File -Force)
    if ($plugins.Count -ne 1 -or $plugins[0].Name -cne 'TitanWorlds.dll' -or (Get-Sha256 $plugins[0].FullName) -ne $Hash) {
        Fail 'Client profile must contain only the verified product'
    }
    $core = @(Get-ChildItem -LiteralPath (Join-Path $Game 'BepInEx\core') -File -Filter '*.dll')
    if (!$core.Count -or $dlls.Count -ne ($core.Count + 2)) { Fail 'Unexpected client loader payload' }
    foreach ($file in $core) {
        if ((Get-Sha256 (Join-Path $bep "core\$($file.Name)")) -ne (Get-Sha256 $file.FullName)) {
            Fail 'Client loader differs from reference core'
        }
    }
    if ((Get-Sha256 (Join-Path $bep 'patchers\DeepSteamGuard.dll')) -ne
        (Get-Sha256 (Join-Path $Game 'BepInEx\patchers\DeepSteamGuard.dll'))) {
        Fail 'Unexpected client upload guard'
    }
    if (@(Get-ChildItem -LiteralPath (Join-Path $Game 'BepInEx\plugins') -Force).Count) {
        Fail 'The fallback game plugin folder must remain empty in a client test'
    }
}
function Get-NativeFiles([string]$GameDir) {
    $base = [IO.Path]::GetFullPath($GameDir)
    $result = [ordered]@{}
    foreach ($p in Get-ChildItem -LiteralPath $base -Recurse -File -ErrorAction SilentlyContinue) {
        $rel = $p.FullName.Substring($base.Length).TrimStart('\', '/').Replace('\', '/')
        if ($rel.StartsWith('Configs/')) { continue }
        if ($rel.StartsWith('BepInEx/') -and -not $rel.StartsWith('BepInEx/core/')) { continue }
        $result[$rel] = Get-Sha256 $p.FullName
    }
    return $result
}
$script:Python = $null
function Get-Python {
    if ($script:Python) { return $script:Python }
    $cmd = Get-Command python -ErrorAction SilentlyContinue
    if ($null -eq $cmd) { Fail 'python executable not found for shared plan/validation checks' }
    $script:Python = $cmd.Source
    return $script:Python
}
function Invoke-PythonAnalyzer([string[]]$Arguments) {
    $out = & (Get-Python) -B -X utf8 $analyzer @Arguments 2>&1 | Out-String
    return [pscustomobject]@{ Code = $LASTEXITCODE; Output = $out }
}

if ($TailSeconds -lt 120) { Fail "TailSeconds must be >= 120" }
if (-not (Test-Path -LiteralPath $Root -PathType Container)) { Fail "Isolated root not found: $Root" }
Assert-WithinRoot $Root 'Isolated root' -AllowRoot | Out-Null
Initialize-ProductManifest
if ($testMode -and $TestClockFile) {
    $script:TestClockEnabled = $true
    $script:TestClockFile = [IO.Path]::GetFullPath($TestClockFile)
    if (Test-Path -LiteralPath $script:TestClockFile) {
        $script:TestClock = [DateTime]::Parse((Get-Content -LiteralPath $script:TestClockFile -Raw).Trim(), [Globalization.CultureInfo]::InvariantCulture, [Globalization.DateTimeStyles]::RoundtripKind).ToUniversalTime()
    } else {
        $script:TestClock = [DateTime]::UtcNow
        Set-Content -LiteralPath $script:TestClockFile -Value $script:TestClock.ToString('o') -Encoding UTF8
    }
}
function Update-TestClockFile {
    if ($script:TestClockEnabled) { Set-Content -LiteralPath $script:TestClockFile -Value $script:TestClock.ToString('o') -Encoding UTF8 }
}
if (@(Get-Process -Name $processName -ErrorAction SilentlyContinue).Count -gt 0) { Fail 'A DSPGAME process is already active; refusing to start' }
if ($testMode) {
    $realOptions = Join-Path $Root 'setup\test-real-options.xml'
} else {
    $realOptions = Join-Path ([Environment]::GetFolderPath('MyDocuments')) 'Dyson Sphere Program/options.xml'
    $expectedReal = [IO.Path]::GetFullPath((Join-Path $env:USERPROFILE 'Documents/Dyson Sphere Program/options.xml'))
    if ([IO.Path]::GetFullPath($realOptions) -ine $expectedReal) { Fail 'Documents lookup mismatch for real options.xml' }
}
# Shared canonical plan signature from the Python validator module.
$sigRes = Invoke-PythonAnalyzer @('plan-signature', '--plan', $Plan)
if ($sigRes.Code -ne 0) { Fail "Plan rejected: $($sigRes.Output.Trim())" }
$sigObj = $sigRes.Output | ConvertFrom-Json
$planSignature = [string]$sigObj.signature
if ($planSignature -notmatch '^[0-9a-f]{64}$') { Fail 'Plan signature invalid' }
$planJson = Read-Json $Plan
$planSha = Get-Sha256 $Plan
$runs = @($planJson.runs)
if ($runs.Count -eq 0) { Fail 'Plan has no runs' }
if ($ManagerProfile) {
    if (!$ProductOnly) { Fail 'An isolated manager profile requires -ProductOnly' }
    $ManagerProfile = Assert-WithinRoot $ManagerProfile 'client profile'
}
if ($ProductOnly) {
    # Operator-controlled clean install. Never accept this as a measured run or
    # manufacture a probe report. Repeat visits use a new explicit run ID.
    if ($testMode -or $Resume -or $Filter -or !$ProductManifestPath -or $runs.Count -ne 1 -or
        $runs[0].mode -cne 'FIX' -or $runs[0].scenario -cne 'Clean' -or $runs[0].fixtureSpec -or
        $runs[0].fixtureDir -or $runs[0].saveAndFingerprint -or $runs[0].expectColdLoad -or
        $runs[0].diagnosticSmeltConflict -or $runs[0].primeFeed -or $runs[0].feedMode -ne 'none') {
        Fail 'ProductOnly requires one dedicated Clean/FIX plan, a product manifest and an interactive operator'
    }
} elseif (@($runs | Where-Object { $_.scenario -eq 'Clean' }).Count) {
    Fail 'Clean plans require -ProductOnly'
}
if ($Filter) {
    $patterns = $Filter.Split(',', [StringSplitOptions]::RemoveEmptyEntries)
    $runs = @($runs | Where-Object { $r = $_; @($patterns | Where-Object { $r.runId -like $_ -or "$($r.scenario):$($r.mode)" -like $_ }).Count -gt 0 })
}
if ($runs.Count -eq 0) { Fail 'No runs matched' }

foreach ($prun in $runs) {
    foreach ($key in @('fixtureSpec', 'fixtureDir')) {
        if ($prun.PSObject.Properties[$key] -and $prun.$key) {
            $candidate = [string]$prun.$key
            if ([IO.Path]::IsPathRooted($candidate)) { Assert-WithinRoot $candidate $key | Out-Null }
        }
    }
}
if (-not (Test-Path -LiteralPath $realOptions -PathType Leaf)) { Fail 'Real options.xml not found for read-only guard' }
$realOptionsBefore = Read-RealOptions $realOptions
if ($PreflightOnly) {
    $existingLock = Join-Path $Root 'setup\batch.lock'
    if (Test-Path -LiteralPath $existingLock) {
        try {
            $probeLock = [IO.File]::Open($existingLock, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
            $probeLock.Dispose()
        } catch { Fail 'Another guarded batch is still active (batch.lock held)' }
    }
}
$samplesManifestPath = Assert-WithinRoot (Join-Path $Root 'samples\samples-manifest.json') 'sample manifest'
$probeManifestPath = Assert-WithinRoot (Join-Path $Root 'probe-builds.json') 'probe manifest'
$probeManifest = $null
$probeManifestSha = $null
if (-not (Test-Path -LiteralPath $probeManifestPath)) { Fail 'probe-builds.json missing from isolated root' }
try { $probeManifest = Get-Content -LiteralPath $probeManifestPath -Raw -Encoding UTF8 | ConvertFrom-Json -AsHashtable } catch { Fail "probe-builds.json unreadable: $($_.Exception.Message)" }
$probeManifestSha = Get-Sha256 $probeManifestPath

function Test-Preflight($Run, [bool]$DeepNative) {
    $build = [string]$Run.build
    $buildRoot = Assert-WithinRoot (Join-Path $Root $build) 'build root'
    $game = Assert-WithinRoot (Join-Path $buildRoot 'game') 'game root'
    $profile = Assert-WithinRoot (Join-Path $buildRoot 'profile') 'profile root'
    $exe = Assert-WithinRoot (Join-Path $game $exeName) 'game executable'
    $asm = Assert-WithinRoot (Join-Path $game 'DSPGAME_Data\Managed\Assembly-CSharp.dll') 'assembly'
    if (-not (Test-Path -LiteralPath $exe) -or -not (Test-Path -LiteralPath $asm)) { Fail "Missing isolated game executable/assembly for $build" }
    $asmSha = Get-Sha256 $asm
    $pathTxt = Assert-WithinRoot (Join-Path $game 'Configs\path.txt') 'Configs/path.txt'
    if (-not (Test-Path -LiteralPath $pathTxt)) { Fail 'Missing isolated Configs/path.txt' }
    if ([IO.Path]::GetFullPath((Get-Content -LiteralPath $pathTxt -Raw).Trim()) -ine [IO.Path]::GetFullPath($profile)) { Fail 'Isolated profile path mismatch' }
    if ($null -eq $script:ProductManifestObj -and $Run.PSObject.Properties['product'] -and $Run.product -and ([string]$Run.product -cne 'baseline-1.1.4')) {
        Fail 'Plan product selector requires -ProductManifest'
    }
    $product = Resolve-Product $Run
    $prodSource = Assert-WithinRoot (Join-Path $Root ("samples\" + $product.sampleFile)) 'product DLL'
    if (-not (Test-Path -LiteralPath $prodSource)) { Fail "Product DLL missing from samples: $($product.sampleFile)" }
    $productSha = Get-Sha256 $prodSource
    if (-not $testMode) {
        if ($asmSha -ne $expectedAssemblies[$build]) { Fail "Isolated assembly hash mismatch for $build" }
        if ($productSha -ne $product.dllSha256) { Fail "Product DLL hash mismatch for $($product.id)" }
    } elseif ($null -ne $script:ProductManifestObj -and $productSha -ne $product.dllSha256) {
        Fail "Product DLL hash mismatch for $($product.id)"
    }
    $probe = Assert-WithinRoot (Join-Path $Root "build\probe$build\TitanWorlds.PerformanceProbe.dll") 'probe DLL'
    if (-not (Test-Path -LiteralPath $probe)) { Fail "Probe DLL missing: $probe" }
    if (-not $probeManifest['builds'].ContainsKey($build)) { Fail "probe-builds.json missing build $build" }
    $mb = $probeManifest['builds'][$build]
    if ($null -eq $mb['builds'] -or @($mb['builds']).Count -lt 1) { Fail "probe-builds.json missing independent build labels for $build" }
    $labelHashes = @($mb['builds'] | ForEach-Object { [string]$_['dllSha256'] } | Select-Object -Unique)
    if ($labelHashes.Count -ne 1 -or $labelHashes[0] -notmatch '^[0-9a-fA-F]{64}$') { Fail "probe-builds.json rebuild hashes disagree for $build" }
    $probeSha = Get-Sha256 $probe
    if (-not $testMode -or $null -ne $script:ProductManifestObj) {
        if ($probeSha -ne ([string]$mb['dllSha256']).ToLowerInvariant() -or $probeSha -ne $labelHashes[0].ToLowerInvariant()) { Fail 'Probe DLL hash differs from build manifest' }
        if ($mb['gameAssemblySha256'] -ne $asmSha) { Fail 'Probe manifest game assembly hash mismatch' }
        if ($null -ne $script:ProductManifestObj) {
            $matches = @($script:ProductManifestObj.probeBindings | Where-Object {
                [string]$_.probeVersion -in @('perf115-probe-1.1.0-r11', 'perf115-probe-1.1.0-r10', 'perf115-probe-1.1.0-r9', 'perf115-probe-1.1.0-r8') -and
                ([string]$_.sourceCommit).ToLowerInvariant() -eq ([string]$probeManifest['sourceCommit']).ToLowerInvariant() -and
                ([string]$_.sourceSha256).ToLowerInvariant() -eq ([string]$probeManifest['sourceSha256']).ToLowerInvariant() -and
                $_.builds.$build -and ([string]$_.builds.$build).ToLowerInvariant() -eq $probeSha -and
                @($_.products) -contains $product.id
            })
            if ($matches.Count -ne 1) { Fail 'Tested-products manifest has no unique probe binding for this product/build' }
            $binding = $matches[0]
            $compiled = $script:ProductManifestObj.products.($binding.compiledAgainst)
            if ($null -eq $compiled -or ([string]$mb['productSha256']).ToLowerInvariant() -ne ([string]$compiled.dllSha256).ToLowerInvariant()) { Fail 'Probe manifest compiled-against product mismatch' }
        } elseif (-not $testMode -and $mb['productSha256'] -ne $productSha) { Fail 'Probe manifest dependency hashes mismatch' }
    }
    $guard = Assert-WithinRoot (Join-Path $game 'BepInEx\patchers\DeepSteamGuard.dll') 'upload guard patcher'
    if (-not (Test-Path -LiteralPath $guard)) { Fail 'Upload guard patcher missing' }
    $audioFixture = Join-Path (Split-Path $guard) 'NullAudio.dll'
    if (Test-Path -LiteralPath $audioFixture) {
        if (!$BatchPlayer -or $build -ne '29659' -or
            (Get-Sha256 (Assert-WithinRoot $audioFixture 'audio fixture')) -ne 'dd0a3b509f9dd3163ba1ed5b69810abbf797b9ca654e829970efc3e44735485b') {
            Fail 'Unexpected test-only audio fixture'
        }
    }
    if ($ProductOnly) {
        $pinnedGuard = @{
            '29151' = 'ae6fd66a706b62d72897db23b3473a5d6737e1e78105903472b1de88e3ca07ae'
            '29659' = '038b245788c943bd092ab503b8bae07334084ad7822e723defc770a01923ac2f'
        }
        if ((Get-Sha256 $guard) -ne $pinnedGuard[$build] -or
            @(Get-ChildItem -LiteralPath (Split-Path $guard) -Recurse -File -Filter '*.dll').Count -ne 1) {
            Fail 'ProductOnly requires the independent upload guard alone'
        }
    }
    $loader = Assert-WithinRoot (Join-Path $game 'BepInEx\core\BepInEx.dll') 'BepInEx loader'
    if (-not (Test-Path -LiteralPath $loader)) { Fail 'BepInEx loader missing' }
    if (-not $testMode -and [Reflection.AssemblyName]::GetAssemblyName($loader).Version.ToString() -ne '5.4.17.0') { Fail 'Unexpected BepInEx version' }
    # Nested/unknown plugin paths are rejected before any payload mutation.
    $plugins = Assert-WithinRoot (Join-Path $game 'BepInEx\plugins') 'plugins directory'
    if (-not (Test-Path -LiteralPath $plugins)) { Fail 'plugins directory missing' }
    $badPlugins = @(Get-ChildItem -LiteralPath $plugins -Recurse -Force -ErrorAction SilentlyContinue |
        Where-Object { $_.PSIsContainer -or $_.Name -notin @('TitanWorlds.dll', 'TitanWorlds.PerformanceProbe.dll') })
    if ($badPlugins.Count -gt 0) { Fail "Refusing unknown/nested plugin entry: $($badPlugins[0].Name)" }
    if ($ManagerProfile) { Assert-CleanManager $game $productSha }
    $template = Assert-WithinRoot (Join-Path $Root 'setup\options-template.xml') 'options template'
    if (-not (Test-Path -LiteralPath $template)) { Fail 'options-template.xml missing' }
    try {
        [xml]$tpl = [IO.File]::ReadAllText($template)
        if ($null -eq $tpl.SelectSingleNode('//LogicalFrameThreadsCount') -or
            $null -eq $tpl.SelectSingleNode('//ParallelFramework/ParallelThreadCount') -or
            $null -eq $tpl.SelectSingleNode('//ParallelFramework/AutoThreadStrategy')) { Fail 'options template missing thread nodes' }
    } catch { if ($_.Exception.Message -like 'options template*') { throw } else { Fail 'options template invalid XML' } }
    if (-not (Test-Path -LiteralPath (Join-Path $profile 'Dyson Sphere Program'))) { Fail 'isolated profile document directory missing' }
    $slot = [string]$Run.slot
    Assert-SafeName $slot 'slot' | Out-Null
    $sampleDir = Assert-WithinRoot (Join-Path $Root "samples\$slot") 'sample directory'
    if ($Run.PSObject.Properties['slotSourceRun'] -and $Run.slotSourceRun) {
        $sourceRun = Assert-SafeName ([string]$Run.slotSourceRun) 'slotSourceRun'
        $sourceScenario = if ($Run.PSObject.Properties['slotSourceScenario'] -and $Run.slotSourceScenario) { [string]$Run.slotSourceScenario } else { [string]$Run.scenario }
        Assert-SafeName $sourceScenario 'slotSourceScenario' | Out-Null
        $sampleDir = Assert-WithinRoot (Join-Path $Root "$build\$sourceScenario\$sourceRun\saved") 'slot source saved directory'
    }
    $main = Assert-WithinRoot (Join-Path $sampleDir "$slot.dsv") 'sample main save'
    $side = Assert-WithinRoot (Join-Path $sampleDir "$slot.dsv.twmeta") 'sample sidecar'
    if (-not (Test-Path -LiteralPath $main) -or -not (Test-Path -LiteralPath $side)) { Fail "Frozen sample files missing for slot $slot" }
    $mainSha = Get-Sha256 $main
    $sideSha = Get-Sha256 $side
    try {
        $sj = Read-Json $side
        if (([string]$sj.mainSaveSha256).ToLowerInvariant() -ne $mainSha) { Fail "Sidecar main hash mismatch for $slot" }
        if ([long]$sj.mainSaveBytes -ne (Get-Item -LiteralPath $main).Length) { Fail "Sidecar main byte length mismatch for $slot" }
        $digest = [string]$sj.contractSha256
        if ($Run.mode -ceq 'FIX' -and $Run.scenario -ceq 'Archive' -and
            $sj.schema -ceq 'titanworlds-p5-virtual-anchor-savemeta' -and $sj.schemaVersion -eq 1) {
            # P5 stores the digest inside its own contract. The fixture calls
            # VirtualAnchorMetadataStore.Load before it enters the load flow.
            $digest = [string]$sj.contract.contractSha256
        }
        if ($digest -notmatch '^[0-9a-f]{64}$' -or $digest -eq ('0' * 64)) { Fail "Sample sidecar contract hash invalid for $slot" }
    } catch { if ($_.Exception.Message -like '*sidecar*' -or $_.Exception.Message -like '*Sidecar*') { throw } else { Fail "Sample sidecar unreadable: $($_.Exception.Message)" } }
    $originTool = Join-Path $repoRoot 'tests\Performance\Analysis\save_origin.py'
    $writer = (& (Get-Python) -B $originTool $main $build 2>&1 | Out-String).Trim()
    if ($LASTEXITCODE -ne 0 -or $writer -notin @('29151', '29659')) { Fail "Save writer validation failed: $writer" }
    if ($Run.PSObject.Properties['slotSourceRun'] -and $Run.slotSourceRun) {
        if ($writer -ne $build) { Fail "Saved artifact writer differs from source run build" }
    } else {
        $manifest = Read-Json $samplesManifestPath
        $m = $manifest.$slot
        if (!$m -or $m.mainSha256 -ne $mainSha -or $m.sidecarSha256 -ne $sideSha) {
            Fail "Missing or mismatched sample manifest hashes for $slot"
        }
        if ([string]$m.writerBuild -ne $writer) { Fail "Sample manifest writerBuild mismatch for $slot" }
    }
    if ($Run.PSObject.Properties['expectedSavedSha'] -and $Run.expectedSavedSha -and ([string]$Run.expectedSavedSha).ToLowerInvariant() -ne $mainSha) {
        Fail "Expected saved SHA differs from sample source for $slot"
    }
    if ($Run.PSObject.Properties['expectColdLoad'] -and $Run.expectColdLoad) {
        $srcScenario = if ($Run.PSObject.Properties['slotSourceScenario'] -and $Run.slotSourceScenario) { [string]$Run.slotSourceScenario } else { [string]$Run.scenario }
        $srcRun = if ($Run.PSObject.Properties['slotSourceRun']) { [string]$Run.slotSourceRun } else { '' }
        if (-not $srcRun) { Fail 'expectColdLoad requires slotSourceRun' }
        $efp = Assert-WithinRoot (Join-Path $Root "$build\$srcScenario\$srcRun\saved-fingerprint.json") 'expected saved fingerprint'
        if (-not (Test-Path -LiteralPath $efp)) { Fail "Missing source saved-fingerprint.json for cold load" }
        $esig = Read-Json $efp
        if ($esig.mainSha256 -ne $mainSha) { Fail 'Source saved-fingerprint hash differs from cold sample' }
    }
    # Target save conflicts are checked before any payload mutation.
    $saveDir = Assert-WithinRoot (Join-Path $profile 'Dyson Sphere Program\Save') 'isolated save dir'
    if (Test-Path -LiteralPath $saveDir) {
        foreach ($ext in @('.dsv', '.dsv.twmeta')) {
            $dst = Assert-WithinRoot (Join-Path $saveDir "$slot$ext") 'save destination'
            if (Test-Path -LiteralPath $dst) {
                $src = if ($ext -eq '.dsv') { $main } else { $side }
                if ((Get-Sha256 $dst) -ne (Get-Sha256 $src)) { Fail "Refusing to overwrite existing different save file $dst" }
            }
        }
    }
    $saveSlot = if ($Run.PSObject.Properties['saveSlot'] -and $Run.saveSlot) { Assert-SafeName ([string]$Run.saveSlot) 'saveSlot' } else { '' }
    if ($saveSlot -and (Test-Path -LiteralPath $saveDir)) {
        foreach ($ext in @('.dsv', '.dsv.twmeta', '.moddsv')) {
            $p = Assert-WithinRoot (Join-Path $saveDir "$saveSlot$ext") 'save output path'
            if (Test-Path -LiteralPath $p) { Fail "Refusing to overwrite existing saved artifact $p" }
        }
    }
    if ($DeepNative -and -not $testMode) {
        $refPath = Assert-WithinRoot (Join-Path $Root "setup\native-reference-$build.json") 'native reference'
        if (-not (Test-Path -LiteralPath $refPath)) { Fail "Missing setup/native-reference-$build.json" }
        $ref = Read-Json $refPath
        $actual = Get-NativeFiles $game
        $diff = @()
        foreach ($prop in $ref.PSObject.Properties) {
            $rel = $prop.Name
            if (-not $actual.Contains($rel)) { $diff += $rel; continue }
            if ($actual[$rel] -ne $prop.Value) { $diff += $rel }
        }
        if ($actual.Count -ne @($ref.PSObject.Properties).Count) { $diff += 'unexpected-extra-native-file' }
        if ($diff.Count -gt 0) { Fail "Native integrity mismatch ($($diff.Count)); first: $($diff[0])" }
    }
    return [ordered]@{
        runId = [string]$Run.runId; build = $build; assemblySha256 = $asmSha; productSha256 = $productSha
        productId = $product.id; productVersion = $product.version; productManifestSha256 = $script:ProductManifestSha
        probeSha256 = $probeSha; guardSha256 = (Get-Sha256 $guard); manifestSha256 = $probeManifestSha
        slot = $slot; mainSha256 = $mainSha; sidecarSha256 = $sideSha; sampleWriterBuild = $writer
        screen = "$($Run.width)x$($Run.height)"
    }
}

function Set-IsolatedOptions($Run, [string]$ProfileDir, [string]$RunDir) {
    $opt = Assert-WithinRoot (Join-Path $ProfileDir 'Dyson Sphere Program\options.xml') 'isolated options.xml'
    $template = Assert-WithinRoot (Join-Path $Root 'setup\options-template.xml') 'options template'
    Copy-Item -LiteralPath $template -Destination $opt -Force
    [xml]$xml = [IO.File]::ReadAllText($opt)
    $video = $xml.Options.Video
    $video.ResolutionWidth = [string]$Run.width
    $video.ResolutionHeight = [string]$Run.height
    $displayMode = if ($Run.PSObject.Properties['displayMode'] -and $Run.displayMode) { [string]$Run.displayMode } else { 'fullscreen' }
    if ($displayMode -eq 'fullscreen') { $video.Fullscreen = '1'; $video.DisplayMode = '0' } else { $video.Fullscreen = '0'; $video.DisplayMode = '0' }
    $ban = $xml.SelectSingleNode('//DataUploadToTheMilkyWay')
    if ($ProductOnly -and !$ban) { Fail 'Missing upload opt-out setting' }
    if ($ban) { $ban.InnerText = '2' }
    $workers = if ($Run.PSObject.Properties['requestedWorkers'] -and $null -ne $Run.requestedWorkers) { [string][int]$Run.requestedWorkers } else { '15' }
    $threadNode = $xml.SelectSingleNode('//LogicalFrameThreadsCount')
    if ($null -eq $threadNode) { Fail 'LogicalFrameThreadsCount node missing in options template' }
    $threadNode.InnerText = $workers
    $pf = $xml.SelectSingleNode('//ParallelFramework')
    if ($null -eq $pf) { Fail 'ParallelFramework node missing in options template' }
    if ($null -ne $pf.Attributes['enabled']) { $pf.Attributes['enabled'].Value = '1' }
    $pnode = $pf.SelectSingleNode('ParallelThreadCount'); $anode = $pf.SelectSingleNode('AutoThreadStrategy')
    if ($null -eq $pnode -or $null -eq $anode) { Fail 'ParallelFramework thread nodes missing in options template' }
    $pnode.InnerText = $workers
    $auto = if ($Run.PSObject.Properties['autoThreadStrategy'] -and $null -ne $Run.autoThreadStrategy) { [string][int]$Run.autoThreadStrategy } else { '1' }
    $anode.InnerText = $auto
    $xml.Save($opt)
    $used = Assert-WithinRoot (Join-Path $RunDir 'options-used.xml') 'options-used snapshot'
    Copy-Item -LiteralPath $opt -Destination $used -Force
    [xml]$check = [IO.File]::ReadAllText($opt)
    $rb = [ordered]@{
        templateSha256 = (Get-Sha256 $template); optionsSha256 = (Get-Sha256 $opt)
        requestedWorkers = [int]$workers; parallelThreadCount = [int]$check.SelectSingleNode('//ParallelFramework/ParallelThreadCount').InnerText
        autoThreadStrategy = [int]$check.SelectSingleNode('//ParallelFramework/AutoThreadStrategy').InnerText
        logicalFrameThreadsCount = [int]$check.SelectSingleNode('//LogicalFrameThreadsCount').InnerText
        width = [int]$check.Options.Video.ResolutionWidth; height = [int]$check.Options.Video.ResolutionHeight
    }
    if ($rb.parallelThreadCount -ne [int]$workers -or $rb.autoThreadStrategy -ne [int]$auto -or $rb.logicalFrameThreadsCount -ne [int]$workers -or
        $rb.width -ne [int]$Run.width -or $rb.height -ne [int]$Run.height) { Fail "options readback mismatch for $([string]$Run.runId)" }
    Write-JsonFile (Join-Path $RunDir 'options-readback.json') $rb
    return $rb
}

function Build-ProbeIni($Run, [string]$RunDir, $Preflight) {
    $product = Resolve-Product $Run
    $build = [string]$Run.build
    $buildRoot = Join-Path $Root $build
    $profile = Join-Path $buildRoot 'profile'
    $game = Join-Path $buildRoot 'game'
    $vals = [ordered]@{
        runId = [string]$Run.runId; build = $build; scenario = [string]$Run.scenario
        mode = [string]$Run.mode; slot = [string]$Run.slot
        saveSlot = if ($Run.PSObject.Properties['saveSlot'] -and $Run.saveSlot) { [string]$Run.saveSlot } else { '' }
        warmupSeconds = if ($Run.PSObject.Properties['warmupSeconds']) { [string]$Run.warmupSeconds } else { '10' }
        windowSeconds = if ($Run.PSObject.Properties['windowSeconds']) { [string]$Run.windowSeconds } else { '20' }
        windowCount = if ($Run.PSObject.Properties['windowCount']) { [string]$Run.windowCount } else { '3' }
        windowNames = if ($Run.PSObject.Properties['windowNames'] -and $Run.windowNames) { [string]$Run.windowNames } else { '' }
        extraObservationSeconds = if ($Run.PSObject.Properties['extraObservationSeconds']) { [string]$Run.extraObservationSeconds } else { '0' }
        requestedWorkers = if ($Run.PSObject.Properties['requestedWorkers']) { [string]$Run.requestedWorkers } else { '15' }
        expectedWidth = if ($Run.PSObject.Properties['width']) { [string]$Run.width } else { '3840' }
        expectedHeight = if ($Run.PSObject.Properties['height']) { [string]$Run.height } else { '2160' }
        expectedGameVersion = $expectedGameVersions[$build]; expectedUnityVersion = '2022.3.62f3c1'
        expectedAssemblySha = $expectedAssemblies[$build]; expectedProductSha = $product.dllSha256
        expectedProductVersion = $product.version
        expectedGameRoot = $game; expectedProfileDir = $profile
        feedMode = if ($Run.PSObject.Properties['feedMode'] -and $Run.feedMode) { [string]$Run.feedMode } else { 'none' }
        feedIntervalTicks = if ($Run.PSObject.Properties['feedIntervalTicks']) { [string]$Run.feedIntervalTicks } else { '160' }
        feedRemainder = if ($Run.PSObject.Properties['feedRemainder']) { [string]$Run.feedRemainder } else { '0' }
        feedStopAfterReadyTicks = if ($Run.PSObject.Properties['feedStopAfterReadyTicks']) { [string]$Run.feedStopAfterReadyTicks } else { '-1' }
        feedResumeAfterReadyTicks = if ($Run.PSObject.Properties['feedResumeAfterReadyTicks']) { [string]$Run.feedResumeAfterReadyTicks } else { '-1' }
        primeFeed = if ($Run.PSObject.Properties['primeFeed'] -and $Run.primeFeed) { '1' } else { '0' }
        checkPlan = if ($Run.PSObject.Properties['checkPlan'] -and $Run.checkPlan) { [string]$Run.checkPlan } else { 'none' }
        checkStartTick = if ($Run.PSObject.Properties['checkStartTick']) { [string]$Run.checkStartTick } else { '10320' }
        checkEndTick = if ($Run.PSObject.Properties['checkEndTick']) { [string]$Run.checkEndTick } else { '11040' }
        checkIntervalTicks = if ($Run.PSObject.Properties['checkIntervalTicks']) { [string]$Run.checkIntervalTicks } else { '120' }
        componentDetail = if ($Run.PSObject.Properties['componentDetail'] -and $Run.componentDetail) { '1' } else { '0' }
        cameraPreset = if ($Run.PSObject.Properties['cameraPreset'] -and $Run.cameraPreset) { [string]$Run.cameraPreset } else { 'surface' }
        windowAction = if ($Run.PSObject.Properties['windowAction'] -and $Run.windowAction) { [string]$Run.windowAction } else { 'steady' }
        saveAndFingerprint = if ($Run.PSObject.Properties['saveAndFingerprint'] -and $Run.saveAndFingerprint) { '1' } else { '0' }
        expectColdLoad = if ($Run.PSObject.Properties['expectColdLoad'] -and $Run.expectColdLoad) { '1' } else { '0' }
        expectedSavedSha = if ($Run.PSObject.Properties['expectedSavedSha']) { [string]$Run.expectedSavedSha } else { '' }
        expectedSavedEntities = if ($Run.PSObject.Properties['expectedSavedEntities']) { [string]$Run.expectedSavedEntities } else { '-1' }
        gpuSampledExternally = if ($Run.PSObject.Properties['gpuSampledExternally'] -and $Run.gpuSampledExternally) { '1' } else { '0' }
        inspectAtReady = if ($Run.PSObject.Properties['inspectAtReady'] -and $Run.inspectAtReady) { '1' } else { '0' }
        maxEntitiesForDetail = if ($Run.PSObject.Properties['maxEntitiesForDetail']) { [string]$Run.maxEntitiesForDetail } else { '200000' }
    }
    if ($Run.PSObject.Properties['coldLoadObservation'] -and $Run.coldLoadObservation) { $vals['coldLoadObservation'] = [string]$Run.coldLoadObservation }
    if ($Run.PSObject.Properties['feedClearDuringPause']) { $vals['feedClearDuringPause'] = if ($Run.feedClearDuringPause) { '1' } else { '0' } }
    if ($Run.PSObject.Properties['feedStopTick']) { $vals['feedStopTick'] = [string]$Run.feedStopTick }
    if ($Run.PSObject.Properties['feedResumeTick']) { $vals['feedResumeTick'] = [string]$Run.feedResumeTick }
    if ($Run.PSObject.Properties['feedSplitTick']) { $vals['feedSplitTick'] = [string]$Run.feedSplitTick }
    if ($Run.PSObject.Properties['feedDelayedResume']) { $vals['feedDelayedResume'] = if ($Run.feedDelayedResume) { '1' } else { '0' } }
    if ($Run.PSObject.Properties['diagnosticSmeltConflict'] -and $Run.diagnosticSmeltConflict) { $vals['diagnosticSmeltConflict'] = '1' }
    if ($Run.PSObject.Properties['disableNativeCounters'] -and $Run.disableNativeCounters) { $vals['disableNativeCounters'] = '1' }
    if ($Run.PSObject.Properties['disableMetricRead'] -and $Run.disableMetricRead) { $vals['disableMetricRead'] = '1' }
    if ($Run.PSObject.Properties['disableResources'] -and $Run.disableResources) { $vals['disableResources'] = '1' }
    Write-Ini (Join-Path $RunDir 'probe-config.ini') $vals
}

function Install-RunPayload($Run, [string]$RunDir, $Preflight, $OptionsReadback) {
    $build = [string]$Run.build
    $buildRoot = Join-Path $Root $build
    $game = Join-Path $buildRoot 'game'
    $profile = Join-Path $buildRoot 'profile'
    $plugins = Assert-WithinRoot (Join-Path $game 'BepInEx\plugins') 'plugins directory'
    $unknown = @(Get-ChildItem -LiteralPath $plugins -Recurse -Force -ErrorAction SilentlyContinue |
        Where-Object { $_.PSIsContainer -or $_.Name -notin @('TitanWorlds.dll', 'TitanWorlds.PerformanceProbe.dll') })
    if ($unknown.Count -gt 0) { Fail "Refusing to clear unknown plugin entry: $($unknown[0].Name)" }
    if ($ManagerProfile) { Assert-CleanManager $game $Preflight.productSha256 }
    foreach ($known in @('TitanWorlds.dll', 'TitanWorlds.PerformanceProbe.dll')) {
        $kp = Join-Path $plugins $known
        if (Test-Path -LiteralPath $kp) { Remove-Item -LiteralPath $kp -Force }
    }
    $product = Resolve-Product $Run
    $frozenProduct = Assert-WithinRoot (Join-Path $Root ("samples\" + $product.sampleFile)) 'tested product'
    $probeSource = Assert-WithinRoot (Join-Path $Root "build\probe$build\TitanWorlds.PerformanceProbe.dll") 'probe dll'
    if (!$ManagerProfile) { Copy-Item -LiteralPath $frozenProduct -Destination (Join-Path $plugins 'TitanWorlds.dll') -Force }
    if (!$ProductOnly) {
        Copy-Item -LiteralPath $probeSource -Destination (Join-Path $plugins 'TitanWorlds.PerformanceProbe.dll') -Force
    } elseif (!$ManagerProfile -and @(Get-ChildItem -LiteralPath $plugins -Recurse -Force).Count -ne 1) {
        Fail 'Clean run must contain only the product DLL'
    }
    foreach ($f in Get-ChildItem -LiteralPath $plugins -File) {
        if ($f.Name -notin @('TitanWorlds.dll', 'TitanWorlds.PerformanceProbe.dll')) { Fail "Unexpected plugin payload $($f.Name)" }
        if ($f.Name -eq 'TitanWorlds.dll' -and (Get-Sha256 $f.FullName) -ne $Preflight.productSha256) { Fail 'Staged product hash mismatch' }
        if ($f.Name -eq 'TitanWorlds.PerformanceProbe.dll' -and (Get-Sha256 $f.FullName) -ne $Preflight.probeSha256) { Fail 'Staged probe hash mismatch' }
    }
    $cache = Assert-WithinRoot (Join-Path $game 'BepInEx\cache') 'BepInEx cache'
    if (Test-Path -LiteralPath $cache) { Get-ChildItem -LiteralPath $cache -Force | Remove-Item -Recurse -Force }
    $oldLog = Assert-WithinRoot (Join-Path $game 'BepInEx\LogOutput.log') 'BepInEx log'
    if (Test-Path -LiteralPath $oldLog) { Remove-Item -LiteralPath $oldLog -Force }
    $diag = Assert-WithinRoot (Join-Path $game 'BepInEx\TitanWorlds') 'TitanWorlds diagnostics'
    if (Test-Path -LiteralPath $diag) { Remove-Item -LiteralPath $diag -Recurse -Force }
    $slot = [string]$Run.slot
    $saveDir = Assert-WithinRoot (Join-Path $profile 'Dyson Sphere Program\Save') 'isolated save dir'
    New-Item -ItemType Directory -Force -Path $saveDir | Out-Null
    $sampleDir = if ($Run.PSObject.Properties['slotSourceRun'] -and $Run.slotSourceRun) {
        $sourceScenario = if ($Run.PSObject.Properties['slotSourceScenario'] -and $Run.slotSourceScenario) { [string]$Run.slotSourceScenario } else { [string]$Run.scenario }
        Assert-WithinRoot (Join-Path $Root "$build\$sourceScenario\$($Run.slotSourceRun)\saved") 'slot source saved directory'
    } else { Assert-WithinRoot (Join-Path $Root "samples\$slot") 'sample directory' }
    foreach ($ext in @('.dsv', '.dsv.twmeta')) {
        $src = Assert-WithinRoot (Join-Path $sampleDir "$slot$ext") 'sample source file'
        $dst = Assert-WithinRoot (Join-Path $saveDir "$slot$ext") 'profile save destination'
        if (Test-Path -LiteralPath $dst) {
            if ((Get-Sha256 $dst) -eq (Get-Sha256 $src)) { continue }
            Fail "Refusing to overwrite an existing different save file $dst"
        }
        Copy-Item -LiteralPath $src -Destination $dst -Force
    }
    $stagedMain = Join-Path $saveDir "$slot.dsv"
    if ((Get-Sha256 $stagedMain) -ne $Preflight.mainSha256 -or
        (Get-Sha256 "$stagedMain.twmeta") -ne $Preflight.sidecarSha256) { Fail "Staged save differs from preflight" }
    $rb = Set-IsolatedOptions $Run $profile $RunDir
    $saveSlot = if ($Run.PSObject.Properties['saveSlot'] -and $Run.saveSlot) { [string]$Run.saveSlot } else { '' }
    if ($saveSlot) {
        foreach ($ext in @('.dsv', '.dsv.twmeta', '.moddsv')) {
            $p = Assert-WithinRoot (Join-Path $saveDir "$saveSlot$ext") 'save output path'
            if (Test-Path -LiteralPath $p) { Fail "Refusing to overwrite existing saved artifact $p" }
        }
    }
    return $rb
}

function Copy-SavedArtifacts($Run, [string]$RunDir) {
    $build = [string]$Run.build
    $profile = Join-Path $Root "$build\profile"
    $sig = [ordered]@{}
    $saveSlot = if ($Run.PSObject.Properties['saveSlot'] -and $Run.saveSlot) { [string]$Run.saveSlot } else { '' }
    $savedDir = Assert-WithinRoot (Join-Path $RunDir 'saved') 'run saved directory'
    if ($saveSlot) {
        New-Item -ItemType Directory -Force -Path $savedDir | Out-Null
        foreach ($name in @("$saveSlot.dsv", "$saveSlot.dsv.twmeta", "$saveSlot.dsv.moddsv")) {
            $src = Assert-WithinRoot (Join-Path $profile "Dyson Sphere Program\Save\$name") 'saved artifact source'
            $dst = Assert-WithinRoot (Join-Path $savedDir $name) 'saved artifact destination'
            if (Test-Path -LiteralPath $src) {
                if (Test-Path -LiteralPath $dst) { Fail "Refusing to overwrite existing saved artifact copy $dst" }
                Copy-Item -LiteralPath $src -Destination $dst -Force
            }
        }
    }
    foreach ($f in Get-ChildItem -LiteralPath $savedDir -File -ErrorAction SilentlyContinue) {
        $sig[$f.Name] = [ordered]@{ bytes = $f.Length; sha256 = (Get-Sha256 $f.FullName) }
    }
    return $sig
}

# -------- Read-only preflight pass (never creates directories/files) --------
$deepDone = @{}
$runMeta = @()
$skipIds = @()
foreach ($run in $runs) {
    $runId = Assert-SafeName ([string]$run.runId) 'runId'
    $scenario = Assert-SafeName ([string]$run.scenario) 'scenario'
    $slot = Assert-SafeName ([string]$run.slot) 'slot'
    if ([string]$run.build -notin @('29659', '29151')) { Fail "Unsupported build $($run.build)" }
    if ([string]$run.mode -notin @('M0', 'M1', 'M2', 'FIX')) { Fail "Unsupported mode $($run.mode)" }
    $runDir = Assert-WithinRoot (Join-Path $Root "$($run.build)\$scenario\$runId") 'run directory'
    $exists = Test-Path -LiteralPath $runDir
    if ($exists) {
        if ($Resume) {
            if (-not (Test-Path -LiteralPath (Join-Path $runDir 'run-probe-report.json'))) {
                Fail "Existing run directory is not a fully verifiable completed PASS under -Resume: $runDir"
            }
            $valArgs = @('validate', '--run', $runDir, '--plan', $Plan, '--probe-manifest', $probeManifestPath)
            if ($ProductManifestPath) { $valArgs += @('--product-manifest', $ProductManifestPath) }
            $vr = Invoke-PythonAnalyzer $valArgs
            if ($vr.Code -ne 0) { Fail "Existing run directory is not a fully verifiable completed PASS under -Resume: $runDir :: $($vr.Output.Trim())" }
            Write-Output "SKIP $runId (existing complete PASS verified, not overwritten)"
            $skipIds += $runId
            continue
        }
        Fail "Run directory already exists: $runDir (choose a new RunId; raw results are never overwritten)"
    }
    $deep = -not $deepDone.ContainsKey([string]$run.build)
    $pre = Test-Preflight $run $deep
    $deepDone[[string]$run.build] = $true
    $runMeta += [ordered]@{ run = $run; pre = $pre; runDir = $runDir; runId = $runId }
}
if ($PreflightOnly) {
    $out = [ordered]@{
        schema = 'titanworlds-perf115-preflight-v2'
        generatedUtc = [DateTime]::UtcNow.ToString('o')
        runCount = $runMeta.Count
        skipCount = $skipIds.Count
        planSignature = $planSignature
        checks = @($runMeta | ForEach-Object { $_.pre })
        realOptionsBefore = $realOptionsBefore
        activeDspProcesses = @(Get-Process -Name $processName -ErrorAction SilentlyContinue).Count
    }
    if ($out.runCount -eq 0) { Write-Output 'PRECHECK PASS (all runs already complete)' }
    $out | ConvertTo-Json -Depth 10
    exit 0
}
if ($runMeta.Count -eq 0) { Write-Output 'All runs already complete; nothing to launch'; exit 0 }
if (-not $testMode -and -not [Environment]::UserInteractive) { Fail 'Interactive session required for real launches' }

# -------- Guarded real launch batch --------
function Test-HookMatch([string]$Value, [string]$RunId) {
    return ($null -ne $Value -and $Value -ne '' -and ($Value -eq '1' -or $Value -eq $RunId))
}
function Test-OwnedExited([object]$Proc) {
    if ($null -eq $Proc) { return $true }
    try { $Proc.Refresh(); return [bool]$Proc.HasExited } catch { return $false }
}
function Try-KillOwned([object]$Proc, [string]$RunId) {
    if ($null -eq $Proc) { return $false }
    if (Test-OwnedExited $Proc) { return $true }
    if ($testMode -and (Test-HookMatch $env:TW_PERF_TEST_SKIP_KILL $RunId)) { return $false }
    try { $Proc.Kill() } catch { }
    try { [void]$Proc.WaitForExit(1000) } catch { }
    return (Test-OwnedExited $Proc)
}
function Wait-OwnedExit([object]$Proc, [string]$RunId) {
    if ($null -eq $Proc) { return $true }
    if ($testMode -and (Test-HookMatch $env:TW_PERF_TEST_FAIL_WAIT_ONCE $RunId)) {
        if (-not $script:FailedWaitRuns.ContainsKey($RunId)) {
            $script:FailedWaitRuns[$RunId] = $true
            throw "simulated WaitForExit failure for $RunId"
        }
    }
    if (Test-OwnedExited $Proc) { return $true }
    $ok = $Proc.WaitForExit(250)
    if ($ok) { return $true }
    return (Test-OwnedExited $Proc)
}

$guard = $null
$batchLock = $null
$script:FailedWaitRuns = @{}
$batchLockPath = Assert-WithinRoot (Join-Path $Root 'setup\batch.lock') 'batch lock'
try { $batchLock = [IO.File]::Open($batchLockPath, [IO.FileMode]::OpenOrCreate, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None) }
catch { Fail 'Another guarded batch is still active (batch.lock held)' }
try {
    $guardStart = Get-NowUtc
    $batchId = (Get-Date -Format 'yyyyMMdd-HHmmssfff') + '-' + [Guid]::NewGuid().ToString('N').Substring(0, 8)
    $guardReceiptDir = Assert-WithinRoot (Join-Path $Root 'setup\guard-receipts') 'guard receipt directory'
    New-Item -ItemType Directory -Force -Path $guardReceiptDir | Out-Null
    $previousGuardReceipt = $null
    $prevPath = Join-Path $Root 'setup\last-guard-receipt.json'
    if (Test-Path -LiteralPath $prevPath) { try { $previousGuardReceipt = Read-Json $prevPath } catch { $previousGuardReceipt = $null } }
    $batchExits = New-Object System.Collections.Generic.List[object]
    $pending = New-Object System.Collections.Generic.List[object]
    $processed = 0
    $cancelled = $false
    $lastExitUtc = $null
    $batchError = $null
    try {
        $guard = [IO.File]::Open($realOptions, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
        $during = Read-RealOptions $realOptions
        if (($during | ConvertTo-Json -Compress) -cne ($realOptionsBefore | ConvertTo-Json -Compress)) { Fail 'Real options.xml changed while acquiring read-only guard' }
        foreach ($entry in $runMeta) {
            $run = $entry.run; $runDir = $entry.runDir; $runId = $entry.runId
            if ($CancelFile -and (Test-Path -LiteralPath $CancelFile)) { $cancelled = $true; break }
            if (@(Get-Process -Name $processName -ErrorAction SilentlyContinue).Count -gt 0) { Fail 'DSPGAME became active before launch; stopping queue' }
            $nowOpt = Read-RealOptions $realOptions
            if (($nowOpt | ConvertTo-Json -Compress) -cne ($realOptionsBefore | ConvertTo-Json -Compress)) { Fail 'Real options.xml changed before next launch; stopping queue' }
            # Recheck all preconditions under the batch lock before modifying isolated payload.
            $pre = Test-Preflight $run $false
            if (Test-Path -LiteralPath $runDir) { Fail "Run directory appeared before launch: $runDir" }
            New-Item -ItemType Directory -Force -Path $runDir | Out-Null
            Copy-Item -LiteralPath $Plan -Destination (Join-Path $runDir 'plan-entry-source.json') -Force
            $build = [string]$run.build
            $game = Join-Path $Root "$build\game"
            $profile = Join-Path $Root "$build\profile"
            $user = Join-Path $Root "$build\user"
            if ($run.PSObject.Properties['expectColdLoad'] -and $run.expectColdLoad -and $run.PSObject.Properties['slotSourceRun'] -and $run.slotSourceRun) {
                $srcScenario = if ($run.PSObject.Properties['slotSourceScenario'] -and $run.slotSourceScenario) { [string]$run.slotSourceScenario } else { [string]$run.scenario }
                $expectedFp = Assert-WithinRoot (Join-Path $Root "$build\$srcScenario\$($run.slotSourceRun)\saved-fingerprint.json") 'expected saved fingerprint'
                Copy-Item -LiteralPath $expectedFp -Destination (Join-Path $runDir 'expected-saved-fingerprint.json') -Force
            }
            if ($run.PSObject.Properties['fixtureSpec'] -and $run.fixtureSpec) {
                $specPath = Assert-WithinRoot ([string]$run.fixtureSpec) 'fixtureSpec'
                if (-not (Test-Path -LiteralPath $specPath)) { Fail "Missing fixtureSpec $specPath" }
                Copy-Item -LiteralPath $specPath -Destination (Join-Path $runDir 'fixture-spec.ini') -Force
            }
            if ($run.PSObject.Properties['fixtureDir'] -and $run.fixtureDir) {
                $fixDir = Assert-WithinRoot ([string]$run.fixtureDir) 'fixtureDir'
                if (-not (Test-Path -LiteralPath $fixDir)) { Fail "Missing fixtureDir $fixDir" }
                $dstFix = Assert-WithinRoot (Join-Path $runDir 'fixtures') 'fixture destination'
                New-Item -ItemType Directory -Force -Path $dstFix | Out-Null
                Copy-Item -Path (Join-Path $fixDir '*') -Destination $dstFix -Recurse -Force
            }
            $uploadGuardMethods = @(
                'STEAMX.UploadScoreToLeaderboard', 'STEAMX.SavePropertyFileToCloud', 'STEAMX.WriteGameSaveToCloud',
                'STEAMX.DeleteAllFilesOnSteamRemoteStorage', 'SteamLeaderboardManager_PowerConsumption.UploadScore',
                'SteamLeaderboardManager_UniverseMatrix.UploadScore', 'SteamLeaderboardManager_SolarSail.UploadScore',
                'SteamLeaderboardManager_ClusterGeneration.UploadScore', 'SteamCloudSaveManager.WriteGameSave',
                'SteamCloudSaveManager.WritePropertyToCloud', 'SteamCloudSaveManager.DeleteAllCloudFiles',
                'SteamCloudSaveManager.ForceEnableClou', 'SteamAchievementManager.Update',
                'SteamAchievementManager.UnlockAchievement', 'SteamAchievementManager.SetAchievementProgress',
                'SteamAchievementManager.ResetAllAchievement'
            )
            # Only the synthetic executable needs a simulated receipt. In a real
            # Player the separate preloader writes this list after patching.
            if ($testMode) {
                [IO.File]::WriteAllLines((Join-Path $runDir 'upload-guard.txt'), [string[]]$uploadGuardMethods, (New-Object System.Text.UTF8Encoding($false)))
            }
            $initialRb = Install-RunPayload $run $runDir $pre $null
            if (!$ProductOnly) { Build-ProbeIni $run $runDir $pre }
            $exe = Join-Path $game $exeName
            $playerLog = Join-Path $runDir 'Player.log'
            $crashes = Join-Path $runDir 'crashes'
            $tmp = Join-Path $runDir 'tmp'
            foreach ($d in @((Join-Path $user 'AppData\Roaming'), (Join-Path $user 'AppData\Local'), $crashes, $tmp)) { [IO.Directory]::CreateDirectory($d) | Out-Null }
            $displayMode = if ($run.PSObject.Properties['displayMode'] -and $run.displayMode) { [string]$run.displayMode } else { 'fullscreen' }
            $arguments = @()
            $loaderRoot = $game
            if ($ManagerProfile) {
                $loaderRoot = $ManagerProfile
                $bootstrap = Join-Path $ManagerProfile 'BepInEx\core\BepInEx.Preloader.dll'
                $arguments += @('--doorstop-enable', 'true', '--doorstop-target', ('"' + $bootstrap + '"'))
            }
            if ($displayMode -eq 'fullscreen') { $arguments += @('-screen-fullscreen', '1', '-window-mode', 'borderless') } else { $arguments += @('-screen-fullscreen', '0', '-popupwindow') }
            $arguments += @('-screen-width', [string]$run.width, '-screen-height', [string]$run.height, '-nosound',
                '-logFile', ('"' + $playerLog + '"'), '-crash-report-folder', ('"' + $crashes + '"'))
            if (!$ProductOnly) { $arguments += ('--tw-perf-run=' + $runDir) }
            if ($BatchPlayer) { $arguments += '-batchmode' }
            $savedEnv = @{ USERPROFILE = $env:USERPROFILE; APPDATA = $env:APPDATA; LOCALAPPDATA = $env:LOCALAPPDATA; TEMP = $env:TEMP; TMP = $env:TMP; UNITY_SHADER_COMPILER_LOG_PATH = $env:UNITY_SHADER_COMPILER_LOG_PATH; TW_GUARDED_RUN = $env:TW_GUARDED_RUN; TW_DEEP_ROOT = $env:TW_DEEP_ROOT }
            $env:USERPROFILE = $user; $env:APPDATA = Join-Path $user 'AppData\Roaming'; $env:LOCALAPPDATA = Join-Path $user 'AppData\Local'
            $env:TEMP = $tmp; $env:TMP = $tmp; $env:TW_GUARDED_RUN = $runDir; $env:TW_DEEP_ROOT = $Root
            $env:UNITY_SHADER_COMPILER_LOG_PATH = Join-Path $runDir 'shader-compiler.log'
            $owned = $null; $launchUtc = $null; $started = $false; $exitRecorded = $false; $runError = $null
            $exitCode = $null; $timedOut = $false; $wasCancelled = $false; $exitUtc = $null; $exitConfirmed = $false
            $procResLines = New-Object System.Collections.Generic.List[string]
            $peakRetries = [Collections.Generic.List[object]]::new()
            try {
                $launchUtc = Get-NowUtc
                $owned = Start-Process -FilePath $exe -ArgumentList $arguments -WorkingDirectory $game -WindowStyle $windowStyle -PassThru
                $started = $true
                if ($testMode -and $env:TW_PERF_TEST_FAIL_LAUNCH_JSON -and $env:TW_PERF_TEST_FAIL_LAUNCH_JSON -eq $runId) {
                    throw "simulated launch.json write failure for $runId"
                }
                $launchData = [ordered]@{
                    schema = 'titanworlds-perf115-launch-v1'
                    pid = $owned.Id; sessionId = $owned.SessionId; startedUtc = $launchUtc.ToString('o')
                    exe = $exe; args = $arguments; profile = $profile; user = $user
                    productSha256 = $pre.productSha256; probeSha256 = $pre.probeSha256
                    sampleMainSha256 = $pre.mainSha256; sampleSidecarSha256 = $pre.sidecarSha256; sampleWriterBuild = $pre.sampleWriterBuild
                    planRunId = $runId; scenario = [string]$run.scenario; mode = [string]$run.mode; build = $build
                    planSignature = $planSignature; planSha256 = $planSha
                    probeManifestSha256 = $probeManifestSha
                    guardBatchStartUtc = $guardStart.ToString('o'); batchId = $batchId
                    guardReceipt = "setup/guard-receipts/$batchId.json"
                    optionsReadback = (Read-Json (Join-Path $runDir 'options-readback.json'))
                    slotSourceRun = if ($run.PSObject.Properties['slotSourceRun']) { [string]$run.slotSourceRun } else { '' }
                    slotSourceScenario = if ($run.PSObject.Properties['slotSourceScenario']) { [string]$run.slotSourceScenario } else { '' }
                    fixtureSpecSha256 = if (Test-Path -LiteralPath (Join-Path $runDir 'fixture-spec.ini')) { Get-Sha256 (Join-Path $runDir 'fixture-spec.ini') } else { '' }
                    displayMode = $displayMode
                }
                if ($null -ne $script:ProductManifestObj) {
                    $launchData['productId'] = $pre.productId
                    $launchData['productVersion'] = $pre.productVersion
                    $launchData['productManifestSha256'] = $pre.productManifestSha256
                }
                if ($ProductOnly) {
                    $launchData['productOnly'] = $true
                    $launchData['clientProfile'] = [bool]$ManagerProfile
                    $launchData['probeSha256'] = $null
                    $launchData['probeManifestSha256'] = $null
                    $launchData['guardSha256'] = $pre.guardSha256
                }
                Write-JsonFile (Join-Path $runDir 'launch.json') $launchData
                $deadline = $launchUtc.AddSeconds($TimeoutSeconds)
                $procResNext = $launchUtc
                while (-not (Test-OwnedExited $owned)) {
                    $loopUtc = Get-NowUtc
                    if ($ProductOnly -and ($loopUtc - $launchUtc).TotalSeconds -gt 45 -and
                        !(Test-Path -LiteralPath (Join-Path $runDir 'upload-guard.txt'))) {
                        Fail 'Upload guard failed to attest startup'
                    }
                    if ($loopUtc -gt $deadline -and -not $timedOut) { $timedOut = $true; break }
                    if ($testMode -and $CancelFile -and (Test-HookMatch $env:TW_PERF_TEST_CANCEL_DURING_RUN $runId) -and -not (Test-Path -LiteralPath $CancelFile)) {
                        Set-Content -LiteralPath $CancelFile -Value 'cancel' -Encoding UTF8
                    }
                    if ($CancelFile -and (Test-Path -LiteralPath $CancelFile)) { $wasCancelled = $true; $cancelled = $true; break }
                    if ($loopUtc -ge $procResNext) {
                        try {
                            $owned.Refresh()
                            if (-not (Test-OwnedExited $owned)) {
                                $cpuMs = $owned.TotalProcessorTime.TotalMilliseconds
                                $working = $owned.WorkingSet64
                                $privateBytes = $owned.PrivateMemorySize64
                                $peak = $owned.PeakWorkingSet64
                                if ($peak -lt $working) {
                                    $peak = Read-ProcessPeakAgain $owned $procResLines.Count $working $peak $peakRetries
                                }
                                $procResLines.Add(("{0:F3},{1:F1},{2},{3},{4}" -f (($loopUtc - $launchUtc).TotalMilliseconds), $cpuMs, $working, $privateBytes, $peak))
                            }
                        } catch { }
                        $procResNext = (Get-NowUtc).AddMilliseconds(500)
                    }
                    if ($script:TestClockEnabled) {
                        $script:TestClock = $script:TestClock.AddMilliseconds(250)
                        Update-TestClockFile
                        Start-Sleep -Milliseconds 10
                    } else {
                        Start-Sleep -Milliseconds 250
                    }
                }
            } catch {
                if (-not $runError) { $runError = $_.Exception.Message } else { $runError = "$runError | $($_.Exception.Message)" }
            } finally {
                $env:USERPROFILE = $savedEnv.USERPROFILE; $env:APPDATA = $savedEnv.APPDATA; $env:LOCALAPPDATA = $savedEnv.LOCALAPPDATA
                $env:TEMP = $savedEnv.TEMP; $env:TMP = $savedEnv.TMP; $env:UNITY_SHADER_COMPILER_LOG_PATH = $savedEnv.UNITY_SHADER_COMPILER_LOG_PATH
                $env:TW_GUARDED_RUN = $savedEnv.TW_GUARDED_RUN; $env:TW_DEEP_ROOT = $savedEnv.TW_DEEP_ROOT
                if ($started -and $null -ne $owned) {
                    if (-not (Test-OwnedExited $owned)) { [void](Try-KillOwned $owned $runId) }
                    if (Test-OwnedExited $owned) {
                        $exitConfirmed = $true
                    } else {
                        try { $exitConfirmed = Wait-OwnedExit $owned $runId }
                        catch {
                            if (-not $runError) { $runError = $_.Exception.Message } else { $runError = "$runError | $($_.Exception.Message)" }
                        }
                    }
                    if ($exitConfirmed) {
                        $exitUtc = Get-NowUtc
                        $lastExitUtc = $exitUtc
                        if ($null -eq $exitCode) { try { $owned.Refresh(); $exitCode = $owned.ExitCode } catch { } }
                        $remainingAtExit = @(Get-Process -Name $processName -ErrorAction SilentlyContinue).Count
                        $goneBy = (Get-NowUtc).AddSeconds(15)
                        while ($remainingAtExit -ne 0 -and (Get-NowUtc) -lt $goneBy) {
                            if ($script:TestClockEnabled) { $script:TestClock = $script:TestClock.AddMilliseconds(250); Update-TestClockFile; Start-Sleep -Milliseconds 20 }
                            else { Start-Sleep -Milliseconds 250 }
                            $remainingAtExit = @(Get-Process -Name $processName -ErrorAction SilentlyContinue).Count
                        }
                        if (-not $exitRecorded) {
                            $batchExits.Add([ordered]@{
                                runId = $runId; pid = $owned.Id; startedUtc = $launchUtc.ToString('o')
                                exitedUtc = $exitUtc.ToString('o'); exitCode = $exitCode
                                optionsMatch = $false; remainingProcessesAtExit = $remainingAtExit
                                cancelled = $wasCancelled; timedOut = $timedOut; error = $runError
                            })
                            $exitRecorded = $true
                        }
                        if (Test-Path -LiteralPath $runDir) {
                            try {
                                if (Test-Path -LiteralPath (Join-Path $loaderRoot 'BepInEx\LogOutput.log')) {
                                    Copy-Item -LiteralPath (Join-Path $loaderRoot 'BepInEx\LogOutput.log') -Destination (Join-Path $runDir 'BepInEx-LogOutput.log') -Force
                                }
                                $diagDir = Join-Path $loaderRoot 'BepInEx\TitanWorlds'
                                if (Test-Path -LiteralPath $diagDir) { Copy-Item -LiteralPath $diagDir -Destination (Join-Path $runDir 'TitanWorlds-diagnostics') -Recurse -Force -ErrorAction SilentlyContinue }
                                Write-ProcessSamples $runDir $procResLines $peakRetries
                            } catch { if (-not $runError) { $runError = "post-exit copy failed: $($_.Exception.Message)" } }
                            try {
                                $immediateOptions = Read-RealOptions $realOptions
                                $optionsMatch = (($immediateOptions | ConvertTo-Json -Compress) -ceq ($realOptionsBefore | ConvertTo-Json -Compress))
                                $savedSig = @{}
                                try { $savedSig = Copy-SavedArtifacts $run $runDir } catch { $savedSig = @{ error = $_.Exception.Message } }
                                $report = $null
                                if (Test-Path -LiteralPath (Join-Path $runDir 'run-probe-report.json')) {
                                    try { $report = Read-Json (Join-Path $runDir 'run-probe-report.json') } catch { }
                                }
                                $receipt = [ordered]@{
                                    schema = 'titanworlds-perf115-exit-v1'
                                    runId = $runId; scenario = [string]$run.scenario; mode = [string]$run.mode; build = $build
                                    pid = $owned.Id; startedUtc = $launchUtc.ToString('o'); exitedUtc = $exitUtc.ToString('o')
                                    exitCode = $exitCode; timedOut = $timedOut; cancelled = $wasCancelled
                                    remainingProcessesAtExit = $remainingAtExit; optionsMatch = $optionsMatch
                                    optionsAtExit = $immediateOptions; probeStatus = if ($report) { $report.status } else { $null }
                                    probeStage = if ($report) { $report.stage } else { $null }
                                    probeFailure = if ($report) { $report.failure } else { $null }
                                    savedArtifacts = $savedSig; externalProcessResourceSamples = $procResLines.Count
                                    guardBatchStartUtc = $guardStart.ToString('o'); batchId = $batchId
                                    guardReceipt = "setup/guard-receipts/$batchId.json"
                                    error = $runError
                                }
                                if ($testMode -and (Test-HookMatch $env:TW_PERF_TEST_FAIL_EXIT_RECEIPT $runId)) {
                                    throw "simulated process-exited write failure for $runId"
                                }
                                Write-JsonFile (Join-Path $runDir 'process-exited.json') $receipt
                                $idx = $batchExits.Count - 1
                                if ($idx -ge 0 -and $batchExits[$idx].runId -eq $runId) {
                                    $batchExits[$idx].optionsMatch = $optionsMatch
                                    $batchExits[$idx].remainingProcessesAtExit = $remainingAtExit
                                    if (-not $optionsMatch -or $remainingAtExit -ne 0) {
                                        if (-not $runError) { $runError = "Options/process verification failed exit=$exitCode remaining=$remainingAtExit options=$optionsMatch" }
                                    }
                                }
                                if ($timedOut -or $wasCancelled) {
                                    $msg = "Run $runId $(if ($timedOut) {'timed out'} else {'cancelled'})"
                                    $runError = if ($runError) { "$runError | $msg" } else { $msg }
                                }
                                if ($exitCode -ne 0) {
                                    $msg = "Run $runId exited with code $exitCode"
                                    $runError = if ($runError) { "$runError | $msg" } else { $msg }
                                }
                                if ($ProductOnly) {
                                    $attestation = [IO.File]::ReadAllLines((Join-Path $runDir 'upload-guard.txt'))
                                    $log = [IO.File]::ReadAllText((Join-Path $runDir 'BepInEx-LogOutput.log'))
                                    if ($ManagerProfile) { Assert-CleanManager $game $pre.productSha256 }
                                    $installed = @(Get-ChildItem -LiteralPath (Join-Path $loaderRoot 'BepInEx\plugins') -File -Filter '*.dll' -Recurse -Force)
                                    if ($report -or $installed.Count -ne 1 -or $installed[0].Name -cne 'TitanWorlds.dll' -or
                                        (Get-Sha256 $installed[0].FullName) -ne $pre.productSha256 -or
                                        $attestation.Length -ne 16 -or (Compare-Object $uploadGuardMethods $attestation -CaseSensitive) -or
                                        !$log.Contains('Patching [Assembly-CSharp] with [DeepSteamGuard]') -or
                                        !$log.Contains("TW_PLUGIN_START version=$($pre.productVersion) assemblySha256=$($pre.assemblySha256)") -or
                                        !$log.Contains('TW_PLUGIN_ENABLED') -or $log.Contains('TW_PERF_') -or
                                        $log.Contains('Performance Probe') -or $log -notmatch '\] 1 plugin(s)? to load') {
                                        Fail "ProductOnly installation check failed for $runId"
                                    }
                                    Write-JsonFile (Join-Path $runDir 'product-only.json') ([ordered]@{
                                        productSha256 = $pre.productSha256; guardSha256 = $pre.guardSha256
                                        preloaderMethods = $attestation.Length; plugins = @('TitanWorlds.dll')
                                        clientProfile = [bool]$ManagerProfile
                                        scope = 'loader and installation only; gameplay observations require independent review'
                                    })
                                } elseif ($null -eq $report -or $report.status -ne 'PASS') {
                                    $msg = "Probe did not PASS for $runId"
                                    $runError = if ($runError) { "$runError | $msg" } else { $msg }
                                }
                                if ($run.PSObject.Properties['saveSlot'] -and $run.saveSlot) {
                                    foreach ($n in @("$($run.saveSlot).dsv", "$($run.saveSlot).dsv.twmeta")) {
                                        if (-not (Test-Path -LiteralPath (Join-Path $runDir "saved\$n"))) {
                                            $msg = "Missing saved artifact $n for $runId"
                                            $runError = if ($runError) { "$runError | $msg" } else { $msg }
                                        }
                                    }
                                }
                                $idx = $batchExits.Count - 1
                                if ($idx -ge 0 -and $batchExits[$idx].runId -eq $runId) { $batchExits[$idx].error = $runError }
                            } catch {
                                $msg = "post-exit receipt failed: $($_.Exception.Message)"
                                $runError = if ($runError) { "$runError | $msg" } else { $msg }
                                $idx = $batchExits.Count - 1
                                if ($idx -ge 0 -and $batchExits[$idx].runId -eq $runId) { $batchExits[$idx].error = $runError }
                            }
                        }
                    } else {
                        $msg = "Owned process $($owned.Id) still alive; not recording exit time or starting next run"
                        $runError = if ($runError) { "$runError | $msg" } else { $msg }
                        $pending.Add([pscustomobject]@{
                            Run = $run; RunDir = $runDir; RunId = $runId; Game = $game; Owned = $owned
                            LaunchUtc = $launchUtc; TimedOut = $timedOut; WasCancelled = $wasCancelled
                            RunError = $runError; ProcResLines = $procResLines; PeakRetries = $peakRetries
                        })
                    }
                }
            }
            if ($pending.Count -gt 0) { throw "Run $runId failed: $runError" }
            if ($runError) { throw "Run $runId failed: $runError" }
            if ($testMode -and $CancelFile -and (Test-HookMatch $env:TW_PERF_TEST_CANCEL_AFTER_RUN $runId)) {
                Set-Content -LiteralPath $CancelFile -Value 'cancel' -Encoding UTF8
            }
            $processed++
        }
    } catch {
        if (-not $batchError) { $batchError = $_.Exception.Message }
    } finally {
        $guardEndUtc = $null
        $after = $null
        try {
            # Resolve any owned process that could not be confirmed exited while holding
            # the original lock and guard; never fabricate an exitedUtc while it is alive.
            foreach ($p in $pending) {
                if ($null -eq $p.Owned) { continue }
                $resolved = $false
                while (-not $resolved) {
                    if (Test-OwnedExited $p.Owned) { $resolved = $true; break }
                    if (-not ($testMode -and (Test-HookMatch $env:TW_PERF_TEST_SKIP_KILL $p.RunId))) { [void](Try-KillOwned $p.Owned $p.RunId) }
                    try { $resolved = Wait-OwnedExit $p.Owned $p.RunId }
                    catch {
                        $msg = $_.Exception.Message
                        $p.RunError = if ($p.RunError) { "$($p.RunError) | $msg" } else { $msg }
                    }
                    if (-not $resolved) {
                        if ($script:TestClockEnabled) { $script:TestClock = $script:TestClock.AddMilliseconds(250); Update-TestClockFile }
                        if ($testMode) { Start-Sleep -Milliseconds 20 } else { Start-Sleep -Milliseconds 250 }
                    }
                }
                $pExitUtc = Get-NowUtc
                $lastExitUtc = $pExitUtc
                $pExitCode = $null
                try { $p.Owned.Refresh(); $pExitCode = $p.Owned.ExitCode } catch { }
                $pRemaining = @(Get-Process -Name $processName -ErrorAction SilentlyContinue).Count
                $exitEntry = [ordered]@{
                    runId = $p.RunId; pid = $p.Owned.Id; startedUtc = $p.LaunchUtc.ToString('o')
                    exitedUtc = $pExitUtc.ToString('o'); exitCode = $pExitCode
                    optionsMatch = $false; remainingProcessesAtExit = $pRemaining
                    cancelled = $p.WasCancelled; timedOut = $p.TimedOut; error = $p.RunError
                }
                $batchExits.Add($exitEntry)
                if (Test-Path -LiteralPath $p.RunDir) {
                    try {
                        if (Test-Path -LiteralPath (Join-Path $p.Game 'BepInEx\LogOutput.log')) {
                            Copy-Item -LiteralPath (Join-Path $p.Game 'BepInEx\LogOutput.log') -Destination (Join-Path $p.RunDir 'BepInEx-LogOutput.log') -Force
                        }
                        Write-ProcessSamples $p.RunDir $p.ProcResLines $p.PeakRetries
                    } catch { }
                    try {
                        $immediateOptions = Read-RealOptions $realOptions
                        $optionsMatch = (($immediateOptions | ConvertTo-Json -Compress) -ceq ($realOptionsBefore | ConvertTo-Json -Compress))
                        $savedSig = @{}
                        try { $savedSig = Copy-SavedArtifacts $p.Run $p.RunDir } catch { $savedSig = @{ error = $_.Exception.Message } }
                        $report = $null
                        if (Test-Path -LiteralPath (Join-Path $p.RunDir 'run-probe-report.json')) {
                            try { $report = Read-Json (Join-Path $p.RunDir 'run-probe-report.json') } catch { }
                        }
                        $receipt = [ordered]@{
                            schema = 'titanworlds-perf115-exit-v1'
                            runId = $p.RunId; scenario = [string]$p.Run.scenario; mode = [string]$p.Run.mode; build = [string]$p.Run.build
                            pid = $p.Owned.Id; startedUtc = $p.LaunchUtc.ToString('o'); exitedUtc = $pExitUtc.ToString('o')
                            exitCode = $pExitCode; timedOut = $p.TimedOut; cancelled = $p.WasCancelled
                            remainingProcessesAtExit = $pRemaining; optionsMatch = $optionsMatch
                            optionsAtExit = $immediateOptions; probeStatus = if ($report) { $report.status } else { $null }
                            probeStage = if ($report) { $report.stage } else { $null }
                            probeFailure = if ($report) { $report.failure } else { $null }
                            savedArtifacts = $savedSig; externalProcessResourceSamples = $p.ProcResLines.Count
                            guardBatchStartUtc = $guardStart.ToString('o'); batchId = $batchId
                            guardReceipt = "setup/guard-receipts/$batchId.json"
                            error = $p.RunError
                        }
                        if ($testMode -and (Test-HookMatch $env:TW_PERF_TEST_FAIL_EXIT_RECEIPT $p.RunId)) {
                            throw "simulated process-exited write failure for $($p.RunId)"
                        }
                        Write-JsonFile (Join-Path $p.RunDir 'process-exited.json') $receipt
                        $exitEntry.optionsMatch = $optionsMatch
                        $exitEntry.remainingProcessesAtExit = $pRemaining
                    } catch {
                        $msg = "post-exit receipt failed: $($_.Exception.Message)"
                        $p.RunError = if ($p.RunError) { "$($p.RunError) | $msg" } else { $msg }
                        $exitEntry.error = $p.RunError
                    }
                }
            }
            if ($cancelled -and -not $batchError -and $batchExits.Count -lt $runMeta.Count) {
                $batchError = 'Batch cancelled before all planned runs completed'
            }
            if ($null -ne $lastExitUtc) {
                $target = $lastExitUtc.AddSeconds($TailSeconds + 0.05)
                Wait-UntilUtc $target
                if ($script:TestClockEnabled) { Update-TestClockFile }
            }
            $guardEndUtc = Get-NowUtc
            if ($script:TestClockEnabled) { Update-TestClockFile }
            $endGuard = if (Test-Path -LiteralPath $realOptions) { Read-RealOptions $realOptions } else { $null }
            if ($guard) { $guard.Dispose(); $guard = $null }
            $after = if (Test-Path -LiteralPath $realOptions) { Read-RealOptions $realOptions } else { $null }
            $postExitTimes = New-Object System.Collections.Generic.List[double]
            $lastExitActual = $null
            foreach ($be in $batchExits) {
                if ($be.exitedUtc) {
                    $exdt = [DateTime]::Parse([string]$be.exitedUtc, [Globalization.CultureInfo]::InvariantCulture, [Globalization.DateTimeStyles]::RoundtripKind).ToUniversalTime()
                    $postExitTimes.Add(([DateTime]$guardEndUtc - [DateTime]$exdt).TotalSeconds)
                    if ($null -eq $lastExitActual -or $exdt -gt $lastExitActual) { $lastExitActual = $exdt }
                }
            }
            $minPostExit = if ($postExitTimes.Count -gt 0) { ($postExitTimes | Measure-Object -Minimum).Minimum } else { 0.0 }
            $remainingNow = @(Get-Process -Name $processName -ErrorAction SilentlyContinue).Count
            $lastExitIso = $null
            $postExitSeconds = 0.0
            if ($lastExitActual -is [DateTime]) {
                $lastExitIso = ([DateTime]$lastExitActual).ToString('o')
                $postExitSeconds = ([DateTime]$guardEndUtc - [DateTime]$lastExitActual).TotalSeconds
            }
            if ($guardEndUtc) {
                $receipt = [ordered]@{}
                $receipt.schema = 'titanworlds-perf115-guard-v1'
                $receipt.realOptionsFile = $realOptions
                $receipt.before = $realOptionsBefore
                $receipt.endGuard = $endGuard
                $receipt.after = $after
                $receipt.batchId = $batchId
                $receipt.guardBatchStartUtc = $guardStart.ToString('o')
                $receipt.guardBatchEndUtc = ([DateTime]$guardEndUtc).ToString('o')
                $receipt.lastProcessExitUtc = $lastExitIso
                $receipt.postExitGuardSeconds = $postExitSeconds
                $receipt.minPostExitGuardSeconds = $minPostExit
                $receipt.remainingProcesses = $remainingNow
                $receipt.processedRuns = $batchExits.Count
                $receipt.cancelled = $cancelled
                $receipt.exits = $batchExits.ToArray()
                if ($previousGuardReceipt) {
                    $receipt.previousBatchId = $previousGuardReceipt.batchId
                    $receipt.previousBatchAfterHash = $previousGuardReceipt.after.sha256
                    $receipt.previousBatchEndUtc = $previousGuardReceipt.guardBatchEndUtc
                } else {
                    $receipt.previousBatchId = $null
                    $receipt.previousBatchAfterHash = $null
                    $receipt.previousBatchEndUtc = $null
                }
                $receipt.error = $batchError
                $receiptWritten = $false
                $uniqueReceiptWritten = $false
                $uniqueGuardPath = Assert-WithinRoot (Join-Path $Root "setup\guard-receipts\$batchId.json") 'guard receipt'
                if ($testMode -and (Test-HookMatch $env:TW_PERF_TEST_FAIL_GUARD_RECEIPT '1')) {
                    throw "simulated guard receipt write failure"
                }
                try {
                    Write-JsonFile $uniqueGuardPath $receipt
                    $uniqueReceiptWritten = $true
                    if ($testMode -and (Test-HookMatch $env:TW_PERF_TEST_FAIL_LAST_GUARD_RECEIPT '1')) {
                        throw "simulated last-guard-receipt write failure"
                    }
                    Write-JsonFile (Join-Path $Root 'setup\last-guard-receipt.json') $receipt
                    $receiptWritten = $true
                } catch {
                    $msg = "guard receipt write failed: $($_.Exception.Message)"
                    $batchError = if ($batchError) { "$batchError | $msg" } else { $msg }
                    $receipt.error = $batchError
                    if ($uniqueReceiptWritten) {
                        try { Write-JsonFile $uniqueGuardPath $receipt } catch { }
                    }
                }
            }
            if ($batchExits.Count -gt 0 -and $minPostExit -lt 120.0) {
                $msg = "Guard tail below 120 s for an exited process: $minPostExit"
                $batchError = if ($batchError) { "$batchError | $msg" } else { $msg }
            }
            if ($endGuard -and $after -and (($endGuard | ConvertTo-Json -Compress) -cne ($realOptionsBefore | ConvertTo-Json -Compress) -or ($after | ConvertTo-Json -Compress) -cne ($realOptionsBefore | ConvertTo-Json -Compress))) {
                $batchError = if ($batchError) { "$batchError | Real options.xml verification failed" } else { 'Real options.xml verification failed' }
            }
            if ($remainingNow -ne 0) {
                $msg = "DSPGAME processes still active at batch tail: $remainingNow"
                $batchError = if ($batchError) { "$batchError | $msg" } else { $msg }
            }
            if ($receiptWritten -and $batchError -and $receipt.error -ne $batchError) {
                $receipt.error = $batchError
                try {
                    Write-JsonFile $uniqueGuardPath $receipt
                    Write-JsonFile (Join-Path $Root 'setup\last-guard-receipt.json') $receipt
                } catch { }
            }
        } catch {
            $msg = "guard finalization failed: $($_.Exception.Message)"
            $batchError = if ($batchError) { "$batchError | $msg" } else { $msg }
            # Preserve the failure in the receipt whenever it can still be written.
            if ($guardEndUtc -and $batchId) {
                try {
                    $failReceipt = [ordered]@{
                        schema = 'titanworlds-perf115-guard-v1'; batchId = $batchId
                        before = $realOptionsBefore; endGuard = $null; after = $null
                        guardBatchStartUtc = $guardStart.ToString('o'); guardBatchEndUtc = ([DateTime]$guardEndUtc).ToString('o')
                        lastProcessExitUtc = $null; postExitGuardSeconds = 0.0; minPostExitGuardSeconds = 0.0
                        remainingProcesses = @(Get-Process -Name $processName -ErrorAction SilentlyContinue).Count
                        processedRuns = $batchExits.Count; cancelled = $cancelled; exits = $batchExits.ToArray()
                        previousBatchId = $null; previousBatchAfterHash = $null; previousBatchEndUtc = $null
                        error = $batchError
                    }
                    if (-not ($testMode -and (Test-HookMatch $env:TW_PERF_TEST_FAIL_GUARD_RECEIPT '1'))) {
                        Write-JsonFile (Assert-WithinRoot (Join-Path $Root "setup\guard-receipts\$batchId.json") 'guard receipt') $failReceipt
                    }
                } catch { }
            }
        } finally {
            if ($guard) { try { $guard.Dispose() } catch { } }
            if ($batchLock) { try { $batchLock.Dispose() } catch { } }
        }
    }
} finally {
    if ($guard) { try { $guard.Dispose() } catch { } }
    if ($batchLock) { try { $batchLock.Dispose() } catch { } }
}
if ($batchError) { throw $batchError }
Write-Output "DONE $($batchExits.Count) run(s); guard tail satisfied"
