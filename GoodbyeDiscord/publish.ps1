# Builds the Goodbye Discord release package.
$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot 'GoodbyeDiscord.csproj'
$version = ([xml](Get-Content $project)).SelectSingleNode('//Version').InnerText
$out = Join-Path $PSScriptRoot 'publish'
$files = Join-Path $out "GoodbyeDiscord-v$version-win-x64"
$zip = "$files.zip"

foreach ($old in $files, $zip) { if (Test-Path $old) { Remove-Item $old -Recurse -Force } }

dotnet publish $project -c Release -r win-x64 --self-contained true -o $files `
    -p:PublishSingleFile=true -p:PublishReadyToRun=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none
if ($LASTEXITCODE -ne 0) { throw 'Publish failed.' }

Compress-Archive -Path (Join-Path $files '*') -DestinationPath $zip -Force
Write-Host "`nFolder : $files"
Write-Host "EXE    : $(Join-Path $files 'GoodbyeDiscord.exe')"
Write-Host "Package: $zip"
