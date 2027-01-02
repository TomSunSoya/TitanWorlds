param(
    [string]$Output = "",
    [string]$Gxx = "g++",
    [string]$Objdump = "objdump"
)

$ErrorActionPreference = 'Stop'
$here = $PSScriptRoot
if (-not $Output) {
    $Output = Join-Path $here 'out\TitanWorlds.Native.dll'
}
$Output = [IO.Path]::GetFullPath($Output)
$outDir = Split-Path -Parent $Output
New-Item -ItemType Directory -Force -Path $outDir | Out-Null

$sources = @(
    (Join-Path $here 'tw_cpu.cpp'),
    (Join-Path $here 'tw_vein.cpp'),
    (Join-Path $here 'tw_simplex.cpp')
)
foreach ($s in $sources) {
    if (-not (Test-Path -LiteralPath $s)) { throw "Missing native source: $s" }
}

$flags = @(
    '-std=c++17',
    '-shared',
    '-static',
    '-O3',
    '-ffp-contract=off',
    '-fno-fast-math',
    '-fno-associative-math',
    '-Wa,-muse-unaligned-vector-move',
    '-Wall',
    '-Wextra',
    '-Werror',
    '-o', $Output
) + $sources

& $Gxx @flags
if ($LASTEXITCODE -ne 0) { throw "g++ failed with exit code $LASTEXITCODE" }

& (Join-Path $here 'Test-NativeDll.ps1') -Path $Output -Objdump $Objdump
