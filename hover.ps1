#Requires -Version 7
param(
    [ValidateSet('Enable','Disable','Status')][string]$Action='Status',
    [string]$PluginDir
)
$ErrorActionPreference='Stop'
$root=Join-Path $env:LOCALAPPDATA 'CodexTokenLedger'
$exe=Join-Path $root 'CodexLedgerHover.exe'
$linkPath=Join-Path ([Environment]::GetFolderPath('Startup')) 'Codex 用量悬浮提示.lnk'
function Get-LedgerHover {
    Get-Process -Name CodexLedgerHover -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe }
}
function Stop-LedgerHover {
    foreach($p in Get-LedgerHover) {
        $p.Kill()
        if(-not $p.WaitForExit(5000)){ throw '悬浮提示尚未退出' }
    }
}
if ($Action -eq 'Disable') {
    if (Test-Path -LiteralPath $linkPath) { Remove-Item -LiteralPath $linkPath }
    Stop-LedgerHover
} elseif ($Action -eq 'Enable') {
    if (!$PluginDir) {
        $PluginDir=Split-Path -Parent (Get-Content -Raw -LiteralPath "$root\hover-path.txt").Trim()
    }
    $script=(Resolve-Path -LiteralPath "$PluginDir\hover.py").Path
    $framework=Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319'
    $build=Join-Path $root 'CodexLedgerHover.build.exe'
    & "$framework\csc.exe" /nologo /target:winexe /optimize+ /codepage:65001 "/out:$build" "/r:$framework\WPF\UIAutomationClient.dll" "/r:$framework\WPF\UIAutomationTypes.dll" "/r:$framework\WPF\WindowsBase.dll" /r:System.Web.Extensions.dll "$PluginDir\Hover.cs"
    if($LASTEXITCODE){ throw '编译悬浮提示失败' }
    $test=Start-Process -FilePath $build -WindowStyle Hidden -ArgumentList '--test' -Wait -PassThru
    if ($test.ExitCode) { throw '侧栏匹配测试失败' }
    Stop-LedgerHover
    Copy-Item -LiteralPath $build -Destination $exe -Force
    Remove-Item -LiteralPath $build
    Set-Content -LiteralPath "$root\hover-path.txt" -Value $script -Encoding utf8NoBOM
    $shortcut=(New-Object -ComObject WScript.Shell).CreateShortcut($linkPath)
    $shortcut.TargetPath=$exe
    $shortcut.WorkingDirectory=$root
    $shortcut.Description='在 Codex 侧栏悬停查看用量与预估费用'
    $shortcut.Save()
    $process=Start-Process -FilePath $exe -WindowStyle Hidden -PassThru
    if ($process.WaitForExit(500)) { throw '未能启动悬浮提示' }
    return
}
[pscustomobject]@{ Autostart=(Test-Path -LiteralPath $linkPath); ProcessId=(Get-LedgerHover).Id }
