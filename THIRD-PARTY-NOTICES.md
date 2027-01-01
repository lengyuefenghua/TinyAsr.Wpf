# 版权与第三方组件声明

本文档说明「随声听写」（仓库名 `TinyAsr.Wpf`）的版权归属，以及参考项目、随仓库分发或运行时使用的第三方组件、数据与许可。

## 1. 本项目

- 项目名称：**随声听写**（界面副标题 `PIXEL BLOCK · WPF`）
- 仓库 / 工程名：`TinyAsr.Wpf`（仅作为代码仓库与工程标识保留）
- 版权：**Copyright © 2027 TinyAsr.Wpf contributors**
- 许可：**GNU General Public License v3.0 or later（GPL-3.0-or-later）**，全文见仓库根目录的 [`LICENSE`](LICENSE)。

> 为什么采用 GPL-3.0-or-later？
> 仓库随包分发的 `native/tinyasr.dll` 编译自 `dkaraush/tinyasr` 的 GPL-3.0-or-later 提交（见下文）。按照 GPL 的要求，分发包含该库的软件时需要以 GPL 兼容的方式提供完整对应源码。本项目本身也以 GPL-3.0-or-later 发布，任何人都可以查看、修改和再分发，但再分发时需遵守 GPL 的条款。

如果你只需要在本机使用，不涉及再分发，则没有额外义务。

## 2. 识别引擎：tinyasr

| 项目 | 说明 |
| --- | --- |
| 名称 | tinyasr |
| 作者 | dkaraush 及贡献者 |
| 源码 | <https://github.com/dkaraush/tinyasr> |
| 随包文件 | `native/tinyasr.dll`（Windows x64） |
| 编译来源 | 提交 [`39021c5372df3d311c9968583c60331e03ab097b`](https://github.com/dkaraush/tinyasr/commit/39021c5372df3d311c9968583c60331e03ab097b) |
| 许可 | **GPL-3.0-or-later**（该提交的 `Cargo.toml` 与 `LICENSE`） |
| SHA-256 | `de9a2705b348627d5aa17203b5cd8cff9dc315db38e02b604741952915423538`（见 `native/tinyasr.sha256`） |

- 对应源码可从上游仓库获取：<https://github.com/dkaraush/tinyasr/tree/39021c5372df3d311c9968583c60331e03ab097b>。
- 上游 `main` 分支后续已将许可调整为 Apache-2.0，但本仓库随包的 `tinyasr.dll` 仍来自上述 GPL 提交，因此本仓库整体继续按 GPL-3.0-or-later 分发。如未来改用更新许可的上游源码重新编译，会在此处同步更新说明。
- 本程序通过 `tinyasr.dll` 的 C API 调用识别、VAD 与分词结果，未修改 `tinyasr.dll` 本身。

## 3. 识别模型与语音活动检测（Silero VAD）

**模型文件不随本仓库分发。** 程序首次使用时会联网从上游下载模型压缩包（`.tzf.gz`、`silero_vad.onnx.gz`），下载后在本机解压、校验并离线使用。

| 组件 | 来源 | 说明 |
| --- | --- | --- |
| 语音识别模型（11 个语言包） | [dkaraush/tinyasr/models](https://github.com/dkaraush/tinyasr/tree/main/models) | 由 tinyasr 上游提供；版权归上游及模型训练数据权利人所有。上游当前将仓库内模型按 Apache-2.0 发布（以你下载时上游页面的实际许可为准） |
| Silero VAD | [snakers4/silero-vad](https://github.com/snakers4/silero-vad) | MIT License，© Silero Team；模型由 tinyasr 内置加载 |
| 训练语料说明 | [YODAS v3](https://huggingface.co/datasets/espnet/yodas3) | tinyasr 上游说明其模型主要基于 YODAS v3（ESPnet，CC BY 3.0）训练；数据集卡内列有逐来源署名 |

模型下载地址、解压与管理方式见 [`docs/USAGE.md`](docs/USAGE.md)。

## 4. 参考项目：TinyASR Studio

| 项目 | 说明 |
| --- | --- |
| 名称 | TinyASR Studio（另有 Android 版 TinyASR Studio Mobile） |
| 作者 | b1mabrouk 及贡献者 |
| 源码 | <https://github.com/b1mabrouk/tinyasr-studio> |
| 说明 | 基于 tinyasr 的跨平台（Windows / macOS / Linux / Android）桌面 GUI 与 CLI，Rust 实现，提供离线语音识别、字幕翻译与视频播放等功能 |
| 许可 | **Apache License 2.0**（<https://www.apache.org/licenses/LICENSE-2.0>） |
| 与本项目的关系 | 本项目的产品定位、功能设计与部分实现思路（如声库的模型目录与下载缓存）参考了该项目 |

- 特别感谢 TinyASR Studio 的作者 b1mabrouk 及贡献者开源该项目，为本项目提供了重要参考。
- 本项目是独立的 C# / .NET Framework WPF 实现，未随仓库分发 TinyASR Studio 的源代码或二进制文件；本项目与其没有隶属、合作或背书关系，相关名称与商标归其权利人所有。

## 5. 运行环境与系统组件

| 组件 | 版权 / 许可 | 是否随仓库分发 |
| --- | --- | --- |
| .NET Framework 4.7.2、WPF、Windows Forms | © Microsoft Corporation；.NET Framework 组件按其随 Windows 分发的条款使用 | 否（使用系统已安装版本） |
| Microsoft Visual C++ 运行库（由系统或 tinyasr.dll 依赖） | © Microsoft Corporation | 否 |
| 字体：宋体 / SimSun / NSimSun、Consolas、Cascadia Mono、Segoe Fluent Icons / Segoe MDL2 Assets | © Microsoft Corporation 等权利人 | 否（仅按字体名引用系统已安装字体） |

本项目不包含任何第三方 NuGet 包或第三方 UI 库；界面样式、像素纹理与图标全部由 WPF 的 `DrawingBrush` / `Geometry` 以及 `System.Drawing` 代码自绘。

## 6. 界面风格与商标声明

- 界面中的草方块、泥土、石头、木板、红石、钻石、金锭等像素元素均为**原创矢量绘制**，仅借鉴了沙盒方块游戏的像素美学，**没有**使用或复制任何第三方游戏的贴图、图标、Logo、字体、音效或界面代码。
- **Minecraft** 是 Mojang Synergies AB / Microsoft 的商标。本项目与 Mojang、Microsoft、Mojang Studios 没有任何关联、合作、赞助或背书关系，也不是官方产品。
- 项目中提及的其他名称仅用于说明事实（如组件来源、运行环境），其商标归各自权利人所有。

## 7. 使用说明与再分发提示

- 如果你把本程序（含 `native/tinyasr.dll`）重新打包分发，请同时保留本文件、`LICENSE`、`native/tinyasr.sha256`，并向接收者提供本仓库源码及 tinyasr 对应源码的获取方式（即本文件第 1、2 节的链接）。
- 如果你只是下载官方模型文件在本机使用，请遵循模型来源页面上的许可与署名要求。
- 如需将本项目的界面用于商业产品，请注意上述第三方许可与商标限制。

---

最后更新：2027-01-01
