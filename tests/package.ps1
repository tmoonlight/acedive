[CmdletBinding()]
param(
  [string]$Acecode,
  [switch]$ShowDraft
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$version = ([xml](Get-Content "$root/Directory.Build.props" -Raw)).Project.PropertyGroup.Version
$zip = Join-Path $root "dist/ACEDive-$version-win.zip"
$testHome = Join-Path $root ".artifacts/package-$([Guid]::NewGuid().ToString('N'))"
$stage = Join-Path $testHome 'unpacked'
$profileRoot = (New-Item -ItemType Directory -Path (Join-Path $testHome 'profile') -Force).FullName
[IO.Compression.ZipFile]::ExtractToDirectory($zip,$stage)
foreach ($file in @('LICENSE', 'README.md', 'CHANGELOG.md', 'docs/live-guide.png', 'docs/live-annotations.png')) {
    if (!(Test-Path -LiteralPath (Join-Path $stage $file) -PathType Leaf)) { throw "Missing package file: $file" }
}
$manifest = Get-Content "$stage/.acecode-plugin/plugin.json" -Raw -Encoding utf8 | ConvertFrom-Json
$mcp = (Get-Content "$stage/.mcp.json" -Raw -Encoding utf8 | ConvertFrom-Json).mcpServers.desktop
if ($manifest.userConfig.model.default -ne 'gpt-6.1-terra') { throw 'Unexpected ACEDive default model' }
# .NET Framework 4.5 programs: the settings next to each one pick the runtime.
$expected = 'ACEDive.Core.dll','ACEDive.exe','ACEDive.exe.config','ACEDive.QwenServer.exe','ACEDive.QwenServer.exe.config',
    'ACEDive.Speech.exe','ACEDive.Speech.exe.config','qwen_worker.py'
$actual = @(Get-ChildItem -LiteralPath "$stage/bin" -Recurse -File | ForEach-Object Name | Sort-Object)
if (Compare-Object $expected $actual) { throw "Unexpected files in bin: $actual" }
foreach ($name in 'ACEDive','ACEDive.Speech','ACEDive.QwenServer') {
    $config = [xml](Get-Content -LiteralPath "$stage/bin/$name.exe.config" -Raw)
    if ($config.configuration.startup.supportedRuntime.sku -ne '.NETFramework,Version=v4.5') { throw "Wrong runtime for $name" }
}
if (!(Test-Path -LiteralPath "$stage/bin/qwen_worker.py")) { throw 'Missing local Qwen worker' }
if ((Get-Item -LiteralPath "$stage/bin/ACEDive.Speech.exe").VersionInfo.ProductVersion -notlike "$version*") {
    throw 'Mismatched speech executable'
}
if (Get-ChildItem -LiteralPath $stage -Recurse -Force -File -Include 'api-key.txt','config.json','*.bin','*.wav','*.safetensors','*.pyd') {
    throw 'Unexpected local speech asset in ZIP'
}
if ($manifest.userConfig.instructions.default -ne '') {throw 'Unexpected default instructions'}
if ($manifest.displayName -ne 'ACEDive' -or !$manifest.userConfig.apiKey.sensitive -or
    $manifest.version -ne $version -or $manifest.name -ne 'acedive') { throw 'Invalid manifest' }
$speechAction = @($manifest.settingsActions | Where-Object {$_.id -eq 'speech'})
if ($speechAction.Count -ne 1 -or $speechAction[0].args[0] -ne '--speech-settings' -or $speechAction[0].title -ne '语音设置') {
    throw 'Missing speech settings action'
}
foreach ($action in $manifest.settingsActions) {
    if (!(Test-Path -LiteralPath (Join-Path $stage $action.commandWindows))) { throw 'Missing command' }
}
if ($Acecode) {
    $originalProfile = $env:USERPROFILE
    try {
        $env:USERPROFILE = $profileRoot
        $serverList = & $Acecode -p --plugin-dir $stage --list-mcp
        if ($LASTEXITCODE -ne 0 -or !($serverList -match 'acedive:desktop')) { throw 'MCP discovery failed' }
        Write-Output 'OK host discovery'
    } finally { $env:USERPROFILE = $originalProfile }
}
$start = [Diagnostics.ProcessStartInfo]::new()
$start.FileName = $mcp.command.Replace('$'+'{ACECODE_PLUGIN_ROOT}', $stage)
$start.ArgumentList.Add($mcp.args[0])
$start.WorkingDirectory = $stage
$start.UseShellExecute = $false
$start.RedirectStandardInput = $true
$start.RedirectStandardOutput = $true
$start.StandardInputEncoding = [Text.UTF8Encoding]::new($false)
$start.StandardOutputEncoding = [Text.UTF8Encoding]::new($false)
$start.CreateNoWindow = $true
# Never touch the login and settings of the person running this test.
$null = New-Item -ItemType Directory -Path "$profileRoot/AppData/Local" -Force
$start.Environment['USERPROFILE'] = $profileRoot
$start.Environment['LOCALAPPDATA'] = "$profileRoot/AppData/Local"
$start.Environment['ACECODE_PLUGIN_DATA'] = "$profileRoot/.acecode/plugins/data/acedive"
$start.Environment['ACECODE_PLUGIN_OPTION_ENDPOINT'] = 'https://desktop.invalid/v1'
$start.Environment['ACECODE_PLUGIN_OPTION_APIKEY'] = 'not-to-be-returned'
$child = [Diagnostics.Process]::Start($start)
try {
    $script:serial = 0
    function Invoke-DiveTestRequest([string]$Method, [hashtable]$Values) {
        $script:serial++
        $json = @{ jsonrpc='2.0';id=$script:serial;method=$Method;params=$Values } | ConvertTo-Json -Compress -Depth 8
        $child.StandardInput.WriteLine($json)
        $pending = $child.StandardOutput.ReadLineAsync()
        if (!$pending.Wait(6000) -or !$pending.Result) { throw "No reply for $Method" }
        if ($pending.Result.Contains('not-to-be-returned')) { throw 'Secret leak' }
        $body = $pending.Result | ConvertFrom-Json
        if ($body.id -ne $script:serial -or $null -ne $body.error) { throw "Unexpected reply to $Method" }
        $body.result
    }
    $hello = Invoke-DiveTestRequest initialize @{ protocolVersion = '2025-03-26'; capabilities = @{} }
    if ($hello.serverInfo.version -ne $version) { throw 'MCP server version mismatch' }
    $child.StandardInput.WriteLine('{"jsonrpc":"2.0","method":"notifications/initialized"}')
    $discovery = Invoke-DiveTestRequest 'tools/list' @{}
    if (($discovery.tools.name -join ',') -ne 'start,status,stop') { throw 'Wrong tools' }
    $bad = Invoke-DiveTestRequest 'tools/call' @{name='start';arguments=@{goal='hello';endpoint='http://bad.invalid'}}
    if (!$bad.isError) { throw 'Must reject endpoint from model' }
    $state = Invoke-DiveTestRequest 'tools/call' @{name='status';arguments=@{}}
    if (($state.content[0].text | ConvertFrom-Json).state -ne 'idle') { throw 'Not idle' }
    if ($ShowDraft) {
        $draft = Invoke-DiveTestRequest 'tools/call' @{name='start';arguments=@{goal='帮我找到导出按钮'}}
        if (($draft.content[0].text | ConvertFrom-Json).state -ne 'draft') { throw 'Draft did not open' }
        $state = Invoke-DiveTestRequest 'tools/call' @{name='status';arguments=@{}}
        if (($state.content[0].text | ConvertFrom-Json).steps -ne 0) { throw 'Unconfirmed model request' }
    }
    $stop = Invoke-DiveTestRequest 'tools/call' @{name='stop';arguments=@{}}
    if (($stop.content[0].text | ConvertFrom-Json).state -ne 'stopped') { throw 'Stop failed' }
    $child.StandardInput.Close()
    if (!$child.WaitForExit(5000) -or $child.ExitCode -ne 0) { throw 'MCP did not shut down gracefully' }
    Write-Output "OK package $version, MCP, draft=$ShowDraft, EOF"
} finally {
    if (!$child.HasExited) { $child.Kill() }
    $child.Dispose()
}
