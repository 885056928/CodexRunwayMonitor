# CodexRunway Monitor

独立运行的 Windows 10 / 11 桌面工具：直接用 C# HttpClient 请求 CodexRunway 开放 API，默认每 5 分钟检查一次；按分类在主屏中央提醒全局重置、重置卡发放、两者同时发生、重置预告与发放进度。

**不需要 Codex CLI、Codex Desktop、CC-Switch、AI 模型或本机 15721 端口。** 程序监控网站公开记录，不读取个人账户余额，也不会替用户执行额度重置。

## 直接运行

**[下载 V1.1.0 单文件版（Windows x64）](https://github.com/885056928/CodexRunwayMonitor/releases/download/V1.1.0/CodexRunwayMonitor-V1.1.0-win-x64.exe)**

下载后双击 EXE 即可启动，无需解压或另装 .NET。升级前请从托盘退出旧版。使用同一 Windows 用户时，程序会沿用本机的设置、历史记录和提醒状态。单文件版不内置使用统计服务器地址或接入码。如已配置使用统计，请保留 EXE 同目录的 `usage-endpoint.json`。若已开启开机启动且程序路径变化，请在新版设置中重新开关该选项。

## 从源码运行目录版

源码仓库：[885056928/CodexRunwayMonitor](https://github.com/885056928/CodexRunwayMonitor)。仓库保留源码、图标、测试和部署模板，不包含发布产物、运行日志或真实统计密钥。从仓库首次下载后，需要在 Windows 安装 .NET 10 SDK，再在项目根目录执行 `.\tools\publish-usage.ps1` 生成可运行程序。

1. 打开 `artifacts/usage-client` 文件夹。
2. 双击 `CodexRunwayMonitor.exe`，或运行项目根目录的 `启动监控.cmd`。
3. 启动后立即检查。默认首次检查静默记录历史完成事件，仍会提醒有效的预告和正在发放的公告。
4. 关闭或最小化主窗口后，程序默认继续在系统托盘运行。双击托盘图标恢复窗口；右键选择“退出程序”才能退出。

发布目录是 Windows x64 自包含版本，**无需另装 .NET**。复制时请复制整个 `artifacts/usage-client` 文件夹，不要只复制 exe。默认不开机启动，在“打开设置”中开启后生效；开机启动路径指向当前 exe，移动文件夹后应重新关闭、开启该设置。

可用参数：`CodexRunwayMonitor.exe --tray`，启动时只显示托盘。重复启动不会创建第二个监控实例，而会恢复现有主窗口。

## 界面和操作

主窗口顶部可打开重置统计、历史记录、设置和日志。监控状态旁保留“开始监控”“暂停监控”和“立即检查”，下方并排显示上次检查、上次成功检查和下次预计检查的本地时间、日期及 UTC 偏移。缩小窗口后可滚动查看事件，操作按钮和网络错误仍然可见。底部显示操作反馈、使用统计说明和“退出程序”。

主窗口和置顶提醒用绿色标识全局重置、紫色标识重置卡、蓝色标识全局重置和发卡同时发生，橙色表示预告或发放中。每项均有文字说明。单独发放重置卡不会立即刷新用量，个人是否收到请在 Codex 中核实。

预告显示预计时间或时段，倒计时由本机计算，不额外请求接口。到点后等待来源确认，发放中也不算完成。最新完成事件单独保留，实际时间未知时不会用公告时间代替。公告优先显示来源提供的简体中文译文，可展开原文。没有译文时显示原始正文。来源提供套餐、额度窗口、置信度或原帖时也会显示。点击“知道了”、点击标题栏 ×、按 Esc 或 Alt+F4 均会确认并结束本条提醒。

从主窗口或托盘打开“历史记录”，默认展示上次检查保存的首页。刷新首页或翻页会查询公开记录，每页最多 10 条。查看历史不触发通知，不改变监控基线。当前接口的综合列表不重复列出已兑现的预告。

设置按检查规则、事件提醒、启动与托盘、日志与使用统计分组。校验失败时保留输入并定位错误字段，窗口底部始终可见保存和取消按钮。

程序使用专属“循环箭头 + 铃铛”图标，应用于 exe、窗口和监控中的托盘状态；暂停和错误仍显示不同的状态图标。图标源图为 `src/Monitor.App/Resources/AppIcon.png`，Windows 多尺寸版本为同目录 `AppIcon.ico`，生成提示词保存在 `AppIcon.prompt.txt`。

- **立即检查**：发起一次异步检查；正在请求时不会叠加请求，冷却期内会显示可检查时间。
- **开始监控 / 暂停监控**：恢复时立即检查；暂停取消当前请求和定时任务，仍可手动检查。
- **打开设置**：保存后立即更新间隔和行为；正在监控时会重启当前调度并检查一次。
- **查看日志**：打开本地日志目录。
- **退出程序**：取消任务，关闭提醒和窗口，释放托盘、连接并刷新日志。

托盘图标区分监控、暂停、错误，并显示上次尝试、成功检查和最新重置时间。错误时保留最后有效事件。

提醒默认显示 10 秒。在“打开设置 → 事件提醒”中可调整自动关闭时间、重复开关、间隔和上限。自动关闭设为 0 时，窗口等待手动关闭，不安排重复提醒。

- 只有弹窗自动超时才重复提醒。默认每次超时后等待 15 分钟，最多重复 3 次，首次不计入上限。旧配置缺少新字段时使用这些默认值。
- 手动关闭会停止当前事件在本阶段的提醒。其他事件仍会排队显示，同一公告的预告、正在发放和已完成可以分别提醒。重复提醒不额外请求 API。
- 保存新间隔后从上次超时点重新计算。关闭重复提醒会取消正在等待的重复弹窗，保留新事件的首次通知。关闭通知或分类会取消对应提醒，重新开启不补发。退出前保存排队、显示、超时和确认状态。重启后首次成功同步会核对公告并恢复未确认的提醒，等待中的重复提醒仍从原超时点计算。撤回、失效或已经进入下一阶段的预告不会恢复。
- 在“打开设置 → 事件提醒”中可分别开关开始前 30 分钟、10 分钟的提醒，默认均开启。按明确的预计开始时间或时段起点计算，仅有日期或截止时间时不推算。首次看到预告时已错过的节点不补发。提前提醒独立于超时重复次数，同一时刻只弹一次。手动确认会同时取消这两种提醒。
- 主界面事件卡片显示通知状态、时间和未提醒原因。点击“重新提醒”可以重新开启该条提醒，仍遵循通知总开关和分类设置。“测试弹窗”只显示本地示例，不请求接口、不改变实际确认状态。
- 只有窗口成功显示才记录提醒时间，显示失败会在下一次成功检查时重试。开启日志后可按事件 ID 查看未触发原因、窗口关闭方式和重复次数。旧版没有保存手动确认结果，升级后首次同步可能再提示一次仍有效的预告。
- 启用日志时记录事件 ID、阶段、重复次数及关闭原因。标题栏 × 与 Alt+F4 共用系统关闭路径。

### 重置统计

从主窗口或托盘打开“重置统计”。按北京时间查看月历，绿点表示自动重置，紫点表示发放重置卡，橙点表示预告，灰点表示其他公告。点击下方的上次自动重置时间或发卡时间，可定位对应日期及记录。

右侧“近 90 天重置动态”按日期从新到旧列出全部重置、发卡和预告，包括未提供实际时间但有公告日期的完成记录。右上角显示列表总条数。滚动右侧列表、展开或收起英文原文、调整窗口大小时，左侧日历会自动切换月份，选中当前可见面积最大的一条记录所在的日期。即使滚动位置不变，也会按新布局重新判断。滚到底时也按此规则选择。多条记录可见面积并列最大时，优先保留其中已选中的日期，否则选中靠上的一条。点击日历日期或时间快捷按钮，列表会滚动到当天第一条记录，并高亮当天所有记录的日期。再次点击已选日期可以重新定位。完整列表和已展开的原文都会保留。翻月时保留阅读位置，所选日期没有记录或超出 90 天范围时，右上角给出提示。

点击“刷新统计”后仍可继续阅读。更新成功时会保留各条记录的英文原文展开状态，并按刷新后的可见面积重新选中日期。若列表上方新增记录，当前阅读的记录会尽量留在原来的屏幕位置。在顶部刷新时仍显示最新动态。若正在阅读的记录已移出列表，会在新列表范围内保留原滚动距离。刷新失败时保留原有列表和阅读状态。

- 统计范围为今天和前 89 个自然日。只统计确认完成的记录。优先按实际到账时间归日，缺少实际时间时用该条完成公告的发布时间，标注“参考时间”。两者均缺失、实际时间尚未到达、预告及发放中的记录不计入。
- 同一公告按信号去重，补充了实际时间的记录优先。同类事件的实际到账时间相同时只计一次，独立公告的发布时间相同仍分别计数。同时重置和发卡各计一次。顶部“按公告”表示总数中使用参考时间的次数。
- 最大、最小和中位间隔取自范围内相邻两次自动重置。偶数个间隔取中间两项的平均值，少于两次自动重置时显示“—”。计算间隔用到了公告时间时，对应指标标注“参考”。上次自动重置和上次发卡时间可追溯到 90 天之前，使用公告时间时会特别标明。
- 预告优先按发帖日展示，预计时段、核实时间、中文译文、原文和 X 链接按来源提供的字段显示。缺少独立帖子的完成记录会标明引用的关联预告。参考时间仅用于统计，不代表实际到账时间，也不改变监控和弹窗的事件判定。这些是公开记录，个人到账情况需在 Codex 中核实。
- 统计窗口按需分别查询完成记录和预告，切换月份和日期无需联网。同一检查周期内可复用内存中的完整结果，点击“刷新统计”可重新查询。翻页与监控共享请求额度，并按当前检查间隔预留一小时的轮询用量。刷新失败时保留原有统计并提示，首次查询若仅预告加载失败，仍显示完整的完成统计。

## 配置与状态

数据目录：`%LOCALAPPDATA%\CodexRunwayMonitor`。

| 文件 | 用途 |
|---|---|
| `settings.json` | 用户设置 |
| `events.json` | 已处理帖子与信号阶段、最近一页、最新完成事件、可提醒的完成记录及实际完成时间高水位 |
| `notifications.json` | 本机的提醒队列、公告快照、显示与超时时间、重复次数及确认状态 |
| `requests.json` | 最近一小时请求记录、服务端限流冷却时间 |
| `*.bak` | 上一次原子替换时保留的备份 |
| `*.corrupt-*` | 校验失败后保留的故障文件 |
| `Logs/yyyy-MM-dd/app.log` | 当天运行日志 |
| `Logs/yyyy-MM-dd/error.log` | 当天错误日志 |

推荐通过设置窗口修改。手动修改 JSON 前先退出程序；运行时不监视文件外部修改。

```json
{
  "ApiBaseUrl": "https://www.codexrunway.com/openapi/v1",
  "CheckIntervalMinutes": 5,
  "RequestTimeoutSeconds": 30,
  "AutoStartMonitoring": true,
  "SilentStart": false,
  "StartWithWindows": false,
  "MinimizeToTray": true,
  "EnableNotification": true,
  "NotifyGlobal": true,
  "NotifyBanked": true,
  "NotifyCombined": true,
  "NotifyScheduled": true,
  "NotifyRollout": true,
  "EnableSound": true,
  "EnableLogging": true,
  "EnableUsageReporting": true,
  "AutoCloseNotificationSeconds": 10,
  "EnableRepeatReminder": true,
  "ReminderIntervalMinutes": 15,
  "MaxReminderRepeats": 3,
  "FirstRunSilent": true
}
```

| 设置 | 范围 / 行为 |
|---|---|
| ApiBaseUrl | HTTPS 地址，不允许 URL 用户名密码、查询参数或片段 |
| CheckIntervalMinutes | 3–1440 分钟，默认 5 |
| RequestTimeoutSeconds | 5–120 秒，默认 30 |
| AutoStartMonitoring | 每次程序启动是否开始监控 |
| SilentStart | 静默启动：不显示主窗口并自动开始后台监控；优先于 AutoStartMonitoring，默认 false |
| StartWithWindows | 当前用户登录启动，使用 HKCU Run，无需管理员权限 |
| MinimizeToTray | 默认 true；false 时关闭主窗口即退出 |
| EnableNotification | 关闭时仍更新已处理状态，重新打开不补发历史 |
| NotifyGlobal / NotifyBanked / NotifyCombined | 独立控制全局重置、发卡、两者同时发生的完成提醒，默认开启 |
| Remind30MinutesBefore / Remind10MinutesBefore | 预告开始前 30 分钟和 10 分钟分别提醒，默认开启，受预告开关控制 |
| NotifyScheduled / NotifyRollout | 独立控制预告与正在发放的提醒，默认开启。以上五类均受 EnableNotification 总开关控制 |
| EnableSound | 默认播放 Windows 系统提示音 |
| EnableLogging | 关闭后不再追加日志 |
| EnableUsageReporting | 默认 true；明确告知后统计在线客户端与公网 IP，可在设置中关闭；未配置统计服务器不发送 |
| AutoCloseNotificationSeconds | 0–3600 秒，0 为手动关闭 |
| EnableRepeatReminder | 超时后重复提醒，默认开启 |
| ReminderIntervalMinutes | 超时后等待 1–1440 分钟，默认 15 |
| MaxReminderRepeats | 每条提醒最多重复 1–99 次，默认 3，不含首次 |
| FirstRunSilent | 无本地事件状态时，首次检查是否静默记录历史完成事件 |

配置损坏时先尝试备份，再回退默认值并显示恢复提示。事件状态损坏且无可用备份时，默认静默记录历史完成事件，有效预告仍按设置提醒。事件页保存失败时不派发新事件，界面显示错误并等待下次检查。提醒记录写入失败会显示警告，重启后可能再次提醒。

## API 与事件判定

[开放 API 文档](https://didcodexreset.com/zh/api.html) 对应的请求为 `GET /records?kind=all&page=1&pageSize=10&lang=zh-CN`，基础地址沿用本地配置。较早的单条查询样例见 [API 验证记录](docs/api-verification.md)。

同一出口 IP 的数据接口和 MCP 查询共享任意连续一小时最多 60 次的额度。默认 5 分钟约 12 次/小时。手动、自动检查、历史查询和重置统计共用本地请求记录，429 时遵守 Retry-After/retryAfter，重启后继续冷却。其他客户端也可能消耗共享额度。

1. 旧设置缺失的新分类默认开启，原通知总开关继续生效。有效预告与发放进度可在首次检查时提醒。历史完成记录默认静默，关闭首次静默后仅提醒最新的一条完成记录。
2. 兼容旧版已处理 ID。按公告 signalId 和来源帖子 ID 识别重复，在预告、发放中、完成三个阶段分别提醒。译文或展示帖变更不会重报。同一阶段重复提醒读取已同步的正文。
3. 已失效预告不再重复提醒。实际完成时间早于此前高水位的补录只保留在历史中。预计时间不会推进高水位。
4. 整页先原子保存再逐条派发，查询失败保留上次有效状态。关闭某一分类会取消该类待提醒，重新开启不补发。

## 构建和测试

开发需要 Windows 和 .NET 10 SDK。应用与测试均不引入第三方 NuGet 包。

```powershell
dotnet build CodexRunwayMonitor.slnx -c Release
dotnet run --project tests/Monitor.Tests -c Release
dotnet run --project tests/Monitor.UiSmoke -c Release
```

测试项目是无需测试框架依赖的可执行单元/集成测试程序，失败返回非零退出码；**请运行上述 dotnet run 命令，dotnet test 不会执行这些用例。** WPF 烟雾测试会短暂显示测试窗口，使用临时数据和假 HTTP 响应，不污染真实事件状态或开机启动设置。

额外真实接口检查（会消耗一次共享 API 额度）：

```powershell
dotnet run --project tests/Monitor.Tests -c Release -- --live
```

修改源码后，**双击根目录 `发布最新版客户端.cmd`**，即可重新编译并发布 Windows x64 自包含客户端到 `artifacts/usage-client`。发布需要本机安装 .NET 10 SDK；重新生成 Debug/Release 不会自动更新此目录。

脚本会保留发布目录中现有的 `usage-endpoint.json`（服务器地址和上报接入码）及其他额外文件；首次发布使用源码中的空统计配置。运行中的目标客户端会阻止发布，并提示先从系统托盘退出。编译先在临时目录完成，再替换原目录；编译失败不影响旧版本，替换失败尝试恢复原目录。重复双击会通过发布锁避免同时构建，窗口会停留以便查看成功或错误信息。

命令行执行同一发布流程：

```powershell
.\tools\publish-client.ps1
```

单独生成用于公开分发的 Windows x64 单文件版时，请使用独立输出目录，仅分发其中的 EXE。目录版继续使用上面的发布脚本。

```powershell
dotnet publish src/Monitor.App/Monitor.App.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:DebugType=None -o artifacts/single-file
```

发布脚本回归测试（仅使用临时文件和模拟编译器，不启动真实客户端或访问服务器）：

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools/tests/Test-PublishClient.ps1
```

源码：`src/Monitor.Core` 为 API、配置、状态、事件检测、调度和日志；`src/Monitor.App` 为 WPF、托盘和系统集成；`src/Monitor.UsageServer` 为使用统计 API；`src/Monitor.UsageAdmin` 为独立 Windows 管理端；`tests` 为可执行测试。测试证据和未完成的现场验收见 [测试报告](docs/test-results.md)。

## 使用统计与独立管理端（2026-10-21）

普通客户端主窗口持续显示统计状态，设置中的“允许发送使用统计（默认开启）”可关闭并保存。开启且发布配置有效时，每约 60 秒发送本地随机生成并持久化的安装 ID 和软件版本；服务器从连接获取公网 IP，不采集账号、计算机名或硬件信息。未配置统计服务器时不发送、不创建统计 ID；上报故障独立处理，不消耗原重置查询的请求额度，也不影响提醒。关闭并保存会取消并等待正在执行的上报；服务器在最后心跳满 180 秒后将其移出在线列表。

服务器只在内存保留当前在线状态，定期清除过期记录；重启后随心跳恢复。管理端显示在线客户端数、不同公网 IP 数，以及每个安装的 IP、版本和最后心跳。共享出口可能多人共用 IP，同一人也可能运行多个安装，因此这两个数都不能直接当作真实人数。

本地发布不会自动部署到真实服务器。准备好 HTTPS 后，按 [本地联调与 Ubuntu 部署说明](deploy/usage/README.md) 操作。服务仅监听回环端口，经同机 Nginx HTTPS 对外提供 API；上报接入码与管理密钥必须不同。管理密钥不能打包到普通客户端；独立管理端成功连接后会在当前 Windows 用户目录中加密保存连接信息。

发布者配置普通客户端目录中的 `usage-endpoint.json`，默认两项均为空：

```json
{
  "ServerUrl": "https://usage.example.com",
  "ReportKey": "CHANGE_ME_TO_A_RANDOM_REPORT_KEY_AT_LEAST_32_CHARACTERS"
}
```

以上是占位示例，实际部署必须换为服务器的真实 HTTPS 地址与随机上报接入码。真实配置仅在发布副本中填写，不提交源码。公网 HTTP 会被拒绝；本地联调允许 `http://127.0.0.1:5088`。修改发布配置后重启普通客户端。管理端输入同一地址和独立管理密钥，连接后每 10 秒刷新，每页 50 条；刷新失败保留最后快照并明确标为过期。

生成三个本地程序及部署模板：

```powershell
.\tools\publish-usage.ps1
```

该完整发布脚本复用上述客户端发布流程，同样保留已有的统计配置；日常仅更新普通客户端时直接双击 `发布最新版客户端.cmd`。

- `artifacts/usage-client/CodexRunwayMonitor.exe`：含统计开关的普通客户端，Windows x64 自包含。
- `artifacts/usage-admin/CodexUsageAdmin.exe`：独立统计管理程序，Windows x64 自包含。
- `artifacts/usage-server/Monitor.UsageServer.dll`：跨平台服务文件，Ubuntu 需 .NET 10 ASP.NET Core 运行时，使用 `dotnet Monitor.UsageServer.dll` 运行。
- `artifacts/usage-deployment`：systemd、Nginx、环境变量模板及联调说明。

分发程序须保留各自完整目录。已有 `artifacts/win-x64` 是此前发布副本，继续保留；此次新版本位于 `usage-client`。开发环境可直接运行 `dotnet run --project src/Monitor.UsageAdmin -c Release`。

根目录 `启动监控.cmd` 已指向此次新客户端；`启动统计管理.cmd` 打开独立管理端。管理端右上角显示连接状态，地址和密钥下方显示本地保存提示。在线客户端数与不同公网 IP 数并排显示，列表下方可翻页和刷新。管理端首次显示未连接，填写部署好的地址和管理密钥后才会查询统计。

管理端成功获取首次有效快照后，自动将服务器地址和管理密钥成对保存到 `%LOCALAPPDATA%\CodexUsageAdmin\connection.json`，使用 Windows DPAPI 当前用户加密，不保存明文密钥。下次打开会自动填入地址和掩码密钥，点击“连接”即可，不会自动连接。连接失败或取消不会覆盖上次成功的信息；断开和退出仍清空当前会话密钥，加密文件继续保留。更新发布目录不影响该配置；将程序复制到另一台电脑或换 Windows 用户时需重新输入。读取或保存失败会单独提示，不影响手动连接及有效快照。需要移除已保存信息时，退出管理端后删除该文件及同目录的 `connection.json.bak` 和 `connection.json.corrupt-*`（若存在）。

新增本地验证命令（使用合成数据，不访问公网 API）：

```powershell
dotnet run --project tests/Monitor.UsageServer.Tests -c Release
dotnet run --project tests/Monitor.UsageAdmin.UiSmoke -c Release -- artifacts/usage-admin-ui-smoke
dotnet run --project tests/Monitor.UiSmoke -c Release -- artifacts/usage-client-ui --extended
```

## 代码规范与诊断改进（2026-10-21）

- 主窗口和托盘共用 `MainViewModel` 命令，异步操作保留可等待的 Task，并统一处理入口异常和重复执行。
- 设置草稿、校验、保存状态和错误提示由 `SettingsViewModel` 管理；窗口仅负责定位、输入焦点和模态关闭。保存失败保留输入与原设置，允许修正后重试。
- 设置表单和配置文件校验共用数值边界，配置键、默认值、监控间隔及事件处理顺序保持兼容。
- 错误日志补充异常原因、内部异常和堆栈；启动资源创建及激活已有实例的失败会记录诊断并显示提示。仍遵守用户的日志开关。
- 构造函数、ViewModel 区域和异常处理块按全局规范整理，并补充关键业务及时序的中文注释。

## 已知边界

- 每轮只检查公开列表首页，若两次检查之间有超过一页的变动，较早的事件可能漏报。缺少实际时间的历史补录也可能被识别为新公告。
- 持久化和窗口显示不能组成一个事务。进程如果恰好在保存后、弹窗前被强制结束，可能漏一次提醒；设计优先避免重启后重复提醒。
- 人为删除状态、磁盘损坏或恢复较旧备份会失去部分去重信息，无法保证和正常状态一样完整。
- Windows 锁屏或安全桌面期间，普通 WPF 窗口无法覆盖安全桌面；自动关闭计时仍可能到期。
- 日志按天分目录，不自动删除；可在程序退出后按需清理旧日志。原重置查询接口不需要密钥，禁止将凭据写入 API 地址。统计发布配置仅保存上报接入码，管理密钥必须独立保管，日志不记录统计密钥。
- 真实双屏（均 100% 缩放）已通过扩展验收；混合 DPI、实体机器睡眠/唤醒和持续多日运行仍需现场结果。72 小时资源采样已启动，进度与操作见 [后续现场验收](docs/field-acceptance.md)。
