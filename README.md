# PrintPile · 批量打印助手

![PrintPile 批量打印助手](docs/screenshots/banner.png)

把 PDF、Word、Excel、PowerPoint、图片和文本放进同一个打印列表，逐份指定页码和份数，双击预览后再提交。适用于 Windows 10 / 11 x64，使用 [GPLv3](LICENSE) 开源。

[下载桌面版](#下载安装) · [从源码运行](#从源码运行) · [开发与测试](docs/DEVELOPMENT.md) · [反馈问题](https://github.com/xmmtr/printpile/issues) · [English](#english)

**当前分支基于 Windows 10 / 11 的 1.2.2 主线。** `main` 包含发布后新增的队列保护、预览同步、反馈确认和完整的测试工程。下方 1.2.2 安装包与便携版仍对应原发布版本。要体验最新改动，请从源码运行。Win7 精简版单独发布，版本号独立。

## 从源码运行

准备一台 Windows 10 / 11 x64 电脑，安装 [Git](https://git-scm.com/downloads/win) 和 [.NET 8 SDK x64](https://dotnet.microsoft.com/download/dotnet/8.0)。仅安装运行时无法编译。首次构建需要访问 NuGet.org。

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

## 使用场景

- **批量打印**　添加文件或文件夹，逐行设置份数和页码，例如 `1-3,5`。通过模板复用纸张、缩放、单双面、每面版数和小册子设置。
- **打印预览**　检查页面内容和可打印区域。看到边缘红纹时，先调整纸张或缩放，再核对输出。
- **日常任务**　查询打印历史、导出 CSV，或按目录、文件类型和时间设置监视规则。首次使用监视功能时建议用测试目录逐份核对，避免重要单据漏打。
- **虚拟打印**　选择 Microsoft Print to PDF，可在设置中指定保存目录或在打印前询问。

![PrintPile 1.2.2 打印任务窗口](docs/screenshots/main.png)

<details>
<summary>查看逐页预览示例</summary>

![PDF 逐页预览与页面设置](docs/screenshots/preview.jpg)

</details>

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

## 下载安装

| 系统 | 安装版 | 便携版 | 对应发布源码与校验 |
| --- | --- | --- | --- |
| Windows 10 / 11 x64 | [1.2.2 安装包](https://github.com/xmmtr/printpile/releases/download/v1.2.2/PrintPile-Setup-v1.2.2.exe) | [ZIP](https://github.com/xmmtr/printpile/releases/download/v1.2.2/PrintPile-v1.2.2-portable.zip) | [源码包](https://github.com/xmmtr/printpile/releases/download/v1.2.2/PrintPile-v1.2.2-src.zip) · [SHA256](https://github.com/xmmtr/printpile/releases/download/v1.2.2/SHA256SUMS.txt) |
| Windows 7 SP1 x64 精简版 | [1.3.1 安装包](https://github.com/xmmtr/printpile/releases/download/v1.3.1-win7/PrintPile-v1.3.1-win7-Setup.exe) | [ZIP](https://github.com/xmmtr/printpile/releases/download/v1.3.1-win7/PrintPile-v1.3.1-win7.zip) | [源码包](https://github.com/xmmtr/printpile/releases/download/v1.3.1-win7/PrintPile-v1.3.1-win7-src.zip) · [SHA256](https://github.com/xmmtr/printpile/releases/download/v1.3.1-win7/SHA256SUMS.txt) |

便携版请完整解压到可写目录后运行 `PrintPile.exe`，保留同目录的依赖文件和 `bin` 子目录。发布的安装包未做代码签名，下载后可用 `Get-FileHash -Algorithm SHA256` 对照对应版本的校验清单。

[全部发行版](https://github.com/xmmtr/printpile/releases) · [Gitee 镜像](https://gitee.com/xmmtr/printpile) · [官网](https://printpile.cn) · [使用教程](https://printpile.cn/tutorial.html) · [在线工具](https://printpile.cn/site-tools.html)

## 参与项目

[贡献指南](CONTRIBUTING.md) · [更新日志](CHANGELOG.md) · [安全问题报告](SECURITY.md) · [文档索引](docs/README.md) · [第三方组件](BatchPrintCN-WPF/NOTICE)

## English

PrintPile is a GPLv3 batch printing app for Windows 10 and 11 x64. Queue mixed files, set copies and page ranges per document, preview pages and export print history. Documents are processed locally. Update checks and feedback use the network. Builds from `main` ask for confirmation before each log upload. The released 1.2.2 binaries default to automatic log uploads on feedback. To opt out in those versions, clear the checkbox in About first.

With Git and the x64 .NET 8 SDK installed, clone this repository and run `dotnet run --project BatchPrintCN-WPF` from the repository root. The build includes the conversion worker. Run `dotnet test BatchPrintCN.sln -c Release` to build and run the tests. [Windows downloads](https://github.com/xmmtr/printpile/releases) are available separately.
