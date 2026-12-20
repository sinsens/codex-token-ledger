#Requires -Version 7
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$root = Join-Path $env:LOCALAPPDATA 'CodexTokenLedger'
$runtime = Join-Path $root 'runtime'
$python = Join-Path $runtime 'Scripts\python.exe'
if (-not (Test-Path -LiteralPath $python)) {
    uv venv --python 3.12 $runtime
}
uv pip install --python $python --only-binary :all: 'zstandard==0.25.0'
$added = codex plugin marketplace add $PSScriptRoot --json | ConvertFrom-Json
if ($added.marketplaceName -ne 'lumin-local' -or
    [IO.Path]::GetFullPath($added.installedRoot).Replace('\\?\','') -ne [IO.Path]::GetFullPath($PSScriptRoot).Replace('\\?\','')) {
    throw '请检查 lumin-local 的市场路径'
}
$plugin = codex plugin add token-ledger@lumin-local --json | ConvertFrom-Json
$ledger = Join-Path $plugin.installedPath 'ledger.py'
$status = (codex plugin list -m lumin-local --json | ConvertFrom-Json).installed |
    Where-Object pluginId -EQ 'token-ledger@lumin-local'
if (-not ($status.installed -and $status.enabled -and (Test-Path -LiteralPath $ledger))) {
    throw '未能确认插件处于启用状态'
}
$programs = [Environment]::GetFolderPath('Programs')
# The marketplace can prune its versioned cache while a login shortcut still points there.
$app=Join-Path $root 'app'
New-Item -ItemType Directory -Force -Path $app | Out-Null
foreach ($name in 'dashboard.py','indexer.py','ledger.py','hover.py','Hover.cs','web') {
    Copy-Item -LiteralPath (Join-Path $plugin.installedPath $name) -Destination $app -Recurse -Force
}
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'hover.ps1') -Destination $root -Force
$ledger=Join-Path $app 'ledger.py'
$shortcutPath = Join-Path $programs 'Codex 用量账本.lnk'
$shell = New-Object -ComObject WScript.Shell
$link = $shell.CreateShortcut($shortcutPath)
$link.TargetPath = Join-Path $runtime 'Scripts\pythonw.exe'
$link.Arguments = '-B "' + $ledger + '" --open'
$link.WorkingDirectory = $app
$link.Description = '查询 Codex 项目和会话的 Token 用量与预估费用'
$link.IconLocation = (Join-Path $env:WINDIR 'System32\imageres.dll') + ',14'
$link.Save()
$report = & $python -B $ledger --limit 0 | ConvertFrom-Json
$hover=& (Join-Path $root 'hover.ps1') -Action Install -PluginDir $app
[pscustomobject]@{
    Plugin = $status.pluginId
    Enabled = $status.enabled
    Hover = $hover
    Script = $ledger
    Shortcut = $shortcutPath
    Sessions = $report.session_count
    Projects = $report.group_count
    Sync = $report.sync
} | ConvertTo-Json -Depth 4
