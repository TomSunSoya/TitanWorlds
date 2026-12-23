param(
    [Parameter(Mandatory = $true)][string]$GameCopy,
    [Parameter(Mandatory = $true)][ValidateSet('29659', '29151')][string]$BuildId,
    [Parameter(Mandatory = $true)][string]$Output,
    [string]$ProductDll = "",
    [string]$ManifestPath = "",
    [string]$BuildLabel = "primary"
)
$ErrorActionPreference = 'Stop'
$probeDir = [IO.Path]::GetFullPath($PSScriptRoot)
$repo = [IO.Path]::GetFullPath((Split-Path -Parent (Split-Path -Parent (Split-Path -Parent $probeDir))))
$GameCopy = [IO.Path]::GetFullPath($GameCopy)
$Output = [IO.Path]::GetFullPath($Output)
function Fail([string]$Message) { throw $Message }
function Get-Sha([string]$Path) { (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant() }
$expectedAssemblies = @{
    '29659' = '35475698c4f8212fb67e2345f1c4427c3e6953be0ab3d049cd5af61fca6df67c'
    '29151' = 'ef314425dade51f529f184f07be136cd3c2660a6a81515603c7226fbe7ab1d8c'
}
$expectedProduct = '1a4821bfcb2c50f45d9648ebc497aaa8616609b665bc5c55c8774c888a467a7e'
if (-not (Test-Path -LiteralPath $GameCopy -PathType Container)) { Fail "GameCopy not found" }
if (-not $BuildLabel -or $BuildLabel -notmatch '^[a-z0-9][a-z0-9-]{0,31}$') { Fail "Invalid BuildLabel" }
$asm = Join-Path $GameCopy 'DSPGAME_Data\Managed\Assembly-CSharp.dll'
if (-not (Test-Path -LiteralPath $asm)) { Fail 'Missing game Assembly-CSharp.dll' }
$asmSha = Get-Sha $asm
if ($asmSha -ne $expectedAssemblies[$BuildId]) { Fail "GameCopy assembly hash mismatch for $BuildId" }
if (-not $ProductDll) { $ProductDll = Join-Path $GameCopy 'BepInEx\plugins\TitanWorlds.dll' }
$ProductDll = [IO.Path]::GetFullPath($ProductDll)
if (-not (Test-Path -LiteralPath $ProductDll)) { Fail 'Product DLL missing (pass -ProductDll for frozen 1.1.4)' }
$productSha = Get-Sha $ProductDll
if ($productSha -ne $expectedProduct) { Fail 'Product DLL is not the frozen 1.1.4 product' }
$loader = Join-Path $GameCopy 'BepInEx\core\BepInEx.dll'
$harmony = Join-Path $GameCopy 'BepInEx\core\0Harmony.dll'
if (-not (Test-Path -LiteralPath $loader) -or -not (Test-Path -LiteralPath $harmony)) { Fail 'BepInEx core assemblies missing' }
$loaderVersion = [Reflection.AssemblyName]::GetAssemblyName($loader).Version.ToString()
$harmonyVersion = [Reflection.AssemblyName]::GetAssemblyName($harmony).Version.ToString()
if ($loaderVersion -ne '5.4.17.0') { Fail "Unexpected BepInEx version $loaderVersion" }
# Source hygiene: the committed probe tree must be clean and fixed to HEAD.
$status = @(& git -C $repo status --porcelain)
if ($LASTEXITCODE -ne 0) { Fail 'git status failed' }
if (@($status | Where-Object { $_ -and $_.Trim() }).Count -gt 0) { Fail 'Working tree is not clean; commit probe source before building' }
$commit = (& git -C $repo rev-parse HEAD).Trim().ToLowerInvariant()
if ($LASTEXITCODE -ne 0 -or $commit -notmatch '^[0-9a-f]{40}$') { Fail 'Could not resolve clean source commit' }
$sourceCommit = $commit
$algorithm = 'probe-source-tree-v1'
# Source tree digest: sorted relative path ('/'), UTF-8 rel + LF, then raw bytes;
# exclude VCS metadata and generated bin/obj directories.
$files = @(Get-ChildItem -LiteralPath $probeDir -Recurse -File -Force |
    Where-Object { $_.FullName -notmatch '\\(bin|obj)\\' } |
    Sort-Object FullName)
$hasher = [Security.Cryptography.IncrementalHash]::CreateHash([Security.Cryptography.HashAlgorithmName]::SHA256)
$utf8 = New-Object System.Text.UTF8Encoding($false)
foreach ($f in $files) {
    $rel = $f.FullName.Substring($probeDir.Length).TrimStart('\', '/').Replace('\', '/')
    $hasher.AppendData($utf8.GetBytes($rel + "`n"))
    # Normalize CRLF/CR to LF so clean checkouts with different autocrlf settings
    # produce the same source digest and deterministic probe binary.
    $raw = [IO.File]::ReadAllBytes($f.FullName)
    $norm = New-Object System.Collections.Generic.List[byte]
    for ($i = 0; $i -lt $raw.Length; $i++) {
        $b = $raw[$i]
        if ($b -eq 13) {
            if ($i + 1 -lt $raw.Length -and $raw[$i + 1] -eq 10) { $i++ }
            $norm.Add([byte]10)
        } else { $norm.Add($b) }
    }
    $hasher.AppendData($norm.ToArray())
}
$sourceSha = [Convert]::ToHexString($hasher.GetHashAndReset()).ToLowerInvariant()
$sdk = (& dotnet --version).Trim()
if ($LASTEXITCODE -ne 0 -or -not $sdk -or $sdk -match '[\\/:]') { Fail 'Could not resolve sanitized dotnet SDK version' }
$dockerArgs = "-c Release -p:GameCopy=<isolated-game> -p:OutputPath=<out> -p:ProbeSourceCommit=$sourceCommit -p:ProbeSourceSha256=$sourceSha -p:ProbeSdkVersion=$sdk -p:ProbeSourceTreeAlgorithm=$algorithm -p:ProbeBuildArguments=Release|deterministic|treat-warnings-as-errors|no-machine-paths"
$buildArgs = 'Configuration=Release|Deterministic=true|TreatWarningsAsErrors=true|ProbeSourceTreeAlgorithm=probe-source-tree-v1|NoMachinePaths=true'
if ($buildArgs -match '[\\/:]') { Fail 'Sanitized buildArgs unexpectedly contains separators' }
New-Item -ItemType Directory -Force -Path $Output | Out-Null
$proj = Join-Path $probeDir 'TitanWorlds.PerformanceProbe.csproj'
& dotnet build $proj -c Release --nologo '-p:TreatWarningsAsErrors=true' "-p:GameCopy=$GameCopy" "-p:TitanWorldsCandidateDll=$ProductDll" "-p:OutputPath=$Output" "-p:ProbeSourceCommit=$sourceCommit" "-p:ProbeSourceSha256=$sourceSha" "-p:ProbeSdkVersion=$sdk" "-p:ProbeSourceTreeAlgorithm=$algorithm" "-p:ProbeBuildArguments=$buildArgs" | Out-Host
if ($LASTEXITCODE -ne 0) { Fail 'probe build failed' }
$dll = Join-Path $Output 'TitanWorlds.PerformanceProbe.dll'
if (-not (Test-Path -LiteralPath $dll)) { Fail 'built probe DLL missing' }
$dllSha = Get-Sha $dll
$dllBytes = (Get-Item -LiteralPath $dll).Length
$perBuild = [ordered]@{
    schema = 'titanworlds-perf115-probe-builds-v1'
    algorithm = $algorithm
    sourceCommit = $sourceCommit
    sourceSha256 = $sourceSha
    sdkVersion = $sdk
    buildArgs = $buildArgs
    commandTemplate = $dockerArgs
    buildId = $BuildId
    label = $BuildLabel
    dllSha256 = $dllSha
    dllBytes = $dllBytes
    gameAssemblySha256 = $asmSha
    productSha256 = $productSha
    bepInExVersion = $loaderVersion
    harmonyVersion = $harmonyVersion
    bepInExAssemblySha256 = (Get-Sha $loader)
    harmonyAssemblySha256 = (Get-Sha $harmony)
}
$perBuild | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $Output 'probe-build.json') -Encoding UTF8
if ($ManifestPath) {
    $ManifestPath = [IO.Path]::GetFullPath($ManifestPath)
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $ManifestPath) | Out-Null
    $manifest = $null
    if (Test-Path -LiteralPath $ManifestPath) {
        $manifest = Get-Content -LiteralPath $ManifestPath -Raw -Encoding UTF8 | ConvertFrom-Json -AsHashtable
        foreach ($key in @('sourceCommit', 'sourceSha256', 'sdkVersion', 'buildArgs', 'algorithm')) {
            if ($manifest[$key] -ne $perBuild[$key]) { Fail "Manifest $key does not match this clean build source" }
        }
    } else {
        $manifest = [ordered]@{
            schema = 'titanworlds-perf115-probe-builds-v1'
            algorithm = $algorithm
            sourceCommit = $sourceCommit
            sourceSha256 = $sourceSha
            sdkVersion = $sdk
            buildArgs = $buildArgs
            commandTemplate = $dockerArgs
            builds = @{}
        }
    }
    if (-not $manifest.Contains('builds') -or $null -eq $manifest['builds']) { $manifest['builds'] = @{} }
    if (-not $manifest['builds'].Contains($BuildId)) {
        $manifest['builds'][$BuildId] = [ordered]@{
            dllSha256 = $dllSha
            gameAssemblySha256 = $asmSha
            productSha256 = $productSha
            bepInExVersion = $loaderVersion
            harmonyVersion = $harmonyVersion
            builds = @()
        }
    }
    $entry = $manifest['builds'][$BuildId]
    if ($entry['dllSha256'] -ne $dllSha -or $entry['gameAssemblySha256'] -ne $asmSha -or $entry['productSha256'] -ne $productSha) {
        Fail "Independent rebuild hash differs for $BuildId (existing $($entry['dllSha256']) vs $dllSha)"
    }
    $records = @($entry['builds'])
    if (@($records | Where-Object { $_['label'] -eq $BuildLabel }).Count -gt 0) {
        Fail "Build label $BuildLabel already recorded for $BuildId"
    }
    $records += [ordered]@{ label = $BuildLabel; dllSha256 = $dllSha; dllBytes = $dllBytes }
    $entry['builds'] = $records
    $manifest['builds'][$BuildId] = $entry
    $manifest | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath $ManifestPath -Encoding UTF8
}
([ordered]@{
    buildId = $BuildId; label = $BuildLabel; dllSha256 = $dllSha; dllBytes = $dllBytes
    sourceCommit = $sourceCommit; sourceSha256 = $sourceSha; sdkVersion = $sdk
}) | ConvertTo-Json
