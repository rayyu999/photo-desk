# Build in a disposable staging directory. NSIS is optional for portable builds.
param(
    [Parameter(Mandatory)][string]$AppExe,
    [Parameter(Mandatory)][string]$Stage,
    [string]$MakeNSIS = 'makensis.exe',
    [switch]$Test
)
$ErrorActionPreference = 'Stop'
$info = [Diagnostics.FileVersionInfo]::GetVersionInfo($AppExe)
$version = '{0}.{1}.{2}' -f $info.FileMajorPart, $info.FileMinorPart, $info.FileBuildPart

function New-PhotoDeskInstaller([string]$Path, [string]$TestId) {
    $options = @('/V2', '/INPUTCHARSET', 'UTF8', "/DVERSION=$version", "/DAPP_EXE=$AppExe", "/DOUTPUT=$Path")
    if ($TestId) { $options += @("/DTEST_ID=$TestId", "/DTEST_ROOT=$Stage") }
    & $MakeNSIS @options "$PSScriptRoot\PhotoDesk.nsi"
    if ($LASTEXITCODE -ne 0 -or !(Test-Path -LiteralPath $Path)) { throw 'NSIS compilation failed.' }
}

New-PhotoDeskInstaller "$Stage\PhotoDesk-Setup.exe"
if (!$Test) { return }

# Never run the production installer on the developer's machine.
$id = [guid]::NewGuid().ToString('N')
$setup = "$Stage\TestInstaller.exe"
$folder = "$Stage\Test App"
$exe = "$folder\PhotoDesk.exe"
$uninstall = "$folder\Uninstall.exe"
$key = "HKCU:\Software\PhotoDesk-Test-$id"
$link = "$Stage\Photo Desk.lnk"
New-PhotoDeskInstaller $setup $id

function Invoke-PhotoDeskInstallTest([string]$File, [string]$Arguments, [int]$Expected = 0) {
    $process = Start-Process -FilePath $File -ArgumentList $Arguments -Wait -PassThru
    try {
        if ($process.ExitCode -ne $Expected) { throw "$File returned $($process.ExitCode), expected $Expected" }
    } finally { $process.Dispose() }
}

try {
    $mutex = [Threading.Mutex]::new($true, "Local\PhotoDesk.Test.$id")
    try { Invoke-PhotoDeskInstallTest $setup '/S' 2 }
    finally { $mutex.Dispose() }
    if (Test-Path -LiteralPath $exe) { throw 'Installed while the application was running.' }
    Invoke-PhotoDeskInstallTest $setup '/S'
    $registration = Get-ItemProperty -LiteralPath $key
    $shortcut = (New-Object -ComObject WScript.Shell).CreateShortcut($link)
    if ($registration.DisplayVersion -ne $version -or $registration.InstallLocation -ne $folder -or
        $registration.UninstallString -ne ('"' + $uninstall + '"') -or $shortcut.TargetPath -ne $exe -or
        (Get-FileHash -LiteralPath $exe).Hash -ne (Get-FileHash -LiteralPath $AppExe).Hash) {
        throw 'Invalid installation, shortcut or uninstall registration.'
    }
    Write-Host 'PASS per-user setup, app-in-use guard, Start menu shortcut and uninstall registration'
    Set-Content -LiteralPath "$folder\keep.txt" -Value 'untouched'
    Set-ItemProperty -LiteralPath $key -Name DisplayVersion -Value '999.0.0'
    Invoke-PhotoDeskInstallTest $setup '/S' 2
    Set-ItemProperty -LiteralPath $key -Name DisplayVersion -Value '0.0.1'
    Set-Content -LiteralPath $exe -Value 'old test binary'
    Invoke-PhotoDeskInstallTest $setup '/S'
    if ((Get-ItemProperty -LiteralPath $key).DisplayVersion -ne $version -or
        (Get-FileHash -LiteralPath $exe).Hash -ne (Get-FileHash -LiteralPath $AppExe).Hash) {
        throw 'Installed executable or version was not updated.'
    }
    Invoke-PhotoDeskInstallTest $exe '--smoke-test'
    Write-Host 'PASS upgrade, downgrade guard and installed WebView2 startup with isolated library'
    Invoke-PhotoDeskInstallTest $uninstall '/S'
    if ((Test-Path -LiteralPath $key) -or (Test-Path -LiteralPath $link) -or (Test-Path -LiteralPath $exe) -or
        (Test-Path -LiteralPath $uninstall) -or (Get-Content -LiteralPath "$folder\keep.txt") -ne 'untouched') {
        throw 'Uninstall did not remove exactly the installed files and registration.'
    }
    Write-Host 'PASS uninstall preserves unrelated files'
} finally {
    if (Test-Path -LiteralPath $key) { Remove-Item -LiteralPath $key -Force }
}
