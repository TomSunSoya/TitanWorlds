param(
    [Parameter(Mandatory = $true)][string]$GameCopy,
    [string]$OutputDirectory = "",
    [string]$BepInExCore = "",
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

$expectedSha = 'ef314425dade51f529f184f07be136cd3c2660a6a81515603c7226fbe7ab1d8c'
$actualSha = (Get-FileHash $referenceDll -Algorithm SHA256).Hash.ToLowerInvariant()
if ($actualSha -ne $expectedSha) {
    $message = "Reference Assembly-CSharp.dll differs from verified DSP 0.10.35.29151 build (expected $expectedSha, got $actualSha)."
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
& dotnet build $project -c Release --nologo -p:GameCopy=$GameCopy "-p:BepInExCore=$core" $outputArg -clp:ErrorsOnly
if ($LASTEXITCODE -ne 0) { throw "Roslyn build failed with exit code $LASTEXITCODE" }

$target = Join-Path $output 'TitanWorlds.dll'
if (-not (Test-Path $target)) { throw "Output assembly was not produced: $target" }
foreach ($extra in @('TitanWorlds.deps.json', 'TitanWorlds.pdb', 'TitanWorlds.xml')) {
    $path = Join-Path $output $extra
    if (Test-Path $path) { Remove-Item $path -Force }
}
$copiedReferences = @(Get-ChildItem $output -Filter '*.dll' | Where-Object { $_.Name -ne 'TitanWorlds.dll' })
if ($copiedReferences.Count -ne 0) {
    throw "Release directory contains game/reference assemblies: $($copiedReferences.Name -join ', ')"
}

Copy-Item -LiteralPath (Join-Path $root 'packaging/README.md') -Destination (Join-Path $output 'README.txt') -Force

$pluginSha = (Get-FileHash $target -Algorithm SHA256).Hash.ToLowerInvariant()
Write-Output ("TitanWorlds.dll sha256=" + $pluginSha)
Write-Output ("Output directory: " + $output)
