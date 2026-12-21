# Collect aggregate resource counters only, never titles or media paths.
$ErrorActionPreference = 'Stop'
$app = @(Get-Process -Name SonoLyrics)
if ($app.Count -ne 1) { throw 'Start exactly one SonoLyrics window first' }
$watch = [Diagnostics.Stopwatch]::StartNew()
$target = Join-Path $PSScriptRoot 'evidence/resources.csv'
for ($i = 0; $i -le 30; $i++) {
    $delay = $i * 60000 - $watch.ElapsedMilliseconds
    if ($delay -gt 0) { Start-Sleep -Milliseconds $delay }
    $process = Get-Process -Id $app[0].Id
    $row = [pscustomobject]@{
        Seconds = [math]::Round($watch.Elapsed.TotalSeconds, 1)
        CPUSeconds = [math]::Round($process.CPU, 2)
        WorkingMiB = [math]::Round($process.WorkingSet64 / 1MB, 2)
        PrivateMiB = [math]::Round($process.PrivateMemorySize64 / 1MB, 2)
        Handles = $process.HandleCount
    }
    $row | Export-Csv -NoTypeInformation -Path $target -Append:($i -gt 0)
}
