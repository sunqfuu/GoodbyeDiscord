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

$certificateThumbprint = $env:GODBYEDISCORD_SIGN_CERT_THUMBPRINT
if (-not [string]::IsNullOrWhiteSpace($certificateThumbprint)) {
    $signtool = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin" -Filter signtool.exe -Recurse -ErrorAction SilentlyContinue |
        Sort-Object FullName -Descending | Select-Object -First 1
    if ($null -eq $signtool) { throw 'Authenticode signing requested but signtool.exe was not found.' }
    & $signtool.FullName sign /fd SHA256 /sha1 $certificateThumbprint /tr 'http://timestamp.digicert.com' /td SHA256 (Join-Path $files 'GoodbyeDiscord.exe')
    if ($LASTEXITCODE -ne 0) { throw 'Authenticode signing failed.' }
}

Compress-Archive -Path (Join-Path $files '*') -DestinationPath $zip -Force
$sha = Get-FileHash $zip -Algorithm SHA256
[IO.File]::WriteAllText("$zip.sha256", "$($sha.Hash.ToLowerInvariant())  $([IO.Path]::GetFileName($zip))`r`n")

Write-Host "`nFolder : $files"
Write-Host "EXE    : $(Join-Path $files 'GoodbyeDiscord.exe')"
Write-Host "Package: $zip"
