## 随声听写（TinyAsr.Wpf）Windows x64 免安装版

按住触发键说话、松开自动输入的本地离线听写工具，像素方块风界面 + 悬浮识别条。

### 下载与运行

- 下载下方的 `TinyAsr.Wpf-win-x64.zip`，解压后得到同名固定文件夹 `TinyAsr.Wpf-win-x64`，运行其中的 `TinyAsr.Wpf.exe`（请保持 `TinyAsr.Wpf.exe`、`tinyasr.dll` 与 `TinyAsr.Updater.exe` 在同一目录）。从 v0.6.4 起，程序内检查到新版本后点「立即更新」即可自动下载、校验、替换文件并重启，无需手动解压；也可在发布页手动下载，把新 zip 解压覆盖到同一个 `TinyAsr.Wpf-win-x64` 文件夹。v0.6.3 及更早版本需要手动更新一次到 v0.6.4 才能使用自动更新。
- 系统要求：Windows 10 / 11 x64，.NET Framework 4.7.2 或更高版本。
- 识别模型与 Silero VAD 不随包分发：首次启动会弹出「首次使用引导」，可按提示一键下载（需要联网），之后即可离线听写；也可以跳过引导，在听写页的引导卡片或「声库」页手动下载 / 从本地文件添加。
- 默认输入方式为「剪贴板粘贴」；程序默认以标准权限启动，普通窗口听写不需要管理员，仅在向管理员窗口输入文字时才需要开启管理员模式（见「设置 → 启动与权限」或程序内的权限提示窗）。
- 完整版本历史与每个版本的变更见仓库 `CHANGELOG.md`（压缩包内也附带）。

### 校验

- 同名 `.sha256` 文件给出压缩包 SHA-256，可用 `Get-FileHash .\TinyAsr.Wpf-win-x64.zip -Algorithm SHA256` 核对。

### 文档与许可

- 使用说明见压缩包内 `docs/USAGE.md`，开发与架构说明见仓库 [docs/DEVELOPMENT.md](https://github.com/lengyuefenghua/TinyAsr.Wpf/blob/main/docs/DEVELOPMENT.md)。
- 本项目以 GPL-3.0-or-later 发布，许可与第三方声明见压缩包内 `LICENSE`、`THIRD-PARTY-NOTICES.md`；对应源码即本标签。
- 特别感谢参考项目 [b1mabrouk/tinyasr-studio](https://github.com/b1mabrouk/tinyasr-studio)（Apache-2.0）。
