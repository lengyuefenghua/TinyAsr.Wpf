# 开发与架构说明

本文面向想阅读源码、二次开发或参与贡献的人。使用说明见 [USAGE.md](USAGE.md)。

## 1. 技术栈与约束

- **平台**：Windows 10/11 x64，.NET Framework 4.7.2，WPF（同时用到少量 WinForms 的 `NotifyIcon` 托盘）
- **语言**：C# 7.3
- **依赖**：仅 .NET Framework 自带程序集（`PresentationCore` / `PresentationFramework` / `WindowsBase` / `System.Windows.Forms` / `System.Drawing` / `System.Web.Extensions` / `System.Net.Http` / `System.IO.Compression`），**零 NuGet 包**
- **原生依赖**：`native/tinyasr.dll`（x64 C API，来自 `dkaraush/tinyasr`），通过 P/Invoke 调用
- **Wind32 互操作**：全局低级键盘钩子、`SendInput`、剪贴板、`waveIn` 录音、窗口样式与置顶定位等，集中在 `Native/` 与各 Service 中
- **界面**：手写 XAML + `Themes/Styles.xaml`，像素方块风；所有纹理、Logo、图标由 `DrawingBrush` / `Geometry` / `System.Drawing` 代码绘制，不引入图片或字体文件

## 2. 环境准备

