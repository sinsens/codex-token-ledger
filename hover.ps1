#Requires -Version 7
param(
    [ValidateSet('Install','Enable','Disable','Status','Restart')][string]$Action='Status',
    [string]$PluginDir,
    [switch]$Json
)
$ErrorActionPreference='Stop'
$root=Join-Path $env:LOCALAPPDATA 'CodexTokenLedger'
$exe=Join-Path $root 'CodexLedgerHover.exe'
$off=Join-Path $root 'hover.disabled'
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
function Install-LedgerHover {
    $script=(Resolve-Path -LiteralPath "$PluginDir\hover.py").Path
    $framework=Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319'
    $build=Join-Path $root 'CodexLedgerHover.build.exe'
    & "$framework\csc.exe" /nologo /target:winexe /optimize+ /codepage:65001 "/out:$build" "/r:$framework\WPF\UIAutomationClient.dll" "/r:$framework\WPF\UIAutomationTypes.dll" "/r:$framework\WPF\WindowsBase.dll" /r:System.Web.Extensions.dll "$PluginDir\Hover.cs"
    if($LASTEXITCODE){ throw '编译悬浮提示失败' }
    $test=Start-Process -FilePath $build -WindowStyle Hidden -ArgumentList '--test' -Wait -PassThru
    if ($test.ExitCode) { throw '悬浮提示自检失败' }
    Stop-LedgerHover
    Copy-Item -LiteralPath $build -Destination $exe -Force
    Remove-Item -LiteralPath $build
    Set-Content -LiteralPath "$root\hover-path.txt" -Value $script -Encoding utf8NoBOM
}
function Start-LedgerHover {
    if (!(Test-Path -LiteralPath $exe) -or !(Test-Path -LiteralPath (Get-Content -Raw -LiteralPath "$root\hover-path.txt").Trim())) {
        throw '悬浮组件缺失，请重新运行 install.ps1'
    }
    if (!(Get-LedgerHover)) {
        $process=Start-Process -FilePath $exe -WorkingDirectory $root -WindowStyle Hidden -PassThru
        if ($process.WaitForExit(500) -and !(Get-LedgerHover)) { throw '未能启动悬浮提示' }
    }
    $shortcut=(New-Object -ComObject WScript.Shell).CreateShortcut($linkPath)
    $shortcut.TargetPath=$exe
    $shortcut.Arguments=''
    $shortcut.WorkingDirectory=$root
    $shortcut.Description='在 Codex 侧栏悬停查看用量与预估费用'
    $shortcut.Save()
    if (Test-Path -LiteralPath $off) { Remove-Item -LiteralPath $off }
}

# Serialize menu changes, upgrades and requests from multiple dashboard windows.
$guard=[Threading.Mutex]::new($false,'Local\CodexTokenLedgerHoverSettings')
$held=$false
try {
    try { $held=$guard.WaitOne(10000) } catch [Threading.AbandonedMutexException] { $held=$true }
    if (!$held) { throw '正在更新悬浮设置，请稍后重试' }
    if ($Action -eq 'Install') {
        $disabled=(Test-Path -LiteralPath $off) -or ((Test-Path -LiteralPath $exe) -and !(Test-Path -LiteralPath $linkPath))
        Install-LedgerHover
        $PluginDir=$null
        $Action=if ($disabled) { 'Disable' } else { 'Enable' }
    }
    if ($Action -eq 'Disable') {
        if (Test-Path -LiteralPath $linkPath) { Remove-Item -LiteralPath $linkPath }
        [IO.File]::WriteAllText($off,'')
        Stop-LedgerHover
    } elseif ($Action -in 'Enable','Restart') {
        if ($PluginDir) { Install-LedgerHover }
        if ($Action -eq 'Restart') { Stop-LedgerHover }
        Start-LedgerHover
    }
    $startup=Test-Path -LiteralPath $linkPath
    $blocked=$false
    if ($startup) {
        $link=(New-Object -ComObject WScript.Shell).CreateShortcut($linkPath)
        $startup=$link.TargetPath -eq $exe -and (Test-Path -LiteralPath $exe)
        foreach ($hive in 'HKCU:','HKLM:') {
            $key=Get-Item -LiteralPath "$hive\Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\StartupFolder" -ErrorAction SilentlyContinue
            $state=if ($key) { $key.GetValue((Split-Path $linkPath -Leaf)) }
            if ($state -and $state[0] -in 3,7) { $blocked=$true }
        }
    }
    $status=[pscustomobject]@{Autostart=$startup; ProcessId=(Get-LedgerHover).Id; Blocked=$blocked}
    if ($Json) { $status | ConvertTo-Json -Compress } else { $status }
} finally {
    if ($held) { $guard.ReleaseMutex() }
    $guard.Dispose()
}
