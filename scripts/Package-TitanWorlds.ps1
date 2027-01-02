param(
    [Parameter(Mandatory = $true)][string]$GameCopy,
    [Parameter(Mandatory = $true)][string]$BepInExCore,
    [string]$NebulaApi = "",
    [string]$NativeDll = ""
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$dist = Join-Path $root 'dist'
$product = Join-Path $dist 'TitanWorlds/TitanWorlds.dll'
$loader = (Resolve-Path -LiteralPath (Join-Path $BepInExCore 'BepInEx.dll')).Path
if ([Reflection.AssemblyName]::GetAssemblyName($loader).Version -ne [Version]'5.4.17.0') {
    throw 'Use the BepInEx/core directory from the xiaoye97-BepInEx-5.4.17 package.'
}
& (Join-Path $PSScriptRoot 'Build-TitanWorlds.ps1') -GameCopy $GameCopy -BepInExCore $BepInExCore -NebulaApi $NebulaApi -NativeDll $NativeDll

$files = [ordered]@{
    'manifest.json' = Join-Path $root 'manifest.json'
    'README.md' = Join-Path $root 'packaging/README.md'
    'icon.png' = Join-Path $root 'icon.png'
    'BepInEx/plugins/TitanWorlds.dll' = $product
    'BepInEx/plugins/TitanWorlds.Nebula.dll' = Join-Path $dist 'TitanWorlds/TitanWorlds.Nebula.dll'
    'BepInEx/plugins/TitanWorlds.Native.dll' = Join-Path $dist 'TitanWorlds/TitanWorlds.Native.dll'
}
$manifest = Get-Content -LiteralPath $files['manifest.json'] -Raw -Encoding UTF8 | ConvertFrom-Json
$version = [Diagnostics.FileVersionInfo]::GetVersionInfo($product).FileVersion
if ($manifest.version_number -cne $version) {
    throw "Package version $($manifest.version_number) differs from plugin version $version."
}
Add-Type -AssemblyName System.Drawing
$icon = [Drawing.Image]::FromFile($files['icon.png'])
try {
    if ($icon.RawFormat.Guid -ne [Drawing.Imaging.ImageFormat]::Png.Guid -or $icon.Width -ne 256 -or $icon.Height -ne 256) {
        throw 'Thunderstore requires a 256 x 256 PNG icon.'
    }
} finally { $icon.Dispose() }

Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = Join-Path $dist 'TitanWorlds.zip'
$temporary = Join-Path $dist ([Guid]::NewGuid().ToString('N') + '.tmp')
try {
    $stream = [IO.File]::Open($temporary, [IO.FileMode]::CreateNew)
    try {
        $archive = [IO.Compression.ZipArchive]::new($stream, [IO.Compression.ZipArchiveMode]::Create)
        try {
            foreach ($name in $files.Keys) {
                $entry = $archive.CreateEntry($name, [IO.Compression.CompressionLevel]::Optimal)
                $entry.LastWriteTime = [DateTimeOffset]::new(2000, 1, 1, 0, 0, 0, [TimeSpan]::Zero)
                $payload = $entry.Open()
                try {
                    $source = [IO.File]::OpenRead($files[$name])
                    try { $source.CopyTo($payload) } finally { $source.Dispose() }
                } finally { $payload.Dispose() }
            }
        } finally { $archive.Dispose() }
    } finally { $stream.Dispose() }
    if ([IO.File]::Exists($zip)) {
        [IO.File]::Replace($temporary, $zip, [System.Management.Automation.Language.NullString]::Value)
    } else {
        [IO.File]::Move($temporary, $zip)
    }
} finally {
    if ([IO.File]::Exists($temporary)) { [IO.File]::Delete($temporary) }
}
$expectedNativeSha = (Get-FileHash -LiteralPath $files['BepInEx/plugins/TitanWorlds.Native.dll'] -Algorithm SHA256).Hash.ToLowerInvariant()
$nativeValidator = Join-Path $root 'native/TitanWorlds.Native/Test-NativeDll.ps1'
$verifyDir = Join-Path $dist ([Guid]::NewGuid().ToString('N') + '.verify')
New-Item -ItemType Directory -Force -Path $verifyDir | Out-Null
try {
    $zipRead = [IO.Compression.ZipFile]::OpenRead($zip)
    try {
        $entry = $zipRead.GetEntry('BepInEx/plugins/TitanWorlds.Native.dll')
        if (-not $entry) { throw 'Packaged ZIP is missing BepInEx/plugins/TitanWorlds.Native.dll.' }
        $extracted = Join-Path $verifyDir 'TitanWorlds.Native.dll'
        [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $extracted, $true)
        & $nativeValidator -Path $extracted -ExpectedSha256 $expectedNativeSha -CheckAvx512Isolation
    } finally { $zipRead.Dispose() }
} finally {
    if (Test-Path -LiteralPath $verifyDir) { Remove-Item -LiteralPath $verifyDir -Recurse -Force }
}
Write-Output ("Thunderstore ZIP $zip sha256=" + (Get-FileHash -LiteralPath $zip).Hash.ToLowerInvariant())
