# Run from Windows PowerShell or pwsh with the .NET 10 SDK.
param(
    [switch]$Test,
    [switch]$Scale,
    [switch]$RecycleCopy,
    [string]$Dotnet = 'dotnet'
)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$stage = Join-Path ([IO.Path]::GetTempPath()) ('PhotoDesk-build-' + [guid]::NewGuid().ToString('N'))
$dist = Join-Path $root 'dist'
function Invoke-PhotoDeskDotnet {
    & $Dotnet @args
    if ($LASTEXITCODE -ne 0) { throw "dotnet returned $LASTEXITCODE" }
}
New-Item -ItemType Directory -Path $stage, "$stage\design", "$stage\tests", $dist -Force | Out-Null
try {
    # Use a native Windows directory for MSBuild even when the sources are under WSL.
    Copy-Item -LiteralPath "$root\app" -Destination $stage -Recurse
    Copy-Item -LiteralPath "$root\design\index.html","$root\design\desk.css" -Destination "$stage\design"
    Push-Location $stage
    try {
        if ($Test -or $Scale -or $RecycleCopy) {
            Copy-Item -LiteralPath "$root\tests\Desktop" -Destination "$stage\tests" -Recurse
            Copy-Item -LiteralPath "$root\design\photos" -Destination "$stage\design" -Recurse
            Copy-Item -LiteralPath "$root\design\sidebar.png" -Destination "$stage\design"
            $extra = @()
            if ($Scale) { $extra += '--scale' }
            if ($RecycleCopy) { $extra += '--recycle-copy' }
            Invoke-PhotoDeskDotnet run --project tests/Desktop -c Release -- design/photos/p00.jpg @extra
            Invoke-PhotoDeskDotnet run --project tests/Desktop -c Release --no-build -- design/photos --ui
        }
        Invoke-PhotoDeskDotnet publish app -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:DebugType=None -o publish
        Copy-Item -LiteralPath "$stage\publish\PhotoDesk.exe" -Destination $dist -Force
    } finally {
        Pop-Location
    }
} finally {
    Remove-Item -LiteralPath $stage -Recurse -Force
}
Get-FileHash -LiteralPath "$dist\PhotoDesk.exe" -Algorithm SHA256
