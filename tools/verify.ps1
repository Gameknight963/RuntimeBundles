[CmdletBinding()]
param(
    [string[]]$Versions = @('2021.3.35f1', '2022.3.62f3', '6000.3.4f1'),
    [string]$UnityRoot = 'C:\Program Files\Unity\Hub\Editor',
    [int]$BuildTimeoutSeconds = 900,
    [int]$PlayerTimeoutSeconds = 90,
    [ValidateSet('d3d11', 'd3d12')][string]$GraphicsApi = 'd3d11',
    [ValidateSet('Mono', 'IL2CPP')][string]$ScriptingBackend = 'Mono',
    [switch]$SkipBuild,
    [switch]$FallbackOnly,
    [switch]$NativeIdentity
)
$ErrorActionPreference = 'Stop'
$ScriptingBackend = if ($ScriptingBackend -ieq 'IL2CPP') { 'IL2CPP' } else { 'Mono' }
$GraphicsApi = $GraphicsApi.ToLowerInvariant()
if ($NativeIdentity -and ($ScriptingBackend -ne 'Mono' -or @($Versions | Where-Object { $_ -notin @('2021.3.35f1', '2022.3.62f3') }).Count -ne 0)) {
    throw 'The native identity probe currently supports only the examined 2021.3.35f1 and 2022.3.62f3 Mono players.'
}
if ($NativeIdentity) { $FallbackOnly = $true }
$repo = Split-Path -Parent $PSScriptRoot
$artifactRoot = Join-Path $repo 'artifacts'
if ($ScriptingBackend -eq 'IL2CPP') { $artifactRoot = Join-Path $artifactRoot 'il2cpp' }
New-Item -ItemType Directory -Force -Path $artifactRoot | Out-Null
if (-not $SkipBuild) {
    $libraryOutput = Join-Path $artifactRoot 'runtime-library'
    Write-Host 'Building runtime library and dependencies...'
    & dotnet build "$repo\src\RuntimeBundles\RuntimeBundles.csproj" --configuration Release --output $libraryOutput --nologo -p:CopyLocalLockFileAssemblies=true -p:UseSharedCompilation=false
    if ($LASTEXITCODE -ne 0) { throw 'Runtime library build failed.' }
    & dotnet build "$repo\tests\FormatChecks\FormatChecks.csproj" --nologo -p:UseSharedCompilation=false
    if ($LASTEXITCODE -ne 0) { throw 'Format check tools build failed.' }
}

function Invoke-TimedProcess {
    param([string]$Executable, [string[]]$Arguments, [int]$TimeoutSeconds)
    # All arguments are paths/flags controlled here; Windows quoting preserves spaces.
    $quoted = $Arguments | ForEach-Object { '"' + $_ + '"' }
    $process = Start-Process -FilePath $Executable -ArgumentList $quoted -PassThru -WindowStyle Hidden
    $deadline = [DateTime]::UtcNow.AddSeconds($TimeoutSeconds)
    while (-not $process.WaitForExit(1000)) {
        if ([DateTime]::UtcNow -gt $deadline) {
            # Kill only this process tree, never unrelated Unity sessions.
            & taskkill.exe /PID $process.Id /T /F | Out-Null
            throw "Process timed out after $TimeoutSeconds seconds: $Executable"
        }
    }
    $process.Refresh()
    return $process.ExitCode
}

