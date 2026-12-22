[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $PSScriptRoot
$version = ([xml](Get-Content src/ACEDive.csproj -Raw)).Project.PropertyGroup.Version
$manifest = Get-Content plugin/.acecode-plugin/plugin.json -Raw -Encoding utf8 | ConvertFrom-Json
$speechVersion = ([xml](Get-Content voice/ACEDive.Speech.csproj -Raw)).Project.PropertyGroup.Version
if ($speechVersion -ne $version) {throw 'Speech version mismatch'}
$serverVersion=([xml](Get-Content server/ACEDive.QwenServer.csproj -Raw)).Project.PropertyGroup.Version
if ($serverVersion -ne $version) {throw 'Service version mismatch'}
if ($manifest.version -ne $version -or $manifest.name -ne 'acedive') {throw 'Manifest mismatch'}
$dest = Join-Path $PSScriptRoot '.artifacts' ([Guid]::NewGuid().ToString('N'))
$module = Join-Path $dest 'acedive'
$null = New-Item -ItemType Directory -Path $module -Force
$null = New-Item -ItemType Directory -Path dist -Force
Get-ChildItem plugin -Force | Copy-Item -Destination $module -Recurse
Copy-Item art/ACEDive.png -Destination "$module/icon.png"
Copy-Item README.md, CHANGELOG.md, LICENSE -Destination $module
$null = New-Item -ItemType Directory -Path "$module/docs" -Force
Copy-Item docs/live-guide.png, docs/live-annotations.png -Destination "$module/docs"
dotnet publish src/ACEDive.csproj -c Release --nologo -m:1 -p:UseSharedCompilation=false -p:DebugType=None -o "$module/bin"
if ($LASTEXITCODE -ne 0) {throw 'Publish failed'}
if ((Get-Item -LiteralPath "$module/bin/ACEDive.exe").VersionInfo.ProductVersion -notlike "$version*") {throw 'Binary mismatch'}
dotnet publish server/ACEDive.QwenServer.csproj -c Release --nologo -m:1 -p:UseSharedCompilation=false -p:DebugType=None -p:IsTransformWebConfigDisabled=true -o "$module/bin"
if ($LASTEXITCODE -ne 0) {throw 'Qwen service publish failed'}
Add-Type -AssemblyName System.IO.Compression.FileSystem
$archive = Join-Path $PSScriptRoot "dist/ACEDive-$version-win-x64.zip"
[IO.Compression.ZipFile]::CreateFromDirectory($module,"$dest/acedive.zip")
Copy-Item -LiteralPath "$dest/acedive.zip" -Destination $archive -Force
Get-FileHash -Algorithm SHA256 -LiteralPath $archive | Format-List Path,Hash
Write-Output "Plugin: $module"
