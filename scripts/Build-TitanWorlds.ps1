param(
    [Parameter(Mandatory = $true)][string]$GameCopy,
    [string]$OutputDirectory = "",
    [string]$BepInExCore = "",
    [string]$NebulaApi = "",
    [string]$NativeDll = "",
    [switch]$StrictReferenceHash
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$GameCopy = [IO.Path]::GetFullPath($GameCopy)
$managed = Join-Path $GameCopy 'DSPGAME_Data\Managed'
$core = if ($BepInExCore) { (Resolve-Path -LiteralPath $BepInExCore).Path } else { Join-Path $GameCopy 'BepInEx\core' }
$referenceDll = Join-Path $managed 'Assembly-CSharp.dll'
foreach ($required in @($managed, $core, $referenceDll, (Join-Path $core 'BepInEx.dll'), (Join-Path $core '0Harmony.dll'))) {
    if (-not (Test-Path $required)) { throw "Missing build input: $required" }
}

$expectedSha = @('35475698c4f8212fb67e2345f1c4427c3e6953be0ab3d049cd5af61fca6df67c',
    'ef314425dade51f529f184f07be136cd3c2660a6a81515603c7226fbe7ab1d8c')
$actualSha = (Get-FileHash $referenceDll -Algorithm SHA256).Hash.ToLowerInvariant()
if ($actualSha -notin $expectedSha) {
    $message = "Reference Assembly-CSharp.dll differs from both verified DSP 29151 and 29659 builds (got $actualSha)."
    if ($StrictReferenceHash) { throw $message }
    Write-Warning $message
}

$output = if ($OutputDirectory -ne "") {
    [IO.Path]::GetFullPath($OutputDirectory)
} else {
    [IO.Path]::GetFullPath((Join-Path $root 'dist\TitanWorlds'))
}
New-Item -ItemType Directory -Force -Path $output | Out-Null
$project = Join-Path $root 'build\TitanWorlds.Build.csproj'
if (-not (Test-Path $project)) { throw "Build project not found: $project" }

$outputArg = '-p:OutputPath=' + $output + [IO.Path]::DirectorySeparatorChar
# The release ships the Nebula bridge, so it builds it (the core project alone does not).
$buildArgs = @($project, '-c', 'Release', '--nologo', "-p:GameCopy=$GameCopy", "-p:BepInExCore=$core", '-p:BuildNebulaHook=true')
if ($NebulaApi) { $buildArgs += "-p:NebulaApi=$([IO.Path]::GetFullPath($NebulaApi))" }
$buildArgs += @($outputArg, '-clp:ErrorsOnly')
& dotnet build @buildArgs
if ($LASTEXITCODE -ne 0) { throw "Roslyn build failed with exit code $LASTEXITCODE" }

$target = Join-Path $output 'TitanWorlds.dll'
if (-not (Test-Path $target)) { throw "Output assembly was not produced: $target" }
foreach ($extra in @('TitanWorlds.deps.json', 'TitanWorlds.pdb', 'TitanWorlds.xml', 'TitanWorlds.Nebula.deps.json', 'TitanWorlds.Nebula.pdb')) {
    $path = Join-Path $output $extra
    if (Test-Path $path) { Remove-Item $path -Force }
}
$nebulaHook = Join-Path $output 'TitanWorlds.Nebula.dll'
if (-not (Test-Path $nebulaHook)) { throw "Output assembly was not produced: $nebulaHook" }
$nativeTarget = Join-Path $output 'TitanWorlds.Native.dll'
$nativeValidator = Join-Path $root 'native\TitanWorlds.Native\Test-NativeDll.ps1'
if (-not (Test-Path -LiteralPath $nativeValidator)) { throw "Native validator not found: $nativeValidator" }
if ($NativeDll -ne "") {
    $nativeSource = [IO.Path]::GetFullPath($NativeDll)
    if (-not (Test-Path -LiteralPath $nativeSource)) { throw "Missing native library: $nativeSource" }
    $sourceSha = (Get-FileHash -LiteralPath $nativeSource -Algorithm SHA256).Hash.ToLowerInvariant()
    & $nativeValidator -Path $nativeSource -ExpectedSha256 $sourceSha -CheckAvx512Isolation
    Copy-Item -LiteralPath $nativeSource -Destination $nativeTarget -Force
    & $nativeValidator -Path $nativeTarget -ExpectedSha256 $sourceSha -CheckAvx512Isolation
} else {
    $nativeBuilder = Join-Path $root 'native\TitanWorlds.Native\Build-Native.ps1'
    if (-not (Test-Path -LiteralPath $nativeBuilder)) { throw "Native builder not found: $nativeBuilder" }
    & $nativeBuilder -Output $nativeTarget
}
if (-not (Test-Path -LiteralPath $nativeTarget)) { throw "Output native library was not produced: $nativeTarget" }
$copiedReferences = @(Get-ChildItem $output -Filter '*.dll' | Where-Object { $_.Name -notin @('TitanWorlds.dll', 'TitanWorlds.Nebula.dll', 'TitanWorlds.Native.dll') })
if ($copiedReferences.Count -ne 0) {
    throw "Release directory contains game/reference assemblies: $($copiedReferences.Name -join ', ')"
}

Copy-Item -LiteralPath (Join-Path $root 'packaging/README.md') -Destination (Join-Path $output 'README.txt') -Force

$pluginSha = (Get-FileHash $target -Algorithm SHA256).Hash.ToLowerInvariant()
Write-Output ("TitanWorlds.dll sha256=" + $pluginSha)
Write-Output ("TitanWorlds.Nebula.dll sha256=" + (Get-FileHash $nebulaHook -Algorithm SHA256).Hash.ToLowerInvariant())
Write-Output ("TitanWorlds.Native.dll sha256=" + (Get-FileHash $nativeTarget -Algorithm SHA256).Hash.ToLowerInvariant())
Write-Output ("Output directory: " + $output)
