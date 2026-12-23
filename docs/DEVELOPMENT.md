# 开发指南

这里以 `main` 的 Windows x64 桌面程序为例。从空目录开始，只需要 Git 和 [.NET 8 SDK x64](https://dotnet.microsoft.com/download/dotnet/8.0)。标准构建不依赖私有仓库、访问令牌、安装器工具或预先生成的二进制目录。

## 1. 首次运行

```powershell
git clone https://github.com/xmmtr/printpile.git
cd printpile
dotnet --version
dotnet run --project BatchPrintCN-WPF
```

在仓库根目录执行 `dotnet --version` 应显示 `8.0.xxx`。[global.json](../global.json) 允许使用已安装的 .NET 8 稳定版 SDK 中较新的功能带。若命令报找不到 SDK，请用 `dotnet --list-sdks` 检查 x64 SDK 是否安装。首次启动会从 NuGet 还原依赖。可用 `dotnet nuget list source` 检查源，公开源地址为 `https://api.nuget.org/v3/index.json`。

首次体验建议添加一份测试 PDF，双击预览，修改缩放并关闭窗口。开发和单元测试无需连接打印机。验证真实输出时，请先核对设备和目标目录。

### Visual Studio

1. 使用支持所安装 .NET 8 SDK 的 Visual Studio 和「.NET 桌面开发」工作负载。
2. 打开 [BatchPrintCN.sln](../BatchPrintCN.sln)，确认加载 Core、Worker、WPF、Tests 四个项目。
3. 右键 `BatchPrintCN-WPF`，选择「设为启动项目」。按 F5 调试。测试资源管理器可运行 `BatchPrintCN.Tests`。
4. 修改源码后重新生成。若进程仍占用输出文件，从托盘退出对应调试实例后再构建。

### 构建输出

默认 Debug 输出位于 `BatchPrintCN-WPF\bin\Debug\net8.0-windows\`。主程序通过项目引用构建 Worker，并把运行依赖复制到自己的 `bin` 子目录，两个进程可分别调试。不要只复制 `PrintPile.exe`。

```text
net8.0-windows/
  PrintPile.exe
  PrintPile.dll
  pdfium.dll
  bin/
    PrintPileWorker.exe
    PrintPileWorker.dll
    MiniPdf.dll
    ... 其他运行依赖
```

程序会在可写的运行目录中创建 `config`、`data`、`logs`、`tmp` 和 `printout` 等目录。清理构建目录前请备份需要保留的设置、历史和输出文件。不要把个人数据放入测试输出目录。

## 2. 定位代码

| 目标 | 建议入口 |
| --- | --- |
| 拖放和导入 | [MainWindow.DragDrop.cs](../BatchPrintCN-WPF/MainWindow.DragDrop.cs) 和 [PrintCore.cs](../BatchPrintCN.Core/PrintCore.cs) 的 `FileClassifier` |
| 修改预览、缩放或缓存 | [PreviewWindow.cs](../BatchPrintCN-WPF/PreviewWindow.cs)、[PreviewCache.cs](../BatchPrintCN-WPF/PreviewCache.cs) |
| 从开始按钮跟到打印 | [MainWindow.Printing.cs](../BatchPrintCN-WPF/MainWindow.Printing.cs) 的 `OnStart`、`StartWorker` → [PrintCore.cs](../BatchPrintCN.Core/PrintCore.cs) 的 `BatchPrinter.Run` |
| 份数、逐行设置、页序与拼版 | [EffectiveOptions.cs](../BatchPrintCN.Core/EffectiveOptions.cs)、[PrintPlan.cs](../BatchPrintCN.Core/PrintPlan.cs)、[PdfPrintEngine.cs](../BatchPrintCN.Core/PdfPrintEngine.cs) |
| 文档转换 | [Program.cs](../BatchPrintCN-Worker/Program.cs)、[MiniPdfConvert.cs](../BatchPrintCN-Worker/MiniPdfConvert.cs)、[OfficeExport.cs](../BatchPrintCN.Core/OfficeExport.cs) |
| 监视文件夹 | [WatchEngine.cs](../BatchPrintCN-WPF/WatchEngine.cs) 的 `Pump` → [MainWindow.Watch.cs](../BatchPrintCN-WPF/MainWindow.Watch.cs) 的 `WatchFire` |
| 配置、历史和翻译 | [SettingsService.cs](../BatchPrintCN-WPF/SettingsService.cs)、[SqliteStore.cs](../BatchPrintCN-WPF/SqliteStore.cs)、[Localization](../BatchPrintCN-WPF/Localization/) |

例如修改页码规则时，先在 [PrintPlanTests.cs](../BatchPrintCN.Tests/PrintPlanTests.cs) 增加能复现问题的用例。修改实现后，用下面的命令快速复测该组用例，再跑完整测试。

```powershell
dotnet test BatchPrintCN.Tests -c Release --filter FullyQualifiedName~PrintPlanTests
```

## 3. 验证修改

```powershell
dotnet build BatchPrintCN.sln -c Release
dotnet test BatchPrintCN.sln -c Release --no-build
```

确认四个项目构建成功，并且测试报告显示实际执行的用例数大于零。xUnit 的配置和数据库测试使用测试输出目录下的 `testwork\portable`，不会回退到个人配置目录。测试工程串行运行，避免共享静态状态相互干扰。

| 检查 | 适用场景 |
| --- | --- |
| `dotnet run --project BatchPrintCN-WPF -c Release --no-build -- --formtest` | 主窗口构造、关键按钮和布局 |
| `--dialogtest`、`--themetest` | 将上条命令的最后一个参数替换为对应选项，检查弹窗、主题和语言 |
| `--selftest` | 运行应用内综合自检，涉及虚拟打印、临时文件及系统设置。请在独立的 Windows 测试环境使用 |

窗口自检依赖桌面环境。自检日志与截图会写到程序输出目录。不要将原始日志或包含个人路径的截图提交到仓库。

**单独检查转换进程**可以先准备自己创建的 `sample.docx`，在仓库根目录执行以下命令。输出路径应指向新的测试文件。

```powershell
.\BatchPrintCN-WPF\bin\Release\net8.0-windows\bin\PrintPileWorker.exe --in .\sample.docx --out .\sample-output.pdf --kind word --engine minipdf
```

成功时会输出 `ENGINE=minipdf` 并生成 PDF。退出码 `1` 表示转换失败，`2` 表示参数或输入路径有误。MiniPdf 只处理 DOCX、XLSX、PPTX，旧格式和 TXT 等需要本机 Office 或 WPS。用同一份文档比较两条转换路径时请核对字体、分页和图表。

## 4. 本地便携构建

[build.ps1](../build.ps1) 使用 PowerShell 7。默认编译 Release、验证 Worker 文件并运行 xUnit。指定 `-Publish` 会继续发布两个自包含进程，无需在目标机另装 .NET。整个过程不会创建 GitHub Release 或上传文件。

```powershell
pwsh -NoProfile -File ./build.ps1 -Publish
```

- 测试报告写到 `artifacts\TestResults\`，便携程序放到新的 `artifacts\win-x64-时间戳\`。按脚本最后一行打开目录。
- 整个目录一起复制，保留 `PrintPile.exe`、`pdfium.dll`、`NOTICE`、`LICENSE` 和 `bin\PrintPileWorker.exe` 等随附文件。分发前使用干净的发布目录，避免带入运行后生成的数据。
- 本地生成的是便携目录，发布的安装程序和 Win7 精简版采用各自的发布流程。
- [Windows 工作流](../.github/workflows/windows.yml) 在提交到主线和提出 PR 时执行同一脚本。需要桌面、驱动和真实 Office 环境的项目单独验证。

### 维护下载入口

用户可直接分享[统一下载页](https://github.com/xmmtr/printpile/releases/latest)。两个系列独立编号，Windows 11 / 10 主线作为默认发行版。单独更新 Win7 精简版时保留主线的 Latest 标记。

发布后同步检查 [README 下载区](../README.md#下载安装)、[英文下载链接](../README.md#english)和两个当前发行页顶部的链接。安装包、便携包、源码包和 SHA-256 清单都使用各自标签下的固定地址。两份校验清单同名，核对时请匹配系统和文件名。

## 常见问题

| 现象 | 如何排查 |
| --- | --- |
| `MSB3202` 提示缺少测试项目 | 检查 `git branch --show-current` 和 `git ls-files BatchPrintCN.Tests`。旧提交或稀疏检出可能缺文件，请使用完整的当前主线 |
| NuGet 还原失败 | 在仓库根目录单独执行 `dotnet restore BatchPrintCN.sln`，核对软件源、代理和证书。不要关闭证书校验 |
| 提示找不到转换进程 | 重新构建 WPF，检查上面的 `bin` 子目录。部署时保留整个输出目录 |
| PDF 无法加载 | 确认运行环境为 Windows x64，核查 [pdfium.dll](../BatchPrintCN.Core/libs/pdfium.dll) 和程序输出目录中的同名文件 |
| 打印效果与预期不符 | 记录使用的转换引擎、纸张、驱动和页码。先在虚拟打印机上复测，参考[贡献指南](../CONTRIBUTING.md)提交脱敏样本 |
