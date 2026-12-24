$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
$version = ([xml](Get-Content -Raw Directory.Build.props)).Project.PropertyGroup.Version
if ($version -cnotmatch '^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)(-[0-9A-Za-z]+([.-][0-9A-Za-z]+)*)?$') {
    throw "Invalid release version: $version"
}
if ($env:GITHUB_REF_TYPE -eq 'tag' -and $env:GITHUB_REF_NAME -cne "v$version") {
    throw "Tag $env:GITHUB_REF_NAME does not match v$version"
}
./bootstrap.ps1
$stage = Join-Path 'artifacts' ([guid]::NewGuid().ToString('N'))
$publish = Join-Path $stage 'publish'
$package = Join-Path $stage 'SonoLyrics'
$notices = Join-Path $package 'notices'
New-Item $notices -ItemType Directory -Force | Out-Null
dotnet publish Desktop -c Release --no-restore --no-self-contained -p:DebugType=None -p:DebugSymbols=false "-p:PathMap=$PSScriptRoot=/_/" -o $publish
if ($LASTEXITCODE) { throw 'Publish failed' }
foreach ($binary in 'SonoLyrics.exe', 'SonoLyrics.dll', 'Core.dll') {
    $info = (Get-Item (Join-Path $publish $binary)).VersionInfo
    if ($info.ProductVersion.Split('+')[0] -cne $version) { throw "Version mismatch in $binary" }
}
if ((Get-Item (Join-Path $publish 'ChineseConverter.dll')).VersionInfo.ProductName -ne 'SonoLyrics Windows conversion adapter') {
    throw 'Unexpected ChineseConverter.dll in publish output'
}

# Only ship runtime binaries, compiled resources, application metadata and explicit notices.
Get-ChildItem $publish -File | Where-Object {
    $_.Extension -in '.dll','.xbf','.pri' -or
    $_.Name -in 'SonoLyrics.exe','SonoLyrics.ico','SonoLyrics.svg','SonoLyrics.runtimeconfig.json','SonoLyrics.deps.json'
} | Copy-Item -Destination $package
# ResourceManager probes a culture subdirectory for each translated satellite assembly.
foreach ($resource in Get-ChildItem 'Desktop/Resources/Strings.*.resx' -File) {
    $culture = $resource.BaseName.Substring('Strings.'.Length)
    $satellite = Join-Path $publish "$culture/SonoLyrics.resources.dll"
    $destination = New-Item -ItemType Directory -Path (Join-Path $package $culture) -Force
    Copy-Item -LiteralPath $satellite -Destination $destination.FullName
}
foreach ($required in 'SonoLyrics.exe','SonoLyrics.ico','SonoLyrics.svg','SonoLyrics.dll','App.xbf','MainWindow.xbf','StripSettingsWindow.xbf','SonoLyrics.pri',
    'SonoLyrics.runtimeconfig.json','SonoLyrics.deps.json','Core.dll','SonosAdapter.dll') {
    if (!(Test-Path (Join-Path $package $required))) { throw "Missing $required" }
}
Copy-Item '快速开始.md','THIRD-PARTY.md' $package
Copy-Item 'notices/Lyricify-Apache-2.0.txt' $notices
Copy-Item vendor/openphonos/LICENSE (Join-Path $notices 'OpenPhonos-MIT.txt')
$mit = Get-Content vendor/openphonos/LICENSE -Raw
$mit.Replace('Copyright (c) 2024 Andy Pennell','Copyright (c) Amer Koleci and Contributors') |
    Set-Content (Join-Path $notices 'Vortice-MIT.txt')
$mit.Replace('Copyright (c) 2024 Andy Pennell','Copyright (c) 2010-2017 Alexandre Mutel, 2017-2023 Jeremy Koritzinsky, 2023-2024 Amer Koleci') |
    Set-Content (Join-Path $notices 'SharpGen-MIT.txt')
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
$zip = Join-Path $PSScriptRoot "artifacts/SonoLyrics-$version-win-x64.zip"
Compress-Archive -Path $package -DestinationPath $zip -Force
$check = Join-Path $stage 'unpacked'
Expand-Archive -Path $zip -DestinationPath $check
foreach ($file in Get-ChildItem $package -File -Recurse) {
    $relative = [IO.Path]::GetRelativePath((Resolve-Path $package).Path, $file.FullName)
    $copy = Join-Path $check "SonoLyrics/$relative"
    if ((Get-FileHash $file.FullName).Hash -ne (Get-FileHash $copy).Hash) { throw "Mismatch $relative" }
}
Write-Output "Verified $zip"
if ($env:GITHUB_OUTPUT) { "zip=artifacts/SonoLyrics-$version-win-x64.zip" >> $env:GITHUB_OUTPUT }
Write-Output "Extracted to $check"

