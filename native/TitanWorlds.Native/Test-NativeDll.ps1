param(
    [Parameter(Mandatory = $true)][string]$Path,
    [string]$Objdump = "objdump",
    [uint32]$ExpectedAbi = 4,
    [string[]]$RequiredExports = @(
        'tw_native_abi',
        'tw_native_caps',
        'tw_native_set_threads',
        'tw_native_get_threads',
        'tw_native_shutdown',
        'tw_native_get_pool_stats',
        'tw_vein_min_dist_sq_pre',
        'tw_simplex3_eval_soa',
        'tw_simplex3_eval_vec3_exact',
        'tw_query_height_batch'
    ),
    [string]$ExpectedSha256 = "",
    [switch]$CheckAvx512Isolation
)

$ErrorActionPreference = 'Stop'
$fullPath = [IO.Path]::GetFullPath($Path)
if (-not (Test-Path -LiteralPath $fullPath)) {
    throw "Native DLL not found: $fullPath"
}

$bytes = [IO.File]::ReadAllBytes($fullPath)
if ($bytes.Length -lt 64 -or $bytes[0] -ne 0x4D -or $bytes[1] -ne 0x5A) {
    throw "Invalid PE header (missing MZ): $fullPath"
}
$peOffset = [BitConverter]::ToInt32($bytes, 0x3C)
if ($peOffset -lt 0 -or ($peOffset + 24) -gt $bytes.Length) {
    throw "Invalid PE offset: $fullPath"
}
if ($bytes[$peOffset] -ne 0x50 -or $bytes[$peOffset + 1] -ne 0x45 -or
    $bytes[$peOffset + 2] -ne 0x00 -or $bytes[$peOffset + 3] -ne 0x00) {
    throw "Invalid PE signature: $fullPath"
}
$machine = [BitConverter]::ToUInt16($bytes, $peOffset + 4)
if ($machine -ne 0x8664) {
    throw ("Expected PE AMD64 (0x8664), got 0x{0:X4}: {1}" -f $machine, $fullPath)
}
$optOffset = $peOffset + 24
$optMagic = [BitConverter]::ToUInt16($bytes, $optOffset)
if ($optMagic -ne 0x020B) {
    throw ("Expected PE32+ (0x020B), got 0x{0:X4}: {1}" -f $optMagic, $fullPath)
}

$sha = (Get-FileHash -LiteralPath $fullPath -Algorithm SHA256).Hash.ToLowerInvariant()
if ($ExpectedSha256 -and $sha -ne $ExpectedSha256.ToLowerInvariant()) {
    throw "Native DLL SHA-256 mismatch: expected $($ExpectedSha256.ToLowerInvariant()), got $sha ($fullPath)"
}

# Verify PE imports (strict OS-only whitelist) and required exports.
$dump = & $Objdump -p $fullPath
if ($LASTEXITCODE -ne 0) {
    throw "objdump -p failed with exit code $LASTEXITCODE on $fullPath"
}
$imports = @()
$exports = @()
$inExports = $false
foreach ($line in $dump) {
    if ($line -match '^\s*DLL Name:\s*(\S+)') {
        $imports += $Matches[1]
    }
    if ($line -match '\[Ordinal/Name Pointer\] Table') {
        $inExports = $true
        continue
    }
    if ($inExports) {
        if ($line -match '^\s*\[\s*\d+\]\s+\+base\[\s*\d+\]\s+[0-9a-fA-F]+\s+(\S+)\s*$' -or
            $line -match '^\s*\[\s*\d+\]\s+(\S+)\s*$') {
            $exports += $Matches[1]
        } elseif ($line -match '^\s*$' -and $exports.Count -gt 0) {
            $inExports = $false
        }
    }
}
if ($imports.Count -eq 0) {
    throw "No import table entries found in $fullPath"
}
$allowedExact = @('KERNEL32.dll', 'msvcrt.dll', 'ucrtbase.dll')
$unexpected = @($imports | Where-Object {
    ($allowedExact -notcontains $_) -and ($_ -notmatch '^api-ms-win-crt-[a-z0-9-]+-l1-1-0\.dll$')
})
if ($unexpected.Count -gt 0) {
    throw "Unexpected dynamic dependencies in ${fullPath}: $($unexpected -join ', ')"
}
foreach ($req in $RequiredExports) {
    if ($exports -notcontains $req) {
        throw "Missing required export '$req' in $fullPath (found: $($exports -join ', '))"
    }
}

# Verify zero aligned memory-operand vector moves (prevents Win64 16/32/64-byte stack/heap faults).
$disasm = & $Objdump -d $fullPath
if ($LASTEXITCODE -ne 0) {
    throw "objdump -d failed with exit code $LASTEXITCODE on $fullPath"
}
$badMoves = @($disasm | Where-Object { $_ -match '\b(v?movap[sd]|v?movdqa(?:32|64)?)\b.*\(' })
if ($badMoves.Count -gt 0) {
    $sample = ($badMoves | Select-Object -First 8) -join "`n"
    throw "Found $($badMoves.Count) aligned memory-operand vector moves in ${fullPath}:`n$sample"
}

if ($CheckAvx512Isolation) {
    $baselineFuncs = @(
        'tw_native_abi',
        'tw_native_caps',
        'tw_native_set_threads',
        'tw_native_get_threads',
        'tw_native_shutdown',
        'tw_native_get_pool_stats',
        'tw_vein_min_dist_sq_pre',
        'tw_simplex3_eval_soa',
        'tw_simplex3_eval_vec3_exact',
        'tw_query_height_batch'
    )
    $curFunc = ''
    $leaks = @()
    foreach ($line in $disasm) {
        if ($line -match '^[0-9a-fA-F]+\s+<([^>]+)>:') {
            $curFunc = $Matches[1]
            continue
        }
        if ($baselineFuncs -contains $curFunc) {
            if ($line -match '%zmm|%ymm|\{%k[0-7]\}') {
                $leaks += "${curFunc}: $line"
            }
        }
    }
    if ($leaks.Count -gt 0) {
        throw "High-ISA instructions leaked into baseline/dispatcher functions:`n$(($leaks | Select-Object -First 8) -join "`n")"
    }
}

# Verify live ABI handshake matches ExpectedAbi via isolated child process.
$pyCode = @"
import ctypes as c, sys
lib = c.CDLL(sys.argv[1])
lib.tw_native_abi.restype = c.c_uint32
abi = lib.tw_native_abi()
lib.tw_native_caps.restype = c.c_uint32
caps = lib.tw_native_caps()
print(f"ABI={abi} CAPS={caps}")
sys.exit(0 if abi == int(sys.argv[2]) else 3)
"@
$abiOut = & python -c $pyCode $fullPath $ExpectedAbi 2>&1
if ($LASTEXITCODE -ne 0) {
    throw "Native ABI handshake failed for ${fullPath} (expected $ExpectedAbi): $abiOut"
}

Write-Output ("NATIVE_DLL_OK sha256=$sha pe=AMD64 abi=$ExpectedAbi $abiOut imports=$($imports -join ',') exports=$($exports.Count) aligned_mem_moves=0 bytes=$($bytes.Length)")
