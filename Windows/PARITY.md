# Windows 移植对应说明

对照基线为上游提交 [`542e58f93466b99c107f18fe5463ad2d0d9e5c7c`](https://github.com/tunianbututou/QuotaDock/tree/542e58f93466b99c107f18fe5463ad2d0d9e5c7c)。原有 Swift 文件未改动，Windows 代码作为新增目录维护。

本次目标是保留额度读取和计算规则，并提供 Windows 上对应的桌面交互。源码逐项移植、模拟测试、真实账户读取和与运行中的 macOS 应用逐项比较是不同层次的证据；本文记录实现范围，不把其中任何一层替代为“百分之百复现”。实际执行过的验证以 `Windows/VALIDATION.md` 为准。

## 业务逻辑映射

| macOS 源码 | Windows 实现 | 保留的规则 |
| --- | --- | --- |
| `QuotaBridge.swift`、`WireValue.swift` | `Services/QuotaBridge.cs`、`AgentRuntime.cs` | 启动本机 `app-server`；UTF-8 换行 JSON-RPC；初始化后读取账号和额度；请求编号对应回复；超时/退出使等待请求失败；持续排空 stderr，避免管道阻塞。 |
| `QuotaStream.swift` | `Services/QuotaMonitor.cs` | 启动、登录等待、读取、正常、错误等状态；轮询和手动刷新；账号/额度推送通知；合并并发刷新；helper 失效后的重连；15、30、60、120、300 秒退避阶梯。 |
| `QuotaModel.swift` | `QuotaDock.Core/QuotaModel.cs` | 兼容分组 `rateLimitsByLimitId` 和旧式 `rateLimits`；分组格式优先；优先选 `codex`；主窗口缺失时使用次窗口；剩余比例由已用比例反算并限制在 0–100；缺少关键字段的窗口不伪造数值。 |
| `QuotaForecast.swift` | `QuotaDock.Core/QuotaForecast.cs` | 先拟合最近 20 分钟，再回退到 1 小时；至少四点且跨度至少四分钟；超过 20 分钟的采样断档不拟合；下降速度低于每分钟 0.02 个百分点视为平稳；剩余不超过 0.2% 为耗尽。 |
| `QuotaStream.refreshEstimates`、`RateMemory.swift` | `QuotaDock.Core/RateMemory.cs` 中的 `ForecastCoordinator` | 状态流层使用 0.4% 耗尽阈值；短额度耗尽时，其他额度沿用已有/保存的下降速度，按阻挡结束时刻处理预测；没有缓存时回看最后一次下降前的历史。 |
| `UsageLedger.swift` | `QuotaDock.Core/UsageLedger.cs` | 主额度组按窗口长度归并；成功读取最多每 25 秒记一次；按本地日期写 JSONL；字段为 `t/v/s/l/r`；保留 45 天。 |
| `ResetMoments.swift` | `QuotaDock.Core/ResetMoments.cs` | 回升至至少 95%，且相对前一点至少上升 10 个百分点；相隔不超过 120 秒的标记合并。 |
| `AlertRulebook.swift` | `QuotaDock.Core/AlertRulebook.cs` | 首次读取只建立基准；同一周期跨过低额度阈值才提醒；同周期同阈值不重复提醒；重置提醒要求旧重置时间已到、新重置时间后移且额度回升。 |

预测保留 `Collecting / Steady / Exhausted / Falling` 四类状态。算法以最后一个真实采样点作为预测起点，遇到超过 5 个百分点的向上跳变时，仅拟合跳变后的当前周期。HUD 还保留较长额度窗口先耗尽时的关联提示，避免把受周额度限制的短窗口简单显示为“重置前不会耗尽”。

核心中英对照及测试边界另见源码目录中的 `QuotaDock.Core/PARITY.md`。

## 窗口与呈现映射

| macOS 实现 | Windows 对应 | 范围 |
| --- | --- | --- |
| AppKit 菜单栏 | Windows 通知区域托盘 | 主额度图标/数字、状态摘要、刷新、设置、趋势、登录和退出菜单。 |
| 完整 HUD | 无边框 WinForms 窗口 | 逻辑尺寸 280×168，显示实际存在的前两个额度窗口、重置倒计时及预测。 |
| 顶部/底部迷你条 | 横向模式 `pill` | 逻辑尺寸 152×26；单额度组居中，不补造缺失窗口。 |
| 左侧/右侧迷你条 | 竖向模式 `rail` | 逻辑尺寸 48×124；单额度组垂直居中，单击展开。 |
| `WidgetHost` 贴边/锚点 | `DockGeometry` 与 `DockForm` | 10 DIP 吸附；最近边选择方向；按当前位置展开；右边和底边锚点保持；屏幕工作区夹取；窗口位置和模式本地保存。 |
| 非激活面板 | Windows 非激活工具窗口 | 设计为首次鼠标点击直接生效，同时不夺取正在工作的应用焦点；失去鼠标捕获或截图接管时取消未完成的拖动。 |
| 全局快捷键 | `RegisterHotKey` | Windows 快捷键为 `Ctrl+Alt+B`，可开关；注册是否成功受其他程序占用影响。 |
| 深浅主题与语言 | `UiTheme`、`Localization` | 系统/深/浅主题，以及原版九种语言文本。 |
| 趋势窗口 | `TimelineForm` | 本地历史曲线、当前时刻、重置标记、预测显示、缩放、平移和悬停信息。 |
| 系统通知 | Windows 托盘通知 | 保留事件判定，使用 Windows 通知渠道；呈现与可见性由 Windows 通知设置决定。 |
| 截图让路 | 降低窗口置顶层级 | 支持菜单临时让路及识别部分 Windows 截图程序；不是对所有第三方截图工具的兼容承诺。 |

窗口尺寸采用逻辑单位并随 DPI 缩放，不表示不同操作系统、字体或缩放比例下的截图逐像素相同。

## 有意采用的 Windows 适配

- **隔离 helper 工作区**：使用 `%LOCALAPPDATA%\QuotaDock\Codex` 作为子进程 `CODEX_HOME`。首次可导入现有 `auth.json`，先检查文件完整性，再原子安装；保留原授权文件，不把凭证写进诊断输出。这是为复用本机登录状态增加的 Windows 适配。
- **按账户分开历史**：保存到 `Accounts/<SHA-256(identity)>/Ledger` 与同目录的 `rates.json`。优先使用 `userId` 并区分工作区，回退到邮箱和工作区；缺少稳定身份时按会话隔离。切换账户时重置提醒基准，避免把两人的额度拼成一条曲线。原版使用单一账本目录。
- **Windows 文件持久化**：设置和速度记忆使用本地 JSON。账本写入排队执行，退出时等待落盘；重读时合并尚待写入的内存样本；过期清理只删除符合日期命名的账本文件；损坏的行被跳过。
- **子进程清理**：直接创建隐藏 helper 进程并管理生命周期，正常退出时终止自身 helper，并在可用时使用 Windows Job Object 处理应用异常退出后的清理。
- **可选任务栏模式**：`ShowInTaskbar` 设置及 `--taskbar` 参数让窗口能够参与 Windows 原生窗口管理。默认仍以托盘与悬浮窗工作。

正常监控和诊断调用账号/额度读取接口，没有为获取额度而发起聊天或生成请求。登录属于用户主动操作的单独流程；helper 的服务通信仍由它自身实现。

## 尚未完全对应的部分

1. **所有虚拟桌面显示**：新增可选“跟随当前虚拟桌面”（设置、托盘或 `--follow-desktops`）。每250ms读取 Explorer 的当前桌面标识并校验它在桌面列表中，通过公开 IVirtualDesktopManager 移动自己的窗口；普通窗口标识作为回退。空桌面无需另外打开窗口。Explorer 注册表布局并非公开兼容承诺，无法读取时仍可能退回普通窗口识别；跟随不等于系统固定，切换动画期间可能短暂消失。系统固定仍可通过任务栏模式和 Windows 任务视图手动完成。真实空桌面验收见 `VALIDATION.md`。
2. **窗口动画与原生观感**：已加入与源码同为0.18秒的折叠、展开和位置重置动画，锚点沿用原版，并遵循 Windows 减少动画设置；动画中再次操作先提交上一目标，截图及隐藏会结束动画，退出释放计时器。平滑插值不等同于AppKit内部缓动曲线；字体、材质、阴影、符号仍有平台区别。
3. **RTL 排布**：HUD标题、按钮、点击区域、额度行、数字对齐、进度条与横向条已镜像；设置使用原生RTL布局；趋势图图例、按钮排列与文字方向适配RTL，日期/百分比保留LTR字序。时间坐标仍由左至右递增，以保留原图的时间语义。Windows新增形态菜单已译成九种语言。具体截图和实际操作验证见新报告；没有将这些改动称为与Mac逐像素等价。
4. **部分 HUD 排版与信息**：动态套餐标签宽度、原版页脚的“上次重置”文字，以及若干字号/间距尚未完全对应。
5. **截图与通知平台行为**：Windows 截图层级、通知权限/静默设置与 macOS 不同；第三方截图软件及真实通知送达需分别测试。
6. **更新检查**：上游 `checkForUpdates` 当前主要保存偏好，并没有可移植的完整下载更新流程。Windows 版不声称具有自动更新下载能力。
7. **不同 helper 与账号**：app-server 字段随 Codex 更新可能变化；只有服务端实际返回的额度窗口才能展示。单次真实账号读数不能证明所有套餐、地区或 helper 版本都兼容。

## 特意保留的上游预测偏差

`QuotaForecast.shifted` 的注释希望阻挡期内见底时刻固定为“阻挡结束时间 + 按原速度消耗剩余量所需时间”，但其实现将时长相对于当前 `now` 计算，同时保留旧的 `measuredAt`。由此计算的 `zeroDate` 在连续更新时可能向前移动。

Windows 核心按上游实际代码保留此行为，未在移植时擅自改变算法；测试 **forecast inherits upstream shifted MeasuredAt timestamp behavior** 明确记录该兼容选择。如果后续修复，应同时更新算法、回归测试和本说明。

## 验证的含义

核心测试覆盖数学结果和边界，桥接测试使用模拟 helper 覆盖传输、超时、并发、重连、账号变化及进程清理，UI 自测覆盖几何、窗口形态、主题/语言控件渲染等。真实额度测试另行调用本机 helper；需要累计历史的预测不能由短时启动测试代替。

测试套件会继续变化，因此本文不把固定用例数量当作通过证明。最终构建、实际账户监听、窗口交互及仍未覆盖的项目，应查看同一次构建对应的 `Windows/VALIDATION.md` 和 `Windows/test-results/` 产物。本文不声称已与一台运行中的 Mac 做过完整对照验收。
