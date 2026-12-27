# 更新记录

格式：`版本 / 日期` → 新增 / 变更 / 修复 / 已知限制。
版本号以 `src/AssemblyInfo.cs` 为唯一真源，`build.ps1 -Version x.y.z` 会自动写回。

## 未发布（main）

### 变更

- **许可证由 MIT 改为 MITNC-1.0（MIT + NO CLAUDE License）**：`LICENSE` 替换为 [the-shop/mitnc](https://github.com/the-shop/mitnc) v1.0 的官方原文（仅把版权行改为 `Copyright (c) 2026 xianzhige99`，其余逐字一致）：对 Anthropic 以外的所有人保持 MIT 式宽松条款（可免费使用、复制、修改、合并、发布、分发、再许可、销售，**含商用**）；第 2 节把 Anthropic, PBC 及其关联方、代其行事的人员 / 外包及其爬虫、训练 / 评测管线、模型、产品与服务（Claude、Claude Code、ClaudeBot 等及内部研究模型）排除在授权之外，并明示保留文本与数据挖掘权（欧盟 2019/790 第 4(3) 条）；再分发 / 衍生作品须保留同一排除条款；违规自动终止违约方权利（非排除方非故意违约 30 天内可恢复）。README「许可」（含 MITNC-1.0 徽章）与 `docs/04` 同步更新。该许可是 source-available、非 OSI 开源（GitHub 显示 Other）。已在 v1.4.0 / v1.4.4 / v1.6.0 等历史标签与 Release 中发布的副本仍按其当时包含的 MIT 许可为准（已发出的授权不可撤回）；后续版本适用 MITNC-1.0。（更正记录：前一提交曾误改为自拟的 MIT-NC 非商业条款，已由本提交整篇替换。）

### 清理（无用文件与死代码）

- **删除仓库里用不上的文件**：根目录 `先看我.txt`（v1.4.0 离线开发包解压遗留的过期副本，`pack-dev.ps1` 打包时会自己生成包内说明）；`docs/tray-glyph-compare.png`（旧字形方案对比图，现无工具生成也无人引用）。
- **删除死代码**（全仓库 0 调用，编译零警告、自检 359 条不变）：`src/DeviceState.cs` 整个文件及 `AppSettings.GetDeviceState / ApplyDeviceState / MarkConnected / OrderOf`（早期只读状态视图 API，现直接读写字典；`tests/SelfTest.cs` 对应断言改为只验 `AppSettings.DeviceTitle`）；`BatteryReader.HasVendorInterface / ColorForLevel`；`TrayManager.ShowBalloon`（已由 `ShowAlert` 取代）；`MainForm.AppendLog`（空方法）；`Elevation.ExplorerIsHigher`；`ProtocolRouter.ClearModel`（清缓存走 `InvalidateAll`）。`src/` 39 → **38** 个 `.cs`。
- **修复开发工具**：`tools/UiShot.cs` 之前编译不过（`SettingsForm` 构造函数已改成 3 参），补上导出诊断回调后可编译运行，输出文件名 `settings-form.png` 改为与仓库一致的 `settings.png`（连同 `estimate-settings.png` / `estimate-settings-changed.png`）；已实测 `tools\build-tool.ps1 -Tool UiShot`、`-Tool K02BSProbe`、`tools\build-probe.ps1` 与 GpwShot 均编译通过。
- **文档/配置对齐**：README 文件树去掉早已不再生成的 `output/` 行并把源码数改为 38；`.gitignore` 去掉 `output/` 与旧工作区目录 `.workbuddy/`；`docs/README.md` 图片计数改为 8 张 / README 引用 3 张并写明 UiShot 用法；`docs/00-交接.md` 更新行数，工具表补齐 `make-icon.ps1`、`UiShot.cs`/`build-tool.ps1`、`K02BSProbe.cs`、`GpwShot.cs`/`shot-gpw.ps1`、`pack-dev.ps1`，`build-probe.bat` 标明为双击包装；`tools/pack-dev.ps1` 去掉 `.workbuddy\` 与「v1.3 / v1.4 标签」「约 1 万行」等过期文案。

## 1.6.0 · 2026-12-27

第 2 批「体验与兼容打磨」：按设备提醒阈值/静音（F9）→ 充电/断开事件提醒（F3）→ 托盘悬停全设备汇总（F5）→ 标准 HID 充电位（F17）→ XInput 手柄四档估算（F18）→ 罗技曲线库扩容（F16）。仍为事件驱动、零新线程/零新常驻定时器。**高 DPI 适配（F12）未在本批动代码**（需真机 125%/150% 截图对比后再改，见 `docs/00-交接.md` §8）。

### 新增

- **F9 每设备低电量提醒阈值 / 静音**：
  - 设置 → 低电量提醒 → 「按设备…」小窗（`src/DeviceAlertForm.cs`）：每台设备可选 跟随默认 / 静音 / 35%…5% 起始档位；
  - 规则（`LowBatteryAlert.Evaluate(level, state, threshold, out newState)`）：阈值 T 起每 5% 一档（T=20 → 20/15/10/5），回到 T+5% 以上重新上膛，T 与 T+5 之间不提醒也不上膛；
  - 存 `Alert.<型号键>.Threshold`（0=静音，5..35 的 5 的倍数；非法值/非法键读入时忽略；写盘按 `SyncRoot` 加锁）。
- **F3 充电开始 / 充电结束 / 设备断开 事件提醒（默认关）**：
  - 设置页新勾选「充电开始 / 充电结束 / 设备断开时也提醒」（`NotifyDeviceEvents=1|0`，默认 0）；
  - 纯判定 `DeviceEventRules.Transition/NextState`：首次观察只记录不提醒；断开优先；断开后充电态重置为未知（重连不误报「开始充电」）；
  - 只在「系统通知」档位弹气泡且遵守全屏自动静默；事件为瞬时事件，静默/非通知档直接丢弃不补发；
  - XInput 手柄掉线后卡片直接消失，按「上次已连接、这次卡片里没有」补发一次「设备已断开」；
  - 状态存 `Runtime.<键>.EvChg / EvConn`（-1 未知 / 0 否 / 1 是）。
- **F5 托盘悬停全设备汇总**：主图标 tooltip 改为列出全部有电量设备并按电量升序（最先该充电的在前）；超过 63 字符用「共N台」收尾，单台放不下截断加「…」。纯函数 `TrayManager.FormatTraySummary`。
- **F17 标准 HID 充电位**：`HidNative.ValueCap` 新增 `IsChargingUsage / IsDischargingUsage / IsNotChargingUsage / IsChargeStateUsage`；`GenericBatteryReader` 读完 Battery Strength 后顺带读 `0x85` 页充电位（Feature 优先复用同报文，Input 在已读报文里找），`InterpretChargeFlags` 三态换算（Charging=1 → 充电中；Discharging=1 → 放电中；其余未知）。**修正**：`0x85` 页充电状态位不再被当成「电量百分比字段」。
- **F18 XInput 手柄（四档估算）**：新增 `src/XInputReader.cs`（`xinput1_4.dll!XInputGetBatteryInformation`，四个槽位各查一次，缺 dll 不抛异常）；ALKALINE / NIMH 槽位出卡片，档位映射 5% / 25% / 60% / 100%，`IsEstimated` + 卡片标注「四档电量（估算）」；键 `XINPUT:1..4`、标题「游戏手柄 N 号位」、类别「手柄」；`DeviceMode.XInput` 枚举项 + `TrayColors.Gamepad`（紫）与 `IsGamepad`；启动缓存卡 / 占位逻辑 / 设置勾选列表 / 重命名全部兼容；写入 runtime 的 Connected 与 LastLevel。
- **F16 罗技曲线库扩容（部分）**：`tools/gen-battery-curve.py` 候选 PID 6 → 23（补 G502 X、G502 X PLUS、G705、PRO X SUPERLIGHT / 2 / 2 DEX / 2c、PRO 2、G304 X、G403、G915 X / TKL、G715、G515 / G517 LIGHTSPEED TKL、PRO X 60 / TKL）；实跑后只有 **G403（0x405D）** 有 G HUB 放电曲线并入表（6 → **7** 个型号），其余 16 个新世代型号 G HUB 只发 `powermodel` 功耗模型、被生成器自动跳过（回落通用曲线）。

- **设备类型由用户自选**（卡片右下角「类型」→ 新 `src/DeviceTypeForm.cs`、`src/DeviceType.cs`）：
  - 每台设备可选 **自动识别（默认）/ 鼠标 / 耳机 / 手柄 / 键盘 / 其他**，只影响卡片主题色与托盘图标颜色，**不影响读数、协议与估算**；
  - 卡片新增「类型」链接（重命名 ← 类型 ← 电压/显示设置 ← 阶梯设置，`rightArea` 仍放得下，实测无重叠）；`DeviceCardModel.Kind`；
  - **自动识别**沿用原规则（手柄紫 → 耳机蓝 → 其余鼠标绿；蓝牙非耳机为靛蓝）；**显式选定**后卡片主题色与托盘颜色始终按所选类型：
    鼠标绿 `#12B76A`、耳机蓝 `#2E90FA`、手柄紫 `#8B5CF6`、**键盘青 `#0D9488`、其他靛蓝 `#4F46E5`**（托盘 `TrayColors.Keyboard/Other` 同色系）；
  - 状态色优先于类型色：低电红 / 充电黄 / 无电量灰 / 琥珀告警不会被类型覆盖（`TrayColors.For` 与 `AppSettings.ApplyDeviceType` 两处都只换「正常态 = 强调色等于主题色」的情况）；
  - 生效点：`ScanCore` 末尾对全部卡片 `ApplyDeviceType`、占位卡/启动缓存卡同样应用；保存后 `Refresh()` 立即重扫重画；
  - 配置：`Device.<型号键>.Type = mouse|headset|gamepad|keyboard|other`（缺键/auto/坏值 = 自动识别，旧配置无迁移）。

- **GPW 电压设置窗：五个滤波/换算参数下方各加一行说明**（`src/GpwSettingsForm.cs`）：
  - 红框内 中段偏移 / 中值窗口 / EMA α / 滞回死区 / 回升容差 每项下面新增一行灰色说明：先讲清楚这个参数是什么，再写「调高（调大）会怎样、调低（调小）会怎样」并标出默认值（默认 0 / 3 / 0.25 / 2 / 50）；
  - 「滞回死区」「回升容差」右侧的长句提示（原「变化小于它不刷新显示」「放电时回升不足它不让数字上涨」）改为校验范围 `0~20` / `0~500`，原含义并入下方说明，不再贴到右边缘；
  - 顺带把布局改为按实际模式动态建行：设备曲线模式只建「显示灵敏度」一套控件（不再先建后藏 + HideRow），窗口 560×240；通用模式 560×664 放得下全部说明，行距统一（每项说明两行）。

### 顺手项（第 3 批里可无硬件验证的部分，同属 1.6.0）

- **F25 字体缓存**：`Ui.Font(size, style)` 按（字号, 字形）缓存复用共享 `Font` 实例；`DeviceCard` 不再 `Dispose` 共享字体（只清引用）。全项目不再每建一个标签/卡片就 `new Font`，GDI 对象不再靠终句柄回收。
  - 全量审查时补齐：`Ui.Mono(size, style)`（Consolas 缓存）替换 `EstimateSettingsForm` 5 处、`GpwSettingsForm` 1 处按行 `new Font`；`BatteryIcon` 无电量时的「?」字体由「每次重绘 new Font」改为静态共享 `QuestionFont`。
- **全量审查修补（UI/文案）**：设置页「按设备…」按钮 margin 4→5 与左侧下拉框同高同中心（bounds 实测 ComboBox Y=163/H=25 与 RoundButton Y=163/H=26，中心差 0.5px）；`DeviceAlertForm` 顶部说明文案顺句（「回到 档位+5% 以上」→「电量回到「所选档位 + 5%」以上后重新生效」、「上一页」→「设置页」）。
- **F21a `--json`**：独立诊断扫描，输出单行 JSON（写 exe 同目录 `scan.json`，并把同一份 UTF-8 字节写到标准输出供 `> out.json` 管道使用）；字段 `time / interfaces / pendingDisconnect / cards[{key,title,mode,connected,hasLevel,level,levelText,charging,estimated,invalid,status,hint,detail}]`；`Program.ComposeScanJson / JsonEscape` 纯函数可单测。
  - 踩坑：GUI 子系统进程没有控制台时 `Console.Out` 会按系统代码页转码（中文变 `?`），且设置 `Console.OutputEncoding` 可能直接抛异常——改为 `Console.OpenStandardOutput()` 直接写 UTF-8 字节（实测 stdout 与 `scan.json` 字节一致）。
- **F13 托盘右键菜单跟随系统深色**（只做托盘菜单；主窗体保持浅色）：新 `src/SystemTheme.cs`——`AppsUseLightTheme=0` 判深色（读不到按浅色），`DarkMenuRenderer` + `DarkMenuColorTable`；`menu.Opening` 每次重新判定，系统切换主题无需重启。
- **F23 托盘菜单「打开发布页（检查更新）」**：交给系统默认浏览器打开 `AppSettings.ReleasesUrl`（Releases/latest），程序本身不发起任何网络请求。
- **拆文件（第 3 批「按类拆文件」第一步）**：`BatteryReader.cs` 从 2362 行 → 1501 行；`MchoseReader / ActionsReader / JieliReader / GenericBatteryReader / LogitechReader` 各自独立成文件（纯搬移，零行为变化；`src/` 31 → 37 个 .cs）。`AppSettings.cs` 的进一步拆分留待后续。

### 工程

- 自检 219 → **359** 条（+140）：第 2 批 97 条（罗技曲线表、HID 充电位、托盘汇总、XInput 映射、每设备阈值、设备事件状态机）+ 顺手项 17 条（字体缓存共享、JsonEscape、`ComposeScanJson` 结构/转义/null 跳过、深色判定、发布页常量）+ 设备类型自选 26 条（文案/键↔枚举往返/颜色唯一性/显式覆盖主题与正常强调色、低电红/未知灰不被覆盖/托盘类型优先与状态色优先/配置往返/启动缓存卡/坏值忽略）。
- 新配置键：`NotifyDeviceEvents`、`Alert.<键>.Threshold`、`Runtime.<键>.EvChg/EvConn`（旧配置缺省即默认）。
- 真机冒烟：`--once`、`--json`、`--tray` 在 `%TEMP%` 副本运行正常，未触动 `bin\settings.ini`。
- 文档整理（上传 GitHub 前）：新增 `docs/README.md` 文档索引；`docs/04-发布到GitHub.md` 按「仓库已存在 + CI 自动发布」重写为发版手册（删掉旧个人路径与过期的手动步骤）；`docs/00-交接.md` 对齐文件行数 / 型号数 / 规则表述并去掉个人工作区路径；`docs/01-现状梳理与优化建议.md` 顶部标注为历史快照；`docs/05` 补充「只推单个新 tag，不要 `git push --tags`」；README「参与开发」指向文档索引。
- **CI 修复（首次实跑 `release` 任务发现）**：`Publish GitHub Release` 步失败（Actions 的 powershell 步骤默认 `$ErrorActionPreference='Stop'`，旧脚本用 `gh release view ... 2>$null` 探测 Release 是否存在，`gh` 写 stderr 被当成终止错误）。改为该步全程 `Continue`、只按 `$LASTEXITCODE` 判断并显式 `throw`；本地用假 `gh` 模拟「首次发布 / 已存在则 edit+upload」两条路径均通过。
- 已知未做：**F12 高 DPI 适配**、**F8 电量历史曲线**、**F11 首次运行向导**、**F15 颜色阈值可配**、**F19 完整声明式设备表**、**F20 新品牌 Reader**（需真机/抓包）；见 `docs/00-交接.md` §8。

## 1.5.0 · 2026-12-27

第 1 批「提醒 + 更聪明地刷新」：低电量提醒（35% 起每 5% 一档、三档提醒方式 + 全屏自动静默）→ 唤醒/解锁/插拔立即刷新 → 设置页导出诊断 → 托盘菜单增强。全部事件驱动，不新增常驻定时器或线程。

### 新增

- **F1 低电量提醒**（`src/LowBatteryAlert.cs`、`TrayContext.EvaluateLowAlerts`）：
  - 档位 35 / 30 / 25 / 20 / 15 / 10 / 5：每降 5% 提醒一次，同一档只提醒一次；电量回到 40% 以上重新生效；已上膛时首次读到低电也立即提醒一次；36~39% 不提醒也不上膛（防抖动）；充电中不提醒并重新上膛；未连接、无读数、阶梯设置有误、电压异常不评估。
  - **三档提醒方式**（设置 → 低电量提醒）：系统通知（默认，`NotifyIcon.ShowBalloonTip` 右下角系统气泡，不抢焦点、不绑点击动作）/ 仅托盘图标（不弹任何通知，靠图标变色与数字，静默记账）/ 关闭（不评估、不写状态）。
  - **全屏自动静默**（默认开，`src/FullscreenDetector.cs`）：前台窗口完全盖满所在显示器（全屏游戏 / 全屏视频）时到档不弹通知，也不记账——退出全屏后的下一次刷新补发一条当前电量；最大化普通窗口不算全屏。
  - 提醒状态存 `Runtime.<型号>.AlertStep`（0 = 已上膛，5..35 = 已提醒到的档位），重启不重复提醒；启动气泡「设备电量已在后台运行」同样遵守提醒方式与自动静默。
- **F6 唤醒 / 解锁 / 插拔后立即刷新**：订阅 `SystemEvents.PowerModeChanged(Resume)` 与 `SessionSwitch(SessionUnlock)`，`WM_DEVICECHANGE` 的设备节点变化（原有清探测缓存）也接入；统一经 `PostQuickRefresh` 回界面线程、500ms 防抖后刷新一次。复用同一个一次性定时器（触发后自停），退出时反订阅。
- **F10 设置页「导出诊断」**：左下角按钮，用运行中的服务同步扫一轮，生成与 `--once` 完全同格式的 `scan.txt`（优先 exe 同目录，不可写时退到 `%TEMP%\WirelessBattery-scan.txt`），并在资源管理器里选中该文件；正在刷新时提示稍后再试。`Program` 抽出 `BuildScanReport / ComposeScanReport / WriteScanReport` 供两条路径共用。
- **F14 托盘只显示已连接的设备**：右键菜单勾选项，隐藏「未连接但保留最后电量」的图标（已连接但暂无电量、默认模式下的旧行为不变）；点击立即按当前卡片重画托盘，写入 `TrayOnlyConnected`。
- **F24 托盘左键行为可选**：右键菜单「左键单击」子菜单（打开主界面 / 打开设置 / 立即刷新，勾选标记当前项），主图标与各设备图标左键/双击都遵循；写入 `TrayLeftClick`。
- **新配置键**（旧配置缺省即默认值，旧版程序忽略未知行）：`AlertMode`、`AlertSilentFullscreen`、`TrayLeftClick`、`TrayOnlyConnected`、`Runtime.<键>.AlertStep`。

### 工程

- 自检 161 → **219** 条：低电量状态机（档位映射、40→0 逐 1% 提醒点恰为 35/30/25/20/15/10/5、同档不重复、回升 40 重新上膛、36~39 不提醒不上膛、首次低电立即提醒、越界/脏状态）、提醒方式×全屏静默矩阵、全屏矩形判定（含最大化普通窗口不算）、新配置键往返与坏值回落、托盘过滤规则。
- 真机冒烟：`--once` 与 `--tray` 在 `%TEMP%` 副本中运行正常（exit 0 / 5 秒存活无 `crash.txt`），未触动用户 `bin\settings.ini`。

## 1.4.5 · 2026-12-27

第 0 批地基：修掉三处「不报错、但会慢慢坏掉」的隐患——扫描异常后监听线程停摆、配置写盘静默丢写、靠中文字符串判断状态；并让推标签自动出 Release。

### 修复

- **扫描中途抛异常后 GPW 被动监听永久停摆**：`BatteryService.Scan()` 原来在方法末尾才复位 `_scanActive`，一旦中途抛异常（`Settings.*`、蓝牙循环里的代码不在 `try` 内），它永远是 `true`——被动监听线程 `LinkLoop` 看到它就一直让路，`EndScan()` 不再清理过期缓存，挂起的 GPW 观测值也不落盘。现在扫描体包在 `try/finally` 里，收尾（`EndScan` → 启动延迟监听 → GPW 落盘 → 复位标记）各自 try/catch，异常时也一定执行。
- **配置写盘可能静默丢写**：扫描线程会改 `Runtime / Estimates / DiscoveredKeys / EnabledDevices / Probes` 等字典，而写盘 `ConfigStore.BuildLines` 在锁**外**枚举它们（字典边写边读会抛异常，被 `catch { return false; }` 吞掉）；旧的 `Flush()` 还先把 `_dirty` 清零再写，写失败这次改动就永远丢了。现在：
  - 所有字典读写走同一把 `AppSettings.SyncRoot`，`ProtocolRouter` 的探测缓存共用这把锁；
  - `ConfigStore.Save` 先在锁内拍快照再落盘（写文件的 `WriteSync` 单独持有，两把锁不嵌套）；
  - 挂起状态改成「变更版本号」：`SaveDeferred()` 每次 +1，写盘成功才推进已写版本，失败则下一轮 `Flush` 自动重试；
  - 设置页的整批勾选改走 `SetDevicesEnabled`，不再直接改字典字段；扫描线程里的 GPW 换算/观测整段放进配置锁。
- **状态判断不再比较中文字符串**：`ApplyMeasured` 原用 `detail == "罗技 HID++ 2.0"` 判「是不是罗技」（决定休眠不标未连接），徽标底色用 `IndexOf("双模")` 等对文案做匹配，K02BS 逻辑四处 `mode == "双模" / "蓝牙"`——改一个文案这些判断就静默失效。新增 `DeviceMode` 枚举（`src/DeviceMode.cs`）：卡片存 `ModeKind`、`Mode` 文案由枚举派生，罗技由调用方按设备类别显式传参，`BadgeBack` 按枚举取色。`Runtime.*.LastMode` 落盘格式不变（仍是中文），读回时解析为枚举。

### 工程

- 自检新增 37 条断言（共 **161** 条）：故障注入验证「扫描异常后 `_scanActive` 复位 + 清过期缓存 + 还能再次扫描」、写盘失败保持待写并可重试、并发读写压力（持续改字典 + 220 轮保存：不抛异常 / 不死锁 / 文件可解析 / 不残留 `.tmp`）、模式枚举往返与徽标配色映射、批量勾选不落盘。
- **推标签自动发布**：`.github/workflows/build.yml` 新增 `release` 任务——推 `v*` 标签时自动 `tools/pack.ps1` 打 zip、`tools/release-notes.ps1` 从本文件摘出对应小节作发布说明并附 SHA256，再用 `gh release create` 上传 zip（已存在则 `edit` + `upload --clobber`）。v1.4.4「README 让下 zip、Release 里却只有一个裸 exe」的不一致不再出现。
- 文档对齐事实：`docs/00-交接.md`（远端已同步、v1.4.4 已发布、自检条数）、`docs/02-决策记录.md`（新增 D19 配置锁与版本号 / D20 模式枚举）、`docs/03-回归清单.md`、`docs/04-发布到GitHub.md`（CI 自动发布）、`docs/05-版本与分支.md`。

## 1.4.4 · 2026-11-11

修复「设置 5 / 10 分钟刷新，实际仍每 30 秒刷一次」。

### 修复

- **充电时会强制缩短刷新间隔**：1.4.1 为了让充电百分比贴近 G HUB 的 30 秒步进，
  在 `SyncTimerInterval` 里加了「只要有设备在充电就把定时器压到 30 秒」，会完全无视用户设置
  （鼠标长期插着线时表现为永远 30 秒）。现改为只认设置值——充电模型本身按经过分钟数插值，
  采样间隔再长结果也不会错，只是更新粗一些。
- 主窗口状态栏新增「每 X 刷新」，一眼能看出当前生效的间隔。

## 1.4.3 · 2026-11-11

修复 GPW 充电中显示成「未知灰」的问题。

### 修复

- **充电态被当成「无电量」**：卡片和托盘的配色都把「充电中」排在「无电量 → 灰」之后，
  刚插线还没算出百分比时就会落进灰色。现在充电优先级最高，一律黄色：
  - `DeviceCard`：`m.Charging` 时 accent 强制为 `#FACC15`，覆盖低电红与未知灰；
  - `TrayColors.For`：先判 `Charging`，不再要求 `HasLevel`；
  - `TrayItem`：充电标记不再与 `HasLevel` 相与，图标直接画两根黄横杠。
- **被动推送帧丢了充电标志**：设备主动上报 0x1001 电压时不发请求，原来只取了电压值，
  `Charging` 一直是 null，于是插着电也按放电口径算。现在解析帧里的状态位（`f[6]` 的 0x80）
  并带进结果；状态翻转时写一行日志（「设备推送电压帧 … mV，状态位 …，判定 充电中/放电中」）。
- **被动路径读不到设备 PID**：充电期间设备持续推送、程序从不主动发请求，PID 缓存一直为空，
  电池模型退化成通用曲线。现在被动路径发现无 PID 缓存时补读一次（每会话每型号一次）。
- **充电时不再用 0% 起底**：平台区（≥4.1V）没有放电基准时，时间表没法从 0 累加，
  以前会从 0% 慢慢爬。现在直接返回「无值」，卡片显示 `—` + 充电中，不编造数字。

## 1.4.2 · 2026-11-11

托盘电量图标改为七段数码管字形，配色与尺寸规则对齐需求。

### 变更

- **图标字形换成七段数码管**：每段两端各切 45° 收成 90° 尖角，相邻段的尖角朝同一交点
  收拢、彼此只隔 1px——贴合处中间空出一个小孔，四个尖角分列其上下左右。取代原来的
  「圆角色块 + 白色数字」。
- **≥ 99% 显示 `FC`**（Fully Charged），不再显示 100；未知电量显示一条横杠；
  充电中显示两根并排的横杠（原来是把数字整块换掉）。
- **配色统一**：鼠标绿 `#22C55E`、耳机蓝 `#3B82F6`、电量 < 30% 红 `#F04438`、
  充电中黄 `#FACC15`；`FC` 不单独着色，跟随设备默认色。
- **主程序托盘图标改为软件自带图标**，不再占用数字；电量只出现在各设备图标上。
- **图标内置 16 / 20 / 24 / 32 四种尺寸**（32bpp DIB 帧的 ICO），系统按当前 DPI 与任务栏
  图标大小设置取最清晰的一档，不再由 32px 位图硬缩放。

### 新增

- `tools/IconPreview.cs` + `tools/preview-icons.ps1`：反射调用 `IconFactory`，把真实生成的
  托盘图标导出成 `docs/tray-icon-actual.png`，改字形/配色后可一键复核。

### 修复

- 旧图标每轮刷新都 `GetHicon()` 建新句柄，长跑会累积 GDI 对象；现在改用托管 `Icon`，
  新旧实例正常 Dispose。

## 1.4.1 · 2026-11-11

对齐罗技 G HUB 网页版（ghub.logitechg.com.cn）对 GPW 电量的识别与显示口径。

### 变更

- **电量换算改用设备级曲线**：先读 HID++ `0x0003` 的 modelId（设备 PID），再按 PID 查内置电池模型。
  数据直接取自 G HUB 网页版用的 `/depots/<model>/battery.xml`——「时间 / 电压 / 累计放电 mWh」
  的能量表，按总能量归一得到 电压→剩余电量，与网页版同一份数据、同一套算法。
  查不到 PID 时才回落到原来的 10 点通用锂电曲线。
- **充电时数字继续推进**：以前一插线就冻结在「上次估算值」。现在平台区以下用充电曲线，
  进入平台区（GPW 4100 mV）后改用充电时间表按分钟推进，并按 `gap_fill_speed`
  （0.835%/30 秒）限制爬升速度，不会插上电瞬间跳二十个点。
- **充电期间刷新间隔缩到 30 秒**：与充电时间表的 30 秒一格对齐；放电/休眠恢复用户设定值。
- **有设备曲线时停用锚点校准**：曲线已按这颗电池标定过，不再提示「锚点可调到 X mV」，
  也不再把观测值写回配置。
- 卡片状态行标明当前用的是「设备曲线」还是「通用曲线」。
- **「电压设置」改为「显示设置」**：设备曲线型号下，锚点/中段偏移/自动校准/观测建议整行收起，
  4 个滤波参数合并为「显示灵敏度」三档——稳定 5/0.15/3%/80mV、标准 3/0.25/2%/50mV、灵敏 1/0.5/1%/30mV，
  窗口内只保留这一项的说明；旧版遗留的手调值按「标准」显示，保存前不改写配置。

### 修复

- **设备 PID 解析偏移**：`0x0003` 的规范位在 GPW 上返回 `0x9490`（不是设备 PID），真正的 `0x4079`
  在 capabilities 之后。改为在整段载荷里优先取能对上曲线表的 ID，否则会静默回落到通用曲线。
- **低压区系统性高报**：旧通用曲线在 3.70 V 给 35%，设备曲线给 16%（差 19 个百分点），
  3.65 V 时旧实现 28% 而实际只剩 5.7%——会出现「显示两成多电、鼠标直接关机」。
  3800 mV 处两者接近（49% vs 47%），偏差集中在 3.60~3.78 V 这段续航末段。

### 已知限制

- 只覆盖 6 个带电压曲线的型号：`0x4079` PRO Wireless、`0x407F` G502 LS、`0x4086` G703 LS、
  `0x4087` G903 LS、`0x4053` G903、`0x4070` G703；其余罗技型号仍走通用曲线。
- `0xC082` 被 G403 有线/无线共用且两版曲线不同，故意不收录，避免套错电池。
- 曲线靠日志复算，若固件对电压做了量化（只报 100 mV 整数倍），平台区精度仍受限于固件。

## 1.4.0 · 2026-10-30

本版把 2026-10-26 ~ 10-27 分八轮完成的优化正式归版，并补齐了工程护栏。

### 新增

- **单实例守护**：命名互斥 + 命名事件转发；第二次启动只把「显示窗口 / 打开设置」交给已有实例。
- **自启入口审计**：每次启动核对计划任务 / 启动文件夹 / VBS / 注册表入口是否指向当前 exe，
  不符按优先级静默重写（先建新后清旧），结论写入状态栏。
- **协议路由缓存**（`Probe.*`）：首次探测、之后按型号直读；成功缓存随 `bcdDevice` 指纹失效，
  未识别负缓存 30 分钟，超时不写负缓存。
- **勾选门控**：未勾选的型号不读电量、不开句柄、不跑阶梯、不出卡片；取消勾选暂停阶梯计时。
- **蓝牙阶梯五段权重**：`100-80 / 80-60 / 60-40 / 40-20 / 20-0` 可自定义，按总和归一化。
- **罗技电压路径**：`0x1001` → 曲线换算 + 中值滤波 + EMA + 滞回 + 只降不升，充电态隔离；
  另有只读监听线程接收设备主动推送的电压通知。
- **设备重命名**：卡片上「重命名」，只影响显示，不参与识别。
- **配置层 `ConfigStore`**：ini 读写、旧配置迁移、原子写、型号级键白名单收敛到一处。
- **构建脚本增强**：`-Version` 写回版本号、`-Clean`、`-Strict`（warnaserror）、
  生成 `bin/build-info.txt`（版本 / 时间 / commit / SHA256）。
- **纯逻辑自检**：`tests/SelfTest.cs` + `tests/run-tests.ps1`，70 项断言覆盖阶梯算法、
  电压换算与滤波、配置往返、键名白名单、设备名清洗。

### 变更

- **GPW 充电时不再丢数字**：以前一插线主数字就变成「充电中」，看不到充到多少；
  现在保留上一次的估算百分比，充电状态放在状态行。
- **GPW 卡面小字改为电压值**（如「电压 4050 mV」）；观测最高/样本数这类校准信息移到「电压设置」窗口，
  只在真的可以下调锚点时在卡上提示一次。

- **移除 K02BS「宽松口径」开关**：只有接收器在线时一律判「未确认」，不再提供“也算已连接”的选项
  （旧配置里的 `K02BSSoleDongleAsConnected` 键会被忽略并在下次写盘时消失）。
- **阶梯设置页重排**：整页统一成 4 列网格——「满电使用时间」与五行权重框同列同宽、左边缘对齐；
  占比与预估时长改为右对齐数字列（单位「小时」提到表头），表头与数值同边对齐。
- **关机期间暂停阶梯计时**：蓝牙链路不通（关机或只有接收器在线）时暂停「已保持」计时，
  重连时把暂停时长补回去。此前关机一夜再开机，主数字会按墙钟白掉几格（实测 11 小时掉 4%）。
  代价：只用 2.4G 时状态长期「未确认」，估算停在原地（没有新阶梯上报，冻住比下滑更接近事实）。
- 阶梯设置窗口：五个权重输入框原先挤在一行（约 540px 超出 456px 可用宽度）互相压盖、
  下面的占比与时长单行放不下后半截——改为逐行填写（见上条「阶梯设置页重排」）。
- 运行时状态（最后电量、连接状态、双模快照）改为**合并写**：最多每 20 秒落盘一次，退出时冲刷，
  不再每轮刷新重写整个 `settings.ini`。
- 托盘图标句柄**换下来即销毁**，不再累积到退出（长跑不再增长 GDI 对象）。
- 崩溃转储 `crash.txt` 超过 64 KB 先清空再写。
- 托盘探针改用专用 tooltip「设备电量托盘检测」，清理注册表残留时不再依赖通用串。
- 第二实例无法唤出主实例时（多为权限倒挂）弹一次说明，不再静默退出。
- `SetDeviceEnabled` 会自动补一条「已发现」，避免勾选状态写不进配置文件。

### 修复

- **换电脑后凭空多出设备卡**：`settings.ini` 是便携的，拷到另一台电脑会把上一台的
  「最近见到」带过来，从而出现一张永远「未连接」的卡片。现在配置文件记机器指纹（机器名短哈希），
  指纹不符就清空「最近见到」，只有本机真的枚举到过的设备才出卡。
- **GPW 缓存卡丢失「电压设置」入口**：判断设备键时只认下划线写法（`046D_C539`），
  而实际键是冒号写法（`046D:C539`），导致启动阶段恢复的 GPW 卡片没有入口。

- **K02BS 关机后仍显示「双模 · 已连接」**（两层根因，均已修）。
  ① 接收器四个音频端点里，`ff=1`（扬声器）与 `ff=4`（麦克风）**恒定 `0x1`**，
  旧实现把它们也算作「激活」，判定恒为已连接；实测只有 `ff=3`（A2DP）/`ff=5`（HFP）
  随蓝牙链路在 `0x1`↔`0x8` 翻转。
  ② 更隐蔽的一层：**Windows 在设备断开后不会清掉 HFP 电量属性**，关机状态下仍读到 80%，
  于是「有电量属性」被当成连接证据。
  现在蓝牙链路只认两路独立证据（`ff=3/5` 端点激活，或 `bthprops` 的 `fConnected`），
  电量仅在已确认连接时采用；只有接收器在线时显示「未确认 · 接收器在线」并保留最后电量
  严格口径下立即生效，不再等 90 秒宽限。
- 删除启动时按进程名强杀 `WirelessBattery*` 的逻辑：会误伤用户另存的调试副本，
  而多开本来已由命名互斥挡住。

### 文档

- README / 使用说明 / 验收口径按实现重写，纠正四处漂移：
  计划任务直调 exe（非 .cmd）、K02BS 判据为「任意激活的 K02BS 音频端点」（非 formfactor 3/5）、
  断连为「10.5 秒重试 + 2 次漏拍且 ≥90 秒确认」（非 10 秒）、崩溃时确实会写 `crash.txt`。
- 新增 `docs/02-决策记录.md`、`docs/03-回归清单.md`、`settings.example.ini`。

### 已知限制

- K02BS 只走 2.4G（不开蓝牙）时，程序无法证实耳机是否开机，默认显示「未确认 · 接收器在线」；
  接收器与 HID 都不回报 2.4G 链路状态。
- 罗技本体 `046D:4079`（`HID VHF Driver`，`out=0`）无法读数，只能经接收器取。
- 同型号多设备共用一张卡与一个显示名。

## 1.3.0 · 2026-10-24

- 蓝牙阶梯「上报值校验 + 时间推算」；K02BS 双模识别；断开保留最后电量；
  托盘数字图标与颜色规则；计划任务自启与 SmartScreen 规避链路。

## 1.2.0 及更早

- 早期版本，MCHOSE Feature `0x11/0x06` 读取、单设备卡片、基础托盘。
