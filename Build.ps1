[CmdletBinding()]
param([string]$Destination = (Join-Path $PSScriptRoot 'publish'))
$ErrorActionPreference = 'Stop'
$Destination = [IO.Path]::GetFullPath($Destination)
if (Test-Path -LiteralPath $Destination) {
    if (Get-ChildItem -LiteralPath $Destination -Force) { throw 'Choose an empty output folder.' }
}
$null = New-Item -ItemType Directory -Force -Path $Destination
$hostFolder = Join-Path $PSScriptRoot 'src/bin/host-publish'
dotnet publish "$PSScriptRoot/src/HaloTaskbarLyrics.csproj" -c Release -o $hostFolder
if ($LASTEXITCODE) { throw 'Overlay publish failed.' }
foreach ($name in 'HaloTaskbarLyrics.exe','libSkiaSharp.dll','libHarfBuzzSharp.dll','Microsoft.UI.Xaml') {
    Copy-Item -LiteralPath (Join-Path $hostFolder $name) -Destination $Destination -Recurse
}
dotnet publish "$PSScriptRoot/ui/HaloTaskbarLyrics.Settings.csproj" -c Release -o "$Destination/Settings"
if ($LASTEXITCODE) { throw 'WinUI publish failed.' }
foreach ($name in 'licenses','THIRD-PARTY-NOTICES.md','LICENSE') {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot $name) -Destination $Destination -Recurse
}
foreach ($name in 'Settings/HaloTaskbarLyrics.Settings.exe','Settings/HaloTaskbarLyrics.Settings.pri',
    'Settings/App.xbf','Microsoft.UI.Xaml/Assets/NoiseAsset_256x256_PNG.png') {
    if (!(Test-Path -LiteralPath (Join-Path $Destination $name))) { throw "Missing $name" }
}
Get-FileHash -LiteralPath "$Destination/HaloTaskbarLyrics.exe"
