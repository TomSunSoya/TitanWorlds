# Run after the Player exits, protection is released and evidence is collected.
# Dry run by default. Never recurse through a Unity payload junction.
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidatePattern('^(?:accept|designer-accept|designer-recheck|manual|verify)-120-[A-Za-z0-9_-]+$')]
    [string[]]$BatchName,
    [switch]$Apply
)

$ErrorActionPreference = 'Stop'
$local = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..\.local'))
$base = Join-Path $local 'dsp-29659-game'
$runs = Join-Path $local 'runs'
$payload = 'DSPGAME_Data','Icarus','Locale','MonoBleedingEdge','Updates','Verta','Wiki'
$copies = 'DSPGAME.exe','UnityPlayer.dll','winhttp.dll','doorstop_config.ini','.doorstop_version','steam_appid.txt'

function Assert-OrdinaryFolder([string]$Path) {
    $item = Get-Item -LiteralPath $Path -Force
    if (!$item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
        $item.FullName -ne [IO.Path]::GetFullPath($Path)) { throw "Unsafe folder $Path" }
}

function Assert-PlayerStopped {
    if (Get-Process -Name DSPGAME -ErrorAction SilentlyContinue) { throw 'DSP is running. Leave all remaining copies intact.' }
}

function Confirm-Child([string]$Parent, [string]$Name) {
    $path = [IO.Path]::GetFullPath((Join-Path $Parent $Name))
    if ([IO.Path]::GetDirectoryName($path) -ne $Parent) { throw "Unexpected child path $path" }
    return $path
}

Assert-PlayerStopped
foreach ($folder in $local,$runs,$base,"$base\BepInEx","$base\BepInEx\core") { Assert-OrdinaryFolder $folder }
$core = Get-ChildItem -LiteralPath "$base\BepInEx\core" -File | Where-Object Extension -in '.dll','.xml','.pdb'
$reference = @{}
foreach ($path in @($copies | ForEach-Object { Join-Path $base $_ }) + @($core.FullName)) {
    $file = Get-Item -LiteralPath $path -Force
    if ($file.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Unexpected linked reference $path" }
    $reference[$path.Substring($base.Length + 1)] = (Get-FileHash -LiteralPath $path).Hash
}

foreach ($batch in ($BatchName | Select-Object -Unique)) {
    $root = Confirm-Child $runs $batch
    Assert-OrdinaryFolder $root
    $cases = @($root)
    if (Test-Path -LiteralPath "$root\runs") {
        Assert-OrdinaryFolder "$root\runs"
        $cases = @(Get-ChildItem -LiteralPath "$root\runs" -Directory | ForEach-Object FullName)
    }
    $bytes = 0L
    $links = $files = $games = 0
    foreach ($case in $cases) {
        Assert-OrdinaryFolder $case
        $game = Confirm-Child $case 'game'
        if (!(Test-Path -LiteralPath $game)) { continue }
        Assert-OrdinaryFolder $game
        if (!(Test-Path -LiteralPath "$game\DSPGAME.exe")) { continue }
        Assert-PlayerStopped
        foreach ($folder in 'Configs','BepInEx','BepInEx\core') { Assert-OrdinaryFolder (Join-Path $game $folder) }
        if (Test-Path -LiteralPath "$game\Configs\path.txt") {
            $config = Get-Item -LiteralPath "$game\Configs\path.txt" -Force
            if (($config.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
                [IO.Path]::GetFullPath([IO.File]::ReadAllText($config.FullName).Trim()).TrimEnd('\') -ne "$case\docs") {
                throw "Unrecognized isolated document root in $case"
            }
        } else {
            # Setup may have stopped between copying the runtime and writing path.txt.
            if (Test-Path -LiteralPath "$case\launch.json") { throw "Missing document redirect in $case" }
            foreach ($folder in 'docs','tmp','user','crashes') { Assert-OrdinaryFolder (Join-Path $case $folder) }
        }
        $junctions = foreach ($name in $payload) {
            $item = Get-Item -LiteralPath (Confirm-Child $game $name) -Force
            if ($item.LinkType -ne 'Junction' -or $item.Target -ne "$base\$name") {
                throw "Unexpected game link $($item.FullName)"
            }
            $item.FullName
        }
        $targets = foreach ($name in $reference.Keys) {
            $path = Join-Path $game $name
            if (!(Test-Path -LiteralPath $path)) { continue }
            $file = Get-Item -LiteralPath $path -Force
            if (!$file.LinkType -and !$file.PSIsContainer -and !$file.IsReadOnly -and
                (Get-FileHash -LiteralPath $path).Hash -eq $reference[$name]) { $file }
        }
        $targets = @($targets)
        $cache = $case
        foreach ($component in 'user','AppData','Local','NVIDIA','DXCache') {
            $cache = Confirm-Child $cache $component
            if (!(Test-Path -LiteralPath $cache)) { $cache = $null; break }
            Assert-OrdinaryFolder $cache
        }
        if ($cache) {
            $targets += @(Get-ChildItem -LiteralPath $cache -File | Where-Object {
                $_.Name -match '^[0-9a-f]{16}\.nvph$' -and !$_.LinkType -and !$_.IsReadOnly
            })
        }
        $bytes += ($targets | Measure-Object -Property Length -Sum).Sum
        if ($Apply) {
            Assert-PlayerStopped
            foreach ($file in $targets) { [IO.File]::Delete($file.FullName) }
            foreach ($path in $junctions) { [IO.Directory]::Delete($path, $false) }
        }
        $games++
        $links += $junctions.Count
        $files += $targets.Count
    }
    [pscustomobject]@{ batch=$batch; applied=$Apply.IsPresent; games=$games; links=$links; files=$files; bytes=$bytes }
}
