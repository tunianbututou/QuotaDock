# QuotaDock Windows

基于 [tunianbututou/QuotaDock](https://github.com/tunianbututou/QuotaDock) 的 Windows 原生移植。对照的上游提交为 `542e58f93466b99c107f18fe5463ad2d0d9e5c7c`（源码版本 2.0.0 / Build 20）。原有 `Sources/` Swift 源码保留不变，Windows 实现位于本目录。

应用启动本机 Codex helper，通过标准输入/输出上的 app-server JSON-RPC 读取账号和额度。支持系统托盘、完整悬浮窗、横向迷你条、竖向侧边条、历史趋势、预测和提醒。具体对应关系及尚未完全对应的行为见 [PARITY.md](PARITY.md)；这里不宣称与 macOS 版本百分之百等价。

## 运行便携版

构建完成后的文件：

- `Windows/artifacts/win-x64/QuotaDock.exe`
- `Windows/artifacts/QuotaDock-2.0.0-windows-x64.zip`

解压 ZIP 后运行 `QuotaDock.exe`。这是 Windows x64 的自包含发布，不需要另外安装 .NET 运行时；运行仍需要本机可执行的 Codex helper。便携指程序无需安装，设置和历史数据仍保存在当前用户的本地应用数据目录。

helper 的查找顺序包括 `QUOTADOCK_CODEX_PATH`、`CODEX_BINARY_PATH`、程序旁的 `Helpers/codex.exe`、`PATH`，以及常见的 Codex 桌面版、npm 安装位置。Microsoft Store 版本通过当前用户注册的应用包接口定位，不要求普通桌面进程拥有命令行 PATH 或列出受保护的 WindowsApps 目录；商店版更新后会重新解析版本路径。没有找到时，可明确指定路径：

```powershell
$env:QUOTADOCK_CODEX_PATH = 'C:\实际安装目录\codex.exe'
& '.\Windows\artifacts\win-x64\QuotaDock.exe'
```

程序只执行本机原生 helper，不通过 npm 的 `.cmd` 包装脚本启动。发行包不附带或重新授权 Codex helper。

首次启动会尝试把现有 `CODEX_HOME/auth.json`，或默认 `%USERPROFILE%\.codex\auth.json`，复制到独立的 `%LOCALAPPDATA%\QuotaDock\Codex`。复制经过 JSON 完整性检查和原子安装，不覆盖已经存在的独立授权文件，不写回源文件，也不导入聊天记录或全局配置。独立目录的访问权限限制为当前用户和 Windows SYSTEM。

如果没有可导入的授权，或者授权已失效，从托盘右键菜单选择登录，再完成 helper 打开的浏览器授权。仅 API key 登录不一定提供 ChatGPT 额度窗口，此时程序会说明当前授权方式不支持额度，而不会生成示例数字。

## 常用操作

| 操作 | 用法 |
| --- | --- |
| 显示或隐藏悬浮窗 | 左击托盘图标，或按 `Ctrl+Alt+B`；快捷键可在设置中关闭。 |
| 切换模式 | 托盘或悬浮窗右键菜单选择完整悬浮窗、横向迷你条、竖向侧边条。 |
| 折叠与展开 | 完整窗顶部折叠按钮会依最近边缘选择横条或竖条；单击迷你条展开。 |
| 移动与贴边 | 拖动窗口，接近屏幕工作区边缘时吸附；折叠条在横向与竖向之间自动换向。 |
| 查看历史 | 点击完整窗顶部趋势按钮，或从菜单打开趋势窗口；图中可缩放、平移和查看悬停信息。 |
| 刷新 | 顶部刷新按钮或菜单；自动刷新间隔可选 30、60、120、300 秒。 |
| 外观与提醒 | 设置中选择系统/深/浅主题、语言、托盘样式、低额度阈值和重置提醒。 |
| 截图 | 菜单可暂时降低窗口层级；设置可允许悬浮窗被其他窗口覆盖。 |
| 退出 | 使用托盘右键菜单的退出，关闭悬浮窗本身只隐藏窗口。 |

三种窗口的逻辑尺寸分别为 `280×168`、`152×26` 和 `48×124`，按屏幕 DPI 缩放；贴边距离为 10 DIP。程序只显示 helper 实际返回的窗口：例如只返回周额度时，不会凭空补出一个 5 小时额度。

界面包含简体中文、繁体中文、英语、法语、韩语、日语、阿拉伯语、西班牙语和葡萄牙语。部分 Windows 新增菜单文字和完整 RTL 排布仍有差异，详见对应说明。

可在设置或托盘开启“跟随当前虚拟桌面”，也可启动时加 `--follow-desktops`：每250ms检测并将小窗移到当前桌面，保持位置和形态，不切换用户桌面或抢焦点。新版优先校验Explorer的只读当前桌面标识，空桌面无需另开普通窗口；此注册表布局不属于公开兼容承诺，无法读取时回退前台窗口。切换动画期间可能短暂消失。系统原生固定可启用任务栏窗口模式（`--taskbar`），在任务视图手动操作。实际验收边界见 `VALIDATION.md`。

折叠、展开和位置重置采用0.18秒动画，并遵循 Windows 的减少动画设置。阿拉伯语会同时调整HUD、按钮点击区域、进度条、菜单、设置和趋势操作布局，时间轴仍按时间从左向右递增。`--language arabic` 可用于启动指定语言；当前已有实例需先退出。`--desktop-check --output <路径>` 可只读诊断桌面标识是否可用，此诊断不切换桌面。

## 从源码构建

需要 Windows x64、PowerShell，以及 .NET 10 SDK。脚本优先使用仓库的 `.tools/dotnet/dotnet.exe`，否则查找系统安装的 .NET 10 SDK。只有 .NET 运行时不能编译源码。

在仓库根目录执行：

```powershell
.\Windows\build.ps1
```

默认流程为构建 Release、运行核心/桥接/UI 自测、发布自包含 EXE，并生成 ZIP 和 EXE 的 SHA-256。首次恢复构建依赖需要网络；脚本不会自动下载 SDK。

| 参数 | 行为 |
| --- | --- |
| `-SkipTests` | 跳过默认的核心、模拟 helper 和 UI 自测。 |
| `-SkipPublish` | 只构建并执行所选测试，不生成便携发布包。 |
| `-LiveTest` | 额外使用本机 helper 和真实授权读取额度，并验证持续采样及测试 helper 退出后的重连。 |

例如：

```powershell
.\Windows\build.ps1 -LiveTest
.\Windows\build.ps1 -SkipPublish
```

`-LiveTest` 的重连测试会结束它自己启动的测试 helper，再启动新的 helper；它不结束正在使用的 Codex 应用。正常额度监听和真实额度测试只读取账号/额度，不提交聊天、生成或计费探测请求。用户主动点击登录时，才会另行发起登录流程。

## 诊断与命令行

| 程序参数 | 用途 |
| --- | --- |
| `--diagnose` | 无需打开主界面，读取两次真实额度并检查 helper 退出情况；成功返回退出码 0，失败返回 1。 |
| `--output <路径>` | 指定 `--diagnose` 或 `--self-test` 的 JSON 报告路径。 |
| `--self-test` | 运行 UI 和几何自测，默认报告为本地数据目录的 `ui-self-test.json`；不启动真实额度监听。 |
| `--smoke-directory <目录>` | 正常运行 UI，同时每秒将当前状态写入指定目录的 `running-status.json`，用于本机集成测试。 |
| `--taskbar` | 启用可选任务栏窗口模式；应在已有实例退出后使用。 |

```powershell
$qdExe = Resolve-Path '.\Windows\artifacts\win-x64\QuotaDock.exe'
$qdReport = Join-Path $PWD 'Windows\test-results\live-diagnostic.json'
Start-Process -FilePath $qdExe -ArgumentList '--diagnose', '--output', ('"' + $qdReport + '"') -Wait -WindowStyle Hidden
Get-Content -LiteralPath $qdReport
```

`--diagnose` 的默认报告位置是 `%LOCALAPPDATA%\QuotaDock\diagnostic.json`。报告包含套餐、额度、重置时间、helper 路径和退出结果，不输出授权凭证、邮箱、聊天内容或原始 RPC 数据。持续运行报告同样用于观察实际状态，不代表历史采样足够时长后的全部预测能力已经验证。

实际验证结果与局限单独记录在 `Windows/VALIDATION.md`；该报告由验证过程产生。测试用例数量或一次编译成功都不等于真实账户监听、菜单交互、系统通知和跨桌面行为全部验证通过。

## 本地文件

所有路径以 `%LOCALAPPDATA%\QuotaDock` 为根目录：

| 相对路径 | 内容 |
| --- | --- |
| `settings.json` | 外观、窗口位置、刷新间隔、提醒等设置。 |
| `Codex/` | helper 独立 `CODEX_HOME`，包含其独立授权状态。 |
| `Accounts/<身份的 SHA-256>/Ledger/YYYY-MM-DD.jsonl` | 按账户分开的额度账本，保留 45 天。 |
| `Accounts/<身份的 SHA-256>/rates.json` | 该账户各额度窗口最后一次可信下降速度。 |
| `diagnostic.json`、`ui-self-test.json` | 使用对应参数时生成的诊断报告。 |

账户分组优先采用 helper 提供的 `userId`，并区分工作区；旧版本回退到邮箱和工作区。目录名使用身份字符串的 SHA-256，不使用明文邮箱。没有稳定身份时采用会话隔离，避免不同账号混用历史。尚未关联账号时使用 `Accounts/unlinked`，收到真实账号和额度后切换到对应目录。

账本格式与原版兼容，一条记录类似 `{"t":1800000000,"v":[{"s":300,"l":80,"r":1800018000}]}`，分别表示采样时间、窗口分钟数、剩余百分比和重置时间。成功读取最多每 25 秒记一笔，只记录主额度组，不记录聊天正文。程序没有自建遥测后端；helper 自身的联网与账号行为仍由其来源和设置决定。

## 项目结构与许可

- `QuotaDock.Core/`：额度模型、预测、账本、提醒与重置识别。
- `QuotaDock.Windows/Services/`：helper 查找、隔离工作区、JSON-RPC 桥和额度状态流。
- `QuotaDock.Windows/UI/`：原生 WinForms 悬浮窗、设置、趋势图与本地化。
- `QuotaDock.Core.Tests/`、`QuotaDock.Bridge.Tests/`：无需第三方测试框架的可执行测试项目。
- `QuotaDock.Windows/UiSelfTests.cs`：UI/窗口几何自测。

QuotaDock 源码沿用仓库根目录的 MIT 许可证。Codex helper 不属于此许可证重新授权的内容。
