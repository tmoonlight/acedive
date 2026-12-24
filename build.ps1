[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $PSScriptRoot
$version = ([xml](Get-Content Directory.Build.props -Raw)).Project.PropertyGroup.Version
$manifest = Get-Content plugin/.acecode-plugin/plugin.json -Raw -Encoding utf8 | ConvertFrom-Json
if ($manifest.version -ne $version -or $manifest.name -ne 'acedive') {throw 'Manifest mismatch'}
$dest = Join-Path $PSScriptRoot '.artifacts' ([Guid]::NewGuid().ToString('N'))
$module = Join-Path $dest 'acedive'
$null = New-Item -ItemType Directory -Path "$module/bin" -Force
$null = New-Item -ItemType Directory -Path dist -Force
Get-ChildItem plugin -Force | Copy-Item -Destination $module -Recurse
Copy-Item art/ACEDive.png -Destination "$module/icon.png"
Copy-Item README.md, CHANGELOG.md, LICENSE -Destination $module
$null = New-Item -ItemType Directory -Path "$module/docs" -Force
Copy-Item docs/live-guide.png, docs/live-annotations.png -Destination "$module/docs"
foreach ($project in 'src/ACEDive.csproj', 'voice/ACEDive.Speech.csproj', 'server/ACEDive.QwenServer.csproj') {
    dotnet build $project -c Release --nologo -v q -m:1 -p:UseSharedCompilation=false
    if ($LASTEXITCODE -ne 0) {throw "Build failed: $project"}
}
# Exactly the files that run. Old build output may lie next to them.
Copy-Item src/bin/Release/ACEDive.exe, src/bin/Release/ACEDive.exe.config, src/bin/Release/ACEDive.Core.dll,
    voice/bin/Release/ACEDive.Speech.exe, voice/bin/Release/ACEDive.Speech.exe.config, voice/qwen_worker.py,
    server/bin/Release/ACEDive.QwenServer.exe, server/bin/Release/ACEDive.QwenServer.exe.config -Destination "$module/bin"
foreach ($file in Get-ChildItem "$module/bin" -Include *.exe, *.dll -Recurse) {
    if ($file.VersionInfo.ProductVersion -notlike "$version*") {throw "Binary mismatch: $($file.Name)"}
}
Add-Type -AssemblyName System.IO.Compression.FileSystem
$archive = Join-Path $PSScriptRoot "dist/ACEDive-$version-win.zip"
[IO.Compression.ZipFile]::CreateFromDirectory($module,"$dest/acedive.zip")
Copy-Item -LiteralPath "$dest/acedive.zip" -Destination $archive -Force
Get-FileHash -Algorithm SHA256 -LiteralPath $archive | Format-List Path,Hash
Write-Output "Plugin: $module"
