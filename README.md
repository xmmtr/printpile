# PrintPile · Windows 批量打印助手

把 PDF、Word、Excel、PowerPoint 和图片拖进同一张清单，逐个设置页码和份数，双击预览后再打印。免费开源，文档在本机处理。

[使用示例](#使用场景) · [支持格式](#格式和本机依赖) · [从源码运行](#从源码运行) · [反馈问题](https://github.com/xmmtr/printpile/issues) · [English](#english)

## 下载安装

**Windows 11 / 10（64 位）· 主线 v1.2.2**<br>
[**下载 Windows 11 / 10 安装版 EXE**](https://github.com/xmmtr/printpile/releases/download/v1.2.2/PrintPile-Setup-v1.2.2.exe) · [便携版 ZIP](https://github.com/xmmtr/printpile/releases/download/v1.2.2/PrintPile-v1.2.2-portable.zip) · [SHA-256](https://github.com/xmmtr/printpile/releases/download/v1.2.2/SHA256SUMS.txt)

**Windows 7 SP1（64 位）· 精简版 v1.3.1**<br>
[下载 Win7 安装版 EXE](https://github.com/xmmtr/printpile/releases/download/v1.3.1-win7/PrintPile-v1.3.1-win7-Setup.exe) · [便携版 ZIP](https://github.com/xmmtr/printpile/releases/download/v1.3.1-win7/PrintPile-v1.3.1-win7.zip) · [SHA-256](https://github.com/xmmtr/printpile/releases/download/v1.3.1-win7/SHA256SUMS.txt)

**第一次使用建议选安装版。** 想免安装就下载便携版，完整解压到可写文件夹后打开 `PrintPile.exe`。两个系列独立编号，请按系统选择，Win7 精简版仅供旧系统使用。

[统一下载页](https://github.com/xmmtr/printpile/releases/latest) · [历史版本](https://github.com/xmmtr/printpile/releases) · [Gitee 镜像](https://gitee.com/xmmtr/printpile) · [使用教程](https://printpile.cn/tutorial.html)

<details>
<summary>如何选择版本、校验文件或获取对应源码？</summary>

- 按 `Win + R`，输入 `winver` 查看 Windows 版本。在「系统」中确认系统类型为 64 位。
- 本页安装包未做代码签名。下载同一行的 SHA-256 清单，在下载目录打开 PowerShell，运行下方命令，将输出与清单中**同名文件**的哈希值比对。校验其他文件时替换文件名。

```powershell
Get-FileHash -Algorithm SHA256 .\PrintPile-Setup-v1.2.2.exe
```

[主线 v1.2.2 源码](https://github.com/xmmtr/printpile/releases/download/v1.2.2/PrintPile-v1.2.2-src.zip) · [Win7 v1.3.1 源码](https://github.com/xmmtr/printpile/releases/download/v1.3.1-win7/PrintPile-v1.3.1-win7-src.zip)

要修改 Windows 11 / 10 版，请使用 [`main` 分支](#从源码运行)。GitHub 的「Code → Download ZIP」提供源代码，直接使用软件请选择上方的安装版或便携版。

</details>

## 使用场景

**打印一套会议资料**

1. 把会议简报、参会名单、议程和会场指引一起拖进窗口。
2. 只想要简报的第 2、3 页，就在这一行填入页码 `2-3` 和份数 `2`。其他文件保留 1 份，页码留空表示全部页。
3. 双击文件预览，确认纸张、可打印区域和目标打印机。只想试用时，预览后关闭即可。**点击「开始打印」并确认会提交作业。**

![主线源码版的合成示例。季度会议简报只选第 2 至 3 页、打印 2 份，其他四个文件各 1 份](docs/screenshots/batch-example.png)

<details>
<summary>展开查看逐页预览与页面设置</summary>

![PDF 逐页预览与页面设置](docs/screenshots/preview.jpg)

</details>

- **重复任务**　用模板复用纸张、缩放、单双面、每面版数和小册子设置。页码支持 `1-3,5` 这样的组合。
- **输出 PDF**　选择 Microsoft Print to PDF，在设置中指定保存目录或选择打印前询问。
- **历史与监视**　查询打印记录、导出 CSV，或按文件夹、格式和时间设置监视规则。建议先用测试目录核对自动打印行为。

以下格式和设置说明适用于 Windows 11 / 10 主线。Win7 版的功能与验证情况请参阅[精简版发行说明](https://github.com/xmmtr/printpile/releases/tag/v1.3.1-win7)。

### 格式和本机依赖

| 文件 | 处理方式 |
| --- | --- |
| PDF、PNG、JPEG 等图片 | 本机处理，无需安装 Office |
| DOCX、XLSX、PPTX | 自动模式优先使用本机 Office / WPS，未检测到时可使用内置 MiniPdf。复杂排版请先预览 |
| DOC、XLS、PPT、TXT、RTF、CSV 等 | 需要相应的 Office / WPS 组件和格式支持 |

### 数据与隐私

打印和转换在本机完成，作业发送至所选打印机。程序通常将设置、历史和日志保存在运行目录下的 `config`、`data` 和 `logs`，目录不可写时可回退到 `%LOCALAPPDATA%\PrintPile`。启用开机自启动会写入当前用户的 Windows 启动项。

检查更新和在线反馈会联网。**从当前 `main` 构建的程序默认不上传日志。** 点击反馈会打开网页并尝试把日志目录复制到剪贴板。选择附加日志后，程序会显示脱敏预览，每次都需要确认才会尝试上传。自动脱敏可能遗漏文件名、路径或打印机名。拿不准时请取消上传。

已发布的 1.2.2 安装包和便携版默认勾选自动上传。使用这些版本时，如不希望附带日志，请先在「关于」页取消勾选，或直接打开[反馈页](https://printpile.cn/feedback.html)。

## 从源码运行

当前 `main` 基于 1.2.2，包含发布后的队列保护、预览同步、反馈确认和完整测试工程。发行版安装包仍对应原版 1.2.2。

准备一台 Windows 11 / 10 x64 电脑，安装 [Git](https://git-scm.com/downloads/win) 和 [.NET 8 SDK x64](https://dotnet.microsoft.com/download/dotnet/8.0)。仅安装运行时无法编译。首次构建需要访问 NuGet.org。

```powershell
git clone https://github.com/xmmtr/printpile.git
cd printpile
dotnet run --project BatchPrintCN-WPF
```

这条命令会还原依赖、构建主程序和转换进程，再打开打印列表。PDF 渲染库随仓库提供，无需复制 DLL、配置密钥或启动服务器。可以先添加一个示例 PDF，双击检查预览，关闭窗口即可结束体验。**点击「开始打印」并确认后会向所选打印机提交作业。**

习惯用 Visual Studio 的开发者可以安装「.NET 桌面开发」工作负载，打开 [BatchPrintCN.sln](BatchPrintCN.sln)，将 `BatchPrintCN-WPF` 设为启动项目，再按 F5。

### 构建和测试

在仓库根目录执行以下命令。自动化测试不需要真实打印机，也不需要安装 Office。

```powershell
dotnet build BatchPrintCN.sln -c Release
dotnet test BatchPrintCN.sln -c Release --no-build
```

也可以用 PowerShell 7 执行 `pwsh -NoProfile -File ./build.ps1`。加上 `-Publish` 后，脚本还会生成包含 .NET 运行时和转换进程的 Windows x64 便携目录。详见[开发指南](docs/DEVELOPMENT.md)。

| 要修改的内容 | 从这里开始 |
| --- | --- |
| 打印列表、预览、历史、监视、主题与中英文界面 | [BatchPrintCN-WPF](BatchPrintCN-WPF/) |
| 页码、双面、拼版、打印与转换调度 | [BatchPrintCN.Core](BatchPrintCN.Core/) |
| Office / WPS 与 MiniPdf 子进程入口 | [BatchPrintCN-Worker](BatchPrintCN-Worker/) |
| 不依赖真实打印机的 xUnit 测试 | [BatchPrintCN.Tests](BatchPrintCN.Tests/) |

## 参与项目

[开发指南](docs/DEVELOPMENT.md) · [贡献指南](CONTRIBUTING.md) · [更新日志](CHANGELOG.md) · [安全问题报告](SECURITY.md) · [文档索引](docs/README.md) · [第三方组件](BatchPrintCN-WPF/NOTICE) · [GPLv3](LICENSE)

有使用建议或遇到问题？欢迎[提交反馈](https://github.com/xmmtr/printpile/issues/new/choose)，附上系统、软件版本及可复现步骤。请勿公开包含个人信息的文档或日志。

[官网](https://printpile.cn) · [使用教程](https://printpile.cn/tutorial.html) · [在线工具](https://printpile.cn/site-tools.html)

## English

**PrintPile is a free, open-source batch printing app for Windows.** Mix PDFs, Word documents, Excel spreadsheets, PowerPoint slides and images in one queue. Set page ranges and copies per file, preview the result and export print history.

- **Windows 11 / 10 x64** · [Installer](https://github.com/xmmtr/printpile/releases/download/v1.2.2/PrintPile-Setup-v1.2.2.exe) · [Portable ZIP](https://github.com/xmmtr/printpile/releases/download/v1.2.2/PrintPile-v1.2.2-portable.zip)
- **Windows 7 SP1 x64 only** · [Lite installer](https://github.com/xmmtr/printpile/releases/download/v1.3.1-win7/PrintPile-v1.3.1-win7-Setup.exe) · [Lite portable ZIP](https://github.com/xmmtr/printpile/releases/download/v1.3.1-win7/PrintPile-v1.3.1-win7.zip)

Choose by operating system. The two editions have independent version numbers. Extract the entire portable ZIP before starting `PrintPile.exe`. [Download checksums and release notes](https://github.com/xmmtr/printpile/releases/latest).

Documents are processed locally. Update checks and feedback use the network. Builds from `main` ask for confirmation before each log upload. The released 1.2.2 binaries default to automatic log uploads on feedback. To opt out in those versions, clear the checkbox in About first.

With Git and the x64 .NET 8 SDK installed, clone the repository and run `dotnet run --project BatchPrintCN-WPF` from the repository root. The build includes the conversion worker. Run `dotnet test BatchPrintCN.sln -c Release` to build and test the solution.
