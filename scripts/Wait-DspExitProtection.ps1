# Run after the last isolated Player exits and BEFORE restoring options.xml.
# This helper only observes the guard. A failure must prevent attribute restoration.
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$OptionsPath
)

$ErrorActionPreference = 'Stop'
$path = (Get-Item -LiteralPath $OptionsPath -Force).FullName
$timer = [System.Diagnostics.Stopwatch]::new()
$restarts = 0

# Never subtract a serialized local or UTC timestamp. A resumed run deliberately
# waits a full interval, even if an earlier runner already waited part of it.
while ($true) {
    $attributes = [IO.File]::GetAttributes($path)
    if (($attributes -band [IO.FileAttributes]::Directory) -or
        -not ($attributes -band [IO.FileAttributes]::ReadOnly)) {
        throw 'Missing read-only options guard. Do not release it or claim a continuous protection interval.'
    }
    $running = [Diagnostics.Process]::GetProcessesByName('DSPGAME')
    try {
        if ($running.Length -gt 0) {
            if ($timer.IsRunning) { $restarts++ }
            $timer.Reset()
        } elseif (-not $timer.IsRunning) {
            $timer.Start()
        } elseif ($timer.Elapsed.TotalSeconds -ge 120) {
            break
        }
    } finally {
        foreach ($process in $running) { $process.Dispose() }
    }
    Start-Sleep -Milliseconds 500
}
$timer.Stop()
[pscustomobject]@{
    observedSeconds = $timer.Elapsed.TotalSeconds
    restarts = $restarts
    finishedUtc = [DateTimeOffset]::UtcNow.ToString('o')
}
