# Builds the app for release. Output, in the installable folder:
#   FreeGameLauncher-Setup-<version>.exe   installer (needs Inno Setup 6; skipped with a note when missing)
#   FreeGameLauncher-Portable-<version>.exe   portable single exe
# The version comes from <Version> in Directory.Build.props.
#
# The installer installs the normal folder build, so nothing is unpacked into a temp folder at start
# (Smart App Control blocks unsigned code loaded from there, and antivirus scanners distrust it).
#
# Code signing (optional): give a certificate and every file of ours is signed with a timestamp:
# the app and its libraries, the portable exe, the installer and the uninstaller.
#   .\publish.ps1 -CertThumbprint <sha1>            certificate in your Windows certificate store
#   .\publish.ps1 -CertFile C:\keys\code.pfx         .pfx file; put its password in $env:FGL_CERT_PASSWORD
# Without one nothing is signed: SmartScreen warns, and Smart App Control (when on) blocks the app.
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

$sign = [bool]($CertThumbprint -or $CertFile)
if ($sign) {
    $signtool = Find-Tool 'signtool.exe' @("${env:ProgramFiles(x86)}\Windows Kits\10\bin")
    if (-not $signtool) { throw 'A certificate was given but signtool.exe was not found. Install the Windows SDK.' }
    $certArgs = if ($CertThumbprint) { @('/sha1', $CertThumbprint) }
                else { @('/f', $CertFile) + $(if ($env:FGL_CERT_PASSWORD) { @('/p', $env:FGL_CERT_PASSWORD) } else { @() }) }
    $signArgs = @('sign', '/fd', 'SHA256', '/tr', $TimestampUrl, '/td', 'SHA256') + $certArgs
}
function Set-FileSignature([string[]]$files) {
    if (-not $sign -or $files.Count -eq 0) { return }
    & $signtool @signArgs @files
    if ($LASTEXITCODE -ne 0) { throw "Signing failed ($LASTEXITCODE)" }
}
# Microsoft's own runtime files are already signed; only the rest are signed by us.
function Set-MissingSignature([string]$dir) {
    $files = Get-ChildItem $dir -Recurse -File -Include *.exe, *.dll |
        Where-Object { (Get-AuthenticodeSignature $_.FullName).Status -ne 'Valid' } | ForEach-Object FullName
    Set-FileSignature $files
    if ($sign) { Write-Host "Signed $($files.Count) files in $dir" } else { Write-Host "$($files.Count) files would be signed with a certificate" }
}

$out = 'src\FreeGameLauncher.App\bin\Release\net10.0-windows\win-x64'
$license = 'src\FreeGameLauncher.App\Fonts\OFL.txt'
New-Item -ItemType Directory -Force installable | Out-Null
Copy-Item $license installable\OFL.txt -Force

# 1. Folder build for the installer
$folder = "$out\setup-build"
if (Test-Path $folder) { Remove-Item $folder -Recurse -Force }
dotnet publish src\FreeGameLauncher.App -c Release -r win-x64 --self-contained -p:DebugType=none -o $folder
if ($LASTEXITCODE -ne 0) { throw "dotnet publish (folder) failed ($LASTEXITCODE)" }
Set-MissingSignature $folder

# 2. Portable single exe. Its SQLite library unpacks to a temp folder at start and cannot be signed by us,
#    so the installer is the download to recommend.
$publish = "$out\publish"
if (Test-Path $publish) { Remove-Item $publish -Recurse -Force }
dotnet publish src\FreeGameLauncher.App -c Release -r win-x64 --self-contained `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none
if ($LASTEXITCODE -ne 0) { throw "dotnet publish (single file) failed ($LASTEXITCODE)" }
$exe = "installable\FreeGameLauncher-Portable-$version.exe"
Copy-Item "$publish\FreeGameLauncher.exe" $exe -Force
Set-FileSignature @($exe)
Write-Host "Portable: $exe ($([math]::Round((Get-Item $exe).Length / 1MB)) MB)"

# 3. Installer
$iscc = Find-Tool 'ISCC.exe' @("$env:LOCALAPPDATA\Programs\Inno Setup 6", "${env:ProgramFiles(x86)}\Inno Setup 6", "$env:ProgramFiles\Inno Setup 6")
if (-not $iscc) {
    Write-Warning 'Inno Setup 6 not found, so no installer was made. Get it from https://jrsoftware.org/isdl.php and run this again.'
    return
}
$isccArgs = @('/Q', "/DAppVersion=$version", "/DAppDir=$((Resolve-Path $folder).Path)", "/DLicense=$((Resolve-Path $license).Path)")
# Inno Setup signs the setup and the uninstaller itself; $f is the file it hands over, $q a quote
# (literal quotes do not survive being passed to ISCC by Windows PowerShell).
if ($sign) {
    $quoted = ($signArgs | ForEach-Object { if ($_ -match '\s') { '$q' + $_ + '$q' } else { $_ } }) -join ' '
    $isccArgs += @('/DSign', ('/Sfgl=$q' + $signtool + '$q ' + $quoted + ' $f'))
}
& $iscc @isccArgs setup-script\FreeGameLauncher.iss
if ($LASTEXITCODE -ne 0) { throw "Inno Setup failed ($LASTEXITCODE)" }
$setup = "installable\FreeGameLauncher-Setup-$version.exe"
Write-Host "Installer: $setup ($([math]::Round((Get-Item $setup).Length / 1MB)) MB)"
if (-not $sign) { Write-Host 'Not signed: no certificate was given (see the top of this script).' }
