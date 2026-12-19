$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$dist = Join-Path $root "dist"
$pub  = Join-Path $dist "publish"
$zip  = Join-Path $dist "payload.zip"

Write-Host "1/3 Publishing CinderCode (Release win-x64)..."
if (Test-Path $pub) { Remove-Item $pub -Recurse -Force }
dotnet publish (Join-Path $root "CinderCode\CinderCode.csproj") `
    -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:DebugType=None -p:DebugSymbols=false `
    -o $pub

Write-Host "2/3 Creating compressed payload.zip..."
if (Test-Path $zip) { Remove-Item $zip -Force }
Add-Type -AssemblyName System.IO.Compression.FileSystem
$exeOnly = Join-Path $dist "payload_staging"
if (Test-Path $exeOnly) { Remove-Item $exeOnly -Recurse -Force }
New-Item -ItemType Directory -Path $exeOnly | Out-Null
Get-ChildItem $pub -File | Where-Object { $_.Extension -ne ".pdb" } | Copy-Item -Destination $exeOnly
[System.IO.Compression.ZipFile]::CreateFromDirectory($exeOnly, $zip, [System.IO.Compression.CompressionLevel]::Optimal, $false)
Remove-Item $exeOnly -Recurse -Force

Write-Host "3/3 Building CinderCodeSetup.exe..."
$outDir = Join-Path $dist "installer"
if (Test-Path $outDir) { Remove-Item $outDir -Recurse -Force }
dotnet publish (Join-Path $root "Installer\CinderCodeInstaller.csproj") `
    -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:DebugType=None -p:DebugSymbols=false `
    -o $outDir

$setupExe = Join-Path $dist "CinderCodeSetup.exe"
Move-Item (Join-Path $outDir "CinderCodeSetup.exe") $setupExe -Force
Remove-Item $outDir -Recurse -Force

Get-Item $setupExe | Select-Object FullName, @{N="SizeMB";E={[math]::Round($_.Length / 1MB, 1)}}
