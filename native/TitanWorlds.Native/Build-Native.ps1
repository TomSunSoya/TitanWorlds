param(
    [string]$Output = "",
    [string]$Gxx = "g++",
    [string]$Objdump = "objdump",
    [switch]$EnableThreadPool
)

$ErrorActionPreference = 'Stop'
$here = $PSScriptRoot
if (-not $Output) {
    $Output = Join-Path $here 'out\TitanWorlds.Native.dll'
}
$Output = [IO.Path]::GetFullPath($Output)
$outDir = Split-Path -Parent $Output
New-Item -ItemType Directory -Force -Path $outDir | Out-Null

$objDir = Join-Path $outDir ('obj_' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory -Force -Path $objDir | Out-Null

$poolSrc = if ($EnableThreadPool) { 'tw_pool.cpp' } else { 'tw_pool_stub.cpp' }
$baselineSources = @(
    'tw_cpu.cpp',
    $poolSrc,
    'tw_vein.cpp',
    'tw_height.cpp',
    'tw_simplex.cpp'
)
$avx512Sources = @(
    'tw_vein_avx512.cpp',
    'tw_height_avx512.cpp',
    'tw_simplex_avx512.cpp'
)

$commonFlags = @(
    '-std=c++17',
    '-O3',
    '-fno-exceptions',
    '-fno-rtti',
    '-ffp-contract=off',
    '-fno-fast-math',
    '-fno-associative-math',
    '-Wa,-muse-unaligned-vector-move',
    '-Wall',
    '-Wextra',
    '-Werror',
    '-I', $here
)
$avx512Flags = @('-mavx512f', '-mavx512dq', '-mavx512vl', '-mno-fma')

$objects = @()
try {
    foreach ($name in $baselineSources) {
        $src = Join-Path $here $name
        if (-not (Test-Path -LiteralPath $src)) { throw "Missing native source: $src" }
        $obj = Join-Path $objDir ($name + '.o')
        $flags = $commonFlags + @('-c', $src, '-o', $obj)
        & $Gxx @flags
        if ($LASTEXITCODE -ne 0) { throw "g++ failed compiling baseline TU $name (rc=$LASTEXITCODE)" }
        $objects += $obj
    }
    foreach ($name in $avx512Sources) {
        $src = Join-Path $here $name
        if (-not (Test-Path -LiteralPath $src)) { throw "Missing native source: $src" }
        $obj = Join-Path $objDir ($name + '.o')
        $flags = $commonFlags + $avx512Flags + @('-c', $src, '-o', $obj)
        & $Gxx @flags
        if ($LASTEXITCODE -ne 0) { throw "g++ failed compiling AVX-512 TU $name (rc=$LASTEXITCODE)" }
        $objects += $obj
    }

    $linkFlags = @('-shared', '-static', '-nostdlib++', '-o', $Output) + $objects
    if ($EnableThreadPool) {
        $linkFlags += '-pthread'
    }
    & $Gxx @linkFlags
    if ($LASTEXITCODE -ne 0) { throw "g++ link failed with exit code $LASTEXITCODE" }
} finally {
    if (Test-Path -LiteralPath $objDir) { Remove-Item -LiteralPath $objDir -Recurse -Force }
}

& (Join-Path $here 'Test-NativeDll.ps1') -Path $Output -Objdump $Objdump -ExpectedAbi 4 -CheckAvx512Isolation
