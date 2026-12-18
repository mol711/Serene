<#
.SYNOPSIS
Checks whether Unity (Mono) can read and write one named pipe at the same time (message-contract 3.6).

.DESCRIPTION
Starts the .NET 10 probe server (tests/PipeProbe, standing in for System Core), then runs the Unity Editor
in batch mode as the client (PipeDuplexProbeRunner). Both print PIPE_PROBE_RESULT lines. Close the Unity
Editor for this project first: batch mode cannot open a project that is already open.

.EXAMPLE
powershell -ExecutionPolicy Bypass -File tools\Test-PipeDuplex.ps1
#>
param(
    [string]$UnityPath = "C:\Program Files\Unity\Hub\Editor\6000.6.12f1\Editor\Unity.exe",
    [string]$LogDirectory = (Join-Path $env:TEMP "Serene-PipeProbe")
)
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root "unity"
$probeProject = Join-Path $root "tests\PipeProbe\PipeProbe.csproj"
if (-not (Test-Path $UnityPath)) { throw "Unity not found: $UnityPath" }
New-Item -ItemType Directory -Force $LogDirectory | Out-Null
$pipe = "Serene.PipeProbe." + [guid]::NewGuid().ToString("N")
$serverLog = Join-Path $LogDirectory "server.txt"
$unityLog = Join-Path $LogDirectory "unity.log"

dotnet build $probeProject -nologo -v q
if ($LASTEXITCODE -ne 0) { throw "Probe build failed." }
$exe = Join-Path $root "tests\PipeProbe\bin\Debug\net10.0\PipeProbe.exe"
# Unity rewrites this file when it starts without a graphics device; put the previous bytes back afterwards.
$liltoon = Join-Path $project "Packages\jp.lilxyzw.liltoon\Editor\CurrentRP.txt"
$liltoonBefore = if (Test-Path -LiteralPath $liltoon) { [IO.File]::ReadAllBytes($liltoon) } else { $null }
$server = $null
$unity = $null
try {
    $server = Start-Process -FilePath $exe -ArgumentList "server", $pipe -RedirectStandardOutput $serverLog -NoNewWindow -PassThru

    $unity = Start-Process -FilePath $UnityPath -PassThru -ArgumentList @(
        "-batchmode", "-nographics", "-projectPath", "`"$project`"",
        "-executeMethod", "PipeDuplexProbeRunner.Run", "-probePipe", $pipe, "-logFile", "`"$unityLog`"")
    if (-not $unity.WaitForExit(15 * 60 * 1000)) { $unity.Kill(); Write-Warning "Unity did not exit within 15 minutes." }
    if (-not $server.WaitForExit(90 * 1000)) { $server.Kill(); Write-Warning "Probe server did not exit." }
}
finally {
    if ($null -ne $unity -and -not $unity.HasExited) { try { $unity.Kill() } catch { } }
    if ($null -ne $server -and -not $server.HasExited) { try { $server.Kill() } catch { } }
    if ($null -ne $liltoonBefore) { [IO.File]::WriteAllBytes($liltoon, $liltoonBefore) }
}

Write-Host "--- Unity client ($unityLog)"
Select-String -Path $unityLog -Pattern "^PIPE_PROBE_(RUNTIME|RESULT|DONE)" | ForEach-Object { $_.Line }
Write-Host "--- .NET server ($serverLog)"
Get-Content $serverLog
