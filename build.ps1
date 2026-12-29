# Run from Windows PowerShell or pwsh with the .NET 10 SDK.
param(
    [switch]$Test,
    [switch]$Scale,
    [switch]$Installer,
    [string]$MakeNSIS = 'makensis.exe',
    [string]$Dotnet = 'dotnet',
    [string]$NasTestRoot,
    [string]$MappedTestRoot
)
$ErrorActionPreference = 'Stop'
if ($PSBoundParameters.ContainsKey('NasTestRoot') -and (-not $Test -or -not $NasTestRoot.StartsWith('\\'))) {
    throw 'Supply -Test and an explicit UNC test directory for -NasTestRoot.'
}
if ($PSBoundParameters.ContainsKey('MappedTestRoot') -and (-not $NasTestRoot -or -not $MappedTestRoot)) {
    throw 'Supply -NasTestRoot and an existing mapped drive directory for -MappedTestRoot.'
}
$root = $PSScriptRoot
$stage = Join-Path ([IO.Path]::GetTempPath()) ('PhotoDesk-build-' + [guid]::NewGuid().ToString('N'))
$dist = Join-Path $root 'dist'
function Invoke-PhotoDeskDotnet([string[]]$CliArgs) {
    & $Dotnet @CliArgs
    if ($LASTEXITCODE -ne 0) { throw "dotnet returned $LASTEXITCODE" }
}
function Invoke-PhotoDeskShareTest {
    # Keep the real paths out of command lines and separate from all ordinary tests.
    $start = New-Object System.Diagnostics.ProcessStartInfo
    $start.UseShellExecute = $false
    $start.FileName = $Dotnet
    $start.WorkingDirectory = $stage
    $start.Arguments = 'run --project tests/Desktop -c Release --no-build -- design/photos/p00.jpg --live-share'
    $start.EnvironmentVariables['PHOTO_DESK_LIVE_UNC'] = $NasTestRoot
    $start.EnvironmentVariables['PHOTO_DESK_LIVE_DRIVE'] = $MappedTestRoot
    $process = [Diagnostics.Process]::Start($start)
    try {
        $process.WaitForExit()
        if ($process.ExitCode -ne 0) { throw 'Isolated share test failed.' }
    } finally { $process.Dispose() }
}
New-Item -ItemType Directory -Path $stage, "$stage\design", "$stage\tests", $dist -Force | Out-Null
try {
    # Use a native Windows directory for MSBuild even when the sources are under WSL.
    Copy-Item -LiteralPath "$root\app" -Destination $stage -Recurse
    Copy-Item -LiteralPath "$root\design\index.html","$root\design\desk.css","$root\design\selection.js","$root\design\gear-art.js","$root\design\film-art.js","$root\design\film.js","$root\design\gear.js","$root\design\map.js","$root\design\map-data.js","$root\design\map.css","$root\design\thumbnail-size.js","$root\design\frames.js","$root\design\editors.js","$root\design\settings.js","$root\design\tags.js","$root\design\rolls.js" -Destination "$stage\design"
    Push-Location $stage
    try {
        if ($Test -or $Scale) {
            Copy-Item -LiteralPath "$root\tests\Desktop" -Destination "$stage\tests" -Recurse
            Copy-Item -LiteralPath "$root\design\photos" -Destination "$stage\design" -Recurse
            Copy-Item -LiteralPath "$root\design\sidebar.png" -Destination "$stage\design"
            $testArgs = @('run', '--project', 'tests/Desktop', '-c', 'Release', '--', 'design/photos/p00.jpg')
            if ($Scale) { $testArgs += '--scale' }
            Invoke-PhotoDeskDotnet $testArgs
            Invoke-PhotoDeskDotnet @('run', '--project', 'tests/Desktop', '-c', 'Release', '--no-build', '--', 'design/photos', '--ui')
        }
        Invoke-PhotoDeskDotnet @('publish', 'app', '-c', 'Release', '-r', 'win-x64', '--self-contained', 'true', '-p:PublishSingleFile=true', '-p:EnableCompressionInSingleFile=true', '-p:DebugType=None', '-o', 'publish')
        if ($Test -or $Scale) {
            $smoke = [Diagnostics.Process]::Start("$stage\publish\PhotoDesk.exe", '--smoke-test')
            try {
                if (-not $smoke.WaitForExit(60000)) {
                    $smoke.Kill()
                    throw 'Single-file smoke test timed out.'
                }
                if ($smoke.ExitCode -ne 0) { throw 'Single-file smoke test failed.' }
                Write-Host 'PASS single-file WebView2 startup with isolated library'
            } finally { $smoke.Dispose() }
        }
        if ($NasTestRoot) { Invoke-PhotoDeskShareTest }
        if ($Installer) {
            & "$root\installer\Build-Setup.ps1" -AppExe "$stage\publish\PhotoDesk.exe" -Stage $stage -MakeNSIS $MakeNSIS -Test:($Test -or $Scale)
            Copy-Item -LiteralPath "$stage\PhotoDesk-Setup.exe" -Destination "$dist\PhotoDesk-Windows-x64-Setup.exe" -Force
        }
        Copy-Item -LiteralPath "$stage\publish\PhotoDesk.exe" -Destination "$dist\PhotoDesk-Windows-x64.exe" -Force
    } finally {
        Pop-Location
    }
} finally {
    Remove-Item -LiteralPath $stage -Recurse -Force
}
Get-FileHash -LiteralPath "$dist\PhotoDesk-Windows-x64.exe" -Algorithm SHA256 | Select-Object Algorithm, Hash
if ($Installer) {
    Get-FileHash -LiteralPath "$dist\PhotoDesk-Windows-x64-Setup.exe" -Algorithm SHA256 | Select-Object Algorithm, Hash
}
