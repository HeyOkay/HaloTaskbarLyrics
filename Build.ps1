[CmdletBinding()]
param(
    [string]$Destination = (Join-Path $PSScriptRoot 'publish'),
    [switch]$UseEnvironmentalTools,
    [switch]$NoRestore
)
$ErrorActionPreference = 'Stop'
$Destination = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Destination)
if ((Test-Path -LiteralPath $Destination) -and (Get-ChildItem -LiteralPath $Destination -Force)) {
    throw 'Choose an empty output folder.'
}
$project = Join-Path $PSScriptRoot 'native/HaloTaskbarLyrics.csproj'
$options = @('-p:NativeLyricsBuild=true','-p:Platform=x64')
if ($UseEnvironmentalTools) {
    $options += @('-p:IlcUseEnvironmentalTools=true','-p:CsWinRTUseEnvironmentalTools=true')
}
if ($NoRestore) { $options += '--no-restore' }
dotnet publish $project -c Release --disable-build-servers -o $Destination @options
if ($LASTEXITCODE) { throw 'Native AOT publish failed.' }

foreach ($name in 'licenses','THIRD-PARTY-NOTICES.md','LICENSE','LICENSE-EXCEPTION.txt','chrome','com.heyokay.halotaskbarlyrics.json') {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot $name) -Destination $Destination -Recurse
}
foreach ($name in 'HaloTaskbarLyrics.exe','libSkiaSharp.dll','libHarfBuzzSharp.dll',
    'chrome/manifest.json','chrome/page.js','chrome/content.js','chrome/background.js','chrome/popup.html','chrome/popup.js',
    'Microsoft.WindowsAppRuntime.dll','Microsoft.WindowsAppRuntime.Insights.Resource.dll',
    'HaloTaskbarLyrics.pri','HaloTaskbarLyrics.Settings.pri','HaloTaskbarLyrics.Settings/App.xbf',
    'Assets/GoogleSans/GoogleSans-400.ttf','Assets/GoogleSans/GoogleSans-700.ttf',
    'Assets/GoogleSans/OFL.txt','Assets/GoogleSans/TRADEMARKS.md',
    'Assets/app.ico','Assets/HeaderLogo.png','Assets/Fonts/Onest-Bold.ttf','Microsoft.UI.Xaml/Assets/NoiseAsset_256x256_PNG.png') {
    if (!(Test-Path -LiteralPath (Join-Path $Destination $name))) { throw "Missing $name" }
}
$extra = Get-ChildItem -LiteralPath $Destination -File -Recurse | Where-Object {
    ($_.Extension -eq '.exe' -and $_.FullName -ne (Join-Path $Destination 'HaloTaskbarLyrics.exe')) -or
    $_.Name -match '^(coreclr|clrjit|hostfxr|PresentationFramework|wpfgfx.*|HaloTaskbarLyrics)[.]dll$|[.]pdb$|^portable[.]flag$'
}
if ($extra) { throw "Unexpected runtime files $($extra.Name)" }
Get-FileHash -LiteralPath "$Destination/HaloTaskbarLyrics.exe"
