[CmdletBinding()]
param(
    [string]$UnityVersion = '2022.3.62f3',
    [int]$TimeoutSeconds = 120
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
if ($UnityVersion -notmatch '^\d+\.\d+\.\d+[abfp]\d+$') { throw 'Invalid Unity version.' }
$source = Join-Path $repo "artifacts\$UnityVersion\player"
if (-not (Test-Path -LiteralPath "$source\Verification.exe")) { throw 'Run verify.ps1 to build the player first.' }
$root = Join-Path $repo 'artifacts\melonloader'
$release = Join-Path $root 'release'
if (-not (Test-Path -LiteralPath "$release\version.dll")) {
    New-Item -ItemType Directory -Force -Path $root | Out-Null
    $archive = Join-Path $root 'MelonLoader.x64.zip'
    Invoke-WebRequest -Uri 'https://github.com/LavaGang/MelonLoader/releases/download/v0.7.3/MelonLoader.x64.zip' -OutFile $archive
    Expand-Archive -LiteralPath $archive -DestinationPath $release -Force
}
$output = Join-Path $root 'mod-build'
& dotnet build "$repo\tests\ModHarness\ModHarness.csproj" --configuration Release --output $output --nologo -p:UseSharedCompilation=false
if ($LASTEXITCODE -ne 0) { throw 'Mod build failed.' }
$game = Join-Path $root "player-$UnityVersion"
New-Item -ItemType Directory -Force -Path $game | Out-Null
Copy-Item -Path "$source\*" -Destination $game -Recurse -Force
Copy-Item -Path "$release\*" -Destination $game -Recurse -Force
New-Item -ItemType Directory -Force -Path "$game\Mods", "$game\UserLibs" | Out-Null
Copy-Item -LiteralPath "$output\ModHarness.dll" -Destination "$game\Mods\ModHarness.dll" -Force
Copy-Item -LiteralPath "$output\RuntimeBundles.dll" -Destination "$game\UserLibs\RuntimeBundles.dll" -Force
foreach ($file in @('RuntimeBundles.dll', 'AssetsTools.NET.dll')) {
    $hosted = Join-Path $game "Verification_Data\Managed\$file"
    if (Test-Path -LiteralPath $hosted) { Remove-Item -LiteralPath $hosted -Force }
}
$report = Join-Path $game 'mod-result.json'
if (Test-Path -LiteralPath $report) { Remove-Item -LiteralPath $report -Force }
$log = Join-Path $game 'player.log'
$arguments = @('-batchmode', '-force-d3d11', '--mod-test', '--melonloader.hideconsole', '--melonloader.disablestartscreen', '-logFile', "`"$log`"")
$process = Start-Process -FilePath "$game\Verification.exe" -ArgumentList $arguments -PassThru -WindowStyle Hidden
$deadline = [DateTime]::UtcNow.AddSeconds($TimeoutSeconds)
while (-not $process.WaitForExit(1000)) {
    if ([DateTime]::UtcNow -gt $deadline) {
        & taskkill.exe /PID $process.Id /T /F | Out-Null
        throw "Mod test timed out; see $game\MelonLoader\Latest.log"
    }
}
$process.Refresh()
if (-not (Test-Path -LiteralPath $report)) { throw "Mod exited without a report; see $game\MelonLoader\Latest.log" }
$result = Get-Content -LiteralPath $report -Raw | ConvertFrom-Json
if ($process.ExitCode -ne 0 -or -not $result.passed -or $result.unityVersion -ne $UnityVersion) { throw "Mod verification failed: $($result.error)" }
Write-Host "MelonLoader 0.7.3 mod verification passed on Unity $UnityVersion. Report: $report"
