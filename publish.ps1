# Builds one self-contained exe and puts it in installable\FreeGameLauncher-<version>.exe.
# The version comes from <Version> in Directory.Build.props.
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

$version = ([xml](Get-Content Directory.Build.props)).Project.PropertyGroup.Version
if (-not $version) { throw 'No <Version> in Directory.Build.props' }

$publish = 'src\FreeGameLauncher.App\bin\Release\net10.0-windows\win-x64\publish'
if (Test-Path $publish) { Remove-Item $publish -Recurse -Force }

dotnet publish src\FreeGameLauncher.App -c Release -r win-x64 --self-contained `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed ($LASTEXITCODE)" }

New-Item -ItemType Directory -Force installable | Out-Null
$exe = "installable\FreeGameLauncher-$version.exe"
Copy-Item "$publish\FreeGameLauncher.exe" $exe -Force
# The Space Grotesk font licence must travel with the app.
Copy-Item src\FreeGameLauncher.App\Fonts\OFL.txt installable\OFL.txt -Force

Write-Host "Done: $exe ($([math]::Round((Get-Item $exe).Length / 1MB)) MB)"
