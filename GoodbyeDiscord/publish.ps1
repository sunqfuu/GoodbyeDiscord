# Builds the Goodbye Discord release package.
$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot 'GoodbyeDiscord.csproj'
$version = ([xml](Get-Content $project)).SelectSingleNode('//Version').InnerText
$out = Join-Path $PSScriptRoot 'publish'
$files = Join-Path $out "GoodbyeDiscord-v$version-win-x64"
$portableZip = Join-Path $out "GoodbyeDiscord-v$version-Portable-win-x64.zip"
$setupExe = Join-Path $out "GoodbyeDiscord-v$version-Setup-win-x64.exe"
$legacyZip = "$files.zip"

foreach ($old in $files, $portableZip, $legacyZip, $setupExe) { if (Test-Path $old) { Remove-Item $old -Recurse -Force } }

dotnet publish $project -c Release -r win-x64 --self-contained true -o $files `
    -p:PublishSingleFile=true -p:PublishReadyToRun=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none
if ($LASTEXITCODE -ne 0) { throw 'Publish failed.' }

$certificateThumbprint = $env:GODBYEDISCORD_SIGN_CERT_THUMBPRINT
if (-not [string]::IsNullOrWhiteSpace($certificateThumbprint)) {
    $signtool = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin" -Filter signtool.exe -Recurse -ErrorAction SilentlyContinue |
        Sort-Object FullName -Descending | Select-Object -First 1
    if ($null -eq $signtool) { throw 'Authenticode signing requested but signtool.exe was not found.' }
    & $signtool.FullName sign /fd SHA256 /sha1 $certificateThumbprint /tr 'http://timestamp.digicert.com' /td SHA256 (Join-Path $files 'GoodbyeDiscord.exe')
    if ($LASTEXITCODE -ne 0) { throw 'Authenticode signing failed.' }
}

Compress-Archive -Path (Join-Path $files '*') -DestinationPath $portableZip -Force

$iscc = Get-ChildItem 'C:\Users\sagir\AppData\Local\Programs\Inno Setup 6','C:\Program Files (x86)\Inno Setup 6','C:\Program Files\Inno Setup 6' -Filter ISCC.exe -ErrorAction SilentlyContinue |
    Select-Object -First 1 -ExpandProperty FullName
if (-not $iscc) { throw 'Inno Setup compiler (ISCC.exe) was not found.' }

$env:GODBYEDISCORD_SOURCE_DIR = $PSScriptRoot
& $iscc "/DAppVersion=$version" "/DSourceDir=$PSScriptRoot" (Join-Path $PSScriptRoot 'GoodbyeDiscord.iss')
if ($LASTEXITCODE -ne 0) { throw 'Setup build failed.' }

if (-not [string]::IsNullOrWhiteSpace($certificateThumbprint)) {
    $signtool = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin" -Filter signtool.exe -Recurse -ErrorAction SilentlyContinue |
        Sort-Object FullName -Descending | Select-Object -First 1
    if ($null -eq $signtool) { throw 'Authenticode signing requested but signtool.exe was not found.' }
    & $signtool.FullName sign /fd SHA256 /sha1 $certificateThumbprint /tr 'http://timestamp.digicert.com' /td SHA256 $setupExe
    if ($LASTEXITCODE -ne 0) { throw 'Setup signing failed.' }
}

$checksumLines = foreach ($package in $portableZip, $setupExe) {
    $sha = Get-FileHash $package -Algorithm SHA256
    "$($sha.Hash.ToLowerInvariant())  $([IO.Path]::GetFileName($package))"
}
$checksumFile = Join-Path $out 'SHA256SUMS.txt'
[IO.File]::WriteAllText($checksumFile, ($checksumLines -join "`r`n") + "`r`n")

Write-Host "`nFolder : $files"
Write-Host "EXE    : $(Join-Path $files 'GoodbyeDiscord.exe')"
Write-Host "Portable: $portableZip"
Write-Host "Setup   : $setupExe"
