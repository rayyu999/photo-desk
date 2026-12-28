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

# Compile the small installer UI with Windows' built-in .NET Framework.
# The app itself stays a self-contained .NET 10 executable.
function New-PhotoDeskWizard([string]$Path, [string]$TestId) {
    $fx = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
    $argsList = @('/nologo', '/target:winexe', '/platform:x64', '/optimize+', '/codepage:65001',
        "/out:$Path", "/win32icon:$PSScriptRoot\..\app\PhotoDesk.ico",
        "/resource:$PSScriptRoot\Wizard.xaml,Wizard.xaml",
        "/resource:$PSScriptRoot\..\design\photos\p01.jpg,Cover.jpg",
        "/reference:$fx\WPF\PresentationFramework.dll", "/reference:$fx\WPF\PresentationCore.dll",
        "/reference:$fx\WPF\WindowsBase.dll", "/reference:$fx\System.Xaml.dll",
        "$PSScriptRoot\Wizard.cs", "$PSScriptRoot\FolderPicker.cs")
    if ($TestId) { $argsList += "$PSScriptRoot\..\tests\Installer\WizardTests.cs" }
    & "$fx\csc.exe" @argsList
    if ($LASTEXITCODE -ne 0) { throw 'Could not compile setup UI.' }
}

function New-PhotoDeskInstaller([string]$Path, [string]$TestId) {
    $wizard = Join-Path $Stage 'Wizard.exe'
    if ($TestId) { $wizard = Join-Path $Stage 'Wizard.Tests.exe' }
    New-PhotoDeskWizard $wizard $TestId
    $options = @('/V2', '/INPUTCHARSET', 'UTF8', "/DWIZARD=$wizard", "/DVERSION=$version", "/DAPP_EXE=$AppExe", "/DOUTPUT=$Path")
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

function Invoke-PhotoDeskWizardTest([string]$File, [string]$Scenario, [int]$Expected = 0) {
    $before = $env:PHOTO_DESK_WIZARD_TEST
    $oldRoot = $env:PHOTO_DESK_WIZARD_ROOT
    $env:PHOTO_DESK_WIZARD_ROOT = $Stage
    $env:PHOTO_DESK_WIZARD_TEST = $Scenario
    try {
        $process = Start-Process -FilePath $File -PassThru -Wait
        try {
            if (Test-Path "$Stage\wizard-error.txt") { throw (Get-Content "$Stage\wizard-error.txt" -Raw) }
            if ($process.ExitCode -ne $Expected) { throw "Wizard $Scenario returned $($process.ExitCode)" }
        } finally { $process.Dispose() }
    } finally { $env:PHOTO_DESK_WIZARD_TEST = $before; $env:PHOTO_DESK_WIZARD_ROOT = $oldRoot }
}

function Get-PhotoDeskShortcutTarget([string]$LinkPath) {
    $shell = New-Object -ComObject Shell.Application
    $dir = $shell.NameSpace((Split-Path -LiteralPath $LinkPath))
    $item = if ($dir) { $dir.ParseName((Split-Path -LiteralPath $LinkPath -Leaf)) } else { $null }
    if ($item -and $item.IsLink) {
        $target = $item.GetLink.Path
        if ($target) {
            if (Test-Path -LiteralPath $target) { return (Get-Item -LiteralPath $target).FullName }
            return $target
        }
    }
    $raw = (New-Object -ComObject WScript.Shell).CreateShortcut($LinkPath).TargetPath
    if ($raw -and (Test-Path -LiteralPath $raw)) { return (Get-Item -LiteralPath $raw).FullName }
    return $raw
}

try {
    $mutex = [Threading.Mutex]::new($true, "Local\PhotoDesk.Test.$id")
    try { Invoke-PhotoDeskInstallTest $setup '/S' 2 }
    finally { $mutex.Dispose() }
    if (Test-Path -LiteralPath $exe) { throw 'Installed while the application was running.' }
    Invoke-PhotoDeskWizardTest $setup 'cancel' 1
    if ((Test-Path $folder) -or (Test-Path $key)) { throw 'Cancellation changed the system.' }
    Invoke-PhotoDeskInstallTest $setup '/S'
    if (!(Test-Path $exe)) { throw 'The default install path was not used.' }
    Invoke-PhotoDeskInstallTest $uninstall '/S'
    if ((Test-Path $exe) -or (Test-Path $link) -or (Test-Path $key)) { throw 'Silent uninstall failed.' }
    Write-Host 'PASS default directory and silent install / uninstall'
    $conflict = New-Item -ItemType Directory -Force -Path "$Stage\conflict"
    Set-Content -LiteralPath "$conflict\Uninstall.exe" -Value 'keep'
    Invoke-PhotoDeskWizardTest $setup 'custom'
    if ((Get-Content "$conflict\Uninstall.exe") -ne 'keep') { throw 'Overwrote a different program.' }
    $folder = Join-Path $Stage '自选 目录 & 相片\PhotoDesk'
    $exe = "$folder\PhotoDesk.exe"
    $uninstall = "$folder\Uninstall.exe"
    Write-Host 'PASS interactive cancel, invalid path, existing files and custom Unicode install location'
    $registration = Get-ItemProperty -LiteralPath $key
    $shortcutTarget = Get-PhotoDeskShortcutTarget $link
    if ($registration.DisplayVersion -ne $version -or $registration.InstallLocation -ne $folder -or
        $registration.UninstallString -ne ('"' + $uninstall + '"') -or $shortcutTarget -ne $exe -or
        (Get-FileHash -LiteralPath $exe).Hash -ne (Get-FileHash -LiteralPath $AppExe).Hash) {
        throw "Invalid installation, shortcut or uninstall registration (ver=$($registration.DisplayVersion), loc=$($registration.InstallLocation), target=$shortcutTarget)."
    }
    Write-Host 'PASS per-user setup, app-in-use guard, Start menu shortcut and uninstall registration'
    Set-Content -LiteralPath "$folder\keep.txt" -Value 'untouched'
    Set-ItemProperty -LiteralPath $key -Name DisplayVersion -Value '999.0.0'
    Invoke-PhotoDeskInstallTest $setup '/S' 4
    Set-ItemProperty -LiteralPath $key -Name DisplayVersion -Value '0.0.1'
    Set-Content -LiteralPath $exe -Value 'old test binary'
    Invoke-PhotoDeskWizardTest $setup 'upgrade'
    if ((Get-ItemProperty -LiteralPath $key).DisplayVersion -ne $version -or
        (Get-FileHash -LiteralPath $exe).Hash -ne (Get-FileHash -LiteralPath $AppExe).Hash) {
        throw 'Installed executable or version was not updated.'
    }
    Invoke-PhotoDeskInstallTest $exe '--smoke-test'
    Write-Host 'PASS upgrade, downgrade guard and installed WebView2 startup with isolated library'
    Invoke-PhotoDeskWizardTest $setup 'relocate'
    if ((Test-Path $exe) -or (Test-Path $uninstall) -or (Get-Content "$folder\keep.txt") -ne 'untouched') {
        throw 'Relocation must retire only the old program files.'
    }
    $folder = Join-Path $Stage 'Moved'
    $exe = "$folder\PhotoDesk.exe"
    $uninstall = "$folder\Uninstall.exe"
    $shortcutTarget = Get-PhotoDeskShortcutTarget $link
    if ((Get-ItemProperty -LiteralPath $key).InstallLocation -ne $folder -or $shortcutTarget -ne $exe) {
        throw 'Relocation did not update the registered path and shortcut.'
    }
    Set-Content -LiteralPath "$folder\keep.txt" -Value 'untouched'
    Write-Host 'PASS change installation directory and retain unrelated files'
    Invoke-PhotoDeskWizardTest $uninstall 'remove'
    if ((Test-Path -LiteralPath $key) -or (Test-Path -LiteralPath $link) -or (Test-Path -LiteralPath $exe) -or
        (Test-Path -LiteralPath $uninstall) -or (Get-Content -LiteralPath "$folder\keep.txt") -ne 'untouched') {
        throw 'Uninstall did not remove exactly the installed files and registration.'
    }
    Write-Host 'PASS uninstall preserves unrelated files'
} finally {
    if (Test-Path -LiteralPath $key) { Remove-Item -LiteralPath $key -Force }
}
