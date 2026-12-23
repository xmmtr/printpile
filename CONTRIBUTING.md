# 参与 PrintPile

提交前请先搜索[已有 Issue](https://github.com/xmmtr/printpile/issues)。安全问题请按[安全策略](SECURITY.md)私下报告。

## 报告问题或提出建议

- 请附程序版本或 Git 提交号、Windows 版本、打印机型号、驱动及所选转换引擎。构建问题请补充 `dotnet --version` 和失败的命令。
- 写明输入格式、数量、页码、份数、复现步骤、期望结果和实际结果。能用自行创建的小样本复现最好。
- 在「关于」页打开日志目录。日志通常位于程序目录的 `logs`，回退目录为 `%LOCALAPPDATA%\PrintPile\logs`。分享前隐藏用户名、文件路径、打印机名、客户信息和文档内容。`main` 版反馈默认不附日志，选择附加后请检查脱敏预览再确认。已发布的 1.2.2 版请先取消勾选自动上传。
- 新功能建议请描述实际场景和现有操作的困难。优先考虑本地处理、批量打印的可靠性和可核对的输出结果。

## 修改代码

1. Fork 仓库，从当前 `main` 创建主题分支。不要在旧版本标签上补齐单个目录。
2. 在 Windows 10 / 11 x64 上使用 .NET 8 SDK。先按照[开发指南](docs/DEVELOPMENT.md)运行原始代码及测试，确认环境可用。
3. 一次修改解决一个问题。沿用现有 C# / XAML 风格，界面用语同步更新中英文资源。更改行为时，为正常情况和出错情况补测试。
4. 在仓库根目录运行以下命令，或使用 PowerShell 7 运行 `pwsh -NoProfile -File ./build.ps1`。

```powershell
dotnet build BatchPrintCN.sln -c Release
dotnet test BatchPrintCN.sln -c Release --no-build
```

5. 改动主界面时增加 `--formtest` 等相关自检。改动 Worker、依赖或打包配置时，用 `./build.ps1 -Publish` 核对便携目录，并验证实际文档转换。需要设备的操作请使用专用测试环境。
6. 检查 `git diff --check` 和 `git status`，不要提交构建输出、用户数据、真实业务文档、密钥和未脱敏的日志。
7. 提交信息可用 `fix: 修正页码提示` 或 `docs: 补充开发说明`。PR 请说明修改理由、测试结果、未覆盖的场景和兼容性影响。

提交的代码按本项目 [GPLv3](LICENSE) 许可发布。请确认你有权提交相关内容。
