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

# Verify zero aligned memory-operand vector moves (prevents Windows x64 16-byte stack faults).
$disasm = & $Objdump -d $Output
if ($LASTEXITCODE -ne 0) { throw "objdump -d failed with exit code $LASTEXITCODE" }
$badMoves = @($disasm | Where-Object { $_ -match '\b(v?movap[sd]|v?movdqa)\b.*\(' })
if ($badMoves.Count -gt 0) {
    $sample = ($badMoves | Select-Object -First 5) -join "`n"
    throw "Found $($badMoves.Count) aligned memory-operand vector moves in ${Output}:`n$sample"
}

# Verify zero non-system dynamic DLL dependencies.
$dump = & $Objdump -p $Output
if ($LASTEXITCODE -ne 0) { throw "objdump failed with exit code $LASTEXITCODE" }

$imports = @()
foreach ($line in $dump) {
    if ($line -match '^\s*DLL Name:\s*(\S+)') {
        $imports += $Matches[1]
    }
}
$allowedExact = @('KERNEL32.dll', 'msvcrt.dll', 'ucrtbase.dll')
$unexpected = @($imports | Where-Object {
    ($allowedExact -notcontains $_) -and ($_ -notmatch '^api-ms-win-crt-[a-z0-9-]+-l1-1-0\.dll$')
})
if ($imports.Count -eq 0) {
    throw "No import table entries found in $Output"
}
if ($unexpected.Count -gt 0) {
    throw "Unexpected dynamic dependencies in ${Output}: $($unexpected -join ', ')"
}

$sha = (Get-FileHash -LiteralPath $Output -Algorithm SHA256).Hash.ToLowerInvariant()
Write-Output ("TitanWorlds.Native.dll sha256=$sha imports=$($imports -join ',') bytes=$((Get-Item -LiteralPath $Output).Length)")