$matrix = @()
foreach ($version in $Versions) {
    if ($version -notmatch '^\d+\.\d+\.\d+[abfp]\d+$') { throw "Invalid version: $version" }
    $row = [ordered]@{ version = $version; graphicsApi = $GraphicsApi; scriptingBackend = $ScriptingBackend; passed = $false; error = $null; report = $null }
    $runRoot = Join-Path $artifactRoot $version
    New-Item -ItemType Directory -Force -Path $runRoot | Out-Null
    try {
        $unity = Join-Path $UnityRoot "$version\Editor\Unity.exe"
        if (-not (Test-Path -LiteralPath $unity)) { throw "Unity installation missing: $unity" }
        $cppPlayer = Join-Path $UnityRoot "$version\Editor\Data\PlaybackEngines\windowsstandalonesupport\Variations\win64_player_nondevelopment_il2cpp"
        if ($ScriptingBackend -eq 'IL2CPP' -and -not $SkipBuild -and -not (Test-Path -LiteralPath $cppPlayer)) {
            throw "Windows IL2CPP build support is missing for Unity $version."
        }
        $project = Join-Path $runRoot 'project'
        $player = Join-Path $runRoot 'player\Verification.exe'
        if (-not $SkipBuild) {
            New-Item -ItemType Directory -Force -Path "$project\Assets\RuntimeBundles", "$project\Packages", "$project\ProjectSettings" | Out-Null
            Copy-Item -Path "$repo\tests\UnityHarness\*.cs" -Destination "$project\Assets" -Force
            Copy-Item -LiteralPath "$repo\tests\UnityHarness\link.xml" -Destination "$project\Assets\link.xml" -Force
            Copy-Item -LiteralPath "$repo\tests\UnityHarness\ReferenceShader.shader" -Destination "$project\Assets\ReferenceShader.shader" -Force
            Copy-Item -LiteralPath "$repo\tests\UnityHarness\BindingsReference.shader" -Destination "$project\Assets\BindingsReference.shader" -Force
            Copy-Item -LiteralPath "$repo\tests\UnityHarness\ComputeReference.compute" -Destination "$project\Assets\ComputeReference.compute" -Force
            Copy-Item -Path "$repo\tests\UnityHarness\ShaderLab*.shader" -Destination "$project\Assets" -Force
            Copy-Item -Path "$repo\tests\UnityHarness\Fallback*.shader" -Destination "$project\Assets" -Force
            Copy-Item -LiteralPath "$repo\tests\UnityHarness\Includes" -Destination "$project\Assets" -Recurse -Force
            New-Item -ItemType Directory -Force -Path "$project\Assets\Editor" | Out-Null
            Copy-Item -Path "$repo\tests\UnityHarness\Editor\*.cs" -Destination "$project\Assets\Editor" -Force
            # Replace source copies from older harness runs with the distributable DLL.
            foreach ($sourceFile in (Get-ChildItem -LiteralPath "$repo\src\RuntimeBundles" -Filter '*.cs' -File)) {
                $copiedSource = Join-Path "$project\Assets\RuntimeBundles" $sourceFile.Name
                foreach ($oldFile in @($copiedSource, "$copiedSource.meta")) {
                    if (Test-Path -LiteralPath $oldFile) { Remove-Item -LiteralPath $oldFile -Force }
                }
            }
            Copy-Item -LiteralPath "$libraryOutput\RuntimeBundles.dll" -Destination "$project\Assets\RuntimeBundles\RuntimeBundles.dll" -Force
            foreach ($oldDependency in @("$project\Assets\RuntimeBundles\AssetsTools.NET.dll", "$project\Assets\RuntimeBundles\AssetsTools.NET.dll.meta")) {
                if (Test-Path -LiteralPath $oldDependency) { Remove-Item -LiteralPath $oldDependency -Force }
            }
            New-Item -ItemType Directory -Force -Path "$project\Assets\StreamingAssets" | Out-Null
            Copy-Item -Path "$repo\tests\FormatChecks\Fixtures\*.mp4" -Destination "$project\Assets\StreamingAssets" -Force
            Copy-Item -Path "$repo\tests\UnityHarness\ShaderLab*.shader" -Destination "$project\Assets\StreamingAssets" -Force
            Copy-Item -LiteralPath "$repo\tests\UnityHarness\Includes" -Destination "$project\Assets\StreamingAssets" -Recurse -Force
            $cgIncludes = Join-Path $UnityRoot "$version\Editor\Data\CGIncludes"
            if (-not (Test-Path -LiteralPath $cgIncludes)) { $cgIncludes = Join-Path $UnityRoot "$version\Editor\Data\Resources\CGIncludes" }
            Copy-Item -LiteralPath $cgIncludes -Destination "$project\Assets\StreamingAssets" -Recurse -Force
            Copy-Item -LiteralPath "$repo\tests\FormatChecks\Fixtures\red-blue.mp4" -Destination "$project\Assets\ReferenceVideo.mp4" -Force
            [IO.File]::WriteAllText("$project\Packages\manifest.json", '{"dependencies":{"com.unity.modules.assetbundle":"1.0.0","com.unity.modules.jsonserialize":"1.0.0","com.unity.modules.video":"1.0.0","com.unity.modules.audio":"1.0.0","com.unity.modules.imageconversion":"1.0.0"}}')
            [IO.File]::WriteAllText("$project\ProjectSettings\ProjectVersion.txt", "m_EditorVersion: $version`n")
            $env:RUNTIME_BUNDLES_PLAYER_OUTPUT = $player
            $env:RUNTIME_BUNDLES_SCRIPTING_BACKEND = $ScriptingBackend
            Write-Host "[$version] Building standalone verification player..."
            $buildCode = Invoke-TimedProcess $unity @('-batchmode', '-quit', '-projectPath', $project, '-buildTarget', 'Win64', '-executeMethod', 'HarnessBuild.Build', '-logFile', "$runRoot\build.log") $BuildTimeoutSeconds
            if ($buildCode -ne 0) {
                if ((Get-Content -LiteralPath "$runRoot\build.log" -Raw) -match 'No valid Unity Editor license found') {
                    throw "Activate an Editor license in Unity Hub, then rerun. See $runRoot\build.log"
                }
                throw "Unity build exited $buildCode; see $runRoot\build.log"
            }
            & dotnet "$repo\tests\FormatChecks\bin\Debug\net9.0\FormatChecks.dll" --fallback-probes $version (Join-Path (Split-Path -Parent $player) 'fallback-probes')
            if ($LASTEXITCODE -ne 0) { throw 'Fallback probe generation failed.' }
        }
        if (-not (Test-Path -LiteralPath $player)) { throw "Verification player missing: $player" }
        $report = Join-Path $runRoot ('results-' + [Guid]::NewGuid().ToString('N') + '.json')
        Write-Host "[$version] Running in-memory bundle tests..."
        $playerArguments = @('-batchmode', "-force-$GraphicsApi", '-logFile', "$runRoot\player.log", '--results', $report)
        if ($FallbackOnly) { $playerArguments += '--fallback-only' }
        if ($NativeIdentity) { $playerArguments += '--native-identity' }
        $playerCode = Invoke-TimedProcess $player $playerArguments $PlayerTimeoutSeconds
        if (-not (Test-Path -LiteralPath $report)) { throw "Player exited $playerCode without a report; see $runRoot\player.log" }
        $result = Get-Content -LiteralPath $report -Raw | ConvertFrom-Json
        if ($NativeIdentity) {
            if ($playerCode -ne 0 -or -not $result.passed) { throw "Native identity discovery failed; see $report" }
            if (@($result.cases | Where-Object { $_.name -eq 'native-shader-identity' -and $_.passed }).Count -ne 1) {
                throw "Player did not execute the native identity probe; rebuild the harness. See $report"
            }
            $playerDirectory = Split-Path -Parent $player
            & dotnet "$repo\tests\FormatChecks\bin\Debug\net9.0\FormatChecks.dll" --native-fallback-probes (Join-Path $playerDirectory 'native-shader-identities.json') (Join-Path $playerDirectory 'fallback-probes')
            if ($LASTEXITCODE -ne 0) { throw 'Native identity fallback bundle generation failed.' }
            $report = Join-Path $runRoot ('results-native-links-' + [Guid]::NewGuid().ToString('N') + '.json')
            Write-Host "[$version] Checking fallback bundles built from live shader identities..."
            $playerArguments = @('-batchmode', "-force-$GraphicsApi", '-logFile', "$runRoot\native-links.log", '--results', $report, '--fallback-only', '--native-identity', '--native-links')
            $playerCode = Invoke-TimedProcess $player $playerArguments $PlayerTimeoutSeconds
            if (-not (Test-Path -LiteralPath $report)) { throw "Player exited $playerCode without a native link report; see $runRoot\native-links.log" }
            $result = Get-Content -LiteralPath $report -Raw | ConvertFrom-Json
            if (@($result.cases | Where-Object { $_.name -like 'fallback-native-*' -and $_.passed }).Count -ne 3) {
                throw "Native fallback rendering checks did not all pass; see $report"
            }
        }
        $row.report = $report
        $expectedApi = if ($GraphicsApi -eq 'd3d11') { 'Direct3D11' } else { 'Direct3D12' }
        $row.passed = ($playerCode -eq 0 -and $result.passed -and $result.unityVersion -eq $version -and $result.graphicsApi -eq $expectedApi -and $result.scriptingBackend -eq $ScriptingBackend -and $result.cases.Count -gt 0)
        if (-not $row.passed) { $row.error = "Verification failed; exit code $playerCode" }
        Write-Host "[$version] Passed: $($row.passed) ($($result.cases.Count) cases)"
    } catch {
        $row.error = $_.Exception.Message
        Write-Warning "[$version] $($row.error)"
    }
    $matrix += [pscustomobject]$row
    [IO.File]::WriteAllText((Join-Path $artifactRoot 'matrix.json'), (ConvertTo-Json -InputObject $matrix -Depth 8))
    [IO.File]::WriteAllText((Join-Path $artifactRoot "matrix-$GraphicsApi.json"), (ConvertTo-Json -InputObject $matrix -Depth 8))
}
$matrix | Format-Table version, passed, error -AutoSize
if (@($matrix | Where-Object { -not $_.passed }).Count -gt 0) { exit 1 }