1. Windows 10 / 11 x64
2. [.NET SDK](https://dotnet.microsoft.com/download)（仓库在 10.0.x 上验证过）
3. [.NET Framework 4.7.2 Developer Pack](https://dotnet.microsoft.com/download/dotnet-framework/net472)
4. Windows SDK 自带的 `PresentationFramework` 等引用由 Developer Pack 提供

## 3. 构建与运行

在仓库根目录执行：

```powershell
# Debug 构建
dotnet build src\TinyAsr.Wpf\TinyAsr.Wpf.csproj -c Debug -p:Platform=x64

# Release 构建
dotnet build src\TinyAsr.Wpf\TinyAsr.Wpf.csproj -c Release -p:Platform=x64

# 启动（不要用 dotnet run 启动 GUI）
Start-Process src\TinyAsr.Wpf\bin\x64\Debug\net472\TinyAsr.Wpf.exe
```

- 构建输出目录：`src\TinyAsr.Wpf\bin\x64\<Configuration>\net472\`，其中包含 `TinyAsr.Wpf.exe`、`TinyAsr.Wpf.exe.config` 与 `tinyasr.dll`。
- 发布时至少需要分发 `TinyAsr.Wpf.exe`、`TinyAsr.Wpf.exe.config`、`tinyasr.dll` 三个文件。
- 模型不随仓库分发，首次运行后在程序内下载。

## 4. 目录结构

```text
TinyAsr.Wpf/
├─ .github/
│  ├─ workflows/build-release.yml  GitHub Actions：构建、自测、打标签自动发布 Release
│  └─ release-notes.md            Release 说明模板
├─ LICENSE                         GPL-3.0 全文
├─ THIRD-PARTY-NOTICES.md         版权、第三方组件与商标声明
├─ CHANGELOG.md                   按版本维护的变更日志（Release 正文来源）
├─ README.md                      项目首页
├─ docs/
│  ├─ USAGE.md                    用户手册
│  └─ DEVELOPMENT.md              本文件
├─ native/
│  ├─ tinyasr.dll                 tinyasr C API（x64，GPL-3.0-or-later，来源提交 39021c53）
│  └─ tinyasr.sha256              DLL 校验值
├─ src/TinyAsr.Wpf/
│  ├─ App.xaml(.cs)               应用入口、单实例互斥、自动提权重启、自启动静默启动、全局异常兜底
│  ├─ MainWindow.xaml(.cs)        主窗口：标题栏、导航、状态、设置/声库/听写页
│  ├─ MainWindow.Dictation.cs     像素声纹、录音视觉状态、识别提交、记录列表、注入
│  ├─ MainWindow.Models.cs        声库：模型列表、下载/校验/加载、VAD 管理
│  ├─ MainWindow.Onboarding.cs    首次使用引导向导、听写页未就绪引导卡片、环境下载编排
│  ├─ OverlayWindow.xaml(.cs)     悬浮识别条：红石/石头方块、方头声纹、像素聊天气泡
│  ├─ UpdateWindow.xaml(.cs)      检查更新弹窗：更新说明、打开发布页、立即更新（下载/校验/重启）
│  ├─ AdminPromptWindow.xaml(.cs) 向管理员窗口输入被拦截时的一次性提示窗（一键以管理员身份重新启动）
│  ├─ Models/
│  │  ├─ AppSettings.cs           用户设置读写（%AppData%\TinyAsrWpf\settings.json）
│  │  ├─ OnboardingPolicy.cs      首次引导的纯逻辑判断（是否需要准备环境 / 弹向导 / 自动标记）
│  │  ├─ ModelCatalog.cs          内置模型目录与下载候选地址
│  │  ├─ ModelDownloader.cs       HTTP 下载、进度、取消、.part 清理
│  │  └─ ModelStore.cs            模型发现、解压缓存、校验
│  ├─ Services/
│  │  ├─ TriggerService.cs        WH_KEYBOARD_LL / WH_MOUSE_LL 全局触发键状态机
│  │  ├─ AudioCapture.cs          winmm waveIn 录音（16 kHz / 单声道 / 16-bit / 640 样本帧）
│  │  ├─ AsrEngine.cs             tinyasr 会话封装（后台单线程）
│  │  ├─ TextInjector.cs          剪贴板粘贴 / Unicode 逐字 / 仅复制
│  │  ├─ TrayService.cs           托盘图标与右键菜单（NotifyIcon：显示 / 听写 / 检查更新 / 退出）
│  │  ├─ UpdateChecker.cs         GitHub Releases 最新版本检查、更新 zip 下载与 SHA-256 校验
│  │  └─ StartupService.cs        管理员检测、开机自启（登录任务 / HKCU Run 启动项）
│  ├─ Native/
│  │  ├─ TinyAsrNative.cs         tinyasr.dll P/Invoke 封装
│  │  └─ Win32.cs                 user32 / kernel32 P/Invoke 与前台窗口信息
│  ├─ Assets/app.ico              自绘像素麦克风方块应用图标（多尺寸，脚本生成，嵌入 exe 并作窗口图标）
│  ├─ Themes/Styles.xaml          像素风资源字典：纹理、配色、图标、控件模板
│  ├─ app.manifest                DPI 感知（PerMonitorV2）等
│  └─ TinyAsr.Wpf.csproj          工程文件（SDK 风格，net472，x64；ApplicationIcon 指向 Assets\app.ico；生成时复制 TinyAsr.Updater.exe）
├─ src/TinyAsr.Updater/
│  ├─ Program.cs                  更新器入口：参数解析、等待主程序退出、按需 UAC 提权、重启（保持原权限级别）、错误提示与 update.log
│  ├─ UpdateApplier.cs            更新核心：SHA-256 / 版本 / zip 路径与目录校验、解压、备份覆盖、失败回滚、清理临时/备份/zip
│  ├─ app.manifest                asInvoker（需要时通过 runas 提权）
│  └─ TinyAsr.Updater.csproj      独立更新器工程（WinExe，net472，x64，零第三方依赖）
├─ tests/EngineSmoke/             控制台自测（engine / inject / trigger / download / commit / onboarding / update / updater / overlay / hud / mic）
├─ scripts/
│  ├─ capture-window.ps1          用 PrintWindow 抓取主窗口截图
│  ├─ package-release.ps1         从 Release 构建输出生成免安装 zip 与 .sha256
│  ├─ generate-app-icon.ps1       从 16×16 像素母版生成多尺寸 Assets\app.ico
│  ├─ get-release-notes.ps1       按版本从 CHANGELOG.md 提取更新内容并拼接通用 Release 说明
│  └─ tts-test.wav                引擎离线测试语音
└─ design/                        当前版本的真实界面截图
```

## 5. 架构总览

```text
┌────────────────────────────── WPF UI 线程 ──────────────────────────────┐
│ MainWindow（听写/声库/设置）   OverlayWindow（透明置顶悬浮条）  TrayService │
│        │ 命令                           ▲ 事件 / 状态                    │
│        ▼                                │                                │
│  AsrEngine（命令队列）◄───────────────┘                                 │
└────────┬────────────────────────────────────────────────────────────────┘
         │ BlockingCollection<Action>（所有 tinyasr 调用都在引擎工作线程）
         ▼
   tinyasr-engine 线程：LoadFile / SessionNew / SessionPush / SessionFinish / SessionFree
         ▲
         │ 640 样本 float 帧（40 ms）
   AudioCapture（waveIn 回调线程）
```

其他后台线程：

- **tinyasr-keyhook**：`SetWindowsHookEx(WH_KEYBOARD_LL)` 低级键盘钩子，维护触发键状态并通过事件通知 UI；
- **tinyasr-trigger**：空格长按阈值计时等；
- **tinyasr-injector**：STA 线程，负责剪贴板写入、`SendInput` 与剪贴板恢复。

### 5.1 识别会话（AsrEngine）

- 所有原生调用（加载/会话/推帧/finish/释放）都串行在唯一的引擎线程上，UI 线程只通过 `Post(...)` 投递命令。
- **录音帧原样送入**：`PushAudio` 把每一帧 40 ms 音频直接传给 `tinyasr_session_push`，应用层不截断任何静音、不跳过 `finish`、也不按时间重叠去重。
- **分句与去重交给引擎**：tinyasr 内部使用 Silero VAD 判断语音/停顿（约 0.48 s 静音时根据 end-of-turn 结果落句，长停顿兜底），流式与重解码的重复词、静音无文本片段也由引擎自身处理。
- **音尾幻觉过滤（仅在输出端）**：引擎的流式模型偶尔会在说完后的尾静音里再多吐一个词（例如“好了，下一个吧”被定稿成“好了，下一个吧，好。”）。`UpdateVoiceTracking` 用自适应 RMS 门限只统计“最后说话时刻”，`FilterWords` 丢弃词起点晚于“最后说话时刻 + 0.35 s”的词；音频仍完整送入引擎，正常语音与叠词（如“谢谢”）的词起点在说话区间内，不受影响。
- **语气词过滤（输出端，可开关）**：`RemoveFillers` 对词元去掉首尾标点后的核心判断：
  - 核心是单字：`嗯 恩 呃 唔 额 哦 噢 喔 哎 唉` 视为停顿词删除；单个 `啊` **保留**（通常作句尾语气词，如“好啊”）；
  - 核心长度 ≥ 2 且所有字都在 `嗯 恩 呃 唔 额 哦 噢 喔 哎 唉 啊` 中（如 `嗯嗯`、`啊啊`、`嗯啊`）→ 删除；
  - 被删词位于句末且带有 `。！？` 等句末标点时，把标点补回前一个保留词；整句只剩语气词则不会触发 Commit。
  - 包含实词的词元（“金额”“好啊”）核心含非语气字，不会被误删。开关对应 `AppSettings.FilterFillers` → `AsrEngine.FilterFillers`，修改立即生效。
- **松开即 `finish`**：`EndSession(cancel=false)` 总是调用 `tinyasr_session_finish` 冻结最后一句并收尾；`cancel=true` 时直接释放会话、不产生任何输出。
- **事件映射**：
  - `commit` → `CommitReceived(words)`：已定稿文本，主窗口切入记录并注入目标窗口，同时作为独立一行追加到悬浮条气泡；
  - `partial`（`open` + `tail`）→ `PartialReceived(text)`：实时替换主窗口副标题，并显示在悬浮条气泡里所有已定稿行之后；
  - `replace` 仅在加载 tinypar 段落模型时出现，本程序未加载，忽略；
  - `eou` 由引擎内部使用，不直接暴露。

> 早期版本曾在应用层截断 0.6 s 之后的静音并跳过 `finish`，用来压制静音幻觉；实测这会破坏引擎的停顿判句（引擎要求约 0.48 s 静音），导致停顿后不识别、长句后半段漏识别与精度下降。现已改为音频完整送入、松开总是 `finish`，只在输出端保留“丢弃落在尾静音里的词”这一条过滤。`tests/EngineSmoke` 中的 34 秒多停顿音频回归验证按句依次输出 4 条完整结果；短句“好了，下一个吧”+2 秒静音回归验证不会再多出“好”。

### 5.2 全局触发键（TriggerService）

- 使用 `WH_KEYBOARD_LL` 低级钩子监听全局按键。
- 触发键：四个预设（右 Ctrl `rctrl`、右 Alt `ralt`、菜单键 `VK_APPS` `menu`、空格长按 `space`）+ 自定义按键 `custom`。
- 自定义按键：`TriggerService.CustomVk`（虚拟键码）与 `Trigger == "custom"`；`IsCustomKeyAllowed(vk)` 只接受非字符键盘键与鼠标键：F1–F24（0x70–0x87）、Insert、Home、End、PageUp、PageDown、Pause、ScrollLock、CapsLock、左 Ctrl、左 Alt、左 Shift、右 Shift，以及鼠标中键 `VK_MBUTTON = 0x04`、侧键 1 `VK_XBUTTON1 = 0x05`（后退）、侧键 2 `VK_XBUTTON2 = 0x06`（前进）（Esc、空格、回车、字符键、鼠标左/右键不允许，避免占用正常输入）。按住开始、松开结束，钩子同样吞掉该键的 down/up/自动重复；`VkFor` / `Tick` 同时比较触发模式和键码，切换自定义键时重置状态机。显示名由 `KeyDisplayName(vk)` 生成（如 `F8`、`PageDown`、`左 Ctrl`、`鼠标侧键 后退`、`鼠标侧键 前进`、`鼠标中键`）。
- 鼠标键：与键盘钩子同一钩子线程安装 `WH_MOUSE_LL`（`HookProcMouse`）：`WM_XBUTTONDOWN/UP` 按 `mouseData` 高字区分 XBUTTON1/2（映射到 0x05/0x06），`WM_MBUTTONDOWN/UP` 映射到 0x04；仅当 `Trigger == "custom"` 且 `CustomVk` 等于该鼠标键时吞掉事件并转发给状态机，其余鼠标事件原样放行（未设为触发键时浏览器后退/前进、中键自动滚动均不受影响）。按住鼠标触发键期间**左键点击被忽略（不取消）**，方便把光标点进目标编辑框；右键 / 其它鼠标键由 `MousePressed(excludeVk, ignoreLeft)`（`GetAsyncKeyState` 0x01–0x06）判定为组合操作取消；按键盘键由 `HandleKey` 的 `CancelByChord` 取消。键盘触发键（右 Ctrl / 右 Alt / 菜单键 / 空格）按住期间点击任何鼠标键仍会取消。钩子线程退出时同时 `UnhookWindowsHookEx` 两个钩子；鼠标钩子安装失败不影响键盘触发。
- 按键捕获：`BeginCapture()` 后键盘钩子吞掉所有按键，鼠标钩子只吞掉侧键/中键（左/右键与滚轮保持正常，仍可点击界面按钮或再点按钮取消），把 keydown 的虚拟键码写入 `_captureVk`，管理线程通过 `KeyCaptured` 事件发给 UI（Esc = `VK_ESCAPE`，由 UI 判定取消）；捕获保持到调用 `CancelCapture()` 为止，期间不处理正常触发事件。设置页「设置按键… / 按下新按键…」→ `BeginTriggerCapture` / `OnTriggerKeyCaptured` / `CancelTriggerCapture` 管理 `_capturingTrigger` 状态：按 Esc 取消并恢复原单选项；按不支持的键只提示、继续等待；按允许的键盘键或鼠标键写入 `CustomTriggerVk` 并立即生效。
- 触发键在按住期间被钩子**吞掉**，不会传给目标窗口。被吞掉的键不会更新 `GetAsyncKeyState`，所以按住状态完全由钩子的 down/up 事件维护（`_triggerHeld`），并用 `_lastTriggerDownTick` 区分系统自动重复与新一次按下。
- 长按空格：短按会重新注入一个空格；超过阈值（默认 350 ms）则开始听写，松开结束；期间的重复按键被吞掉。
- 组合键取消：按住触发键期间检测到其他键按下或鼠标点击（通过钩子与鼠标按键状态）则取消本次听写；例外：自定义鼠标触发键按住期间左键点击不取消（用于聚焦编辑框 / 放置光标）。
- 默认忽略带 `LLKHF_INJECTED` 标记的注入事件，避免本程序自己的 `SendInput` 触发误判。
- 自动化测试时可在启动前设置环境变量 `SUISHENG_TEST_INJECTED=1`，让程序接受注入的按键；普通使用不要设置。`EngineSmoke trigger` 自测即在该模式下验证：自定义 F8 按住/松开、捕获 F9 与 Esc、切换为 F9 后 F24 不触发；以及自定义鼠标侧键 1 按住/松开、捕获鼠标侧键 2（`0x06`）不触发听写、自定义鼠标中键按住/松开。

### 5.3 音频采集（AudioCapture）

- `waveInOpen` + `CALLBACK_FUNCTION`，16 kHz、单声道、16-bit PCM，每帧 640 样本（40 ms）。
- 默认设备（`WAVE_MAPPER = -1`）或指定设备索引；`GetDevices()` 通过 `waveInGetNumDevs` / `waveInGetDevCapsW` 枚举设备（`WAVEINCAPS.szPname` 最长 31 字符）。
- `Start(deviceIndex, out error)` 打开采集；`Restart(deviceIndex, out error)` 先停止并清理当前句柄再按新设备重开，用于设置页切换麦克风。
- 设置里保存 `MicrophoneIndex` 与 `MicrophoneName`：启动时优先按索引+名称匹配，失败则按名称匹配；都找不到或打开失败时回退到 `-1`（系统默认）并提示。
- 缓冲区通知 `MM_WIM_DATA = 0x3C0`，回调中把已 prepare 的缓冲区重新 `waveInAddBuffer` 复用。
- 每个缓冲区转为 `float[]`（-1..1）后交给 `AsrEngine.PushAudio`，同时计算 RMS 提供给悬浮条声纹动画。
- 设备不可用或打开失败时返回错误信息，界面提示并保持就绪/错误状态。

### 5.4 文本注入（TextInjector）

- **权限模型**：程序默认以标准权限运行（`AppSettings.RunAsAdmin` 默认 `false`，旧配置已保存的值不改写）。「剪贴板粘贴」发送 `Ctrl+V` 与「直接打字」发送 Unicode 都通过 `SendInput` 注入，目标窗口以管理员身份运行而本程序是标准权限时，Windows UIPI 会拦截（`ERROR_ACCESS_DENIED`）；只有「仅复制到剪贴板」不发送按键、不受此限制。
- **提权检测**：`Native/Win32.cs` 新增 `IsCurrentProcessElevated` / `IsProcessElevated(pid)` / `IsForegroundWindowElevated`，用 `OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION)` + `OpenProcessToken(TOKEN_QUERY)` + `GetTokenInformation(TokenElevation)` 判断令牌是否已提权（无法查询时按 false 处理，交给 `SendInput` 结果兜底）。
- **剪贴板粘贴（paste）**：发送前先做提权预检（目标已提权而本程序标准权限 → 直接返回 `PermissionDenied`，不读写剪贴板）。正常路径在 STA 线程里读取原文本、写入识别文本（`Clipboard.SetDataObject(text, true)`，按 25 ms 间隔最多重试 24 次，覆盖输入法 / 浏览器 / 剪贴板历史短暂占用 `CLIPBRD_E_CANT_OPEN` 的情况），等 30 ms 后发送 `Ctrl+V`（`SendInput`，同时填虚拟键码与 `MapVirtualKey` 扫描码，并校验 `SendInput` 返回值：`ERROR_ACCESS_DENIED` 归为 `PermissionDenied`，其它错误抛失败），等待约 380 ms 让目标程序处理完粘贴消息后再恢复原剪贴板文本——只在剪贴板里仍是本次写入的文本时才恢复，避免过早恢复导致目标程序粘贴到旧内容，也避免覆盖用户期间新复制的内容；连续听写通过队列顺序执行。
- **直接打字（keysym）**：发送前同样做提权预检；使用 `SendInput` 的 `KEYEVENTF_UNICODE` 逐字发送并处理换行/代理对，每批校验 `SendInput` 返回值（`ERROR_ACCESS_DENIED` → `PermissionDenied`）。
- **仅复制（clipboard）**：只写剪贴板，不做提权检测。
- **结构化反馈**：`TextInjector.Feedback` 事件参数为 `InjectFeedback { Outcome: Typed | Copied | PermissionDenied | Failed, Message, Method, Text, RecordText }`，在注入线程触发。`MainWindow.Dictation.cs` 的 `Engine_CommitReceived` 入队时传入原始识别文本 `RecordText`；`MainWindow.xaml.cs` 的 `HandleInjectorFeedbackOnUi` 在 UI 线程处理：
  - `Typed`：主窗口可见时 Toast「已输入到：…」；记录保持「已输入」。
  - `Copied`：Toast「已复制到剪贴板」。
  - `PermissionDenied`：`UpdateTranscriptTag(RecordText, "未输入·需管理员")`（标签改用警告色；反馈可能比记录条目先到 UI 线程，此时暂存 `_pendingInjectTags` 由 `AddTranscriptItem` 补上），置 `_adminNeededReminder = true` 让「设置 → 启动与权限」显示提示条与「以管理员身份重新启动」按钮，主窗口可见时 Toast、隐藏在托盘时托盘气泡，并调用 `ShowAdminPromptOnce()` 弹出 `AdminPromptWindow`（每次运行只弹一次；`RelaunchRequested` → `PerformRelaunchAsAdmin()`，窗口内文案会根据 `AutoStart` 说明开机自启无需重设）。
  - `Failed`（如剪贴板占用、其它 SendInput 错误）：记录标签改为「未输入」（警告色），主窗口可见 Toast / 隐藏时托盘气泡显示失败原因；不弹管理员提示窗。
- **已知限制**：只能检测权限拦截与 `SendInput` 失败；如果 `SendInput` 已成功但目标程序自己忽略 `Ctrl+V`（焦点不在编辑框、游戏屏蔽按键等），程序无法得知，仍会显示「已输入」。
- 主窗口注入前判断焦点是否在本程序（`Win32.IsForegroundSelf()`），是则只记录为「仅预览」不注入。
- `AppendSpace` 为真且末尾不是 `。？！.!?` 时追加一个空格。

### 5.5 悬浮识别条（OverlayWindow）

- 无边框透明置顶窗口：`AllowsTransparency=True`、`WindowStyle=None`、`ShowInTaskbar=False`、`Focusable=False`、`IsHitTestVisible=False`。
- `SourceInitialized` 时设置 `WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE`，保证鼠标穿透、不抢焦点、不进 Alt+Tab，`Ctrl+V` 始终落在原目标窗口。
- **740 宽透明画布、默认高 300**（`SizeToContent=Manual`）：麦克风方块固定在底部居中；气泡通过 `BubbleHost Margin="0,0,0,-28"` 叠在方块上方。文本不再限制两行或省略号：`BubbleText` 去掉 `MaxHeight` / `TextTrimming`，定稿句子逐行累积、当前实时文本跟在最后一行；`FitWindowHeight()` 在每次文本变化后 `UpdateLayout()` 读取 `BubbleHost.ActualHeight`，内容超过默认高度时把窗口 `Height` 向上扩展（上限为当前前台窗口屏幕工作区高度），再 `Reposition()` 重新贴底——麦克风屏幕位置保持不变，宽度始终 740；内容减少或会话结束时恢复 300 高。
- 定位：`Reposition()` 根据 `GetForegroundWindow()` 找到目标窗口所在屏幕（`Screen.FromHandle`），用 `SetWindowPos(HWND_TOPMOST, SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOOWNERZORDER | SWP_NOSENDCHANGING)` 把麦克风底边放到工作区底边上方 90 DIP（DPI 按 PerMonitorV2 换算）。
- 置顶保持与前台跟随：33 ms 计时器每 tick 调用 `TrackForeground(now)`：前台窗口变化时立即 `Reposition()` 到新前台窗口所在屏幕（自带重新 `HWND_TOPMOST` 且不激活），其余时间每约 400 ms 用 `AssertTopmost()` 执行 `SetWindowPos(HWND_TOPMOST, 0,0,0,0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOOWNERZORDER | SWP_NOSENDCHANGING)` 重新压到置顶带最上层，防止被其它置顶窗口在两次切换之间盖住；`DpiChanged` 时在布局刷新后重新定位。`SetWindowPos` 全程带 `SWP_NOACTIVATE`，不调用 `Activate()`，不改变 `WS_EX_*` 样式，保证仍不抢焦点、鼠标穿透、不进 Alt+Tab，`Ctrl+V` 始终落在原目标窗口（独占全屏与 UAC 安全桌面仍是系统限制）。
- 动画：33 ms `DispatcherTimer` 仅在显示时运行。`LevelProvider` 提供实时 RMS；说话检测使用自适应底噪门限（`max(0.002, noiseFloor*2)`），收到实时文字时还会强制点亮 550 ms；左右各三道方头弧线按相位依次律动，缩放与透明度随能量变化。
- 方块视觉：16×16 像素平铺画刷，录音中为红石红、松开/会话结束为石头灰，麦克风图标颜色随之切换；录音中途的定稿不会提前变灰。
- 文本生命周期（`Commit` 与 `Complete` 职责分离，并在一次会话内累计全文）：
  - 会话内有 `_finalLines`（已定稿句子列表）与 `_partialText`（当前未定稿句）；`ComposeBubbleText()` 把定稿句子用换行拼接，当前实时文本接在最后一行（`已定稿句1\n已定稿句2\n当前实时句`），`RenderBubble()` 负责更新 `BubbleText` 并调用 `FitWindowHeight()`。`Begin()` 清空两者与气泡。
  - `SetText` 显示当前实时文本：非空时清掉 `_hasFinal`、更新 `_partialText` 并渲染（不覆盖已定稿行）；空文本只清掉当前实时行，已定稿句子保留，没有定稿也没有实时文本时才收起气泡；会话结束流程开始后不再接受实时文本。
  - `Commit` 只表示“收到一句定稿”：把该句 `Add` 进 `_finalLines`、清空 `_partialText`、置 `_hasFinal = true` 并渲染（一句一行）；**不**变灰、**不**置 `_released`、**不**设淡出时间——引擎在长按/连续录音中停顿约 0.5 秒也会定稿一句，此时仍处于 `Recording`，悬浮条必须保持可见且方块保持红石红，直到用户松开或会话结束。
  - `Complete` 在会话真正结束（引擎回到就绪/出错）时调用：置 `_completed/_released` 并变石头灰；已收到定稿（本次会话有已定稿行）则设 `_autoFadeAt = now + 1100 ms` 后淡出并保留全部文字，没有定稿则 260 ms 后淡出；若 `Complete` 先到且无定稿处于 grace 期间又收到最终 `Commit`，`Commit` 会把淡出时间改为 `now + 1100 ms`。
  - `Release` 仅松开时变灰并停声纹；`Cancel` 立即淡出；淡出 230 ms 后 `HideCore()` 清空文本并恢复 300 高。全程不显示“识别中 / 已取消”等文案。

### 5.6 界面样式（Themes/Styles.xaml）

- 纯矢量 `DrawingBrush` 平铺纹理：`Brush.PanelTile`（石头面板）、`Brush.WindowGradient`（深色泥土世界背景）、`Brush.HeaderTile`（泥土顶栏）、`Brush.GrassTile`（草绿条）、`Brush.ButtonTile`（石头按钮）、`Brush.GreenTile`（草绿主按钮/选中）、`Brush.Note`（白桦木板）、`Brush.GrassBlock`（草方块 Logo）。
- 像素倒角：2–3 px 黑描边 + 左上高光 + 右下暗边 + 无模糊硬阴影（`DropShadowEffect BlurRadius=0`）。
- 控件模板：`BtnBase` / `BtnPrimary` / `BtnSecondary` / `BtnLink`、`TitleBtn`、`NavTab`（物品栏页签）、`SegRadio`、`OptionRadio`（像素格勾选）、`ToggleSwitch`（开 / 关按钮）、`SlimBar`（经验条式进度条）、像素滚动条。
- 字体：`Font.UI` / `Font.Brand` 使用 `SimSun, NSimSun, 宋体, Microsoft YaHei UI`，`Font.Mono` 使用 `Cascadia Mono, Consolas, ...`，图标字体 `Segoe Fluent Icons, Segoe MDL2 Assets`；窗口开启 `TextOptions.TextRenderingMode="Aliased"` 以保持点阵感。
- 配色分两套语义：卡片/木板上的深色文字（`Brush.Text*`）与深色背景上的浅色文字（`Brush.Text*OnDark`）；顶栏状态胶囊使用亮色 hex。
- 应用图标：`Assets/app.ico` 由 `scripts/generate-app-icon.ps1` 用 `System.Drawing` 从 16×16 像素母版（深色描边、石头高光/暗边、米白像素麦克风、草绿高光，与托盘 `TrayService.CreateTrayIcon` 同一造型）按最近邻放大生成 16/20/24/32/40/48/64/256 共 8 个尺寸的 32 位 BGRA DIB 帧（无外部贴图）；`.csproj` 用 `<ApplicationIcon>` 嵌入 exe，同时以 WPF `Resource` 引入并在 `MainWindow` 的 `Icon="Assets/app.ico"` 使用，使窗口、任务栏、Alt+Tab、资源管理器与任务管理器一致。已固定到任务栏的旧快捷方式可能缓存旧图标，取消固定后重新固定或重启资源管理器即可刷新。

### 5.7 启动流程、管理员模式与开机自启

**启动流程（`App.OnStartup`）**

1. 设置 AppUserModelID（`SuishengTingxie.Desktop`），解析命令行参数：`--autostart` / `--minimized`（静默启动到托盘）、`--no-elevate`（跳过自动提权，供自动化测试使用）。
2. 创建单实例互斥量 `TinyAsr.Wpf.SingleInstance`（`Global` 不需要，同用户会话内有效）。若已有实例正在运行则提示并退出。若已有管理员实例（高完整性进程）持有互斥量，普通进程打开会抛 `UnauthorizedAccessException`，同样按“已在运行”处理。
3. 读取 `settings.json`。`RunAsAdmin` 默认 `false`（标准权限启动，不请求提权）；仅当配置里明确为 `true` 且当前不是管理员、且未传 `--no-elevate` 时：
   - 先释放并关闭互斥量，再用 `Process.Start(new ProcessStartInfo { UseShellExecute = true, Verb = "runas" })` 重新启动自身（保留原参数，如 `--autostart`）；
   - 用户点「是」：新进程以管理员身份运行并接管互斥量，旧进程退出；
   - 用户点「否」/ UAC 被策略禁止：旧进程重新获取互斥量，置 `ElevationDeclined = true` 继续以标准权限运行，主窗口加载完成后弹出提示（`--autostart` 时不弹提示）。
4. 创建并显示主窗口。若 `StartMinimized`，先 `ShowInTaskbar=false`，`Show()` 触发 `Loaded` 完成麦克风/钩子/模型加载，随后 `Hide()` 并恢复 `ShowInTaskbar=true`，不弹出主窗口。

**设置页按钮与提示窗的「以管理员身份重新启动」**：`PerformRelaunchAsAdmin()`（设置页按钮、`AdminPromptWindow` 的 `RelaunchRequested` 共用）先写入 `RunAsAdmin = true`，再调用 `App.RelaunchElevated`——先释放互斥量再 `runas` 启动不带参数的新实例；成功后主窗口执行 `ExitApplication()`，失败（取消 UAC 等）恢复互斥量、写回 `RunAsAdmin = false` 并提示仍以标准权限运行。

**设置页与提示条状态**：`UpdateStartupUi()` 仅在 `!admin && (_settings.RunAsAdmin || _adminNeededReminder)` 时显示 `ElevationHintPanel`：默认标准权限不常驻警告；开启管理员模式但尚未重启时提示点击右侧按钮；启动时取消 UAC（`App.ElevationDeclined`）提示未获得管理员权限；注入失败（`_adminNeededReminder`）提示目标窗口需要管理员。标准权限下状态文字仍显示「标准用户」（`RtAdminText`），但不再用警告色常驻。

**开机自启（`StartupService`）**

- `ApplyAutoStart(enabled, preferAdminTask, out usedAdminTask, out error)`：
  - 关闭：同时删除 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\SuishengTingxie` 与计划任务 `SuishengTingxie`；若当前非管理员且存在高权限任务，删除会失败并返回错误，界面把开关回滚并提示先以管理员身份重启。
  - 开启且 `preferAdminTask` 为真且当前是管理员：生成 UTF-16 任务 XML（`LogonTrigger` + `LogonType=InteractiveToken` + `RunLevel=HighestAvailable` + `ExecutionTimeLimit=PT0S`，动作 `"<exe>" --autostart`，登录延迟 5 秒），通过 `schtasks.exe /Create /TN SuishengTingxie /XML <temp> /F` 注册；成功后删除 HKCU Run 项。任务 XML 创建失败时自动退回 Run 启动项。
  - 开启但非管理员 / 未启用管理员模式：写入 HKCU Run 项 `"<exe>" --autostart`（若当前是管理员还会删除旧任务避免重复启动）。
- 任务计划程序方式登录即静默以最高权限运行，避免 `runas` 在每次登录时弹 UAC。
- 启动时 `MainWindow_Loaded` 通过 `Task.Run(() => StartupService.SyncOnStartup(AutoStart, RunAsAdmin))` 在后台修正启动项：当 `AutoStart=true` 时按当前程序路径与权限模式重新应用（程序移动目录、从“标准 + Run 项”升级为“管理员 + 登录任务”都会自动完成），失败静默忽略。
- 设置页「以管理员身份运行」变更后：保存到 `settings.json`（下次启动生效）；若 `AutoStart` 已开启，立即按新权限模式同步一次启动方式。

**命令行参数一览**

| 参数 | 作用 |
| --- | --- |
| `--autostart` | 开机/登录自启入口：启动完成后收进托盘；配合管理员模式在登录时静默以管理员运行 |
| `--minimized` | 同上，仅静默启动到托盘 |
| `--no-elevate` | 跳过程序启动时的自动提权（自动化截图 / 非管理员环境调试用，不写入文档推荐用法） |

### 5.8 首次使用引导（Onboarding）

首次启动引导、听写页未就绪引导卡片与「设置 → 关于 → 重新查看…」共用同一套状态与下载编排，主要实现在 `MainWindow.Onboarding.cs` 与 `Models/OnboardingPolicy.cs`：

- **显示策略（`OnboardingPolicy`，纯静态逻辑便于自测）**
  - `NeedsSetup(hasModel, hasVad)` = `!hasModel || !hasVad`；`hasModel` 指模型目录里至少有一个已安装的识别模型（内置或本地 `.tzf`/`.tzf.gz`），`hasVad` 指存在 `silero_vad.onnx(.gz)`。
  - `ShouldShowWizard(hasModel, hasVad, onboardingDone, startMinimized)`：仅非静默启动、`OnboardingDone == false` 且 `NeedsSetup` 时为真。
  - `ShouldAutoMarkDone(hasModel, hasVad, onboardingDone)`：已有模型 + VAD 且尚未标记的老用户，启动时直接把 `OnboardingDone = true` 写回 `settings.json`，不弹向导。
  - `AppSettings.OnboardingDone`（bool，默认 `false`）随 `settings.json` 持久化；旧配置缺少该字段时反序列化为 `false`。
- **触发时机**：`MainWindow_Loaded` 末尾调用 `EvaluateOnboardingOnStartup()`；`ShowMainWindow()`（托盘恢复窗口）末尾调用 `EvaluateOnboardingOnShow()`——静默启动（`--autostart` / `--minimized`）时启动阶段不弹也不标记，等用户从托盘打开窗口时再判断。手动重看由设置页「关于」卡片里的 `BtnReopenOnboarding` 调用 `OpenOnboardingWizard(true)`。
- **向导覆盖层（`OnboardingOverlay`）**：位于主窗口内容区第 1 行（`Grid.Row="1"`、`Panel.ZIndex="20"`，高于 Toast），深色半透明遮罩 + 居中石头卡片（`Width=700`、`MaxHeight=590`，正文可滚动），不遮挡顶栏的最小化 / 关闭 / 最大化按钮。共 3 步：
  1. 欢迎：三条用法要点。
  2. 准备运行环境：11 个内置模型的下拉框（`PixelCombo` 样式；条目带「已安装 / 约 xx MB」标记）、Silero VAD 状态、三选一下载源（与声库页 `ModelSource` 同步）、进度条 / 速度 / 取消 / 错误显示；主按钮按状态显示「一键下载 / 正在下载… / 重试下载 / 下一步」。
  3. 触发键（四个预设 + 自定义按键设置 / 使用已保存的自定义键）+ 输入方式三选一 + **开机自动启动开关**（`WizardAutoStartSwitch`）；修改立即保存并同步到设置页、听写页快捷控制与向导自身。开机自启动默认值：`OpenOnboardingWizard` 里按 `_settings.AutoStart || !_settings.OnboardingDone` 初始化——首次引导（`OnboardingDone == false`）默认勾选，老用户手动重看时沿用当前设置；`WizardAutoStart_Changed` 调 `TryApplyAutoStartChoice`（与设置页共用，成功写 `settings.json` 并同步 `SetAutoStartSwitch`，失败回滚开关并提示）；在第 3 步关闭 / 完成向导时若仍勾选且 `AutoStart == false`，关闭前补写一次开机自启动。
- **听写页引导卡片（`SetupGuideCard`）**：位于听写页「目标窗口 / 试听」行下方，`NeedsSetup` 时显示，就绪后隐藏并把空记录区文案恢复为普通提示。按缺失情况显示不同标题 / 说明 / 主按钮：「一键下载（中文模型 + VAD）」「下载 Silero VAD」「下载中文模型 / 下载<语言>模型」；目标模型取 `SelectedModelId` 对应的内置模型，否则 `zh.tzf`。卡片内同样有进度条、速度、取消、错误文本 + 重试，以及「打开声库」。
  - `LoadCurrentModel` 在没有已安装模型时不再清空 `SelectedModelId`，这样用户在向导里选了语言后跳过、重启后引导卡片仍按该语言提示下载；一旦已有可用模型，仍按原有逻辑回落到第一个已安装模型。
- **共用下载状态机（`MainWindow.Onboarding.cs`）**：`_setupCts / _setupDownloading / _setupCancelling / _setupOrigin ("wizard" | "card") / _setupModelId / _setupIncludeModel / _setupIncludeVad / _setupTaskLabel / _setupProgress / _setupError`。
  - `StartSetupDownload(modelId, includeModel, includeVad, origin)` 先检查声库页是否有下载任务（`_downloadCts.Count > 0 || _vadCts != null`），有则只在界面上提示；否则 `RunSetupDownloadAsync` 用 `ModelDownloader.DownloadAsync(..., _settings.ModelSource)` 依次下载缺失的识别模型（`<id>.gz`）与 `silero_vad.onnx.gz`，进度通过 `IProgress<DownloadProgressInfo>` 回到 UI 线程刷新向导与卡片的进度条 / 百分比 / 大小与速度。
  - 成功后写入 `SelectedModelId`（仅当本次下载了模型）、`RefreshModelUi()`、`UpdateRuntimeUi()`，模型与 VAD 都已安装且引擎空闲时调用 `LoadCurrentModel()`。失败时把 `Exception.Message` 显示在两处界面，按钮变为「重试下载」；取消失抛出 `OperationCanceledException`，`ModelDownloader` 负责删除 `.part` 临时文件。下载中 `_setupCancelling = true` 显示「正在取消…」并禁用取消按钮。
  - 以此保证同一时间只有一个首次引导下载任务；声库页的 `DownloadModel_Click` / `StartVadDownload` 在 `_setupDownloading` 时也会拒绝新任务并提示。
  - 关闭向导（跳过 / 关闭按钮）时只取消 `origin == "wizard"` 的下载；关闭主窗口到托盘或退出时（`MainWindow_Closing` / `Cleanup`）取消进行中的 `_setupCts`。
- **与触发键 / 输入方式的联动**
  - 触发键捕获用 `_captureFromWizard` 区分来源（设置页 / 向导第 3 步），共用 `BeginTriggerCapture(bool fromWizard)`、`OnTriggerKeyCaptured`、`CancelTriggerCapture`、`UpdateCustomKeyUi`；`SyncTriggerRadios` 同时同步快捷控制、设置页、向导的预设单选项；`SyncInjectRadios` 同时同步三处输入方式单选项；下载源单选在声库页与向导间互相同步并共用 `ModelSource`。
  - 向导打开期间 `OnTriggerSignalOnUi` 直接忽略全局触发信号、`StartDictation` 会先把主窗口带回前台；打开与关闭时调用 `_trigger.Reset()`，避免残留按住状态或阅读时误触发。打开向导前若设置页正在等待捕获按键，会先静默取消捕获。
- **样式**：`Themes/Styles.xaml` 新增 `PixelCombo` / `PixelComboItem`（石头按钮底色 + 像素描边下拉 ToggleButton + `PART_Popup` 弹出列表，条目高亮 / 选中为草绿浅色底）。向导与卡片内的分组底色为浅灰 `#FFD0D0D0` / `#FFD9D9D9`，文字沿用卡片深色 `Brush.Text*`，确保深色背景与浅色卡片上的文字对比度。
- **自测**：`EngineSmoke onboarding` 覆盖 `OnboardingPolicy` 各组合（缺模型 / 缺 VAD / 都缺 / 都有 / 已看过 / 静默启动 / 自动标记）以及 `AppSettings.OnboardingDone` 默认值、旧 JSON 兼容与序列化往返（仅内存，不读写磁盘）。

### 5.9 模型管理与下载

- `ModelCatalog.Known` 内置 11 个官方模型（id / 展示名 / 语言说明 / 大小）。
- **下载源模式**（`AppSettings.ModelSource` → `ModelCatalog.CandidateUrls(fileName, source)`，模型、Silero VAD 与更新包共用，声库页可切换）：
  - `auto`（默认）：官方直连优先，但交错排列镜像兜底 —— `raw.githubusercontent.com` → `gh-proxy.com` → `github.com/.../raw` → `hk.gh-proxy.org` → `dkaraush.github.io` → `ghproxy.net`，避免在受限网络里把三个官方地址依次等完；
  - `mirror`：国内镜像优先（`gh-proxy.com`、`hk.gh-proxy.org`、`ghproxy.net` 依次），失败再回退全部官方地址；
  - `official`：仅 `raw.githubusercontent.com`、`github.com/.../raw`、`dkaraush.github.io` 三个官方地址，不走第三方。
  - 国内镜像为第三方 GitHub 加速节点（gh-proxy 公益服务）：`ModelCatalog.MirrorPrefixes` 定义前缀，`ModelCatalog.MirrorUrls(officialUrl)` 生成 `<镜像前缀><官方地址>`；模型使用 `raw.githubusercontent.com` 地址，更新包使用 `github.com/.../releases/download/...` 地址，仅转发下载，可能限流或变动，不保证长期可用。
- `ModelDownloader.DownloadAsync(..., source)` 逐个尝试候选地址：
  - 响应头超时 8 秒（`ResponseTimeoutMs`）；读完响应头后，每次读取设 15 秒停滞超时（`StallTimeoutMs`）；非 `official` 模式下开始接收数据 20 秒若不足 400 KB（约 20 KB/s）主动放弃当前地址（`SlowGraceMs` / `SlowMinBytes`）。
  - 使用与调用方 `CancellationToken` 关联的每地址 `CancellationTokenSource`：用户取消时向上抛 `OperationCanceledException` 并清理 `.part`；单地址超时被捕获后换下一个候选地址，全部失败抛「下载失败：最后一次错误」。
  - 每个地址先写 `<dest>.part`，完整接收后校验 gzip 头（`1F 8B`）再原子替换目标文件；支持进度回调、取消与失败清理。
- 下载完成后首次加载时解压并校验 gzip CRC；解压产物缓存在 `%LocalAppData%\TinyAsrWpf\cache\`，后续直接复用。
- `ModelStore.Discover` 扫描模型目录，识别已安装模型；缺少 VAD 时禁止开始听写并引导下载。
- 「从本地文件添加…」支持 `.tzf` / `.tzf.gz` 模型文件和 `silero_vad.onnx` / `silero_vad.onnx.gz`，复制到模型目录后刷新并尝试加载。
- `EngineSmoke download` 回归：默认 `auto` 模式下载 Silero VAD、`mirror` 模式通过国内镜像下载同一文件并比对两者 SHA-256 一致、取消清理 `.part`。

### 5.10 软件更新检查与自动更新（UpdateChecker / UpdateWindow / UpdateApplier）

- **检查**：`Services/UpdateChecker.cs` 用自带 `HttpClient` 请求 GitHub Releases API 的 latest 发布（`https://api.github.com/repos/lengyuefenghua/TinyAsr.Wpf/releases/latest`，默认 User-Agent `TinyAsr-Wpf/<版本>`，10 秒超时，TLS 1.2+），解析 `tag_name` / `name` / `html_url` / `body` / `assets`。`IsNewerVersion` 按 `major.minor.build` 数值比较；`ParseReleaseJson` 选取 `TinyAsr.Wpf-*.zip`（优先 `TinyAsr.Wpf` 前缀，现固定名为 `TinyAsr.Wpf-win-x64.zip`）及配套 `.zip.sha256`，只接受 `https://` 的 GitHub 域名链接。403 频率限制、404 无发布、超时等转换为中文错误。检查只提示，不在后台强制安装。
- **触发入口**：`MainWindow_Loaded` 启动 3 秒延时的一次性 `_updateTimer` 自动检查；托盘菜单「检查更新」（`TrayService.CheckUpdateRequested`）；「设置 → 关于 → 软件更新」的 `BtnCheckUpdate`（有缓存的新版时按钮显示「查看更新」，点击直接重新打开更新窗口，否则重新检查）。`CheckForUpdates(manual)` 用 `_checkingUpdate` 防止并发；自动检查发现新版时：主窗口可见且未在引导 / 听写 / 下载中 → 弹 `UpdateWindow`；主窗口隐藏在托盘 → 只弹托盘气泡提示，不强制弹窗；自动检查失败保持安静，只更新关于页状态。
- **更新窗口（`UpdateWindow.xaml`）**：无边框像素卡片风格（`Card` + 顶栏拖动 + `TitleCloseBtn`），显示「发现新版本 vX.Y.Z」、当前版本 / 最新版本、可滚动的更新说明；底部按钮「打开发布页」（默认浏览器打开 `html_url`，手动兜底）与「立即更新（xx MB）」（无 zip 资产时隐藏）。`UpdateWindow` 暴露 `event Func<UpdateInfo, string, string> InstallRequested`：下载并校验完成后把更新包路径交给 `MainWindow.StartUpdateInstall`，返回 null 表示已启动更新器（窗口随即随主程序退出），返回错误文本则显示在状态栏并允许重试。
- **下载与校验（`UpdateChecker.DownloadAsync(..., source = ModelCatalog.SourceAuto)`）**：`UpdateWindow` 构造时接收 `MainWindow` 传入的 `_settings.ModelSource`，与模型下载共用下载源设置。更新包保存到 `%LocalAppData%\TinyAsrWpf\updates\TinyAsr.Wpf-win-x64.zip`（下载缓存目录由 `UpdateChecker.UpdatesDirectory` 提供），先写 `<zip>.part`。`CandidateDownloadUrls(info, source)` 生成候选地址：`official` 只用官方 URL；`mirror` 依次为各 gh-proxy 镜像后回退官方；`auto` 为官方在前、随后各镜像。仅当官方 URL 的 host 是 `github.com` / `www.github.com` 时才套镜像前缀（`objects.githubusercontent.com` 等只走官方）。每个候选地址响应超时 8 秒、读取停滞超时 15 秒；非 `official` 模式下开始接收数据 20 秒若不足 400 KB 则主动放弃当前地址换下一个；当前地址超时、HTTP 错误、zip 无效或 SHA-256 不匹配都会清理 `.part` 后尝试下一个。进度通过 `IProgress<DownloadProgressInfo>` 回到 UI 显示百分比 / 大小 / 速度，下载中按钮变为「取消下载」；完成后校验 zip 文件头 `PK`（`50 4B`）与 SHA-256，并把实际 SHA-256 回填到 `info.ZipSha256` 传给更新器复核，再原子替换目标 zip。关闭窗口会取消下载并清理 `.part`。
- **SHA-256 来源**：`ParseReleaseJson` 读取所选 zip 资产的可选 `digest`（`sha256:<64 位十六进制>`）存入 `UpdateInfo.ZipSha256`；有 digest 时直接用它校验，不再请求 `.sha256` 文件。没有 digest 时 `CandidateSha256Urls` 先列官方 `.sha256` 地址、再列镜像地址（即使下载源是国内镜像优先，校验小文件也先试官方，失败再回退镜像），每地址 6 秒超时，解析首个 64 位十六进制哈希校验；全部取不到时按旧行为仅校验 zip 文件头。
- **启动更新（`MainWindow.StartUpdateInstall`）**：要求主程序目录存在 `TinyAsr.Updater.exe`（缺少时返回错误提示手动打开发布页）。把更新器复制到 `%TEMP%\TinyAsr.Wpf-updater\<guid>\TinyAsr.Updater.exe` 再运行，避免更新器更新时锁住程序目录里的自身；命令行参数：`--zip <下载的zip> --target <程序目录> --pid <当前PID> --version <LatestVersion> --sha256 <实际哈希> --original-admin <0|1>`（`--original-admin` 取 `Win32.IsCurrentProcessElevated()`）。`Process.Start` 成功后 `Dispatcher.BeginInvoke(ExitApplication)` 退出主程序，让更新器等待 PID 退出后替换文件并重启。
- **独立更新器（`src\TinyAsr.Updater\`，`TinyAsr.Updater.exe`）**：WinExe、net472、x64、零第三方依赖，随主程序输出与发布包放在 `TinyAsr.Wpf-win-x64\`。`Program.cs` 流程：解析参数 → 等待主程序退出（PID，30 秒超时，`--elevated-attempt` 时跳过）→ 用探针文件检测目标目录是否可写；标准权限下不可写且未尝试过提权时，用 `Verb=runas` 以 `--elevated-attempt` 重启自身（取消 UAC 则提示并重启旧版，不改任何文件）→ 调用 `UpdateApplier.Apply` → 成功则重启主程序，失败则提示错误并重启原版本。权限保持：原主程序标准权限但更新器为写受保护目录临时提权时，通过 `explorer.exe "<exe>"` 降权以标准权限重启；原主程序为管理员时直接以管理员启动。
- **应用与回滚（`UpdateApplier.Apply`）**：`%TEMP%\TinyAsr.Wpf-updater\work-<guid>\{staging,backup}`。校验 zip 的 SHA-256（若提供）；逐项检查 zip 条目路径（拒绝根路径、盘符、`.` / `..`、顶层必须为 `TinyAsr.Wpf-win-x64`，限制条目数与解压总大小 300 MB），解压到 `staging`；校验必需文件 `TinyAsr.Wpf.exe` / `TinyAsr.Wpf.exe.config` / `tinyasr.dll` / `TinyAsr.Updater.exe` 与 `FileVersionInfo` 的 major.minor.build 匹配 `--version`；按相对路径备份目标已有文件到 `backup` 后 `File.Copy` 覆盖（按相对路径排序，主 exe 放最后）。任何异常按变更逆序回滚：原来存在且备份存在的复制回目标，原来不存在的删除新增文件；结果记录 `Success / RolledBack / Error / FilesReplaced / FilesAdded`。`finally` 必定删除 zip / `.part`、整个 `work-<guid>` 临时解压与备份目录，并在 temp 根为空时删除 `%TEMP%\TinyAsr.Wpf-updater`。日志追加到 `%LocalAppData%\TinyAsrWpf\update.log`（超过 256 KB 自动重置）。
- **启动清理（`UpdateChecker.CleanupStaleArtifacts`）**：`App.OnStartup` 在拿到单实例互斥量后立即调用一次，并用 2 秒 `DispatcherTimer` 再补一次：递归删除 `%TEMP%\TinyAsr.Wpf-updater`（含更新器临时副本、未清干净的工作目录）以及 `%LocalAppData%\TinyAsrWpf\updates` 下的全部文件（必要时删除空目录）。新主程序启动时更新器进程可能仍短暂占用自身 exe，所以延迟 2 秒补清理；异常一律吞掉不影响启动。`UpdateApplier` 内也持有 `--no-relaunch` 仅用于测试/排障。
- **安全边界**：只下载公开 release 资产到 `%LocalAppData%\TinyAsrWpf\updates`；主程序只启动同目录的 `TinyAsr.Updater.exe`（复制到临时目录后运行）；更新器只接受固定顶层目录的 zip，校验 SHA-256 / 版本后仅覆盖包内文件、不删除程序目录里的其它用户文件；`ReleaseUrl` / 资产 URL 非 GitHub https 时在解析阶段丢弃；镜像只接受 `github.com` 官方地址加前缀，不接受任意 URL。版本检查接口（`api.github.com`）本身不走镜像。离线或检查失败不影响听写功能。
- **迁移限制**：v0.6.3 及更早版本的发布包没有 `TinyAsr.Updater.exe`，也不包含本流程代码，需要手动更新一次到 v0.6.4；之后版本可程序内自动更新。
- **自测**：`EngineSmoke update` 覆盖版本号解析 / 比较（数值比较、同版本、旧版本、非法输入）、Release JSON 解析（含资产 `digest`）、zip / sha256 资产选择与非 https 链接过滤、官方 / 镜像候选顺序与非 GitHub 域名不套镜像；`EngineSmoke update live` 额外真实请求一次 API；`EngineSmoke update ui` 用镜像下载源构造并显示 / 关闭 `UpdateWindow` 与 `AdminPromptWindow`。`EngineSmoke updater` 在临时目录覆盖：正常替换并校验覆盖 / 新增数量、旧文件更新、用户文件保留、zip 与 `work-*` 临时目录及备份清理；目标文件被同名目录占用导致中途失败时全部回滚且清理；SHA-256 不匹配、版本不符、顶层目录错误、路径穿越均拒绝且不改动目标目录。

## 6. 配置文件

`%AppData%\TinyAsrWpf\settings.json`（`AppSettings`）：

```json
{
  "Trigger": "rctrl",            // rctrl | ralt | menu | space | custom
  "CustomTriggerVk": 0,          // 自定义触发键虚拟键码（Trigger=custom 时生效，0=未设置；仅允许非字符键）
  "SpaceThresholdMs": 350,       // 300 | 350 | 400 | 500
  "InjectMethod": "paste",       // paste | keysym | clipboard
  "AppendSpace": true,
  "HideOnStart": true,           // 界面上的「听写时隐藏主窗口」
  "ShowOverlay": true,           // 显示悬浮识别条
  "CloseToTray": true,           // 关闭窗口时最小化到托盘
  "AutoStart": false,            // 开机自动启动（登录时；管理员模式下为登录任务，否则为 HKCU Run）
  "RunAsAdmin": false,           // 默认标准权限启动，不请求提权；仅向管理员窗口输入时开启（旧配置中已保存的值不会被改写）
  "FilterFillers": true,         // 过滤语气词（嗯/呃/哦…与叠用；单个“啊”保留）
  "OnboardingDone": false,       // 是否已看过首次使用引导（已有模型 + VAD 的老用户启动时自动置 true）
  "MicrophoneIndex": -1,         // -1 = 跟随系统默认；否则为 waveIn 输入设备索引
  "MicrophoneName": "",          // 选定设备名称（插拔/重排后按名称回找）
  "Threads": 4,                  // 2 | 4 | 6 | 8
  "Language": "auto",            // auto 或语言代码，如 zh-Hans
  "ModelDir": "",                // 为空时使用 %LocalAppData%\TinyAsrWpf\models
  "ModelSource": "auto",         // 下载源（模型、VAD 与更新包共用）：auto = 官方优先失败用国内镜像；mirror = 国内镜像优先；official = 仅官方
  "SelectedModelId": "zh.tzf"
}
```

配置损坏时会回退默认值；修改请先退出程序，否则内存中的设置可能会在下次保存时覆盖文件。

## 7. 自测（EngineSmoke）

`tests/EngineSmoke` 是控制台自测程序，覆盖引擎离线识别、文本注入、触发键、模型下载/取消、记录统计、首次引导逻辑、更新检查逻辑、悬浮条视觉与麦克风采集：

```powershell
dotnet build tests\EngineSmoke\EngineSmoke.csproj -c Debug -p:Platform=x64
$exe = 'tests\EngineSmoke\bin\x64\Debug\net472\EngineSmoke.exe'

# 1) 引擎离线识别（默认 scripts\tts-test.wav；也可传入任意 16-bit WAV）
& $exe engine scripts\tts-test.wav

# 2) 剪贴板粘贴 / 仅复制注入（会短暂弹出一个测试窗体）
& $exe inject

# 2.5) 自定义触发键与按键捕获（通过注入按键验证，进程内自动设置 SUISHENG_TEST_INJECTED=1）
& $exe trigger

# 3) 下载 Silero VAD（官方 + 国内镜像各一次并比对 SHA-256）+ 取消清理（会联网）
& $exe download

# 4) 识别记录与统计（反射调用提交处理，不弹主窗口）
& $exe commit

# 4.5) 首次使用引导的纯逻辑与配置兼容（不弹窗口、不读写磁盘）
& $exe onboarding

# 4.55) 更新检查纯逻辑（版本比较 / Release JSON 解析 / 资产选择；不联网）
& $exe update
# 可选：真实请求一次 GitHub API；显示并关闭更新弹窗
& $exe update live
& $exe update ui

# 4.6) 悬浮条生命周期与全文累计回归（中途定稿不淡出、定稿逐行换行累积、长内容向上撑高且麦克风不动、Complete 后停留淡出）
& $exe overlay

# 5) 悬浮识别条视觉（合成电平 / 示例文字驱动真实 OverlayWindow，显示 N 秒）
& $exe hud listen 5    # 只有红石像素方块麦克风
& $exe hud speak 6     # 声纹动画 + 实时文字气泡
& $exe hud final 5     # 模拟松开后收到定稿，停留约 1 秒自动淡出

# 6) 麦克风采集帧数统计（需要可用的输入设备）
& $exe mic 6
```

注意事项：

- `engine` 测试需要本地已有 `zh.tzf(.gz)` 与 `silero_vad.onnx.gz`：默认从 `%LocalAppData%\TinyAsrWpf\models\` 读取（可先在程序里下载），也可以用环境变量 `TINYASR_TEST_MODEL_DIR` 指向其他模型目录。
- `download` 测试默认只校验文件长度与取消清理；若同时设置了 `TINYASR_TEST_MODEL_DIR` 且该目录有 `silero_vad.onnx.gz`，会额外比对 SHA-256。
- 自动化运行主程序或截图时，可在启动参数加 `--no-elevate`，跳过默认的管理员提权（避免每次启动都弹 UAC）；手动测试「以管理员身份启动」「开机自动启动（登录任务）」时需要真正同意一次 UAC。
- 任务计划程序任务名为 `SuishengTingxie`，可用 `schtasks /Query /TN SuishengTingxie` 查看是否注册；关闭开机自启后该任务与 `HKCU\...\Run\SuishengTingxie` 应同时消失。
- 测试前建议关闭正在运行的 `TinyAsr.Wpf`，否则 Debug 构建可能因 `tinyasr.dll` 被占用而失败或运行旧二进制。
- `EngineSmoke` 通过 `ProjectReference` 引用主工程；主工程改动后需重新构建它。

## 8. 截图

`scripts/capture-window.ps1` 用 `PrintWindow(hwnd, hdc, 2)` 抓取指定进程主窗口（不受窗口遮挡影响）：

```powershell
# 在仓库根目录执行，必须使用相对路径（脚本会与当前目录拼接）
& scripts\capture-window.ps1 -OutFile 'design\app-dictation.png'
```

悬浮识别条截图可用 `EngineSmoke.exe hud speak 8`（或 `final` / `listen`）后在屏幕底部居中区域截取；`design/` 下的截图均为当前代码的真实运行画面。

## 9. 开发约定

- **不新增第三方包**：保持纯 BCL + P/Invoke；如确需引入，必须先讨论许可（需与 GPL-3.0-or-later 兼容）并在 `THIRD-PARTY-NOTICES.md` 登记。
- **不改产品名**：对外名称固定为「随声听写」，`TinyAsr.Wpf` 只用于工程/仓库命名。
- **像素风资源全部自绘**：不引入外部贴图、Logo、字体文件或复制第三方游戏素材。
- **涉及 HUD 的改动**需回归：按住红石红、松开石头灰、声纹左右对称、文字向上撑高（窗口向上扩展但麦克风贴底不动）、宽度保持 740、不抢焦点；录音中途停顿定稿后悬浮条不能提前淡出，定稿逐句换行且当前实时句显示在最后一行，`EngineSmoke overlay` 需通过。
- **涉及识别链路的改动**需回归：停顿后续说、长句流式分句、纯静音/长尾静音不产生凭空文字。

## 10. 发布前检查清单

- [ ] `dotnet build` Debug 与 Release 均 0 警告 0 错误
- [ ] `EngineSmoke engine`（原测试句 + 一段带停顿的长语音）、`EngineSmoke commit`、`EngineSmoke onboarding`、`EngineSmoke update` 与 `EngineSmoke overlay` 通过
- [ ] 仓库内没有本机个人路径、模型文件、构建产物（`bin/`、`obj/` 已被 `.gitignore` 忽略）
- [ ] `LICENSE`、`THIRD-PARTY-NOTICES.md`、`CHANGELOG.md`、`README.md`、`docs/` 与 `design/` 截图保持同步
- [ ] `native/tinyasr.dll` 的 SHA-256 与 `native/tinyasr.sha256` 一致
- [ ] 版本号（`TinyAsr.Wpf.csproj` 的 `Version`）与 Release 标签一致
- [ ] `CHANGELOG.md` 顶部有与版本号一致的 `## [x.y.z] - 日期` 小节，且 `scripts\get-release-notes.ps1 -Version x.y.z` 能提取出该版本的更新内容

## 11. 持续集成与发布（GitHub Actions）

工作流 [`.github/workflows/build-release.yml`](../.github/workflows/build-release.yml) 在 GitHub 托管运行器（`windows-latest`）上自动完成构建、自测与发布，无需本机环境：

**触发条件**
- `push` 到 `main`、提交 PR、手动 `workflow_dispatch`：执行构建任务。
- `push` 标签 `v*`：构建任务通过后追加发布任务。

**构建任务（build）**
1. `actions/checkout` + `actions/setup-dotnet`（.NET SDK 10.0.x）。运行器已自带 .NET Framework 4.7.2 Targeting Pack；若缺失则用 Chocolatey 安装 `netfx-4.7.2-devpack`。
2. 校验 `native/tinyasr.dll` 的 SHA-256 与 `native/tinyasr.sha256` 一致，防止随包原生库被替换。
3. 依次构建主工程 Debug、Release（`-p:Platform=x64`）与 `tests/EngineSmoke` Release。
4. 运行离线自测 `EngineSmoke.exe commit`（记录与统计回归）、`EngineSmoke.exe onboarding`（首次引导逻辑与配置兼容）、`EngineSmoke.exe update`（更新检查与镜像候选纯逻辑）与 `EngineSmoke.exe updater`（更新替换 / 回滚 / 清理），不需要模型、麦克风与网络。
5. 调用 `scripts/package-release.ps1` 生成 `publish/TinyAsr.Wpf-win-x64.zip` 与 `publish/TinyAsr.Wpf-win-x64.zip.sha256`（压缩包文件名与包内顶层文件夹都固定为 `TinyAsr.Wpf-win-x64`，不带版本号；版本号由发布标签与工程 `<Version>` 校验），并上传为构建产物 `TinyAsr.Wpf-win-x64`。

**发布任务（release，仅 `v*` 标签）**
1. 校验标签名与 `TinyAsr.Wpf.csproj` 的 `<Version>` 完全一致（`<Version>` 为 `0.6.0` 对应标签 `v0.6.0`），不一致则失败。
2. 下载构建产物；调用 `scripts/get-release-notes.ps1 -Version <Version> -OutFile publish\release-notes.md` 生成发布正文。
3. 用预装的 `gh` CLI 创建 GitHub Release（标题「随声听写 vX.Y.Z」，正文来自刚生成的 `publish\release-notes.md`），附件仅收集 `publish/` 下的 `.zip` 与 `.sha256`。
4. 工作流使用内置 `GITHUB_TOKEN`（`permissions: contents: write`），不需要额外 Secrets。

**变更日志与 Release 正文生成（`CHANGELOG.md` + `scripts/get-release-notes.ps1`）**

- 根目录 `CHANGELOG.md` 按版本维护，小节标题格式为 `## [x.y.z] - YYYY-MM-DD`；正文用 `### 新增 / 改进 / 修复 / 文档` 等分组，面向用户描述变更。
- `get-release-notes.ps1`：
  - 接受 `-Version 0.6.0`（也允许 `v0.6.0`），按精确版本号匹配 `## [x.y.z]` 小节标题，截取到下一个 `## ` 二级标题之前；
  - 找不到对应小节或小节为空时抛出错误并以非零退出码结束（发布任务因此失败，不会退回通用说明）；标签校验已保证版本号与 `Version` 一致；
  - 把首行标题改写为 `## 更新内容 · vx.y.z（YYYY-MM-DD）`，再追加分隔线与 `.github/release-notes.md` 的通用页脚（下载与运行 / 校验 / 文档与许可），以 UTF-8 无 BOM 写入 `-OutFile`；不传 `-OutFile` 时直接输出到标准输出；
  - 脚本为 UTF-8 with BOM，兼容 Windows PowerShell 5.1 与 PowerShell 7。
- `.github/release-notes.md` 只保留与版本无关的通用说明；历史版本的具体功能变化都写在 `CHANGELOG.md` 中（已补全 `0.1.0`–`0.6.0`）。已在 GitHub 上发布的旧 Release 正文不会自动回写，如需修正可在本地安装 `gh` 后执行 `gh release edit <tag> --notes-file <提取出的说明文件>`。
- 本地预览某版本 Release 正文：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\get-release-notes.ps1 -Version 0.6.0 -OutFile publish\release-notes.md
```

**发布新版本流程**

```powershell
# 1) 更新 src\TinyAsr.Wpf\TinyAsr.Wpf.csproj 的 <Version>
# 2) 在 CHANGELOG.md 顶部新增 "## [x.y.z] - 日期" 小节，写明本版本的用户可见变更
# 3) 本地确认 Release 正文可提取（可选）
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\get-release-notes.ps1 -Version 0.6.0
# 4) 提交、推送 main；打标签并推送，触发自动发布（标签必须与 Version 一致）
git tag v0.6.0
git push origin v0.6.0
```

> 标签与 `Version` 不一致时发布任务会直接报错，不会创建 Release；`CHANGELOG.md` 缺少对应小节时发布任务同样会在创建 Release 前失败。压缩包附件名固定为 `TinyAsr.Wpf-win-x64.zip`，因此不要依赖附件名区分版本（每个 Release 独立存放自己的附件）。

**发布包内容（`scripts/package-release.ps1`）**

`TinyAsr.Wpf.exe`、`TinyAsr.Wpf.exe.config`、`tinyasr.dll`、`TinyAsr.Updater.exe`、`LICENSE`、`THIRD-PARTY-NOTICES.md`、`README.md`、`CHANGELOG.md`、`docs/USAGE.md`，全部放在固定的顶层目录 `TinyAsr.Wpf-win-x64/` 下；压缩包自身文件名也固定为 `TinyAsr.Wpf-win-x64.zip`（与之配套的校验文件为 `TinyAsr.Wpf-win-x64.zip.sha256`），不随版本变化，便于每次更新解压覆盖到同一个文件夹。主程序构建通过 `ProjectReference` 先编译 `TinyAsr.Updater`，并把其 `TinyAsr.Updater.exe` 复制到主程序输出目录，脚本再从主程序输出目录一起取走。脚本只读取已有的 Release 构建输出，不会重新编译（脚本保持纯 ASCII，避免 Windows PowerShell 5.1 误读无 BOM 的 UTF-8）；本地复现：

```powershell
dotnet build src\TinyAsr.Wpf\TinyAsr.Wpf.csproj -c Release -p:Platform=x64
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\package-release.ps1
```

## 12. 许可

本项目以 GPL-3.0-or-later 发布；第三方组件与商标声明见 [THIRD-PARTY-NOTICES.md](../THIRD-PARTY-NOTICES.md)。
