param(
    [Parameter(Mandatory=$true)][string]$GameCopy,
    [Parameter(Mandatory=$true)][string]$Plugin,
    [Parameter(Mandatory=$true)][string]$ExpectedSha256,
    [Parameter(Mandatory=$true)][ValidatePattern('^[a-zA-Z0-9-]+$')][string]$Name,
    [Parameter(Mandatory=$true)][string]$Output,
    [string[]]$Pairs = @()
)
$ErrorActionPreference='Stop'
if($Pairs.Count % 2){throw 'Specify pairs of as-is and custom v13 fixtures.'}
$pluginPath=(Resolve-Path -LiteralPath $Plugin).Path
$game=(Resolve-Path -LiteralPath $GameCopy).Path
if((Get-FileHash -LiteralPath $pluginPath).Hash -ne $ExpectedSha256){throw 'Unexpected build'}
if(!(Test-Path -LiteralPath $Output)){New-Item -ItemType Directory -Path $Output|Out-Null}
$folder=(Resolve-Path -LiteralPath $Output).Path
$kinds=@('kernels')
if($Pairs.Count){$kinds+='pairs'}
foreach($kind in $kinds){
    if(Test-Path -LiteralPath "$folder/$Name-$kind.log"){throw 'Do not overwrite prior results.'}
}
$exe=(Get-Command python -CommandType Application |Select-Object -First 1).Source
function Assert-Idle {
    if(Get-Process Estuary,DSPGAME -ErrorAction SilentlyContinue){throw 'Competing Player or Estuary is active.'}
}
foreach($kind in $kinds){
    $argsList=@('-B',"$PSScriptRoot/run_mono.py",$game,$pluginPath,'measure','--expected',$ExpectedSha256)
    if($kind -eq 'pairs'){
        for($k=0;$k -lt $Pairs.Count;$k+=2){
            $argsList+=@('--fixture-pair',$Pairs[$k],$Pairs[$k+1])
        }
    }
    Assert-Idle
    $start=[System.Diagnostics.ProcessStartInfo]::new($exe)
    $start.UseShellExecute=$false
    $start.CreateNoWindow=$true
    $start.RedirectStandardOutput=$true
    $start.RedirectStandardError=$true
    foreach($arg in $argsList){$start.ArgumentList.Add($arg)}
    $begin=[DateTimeOffset]::UtcNow
    $p=[System.Diagnostics.Process]::Start($start)
    $out=$p.StandardOutput.ReadToEndAsync()
    $err=$p.StandardError.ReadToEndAsync()
    $overlap=$false
    while(!$p.WaitForExit(500)){
        if(Get-Process Estuary,DSPGAME -ErrorAction SilentlyContinue){$overlap=$true}
    }
    if(Get-Process Estuary,DSPGAME -ErrorAction SilentlyContinue){$overlap=$true}
    $stdout=$out.GetAwaiter().GetResult()
    $stderr=$err.GetAwaiter().GetResult()
    [IO.File]::WriteAllText("$folder/$Name-$kind.log",$stdout)
    [IO.File]::WriteAllText("$folder/$Name-$kind.err",$stderr)
    [ordered]@{start=$begin.ToString('o');finish=[DateTimeOffset]::UtcNow.ToString('o');pid=$p.Id;exit=$p.ExitCode;overlap=$overlap;sha=(Get-FileHash -LiteralPath "$folder/$Name-$kind.log").Hash}|ConvertTo-Json|Set-Content "$folder/$Name-$kind.run.json"
    if($p.ExitCode -ne 0 -or $overlap -or ($stderr -and $stderr -ne "`u{FEFF}") -or $stdout -notmatch '(?m)^PASS '){
        throw "Do not use this run. Inspect $Name-$kind logs, exit and interference record."
    }
    "$Name-$kind complete"
}
