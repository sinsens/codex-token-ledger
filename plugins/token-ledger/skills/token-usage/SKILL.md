---
name: token-usage
description: 查询本机 Codex 的项目、当前会话、历史会话、每日或模型 Token 用量、缓存量与预估费用，打开用量账本并管理本地模型价格。仅适用于 Codex 自身的用量统计。
---

使用 PowerShell。将本 SKILL.md 所在目录向上两级作为插件根目录，使用其中的 ledger.py。保留用户所在的工作目录。

```powershell
$runtime = Join-Path $env:LOCALAPPDATA 'CodexTokenLedger\runtime\Scripts'
$scriptPath = (Resolve-Path '<插件根目录>\ledger.py').Path
& "$runtime\python.exe" -B $scriptPath --group project
```

- 用户要打开面板或配置价格时运行 `Start-Process -WindowStyle Hidden -FilePath "$runtime\pythonw.exe" -ArgumentList ('-B "' + $scriptPath + '" --open')`。在「模型价格」中编辑，清除手动价可恢复自动匹配。「会话」中可星标并单独筛选。
- 只查数字时直接运行查询。当前会话用 `--current --group model`，当前项目用 `--cwd --group session`，历史用 `--group day`。可组合 `--project 关键词`、`--session ID或名称`、`--model 完整模型名`、`--start YYYY-MM-DD`、`--end YYYY-MM-DD` 和 `--limit 20`。日期为本地日期，首尾都含。返回的 totals 已包含所有匹配记录，limit 只限制明细数量。
- 用中文概括所选时间与范围、总 Token 和美元估值。reasoning 已计入 output。金额按当前价格估算，missing_models 和 unpriced 须单独说明，不能当作免费。若 sync.errors、sync.malformed 或 sync.missing 非零，说明数据可能不完整。仅展示请求范围内的会话信息。
