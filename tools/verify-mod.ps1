[CmdletBinding()]
param(
    [string]$UnityVersion = '2022.3.62f3',
    [ValidateSet('Mono', 'IL2CPP')][string]$ScriptingBackend = 'Mono',
    [ValidateSet('d3d11', 'd3d12')][string]$GraphicsApi = 'd3d11',
    [int]$TimeoutSeconds = 300
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$ScriptingBackend = if ($ScriptingBackend -ieq 'IL2CPP') { 'IL2CPP' } else { 'Mono' }
$GraphicsApi = $GraphicsApi.ToLowerInvariant()
if ($UnityVersion -notmatch '^\d+\.\d+\.\d+[abfp]\d+$') { throw 'Invalid Unity version.' }
$playerRoot = if ($ScriptingBackend -eq 'IL2CPP') { 'artifacts\il2cpp' } else { 'artifacts' }
$source = Join-Path $repo "$playerRoot\$UnityVersion\player"
if (-not (Test-Path -LiteralPath "$source\Verification.exe")) { throw 'Run verify.ps1 with the matching scripting backend first.' }
$root = Join-Path $repo 'artifacts\melonloader'
$release = Join-Path $root 'release'
if (-not (Test-Path -LiteralPath "$release\version.dll")) {
    New-Item -ItemType Directory -Force -Path $root | Out-Null
    $archive = Join-Path $root 'MelonLoader.x64.zip'
    Invoke-WebRequest -Uri 'https://github.com/LavaGang/MelonLoader/releases/download/v0.7.3/MelonLoader.x64.zip' -OutFile $archive
    Expand-Archive -LiteralPath $archive -DestinationPath $release -Force
}
$suffix = if ($ScriptingBackend -eq 'IL2CPP') { "il2cpp-$UnityVersion" } else { $UnityVersion }
$game = Join-Path $root "player-$suffix"
New-Item -ItemType Directory -Force -Path $game | Out-Null
Copy-Item -Path "$source\*" -Destination $game -Recurse -Force
Copy-Item -Path "$release\*" -Destination $game -Recurse -Force
New-Item -ItemType Directory -Force -Path "$game\Mods", "$game\UserLibs" | Out-Null

function Invoke-ModPlayer {
    param([switch]$Bootstrap)
    $log = Join-Path $game $(if ($Bootstrap) { 'bootstrap-player.log' } else { 'player.log' })
    $arguments = @('-batchmode', "-force-$GraphicsApi", '--mod-test', '--melonloader.hideconsole', '--melonloader.disablestartscreen', '-logFile', "`"$log`"")
    if ($Bootstrap) { $arguments += '-quit' }
    $process = Start-Process -FilePath "$game\Verification.exe" -ArgumentList $arguments -PassThru -WindowStyle Hidden
    $deadline = [DateTime]::UtcNow.AddSeconds($TimeoutSeconds)
    while (-not $process.WaitForExit(1000)) {
        if ($Bootstrap) {
            $loaderLog = Join-Path $game 'MelonLoader\Latest.log'
            if ((Test-Path -LiteralPath "$game\MelonLoader\Il2CppAssemblies\UnityEngine.CoreModule.dll") -and
                (Test-Path -LiteralPath $loaderLog) -and
                ((Get-Content -LiteralPath $loaderLog -Raw) -match 'Assembly Generation Successful!|No Generation Needed\.')) {
                # This launch only generates references; its empty test scene stays open.
                & taskkill.exe /PID $process.Id /T /F | Out-Null
                $process.WaitForExit()
                return 0
            }
        }
        if ([DateTime]::UtcNow -gt $deadline) {
            & taskkill.exe /PID $process.Id /T /F | Out-Null
            throw "Mod test timed out; see $game\MelonLoader\Latest.log"
        }
    }
    $process.Refresh()
    return $process.ExitCode
}

$properties = @('-p:UseSharedCompilation=false')
$output = Join-Path $root "mod-build-$suffix"
if ($ScriptingBackend -eq 'IL2CPP') {
    $interop = Join-Path $game 'MelonLoader\Il2CppAssemblies'
    if (-not (Test-Path -LiteralPath "$interop\UnityEngine.CoreModule.dll")) {
        foreach ($stale in @("$game\Mods\ModHarness.dll", "$game\UserLibs\RuntimeBundles.dll")) {
            if (Test-Path -LiteralPath $stale) { Remove-Item -LiteralPath $stale -Force }
        }
        Write-Host "[$UnityVersion] Generating Il2CppInterop assemblies..."
        $bootstrapCode = Invoke-ModPlayer -Bootstrap
        if ($bootstrapCode -ne 0 -or -not (Test-Path -LiteralPath "$interop\UnityEngine.CoreModule.dll")) {
            throw "Il2CppInterop generation failed; see $game\MelonLoader\Latest.log"
        }
    }
    $properties += "-p:Il2CppInteropDirectory=$interop"
    $properties += "-p:Il2CppInteropRuntimePath=$game\MelonLoader\net6\Il2CppInterop.Runtime.dll"
}
& dotnet build "$repo\tests\ModHarness\ModHarness.csproj" --configuration Release --output $output --nologo @properties
if ($LASTEXITCODE -ne 0) { throw 'Mod build failed.' }
Copy-Item -LiteralPath "$output\ModHarness.dll" -Destination "$game\Mods\ModHarness.dll" -Force
Copy-Item -LiteralPath "$output\RuntimeBundles.dll" -Destination "$game\UserLibs\RuntimeBundles.dll" -Force
foreach ($file in @('RuntimeBundles.dll', 'AssetsTools.NET.dll')) {
    $hosted = Join-Path $game "Verification_Data\Managed\$file"
    if (Test-Path -LiteralPath $hosted) { Remove-Item -LiteralPath $hosted -Force }
}
$report = Join-Path $game 'mod-result.json'
if (Test-Path -LiteralPath $report) { Remove-Item -LiteralPath $report -Force }
$playerCode = Invoke-ModPlayer
if (-not (Test-Path -LiteralPath $report)) { throw "Mod exited without a report; see $game\MelonLoader\Latest.log" }
$result = Get-Content -LiteralPath $report -Raw | ConvertFrom-Json
$expectedApi = if ($GraphicsApi -eq 'd3d11') { 'Direct3D11' } else { 'Direct3D12' }
if ($playerCode -ne 0 -or -not $result.passed -or $result.unityVersion -ne $UnityVersion -or $result.scriptingBackend -ne $ScriptingBackend -or $result.graphicsApi -ne $expectedApi) {
    throw "Mod verification failed: $($result.error)"
}
Copy-Item -LiteralPath $report -Destination "$game\mod-result-$GraphicsApi.json" -Force
Write-Host "MelonLoader 0.7.3 mod verification passed: Unity $UnityVersion, $ScriptingBackend, $GraphicsApi. Report: $report"
