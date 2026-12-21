$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
./bootstrap.ps1
$stage = Join-Path 'artifacts' ([guid]::NewGuid().ToString('N'))
$publish = Join-Path $stage 'publish'
$package = Join-Path $stage 'SonoLyrics'
$notices = Join-Path $package 'notices'
New-Item $notices -ItemType Directory -Force | Out-Null
dotnet publish Desktop -c Release --no-restore --no-self-contained -p:DebugType=None -p:DebugSymbols=false "-p:PathMap=$PSScriptRoot=/_/" -o $publish
if ($LASTEXITCODE) { throw 'Publish failed' }

# Only ship runtime binaries, compiled resources, application metadata and explicit notices.
Get-ChildItem $publish -File | Where-Object {
    $_.Extension -in '.dll','.xbf','.pri' -or
    $_.Name -in 'SonoLyrics.exe','SonoLyrics.ico','SonoLyrics.runtimeconfig.json','SonoLyrics.deps.json'
} | Copy-Item -Destination $package
foreach ($required in 'SonoLyrics.exe','SonoLyrics.ico','SonoLyrics.dll','App.xbf','MainWindow.xbf','SonoLyrics.pri',
    'SonoLyrics.runtimeconfig.json','SonoLyrics.deps.json','Core.dll','SonosAdapter.dll') {
    if (!(Test-Path (Join-Path $package $required))) { throw "Missing $required" }
}
Copy-Item '快速开始.md','THIRD-PARTY.md' $package
Copy-Item 'notices/Lyricify-Apache-2.0.txt' $notices
Copy-Item vendor/openphonos/LICENSE (Join-Path $notices 'OpenPhonos-MIT.txt')
$mit = Get-Content vendor/openphonos/LICENSE -Raw
$mit.Replace('Copyright (c) 2024 Andy Pennell','Copyright © 2000-2022 SharpZipLib Contributors') |
    Set-Content (Join-Path $notices 'SharpZipLib-MIT.txt')
$assets = Get-Content Desktop/obj/project.assets.json -Raw | ConvertFrom-Json
foreach ($lib in $assets.libraries.PSObject.Properties) {
    if ($lib.Value.type -ne 'package') { continue }
    $dir = $assets.packageFolders.PSObject.Properties.Name |
        ForEach-Object { Join-Path $_ $lib.Value.path } |
        Where-Object { Test-Path $_ } | Select-Object -First 1
    if (!$dir) { throw "NuGet cache missing $($lib.Name)" }
    $prefix = $lib.Name.Replace('/','-')
    Get-ChildItem $dir -File | Where-Object {
        $_.Name -match '^(LICENSE|NOTICE|Third[-]?Party[-]?Notices)(\.(md|txt))?$' -or
        ($prefix -like 'Lyricify.Lyrics.Helper-*' -and $_.Name -eq 'README.md')
    } | ForEach-Object {
        Copy-Item $_.FullName (Join-Path $notices "$prefix-$($_.Name)")
    }
}
$zip = Join-Path $PSScriptRoot 'artifacts/SonoLyrics-win-x64-preview.zip'
Compress-Archive -Path $package -DestinationPath $zip -Force
$check = Join-Path $stage 'unpacked'
Expand-Archive -Path $zip -DestinationPath $check
foreach ($file in Get-ChildItem $package -File -Recurse) {
    $relative = [IO.Path]::GetRelativePath((Resolve-Path $package).Path, $file.FullName)
    $copy = Join-Path $check "SonoLyrics/$relative"
    if ((Get-FileHash $file.FullName).Hash -ne (Get-FileHash $copy).Hash) { throw "Mismatch $relative" }
}
Write-Output "Verified $zip"
Write-Output "Extracted to $check"

