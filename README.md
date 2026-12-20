# Codex 用量账本 · Codex Token Ledger

作者 **zyaisoft** · [官网](https://app.zyaisoft.cn/software/codex-token-ledger/) · Windows 10/11 x64

Windows 版 Codex 的第三方用量工具。把鼠标停在项目名或会话名上，查看累计 Token、缓存读写、输出和预估美元费用。要回顾昨天的用量，打开本地面板，点项目、会话，再按日期展开。

[下载 Windows ZIP](https://github.com/sinsens/codex-token-ledger/releases/latest) · [中文下载与使用说明](https://app.zyaisoft.cn/software/codex-token-ledger/) · [Agent 安装提示词](Agent安装提示词.txt)

![使用模拟数据的项目悬浮卡](docs/hover.png)

![使用模拟数据的会话悬浮卡](docs/session.png)

## 1.2.4 更新

- 项目视图和活动视图均可悬停，卡片跟随 Codex 主题，显示最近活动与所属项目。
- 修复悬浮窗被主窗口遮挡的问题，插件开关联动暂停和恢复。面板可一键重启悬浮程序。
- 从旧版升级时将发布包完整解压到原安装目录，重新运行安装脚本。已有用量索引、星标、单价和悬浮开关会保留。

## 安装

1. 准备 Windows 10/11 x64、[PowerShell 7](https://learn.microsoft.com/powershell/scripting/install/installing-powershell-on-windows)、支持 `codex plugin` 的 [Codex CLI](https://developers.openai.com/codex/cli/) 和 [uv](https://docs.astral.sh/uv/getting-started/installation/)。悬浮提示还需要 Windows 上的 Codex 桌面版和系统 .NET Framework 4.x 编译器。首次安装需联网获取 Python 3.12 或缺失的依赖。
2. 从 Releases 下载带版本号的 Windows ZIP，核对页面 SHA-256。将压缩包完整解压到长期保留的文件夹，保留隐藏的 `.agents` 和 `.codex-plugin` 目录。安装后请勿移动或删除该目录。如果已配置同名市场 `lumin-local`，请先确认它指向同一个位置。
3. **让 Agent 安装**时，在解压目录开始会话，阅读并复制 `Agent安装提示词.txt` 的内容交给 Agent。提示词使用带校验清单的发布包。**手动安装**可在该目录运行 `pwsh -NoProfile -File .\install.ps1`。安装会编译悬浮程序，并创建用户级登录启动项和开始菜单入口。
4. 从开始菜单打开 **Codex 用量账本**，或双击 [open.cmd](open.cmd)。首次统计会读取本机历史。新会话里可以说「统计当前项目最近 7 天的 Token 和预估费用」。只有面板和悬浮提示直接本地展示，主动在 AI 会话内查询时，查询结果会进入该会话上下文。

以下是虚构项目的演示数据，金额仅说明计算方式。此工具与 OpenAI 无隶属关系。

![项目用量、趋势与价格筛选](docs/dashboard.png)

## 侧栏悬浮提示

Windows 版 Codex 在前台时，鼠标停在左侧项目或会话名称上约 400 毫秒即可触发。首次查询还需加载账本。项目视图与活动视图均支持。加宽后的用量卡覆盖原生提示，移出列表行或切换窗口时隐藏。将鼠标从项目行移到原生项目卡，即可使用置顶和编辑项目。

项目卡显示名称、路径和聊天数，累计用量含归档会话。会话卡显示标题和所属项目，无项目时省略项目名。相对时间优先沿用 Codex 原生提示，最近活动取本机 Codex 活动时间，缺失时使用更新时间。未命名的会话可用本地预览摘要辅助匹配，不保存预览文字。项目归属优先采用桌面端明确的本地项目关联，历史用量仍按工作目录回退分组。

面板右上角的「侧栏悬浮」同时控制悬浮程序和当前用户登录自启，默认开启，关闭后升级仍保留选择。程序运行时可点「重启悬浮」，未运行时可点「恢复运行」。Windows 禁用启动项时，面板会提示如何恢复。

在 Codex 插件设置中禁用「Codex 用量账本」，已运行的悬浮程序会暂停提示和用量查询，保留登录自启选择。重新启用并切回 Codex 后自动恢复。如果之前在账本面板关闭了「侧栏悬浮」，需要在面板重新打开。

悬浮提示由独立的 Windows 程序提供，不修改 Codex。Codex 不在前台时依靠窗口切换事件，每 5 秒核对一次前台窗口句柄以防漏掉切换。仅悬停时启动短时本地查询，结果缓存 20 秒。部分日志缺失或损坏时，显示可统计的数据并标注「日志不完整」。无法唯一匹配的标题会跳过显示。Codex 更新界面后可能需要适配。

悬浮卡自动跟随 Codex 桌面版的浅色、深色和跟随系统设置，并使用当前主题的背景、文字和强调色。切换后重新悬停即可，无需重启。系统高对比度优先。Codex 在前台时每秒最多检查一次配置文件的修改时间，配置变化后再读取主题和插件开关，不采集屏幕。未设置主题时跟随 Windows 应用模式。

在本目录用 PowerShell 7 管理提示。停用会立即退出并移除登录启动项，不影响账本面板。

~~~powershell
.\hover.ps1 -Action Status
.\hover.ps1 -Action Restart
.\hover.ps1 -Action Disable
.\hover.ps1 -Action Enable
~~~

## 查用量与价格

- 面板右上角「自动换算单位」默认开启，侧栏提示同步使用该设置。K、M、B、T 分别表示千、百万、十亿、万亿，最多保留两位小数。关闭后显示带千分位的完整数字。悬停在面板的总用量或表格数值上也可查看准确数量。切换单位不会改变计费、排序或命令行输出。

- 点项目名称查看该项目的会话，点会话名看逐日记录。单击趋势图的一列可缩小时间范围。「重置」清除筛选。
- 在「会话」页点星标，勾选「只看星标」可单独跟踪指定会话。主动选择的视图、星标及该选项会保留。会话名未记录时，按 ID 查找。
- 「模型价格」按模型 ID 精确匹配本机 CC Switch 的 `model_pricing`。每次刷新重新读取。手动设置优先，可随时恢复自动。表中展示用过或手动设置过的模型。自动价来自本机价目表，插件不联网更新官方报价。
- 费用按美元 / 百万 Token 计算。普通输入为输入扣除缓存读写后的余额，推理已计入输出。费用为四项用量乘各自单价之和除以一百万。历史估价统一按当前单价重算。未定价部分单独提示，排除在金额之外。实际账单还可能受套餐、折扣、长上下文及服务商计费规则影响。

## 统计范围

读取本机 Codex 的普通和归档会话，包括 JSONL 与 Zstandard 压缩文件。时间取本地日期。优先使用 Codex 项目标识，其次按最长匹配的项目根目录归类，无法匹配时按工作目录分组。零用量会话按创建日显示。分支和子代理各自成行，能匹配到父会话的复制记录不重复计入。

会话以第一条会话元数据的 ID 为准。按事件中的模型分段，跳过重复累计快照，遇到旧版累计值回退时采用当次用量。从日志还原的用量可能和 Codex 索引中最后一个累计数字存在差异。缺失的日志和未上报的请求无法精确还原。删除日志后下次刷新会移除对应统计。

数据和设置保存在 `%LOCALAPPDATA%\CodexTokenLedger\data\usage.sqlite3`。插件缓存路径、计数、日期和模型等统计元数据，不保存对话正文。查询时读取会话名称。面板仅在本机随机回环端口运行，显示时每分钟刷新一次，关闭页面约三分钟后退出。卸载插件前先运行上面的 Disable 命令。

## 安装和维护

在本目录使用 PowerShell 7。安装依赖 Codex CLI、uv 和 Python 3.12，运行时只额外使用 zstandard。以下命令可更新已安装版本并保留设置。

```powershell
.\install.ps1
codex plugin list -m lumin-local --json
```

已安装后可直接运行查询。日期包括首尾两天。默认返回用量最多的 20 项，按天时优先显示最近的记录。汇总覆盖所有匹配项。

```powershell
$python = "$env:LOCALAPPDATA\CodexTokenLedger\runtime\Scripts\python.exe"
$script = (Resolve-Path .\plugins\token-ledger\ledger.py).Path
& $python -B $script --group project
& $python -B $script --project 墨池工作室 --group session --limit 50
& $python -B $script --group day --start 2026-12-01 --end 2026-12-18
& $python -B $script --group model --current
& $python -B $script --rebuild --limit 0
& $python -B -m unittest discover -s tests -v
```

`--current` 需要 Codex 会话环境。更换时区后可用 `--rebuild` 重新生成按日统计。卸载时运行 `codex plugin remove token-ledger@lumin-local`，确认市场无其他插件后可运行 `codex plugin marketplace remove lumin-local`。开始菜单快捷方式和本机运行目录可按需另行清理。
