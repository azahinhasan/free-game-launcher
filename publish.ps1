# Builds the app for release. Output, in the installable folder:
#   FreeGameLauncher-<version>.exe         one self-contained exe (portable, runs without installing)
#   FreeGameLauncher-Setup-<version>.exe   installer (needs Inno Setup 6; skipped with a note when missing)
# The version comes from <Version> in Directory.Build.props.
#
# Code signing (optional): give a certificate and both exes are signed with a timestamp.
#   .\publish.ps1 -CertThumbprint <sha1>            certificate in your Windows certificate store
#   .\publish.ps1 -CertFile C:\keys\code.pfx         .pfx file; put its password in $env:FGL_CERT_PASSWORD
# Without one, nothing is signed and Windows SmartScreen warns on other PCs.
param(
    [string]$CertThumbprint = $env:FGL_CERT_THUMBPRINT,
    [string]$CertFile = $env:FGL_CERT_FILE,
    [string]$TimestampUrl = 'http://timestamp.digicert.com'
)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

$version = ([xml](Get-Content Directory.Build.props)).Project.PropertyGroup.Version
if (-not $version) { throw 'No <Version> in Directory.Build.props' }

function Find-Tool([string]$name, [string[]]$places) {
    $cmd = Get-Command $name -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }
    $places | Where-Object { $_ -and (Test-Path $_) } |
        ForEach-Object { Get-ChildItem $_ -Recurse -Filter $name -ErrorAction SilentlyContinue } |
        Where-Object { $_.FullName -notmatch '\\(arm|arm64|x86)\\' } |
        Sort-Object FullName -Descending | Select-Object -First 1 -ExpandProperty FullName
}

$sign = $CertThumbprint -or $CertFile
if ($sign) {
    $signtool = Find-Tool 'signtool.exe' @("${env:ProgramFiles(x86)}\Windows Kits\10\bin")
    if (-not $signtool) { throw 'A certificate was given but signtool.exe was not found. Install the Windows SDK.' }
}
function Sign-File([string]$file) {
    if (-not $sign) { return }
    $how = if ($CertThumbprint) { @('/sha1', $CertThumbprint) } else { @('/f', $CertFile) + $(if ($env:FGL_CERT_PASSWORD) { @('/p', $env:FGL_CERT_PASSWORD) } else { @() }) }
    & $signtool sign /fd SHA256 /tr $TimestampUrl /td SHA256 @how $file
    if ($LASTEXITCODE -ne 0) { throw "Signing $file failed ($LASTEXITCODE)" }
}

# 1. One self-contained exe
$publish = 'src\FreeGameLauncher.App\bin\Release\net10.0-windows\win-x64\publish'
if (Test-Path $publish) { Remove-Item $publish -Recurse -Force }
dotnet publish src\FreeGameLauncher.App -c Release -r win-x64 --self-contained `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed ($LASTEXITCODE)" }
Sign-File "$publish\FreeGameLauncher.exe"

New-Item -ItemType Directory -Force installable | Out-Null
$exe = "installable\FreeGameLauncher-$version.exe"
Copy-Item "$publish\FreeGameLauncher.exe" $exe -Force
# The Space Grotesk font licence must travel with the app.
$license = 'src\FreeGameLauncher.App\Fonts\OFL.txt'
Copy-Item $license installable\OFL.txt -Force
Write-Host "Portable: $exe ($([math]::Round((Get-Item $exe).Length / 1MB)) MB)"

# 2. Installer
$iscc = Find-Tool 'ISCC.exe' @("$env:LOCALAPPDATA\Programs\Inno Setup 6", "${env:ProgramFiles(x86)}\Inno Setup 6", "$env:ProgramFiles\Inno Setup 6")
if (-not $iscc) {
    Write-Warning 'Inno Setup 6 not found, so no installer was made. Get it from https://jrsoftware.org/isdl.php and run this again.'
    return
}
& $iscc /Q "/DAppVersion=$version" "/DAppExe=$((Resolve-Path "$publish\FreeGameLauncher.exe").Path)" "/DLicense=$((Resolve-Path $license).Path)" setup-script\FreeGameLauncher.iss
if ($LASTEXITCODE -ne 0) { throw "Inno Setup failed ($LASTEXITCODE)" }
$setup = "installable\FreeGameLauncher-Setup-$version.exe"
Sign-File $setup
Write-Host "Installer: $setup ($([math]::Round((Get-Item $setup).Length / 1MB)) MB)"
if (-not $sign) { Write-Host 'Not signed: no certificate was given (see the top of this script).' }
