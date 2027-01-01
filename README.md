<div align="center">

# 随声听写

**按住说话，松开即输入。** 一个用原生 WPF 写的 Windows 离线听写工具。

[![.NET Framework](https://img.shields.io/badge/.NET%20Framework-4.7.2-512BD4?style=flat-square)](https://dotnet.microsoft.com/download/dotnet-framework/net472)
[![WPF](https://img.shields.io/badge/UI-WPF-2E8F99?style=flat-square)](#)
[![Platform](https://img.shields.io/badge/Platform-Windows%20x64-4E9A2E?style=flat-square)](#)
[![Dependencies](https://img.shields.io/badge/NuGet-0%20packages-8A5E00?style=flat-square)](#)
[![License](https://img.shields.io/badge/License-GPL--3.0--or--later-C43B2E?style=flat-square)](LICENSE)

![听写台](design/app-dictation.png)

</div>

## 简介

**随声听写**（界面副标题 `PIXEL BLOCK · WPF`）是一个 Windows 桌面听写工具：在任何窗口里**按住触发键说话，松开后识别结果自动输入到当前窗口**，同时屏幕底部会出现一条原创的像素方块风悬浮识别条。

- 产品名：**随声听写**；仓库与工程名：`TinyAsr.Wpf`
- 识别引擎：[`dkaraush/tinyasr`](https://github.com/dkaraush/tinyasr) 的 C API（本地离线识别，支持 11 个语言包）
- 技术栈：.NET Framework 4.7.2 + WPF + Win32 P/Invoke，**零第三方 NuGet 包**
- 许可：GPL-3.0-or-later（详见 [许可与声明](#许可与声明)）

## 功能特性

- **按住说话，松开输入**：默认按住右 Ctrl 说话，松开后自动输入到刚才的前台窗口，不用切换窗口、不用复制粘贴。
- **首次使用引导**：第一次启动自动弹出三步向导——欢迎说明 → 准备运行环境（下拉选择 11 个内置语言模型之一 + Silero VAD，一键下载、下载源可选、进度 / 取消 / 重试）→ 触发键（含自定义键盘键与鼠标侧键）、输入方式与**开机自动启动（首次引导默认勾选）**；模型或 VAD 缺失时，听写页会常驻「未就绪引导卡片」提供一键下载 / 打开声库 / 进度 / 重试。已经装好模型与 VAD 的老用户自动记为已看过、不弹向导；静默自启动时也不弹，之后可从托盘恢复窗口时再检查；想重看可到「设置 → 关于 → 重新查看…」。
- **触发键可选（含自定义按键与鼠标侧键）**：右 Ctrl、右 Alt、菜单键、长按空格（阈值 300/350/400/500 ms 可选）四个预设，也可以在「设置 → 触发方式 → 自定义按键」按下想用的按键（键盘 F1–F24、Insert、Home、End、PageUp/PageDown、Pause、ScrollLock、CapsLock、左 Ctrl / 左 Alt / 左 Shift / 右 Shift，或鼠标侧键后退 / 前进、鼠标中键），按住说话、松开结束；触发键会被拦截，不会在目标窗口误触快捷键、弹出菜单或触发浏览器后退/前进。
- **像素方块风界面**：原创草方块、泥土、石头、白桦木板、红石 / 钻石 / 金锭配色，像素倒角按钮、物品栏页签、开 / 关方块开关与经验条式声纹；所有纹理与图标均由 WPF 矢量 `DrawingBrush` / `Geometry` 及 `System.Drawing` 自绘，不依赖任何外部贴图或字体文件。自绘的像素麦克风方块应用图标（多尺寸 `app.ico`）同时用于 exe、窗口、任务栏与 Alt+Tab，与托盘图标风格统一。
- **悬浮识别条（HUD）**：触发时出现在目标屏幕底部居中，按住时方块为红石红色、松开回到石头灰色；说话时左右各三道方头声纹随音量律动；像素黑底聊天框会显示**按下到抬起期间的全部内容**——每句定稿单独换行、当前实时识别跟在下一行，内容多了气泡向上撑高（窗口同步向上扩展，麦克风仍贴底不动）；不抢焦点、鼠标穿透、不进入 Alt+Tab。
- **完全离线识别**：模型下载完成后，语音识别、VAD 切句、文本处理全部在本机完成，不上传语音或文字，无遥测。
- **自动更新**：启动后自动检查一次 GitHub Releases 最新版本，也可从托盘菜单「检查更新」或「设置 → 关于 → 软件更新」手动检查；发现新版本时弹窗显示更新说明，点 **立即更新** 即自动下载（保存到 `%LocalAppData%\TinyAsrWpf\updates`，显示进度，沿用「下载源」的 gh-proxy 国内镜像与 SHA-256 校验）、退出主程序、由独立更新器 `TinyAsr.Updater.exe` 备份并替换程序目录文件后自动重启；失败自动回滚并恢复旧版。更新成功后自动清理下载包、临时解压目录与备份；受保护目录会自动请求一次 UAC 并保持原来的权限级别重启。也可点 **打开发布页** 手动兜底下载固定名称的 `TinyAsr.Wpf-win-x64.zip`。
- **中文输入法友好**：默认使用剪贴板粘贴注入（兼容绝大多数程序与中文输入法），也可切换为 Unicode 直接打字或仅复制到剪贴板。
- **听写记录**：主窗口保留最近 200 条记录，实时统计条数与字数，支持标签区分「已输入 / 试听 / 仅预览」。
- **默认标准权限运行**：启动不弹 UAC，普通窗口（浏览器、记事本、Word、VS Code 等）听写不需要管理员。只有目标窗口本身以管理员身份运行（管理员终端、任务管理器等）时，Windows 的 UIPI 会拦截模拟按键（「剪贴板粘贴」和「直接打字」都一样）；程序会检测到并提示需要管理员权限，可一键「以管理员身份重新启动」，或到「设置 → 启动与权限」开启管理员模式（下次启动请求 UAC）。「仅复制到剪贴板」不发送按键，不需要管理员。
- **开机自动启动**：首次使用引导第 3 步默认勾选，也可在「设置 → 启动与权限」随时开关。标准权限下写入当前用户启动项（登录不弹 UAC）；开启管理员模式后，首次以管理员启动时会自动切换为任务计划程序的免 UAC 登录任务，不需要重新设置开机自启。自启动时静默驻留托盘，不弹主窗口。
- **麦克风可选**：在「设置 → 麦克风」列出所有输入设备，可指定某个麦克风或跟随 Windows 默认设备；切换后立即重新打开录音，设备插拔后自动按名称重新定位，找不到时回退默认设备。
- **过滤语气词**：默认开启，自动去掉单独的停顿词「嗯 / 呃 / 哦 / 额…」以及叠用的「嗯嗯 / 啊啊 / 嗯啊」，句尾单个「啊」按语气词保留；包含这些字的实词（如「金额」「好啊」）不受影响，可在设置或快捷控制中关闭。
- **窗口内试听**：一键试听，结果只记录在窗口内、不注入外部窗口，方便确认麦克风与识别效果；识别定稿由引擎自动补全标点。
- **模型管理**：内置 11 个官方语言模型与 Silero VAD 的下载、进度显示、取消清理、gzip 校验与解压缓存；支持从本地文件添加模型或 Silero VAD、更改模型目录。
- **下载源可选（含国内镜像）**：声库页可选择「自动（官方优先，失败时切换国内镜像）」「国内镜像优先」「仅 GitHub 官方」；模型、Silero VAD 与更新包共用该设置，每个地址都有响应超时、传输停滞超时和低速自动切换，GitHub 打不开或很慢时也能下模型和更新包。
- **托盘常驻**：关闭主窗口默认收进托盘，听写时主窗口自动隐藏避免遮挡，听写结束不自动弹回，由托盘恢复。
- **长句流式分句**：录音音频完整送入 tinyasr 会话，由引擎内部 VAD 在停顿处落句；同时在输出端按词时间戳丢弃落在尾静音里的重复尾词（如“好了，下一个吧”后面多出的“好”）。实测 34 秒多停顿中文语音可按句依次输出 4 条完整结果。

## 界面截图

| 听写台 | 声库 | 设置 |
| --- | --- | --- |
| ![听写台](design/app-dictation.png) | ![声库](design/app-models.png) | ![设置](design/app-settings.png) |

设置页下半部分（文本输入、开关、托盘与快捷键、麦克风、识别引擎与关于）见 [`design/app-settings-more.png`](design/app-settings-more.png)：设置项按左右等宽两列排布，两列高度基本对齐。

> 以上截图为示例配置（自定义触发键 `F9`、已安装中文模型）；默认安装为右 Ctrl 触发、未设置自定义按键。

**悬浮识别条 HUD**（真实运行画面，`EngineSmoke hud` 驱动真实 `OverlayWindow`）：

| 按住说话：红石方块 + 声纹 + 实时文字 | 定稿：石头方块 + 最终文字 | 按住未说话：只有红石方块 |
| --- | --- | --- |
| ![说话中](design/app-overlay-speak.png) | ![定稿](design/app-overlay-final.png) | ![静默](design/app-overlay-listening.png) |

## 快速开始

### 系统要求

- Windows 10 / 11 x64
- [.NET Framework 4.7.2](https://dotnet.microsoft.com/download/dotnet-framework/net472) 或更高版本（Windows 10 1903+ / Windows 11 通常自带）
- 可用的麦克风
- 首次下载模型需要联网，之后可离线使用

### 运行

1. 从 [Releases](https://github.com/lengyuefenghua/TinyAsr.Wpf/releases) 下载压缩包（或按下方[从源码构建](#从源码构建)自行构建）。
2. 下载的压缩包固定叫 `TinyAsr.Wpf-win-x64.zip`，解压后得到同名的 `TinyAsr.Wpf-win-x64` 文件夹，运行其中的 `TinyAsr.Wpf.exe`（请保持 `TinyAsr.Wpf.exe`、`tinyasr.dll` 与 `TinyAsr.Updater.exe` 在同一目录）。v0.6.4 起在程序内点「立即更新」即可自动下载、替换并重启；也可以把新 zip 解压覆盖到同一个 `TinyAsr.Wpf-win-x64` 文件夹手动更新（v0.6.3 及更早版本需手动更新一次到 v0.6.4）。程序默认以标准权限启动，不弹 UAC；需要向管理员窗口输入文字时可点提示窗里的「以管理员身份重新启动」，或在「设置 → 启动与权限」开启管理员模式。
3. 首次启动会自动弹出 **首次使用引导** 三步向导：
   - 第 1 步了解用法，点「下一步」；
   - 第 2 步选择识别语言（默认中文普通话 `zh.tzf`，也可选其它内置语言），保持默认下载源或改选「国内镜像优先」，点 **一键下载**，等待模型与 Silero VAD 下载完成；
   - 第 3 步确认触发键（默认右 Ctrl，也可现场设为右 Alt / 菜单键 / 长按空格 / 自定义键盘键或鼠标侧键 / 中键）、输入方式（默认剪贴板粘贴）与 **开机自动启动（默认勾选）**，点 **完成并开始听写**。
   - 也可以点「跳过引导」或暂时不下载：听写页会常驻未就绪引导卡片，可随时一键下载、打开声库手动选择语言或从本地文件添加；之后想重看向导，到「设置 → 关于 → 重新查看…」。
4. 把光标放到目标窗口，**按住右 Ctrl 说话，松开** 即可自动输入。

> 默认输入方式是「剪贴板粘贴」，它和「直接打字」一样通过 `SendInput` 发送模拟按键；如果目标窗口以管理员身份运行，需要本程序也以管理员身份运行（Windows UIPI 限制）。程序会检测并提示，一键即可重新以管理员启动。

更详细的安装、设置、常见问题请阅读 **[使用说明 docs/USAGE.md](docs/USAGE.md)**。

### 触发键

| 触发键 | 行为 |
| --- | --- |
| 右 Ctrl（默认） | 按住开始听写，松开结束并输入；不影响左 Ctrl |
| 右 Alt | 按住开始听写，松开结束；部分键盘布局下 AltGr 会先触发再取消 |
| 菜单键 | 按住开始听写，松开结束；不会在目标程序弹出右键菜单 |
| 长按空格 | 按住超过阈值（默认 350 ms）开始，松开结束；短按仍然输出一个空格 |

录音中按 `Esc` 取消；按住触发键期间按其他键或点击鼠标也会取消本次听写。

### 输入方式

| 方式 | 说明 |
| --- | --- |
| 剪贴板粘贴（默认，推荐） | 写入剪贴板并模拟 `Ctrl+V`，等待约 380 ms 让目标窗口处理完再恢复原剪贴板文本（只恢复仍是本次识别内容的剪贴板）；兼容性最好 |
| 直接打字（Unicode） | 逐字发送系统输入事件，不占用剪贴板；部分中文输入法可能拦截 |
| 仅复制到剪贴板 | 只写入剪贴板，不模拟按键 |

### 数据与隐私

| 用途 | 路径 |
| --- | --- |
| 用户设置 | `%AppData%\TinyAsrWpf\settings.json` |
| 解压后的模型缓存 | `%LocalAppData%\TinyAsrWpf\cache\` |
| 默认模型目录 | `%LocalAppData%\TinyAsrWpf\models\`（可在程序内更改） |

识别全程本地离线完成，不上传语音、文本或剪贴板内容，无遥测；听写记录只保存在内存中。联网行为仅限：在「声库」/ 首次引导中下载模型与 Silero VAD；检查更新时访问 GitHub Releases API；以及你主动点击「立即更新」或「打开发布页」时从 GitHub（或所选下载源的 gh-proxy 镜像）下载更新包。检查更新或下载失败不影响离线听写。

## 文档

- **[使用说明](docs/USAGE.md)**：安装、首次配置、听写操作、触发键、悬浮条、输入方式、设置项、托盘、数据位置、常见问题与排查。
- **[开发与架构说明](docs/DEVELOPMENT.md)**：构建环境、目录结构、线程模型、识别会话、触发钩子、悬浮条定位、样式体系、自测方法与发布检查清单。
- **[变更日志](CHANGELOG.md)**：各版本的变更记录（GitHub Release 的更新内容也由此生成）。
- **[版权与第三方声明](THIRD-PARTY-NOTICES.md)**：本项目版权、参考项目 TinyASR Studio、tinyasr / Silero VAD / 模型 / .NET / 字体的来源与许可、商标与非关联声明。
- **[LICENSE](LICENSE)**：GNU GPL v3.0 全文。

## 从源码构建

```powershell
# 需要 .NET SDK 与 .NET Framework 4.7.2 Developer Pack
git clone https://github.com/lengyuefenghua/TinyAsr.Wpf.git
cd TinyAsr.Wpf

# Debug 构建
dotnet build src\TinyAsr.Wpf\TinyAsr.Wpf.csproj -c Debug -p:Platform=x64

# 启动（不要用 dotnet run 启动 GUI）
Start-Process src\TinyAsr.Wpf\bin\x64\Debug\net472\TinyAsr.Wpf.exe
```

运行 `tests\EngineSmoke` 自测（引擎离线识别、注入、下载、记录、更新检查、悬浮条、麦克风采集）：

```powershell
dotnet build tests\EngineSmoke\EngineSmoke.csproj -c Debug -p:Platform=x64
& tests\EngineSmoke\bin\x64\Debug\net472\EngineSmoke.exe engine scripts\tts-test.wav
& tests\EngineSmoke\bin\x64\Debug\net472\EngineSmoke.exe commit
& tests\EngineSmoke\bin\x64\Debug\net472\EngineSmoke.exe onboarding
& tests\EngineSmoke\bin\x64\Debug\net472\EngineSmoke.exe update
& tests\EngineSmoke\bin\x64\Debug\net472\EngineSmoke.exe overlay
& tests\EngineSmoke\bin\x64\Debug\net472\EngineSmoke.exe trigger
& tests\EngineSmoke\bin\x64\Debug\net472\EngineSmoke.exe hud speak 6
```

自测详细说明与注意事项见 [DEVELOPMENT.md](docs/DEVELOPMENT.md#7-自测enginesmoke)。

### 自动构建与发布（GitHub Actions）

仓库内置工作流 [`.github/workflows/build-release.yml`](.github/workflows/build-release.yml)：推送到 `main` 或提交 PR 时，GitHub Actions 自动在 `windows-latest` 上构建 Debug / Release、运行离线自测并把免安装 zip 上传为构建产物；推送 `v*` 标签时，校验标签与工程 `Version` 一致后，从 [CHANGELOG.md](CHANGELOG.md) 提取该版本的更新内容并拼接通用下载/校验/许可说明作为 Release 正文（找不到对应版本小节会直接失败），再自动创建 GitHub Release 并附上 zip 与 `.sha256`。

```powershell
# 发布新版本：
# 1) 改 src\TinyAsr.Wpf\TinyAsr.Wpf.csproj 的 Version
# 2) 在 CHANGELOG.md 顶部新增 "## [x.y.z] - 日期" 小节，写明本版本变更
# 3) 提交后打标签推送（标签必须与 Version 一致，例如 Version=0.6.0 对应 v0.6.0）
git tag v0.6.0
git push origin v0.6.0
```

本地想先打包可以用 `powershell -NoProfile -ExecutionPolicy Bypass -File scripts\package-release.ps1`（先完成 Release 构建），产物在 `publish/`；本地预览某个版本的 Release 正文可用 `powershell -NoProfile -ExecutionPolicy Bypass -File scripts\get-release-notes.ps1 -Version 0.6.0 -OutFile publish\release-notes.md`。应用图标由 `scripts\generate-app-icon.ps1` 从 16×16 像素母版重新生成（一般不需要手动运行，`Assets\app.ico` 已随仓库提交）。

## 项目结构

```text
TinyAsr.Wpf/
├─ .github/
│  ├─ workflows/build-release.yml  GitHub Actions：构建、自测、打标签自动发布 Release
│  └─ release-notes.md           Release 说明模板
├─ LICENSE                       GPL-3.0 全文
├─ THIRD-PARTY-NOTICES.md        版权与第三方组件声明
├─ CHANGELOG.md                  按版本维护的变更日志（Release 正文来源）
├─ README.md
├─ docs/
│  ├─ USAGE.md                   用户使用说明
│  └─ DEVELOPMENT.md             开发与架构说明
├─ native/
│  ├─ tinyasr.dll                tinyasr C API（x64，GPL-3.0-or-later）
│  └─ tinyasr.sha256             DLL 校验值
├─ src/TinyAsr.Wpf/
│  ├─ MainWindow.xaml(.cs)       主界面、导航、状态、托盘集成
│  ├─ MainWindow.Dictation.cs    声纹、录音视觉、识别提交、记录与注入
│  ├─ MainWindow.Models.cs       声库：模型列表、下载、解压加载、加载状态
│  ├─ MainWindow.Onboarding.cs   首次使用引导向导、听写页未就绪引导卡片、环境下载编排
│  ├─ OverlayWindow.xaml(.cs)    悬浮识别条
│  ├─ Models/                    AppSettings / OnboardingPolicy / ModelCatalog / ModelStore / ModelDownloader
│  ├─ Services/                  TriggerService / AudioCapture / AsrEngine / TextInjector / TrayService / StartupService
│  ├─ Native/                    TinyAsrNative / Win32 P/Invoke
│  ├─ Assets/app.ico             自绘像素麦克风方块应用图标（多尺寸，脚本生成）
│  └─ Themes/Styles.xaml         像素方块风样式与控件模板
├─ tests/EngineSmoke/            控制台自测（engine / inject / trigger / download / commit / onboarding / hud / mic）
├─ scripts/                      窗口截图、发布打包（package-release.ps1）、图标生成（generate-app-icon.ps1）、发布说明提取（get-release-notes.ps1）、TTS 测试音频
└─ design/                       当前版本真实界面截图
```

## 已知限制

- 无法向以管理员身份运行的窗口输入（Windows UIPI 限制）；需要对这类窗口听写时，请以管理员身份运行本程序。
- 「直接打字」模式在部分中文输入法下会被拦截（丢空格、候选词变化），默认已改为「剪贴板粘贴」。
- 识别模型是本地流式 ASR（带语言模型解码），不是生成式续写；同音字、专有名词、口音或嘈杂环境可能出现错字，不能保证 100% 准确。
- 停顿约 0.5 秒以上时引擎会先落句并输入前一句，继续说话会接着识别下一句。
- 独占全屏应用（独占 Direct3D，如部分全屏游戏）上方普通置顶窗口无法显示，此时悬浮识别条不可见；无边框全屏和普通窗口正常。
- 触发键在按住期间被拦截，不能同时充当修饰键（如右 Ctrl 组合键）；左 Ctrl 不受影响。自定义触发键只支持非字符键盘键（F1–F24、Insert、Home、End、PageUp/PageDown、Pause、ScrollLock、CapsLock、左 Ctrl / 左 Alt / 左 Shift / 右 Shift）以及鼠标侧键（后退 / 前进）与鼠标中键，不支持字母、数字、标点、空格、回车等字符键和鼠标左/右键。鼠标触发键按住期间左键点击不会取消听写，可以点进目标编辑框再松开输入。
- 默认每次启动会弹出 UAC 请求管理员权限；在「设置 → 启动与权限」关闭「以管理员身份运行」后不再弹 UAC，但将无法向管理员窗口输入文字。
- 开机自动启动的免 UAC 登录任务需要管理员权限创建；若关闭了管理员模式或取消 UAC，则退回当前用户启动项，登录时可能看到一次 UAC 提示。
- 语音识别只支持程序内置/手动添加的 tinyasr 模型文件（`.tzf` / `.tzf.gz`），不支持其他引擎格式。
- 国内镜像是第三方公益加速节点（gh-proxy），可能限流、变慢或失效；如遇不可用可在声库页切回「仅 GitHub 官方」，或用「从本地文件添加…」离线安装模型与 Silero VAD。

## 许可与声明

- 本项目以 **GNU General Public License v3.0 or later（GPL-3.0-or-later）** 发布，全文见 [LICENSE](LICENSE)；版权归 **TinyAsr.Wpf contributors** 所有（Copyright © 2027）。
- 随包的 `native/tinyasr.dll` 来自 [`dkaraush/tinyasr`](https://github.com/dkaraush/tinyasr) 提交 `39021c53`，该提交以 GPL-3.0-or-later 授权；识别模型与 Silero VAD（MIT）不随仓库分发，由程序在用户点击下载后从上游获取。
- 界面为原创像素方块风设计，未使用任何第三方游戏的贴图、Logo、字体或代码；本项目与 Mojang、Microsoft 及其任何产品**没有关联、合作或背书关系**，也不是官方产品。
- 本项目参考了 [b1mabrouk/tinyasr-studio](https://github.com/b1mabrouk/tinyasr-studio)（Apache-2.0），为独立的 C# / WPF 实现，未包含其源代码或二进制文件。
- 完整的第三方组件、参考项目、商标与再分发说明见 **[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)**。

## 致谢

- [b1mabrouk/tinyasr-studio](https://github.com/b1mabrouk/tinyasr-studio) — 跨平台 tinyasr 桌面 GUI 与 CLI（Apache-2.0）。本项目的产品定位、功能设计与部分实现思路（如声库的模型目录与下载缓存）参考了该项目，在此特别致谢
- [dkaraush/tinyasr](https://github.com/dkaraush/tinyasr) — 本地离线语音识别引擎
- [snakers4/silero-vad](https://github.com/snakers4/silero-vad) — 语音活动检测（MIT）
- [espnet/yodas3](https://huggingface.co/datasets/espnet/yodas3) — 上游模型训练语料说明
- 以及所有为本项目提供测试反馈与建议的用户

---

如果这个项目对你有帮助，欢迎点一个 Star；使用中遇到问题或有改进想法，欢迎提交 Issue / PR。
